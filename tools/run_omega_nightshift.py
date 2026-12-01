"""Bounded local nightshift: isolated QA, no release publication or trust changes."""
import argparse,datetime,hashlib,json,os,shutil,subprocess,sys,time,uuid
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet",type=Path,required=True)
    parser.add_argument("--candidate",type=Path,required=True)
    parser.add_argument("--runtime",type=Path,required=True)
    parser.add_argument("--models",type=Path,required=True)
    parser.add_argument("--fixture",type=Path,required=True)
    parser.add_argument("--reference-dir",type=Path,required=True)
    parser.add_argument("--acoustic",action="store_true")
    args=parser.parse_args()
    dot=args.dotnet.resolve(strict=True);dll=args.candidate.resolve(strict=True)
    runtime=args.runtime.resolve(strict=True);models=args.models.resolve(strict=True)
    fixture=args.fixture.resolve(strict=True);reference=args.reference_dir.resolve(strict=True)
    out=ROOT/"OMEGA_FINALITY"/"nightshift-runs"/(datetime.datetime.now().strftime("%Y%m%d-%H%M%S-")+uuid.uuid4().hex[:8])
    out.mkdir(parents=True,exist_ok=False)
    started=time.monotonic()
    deadline=started+3*3600
    results=[]
    def save(state):
        tmp=out/"status.tmp"
        tmp.write_text(json.dumps({"state":state,"scope":"candidate QA only; not final acceptance","candidate_sha256":candidate_hash,"results":results,"elapsed_seconds":round(time.monotonic()-started,2)},indent=2),encoding="utf-8")
        tmp.replace(out/"status.json")
    with dll.open("rb") as f:candidate_hash=hashlib.file_digest(f,"sha256").hexdigest()
    save("RUNNING")
    print("REPORT="+str(out),flush=True)
    def run(argv,log,timeout,env):
        remaining=deadline-time.monotonic()
        if remaining<=0:raise TimeoutError("Nightshift deadline")
        with log.open("wb") as stream:
            proc=subprocess.Popen([str(x) for x in argv],env=env,stdout=stream,stderr=subprocess.STDOUT)
            try:
                code=proc.wait(timeout=min(timeout,remaining))
            except subprocess.TimeoutExpired:
                # Kill only the process tree that this test started.
                subprocess.run([str(Path(os.environ["SystemRoot"])/"System32"/"taskkill.exe"),"/PID",str(proc.pid),"/T","/F"],stdout=stream,stderr=subprocess.STDOUT,timeout=30)
                proc.wait(timeout=15)
                raise TimeoutError("QA child exceeded bounded time limit")
        if code!=0:raise RuntimeError("QA child exit "+str(code))
    def step(name,action):
        row={"name":name}
        t=time.monotonic()
        try:
            row.update(action() or {})
            row.setdefault("status","PASS")
        except Exception as exc:row.update(status="FAIL",error=str(exc))
        row["seconds"]=round(time.monotonic()-t,3)
        results.append(row);save("RUNNING")
        print(json.dumps(row),flush=True)
    def app(arg,report,timeout=180,with_runtime=False):
        slot="Night-"+uuid.uuid4().hex[:16]
        profile=Path(os.environ["APPDATA"])/("CharliVision-Reconstructed-QA-"+slot)
        profile.mkdir(exist_ok=False)
        env=dict(os.environ,CHARLI_VISION_RECON_QA="1",CHARLI_VISION_QA_SLOT=slot)
        if with_runtime:
            (profile/"alignment-engine.json").write_text(json.dumps({"python":str(runtime/"venv"/"Scripts"/"python.exe"),"worker":str(dll.parent/"LocalAlignment"/"align_audio.py"),"cache":str(models)}),encoding="utf-8")
            env.update(CHARLI_OMNI_TEST_FOLDER=str(fixture.parent),CHARLI_GENESIS_TEST_AUDIO=str(fixture))
        error=None
        try:run([dot,dll,arg],out/(arg[2:]+".stdout.txt"),timeout,env)
        except Exception as exc:error=exc
        evidence=profile/report
        if evidence.is_file():shutil.copyfile(evidence,out/report)
        for png in profile.glob("*.png"):
            # Only app-rendered QA images; do not capture desktop or personal windows.
            shutil.copyfile(png,out/(arg[2:]+"-"+png.name))
        if error:raise error
        if not evidence.is_file():raise RuntimeError("Report missing")
        text=evidence.read_text(encoding="utf-8-sig")
        if any(x.startswith(("FAIL:","RESULT=FAIL","PASS=False")) for x in text.splitlines()):raise RuntimeError("Report contains failure")
        if arg=="--lyrics-coverage-test":
            return {"status":"MEASUREMENT_COMPLETE_REVIEW_REQUIRED","summary":next((x for x in text.splitlines() if x.startswith("SUMMARY")),"missing summary")}
        skipped=sum(x.startswith("SKIP:") for x in text.splitlines())
        return {"report":report,"pass_lines":sum(x.startswith("PASS:") for x in text.splitlines()),"skipped":skipped,"status":"MEASUREMENT_COMPLETE_REVIEW_REQUIRED" if skipped else "PASS"}
    # Independent isolated tests on the same candidate, never start real gameplay.
    step("OMNISYNC integration",lambda:app("--omnisync-smoke-test","omnisync-smoke-test.txt",240,True))
    step("Live provider coverage",lambda:app("--lyrics-coverage-test","lyrics-coverage-test.txt",240))
    step("Native settings and scroll",lambda:app("--v4-window-qa","v4-window-gui-qa.txt",180))
    step("Native lyric overlay",lambda:app("--v6-overlay-qa","v6-overlay-e2e.txt",180))
    if args.acoustic:
        def acoustic():
            run([sys.executable,"-I",ROOT/"tools"/"nightshift-acoustic.py","--reference-dir",reference,"--models",models,"--runtime",runtime,"--report",out/"acoustic"],out/"acoustic.stdout.txt",2*3600,dict(os.environ))
            rows=json.loads((out/"acoustic"/"results.json").read_text(encoding="utf-8"))
            measured=sum(x.get("status")=="MEASURED" for x in rows)
            if not measured:raise RuntimeError("No acoustic measurements completed")
            return {"status":"MEASUREMENT_COMPLETE_REVIEW_REQUIRED","report":"acoustic/results.json","measured":measured,"failures":sum(x.get("status")=="FAIL" for x in rows)}
        step("Independent new recording quality evaluation",acoustic)
    save("COMPLETED_REVIEW_REQUIRED")
    print("NIGHTSHIFT_LOCAL_SUITE_FINISHED",flush=True)
    return int(any(x["status"]=="FAIL" for x in results))
if __name__=="__main__":sys.exit(main())