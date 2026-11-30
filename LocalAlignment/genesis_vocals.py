"""Optional local Hybrid Demucs source separation using TorchAudio's official CPU model."""
import argparse
import hashlib
import json
from pathlib import Path
import os
import sys
import time
import urllib.request
import urllib.parse
import shutil
sys.path.insert(0,str(Path(__file__).resolve().parent))

URL="https://download.pytorch.org/torchaudio/models/hdemucs_high_musdbhq_only.pt"
EXPECTED_BYTES=334697255
EXPECTED_SHA256="85ce4420e0852344b816487b4c4bb821bd406376b93bf684b2b76aa56404c46a"
def paths(cache):
    root=Path(cache).resolve()/"genesis-vocals"
    return root/"hdemucs_high_musdbhq_only.pt",root/"receipt.json"
def sha(path):
    with path.open("rb") as f:return hashlib.file_digest(f,"sha256").hexdigest()
def load_pinned_checkpoint(path):
    # Hash and load through the same open handle so a path replacement cannot
    # switch the checkpoint between validation and deserialization.
    import torch
    with path.open("rb") as checkpoint:
        if os.fstat(checkpoint.fileno()).st_size!=EXPECTED_BYTES:raise ValueError("Invalid vocal model size")
        if hashlib.file_digest(checkpoint,"sha256").hexdigest()!=EXPECTED_SHA256:raise ValueError("Vocal model checksum mismatch")
        checkpoint.seek(0)
        state=torch.load(checkpoint,map_location="cpu",weights_only=True)
    if not isinstance(state,dict) or not state or not all(torch.is_tensor(v) for v in state.values()):raise ValueError("Invalid tensor checkpoint")
    return state
def ready(cache,verify=False):
    p,r=paths(cache)
    try:
        rec=json.loads(r.read_text(encoding="utf-8"))
        return p.is_file() and p.stat().st_size==EXPECTED_BYTES and rec.get("url")==URL and rec.get("sha256")==EXPECTED_SHA256 and (
            not verify or sha(p)==EXPECTED_SHA256)
    except (OSError,ValueError):return False
def progress(p,msg):print(f"PROGRESS\t{p}\t{msg}",flush=True)
def install(cache):
    p,r=paths(cache);p.parent.mkdir(parents=True,exist_ok=True)
    if ready(cache,True):progress(100,"Hybrid Demucs model already verified locally");return
    if shutil.disk_usage(p.parent).free<EXPECTED_BYTES+512*1024**2:raise ValueError("Not enough disk")
    tmp=p.with_suffix(".download")
    try:
        h=hashlib.sha256();count=0;last=-1
        with urllib.request.urlopen(URL,timeout=45) as remote,tmp.open("wb") as out:
            if urllib.parse.urlparse(remote.geturl()).hostname!="download.pytorch.org":raise ValueError("Unexpected asset origin")
            if int(remote.headers.get("Content-Length",0))!=EXPECTED_BYTES:raise ValueError("Unexpected model size")
            while True:
                block=remote.read(1024*1024)
                if not block:break
                count+=len(block)
                if count>EXPECTED_BYTES:raise ValueError("Oversized model")
                out.write(block);h.update(block)
                percent=int(count/EXPECTED_BYTES*90)
                if percent!=last and percent%5==0:progress(percent,"Downloading optional vocal model");last=percent
        if count!=EXPECTED_BYTES:raise ValueError("Incomplete asset")
        if h.hexdigest()!=EXPECTED_SHA256:raise ValueError("Vocal model checksum mismatch")
        # Restrict loaded objects; only the pinned vendor model is accepted.
        state=load_pinned_checkpoint(tmp)
        del state
        tmp.replace(p)
        rec=r.with_suffix(".tmp")
        rec.write_text(json.dumps({"url":URL,"bytes":count,"sha256":h.hexdigest(),"verification":"vendor HTTPS + pinned SHA256 + tensor-only load"}),encoding="utf-8")
        rec.replace(r)
        progress(100,"Hybrid Demucs model installed; local checksum recorded")
    finally:
        if tmp.exists():tmp.unlink()
def remove(cache):
    for p in paths(cache):
        if p.is_file() and not p.is_symlink():p.unlink()
    progress(100,"Optional vocal model removed")
