"""Bounded local CTC forced alignment using TorchAudio's supported API.

No WhisperX/Transformers runtime or arbitrary checkpoint deserialization.
Timing is derived from model emissions, not text length.
"""
import math,re,unicodedata

def prepare_targets(lines,labels):
    """Preserve source text/index while normalizing only equivalent glyphs."""
    if not labels or labels[0]!="-":raise ValueError("Unexpected CTC blank label")
    dictionary={c:i for i,c in enumerate(labels)}
    targets=[];words=[];source_index=0
    separator=dictionary.get("|")
    for line in lines:
        for token in re.findall(r"\S+",line):
            # Lowercase rather than casefold: the German acoustic vocabulary
            # contains sharp s, whose casefold would incorrectly force two s.
            canonical=unicodedata.normalize("NFC",token).lower().replace("\u2019","'").replace("\u02bc","'")
            if not any(unicodedata.category(c)[0] in "LN" for c in canonical):continue
            source_index+=1
            chars=[c for c in canonical if unicodedata.category(c)[0] in "LN" or c=="'" and c in dictionary]
            if not chars or any(c not in dictionary or dictionary[c]==0 for c in chars):continue
            if targets and separator is not None:targets.append(separator)
            begin=len(targets)
            targets.extend(dictionary[c] for c in chars)
            words.append((token,begin,len(targets),source_index))
    if not words or len(targets)>20000:raise ValueError("No compatible transcript tokens or transcript too long")
    return targets,words


def align_words(samples,lines,model,labels):
    import torch
    import torchaudio.functional as F
    targets,words=prepare_targets(lines,labels)
    # These pinned Wav2Vec2 base bundles have a 320-sample stride, 400-sample
    # receptive field. Use overlapping chunks to bound attention memory.
    stride=320;field=400;core=24*16000;context=16000
    waveform=torch.as_tensor(samples,dtype=torch.float32)
    n=waveform.numel()
    emissions=[];centers=[]
    with torch.inference_mode():
        for start in range(0,n,core):
            end=min(n,start+core)
            left=max(0,start-context);right=min(n,end+context)
            if right-left<field:continue
            logits,_=model(waveform[left:right].unsqueeze(0))
            count=logits.shape[1]
            expected=(right-left-field)//stride+1
            if count!=expected:raise ValueError("Unexpected alignment frame geometry")
            positions=left+torch.arange(count)*stride+(field-1)/2
            mask=(positions>=start)&(positions<end)
            emissions.append(logits[:,mask,:].log_softmax(-1))
            centers.extend(positions[mask].tolist())
        if not emissions:raise ValueError("No CTC emissions")
        logits=torch.cat(emissions,dim=1).contiguous()
        if logits.size(1)*len(targets)>60000000:raise ValueError("Alignment complexity limit exceeded")
        if logits.size(2)!=len(labels):raise ValueError("Unexpected CTC label count")
        target=torch.tensor([targets],dtype=torch.int32)
        path,score=F.forced_align(logits,target,blank=0)
        spans=F.merge_tokens(path[0],score[0].exp(),blank=0)
    if [x.token for x in spans]!=targets:raise ValueError("CTC path failed transcript validation")
    result=[]
    duration=n/16000
    for word,begin,end,index in words:
        group=spans[begin:end]
        start=max(0,(centers[group[0].start]-stride/2)/16000)
        finish=min(duration,(centers[group[-1].end-1]+stride/2)/16000)
        confidence=sum(x.score for x in group)/len(group)
        if math.isfinite(confidence) and start<finish:
            result.append({"word":word,"start":start,"end":finish,"score":confidence,"source_index":index})
    return result