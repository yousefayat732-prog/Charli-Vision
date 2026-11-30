"""Synthetic negative regression for read-only package preflight."""
import hashlib,json,subprocess,sys,tempfile,zipfile
from pathlib import Path
tool=Path(__file__).with_name("validate_omega_package.py")
with tempfile.TemporaryDirectory() as td:
    root=Path(td); package=root/"CharliVision.Test-1.0.0-full.nupkg"; feed=root/"releases.win.json"
    def prepare(name="lib/net/Example.dll"):
        with zipfile.ZipFile(package,"w") as z:z.writestr(name,b"synthetic test")
        feed.write_text(json.dumps({"Assets":[{"PackageId":"CharliVision.Test","Version":"1.0.0","Type":"Full","FileName":package.name,"Size":package.stat().st_size,"SHA256":hashlib.sha256(package.read_bytes()).hexdigest()}]}),encoding="utf-8")
    def check(label,success,id="CharliVision.Test"):
        report=root/(label+".json")
        result=subprocess.run([sys.executable,"-I",str(tool),"--feed",str(feed),"--package-id",id,"--version","1.0.0","--report",str(report)],capture_output=True,timeout=15)
        assert (result.returncode==0)==success,(label,result.stderr.decode(errors="replace"))
        assert report.exists()==success
        if success:assert not json.loads(report.read_text())["signature_verified"]
        print(label,"PASS",flush=True)
    prepare();check("valid",True);check("wrong-identity",False,"Other")
    with package.open("r+b") as f:f.seek(40);b=f.read(1);f.seek(40);f.write(bytes([b[0]^1]))
    check("same-size-tampering",False)
    prepare("../outside.txt");check("traversal",False)
    prepare("lib/net/release-private.pem");check("private-file",False)
print("5/5 package preflight tests PASS")