#requires -Version 7.4
<#
Offline release-delivery manifest. Signs the complete installer wrapper and collateral,
not only the embedded update package. This is detached RSA-PSS, not Authenticode.
No publication, key rotation or installation is performed.
#>
param(
 [Parameter(Mandatory)][ValidateSet('Sign','Verify')][string]$Mode,
 [Parameter(Mandatory)][string]$ArtifactDirectory,
 [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version,
 [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{40}$')][string]$SourceCommit,
 [Parameter(Mandatory)][string]$TrustedPublicKeyPath,
 [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ExpectedPublicFingerprint,
 [ValidatePattern('^[A-Za-z0-9._-]+$')][string]$PackageId='CharliVision.Desktop',
 [string]$EncryptedPrivateKeyPath,
 [Security.SecureString]$Passphrase,
 [switch]$LocalFixtureOnly,
 [switch]$AuthorizeProductionSigning
)
$ErrorActionPreference='Stop'
$anchor='DCE415E0098125C0172323B25189D8FAB1562CA6461607F4E7A744534FFA8CC7'
$production=$PackageId -ceq 'CharliVision.Desktop'
if($production){
 if($LocalFixtureOnly -or $ExpectedPublicFingerprint -ine $anchor){throw 'Production trust anchor required'}
 if($Mode -eq 'Sign' -and !$AuthorizeProductionSigning){throw 'Explicit owner-local production signing authorization required'}
}else{
 if(!$LocalFixtureOnly -or $ExpectedPublicFingerprint -ieq $anchor -or $PackageId -notmatch '\.QA(\.|$)|QA'){throw 'Only isolated fixture identities may use a test key'}
}
$root=Get-Item -LiteralPath $ArtifactDirectory
if(!$root.PSIsContainer -or ($root.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid artifact directory'}
function FileCheck([string]$path,[long]$limit){
 $f=Get-Item -LiteralPath $path
 if($f.PSIsContainer -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $f.Length -le 0 -or $f.Length -gt $limit){throw 'Invalid or linked artifact'}
 return $f
}
$public=FileCheck $TrustedPublicKeyPath 16384
$verifier=[Security.Cryptography.RSA]::Create()
$signer=$null
try{
 $pem=[IO.File]::ReadAllText($public.FullName)
 if($pem -match 'PRIVATE KEY' -or $pem -notmatch '-----BEGIN PUBLIC KEY-----'){throw 'Public SPKI required'}
 $verifier.ImportFromPem($pem)
 $fp=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($verifier.ExportSubjectPublicKeyInfo()))
 if($fp -ine $ExpectedPublicFingerprint -or $verifier.KeySize -lt 3072){throw 'Public key mismatch or insufficient key size'}
 $feed=Join-Path $root.FullName 'releases.win.json'
 & (Join-Path $PSScriptRoot 'Verify-SignedReleaseFeed.ps1') -FeedPath $feed -TrustedPublicKeyPath $public.FullName -ExpectedPublicFingerprint $fp -Version $Version -PackageId $PackageId | Out-Null
 $assets=@((Get-Content -LiteralPath $feed -Raw -Encoding utf8|ConvertFrom-Json).Assets)
 $names=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
 foreach($name in @('releases.win.json','releases.win.json.sig',"$PackageId-win-Setup.exe","$PackageId-win-Portable.zip",'RELEASE_NOTES.md','THIRD_PARTY_NOTICES.md','sbom.cdx.json')){if(!$names.Add($name)){throw 'Duplicate required name'}}
 foreach($asset in $assets){if(!$names.Add([string]$asset.FileName)){throw 'Duplicate feed asset name'}}
 foreach($name in 'assets.win.json','RELEASES','SHA256SUMS.txt','LICENSE'){if(Test-Path -LiteralPath (Join-Path $root.FullName $name)){[void]$names.Add($name)}}
 $manifest=Join-Path $root.FullName 'release-delivery.json'
 $signature=$manifest+'.sig'
 foreach($item in Get-ChildItem -LiteralPath $root.FullName -Force){
  if($item.Name -cin @('release-delivery.json','release-delivery.json.sig')){continue}
  if($item.PSIsContainer -or !$names.Contains($item.Name)){throw 'Unexpected file or directory in release staging'}
 }
 $ordered=[string[]]@($names)
 [Array]::Sort($ordered,[StringComparer]::Ordinal)
 $rows=@(foreach($name in $ordered){
  $f=FileCheck (Join-Path $root.FullName $name) 650000000
  [ordered]@{name=$name;bytes=[long]$f.Length;sha256=(Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
 })
 $payload=[ordered]@{schema=1;packageId=$PackageId;version=$Version;sourceCommit=$SourceCommit.ToLowerInvariant();publicSpkiSha256=$fp;artifacts=$rows}
 $bytes=[Text.UTF8Encoding]::new($false).GetBytes(($payload|ConvertTo-Json -Compress -Depth 6))
 $hash=[Security.Cryptography.HashAlgorithmName]::SHA256
 $padding=[Security.Cryptography.RSASignaturePadding]::Pss
 if($Mode -eq 'Verify'){
  $mf=FileCheck $manifest 262144
  $sf=FileCheck $signature 4096
  $actual=[IO.File]::ReadAllBytes($mf.FullName)
  if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($actual)) -cne [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))){throw 'Delivery manifest or actual artifact bytes mismatch'}
  $sig=[Convert]::FromBase64String([IO.File]::ReadAllText($sf.FullName))
  if(!$verifier.VerifyData($actual,$sig,$hash,$padding)){throw 'Delivery signature invalid'}
  "VERIFIED_RELEASE_DELIVERY: $PackageId $Version; $($rows.Count) artifacts, wrapper and collateral authenticated. Not Authenticode."
  return
 }
 if((Test-Path -LiteralPath $manifest) -or (Test-Path -LiteralPath $signature)){throw 'Delivery manifest/signature already exists'}
 if([string]::IsNullOrWhiteSpace($EncryptedPrivateKeyPath)){throw 'Encrypted private key required for signing'}
 $key=FileCheck $EncryptedPrivateKeyPath 65536
 if($key.FullName.StartsWith($root.FullName.TrimEnd([char]92)+[char]92,[StringComparison]::OrdinalIgnoreCase)){throw 'Private key must be outside release directory'}
 $keyPem=[IO.File]::ReadAllText($key.FullName)
 if($keyPem -notmatch '-----BEGIN ENCRYPTED PRIVATE KEY-----'){throw 'Encrypted PKCS#8 required'}
 $own=$null -eq $Passphrase
 if($own){$Passphrase=Read-Host 'Offline delivery signing passphrase' -AsSecureString}
 $ptr=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($Passphrase)
 $signer=[Security.Cryptography.RSA]::Create()
 try{
  $password=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
  $signer.ImportFromEncryptedPem($keyPem,$password)
 }finally{$password=$null;[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr);if($own){$Passphrase.Dispose()}}
 $sig=$signer.SignData($bytes,$hash,$padding)
 if(!$verifier.VerifyData($bytes,$sig,$hash,$padding)){throw 'Private key does not match trusted public key'}
 foreach($pair in @(@($manifest,$bytes),@($signature,[Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String($sig))))){
  $file=[IO.File]::Open([string]$pair[0],[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
  try{$file.Write([byte[]]$pair[1])}finally{$file.Dispose()}
 }
 "SIGNED_RELEASE_DELIVERY: $PackageId $Version; $($rows.Count) artifacts. No release published."
}finally{
 if($signer){$signer.Dispose()}
 $verifier.Dispose()
}