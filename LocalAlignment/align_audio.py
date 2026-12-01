#!/usr/bin/env python3
"""CHARLI VISION optional offline audio/lyrics forced alignment.

Requires explicit local audio+lyrics files. No Spotify stream access; no audio upload.
Writes only actual word timestamps returned by verified local CTC forced alignment.
"""
from __future__ import annotations
import argparse
import json
import os
import re

import sys
import time
import unicodedata
from difflib import SequenceMatcher
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))

from genesis_audio_input import FORMATS

SUPPORTED_AUDIO = frozenset(FORMATS)
SUPPORTED_TEXT = {".txt", ".lrc"}
MAX_DURATION_SEC = 8 * 60
MAX_AUDIO_BYTES = 250 * 1024 * 1024

def progress(phase: str, percent: int) -> None:
    print("PROGRESS\t" + str(percent) + "\t" + phase, flush=True)

def normalized(value: str) -> str:
    return "".join(c for c in unicodedata.normalize("NFC", value).casefold() if unicodedata.category(c)[0] in "LN")

def lines_from_lyrics(path: Path) -> list[str]:
    if path.stat().st_size > 200_000:
        raise ValueError("Lyrics file too large (>200 KB)")
    raw = path.read_text(encoding="utf-8-sig").replace("\r", "")
    if path.suffix.lower() == ".lrc":
        output = []
        for line in raw.splitlines():
            if re.match(r"^\[(?:ar|ti|al|by|offset):", line, re.IGNORECASE):
                continue
            text = re.sub(r"\[(?:\d{1,3}):\d{2}(?:[.,]\d{1,3})?\]", "", line).strip()
            if text:
                output.append(text)
    else:
        output = [x.strip() for x in raw.splitlines() if x.strip()]
    output = [x for x in output if len(x) <= 300 and normalized(x)]
    if not output or len(output) > 500:
        raise ValueError("No useful lyrics found or too many lines")
    if sum(len(x) for x in output) > 40_000:
        raise ValueError("Lyrics too long")
    return output

def verify_own_lyrics(samples, lines: list[str], language: str, cache: Path) -> float:
    """Independent small local ASR sanity check; a CTC aligner can force wrong text."""
    import gc
    from faster_whisper import WhisperModel
    progress("Prüfe Audio und eigenen Liedtext unabhängig", 19)
    model_id = "tiny.en" if language == "en" else "tiny"
    from genesis_model_security import snapshot
    try:
        verified_model = snapshot("small",cache / "asr-models")
    except (ValueError,OSError):
        verified_model = snapshot(model_id,cache / "asr-models")
    asr = WhisperModel(str(verified_model), device="cpu", compute_type="int8", local_files_only=True,

                       cpu_threads=min(4, max(1, os.cpu_count() or 4)),
                       num_workers=1)
    similarity = independent_text_similarity(asr, samples, lines, language)
    del asr
    gc.collect()
    # Strong mismatch: refuse confident word highlighting, rather than
    # forcing unrelated lyric tokens onto arbitrary audio.
    if similarity < 0.50:
        raise ValueError("Text/Audiodatei stimmen nicht ausreichend überein "
                         "(lokaler Vergleich: "+str(round(similarity, 2))+"). "
                         "Bitte dieselbe Songversion und Sprache auswählen.")
    return round(similarity, 4)

def independent_text_similarity(asr, samples, lines, language):
    expected = [w for w in (normalized(t) for t in " ".join(lines).split()) if w]
    def recognize(vad):
        segments, _ = asr.transcribe(
            samples, language=language, beam_size=5, temperature=0.0,
            condition_on_previous_text=False, vad_filter=vad)
        spoken = " ".join(segment.text for segment in segments
                          if not (getattr(segment, "no_speech_prob", 0) > .65
                                  and getattr(segment, "avg_logprob", 0) < -.75))
        actual = [w for w in (normalized(t) for t in spoken.split()) if w]
        return SequenceMatcher(None, expected, actual, autojunk=False).ratio()
    score = recognize(False)
    if score < .50:
        # Some songs yield better independent speech recognition after VAD.
        # Neither attempt receives the supplied lyrics as an ASR prompt.
        score = max(score, recognize(True))
    return score


def validate_paths(audio: Path, lyrics: Path, output: Path, cache: Path) -> None:
    if audio.suffix.lower() not in SUPPORTED_AUDIO or not audio.is_file():
        raise ValueError("Audio must be an existing supported local audio file")
    if lyrics.suffix.lower() not in SUPPORTED_TEXT or not lyrics.is_file():
        raise ValueError("Lyrics must be an existing local TXT or LRC file")
    if audio.stat().st_size <= 0 or audio.stat().st_size > MAX_AUDIO_BYTES:
        raise ValueError("Audio is empty or larger than 250 MB")
    if output == audio or output == lyrics:
        raise ValueError("Output must be a separate file")
    cache.mkdir(parents=True, exist_ok=True)
    output.parent.mkdir(parents=True, exist_ok=True)

