"""Verify pinned, application-distributed model metadata before local CTranslate2 inference.

Trust anchor: this module and manifest are part of the application package, not the
writable model cache. This is not a sandbox against malicious same-user processes.
"""
import hashlib
import json
import re
from pathlib import Path

MANIFEST=Path(__file__).with_name("asr-model-manifest.json")
REQUIRED={"config.json","model.bin","tokenizer.json"}
ALLOWED=REQUIRED|{"vocabulary.txt","vocabulary.json","preprocessor_config.json"}

def model_info(name):
    entries=json.loads(MANIFEST.read_text(encoding="utf-8"))
    info=entries.get(name)
    if not info or not re.fullmatch(r"[A-Za-z0-9._-]+/[A-Za-z0-9._-]+",info["repo"]) or not re.fullmatch(r"[0-9a-f]{40}",info["revision"]):
        raise ValueError("Unsupported or unpinned model")
    files=info["files"]
    if not REQUIRED.issubset(files) or not set(files).issubset(ALLOWED):
        raise ValueError("Invalid trusted manifest")
    return info

def verify_file(path,entry):
    if not path.is_file() or path.stat().st_size!=entry["size"]:
        raise ValueError("Model file missing or size mismatch: "+path.name)
    with path.open("rb") as stream:
        actual=hashlib.file_digest(stream,"sha256").hexdigest()
    if actual!=entry["sha256"]:raise ValueError("Model SHA-256 mismatch: "+path.name)

def snapshot(name,root,verify=True):
    info=model_info(name)
    root=Path(root).resolve()
    repo=root/("models--"+info["repo"].replace("/","--"))
    target=repo/"snapshots"/info["revision"]
    if not target.is_dir() or target.resolve()!=target:
        raise ValueError("Pinned model not installed or invalid snapshot path: "+name)
    if set(x.name for x in target.iterdir())!=set(info["files"]):
        raise ValueError("Unexpected or missing model files: "+name)
    blobs=repo/"blobs"
    for filename,entry in info["files"].items():
        path=target/filename
        resolved=path.resolve(strict=True)
        if resolved!=path and (not resolved.is_relative_to(blobs) or blobs.resolve()!=blobs):
            raise ValueError("Model file escapes trusted cache: "+filename)
        if verify:verify_file(path,entry)
        elif not path.is_file() or path.stat().st_size!=entry["size"]:
            raise ValueError("Model file missing or size mismatch: "+filename)
    return target
