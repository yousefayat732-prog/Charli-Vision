"""Genesis: offline transcription of explicitly selected, authorized local audio."""
import argparse
import importlib.util
import json
import math
import os
from pathlib import Path
import sys
import time

os.environ["HF_HUB_OFFLINE"]="1"
os.environ["HF_HUB_DISABLE_TELEMETRY"]="1"
os.environ["OMP_NUM_THREADS"]="4"
sys.path.insert(0,str(Path(__file__).resolve().parent))

def progress(percent,message):
    print(f"PROGRESS\t{percent}\t{message}",flush=True)

def decode_bounded(audio):
    import av
    import numpy as np
    parts=[]
    count=0
    from genesis_audio_input import open_local_audio
    with open_local_audio(audio) as container:
        if not container.streams.audio:raise ValueError("No audio stream")
        if container.duration and container.duration/av.time_base>480:raise ValueError("Audio must be at most eight minutes")
        resampler=av.audio.resampler.AudioResampler(format="s16",layout="mono",rate=16000)
        def append(frames):
            nonlocal count
            for f in frames:
                a=f.to_ndarray().reshape(-1).copy()
                count+=len(a)
                if count>480*16000:raise ValueError("Audio must be at most eight minutes")
                parts.append(a)
        for frame in container.decode(audio=0):append(resampler.resample(frame))
        append(resampler.resample(None))
    if count<=8000:raise ValueError("Audio is too short")
    return np.concatenate(parts).astype(np.float32)/32768

def model_for(args):
    from genesis_model_security import snapshot
    root=str(Path(args.cache)/"asr-models")
    en=args.language=="en"
    choices={
        "Eco":["tiny.en","tiny"] if en else ["tiny"],
        "Balanced":["base.en","base","tiny.en","tiny"] if en else ["base","tiny"],
        "Maximum Quality":["turbo","medium","small.en","small","base.en","base","tiny.en","tiny"] if en else ["turbo","medium","small","base","tiny"]}
    if args.model!="auto":
        if not en and args.model.endswith(".en"):raise ValueError("English-only model cannot process other languages")
        candidates=[args.model]
    else:candidates=choices[args.profile]
    for name in candidates:
        try:return name,str(snapshot(name,root))
        except Exception:continue
    raise ValueError("No suitable offline model installed. Use Model Manager.")

def recognize(engine,samples,args,live=False,vad=True):
    duration=len(samples)/16000
    detected=None if args.language=="auto" else args.language
    beam={"Eco":1,"Balanced":3,"Maximum Quality":5}[args.profile]
    def stream():
        nonlocal detected
        if not live:
            segments,info=engine.transcribe(samples,language=detected,beam_size=beam,word_timestamps=True,condition_on_previous_text=False,vad_filter=vad)
            detected=info.language
            for segment in segments:yield segment,0.0,duration
            return
        window,overlap=8.0,2.0
        print("LIVE_READY",flush=True)
        clock=time.monotonic()
        start=0.0
        while start<duration:
            end=min(duration,start+window)
            delay=end-(time.monotonic()-clock)
            if delay>0:time.sleep(delay)
            segment_iter,info=engine.transcribe(samples[round(start*16000):round(end*16000)],language=detected,
                beam_size=beam,word_timestamps=True,condition_on_previous_text=False,vad_filter=vad)
            if detected is None:detected=info.language
            for segment in segment_iter:yield segment,start,end if end>=duration else end-overlap/2
            if end>=duration:break
            start=end-overlap
    lines,uncertain=[],[]
    accepted,total,last_end=0,0,0
    scores=[]
    for segment,offset,cutoff in stream():
        if len(lines)>=500:raise ValueError("Too many segments")
        words=[]
        skipped=False
        # Avoid hallucinated segments with high no-speech probability and weak likelihood.
        if getattr(segment,"no_speech_prob",0)>.65 and getattr(segment,"avg_logprob",0)<-.75:continue
        for word in segment.words or []:
            if word.start is None or word.end is None or word.probability is None:continue
            if not all(math.isfinite(v) for v in (word.start,word.end,word.probability)):continue
            start,end=round((word.start+offset)*1000),round((word.end+offset)*1000)
            if not (last_end<=start<end<=round(duration*1000)+100) or end>round(cutoff*1000)+100:continue
            total+=1
            token=word.word
            if word.probability<.35 or not token.strip() or len(token)>120:skipped=True;continue
            if len(words)>=80 or sum(len(w["text"]) for w in words)+len(token)>400:skipped=True;continue
            words.append({"text":token,"start_ms":start,"end_ms":end,"score":float(word.probability)})
            scores.append(float(word.probability))
            last_end=end
        if not words:continue
        text="".join(w["text"] for w in words)
        if skipped or any(w["score"]<.65 for w in words):uncertain.append(len(lines)+1)
        accepted+=len(words)
        lines.append({"text":text,"start_ms":words[0]["start_ms"],"words":words})
        if live:
            print("PARTIAL\t"+json.dumps({"text":text,"start_ms":words[0]["start_ms"],"end_ms":words[-1]["end_ms"],
                "low_confidence":len(lines) in uncertain},ensure_ascii=True),flush=True)
        progress(min(90,25+int(65*min(1,(offset+segment.end)/duration))),"Recognizing words")
    return {"language":detected or "unknown","coverage":accepted/max(1,total),"matched_words":accepted,
        "source_word_count":total,"uncertain_lines":uncertain,"lines":lines,
        "mean_confidence":sum(scores)/len(scores) if scores else 0}

