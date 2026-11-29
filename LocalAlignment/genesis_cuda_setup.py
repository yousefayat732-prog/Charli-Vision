"""Install pinned NVIDIA runtime DLLs into an app-local directory, never system PATH."""
import hashlib,json,os,pathlib,shutil,sys,urllib.request,zipfile
PACKAGES=[
("nvidia-cublas-cu12","12.6.4.1","9e4fa264f4d8a4eb0cdbd34beadc029f453b3bafae02401e999cf3d5a5af75f8"),
("nvidia-cudnn-cu12","9.4.0.58","cbbc57da0cbab1f7f3a9b7790f702b75c9adb00ee67499e84dba2b458065749b"),
("nvidia-cuda-runtime-cu12","12.6.77","86c58044c824bf3c173c49a2dbc7a6c8b53cb4e4dca50068be0bf64e9dab3f7f")]
def digest(p):
    with p.open("rb") as f:return hashlib.file_digest(f,"sha256").hexdigest()
def main():
    target=pathlib.Path(sys.argv[1]).resolve()
    if target.exists():raise ValueError("Use a new destination")
    stage=target.with_name(target.name+".staging")
    if stage.exists():raise ValueError("Staging directory already exists")
    stage.mkdir(parents=True)
    try:
        receipt={}
        for name,version,expected in PACKAGES:
            with urllib.request.urlopen(f"https://pypi.org/pypi/{name}/{version}/json",timeout=30) as f:meta=json.load(f)
            item=next(x for x in meta["urls"] if x["filename"].endswith("win_amd64.whl"))
            if item["digests"]["sha256"]!=expected or not item["url"].startswith("https://files.pythonhosted.org/"):raise ValueError("Unexpected wheel metadata")
            if shutil.disk_usage(stage).free<item["size"]*3:raise ValueError("Not enough disk")
            p=stage/item["filename"];print("DOWNLOAD",name,flush=True)
            with urllib.request.urlopen(item["url"],timeout=60) as src,p.open("wb") as out:
                count=0
                while chunk:=src.read(1024*1024):
                    count+=len(chunk)
                    if count>item["size"]:raise ValueError("Oversized download")
                    out.write(chunk)
                if count!=item["size"]:raise ValueError("Incomplete download")
            if digest(p)!=expected:raise ValueError("Wheel checksum mismatch")
            with zipfile.ZipFile(p) as z:
                for m in z.infolist():
                    n=pathlib.PurePosixPath(m.filename)
                    if n.suffix.lower()!=".dll" or "bin" not in n.parts:continue
                    if not n.name.isascii() or not n.name.lower().startswith(("cu","nv")):raise ValueError("Unexpected DLL")
                    dest=stage/n.name
                    if dest.exists():raise ValueError("Duplicate DLL")
                    with z.open(m) as src,dest.open("xb") as out:shutil.copyfileobj(src,out)
                    receipt[n.name]=digest(dest)
            p.unlink();print("VERIFIED",name,flush=True)
        if not {"cublas64_12.dll","cudnn64_9.dll"}.issubset(receipt):raise ValueError("Missing GPU libraries")
        (stage/"manifest.json").write_text(json.dumps(receipt,indent=2),encoding="utf-8")
        stage.rename(target);print("GPU_RUNTIME_READY",target,flush=True)
    except BaseException:
        shutil.rmtree(stage,ignore_errors=True)
        raise
if __name__=="__main__":main()