def run(args: argparse.Namespace) -> int:
    from genesis_runtime_policy import require_runtime
    require_runtime()
    audio_path = Path(args.audio).resolve(strict=True)
    text_path = Path(args.lyrics).resolve(strict=True)
    out_path = Path(args.output).resolve()
    cache_path = Path(args.cache).resolve()
    validate_paths(audio_path, text_path, out_path, cache_path)
    if args.language not in ("en", "de", "fr", "es", "it"):
        raise ValueError("Supported language codes: en, de, fr, es, it")
    text_lines = lines_from_lyrics(text_path)
    started = time.monotonic()
    progress("Initialisiere lokale Audio-Engine", 2)
    os.environ["HF_HOME"] = str(cache_path / "huggingface")
    os.environ["TORCH_HOME"] = str(cache_path / "torch")
    os.environ["CUDA_VISIBLE_DEVICES"] = ""
    os.environ["HF_HUB_DISABLE_TELEMETRY"] = "1"
    import torch
    from genesis_transcribe import decode_bounded
    from genesis_alignment_model import load_model
    from genesis_ctc import align_words
    torch.set_num_threads(min(4, max(1, os.cpu_count() or 4)))
    torch.set_num_interop_threads(1)
    progress("Dekodiere lokale Audiodatei", 10)
    samples = decode_bounded(audio_path)
    duration = len(samples) / 16000
    if not 0.5 < duration <= MAX_DURATION_SEC:
        raise ValueError("Audio must be 0.5 to 480 seconds; duration=" + str(round(duration, 1)))
    consistency = verify_own_lyrics(samples, text_lines, args.language, cache_path)
    progress("Lade sprachspezifisches Forced-Alignment-Modell", 40)
    model, labels = load_model(cache_path,args.language)
    progress("Richte Text an den Audiosignalen aus", 60)
    aligned = [
        w for w in align_words(samples,text_lines,model,labels)
        if isinstance(w.get("start"), (int, float))
           and isinstance(w.get("end"), (int, float))
           and w.get("end") >= w.get("start")
    ]
    progress("Prüfe tatsächliche Wort-Zeitstempel", 88)
    lines, uncertain, good, exported, total = export_alignment(text_lines, aligned, duration)
    if not lines or good < 2:
        raise ValueError("No reliable alignment found; check language, text and audio")
    coverage = round(exported / max(1, total), 4)
    payload = {
        "engine": "torchaudio-ctc-forced-alignment",
        "device": "cpu",
        "language": args.language,
        "duration_ms": int(round(duration * 1000)),
        "coverage": coverage,
        "asr_text_consistency": consistency,
        "matched_words": exported,
        "candidate_word_count": good,
        "source_word_count": total,
        "uncertain_lines": uncertain,
        "lines": lines,
        "elapsed_sec": round(time.monotonic() - started, 1),
    }
    tmp = out_path.with_suffix(out_path.suffix + ".tmp")
    tmp.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
    tmp.replace(out_path)
    progress("Fertig: echte Wortzeitstempel gespeichert", 100)
    print("RESULT\t" + str(out_path), flush=True)
    return 0

def export_alignment(text_lines, aligned, duration):
    """Export only measured line starts and complete, ordered word groups."""
    import math
    by_index = {}
    for word in aligned:
        index = word["source_index"]
        if index in by_index:
            raise ValueError("Duplicate alignment index")
        by_index[index] = word
    lines, uncertain = [], []
    good = exported = total = 0
    last_end = 0.0
    for line_no, line in enumerate(text_lines, 1):
        # Punctuation-only tokens have no acoustic span. Attach their text to
        # an adjacent lexical token without counting them as spoken words.
        segments, prefix = [], ""
        for token in re.findall(r"\S+\s*", line):
            if normalized(token):
                segments.append(prefix + token)
                prefix = ""
            elif segments:
                segments[-1] += token
            else:
                prefix += token
        if not segments:
            continue
        words = []
        first_start = None
        for position, token in enumerate(segments):
            total += 1
            word = by_index.get(total)
            if word is None or normalized(word.get("word", "")) != normalized(token):
                continue
            score = float(word.get("score") or 0)
            start, end = float(word["start"]), float(word["end"])
            if not (math.isfinite(score) and 0.20 <= score <= 1.0 and
                    0 <= last_end <= start < end <= duration):
                continue
            last_end = end
            start_ms, end_ms = round(start * 1000), round(end * 1000)
            if start_ms >= end_ms:
                continue
            if position == 0:
                first_start = start_ms
            words.append({"text": token, "start_ms": start_ms,
                          "end_ms": end_ms, "score": round(score, 3)})
            good += 1
        complete = len(words) == len(segments)
        if first_start is not None:
            current = {"text": line, "start_ms": first_start,
                       "words": words if complete else []}
            lines.append(current)
            exported += len(current["words"])
        if not complete:
            uncertain.append(line_no)
    return lines, uncertain, good, exported, total


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Offline alignment with user-owned local audio")
    parser.add_argument("--audio", required=True)
    parser.add_argument("--lyrics", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("--cache", required=True)
    parser.add_argument("--language", default="en")
    config = parser.parse_args()
    try:
        sys.exit(run(config))
    except Exception as exc:
        print("ERROR\t" + type(exc).__name__ + ": " + str(exc), file=sys.stderr, flush=True)
        sys.exit(1)