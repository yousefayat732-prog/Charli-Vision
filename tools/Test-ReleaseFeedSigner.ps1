$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('charli-feed-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$key1 = [Security.Cryptography.RSA]::Create(2048)
$key2 = [Security.Cryptography.RSA]::Create(2048)
try {
    $private = Join-Path $root 'test-private.pem'
    $public = Join-Path $root 'test-public.pem'
    $wrong = Join-Path $root 'test-wrong-public.pem'
    $secret=[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $password=ConvertTo-SecureString $secret -AsPlainText -Force
    $pbe=[Security.Cryptography.PbeParameters]::new([Security.Cryptography.PbeEncryptionAlgorithm]::Aes256Cbc,[Security.Cryptography.HashAlgorithmName]::SHA256,600000)
    [IO.File]::WriteAllText($private,$key1.ExportEncryptedPkcs8PrivateKeyPem($secret,$pbe))
    $secret=$null
    [IO.File]::WriteAllText($public,$key1.ExportSubjectPublicKeyInfoPem())
    [IO.File]::WriteAllText($wrong,$key2.ExportSubjectPublicKeyInfoPem())
    $id='CharliVision.Test'; $version='1.0.0'; $name="$id-$version-full.nupkg"
    $package=Join-Path $root $name
    [IO.File]::WriteAllText($package,'controlled test package')
    $feed=Join-Path $root 'releases.win.json'
    @{Assets=@(@{PackageId=$id;Version=$version;Type='Full';FileName=$name;Size=(Get-Item $package).Length;SHA256=(Get-FileHash $package -Algorithm SHA256).Hash})} | ConvertTo-Json -Depth 4 -Compress | Set-Content -Encoding utf8 -NoNewline $feed
    $signer=Join-Path $PSScriptRoot 'Sign-ReleaseFeed.ps1'
    function ExpectRejection([scriptblock]$action) {
        $rejected=$false
        try { & $action } catch { $rejected=$true }
        if (-not $rejected) { throw 'Expected rejection did not occur.' }
        if (Test-Path "$feed.sig") { throw 'Rejected request left a signature.' }
    }
    $original=[IO.File]::ReadAllText($feed)
    [IO.File]::WriteAllText($feed,$original.Replace('"Size":','"Size":1,"Size":'))
    ExpectRejection { & $signer -FeedPath $feed -PrivateKeyPath $private -PrivateKeyPassword $password -TrustedPublicKeyPath $public -Version $version -PackageId $id }
    [IO.File]::WriteAllText($feed,$original)
    $prod='CharliVision.Desktop'
    $prodName="$prod-$version-full.nupkg"
    $prodFile=Join-Path $root $prodName
    Copy-Item -LiteralPath $package -Destination $prodFile
    $prodFeed=Join-Path $root 'production-fixture.json'
    @{Assets=@(@{PackageId=$prod;Version=$version;Type='Full';FileName=$prodName;Size=(Get-Item $prodFile).Length;SHA256=(Get-FileHash $prodFile -Algorithm SHA256).Hash})}|ConvertTo-Json -Depth 4 -Compress|Set-Content -Encoding utf8 -NoNewline $prodFeed
    $rejected=$false
    try{& $signer -FeedPath $prodFeed -PrivateKeyPath $private -PrivateKeyPassword $password -TrustedPublicKeyPath $public -Version $version -PackageId $prod}catch{if($_.Exception.Message -notmatch 'embedded production trust anchor'){throw};$rejected=$true}
    if(!$rejected -or (Test-Path "$prodFeed.sig")){throw 'Test key must never sign production identity'}
    $wrongPassword=ConvertTo-SecureString 'intentionally wrong test password' -AsPlainText -Force
    ExpectRejection { & $signer -FeedPath $feed -PrivateKeyPath $private -PrivateKeyPassword $wrongPassword -TrustedPublicKeyPath $public -Version $version -PackageId $id }
    $wrongPassword.Dispose()
    ExpectRejection { & $signer -FeedPath $feed -PrivateKeyPath $private -PrivateKeyPassword $password -TrustedPublicKeyPath $wrong -Version $version -PackageId $id }
    & $signer -FeedPath $feed -PrivateKeyPath $private -PrivateKeyPassword $password -TrustedPublicKeyPath $public -Version $version -PackageId $id
    $signature=[Convert]::FromBase64String([IO.File]::ReadAllText("$feed.sig"))
    if (-not $key1.VerifyData([IO.File]::ReadAllBytes($feed),$signature,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)) { throw 'Signature verification failed.' }
    Remove-Item -LiteralPath "$feed.sig"
    [IO.File]::WriteAllText($package,'controlled test packagE')
    ExpectRejection { & $signer -FeedPath $feed -PrivateKeyPath $private -PrivateKeyPassword $password -TrustedPublicKeyPath $public -Version $version -PackageId $id }
    [IO.File]::WriteAllText($package,'controlled test package')
    $base = (Get-Content -LiteralPath $feed -Raw | ConvertFrom-Json).Assets[0]
    $deltaName="$id-$version-delta.nupkg"
    $deltaPath=Join-Path $root $deltaName
    [IO.File]::WriteAllText($deltaPath,'controlled delta')
    $delta=@{PackageId=$id;Version=$version;Type='Delta';FileName=$deltaName;Size=(Get-Item $deltaPath).Length;SHA256=(Get-FileHash $deltaPath -Algorithm SHA256).Hash}
    @{Assets=@($base,$delta,$delta)} | ConvertTo-Json -Depth 4 -Compress | Set-Content -Encoding utf8 -NoNewline $feed
    ExpectRejection { & $signer -FeedPath $feed -PrivateKeyPath $private -PrivateKeyPassword $password -TrustedPublicKeyPath $public -Version $version -PackageId $id }
    @{Assets=@($base,$delta)} | ConvertTo-Json -Depth 4 -Compress | Set-Content -Encoding utf8 -NoNewline $feed
    & $signer -FeedPath $feed -PrivateKeyPath $private -PrivateKeyPassword $password -TrustedPublicKeyPath $public -Version $version -PackageId $id
    if(-not $key1.VerifyData([IO.File]::ReadAllBytes($feed),[Convert]::FromBase64String([IO.File]::ReadAllText("$feed.sig")),[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)){throw 'Full-plus-delta signature failed'}
    $verifier=Join-Path $PSScriptRoot 'Verify-SignedReleaseFeed.ps1'
    $fp=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($key1.ExportSubjectPublicKeyInfo()))
    & $verifier -FeedPath $feed -TrustedPublicKeyPath $public -ExpectedPublicFingerprint $fp -Version $version -PackageId $id
    $wrongFingerprint=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($key2.ExportSubjectPublicKeyInfo()))
    $rejected=$false
    try { & $verifier -FeedPath $feed -TrustedPublicKeyPath $public -ExpectedPublicFingerprint $wrongFingerprint -Version $version -PackageId $id } catch {$rejected=$true}
    if(!$rejected){throw 'Verifier accepted unexpected separately pinned fingerprint'}
    Write-Output 'PASS: trusted signing, wrong key, same-size tampering, duplicate delta rejection, valid full plus delta, and read-only feed verification.'
} finally {
    $key1.Dispose(); $key2.Dispose(); if($null -ne $password){$password.Dispose()}
    if ((Resolve-Path -LiteralPath $root).Path.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $root -Recurse -Force }
}