import hashlib,json,tempfile,unittest,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
import genesis_model_security as guard

class ModelGuardTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.root=Path(self.temp.name).resolve()
        self.manifest=self.root/"trusted.json"
        self.old=guard.MANIFEST
        guard.MANIFEST=self.manifest
        self.repo=self.root/"cache"/"models--Test--Model"
        self.rev="a"*40
        self.target=self.repo/"snapshots"/self.rev
        self.target.mkdir(parents=True)
        files={}
        for name in sorted(guard.REQUIRED):
            data=("valid:"+name).encode()
            (self.target/name).write_bytes(data)
            files[name]={"size":len(data),"sha256":hashlib.sha256(data).hexdigest()}
        self.manifest.write_text(json.dumps({"tiny":{"repo":"Test/Model","revision":self.rev,"files":files}}))
    def tearDown(self):
        guard.MANIFEST=self.old
        self.temp.cleanup()
    def test_valid(self):
        self.assertEqual(guard.snapshot("tiny",self.root/"cache"),self.target)
    def test_same_size_tampering(self):
        f=self.target/"model.bin"
        f.write_bytes(b"x"*f.stat().st_size)
        with self.assertRaisesRegex(ValueError,"SHA-256"):guard.snapshot("tiny",self.root/"cache")
    def test_missing(self):
        (self.target/"tokenizer.json").unlink()
        with self.assertRaises(ValueError):guard.snapshot("tiny",self.root/"cache")
    def test_unexpected(self):
        (self.target/"malicious.py").write_text("raise RuntimeError()")
        with self.assertRaises(ValueError):guard.snapshot("tiny",self.root/"cache")
    def test_ref_untrusted(self):
        refs=self.repo/"refs";refs.mkdir()
        (refs/"main").write_text("../unexpected")
        self.assertEqual(guard.snapshot("tiny",self.root/"cache"),self.target)
    def test_unapproved_name(self):
        with self.assertRaises(ValueError):guard.snapshot("../tiny",self.root/"cache")
    def test_unpinned_revision(self):
        self.target.rename(self.target.with_name("b"*40))
        with self.assertRaises(ValueError):guard.snapshot("tiny",self.root/"cache")
if __name__=="__main__":unittest.main(verbosity=2)
