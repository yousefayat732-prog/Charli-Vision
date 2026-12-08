param([Parameter(Mandatory=$true)][string]$Build,[Parameter(Mandatory=$true)][string]$Evidence)
$ErrorActionPreference='Stop'
$exe=Join-Path $Build 'CharliVision.exe'
$winapp=Join-Path $env:LOCALAPPDATA 'WinAppCLI\winapp.exe'
if(!(Test-Path $exe) -or !(Test-Path $winapp) -or (Test-Path $Evidence)){throw 'Build, WinApp or new evidence directory required'}
New-Item -ItemType Directory $Evidence|Out-Null
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$env:CHARLI_RENAISSANCE_QA='1'
$p=Start-Process $exe -ArgumentList '--renaissance-winapp-qa' -PassThru
$results=@()
function W([string[]]$a){$raw=& $winapp @a --json;if($LASTEXITCODE){throw "WinApp exit $LASTEXITCODE on $a"};($raw -join "`n")|ConvertFrom-Json}
function Check($name,$ok,$detail=''){$script:results+=[pscustomobject]@{test=$name;pass=[bool]$ok;detail=$detail};Write-Host "$(if($ok){'PASS'}else{'FAIL'}) $name $detail"}
function Inspect($id,$hwnd){(W @('ui','inspect',$id,'-w',"$hwnd")).windows[0].elements[0]}
function Name($id,$hwnd){(W @('ui','get-property',$id,'-w',"$hwnd",'--property','Name')).properties.Name}
function Invoke($id,$hwnd,$act='invoke'){W @('ui','invoke',$id,'-w',"$hwnd",'--action',$act)|Out-Null}
function Position($hwnd){$root=[System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$hwnd);$cond=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'playback.seek');$el=$root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$cond);$pat=$el.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern);return $pat.Current.Value}
try{
 for($i=0;$i -lt 50;$i++){Start-Sleep -Milliseconds 200;$p.Refresh();if($p.HasExited){throw "QA exited $($p.ExitCode)"};if($p.MainWindowHandle -ne 0){break}}
 $h=$p.MainWindowHandle.ToInt64();if(!$h){throw 'No QA HWND'}
 Check 'WinApp version 0.8.0' ((& $winapp --version) -eq '0.8.0')
 Check 'Correct isolated process window' ($p.MainWindowTitle -eq 'Renaissance WinApp QA')
 Start-Sleep -Milliseconds 900
 $ready=$false
 for($attempt=0;$attempt -lt 5;$attempt++){
    try{$e=Inspect 'nav.settings' $h;if($e.isEnabled){$ready=$true;break}}catch{Start-Sleep -Milliseconds 500}
 }
 Check 'UI Automation ready before first invocation' $ready
 if(!$ready){throw 'UIA readiness unavailable'}
 Invoke 'nav.settings' $h;Invoke 'settings.reducedMotion' $h 'toggle-on';Invoke 'settings.orbitEnabled' $h 'toggle-on'
 Start-Sleep -Milliseconds 500;$windows=W @('ui','list-windows','-a',"$($p.Id)");$orb=@($windows|Where-Object title -eq 'Charli ORBIT');Check 'Two independent WPF HWNDs' ($orb.Count -eq 1 -and $orb[0].processId -eq $p.Id);if($orb.Count -ne 1){throw 'No ORBIT HWND'};$oh=[long]$orb[0].hwnd
 $windows|ConvertTo-Json -Depth 10|Set-Content (Join-Path $Evidence 'windows.json') -Encoding UTF8
 Invoke 'nav.experience' $h;Invoke 'nav.settings' $h
 Check 'Reduced Motion survives navigation' ((Inspect 'settings.reducedMotion' $h).toggleState -eq 'on')
 Check 'ORBIT setting survives navigation' ((Inspect 'settings.orbitEnabled' $h).toggleState -eq 'on')
 Invoke 'settings.reducedMotion' $h 'toggle-off';Invoke 'nav.experience' $h;Invoke 'source.expand' $h 'expand';Invoke 'source.demo' $h
 Start-Sleep -Milliseconds 350
 if((Name 'playback.toggle' $h) -eq 'Wiedergabe pausieren'){Invoke 'playback.toggle' $h}
 Start-Sleep -Milliseconds 350
 W @('ui','set-value','playback.seek','2500','-w',"$h")|Out-Null
 Start-Sleep -Milliseconds 900;$a=Position $h;Start-Sleep -Milliseconds 1200;$b=Position $h
 Check 'Actual paused seek at 2500ms within 100ms' ([Math]::Abs($a-2500) -le 100 -and [Math]::Abs($b-$a) -le 30) "range=$a,$b"
 Check 'Actual demo title' ((Name 'track.title' $h) -eq 'Horizont')
 Check 'Unavailable local queue controls disabled' (!(Inspect 'playback.previous' $h).isEnabled -and !(Inspect 'playback.next' $h).isEnabled)
 Invoke 'source.expand' $h 'collapse';W @('ui','screenshot','-w',"$h",'-o',(Join-Path $Evidence 'experience.png'))|Out-Null
 Invoke 'orbit.disc' $oh;Start-Sleep -Milliseconds 300
 $disc=Inspect 'orbit.disc' $oh
 Check 'Opened disc full 96 DIP at 96 DPI' ($disc.width -ge 95 -and $disc.height -ge 95) "bounds=$($disc.width)x$($disc.height)"
 Check 'ORBIT toggle available' ((Inspect 'orbit.toggle' $oh).isEnabled)
 Check 'ORBIT queue actions disabled' (!(Inspect 'orbit.previous' $oh).isEnabled -and !(Inspect 'orbit.next' $oh).isEnabled)
 W @('ui','screenshot','-w',"$oh",'-o',(Join-Path $Evidence 'orbit-open.png'))|Out-Null
 Invoke 'orbit.toggle' $oh;Start-Sleep -Milliseconds 1250;$c=Position $h
 Check 'ORBIT play advances actual position' ($c -gt $b+500) "range=$b,$c"
 try{$t=Inspect 'orbit.toggle' $oh;if($t.isOffscreen){Invoke 'orbit.disc' $oh}}catch{Invoke 'orbit.disc' $oh}
 Invoke 'orbit.toggle' $oh;Start-Sleep -Milliseconds 550;$e=Position $h;Start-Sleep -Milliseconds 1200;$f=Position $h
 Check 'ORBIT pause holds actual position' ([Math]::Abs($e-$f) -le 30) "range=$e,$f"
 Invoke 'nav.settings' $h;Invoke 'settings.orbitEnabled' $h 'toggle-off';Start-Sleep -Milliseconds 400
 Check 'ORBIT disabled removes HWND' (@((W @('ui','list-windows','-a',"$($p.Id)"))|Where-Object title -eq 'Charli ORBIT').Count -eq 0)
 W @('ui','screenshot','-w',"$h",'-o',(Join-Path $Evidence 'settings.png'))|Out-Null
}catch{Check ("Exception: "+$_.Exception.Message) $false}
finally{
 $results|ConvertTo-Json -Depth 5|Set-Content (Join-Path $Evidence 'report.json') -Encoding UTF8
 if(!$p.HasExited){[void]$p.CloseMainWindow();$p.WaitForExit(5000)|Out-Null}
}
"PASS=$(@($results|Where-Object pass).Count) FAIL=$(@($results|Where-Object {!$_.pass}).Count)"
if(@($results|Where-Object {!$_.pass}).Count){exit 1}
