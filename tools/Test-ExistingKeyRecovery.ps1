#requires -Version 7.4
$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetTempPath()) ('Charli-recovery-fixture-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $root
$rsa=[Security.Cryptography.RSA]::Create(3072)
$pass=ConvertTo-SecureString ([Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))) -AsPlainText -Force
try {
 $source=Join-Path $root 'fixture.pem'
 [IO.File]::WriteAllText($source,$rsa.ExportPkcs8PrivateKeyPem())
 $fp=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($rsa.ExportSubjectPublicKeyInfo()))
 $script=Join-Path $PSScriptRoot 'Protect-ExistingReleaseSigningKey.ps1'
 $a=Join-Path $root 'a';$b=Join-Path $root 'b'
 & $script -Source $source -PrimaryDirectory $a -RecoveryDirectory $b -ExpectedPublicFingerprint $fp -Passphrase $pass -Confirmation $pass -LocalFixtureOnly
 $ha=(Get-FileHash (Join-Path $a 'release-private.encrypted.pem')).Hash
 $hb=(Get-FileHash (Join-Path $b 'release-private.encrypted.pem')).Hash
 if($ha -eq $hb){throw 'Independent ciphertexts identical'}
 $anchor='DCE415E0098125C0172323B25189D8FAB1562CA6461607F4E7A744534FFA8CC7'
 $rejected=$false
 try { & $script -Source $source -PrimaryDirectory (Join-Path $root 'c') -RecoveryDirectory (Join-Path $root 'd') -ExpectedPublicFingerprint $anchor -Passphrase $pass -Confirmation $pass -LocalFixtureOnly } catch { if($_.Exception.Message -like '*Fixture mode*'){$rejected=$true}else{throw} }
 if(!$rejected){throw 'Production fixture guard failed'}
 $rejected=$false
 try { & $script -Source $source -PrimaryDirectory (Join-Path $root 'c') -RecoveryDirectory (Join-Path $root 'd') -ExpectedPublicFingerprint $anchor -Passphrase $pass -Confirmation $pass } catch { if($_.Exception.Message -like '*independent local Windows drive roots*'){$rejected=$true}else{throw} }
 if(!$rejected){throw 'Single-drive guard failed'}
 'PASS: two independent encrypted fixture exports; recovered signing challenges; fixture production anchor refused; single-drive production recovery refused. Production key never used.'
} finally {$rsa.Dispose();$pass.Dispose();Remove-Item -LiteralPath $root -Recurse -Force}