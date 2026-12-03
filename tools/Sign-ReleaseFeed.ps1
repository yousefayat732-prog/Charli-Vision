param(
    [Parameter(Mandatory=$true)][string]$FeedPath,
    [Parameter(Mandatory=$true)][string]$PrivateKeyPath,
    [Parameter(Mandatory=$true)][string]$TrustedPublicKeyPath,
    [Parameter(Mandatory=$true)][string]$Version,
    [string]$PackageId = 'CharliVision.Desktop',
    [Security.SecureString]$PrivateKeyPassword
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Only stable three-part versions can be signed.' }
if ($PackageId -notmatch '^[A-Za-z0-9._-]+$') { throw 'Invalid package identifier.' }
$feed = (Resolve-Path -LiteralPath $FeedPath).Path
$key = (Resolve-Path -LiteralPath $PrivateKeyPath).Path
$public = (Resolve-Path -LiteralPath $TrustedPublicKeyPath).Path
$signature = "$feed.sig"
if (Test-Path -LiteralPath $signature) { throw 'Signature already exists; refusing to overwrite.' }
$bytes = [IO.File]::ReadAllBytes($feed)
if ($bytes.Length -gt 262144) { throw 'Feed is too large.' }
$doc=[Text.Json.JsonDocument]::Parse([ReadOnlyMemory[byte]]::new($bytes))
try {
    function Check-UniqueProperties([Text.Json.JsonElement]$node) {
        if ($node.ValueKind -eq [Text.Json.JsonValueKind]::Object) {
            $names=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            foreach($property in $node.EnumerateObject()){
                if(!$names.Add($property.Name)){throw 'Ambiguous duplicate JSON property.'}
                Check-UniqueProperties $property.Value
            }
        } elseif ($node.ValueKind -eq [Text.Json.JsonValueKind]::Array) {
            foreach($item in $node.EnumerateArray()){Check-UniqueProperties $item}
        }
    }
    Check-UniqueProperties $doc.RootElement
} finally {$doc.Dispose()}
$data = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
$assets = @($data.Assets)
if ($assets.Count -eq 0) { throw 'Feed has no packages.' }
$full = 0
$seenTypes = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($asset in $assets) {
    if ($asset.PackageId -cne $PackageId -or $asset.Version -cne $Version -or $asset.Type -cnotin @('Full','Delta')) { throw 'Unexpected package identity, version or type.' }
    if (-not $seenTypes.Add($asset.Type)) { throw "Duplicate package type." }
    $kind = $asset.Type.ToLowerInvariant()
    $expected = "$PackageId-$Version-$kind.nupkg"
    if ($asset.FileName -cne $expected) { throw 'Unexpected package filename.' }
    if ($asset.Type -ceq 'Full') { $full++ }
    $package = Join-Path (Split-Path -Parent $feed) $expected
    if (-not (Test-Path -LiteralPath $package -PathType Leaf)) { throw 'A package named in the feed is missing.' }
    $file = Get-Item -LiteralPath $package
    if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Linked packages cannot be signed." }
    if ($file.Length -le 0 -or $file.Length -gt 650000000 -or $file.Length -ne [long]$asset.Size) { throw 'Package size does not match the feed.' }
    if ([string]$asset.SHA256 -notmatch '^[A-Fa-f0-9]{64}$' -or (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ine [string]$asset.SHA256) { throw 'Package SHA-256 does not match the feed.' }
}
if ($full -ne 1) { throw 'Exactly one full package is required.' }
$signer = [Security.Cryptography.RSA]::Create()
$verifier = [Security.Cryptography.RSA]::Create()
try {
    $publicPem=[IO.File]::ReadAllText($public)
    if($publicPem -match 'PRIVATE KEY' -or $publicPem -notmatch '-----BEGIN PUBLIC KEY-----'){throw 'Public SPKI required.'}
    $verifier.ImportFromPem($publicPem)
    if($PackageId -ceq 'CharliVision.Desktop'){
        $fp=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($verifier.ExportSubjectPublicKeyInfo()))
        if($fp -cne 'DCE415E0098125C0172323B25189D8FAB1562CA6461607F4E7A744534FFA8CC7'){throw 'Public key does not match the existing embedded production trust anchor.'}
    }
    $pem=[IO.File]::ReadAllText($key)
    if($pem -notmatch '-----BEGIN ENCRYPTED PRIVATE KEY-----'){throw 'Only encrypted PKCS#8 private keys are accepted.'}
    $ownPassword=$null -eq $PrivateKeyPassword
    if($ownPassword){$PrivateKeyPassword=Read-Host 'Offline release signing passphrase' -AsSecureString}
    $ptr=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($PrivateKeyPassword)
    try{
        $password=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
        $signer.ImportFromEncryptedPem($pem,$password)
    }finally{
        $password=$null
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
        if($ownPassword){$PrivateKeyPassword.Dispose()}
    }
    $hash = [Security.Cryptography.HashAlgorithmName]::SHA256
    $padding = [Security.Cryptography.RSASignaturePadding]::Pss
    $signed = $signer.SignData($bytes,$hash,$padding)
    if (-not $verifier.VerifyData($bytes,$signed,$hash,$padding)) { throw 'Private key does not match the trusted public key.' }
    $file = [IO.File]::Open($signature,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $encoded = [Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String($signed)); $file.Write($encoded,0,$encoded.Length) } finally { $file.Dispose() }
    Write-Output "Verified and signed $PackageId $Version. No release was published."
} finally { $signer.Dispose(); $verifier.Dispose() }