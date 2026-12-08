"""Official TorchAudio checkpoints, verified before deserialization.
Uses public model construction APIs plus the pinned TorchAudio bundle configuration.
"""
import hashlib,json,os,tempfile,urllib.request
from pathlib import Path
from genesis_model_security import verify_file

MANIFEST=Path(__file__).with_name("alignment-model-manifest.json")
BUNDLES={"en":"WAV2VEC2_ASR_BASE_960H","de":"VOXPOPULI_ASR_BASE_10K_DE",
         "fr":"VOXPOPULI_ASR_BASE_10K_FR","es":"VOXPOPULI_ASR_BASE_10K_ES",
         "it":"VOXPOPULI_ASR_BASE_10K_IT"}
def entry_for(language):
    entries=json.loads(MANIFEST.read_text(encoding="utf-8"))
    entry=entries.get(language)
    if language not in BUNDLES or not entry:raise ValueError("Unapproved alignment language")
    name=entry["file"]
    if Path(name).name!=name or entry["url"]!="https://download.pytorch.org/torchaudio/models/"+name:
        raise ValueError("Invalid trusted alignment metadata")
    if not 0<entry["size"]<=1024**3:raise ValueError("Invalid checkpoint size")
    return entry

def ensure_checkpoint(cache,language):
    entry=entry_for(language)
    root=Path(cache).resolve()/"align-models"
    root.mkdir(parents=True,exist_ok=True)
    if root.resolve()!=root:raise ValueError("Alignment cache redirects outside intended path")
    target=root/entry["file"]
    if target.exists():
        if target.resolve()!=target:raise ValueError("Alignment checkpoint path is redirected")
        verify_file(target,entry)
        return target,entry
    if os.environ.get("CHARLI_GENESIS_OFFLINE") == "1":
        raise ValueError("Pinned offline alignment model is not installed")
    # Fresh download only when the pinned file does not exist. Invalid existing
    # files are rejected and may be repaired explicitly, not silently trusted.
    tmp=None
    try:
        with tempfile.NamedTemporaryFile(dir=root,prefix="align-",suffix=".download",delete=False) as out:
            tmp=Path(out.name);h=hashlib.sha256();size=0
            with urllib.request.urlopen(entry["url"],timeout=30) as r:
                if r.status!=200 or r.geturl()!=entry["url"] or int(r.headers["Content-Length"])!=entry["size"]:
                    raise ValueError("Invalid official checkpoint response")
                while True:
                    data=r.read(1024*1024)
                    if not data:break
                    size+=len(data)
                    if size>entry["size"]:raise ValueError("Oversized checkpoint")
                    out.write(data);h.update(data)
            if size!=entry["size"] or h.hexdigest()!=entry["sha256"]:
                raise ValueError("Checkpoint SHA-256 mismatch")
        if target.exists():verify_file(target,entry)
        else:tmp.replace(target)
        return target,entry
    finally:
        if tmp is not None and tmp.exists():tmp.unlink()

def load_checkpoint(path,entry):
    import torch
    # Use the same handle for validation and tensor-only deserialization.
    with path.open("rb") as stream:
        if os.fstat(stream.fileno()).st_size!=entry["size"] or hashlib.file_digest(stream,"sha256").hexdigest()!=entry["sha256"]:
            raise ValueError("Alignment checkpoint SHA-256 mismatch")
        stream.seek(0)
        state=torch.load(stream,map_location="cpu",weights_only=True)
    if not isinstance(state,dict) or not state or not all(isinstance(k,str) and torch.is_tensor(v) for k,v in state.items()):
        raise ValueError("Invalid tensor-only alignment state")
    return state

def load_model(cache,language):
    import torch
    import torchaudio
    path,entry=ensure_checkpoint(cache,language)
    bundle=getattr(torchaudio.pipelines,BUNDLES[language])
    if bundle._path!=entry["file"] or bundle._model_type!="Wav2Vec2" or bundle._normalize_waveform:
        raise ValueError("Unsupported TorchAudio bundle revision")
    state=load_checkpoint(path,entry)
    axes=set(bundle._remove_aux_axis)
    for name in ("aux.weight","aux.bias"):
        tensor=state[name]
        state[name]=torch.stack([tensor[i] for i in range(tensor.size(0)) if i not in axes])
    model=torchaudio.models.wav2vec2_model(**bundle._params)
    model.load_state_dict(state,strict=True)
    return model.eval(),tuple(label.lower() for label in bundle.get_labels())
