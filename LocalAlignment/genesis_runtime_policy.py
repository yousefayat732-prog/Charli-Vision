"""Fail closed on unapproved Python dependency versions before model inference."""
import importlib.metadata as md
import re,sys
from pathlib import Path

def canonical(name):return re.sub(r"[-_.]+","-",name).lower()

def expected_versions():
    versions={}
    lock=Path(__file__).with_name("requirements-lock.txt")
    for line in lock.read_text(encoding="utf-8-sig").splitlines():
        fixed=re.match(r"^([a-zA-Z0-9._-]+)==([^\s;\\]+)",line)
        wheel=re.match(r"^(torch|torchaudio) @ https://download-r2\.pytorch\.org/whl/cpu/\1-([0-9.]+)%2Bcpu-cp311-cp311-win_amd64\.whl#sha256=[a-f0-9]{64}",line)
        if fixed:versions[canonical(fixed[1])]=fixed[2]
        elif wheel:versions[canonical(wheel[1])]=wheel[2]+"+cpu"
        elif line.strip() and not line.startswith(("#"," ")):raise ValueError("Invalid locked dependency line")
    if len(versions)!=29 or "torch" not in versions or "torchaudio" not in versions:
        raise ValueError("Incomplete trusted runtime lock")
    return versions

def verify_native_versions(sqlite_version, openssl_version):
    # CPython patch version alone does not identify its bundled native DLLs.
    if sqlite_version != (3,54,1):
        raise RuntimeError("GENESIS requires SQLite 3.54.1 from the approved Python build. Rebuild runtime in Settings.")
    # CPython exposes OpenSSL 3's numeric patch as the fourth tuple member.
    # The canonical loaded-library version string avoids that legacy encoding.
    if openssl_version.split()[1:2] != ["3.5.9"]:
        raise RuntimeError("GENESIS native TLS build differs from the reviewed build. Rebuild runtime in Settings.")


def require_runtime():
    if sys.version_info[:3]!=(3,11,18) or sys.prefix==sys.base_prefix or not sys.flags.isolated:
        raise RuntimeError("GENESIS security update requires the approved Python 3.11.18 environment. Rebuild runtime in Settings.")
    import sqlite3, ssl
    verify_native_versions(sqlite3.sqlite_version_info,ssl.OPENSSL_VERSION)
    expected=expected_versions()
    actual={}
    for d in md.distributions():
        name=canonical(d.metadata["Name"])
        if name in actual:raise RuntimeError("Duplicate runtime distribution: "+name)
        actual[name]=d.version
    if actual!=expected:
        changes=sorted(n for n in actual.keys()|expected.keys() if actual.get(n)!=expected.get(n))
        raise RuntimeError("GENESIS runtime verification failed. Rebuild runtime in Settings: "+", ".join(changes[:8]))
    return True

if __name__=="__main__":
    require_runtime()
    print("RUNTIME_POLICY_OK",flush=True)
