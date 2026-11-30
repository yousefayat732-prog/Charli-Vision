#requires -Version 7.4
param([Parameter(Mandatory=$true)][string]$OfflineDirectory)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($OfflineDirectory)
if(Test-Path -LiteralPath $root){throw 'Use a new private offline directory; refusing overwrite.'}
$pass=Read-Host 'Enter a new recovery passphrase (20 or more characters, stored offline)' -AsSecureString
$again=Read-Host 'Confirm recovery passphrase' -AsSecureString
$p1=$null;$p2=$null;$rsa=$null;$recovered=$null
try {
    $p1=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($pass)
    $p2=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($again)
    $a=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($p1)
    $b=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($p2)
    if($a.Length -lt 20 -or $a -cne $b){throw 'Passphrase too short or confirmation mismatch.'}
    $rsa=[Security.Cryptography.RSA]::Create(3072)
    $pbe=[Security.Cryptography.PbeParameters]::new([Security.Cryptography.PbeEncryptionAlgorithm]::Aes256Cbc,[Security.Cryptography.HashAlgorithmName]::SHA256,600000)
    $encrypted=$rsa.ExportEncryptedPkcs8PrivateKeyPem($a,$pbe)
    $public=$rsa.ExportSubjectPublicKeyInfoPem()
    $recovered=[Security.Cryptography.RSA]::Create()
    $recovered.ImportFromEncryptedPem($encrypted,$b)
    $fingerprint=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($rsa.ExportSubjectPublicKeyInfo()))
    if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($recovered.ExportSubjectPublicKeyInfo())) -cne $fingerprint){throw 'Recovery verification failed.'}
    New-Item -ItemType Directory -Path $root | Out-Null
    [IO.File]::WriteAllText((Join-Path $root 'release-private.encrypted.pem'),$encrypted)
    [IO.File]::WriteAllText((Join-Path $root 'release-public.pem'),$public)
    [IO.File]::WriteAllText((Join-Path $root 'public-sha256.txt'),$fingerprint)
    Write-Output "Public SPKI SHA-256: $fingerprint"
    Write-Output 'Encrypted key generated and recovery verified. No installed trust or release changed.'
    Write-Output 'Keep an independent offline copy of the encrypted private file; never upload it to GitHub.'
} finally {
    if($null -ne $p1){[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p1)}
    if($null -ne $p2){[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p2)}
    $a=$null;$b=$null
    if($null -ne $rsa){$rsa.Dispose()}
    if($null -ne $recovered){$recovered.Dispose()}
    $pass.Dispose();$again.Dispose()
}
