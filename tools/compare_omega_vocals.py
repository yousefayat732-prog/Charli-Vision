"""Compare verified optional vocal isolation on existing independent references."""
import argparse,hashlib,importlib.util,json,os,subprocess,sys,time,wave
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/"LocalAlignment"))
from genesis_runtime_policy import require_runtime
from genesis_vocals import ready,decode_stereo_bounded
require_runtime()
def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--references",type=Path,required=True)
    parser.add_argument("--models",type=Path,required=True)
    parser.add_argument("--out",type=Path,required=True)
    args=parser.parse_args()
    base=args.references.resolve(strict=True);cache=args.models.resolve(strict=True);out=args.out.resolve()
    out.mkdir(parents=True,exist_ok=False)
    if not ready(cache,True):raise ValueError("Pinned vocal checkpoint is not verified")
    spec=importlib.util.spec_from_file_location("metrics",ROOT/"tools"/"nightshift-acoustic.py")
    metrics=importlib.util.module_from_spec(spec);spec.loader.exec_module(metrics)
    import numpy as np
    baseline=json.loads((base/"results.json").read_text(encoding="utf-8"))
    results=[]
    def record(row):
        results.append(row)
        temp=out/"results.tmp"
        temp.write_text(json.dumps(results,indent=2),encoding="utf-8")
        temp.replace(out/"results.json")
        print(json.dumps(row),flush=True)
    def run(argv,log,timeout):
        env=dict(os.environ,HF_HUB_OFFLINE="1",CUDA_VISIBLE_DEVICES="-1")
        with log.open("wb") as stream:
            subprocess.run([sys.executable,"-I",*map(str,argv)],env=env,stdout=stream,stderr=subprocess.STDOUT,check=True,timeout=timeout)
    for name in ("en-01","de-04","es-05"):
        folder=base/name;dst=out/name;dst.mkdir()
        row={"sample":name,"status":"FAIL"}
        try:
            meta=json.loads((folder/"provenance.json").read_text(encoding="utf-8"))
            for f,key in (("source.mp3","source_sha256"),("reference.json","reference_sha256")):
                with (folder/f).open("rb") as stream:
                    if hashlib.file_digest(stream,"sha256").hexdigest()!=meta[key]:raise ValueError("Reference provenance mismatch")
            left,right=decode_stereo_bounded(folder/"source.mp3")
            start=round(meta["offset"]*44100);end=round(meta["end"]*44100)
            if not 0<=start<end<=len(left) or end-start>26*44100:raise ValueError("Invalid reference clip span")
            stereo=dst/"clip-stereo.wav"
            with wave.open(str(stereo),"wb") as w:
                w.setnchannels(2);w.setsampwidth(2);w.setframerate(44100)
                w.writeframes((np.clip(np.stack([left[start:end],right[start:end]],axis=1),-1,1)*32767).astype("<i2").tobytes())
            del left,right
            vocal=dst/"vocals.wav"
            run([ROOT/"LocalAlignment"/"genesis_vocals.py","--cache",cache,"--action","test","--audio",stereo,"--output",vocal,"--threads","4"],dst/"vocal.log",360)
            with wave.open(str(vocal),"rb") as wav:
                if wav.getframerate()!=16000 or abs(wav.getnframes()/16000-(end-start)/44100)>.03:raise ValueError("Vocal timeline length mismatch")
            row["vocal_verified"]=True
            ref=json.loads((folder/"reference.json").read_text(encoding="utf-8"))
            for stage in ("asr","ctc"):
                try:
                    output=dst/(stage+".json")
                    if stage=="asr":
                        argv=[ROOT/"LocalAlignment"/"genesis_transcribe.py","--audio",vocal,"--output",output,"--cache",cache,"--language",name[:2],"--model","small","--device","cpu","--profile","Balanced","--separation","off"]
                    else:
                        argv=[ROOT/"LocalAlignment"/"align_audio.py","--audio",vocal,"--lyrics",folder/"lyrics.txt","--output",output,"--cache",cache,"--language",name[:2]]
                    run(argv,dst/(stage+".log"),300)
                    result=metrics.evaluate(ref,json.loads(output.read_text(encoding="utf-8")))
                    original=next((x for x in baseline if x.get("sample")==name and x.get("stage")==("small" if stage=="asr" else "ctc") and x.get("status")=="MEASURED"),None)
                    row[stage]={"status":"MEASURED","original":original,"isolated":result}
                except Exception as exc:row[stage]={"status":"FAIL","error":str(exc)}
            row["status"]="MEASUREMENT_COMPLETE_REVIEW_REQUIRED"
        except Exception as exc:row["error"]=str(exc)
        record(row)
    return int(any(x["status"]=="FAIL" for x in results))
if __name__=="__main__":sys.exit(main())
