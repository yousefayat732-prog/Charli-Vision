"""Fresh licensed-recording development comparison of pinned existing workers.

Local QA only. No audio or lyric uploads, no production changes.
"""
import argparse,hashlib,json,math,os,re,statistics,subprocess,sys,time,unicodedata,urllib.request,urllib.parse,wave
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/"LocalAlignment"))
from genesis_runtime_policy import require_runtime
from genesis_model_security import snapshot
from genesis_transcribe import decode_bounded
require_runtime()
REV="e9a8a63e7c828a0a7152c46752de5c24ae65de94"
BASE="https://huggingface.co/datasets/jamendolyrics/jamendolyrics/resolve/"+REV+"/"
def norm(s):return "".join(c for c in unicodedata.normalize("NFC",s).casefold() if unicodedata.category(c)[0] in "LN")
def digest(p):
    with p.open("rb") as f:return hashlib.file_digest(f,"sha256").hexdigest()
def alignment(a,b):
    # Monotonic exact token matching and ordinary Levenshtein edits;
    # reference times are never used to find the match.
    n,m=len(a),len(b);d=[[0]*(m+1) for _ in range(n+1)]
    for i in range(n+1):d[i][0]=i
    for j in range(m+1):d[0][j]=j
    for i in range(1,n+1):
        for j in range(1,m+1):
            d[i][j]=min(d[i-1][j]+1,d[i][j-1]+1,d[i-1][j-1]+(a[i-1]!=b[j-1]))
    i,j=n,m;matches=[];sub=ins=dele=0
    while i or j:
        if i and j and d[i][j]==d[i-1][j-1]+(a[i-1]!=b[j-1]):
            if a[i-1]==b[j-1]:matches.append((i-1,j-1))
            else:sub+=1
            i-=1;j-=1
        elif i and d[i][j]==d[i-1][j]+1:dele+=1;i-=1
        else:ins+=1;j-=1
    return d[n][m],matches[::-1],{"substitutions":sub,"insertions":ins,"deletions":dele}
def stats(values):
    if not values:return {"count":0,"mean_ms":None,"median_ms":None,"p95_ms":None,"max_ms":None}
    values=sorted(values)
    return {"count":len(values),"mean_ms":round(statistics.mean(values),2),"median_ms":round(statistics.median(values),2),"p95_ms":round(values[math.ceil(.95*len(values))-1],2),"max_ms":round(values[-1],2)}
def evaluate(ref,payload):
    actual=[w for l in payload.get("lines",[]) for w in l.get("words",[]) if norm(w.get("text",""))]
    expected=[w for w in ref if norm(w["text"])]
    a=[norm(w["text"]) for w in expected];b=[norm(w["text"]) for w in actual]
    ed,matches,counts=alignment(a,b)
    ce,_,_=alignment("".join(a),"".join(b))
    onset=[];end=[]
    for i,j in matches:
        w=actual[j];r=expected[i]
        if not 0<=w["start_ms"]<w["end_ms"]<=payload["duration_ms"]:raise ValueError("Invalid emitted time span")
        onset.append(abs(w["start_ms"]-r["start"]*1000))
        end.append(abs(w["end_ms"]-r["end"]*1000))
    return {"reference_words":len(a),"output_words":len(b),"exact_matches":len(matches),"matched_coverage":len(matches)/max(1,len(a)),"wer":ed/max(1,len(a)),"cer":ce/max(1,len("".join(a))),**counts,"onset":stats(onset),"end":stats(end),"worker_coverage":payload.get("coverage"),"elapsed_sec":payload.get("elapsed_sec")}
