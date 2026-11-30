"""OMNISYNC: index only explicitly authorized local music folders. No network."""
import argparse, hashlib, json, os, pathlib, stat
from pathlib import Path
import sys
sys.path.insert(0,str(Path(__file__).resolve().parent))
from genesis_runtime_policy import require_runtime
require_runtime()
import av

EXT={".mp3",".wav",".flac",".m4a",".aac",".ogg",".opus",".wma"}
MAX_FILES=10000
MAX_SIZE=250*1024*1024

def linked(p):
    s=os.lstat(p)
    return stat.S_ISLNK(s.st_mode) or bool(getattr(s,"st_file_attributes",0)&0x400)

def inspect(p,s):
    from genesis_audio_input import open_local_audio
    with open_local_audio(p) as c:
        if not c.streams.audio or c.duration is None:return None
        duration=c.duration/av.time_base
        if not 1<=duration<=480:return None
        meta={k.lower():str(v)[:300] for k,v in {**c.streams.audio[0].metadata,**c.metadata}.items()}
    title=meta.get("title","").strip()
    artist=meta.get("artist","").strip()
    if not title or not artist:return None
    with p.open("rb") as f:sha=hashlib.file_digest(f,"sha256").hexdigest()
    after=p.stat()
    if after.st_size!=s.st_size or after.st_mtime_ns!=s.st_mtime_ns:return None
    return {"Path":str(p),"Title":title,"Artist":artist,"Album":meta.get("album","").strip(),
        "Duration":duration,"Bytes":s.st_size,"ModifiedNs":s.st_mtime_ns,"Sha256":sha,
        "Isrc":meta.get("isrc","").strip()}
def run(a):
    req=json.loads(Path(a.request).read_text(encoding="utf-8-sig"))
    old={x["Path"].casefold():x for x in req.get("Previous",[]) if isinstance(x,dict) and "Path" in x}
    roots=req["Roots"]
    if len(roots)>20:raise ValueError("Too many music folders")
    files=[];seen=set();scanned=0;errors=0;truncated=False
    for raw in roots:
        root=Path(raw)
        if not root.is_absolute() or root==Path(root.anchor) or not root.is_dir() or any(linked(p) for p in [root,*root.parents]):continue
        for base,dirs,names in os.walk(root,followlinks=False):
            dirs[:]=[n for n in dirs if not linked(Path(base)/n)]
            for name in names:
                p=Path(base)/name
                if p.suffix.lower() not in EXT or str(p).casefold() in seen:continue
                seen.add(str(p).casefold())
                scanned+=1
                if scanned>MAX_FILES:truncated=True;break
                try:
                    if linked(p):continue
                    s=p.stat()
                    if not 0<s.st_size<=MAX_SIZE:continue
                    before=old.get(str(p).casefold())
                    if before and before.get("Bytes")==s.st_size and before.get("ModifiedNs")==s.st_mtime_ns:
                        files.append(before)
                    else:
                        result=inspect(p,s)
                        if result:files.append(result)
                except (OSError,ValueError,av.error.FFmpegError):errors+=1
            if truncated:break
        if truncated:break
    out={"Schema":1,"Files":files,"Scanned":min(scanned,MAX_FILES),"Errors":errors,"Truncated":truncated}
    Path(a.output).write_text(json.dumps(out,ensure_ascii=False),encoding="utf-8")
if __name__=="__main__":
    p=argparse.ArgumentParser();p.add_argument("--request",required=True);p.add_argument("--output",required=True)
    run(p.parse_args())
