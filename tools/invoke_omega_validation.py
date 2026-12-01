"""Repeatable local QA. No production install, trust change, or release publication."""
import argparse, datetime, hashlib, json, os, shutil, subprocess, sys, time, uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", type=Path, required=True)
    parser.add_argument("--candidate", type=Path, help="Reuse an explicitly selected built DLL")
    parser.add_argument("--gui", action="store_true", help="Run visible WPF tests")
    args = parser.parse_args()
    dotnet = args.dotnet.resolve(strict=True)
    if dotnet.name.lower() != "dotnet.exe":
        raise ValueError("Expected dotnet executable")
    run_id = datetime.datetime.now().strftime("%Y%m%d-%H%M%S-") + uuid.uuid4().hex[:8]
    out = ROOT / "OMEGA_FINALITY" / "runs" / run_id
    out.mkdir(parents=True, exist_ok=False)
    slot = "Omega-" + uuid.uuid4().hex[:16]
    profile = Path(os.environ["APPDATA"]) / ("CharliVision-Reconstructed-QA-" + slot)
    env = dict(os.environ, CHARLI_VISION_RECON_QA="1", CHARLI_VISION_QA_SLOT=slot)
    build = Path(os.environ["LOCALAPPDATA"]) / "CharliVision" / "OmegaBuilds" / run_id
    results = []
    def save():
        (out / "results.json").write_text(json.dumps({"profile":slot,"results":results},indent=2),encoding="utf-8")
    def step(name, fn):
        start=time.monotonic()
        result={"name":name}
        try:
            fn()
            result["status"]="PASS"
        except Exception as exc:
            result.update(status="FAIL",error=str(exc))
        result["seconds"]=round(time.monotonic()-start,3)
        results.append(result);save()
        print(name,result["status"],result.get("error",""),flush=True)
        return result["status"]=="PASS"
    def run(argv, log, timeout=180):
        with (out / log).open("wb") as stream:
            subprocess.run([str(x) for x in argv],cwd=ROOT,env=env,stdout=stream,stderr=subprocess.STDOUT,timeout=timeout,check=True)
    def app(arg, report):
        f=profile/report
        if f.exists():raise RuntimeError("Stale result")
        try:
            run([dotnet,candidate,arg],arg[2:]+".stdout.txt")
        finally:
            if f.is_file():shutil.copyfile(f,out/report)
        if not f.is_file():raise RuntimeError("Missing report")
        rows=f.read_text(encoding="utf-8-sig").splitlines()
        if any(x.startswith(("FAIL:","RESULT=FAIL","RESULT=NOT_VERIFIED","RESULT=CLOSED_EARLY","RESULT=INSUFFICIENT")) for x in rows):
            raise RuntimeError("Test reported failure")
        return rows
    if args.candidate:
        candidate=args.candidate.resolve(strict=True)
        built=step("Existing candidate SHA256",lambda:(out/"candidate-sha256.txt").write_text(hashlib.file_digest(candidate.open("rb"),"sha256").hexdigest()))
    else:
        def compile_project():
            run([dotnet,"restore","CharliVision.csproj","-r","win-x64","--locked-mode"],"restore.txt",300)
            run([dotnet,"build","CharliVision.csproj","-c","Release","--no-restore","-warnaserror","-o",build],"build.txt",300)
        built=step("Locked build",compile_project)
        candidate=build/"CharliVision.dll"
    for test in ("test_model_security.py","test_alignment_model_security.py","test_vocal_integrity.py","test_transcription_retry.py","test_model_download_repair.py","test_ctc_unicode.py"):
        # Unit tests intentionally import sibling modules, not actual inference workers.
        step(test,lambda test=test:run([sys.executable,ROOT/"LocalAlignment"/test],test+".txt"))
    step("Installed runtime policy",lambda:run([sys.executable,"-I",ROOT/"LocalAlignment"/"genesis_runtime_policy.py"],"runtime-policy.txt"))
    step("Native functional regression",lambda:run([sys.executable,"-I",ROOT/"tools"/"Test-GenesisNativeRuntime.py"],"native-smoke.txt"))
    step("Eight local audio formats",lambda:run([sys.executable,"-I",ROOT/"tools"/"Test-GenesisAudioFormats.py"],"audio-formats.txt"))
    def audit():
        run([dotnet,"list","CharliVision.csproj","package","--vulnerable","--include-transitive","--no-restore"],"nuget-audit.txt")
        # A query success is not a vulnerability clearance. Preserve raw report.
    step("NuGet audit query completed",audit)
    if built:
        def self_test():
            rows=app("--self-test","self-test.txt")
            if sum(x.startswith("PASS:") for x in rows)<181:
                raise RuntimeError("Self-test count regressed")
        step("Application self tests",self_test)
        if args.gui:
            step("Settings WPF regression",lambda:app("--v4-window-qa","v4-window-qa.txt"))
            step("Overlay WPF regression",lambda:app("--v6-overlay-qa","v6-overlay-qa.txt"))
    print("REPORT="+str(out),flush=True)
    return int(any(x["status"]=="FAIL" for x in results))
if __name__=="__main__":
    sys.exit(main())