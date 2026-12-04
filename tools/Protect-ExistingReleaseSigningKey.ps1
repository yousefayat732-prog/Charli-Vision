#requires -Version 7.4
param(
 [Parameter(Mandatory)][string]$Source,
 [Parameter(Mandatory)][string]$PrimaryDirectory,
 [Parameter(Mandatory)][string]$RecoveryDirectory,
 [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedPublicFingerprint,
 [Security.SecureString]$Passphrase,
 [Security.SecureString]$Confirmation,
 [switch]$LocalFixtureOnly
)
$ErrorActionPreference='Stop'
$existingAnchor='DCE415E0098125C0172323B25189D8FAB1562CA6461607F4E7A744534FFA8CC7'
if($LocalFixtureOnly -and $ExpectedPublicFingerprint -ieq $existingAnchor){throw 'Fixture mode cannot be used with the production trust anchor'}
if(!$LocalFixtureOnly -and $ExpectedPublicFingerprint -ine $existingAnchor){throw 'Production recovery must match the existing independently documented trust anchor'}
$primary=[IO.Path]::GetFullPath($PrimaryDirectory)
$recovery=[IO.Path]::GetFullPath($RecoveryDirectory)
if(!$LocalFixtureOnly -and [IO.Path]::GetPathRoot($primary) -ieq [IO.Path]::GetPathRoot($recovery)){throw 'Use two independent local Windows drive roots; this is not a cloud backup'}
if($primary -ieq $recovery){throw 'Two distinct destinations are required'}
if(!$LocalFixtureOnly){
 $roots=@([IO.Path]::GetPathRoot($primary),[IO.Path]::GetPathRoot($recovery))
 $disks=@(foreach($root in $roots){
  if($root.Length -ne 3 -or $root[1] -ne ':' -or $root[2] -ne [char]92){throw 'Only local Windows volumes are supported'}
  $letter=$root.Substring(0,1)
  $partition=@(Get-Partition -DriveLetter $letter -ErrorAction Stop)
  $volume=Get-Volume -DriveLetter $letter -ErrorAction Stop
  if($partition.Count -ne 1 -or $volume.FileSystem -ne 'NTFS'){throw 'Recovery requires independently identified NTFS storage'}
  $partition[0].DiskNumber
 })
 if($disks.Count -ne 2 -or $disks[0] -eq $disks[1]){throw 'Recovery volumes must reside on distinct physical disks'}
}
foreach($dest in $primary,$recovery){
 if($dest.StartsWith('\\') -or (Test-Path -LiteralPath $dest)){throw 'Destination must be new and on a local drive'}
 $parent=Get-Item -LiteralPath (Split-Path -Parent $dest)
 if(!$parent.PSIsContainer -or ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Destination parent must be an existing real directory'}
}
$file=Get-Item -LiteralPath $Source
if($file.PSIsContainer -or $file.Length -gt 262144 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid key source'}
$own=$null -eq $Passphrase
if(!$LocalFixtureOnly -and !$own){throw 'Enter the production recovery password interactively; never pass it in command arguments'}
if($own){$Passphrase=Read-Host 'Set a recovery passphrase of at least 20 characters' -AsSecureString; $Confirmation=Read-Host 'Confirm recovery passphrase locally' -AsSecureString}
if($null -eq $Confirmation){throw 'The recovery passphrase must be confirmed'}
$ptr1=[IntPtr]::Zero;$ptr2=[IntPtr]::Zero;$first=$null;$again=$null;$sourceKey=$null
$windowsUser=[Security.Principal.WindowsIdentity]::GetCurrent().User
$system=[Security.Principal.SecurityIdentifier]::new('S-1-5-18')
function Fingerprint($key){[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($key.ExportSubjectPublicKeyInfo()))}
function WriteProtected([string]$dir,[string]$encrypted,[string]$password){
 $null=New-Item -ItemType Directory -Path $dir
 $acl=Get-Acl -LiteralPath $dir
 $acl.SetAccessRuleProtection($true,$false)
 foreach($rule in $acl.GetAccessRules($true,$false,[Security.Principal.SecurityIdentifier])){$acl.RemoveAccessRuleSpecific($rule)}
 foreach($id in $windowsUser,$system){
  $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($id,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
 }
 Set-Acl -LiteralPath $dir -AclObject $acl
 $readback=Get-Acl -LiteralPath $dir
 $allowed=@($windowsUser.Value,$system.Value)
 $rules=@($readback.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
 if(!$readback.AreAccessRulesProtected -or $rules.Count -ne 2 -or @($rules|Where-Object {$_.IdentityReference.Value -notin $allowed -or $_.AccessControlType -ne 'Allow'}).Count){throw 'Destination permissions not restricted'}
 $target=Join-Path $dir 'release-private.encrypted.pem'
 $stream=[IO.File]::Open($target,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
 try{$bytes=[Text.Encoding]::ASCII.GetBytes($encrypted);$stream.Write($bytes,0,$bytes.Length)}finally{$stream.Dispose()}
 $verified=[Security.Cryptography.RSA]::Create()
 try{
  $verified.ImportFromEncryptedPem([IO.File]::ReadAllText($target),$password)
  if((Fingerprint $verified) -ine $ExpectedPublicFingerprint){throw 'Independent recovery import returned another key'}
  $challenge=[Security.Cryptography.RandomNumberGenerator]::GetBytes(64)
  $proof=$verified.SignData($challenge,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)
  if(!$sourceKey.VerifyData($challenge,$proof,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)){throw 'Recovered key failed disposable challenge verification'}
 }finally{$verified.Dispose()}
}
try{
 $ptr1=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($Passphrase)
 $ptr2=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($Confirmation)
 $first=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr1)
 $again=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr2)
 if($first.Length -lt 20 -or $first -cne $again){throw 'Passphrases must match and be at least 20 characters'}
 $sourceKey=[Security.Cryptography.RSA]::Create()
 $sourceKey.ImportFromPem([IO.File]::ReadAllText($file.FullName))
 if((Fingerprint $sourceKey) -ine $ExpectedPublicFingerprint){throw 'Original public fingerprint mismatch'}
 $params=[Security.Cryptography.PbeParameters]::new([Security.Cryptography.PbeEncryptionAlgorithm]::Aes256Cbc,[Security.Cryptography.HashAlgorithmName]::SHA256,600000)
 # Independent encrypted exports carry separate salts. Both are imported from disk to verify recovery.
 WriteProtected $primary ($sourceKey.ExportEncryptedPkcs8PrivateKeyPem($first,$params)) $again
 WriteProtected $recovery ($sourceKey.ExportEncryptedPkcs8PrivateKeyPem($first,$params)) $again
 Write-Output 'Both encrypted copies recovered the expected public identity and passed disposable signing challenges. Source key unchanged. No release signature generated.'
}finally{
 if($ptr1 -ne [IntPtr]::Zero){[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr1)}
 if($ptr2 -ne [IntPtr]::Zero){[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr2)}
 if($null -ne $sourceKey){$sourceKey.Dispose()}
 $first=$null;$again=$null
 if($own){$Passphrase.Dispose();$Confirmation.Dispose()}
}