"""Isolated hardware and GENESIS worker acceptance, no production updates."""
import argparse,hashlib,json,math,os,subprocess,sys,time,uuid
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/"LocalAlignment"))
from genesis_runtime_policy import require_runtime
from genesis_model_security import snapshot
require_runtime()
def main():
    a=argparse.ArgumentParser(description=__doc__)
    a.add_argument("--cache",type=Path,required=True)
    a.add_argument("--audio",type=Path,required=True)
    a.add_argument("--gpu-runtime",type=Path,required=True)
    args=a.parse_args()
    cache=args.cache.resolve(strict=True);audio=args.audio.resolve(strict=True)
    gpu=args.gpu_runtime.resolve(strict=True)
    out=ROOT/"OMEGA_FINALITY"/"hardware-runs"/uuid.uuid4().hex[:12]
    out.mkdir(parents=True,exist_ok=False)
    results=[]
    def save():
        (out/"results.json").write_text(json.dumps(results,indent=2),encoding="utf-8")
    def step(name,fn):
        start=time.monotonic()
        row={"name":name}
        try:row.update(fn() or {});row["status"]="PASS"
        except Exception as exc:row.update(status="FAIL",error=str(exc))
        row["wall_seconds"]=round(time.monotonic()-start,3)
        results.append(row);save();print(json.dumps(row),flush=True)
        return row["status"]=="PASS"
    def digest(p):
        with p.open("rb") as f:return hashlib.file_digest(f,"sha256").hexdigest()
    def verify_gpu():
        manifest=json.loads((gpu/"manifest.json").read_text(encoding="utf-8-sig"))
        if set(manifest)!={p.name for p in gpu.glob("*.dll")}:raise ValueError("DLL inventory mismatch")
        if not {"cublas64_12.dll","cudnn64_9.dll","cudart64_12.dll"}<=set(manifest):raise ValueError("Missing GPU libraries")
        for name,expected in manifest.items():
            f=gpu/name
            if f.resolve()!=f or digest(f)!=expected.lower():raise ValueError("Unverified GPU DLL "+name)
        return {"dlls":len(manifest),"scope":"existing installation receipt, not a new supply-chain audit"}
    verified=step("Existing CUDA DLL receipt integrity",verify_gpu)
    def transcribe(device,model,live=False):
        label=device+"-"+model+("-live" if live else "")
        snapshot(model,cache/"asr-models")
        result=out/(label+".json")
        env=dict(os.environ,HF_HUB_OFFLINE="1",PYTHONUTF8="1")
        if device=="cuda":
            env["PATH"]=str(gpu)+os.pathsep+env.get("PATH","")
        else:env["CUDA_VISIBLE_DEVICES"]=""
        cmd=[sys.executable,"-I",str(ROOT/"LocalAlignment"/"genesis_transcribe.py"),"--audio",str(audio),"--cache",str(cache),"--output",str(result),"--language","en","--model",model,"--device",device,"--profile","Balanced","--separation","off","--threads","4"]
        if live:cmd.append("--live")
        with (out/(label+".log")).open("wb") as stream:
            subprocess.run(cmd,env=env,stdout=stream,stderr=subprocess.STDOUT,check=True,timeout=240)
        obj=json.loads(result.read_text(encoding="utf-8"))
        if obj["device"]!=device or obj["model"]!=model:raise RuntimeError("Unexpected device or model")
        words=[w for line in obj["lines"] for w in line["words"]]
        if len(words)<2 or len(words)!=obj["matched_words"]:raise RuntimeError("Word count mismatch")
        for w in words:
            if not all(math.isfinite(w[k]) for k in ("start_ms","end_ms","score")) or not 0<=w["start_ms"]<w["end_ms"]<=obj["duration_ms"]:raise RuntimeError("Invalid span")
        if live:
            log=(out/(label+".log")).read_text(encoding="utf-8",errors="replace")
            if "LIVE_READY" not in log or "PARTIAL\t" not in log:raise RuntimeError("Missing live events")
        return {"device":device,"model":model,"words":len(words),"duration_ms":obj["duration_ms"],"worker_seconds":obj["elapsed_sec"],"quality":"unverified AI draft"}
    step("CPU tiny inference",lambda:transcribe("cpu","tiny"))
    step("CPU tiny.en inference",lambda:transcribe("cpu","tiny.en"))
    if verified:step("Actual CUDA tiny inference",lambda:transcribe("cuda","tiny"))
    else:results.append({"name":"Actual CUDA tiny inference","status":"SKIPPED"});save()
    step("CPU live event worker",lambda:transcribe("cpu","tiny.en",True))
    print("REPORT="+str(out),flush=True)
    return int(any(x["status"]!="PASS" for x in results))
if __name__=="__main__":sys.exit(main())