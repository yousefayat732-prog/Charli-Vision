#requires -Version 7.4
param([string]$ActualFixtureDirectory)
$ErrorActionPreference='Stop'
$id='CharliVision.PrecisionQA.Dec04'
$version='1.0.2'
$commit='1234567890abcdef1234567890abcdef12345678'
$base=Join-Path ([IO.Path]::GetTempPath()) ('CharliDelivery-'+[guid]::NewGuid().ToString('N'))
$dir=Join-Path $base 'artifacts'
New-Item -ItemType Directory -Path $dir -Force|Out-Null
$rsa=[Security.Cryptography.RSA]::Create(3072)
$secret=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$pass=ConvertTo-SecureString $secret -AsPlainText -Force
$private=Join-Path $base 'fixture.encrypted.pem'
$pub=Join-Path $base 'fixture.public.pem'
try{
 [IO.File]::WriteAllText($private,$rsa.ExportEncryptedPkcs8PrivateKeyPem($secret,[Security.Cryptography.PbeParameters]::new([Security.Cryptography.PbeEncryptionAlgorithm]::Aes256Cbc,[Security.Cryptography.HashAlgorithmName]::SHA256,600000)))
 $secret=$null
 [IO.File]::WriteAllText($pub,$rsa.ExportSubjectPublicKeyInfoPem())
 $fp=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($rsa.ExportSubjectPublicKeyInfo()))
 $package="$id-$version-full.nupkg"
 $setup="$id-win-Setup.exe"
 $portable="$id-win-Portable.zip"
 if($ActualFixtureDirectory){
  foreach($name in $package,$setup,$portable,'releases.win.json'){
   $f=Get-Item -LiteralPath (Join-Path $ActualFixtureDirectory $name)
   if($f.PSIsContainer -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid actual fixture'}
   Copy-Item -LiteralPath $f.FullName -Destination $dir
  }
  $scope='ACTUAL_VELOPACK_WRAPPER_AND_PACKAGE'
 }else{
  foreach($name in $package,$setup,$portable){[IO.File]::WriteAllBytes((Join-Path $dir $name),[Security.Cryptography.RandomNumberGenerator]::GetBytes(4096))}
  $pkg=Get-Item (Join-Path $dir $package)
  @{Assets=@(@{PackageId=$id;Version=$version;Type='Full';FileName=$package;Size=$pkg.Length;SHA256=(Get-FileHash $pkg.FullName).Hash})}|ConvertTo-Json -Depth 4 -Compress|Set-Content (Join-Path $dir 'releases.win.json') -Encoding utf8NoBOM
  $scope='SYNTHETIC_FIXTURE_ONLY'
 }
 [IO.File]::WriteAllText((Join-Path $dir 'RELEASE_NOTES.md'),'Test notes, not a release.')
 [IO.File]::WriteAllText((Join-Path $dir 'THIRD_PARTY_NOTICES.md'),'Test notices, not a license grant.')
 [IO.File]::WriteAllText((Join-Path $dir 'sbom.cdx.json'),'{"bomFormat":"CycloneDX","specVersion":"1.6","version":1,"components":[]}')
 & (Join-Path $PSScriptRoot 'Sign-ReleaseFeed.ps1') -FeedPath (Join-Path $dir 'releases.win.json') -PrivateKeyPath $private -TrustedPublicKeyPath $pub -Version $version -PackageId $id -PrivateKeyPassword $pass
 $script=Join-Path $PSScriptRoot 'Protect-ReleaseDelivery.ps1'
 $options=@{ArtifactDirectory=$dir;Version=$version;SourceCommit=$commit;TrustedPublicKeyPath=$pub;ExpectedPublicFingerprint=$fp;PackageId=$id;LocalFixtureOnly=$true}
 & $script -Mode Sign @options -EncryptedPrivateKeyPath $private -Passphrase $pass
 & $script -Mode Verify @options
 function Reject([scriptblock]$action,[string]$expected){
  try{& $action|Out-Null}catch{if($_.Exception.Message -like "*$expected*"){return};throw}
  throw "Negative control unexpectedly accepted: $expected"
 }
 Reject {& $script -Mode Sign @options -EncryptedPrivateKeyPath $private -Passphrase $pass} 'already exists'
 'PASS refuses to overwrite delivery signature'
 $setupPath=Join-Path $dir $setup
 $stream=[IO.File]::Open($setupPath,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
 $stream.Position=[Math]::Min(500,[int]($stream.Length-1))
 $pos=$stream.Position;$old=$stream.ReadByte();$stream.Position=$pos;$stream.WriteByte([byte]($old -bxor 1));$stream.Dispose()
 try{Reject {& $script -Mode Verify @options} 'artifact bytes mismatch';'PASS same-size Setup wrapper tampering refused'}
 finally{
  $stream=[IO.File]::Open($setupPath,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
  try{$stream.Position=$pos;$stream.WriteByte([byte]$old)}finally{$stream.Dispose()}
 }
 $notes=Join-Path $dir 'RELEASE_NOTES.md';$oldNotes=[IO.File]::ReadAllBytes($notes)
 try{[IO.File]::AppendAllText($notes,' modified');Reject {& $script -Mode Verify @options} 'artifact bytes mismatch';'PASS modified release notes refused'}
 finally{[IO.File]::WriteAllBytes($notes,$oldNotes)}
 $signature=Join-Path $dir 'release-delivery.json.sig';$good=[IO.File]::ReadAllBytes($signature)
 try{[IO.File]::WriteAllText($signature,[Convert]::ToBase64String([byte[]]::new(384)));Reject {& $script -Mode Verify @options} 'Delivery signature invalid';'PASS invalid delivery signature refused'}
 finally{[IO.File]::WriteAllBytes($signature,$good)}
 $changed=$options.Clone();$changed.SourceCommit='abcdef1234567890abcdef1234567890abcdef12'
 Reject {& $script -Mode Verify @changed} 'artifact bytes mismatch'
 'PASS wrong source commit refused'
 $extra=Join-Path $dir 'unexpected.txt';[IO.File]::WriteAllText($extra,'fixture')
 try{Reject {& $script -Mode Verify @options} 'Unexpected file';'PASS unexpected artifact refused'}
 finally{Remove-Item -LiteralPath $extra}
 $changed=$options.Clone();$changed.PackageId='CharliVision.Desktop'
 Reject {& $script -Mode Sign @changed -EncryptedPrivateKeyPath $private -Passphrase $pass} 'Production trust anchor required'
 'PASS fixture key cannot sign production identity'
 & $script -Mode Verify @options
 "PASS_RELEASE_DELIVERY $scope"
}finally{
 $secret=$null;$pass.Dispose();$rsa.Dispose()
 Remove-Item -LiteralPath $base -Recurse -Force
}