def select_separation(raw,other):
    n=raw["matched_words"];m=other["matched_words"]
    if n<2:return m>=2 and other["mean_confidence"]>=.60
    return m>=max(2,round(n*.8)) and m<=max(n+8,round(n*1.6)) and other["coverage"]>=raw["coverage"]-.05 and other["mean_confidence"]>=raw["mean_confidence"]+.05

def select_sparse_vad_retry(raw,other,duration):
    # Speech-only VAD may discard sustained singing. Require strong model
    # confidence and coverage gains before preferring the unfiltered draft.
    n=raw["matched_words"];m=other["matched_words"]
    return (duration>=12 and n>=2 and n/duration<.25 and
        m>=max(6,n*2) and m<=duration*3.5 and
        other["coverage"]>=raw["coverage"] and
        other["mean_confidence"]>=max(.80,raw["mean_confidence"]+.03))

def run(args):
    from genesis_runtime_policy import require_runtime
    require_runtime()
    audio=Path(args.audio).resolve(strict=True)
    output=Path(args.output).resolve()
    from genesis_audio_input import FORMATS
    if audio.suffix.lower() not in FORMATS:raise ValueError("Unsupported local audio format")
    if output==audio or not 0<audio.stat().st_size<=250*1024*1024:raise ValueError("Invalid input or output")
    import numpy as np
    from faster_whisper import WhisperModel
    progress(5,"Validate local audio")
    samples=decode_bounded(audio)
    duration=len(samples)/16000
    if not np.isfinite(samples).all() or float(np.sqrt(np.mean(samples**2)))<.0003:raise ValueError("No audible signal detected")
    model,model_path=model_for(args)
    progress(15,"Load installed model: "+model)
    engine=WhisperModel(model_path,device=args.device,compute_type="int8",local_files_only=True,
        cpu_threads=min(args.threads,max(1,os.cpu_count() or 1)),num_workers=1)
    progress(25,"Recognize audio locally")
    started=time.monotonic()
    result=recognize(engine,samples,args,args.live)
    if not args.live and result["matched_words"]<2:
        progress(50,"Retry without speech-only VAD for sustained sung vowels")
        result=recognize(engine,samples,args,False,vad=False)
    elif not args.live and args.profile!="Eco" and duration>=12 and result["matched_words"]/duration<.25:
        progress(50,"Check sparse singing without speech-only VAD")
        unfiltered=recognize(engine,samples,args,False,vad=False)
        if select_sparse_vad_retry(result,unfiltered,duration):result=unfiltered
    result["separation"]="not_used"
    if not args.live and args.profile!="Eco" and args.separation!="off" and (
        args.separation=="always" or result["mean_confidence"]<.75 or result["coverage"]<.85 or result["matched_words"]<2):
        try:
            spec=importlib.util.spec_from_file_location("genesis_vocals",Path(__file__).with_name("genesis_vocals.py"))
            vocal=importlib.util.module_from_spec(spec);spec.loader.exec_module(vocal)
            if not vocal.ready(args.cache):raise ValueError("Optional vocal model is not installed")
            progress(90,"Comparing optional isolated vocals")
            isolated=vocal.isolate(audio,args.cache,args.threads)
            # Preserve the original timeline, including resampling rounding.
            if len(isolated)<len(samples):isolated=np.pad(isolated,(0,len(samples)-len(isolated)))
            isolated=isolated[:len(samples)]
            other=recognize(engine,isolated,args,False)
            if select_separation(result,other):
                result=other;result["separation"]="selected_by_confidence_proxy"
            else:result["separation"]="tested_original_retained"
        except Exception as e:
            result["separation"]="unavailable_original_retained"
            progress(90,"Vocal isolation unavailable; original audio result retained: "+str(e)[:200])
    if result["matched_words"]<2 or not result["lines"]:raise ValueError("No sufficiently reliable words detected")
    payload={"engine":"genesis-faster-whisper-transcription-v1","model":model,"model_revision":Path(model_path).name,
        "device":args.device,"profile":args.profile,"duration_ms":round(duration*1000),
        "elapsed_sec":time.monotonic()-started,**result}
    temp=output.with_suffix(".tmp")
    temp.write_text(json.dumps(payload,ensure_ascii=False),encoding="utf-8")
    temp.replace(output)
    progress(100,"AI draft ready for review")

if __name__=="__main__":
    p=argparse.ArgumentParser()
    p.add_argument("--audio",required=True);p.add_argument("--output",required=True);p.add_argument("--cache",required=True)
    p.add_argument("--language",choices=["en","de","fr","es","it","ar","auto"],default="en")
    p.add_argument("--model",choices=["auto","tiny.en","tiny","base.en","base","small.en","small","medium","turbo"],default="auto")
    p.add_argument("--profile",choices=["Eco","Balanced","Maximum Quality"],default="Balanced")
    p.add_argument("--threads",type=int,choices=range(1,5),default=4)
    p.add_argument("--device",choices=["cpu","cuda"],default="cpu")
    p.add_argument("--live",action="store_true")
    p.add_argument("--separation",choices=["off","auto","always"],default="off")
    try:run(p.parse_args())
    except Exception as e:print("ERROR "+type(e).__name__+": "+str(e),file=sys.stderr);sys.exit(1)