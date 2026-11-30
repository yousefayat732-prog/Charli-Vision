"""Read-only Velopack preflight. Does not verify cryptographic release signatures."""
import argparse,hashlib,json,re,sys,zipfile
from pathlib import Path,PurePosixPath
def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--feed",type=Path,required=True)
    p.add_argument("--package-id",required=True)
    p.add_argument("--version",required=True)
    p.add_argument("--report",type=Path,required=True)
    a=p.parse_args()
    if not re.fullmatch(r"[A-Za-z0-9._-]+",a.package_id) or not re.fullmatch(r"\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?",a.version):
        raise ValueError("Invalid expected identity")
    feed=a.feed.resolve(strict=True)
    if feed.stat().st_size>262144:raise ValueError("Feed exceeds limit")
    data=json.loads(feed.read_text(encoding="utf-8-sig"))
    assets=data["Assets"]
    if not assets or len(assets)>2:raise ValueError("Unexpected package count")
    kinds=set(); report=[]
    for asset in assets:
        kind=asset["Type"]
        if kind not in ("Full","Delta") or kind in kinds:raise ValueError("Unexpected or duplicate asset type")
        kinds.add(kind)
        expected=f"{a.package_id}-{a.version}-{kind.lower()}.nupkg"
        if asset["PackageId"]!=a.package_id or asset["Version"]!=a.version or asset["FileName"]!=expected:raise ValueError("Package identity mismatch")
        package=feed.parent/expected
        if package.resolve(strict=True)!=package or not 0<package.stat().st_size<=650000000 or package.stat().st_size!=asset["Size"]:
            raise ValueError("Package path or size mismatch")
        with package.open("rb") as f:digest=hashlib.file_digest(f,"sha256").hexdigest()
        if digest.lower()!=asset["SHA256"].lower():raise ValueError("Package hash mismatch")
        native=[]; sensitive=[]; seen=set()
        with zipfile.ZipFile(package) as z:
            for info in z.infolist():
                name=info.filename
                path=PurePosixPath(name)
                folded=name.casefold()
                if path.is_absolute() or ".." in path.parts or "\\" in name or ":" in name or folded in seen:
                    raise ValueError("Unsafe or duplicate archive path")
                seen.add(folded)
                leaf=path.name.lower()
                if leaf.endswith((".dll",".pyd",".exe")):native.append({"path":name,"bytes":info.file_size})
                if leaf.endswith((".pfx",".p12",".key",".kdbx")) or "private" in leaf and leaf.endswith(".pem") or leaf in ("settings.json","alignment-engine.json","omnisync-index.json",".env"):
                    sensitive.append(name)
        if sensitive:raise ValueError("Potential private files in package: "+str(sensitive))
        report.append({"type":kind,"name":expected,"sha256":digest,"native_entries":native})
    if "Full" not in kinds:raise ValueError("Full package required")
    result={"scope":"package identity, SHA256, zip paths and limited filename scan only","signature_file_present":Path(str(feed)+".sig").is_file(),"signature_verified":False,"security_clearance":False,"assets":report,"result":"PREFLIGHT_PASS_NOT_RELEASE_GATE"}
    if a.report.exists():raise ValueError("Refusing to overwrite report")
    a.report.write_text(json.dumps(result,indent=2),encoding="utf-8")
    print("PREFLIGHT_PASS_NOT_RELEASE_GATE",len(report),"packages; signature verification separate",flush=True)
if __name__=="__main__":main()