"""Developer-only manifest generator: retrieve trusted upstream metadata at fixed revisions."""
import hashlib,json,sys,urllib.request
from pathlib import Path
from faster_whisper.utils import _MODELS
allowed={"config.json","model.bin","tokenizer.json","vocabulary.txt","vocabulary.json","preprocessor_config.json"}
models=("tiny.en","tiny","base.en","base","small.en","small","medium","turbo")
pinned={"tiny.en":"0d3d19a32d3338f10357c0889762bd8d64bbdeba","tiny":"d90ca5fe260221311c53c58e660288d3deb8d356","small":"536b0662742c02347bc0e980a01041f333bce120"}
def get(url):
    if not url.startswith("https://huggingface.co/"):raise ValueError("Unexpected URL")
    req=urllib.request.Request(url,headers={"User-Agent":"CharliVision-model-manifest/12.3"})
    with urllib.request.urlopen(req,timeout=25) as r:
        return r.read(8*1024*1024+1)
manifest={}
for name in models:
    repo=_MODELS[name]
    suffix="/revision/"+pinned[name] if name in pinned else ""
    info=json.loads(get("https://huggingface.co/api/models/"+repo+suffix+"?blobs=true"))
    revision=info["sha"]
    if name in pinned and revision!=pinned[name]:raise ValueError("Unexpected revision")
    files={}
    for f in info["siblings"]:
        filename=f["rfilename"]
        if filename not in allowed:continue
        size=f["size"]
        if f.get("lfs"):
            digest=f["lfs"]["sha256"]
        else:
            data=get("https://huggingface.co/"+repo+"/resolve/"+revision+"/"+filename)
            if len(data)!=size or hashlib.sha1(f"blob {size}\0".encode()+data).hexdigest()!=f["blobId"]:raise ValueError("Upstream blob mismatch")
            digest=hashlib.sha256(data).hexdigest()
        files[filename]={"size":size,"sha256":digest}
    if not {"config.json","model.bin","tokenizer.json"}.issubset(files):raise ValueError("Missing files "+name)
    manifest[name]={"repo":repo,"revision":revision,"files":files}
    print(name,revision,len(files),flush=True)
Path(sys.argv[1]).write_text(json.dumps(manifest,indent=2,sort_keys=True)+"\n",encoding="utf-8")
