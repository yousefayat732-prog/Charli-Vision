"""Read-only continuous soak telemetry. 7200 seconds required; no functional PASS inferred."""
import argparse,datetime,json,os,subprocess,sys,time
from pathlib import Path
PS=Path(os.environ["SystemRoot"])/"System32"/"WindowsPowerShell"/"v1.0"/"powershell.exe"
def sample(pid):
    # Collect only the selected app and its descendants. No command lines or media data.
    script=f"""$ErrorActionPreference='Stop'
$root={pid}
$all=@(Get-CimInstance Win32_Process | Select-Object ProcessId,ParentProcessId)
$ids=@($root)
do {{$new=@($all|Where-Object {{($_.ParentProcessId -in $ids)-and($_.ProcessId -notin $ids)}}|ForEach-Object ProcessId);$ids+= $new}} while($new.Count -gt 0)
$main=Get-Process -Id $root -ErrorAction Stop
$rows=@(Get-Process -Id $ids -ErrorAction SilentlyContinue|ForEach-Object {{[pscustomobject]@{{pid=$_.Id;name=$_.ProcessName;cpuSeconds=$_.CPU;workingSetBytes=$_.WorkingSet64;privateBytes=$_.PrivateMemorySize64;threads=$_.Threads.Count}}}})
[pscustomobject]@{{image=$main.Path;started=$main.StartTime.ToUniversalTime().ToString('o');responding=$(if($main.MainWindowHandle -ne 0){{$main.Responding}}else{{$null}});processes=$rows}}|ConvertTo-Json -Depth 4 -Compress
"""
    out=subprocess.check_output([str(PS),"-NoProfile","-NonInteractive","-Command",script],timeout=30)
    return json.loads(out.decode("utf-8-sig"))
def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--pid",type=int,required=True)
    p.add_argument("--expected-image",type=Path,required=True)
    p.add_argument("--report",type=Path,required=True)
    p.add_argument("--interval",type=int,choices=(5,10,15,30),default=10)
    p.add_argument("--smoke-seconds",type=int,choices=range(3,21),help="Infrastructure only; cannot pass 120-minute gate")
    a=p.parse_args()
    if a.pid<=0 or a.report.exists():raise ValueError("Invalid PID or existing report")
    expected=os.path.normcase(str(a.expected_image.resolve(strict=True)))
    duration=a.smoke_seconds or 7200
    start=time.monotonic(); identity=None; last=None; bad=False; count=0
    with a.report.open("x",encoding="utf-8") as f:
        def log(row):
            f.write(json.dumps(row,ensure_ascii=False)+"\n");f.flush()
        log({"type":"start","utc":datetime.datetime.now(datetime.timezone.utc).isoformat(),"requiredSeconds":duration,"mode":"SMOKE_ONLY" if a.smoke_seconds else "SOAK_TELEMETRY_ONLY","pid":a.pid})
        try:
            while True:
                row=sample(a.pid)
                now=time.monotonic();elapsed=now-start
                if os.path.normcase(str(Path(row["image"]).resolve(strict=True)))!=expected:raise RuntimeError("Unexpected process image")
                if identity is None:identity=row["started"]
                if row["started"]!=identity:raise RuntimeError("Process restarted or PID reused")
                if last is not None and now-last>a.interval*3:bad=True
                last=now
                if row["responding"] is False:bad=True
                row.update(type="sample",elapsedSeconds=round(elapsed,3))
                log(row);count+=1
                if elapsed>=duration:break
                time.sleep(min(a.interval,max(0,duration-elapsed)))
        except BaseException as exc:
            log({"type":"end","result":"INTERRUPTED_OR_FAILED","elapsedSeconds":time.monotonic()-start,"error":str(exc)})
            raise
        result="SMOKE_ONLY" if a.smoke_seconds else ("MONITOR_FAILED" if bad else "TELEMETRY_COMPLETE_REQUIRES_FUNCTIONAL_REVIEW")
        log({"type":"end","result":result,"elapsedSeconds":time.monotonic()-start,"sampleCount":count,"functionalAcceptance":False})
    print(result,"samples",count,flush=True)
    return int(bad)
if __name__=="__main__":sys.exit(main())