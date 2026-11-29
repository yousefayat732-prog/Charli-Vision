"""Manage approved Faster Whisper models, using only public Hugging Face model files."""
import argparse
import hashlib
import json
import os
import shutil
from pathlib import Path
import sys
os.environ["HF_HUB_DISABLE_TELEMETRY"]="1"
from faster_whisper.utils import _MODELS, download_model
from huggingface_hub import HfApi, hf_hub_download, scan_cache_dir
MODELS=("tiny.en","tiny","base.en","base","small.en","small","medium","turbo")
def status(p,msg): print(f"PROGRESS\t{p}\t{msg}",flush=True)
def local(model,root):
    try:
        p=Path(download_model(model,cache_dir=str(root),local_files_only=True,use_auth_token=False))
        if not (p/"model.bin").is_file() or not (p/"config.json").is_file():return None
        return p
    except Exception:return None
def run(a):
    root=Path(a.cache).resolve()/"asr-models"
    root.mkdir(parents=True,exist_ok=True)
    if a.action=="list":
        import ctranslate2 as ct
        models=[]
        for m in MODELS:
            p=local(m,root)
            models.append({"name":m,"installed":p is not None,"bytes":sum(f.stat().st_size for f in p.iterdir() if f.is_file()) if p else 0})
        print("RESULT\t"+json.dumps({"models":models,"free_bytes":shutil.disk_usage(root).free,"logical_cores":os.cpu_count(),"cuda_devices":ct.get_cuda_device_count()}),flush=True)
        return
    repo=_MODELS[a.model]
    if a.action=="download":
        status(0,"Checking public model metadata")
        info=HfApi().model_info(repo,files_metadata=True,token=False,timeout=30)
        allowed={"config.json","model.bin","tokenizer.json","vocabulary.txt","vocabulary.json","preprocessor_config.json"}
        files=[f for f in info.siblings if f.rfilename in allowed]
        if not {"config.json","model.bin","tokenizer.json"}.issubset({f.rfilename for f in files}):raise ValueError("Incomplete model")
        total=sum(f.size or 0 for f in files)
        if total<=0 or total>4*1024**3 or shutil.disk_usage(root).free<total+512*1024**2:raise ValueError("Insufficient disk or invalid model size")
        done=0
        for f in files:
            status(int(done/total*90),"Download "+f.rfilename+f" ({f.size or 0} bytes)")
            p=Path(hf_hub_download(repo,f.rfilename,revision=info.sha,cache_dir=root,token=False))
            if p.stat().st_size!=f.size:raise ValueError("Size mismatch: "+f.rfilename)
            if f.lfs:
                with p.open("rb") as stream: actual=hashlib.file_digest(stream,"sha256").hexdigest()
                if actual!=f.lfs.sha256:raise ValueError("SHA-256 mismatch")
            elif f.blob_id:
                h=hashlib.sha1(f"blob {f.size}\0".encode())
                with p.open("rb") as stream:
                    for block in iter(lambda:stream.read(1024*1024),b""):h.update(block)
                if h.hexdigest()!=f.blob_id:raise ValueError("Git blob hash mismatch")
            else:raise ValueError("No integrity metadata")
            done+=f.size
        # Resolve the pinned snapshot; update the cache's main ref only after verification.
        from huggingface_hub import snapshot_download
        snapshot_download(repo,revision=info.sha,cache_dir=root,allow_patterns=list(allowed),local_files_only=True,token=False)
        refs=root/("models--"+repo.replace("/","--"))/"refs"
        refs.mkdir(parents=True,exist_ok=True)
        temp=refs/"main.genesis.tmp";temp.write_text(info.sha,encoding="ascii");temp.replace(refs/"main")
        if local(a.model,root) is None:raise ValueError("Model not loadable from cache")
        status(100,"Model files verified")
    elif a.action=="remove":
        cache=scan_cache_dir(root)
        targets=[r.commit_hash for rep in cache.repos if rep.repo_id==repo and rep.repo_type=="model" for r in rep.revisions]
        if targets:
            cache.delete_revisions(*targets).execute()
        status(100,"Selected model removed")
if __name__=="__main__":
    p=argparse.ArgumentParser()
    p.add_argument("--cache",required=True)
    p.add_argument("--action",choices=["list","download","remove"],required=True)
    p.add_argument("--model",choices=MODELS,default="tiny")
    try:run(p.parse_args())
    except Exception as e:print("ERROR "+type(e).__name__+": "+str(e),file=sys.stderr);sys.exit(1)
