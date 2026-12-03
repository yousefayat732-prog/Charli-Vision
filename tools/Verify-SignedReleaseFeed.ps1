#requires -Version 7.4
param(
 [Parameter(Mandatory)][string]$FeedPath,
 [Parameter(Mandatory)][string]$TrustedPublicKeyPath,
 [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedPublicFingerprint,
 [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version,
 [ValidatePattern('^[A-Za-z0-9._-]+$')][string]$PackageId='CharliVision.Desktop',
 [switch]$ArchiveMetadataOnly
)
$ErrorActionPreference='Stop'
function CheckedFile([string]$p,[long]$cap){
 $x=Get-Item -LiteralPath $p
 if($x.PSIsContainer -or ($x.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $x.Length -le 0 -or $x.Length -gt $cap){throw 'Invalid or linked artifact'}
 return $x
}
$feed=CheckedFile $FeedPath 262144
$pub=CheckedFile $TrustedPublicKeyPath 16384
$sig=CheckedFile ($feed.FullName+'.sig') 4096
$feedBytes=[IO.File]::ReadAllBytes($feed.FullName)
$rsa=[Security.Cryptography.RSA]::Create()
try{
 $pem=[IO.File]::ReadAllText($pub.FullName)
 if($pem -match 'PRIVATE KEY' -or $pem -notmatch '-----BEGIN PUBLIC KEY-----'){throw 'Public SPKI required'}
 $rsa.ImportFromPem($pem)
 $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($rsa.ExportSubjectPublicKeyInfo()))
 if($hash -ine $ExpectedPublicFingerprint){throw 'Public fingerprint does not match the independently supplied fingerprint'}
 if($PackageId -ceq 'CharliVision.Desktop' -and $hash -cne 'DCE415E0098125C0172323B25189D8FAB1562CA6461607F4E7A744534FFA8CC7'){throw 'Public key does not match the existing embedded production trust anchor.'}
 if(!$rsa.VerifyData($feedBytes,[Convert]::FromBase64String([IO.File]::ReadAllText($sig.FullName)),[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)){
  throw 'Feed signature verification failed'
 }
}finally{$rsa.Dispose()}
$doc=[Text.Json.JsonDocument]::Parse([ReadOnlyMemory[byte]]::new($feedBytes))
try{
 $root=$doc.RootElement
 function Reject-DuplicateProperties([Text.Json.JsonElement]$element){
  $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
  foreach($prop in $element.EnumerateObject()){
   if(!$seen.Add($prop.Name)){throw 'Ambiguous duplicate JSON property'}
  }
 }
 Reject-DuplicateProperties $root
 $assets=$root.GetProperty('Assets')
 if($assets.GetArrayLength() -notin 1,2){throw 'Unexpected feed package count'}
 $types=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
 foreach($asset in $assets.EnumerateArray()){
  Reject-DuplicateProperties $asset
  $type=$asset.GetProperty('Type').GetString()
  if($type -cnotin @('Full','Delta') -or !$types.Add($type)){throw 'Unexpected or duplicate package type'}
  if($asset.GetProperty('PackageId').GetString() -cne $PackageId -or $asset.GetProperty('Version').GetString() -cne $Version){throw 'Wrong package identity or version'}
  $name="$PackageId-$Version-$($type.ToLowerInvariant()).nupkg"
  if($asset.GetProperty('FileName').GetString() -cne $name){throw 'Unexpected package file name'}
  $bytes=$asset.GetProperty('Size').GetInt64()
  $sum=$asset.GetProperty('SHA256').GetString()
  if($bytes -le 0 -or $bytes -gt 650000000 -or $sum -notmatch '^[A-Fa-f0-9]{64}$'){throw 'Invalid declared hash or size'}
  if(!$ArchiveMetadataOnly){
   $pkg=CheckedFile (Join-Path $feed.DirectoryName $name) 650000000
   if($pkg.Length -ne $bytes -or (Get-FileHash -LiteralPath $pkg.FullName -Algorithm SHA256).Hash -ine $sum){throw 'Package integrity verification failed'}
  }
 }
 if(!$types.Contains('Full')){throw 'Full package required'}
 if($ArchiveMetadataOnly){'AUTHENTIC_ARCHIVED_METADATA_ONLY: package bytes were not assessed.'}
 else{"VERIFIED_SIGNED_FEED_AND_ALL_PACKAGES: $PackageId $Version; no publication performed."}
}finally{$doc.Dispose()}