def decode_stereo_bounded(audio):
    import av
    import numpy as np
    path=Path(audio).resolve(strict=True)
    from genesis_audio_input import FORMATS
    if path.suffix.lower() not in FORMATS or not 0<path.stat().st_size<=250*1024*1024:
        raise ValueError("Invalid local audio")
    frames=[];count=0
    from genesis_audio_input import open_local_audio
    with open_local_audio(path) as container:
        if not container.streams.audio or (container.duration and container.duration/av.time_base>480):
            raise ValueError("Invalid audio duration")
        resampler=av.audio.resampler.AudioResampler(format="s16p",layout="stereo",rate=44100)
        def append(items):
            nonlocal count
            for item in items:
                x=item.to_ndarray()
                if x.ndim!=2 or x.shape[0]!=2:raise ValueError("Unexpected stereo format")
                count+=x.shape[1]
                if count>480*44100:raise ValueError("Audio exceeds maximum duration")
                frames.append(x.copy())
        for frame in container.decode(audio=0):append(resampler.resample(frame))
        append(resampler.resample(None))
    if count<22050:raise ValueError("Audio is too short")
    mix=np.concatenate(frames,axis=1).astype(np.float32)/32768
    return mix[0],mix[1]
def isolate(audio,cache,threads):
    import torch
    import torchaudio
    import numpy as np

    if not ready(cache):raise ValueError("Install the optional vocal model first")
    torch.set_num_threads(max(1,min(4,threads)))
    left,right=decode_stereo_bounded(audio)
    if left.size!=right.size or not 0<left.size<=480*44100:raise ValueError("Invalid audio duration")
    mix=torch.from_numpy(np.stack([left,right]).astype(np.float32))
    model=torchaudio.models.hdemucs_high(sources=["drums","bass","other","vocals"])
    model.load_state_dict(load_pinned_checkpoint(paths(cache)[0]))
    model.eval()
    ref=mix.mean(0);mu=ref.mean();std=ref.std().clamp_min(1e-6)
    mix=(mix-mu)/std
    n=mix.size(-1);window=8*44100;overlap=44100;step=window-overlap
    result=torch.zeros(n);weight=torch.zeros(n)
    with torch.inference_mode():
        for start in range(0,n,step):
            end=min(start+window,n);chunk=mix[:,start:end];length=end-start
            if length<2*44100:chunk=torch.nn.functional.pad(chunk,(0,2*44100-length))
            out=model(chunk.unsqueeze(0))[0,3,:,:length].mean(0)*std+mu
            gain=torch.ones(length)
            fade=min(overlap,length)
            if start>0:gain[:fade]=torch.linspace(0,1,fade)
            if end<n:gain[-fade:]=torch.minimum(gain[-fade:],torch.linspace(1,0,fade))
            result[start:end]+=out*gain;weight[start:end]+=gain
            progress(min(90,round(end/n*90)),"Separating vocals locally")
            if end==n:break
    out=(result/weight.clamp_min(1e-6)).clamp(-1,1)
    out=torchaudio.functional.resample(out,44100,16000).numpy()
    return out.astype(np.float32)
if __name__=="__main__":
    p=argparse.ArgumentParser();p.add_argument("--cache",required=True);p.add_argument("--action",choices=["install","remove","status","test"],required=True)
    p.add_argument("--audio");p.add_argument("--output");p.add_argument("--threads",type=int,default=4)
    a=p.parse_args()
    try:
        from genesis_runtime_policy import require_runtime
        require_runtime()
        if a.action=="install":install(a.cache)
        elif a.action=="remove":remove(a.cache)
        elif a.action=="status":print("RESULT\t"+json.dumps({"installed":ready(a.cache),"bytes":EXPECTED_BYTES}),flush=True)
        else:
            import wave
            import numpy as np
            start=time.monotonic()
            out=isolate(a.audio,a.cache,a.threads)
            with wave.open(a.output,"wb") as w:
                w.setnchannels(1);w.setsampwidth(2);w.setframerate(16000)
                w.writeframes((np.clip(out,-1,1)*32767).astype("<i2").tobytes())
            print("RESULT\t"+json.dumps({"seconds":len(out)/16000,"elapsed":time.monotonic()-start}),flush=True)
    except Exception as e:print("ERROR "+type(e).__name__+": "+str(e),file=sys.stderr);sys.exit(1)