def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reference-dir",type=Path,required=True)
    parser.add_argument("--models",type=Path,required=True)
    parser.add_argument("--runtime",type=Path,required=True)
    parser.add_argument("--report",type=Path,required=True)
    args=parser.parse_args()
    out=args.report.resolve();out.mkdir(parents=True,exist_ok=False)
    local=args.reference_dir.resolve(strict=True);source_cache=args.models.resolve(strict=True)
    qa_cache=args.runtime.resolve(strict=True)/"models"
    rows=[json.loads(line) for line in (local/"metadata.jsonl").open(encoding="utf-8-sig")]
    used={json.loads((local/(name+"-reference.json")).read_text(encoding="utf-8-sig"))["source_path"] for name in ("en","en2","en3","de","es")}
    allowed={"BY","BY-SA","BY-NC","BY-NC-SA"}
    plan=[]
    for lang in ("en","de","es","fr"):
        eligible=[]
        for r in rows:
            license=" ".join(r["license_type"].strip().upper().split()).removeprefix("CC ")
            if r["language"]!=lang or r["file_name"] in used or license not in allowed:continue
            groups=[];group=[]
            for w in r["words"]:
                if norm(w["text"]):group.append(w)
                if w.get("line_end") and group:groups.append(group);group=[]
            if not groups or groups[-1][-1]["end"]>470:continue
            for i,g in enumerate(groups):
                if g[0]["start"]<2:continue
                start=max(0,g[0]["start"]-0.8)
                gs=[]
                for x in groups[i:]:
                    if x[-1]["end"]>start+24:break
                    gs.append(x)
                count=sum(map(len,gs))
                if count<12:continue
                end=min(start+25,gs[-1][-1]["end"]+.8)
                eligible.append((r,license,start,end,gs));break
        eligible.sort(key=lambda t:(("NC" in t[1]),t[0]["file_name"]))
        singers=set()
        for r,license,start,end,gs in eligible:
            if r["artist"] in singers:continue
            singers.add(r["artist"])
            plan.append((r,license,start,end,gs))
            if len(singers)>=2:break
    frozen=[]
    for i,(r,license,start,end,gs) in enumerate(plan):
        frozen.append({"id":f"{r['language']}-{i+1:02}","source":r["file_name"],"artist":r["artist"],"title":r["title"],"license":license,"license_source":"https://huggingface.co/datasets/jamendolyrics/jamendolyrics/blob/"+REV+"/LICENSE","genre":r["genre"],"offset":start,"end":end,"words":sum(map(len,gs))})
    (out/"plan.json").write_text(json.dumps({"scope":"new-track development comparison, not untouched final acceptance","dataset_revision":REV,"local_metadata_sha256":digest(local/"metadata.jsonl"),"items":frozen},indent=2,ensure_ascii=False),encoding="utf-8")
    print("FROZEN_NEW_RECORDINGS",len(plan),flush=True)
    results=[]
    def save(): (out/"results.json").write_text(json.dumps(results,indent=2,ensure_ascii=False),encoding="utf-8")
    def add(row):results.append(row);save();print(json.dumps(row,ensure_ascii=True),flush=True)
    def run(argv,log,timeout):
        with log.open("wb") as stream:
            subprocess.run([str(x) for x in argv],stdout=stream,stderr=subprocess.STDOUT,check=True,timeout=timeout)
    snapshot("small",source_cache/"asr-models")
    medium=False
    try:
        # Official existing manifest pins the exact revision and every file digest.
        run([sys.executable,"-I",ROOT/"LocalAlignment"/"genesis_models.py","--cache",qa_cache,"--action","download","--model","medium"],out/"medium-download.log",2400)
        snapshot("medium",qa_cache/"asr-models")
        medium=True;add({"stage":"medium model","status":"VERIFIED"})
    except Exception as exc:add({"stage":"medium model","status":"FAIL","error":str(exc)})
    import numpy as np
    for item,(r,license,start,end,gs) in zip(frozen,plan):
        name=item["id"];folder=out/name;folder.mkdir()
        try:
            path=r["file_name"]
            if not re.fullmatch(r"subsets/(en|de|es|fr)/mp3/[^/\\]+\.mp3",path):raise ValueError("Unexpected dataset path")
            url=BASE+urllib.parse.quote(path,safe="/")
            target=folder/"source.mp3"
            for attempt in range(2):
                try:
                    req=urllib.request.Request(url,headers={"User-Agent":"CharliVision local research QA"})
                    with urllib.request.urlopen(req,timeout=40) as response,target.open("wb") as stream:
                        u=urllib.parse.urlparse(response.geturl())
                        if u.scheme!="https" or not (u.hostname=="huggingface.co" or (u.hostname or "").endswith((".huggingface.co",".hf.co"))):raise ValueError("Unexpected dataset redirect")
                        count=0
                        while chunk:=response.read(1024*1024):
                            count+=len(chunk)
                            if count>25*1024*1024:raise ValueError("Recording exceeds size cap")
                            stream.write(chunk)
                    if count<1024:raise ValueError("Empty recording")
                    break
                except (OSError,ValueError):
                    if target.exists():target.unlink()
                    if attempt==1:raise
                    time.sleep(2)
            samples=decode_bounded(target)
            left=round(start*16000);right=round(end*16000)
            if right>len(samples):raise ValueError("Reference extends beyond recording")
            clip=folder/"clip.wav"
            with wave.open(str(clip),"wb") as wav:
                wav.setnchannels(1);wav.setsampwidth(2);wav.setframerate(16000)
                wav.writeframes(np.clip(samples[left:right]*32767,-32768,32767).astype("<i2").tobytes())
            text=folder/"lyrics.txt";text.write_text("\n".join(" ".join(w["text"] for w in g) for g in gs)+"\n",encoding="utf-8")
            refs=[{**w,"start":w["start"]-left/16000,"end":w["end"]-left/16000} for g in gs for w in g]
            ref=folder/"reference.json";ref.write_text(json.dumps(refs,ensure_ascii=False),encoding="utf-8")
            item.update(source_sha256=digest(target),clip_sha256=digest(clip),reference_sha256=digest(ref),source_url=url)
            (folder/"provenance.json").write_text(json.dumps(item,indent=2,ensure_ascii=False),encoding="utf-8")
        except Exception as exc:
            add({"sample":name,"stage":"fixture","status":"FAIL","error":str(exc)});continue
        for model,cache in [("small",source_cache)]+([("medium",qa_cache)] if medium else []):
            result=folder/(model+".json")
            try:
                run([sys.executable,"-I",ROOT/"LocalAlignment"/"genesis_transcribe.py","--audio",clip,"--output",result,"--cache",cache,"--language",r["language"],"--model",model,"--device","cpu","--profile","Balanced","--separation","off"],folder/(model+".log"),240)
                payload=json.loads(result.read_text(encoding="utf-8"))
                add({"sample":name,"language":r["language"],"stage":model,"status":"MEASURED",**evaluate(refs,payload)})
            except Exception as exc:add({"sample":name,"stage":model,"status":"FAIL","error":str(exc)})
        try:
            result=folder/"ctc.json"
            # French checkpoint is downloaded only to the isolated runtime.
            ccache=qa_cache if r["language"]=="fr" else source_cache
            run([sys.executable,"-I",ROOT/"LocalAlignment"/"align_audio.py","--audio",clip,"--lyrics",text,"--output",result,"--cache",ccache,"--language",r["language"]],folder/"ctc.log",300)
            payload=json.loads(result.read_text(encoding="utf-8"))
            add({"sample":name,"language":r["language"],"stage":"ctc","status":"MEASURED",**evaluate(refs,payload)})
        except Exception as exc:add({"sample":name,"stage":"ctc","status":"FAIL","error":str(exc)})
    print("COMPARISON_COMPLETE_REVIEW_REQUIRED",flush=True)
if __name__=="__main__":main()