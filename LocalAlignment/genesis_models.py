"""Manage only application-pinned Faster Whisper revisions."""
import argparse
import json
import os
import shutil
from pathlib import Path
import sys
os.environ["HF_HUB_DISABLE_TELEMETRY"]="1"
sys.path.insert(0,str(Path(__file__).resolve().parent))
from genesis_model_security import model_info,snapshot,verify_file

MODELS=("tiny.en","tiny","base.en","base","small.en","small","medium","turbo")
def status(p,msg): print(f"PROGRESS\t{p}\t{msg}",flush=True)
def local(model,root):
    try:return snapshot(model,root,verify=False)
    except (OSError,ValueError):return None
def run(a):
    from genesis_runtime_policy import require_runtime
    require_runtime()
    from huggingface_hub import hf_hub_download,scan_cache_dir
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
    info=model_info(a.model)
    repo=info["repo"]
    if a.action=="download":
        files=info["files"]
        total=sum(f["size"] for f in files.values())
        if total<=0 or total>4*1024**3:raise ValueError("Invalid trusted model size")
        try:
            snapshot(a.model,root)
            status(100,"Pinned model already verified")
            return
        except (OSError,ValueError):pass
        if shutil.disk_usage(root).free<total+512*1024**2:raise ValueError("Insufficient disk space")
        done=0
        for filename,entry in files.items():
            status(int(done/total*90),"Download "+filename)
            p=Path(hf_hub_download(repo,filename,revision=info["revision"],cache_dir=root,token=False))
            verify_file(p,entry)
            done+=entry["size"]
        snapshot(a.model,root)
        status(100,"Pinned model files verified")
    elif a.action=="remove":
        cache=scan_cache_dir(root)
        targets=[r.commit_hash for rep in cache.repos if rep.repo_id==repo and rep.repo_type=="model" for r in rep.revisions]
        if targets:cache.delete_revisions(*targets).execute()
        status(100,"Selected model removed")
if __name__=="__main__":
    p=argparse.ArgumentParser()
    p.add_argument("--cache",required=True)
    p.add_argument("--action",choices=["list","download","remove"],required=True)
    p.add_argument("--model",choices=MODELS,default="tiny")
    try:run(p.parse_args())
    except Exception as e:print("ERROR "+type(e).__name__+": "+str(e),file=sys.stderr);sys.exit(1)
