"""Developer-only: hash official publisher files without loading their contents."""
import hashlib,json,sys,time,urllib.request
from pathlib import Path
models={"en":"wav2vec2_fairseq_base_ls960_asr_ls960.pth",
"de":"wav2vec2_voxpopuli_base_10k_asr_de.pt",
"fr":"wav2vec2_voxpopuli_base_10k_asr_fr.pt",
"es":"wav2vec2_voxpopuli_base_10k_asr_es.pt",
"it":"wav2vec2_voxpopuli_base_10k_asr_it.pt"}
out=Path(sys.argv[1])
manifest={}
for lang,name in models.items():
    u="https://download.pytorch.org/torchaudio/models/"+name
    started=time.monotonic()
    h=hashlib.sha256();size=0
    with urllib.request.urlopen(urllib.request.Request(u,headers={"User-Agent":"CharliVision-model-manifest/12.3"}),timeout=20) as r:
        if r.status!=200 or r.geturl()!=u:raise ValueError("Unexpected response")
        expected=int(r.headers["Content-Length"])
        if not 0<expected<1024**3:raise ValueError("Unexpected size")
        while True:
            block=r.read(1024*1024)
            if not block:break
            h.update(block);size+=len(block)
            if size>expected or time.monotonic()-started>100:raise ValueError("Transfer limit exceeded")
    if size!=expected:raise ValueError("Incomplete download")
    manifest[lang]={"file":name,"size":size,"sha256":h.hexdigest(),"url":u}
    out.write_text(json.dumps(manifest,indent=2,sort_keys=True)+"\n",encoding="utf-8")
    print(lang,size,h.hexdigest(),flush=True)
