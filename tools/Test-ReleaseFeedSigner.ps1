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
    Write-Output 'PASS: trusted signing, wrong key rejection and same-size package tampering.'
} finally {
    $key1.Dispose(); $key2.Dispose(); if($null -ne $password){$password.Dispose()}
    if ((Resolve-Path -LiteralPath $root).Path.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $root -Recurse -Force }
}
