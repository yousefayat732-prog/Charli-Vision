"""Actual bounded decoding of every supported local format; synthetic audio only."""
import pathlib, sys, tempfile
sys.path.insert(0,str(pathlib.Path(__file__).resolve().parents[1]/"LocalAlignment"))
from genesis_runtime_policy import require_runtime
require_runtime()
from genesis_audio_input import FORMATS
from genesis_transcribe import decode_bounded
from genesis_vocals import decode_stereo_bounded
from align_audio import validate_paths
import av,numpy as np
formats=[("wav","wav","pcm_s16le"),("mp3","mp3","libmp3lame"),("flac","flac","flac"),("m4a","mp4","aac"),("aac","adts","aac"),("ogg","ogg","libopus"),("opus","ogg","libopus"),("wma","asf","wmav2")]
assert {'.'+x[0] for x in formats}==set(FORMATS)
with tempfile.TemporaryDirectory() as t:
    root=pathlib.Path(t)
    lyrics=root/"own.txt"
    lyrics.write_text("test words",encoding="utf-8")
    for ext,format,codec in formats:
        path=root/("fixture."+ext)
        with av.open(str(path),"w",format=format) as out:
            stream=out.add_stream(codec,rate=48000)
            stream.layout="mono"
            if ext=="wma":stream.bit_rate=128000
            for i in range(24):
                x=(np.sin(np.arange(4000)*2*np.pi*440/48000)*10000).astype(np.int16)[None,:]
                frame=av.AudioFrame.from_ndarray(x,format="s16",layout="mono")
                frame.sample_rate=48000
                for packet in stream.encode(frame):out.mux(packet)
            for packet in stream.encode(None):out.mux(packet)
        validate_paths(path,lyrics,root/"result.json",root/"cache")
        mono=decode_bounded(path)
        left,right=decode_stereo_bounded(path)
        assert 1.8<len(mono)/16000<2.2 and np.isfinite(mono).all()
        assert 1.8<len(left)/44100<2.2 and len(left)==len(right)
        assert np.isfinite(left).all() and np.isfinite(right).all()
        print(ext,"MONO_STEREO_AND_ALIGNMENT_INPUT_PASS",flush=True)
print("8/8 LOCAL AUDIO FORMATS PASS",flush=True)