import hashlib
import pathlib
import sys
import tempfile
import types
import unittest
from unittest.mock import patch
import genesis_alignment_model as security

class Checkpoints(unittest.TestCase):
    def test_hash_before_deserialization(self):
        with tempfile.TemporaryDirectory() as root:
            path=pathlib.Path(root)/"model.pt"
            raw=b"known checkpoint"
            path.write_bytes(raw)
            entry={"size":len(raw),"sha256":hashlib.sha256(raw).hexdigest()}
            tensor=object()
            def load(stream, **kwargs):
                self.assertEqual(stream.read(),raw)
                self.assertTrue(kwargs["weights_only"])
                return {"tensor":tensor}
            torch=types.SimpleNamespace(load=load,is_tensor=lambda obj: obj is tensor)
            with patch.dict(sys.modules,{"torch":torch}):
                self.assertEqual(security.load_checkpoint(path,entry),{"tensor":tensor})
                path.write_bytes(b"x"*len(raw))
                with self.assertRaisesRegex(ValueError,"SHA-256"):
                    security.load_checkpoint(path,entry)
    def test_manifest(self):
        for language in ("en","de","fr","es","it"):
            entry=security.entry_for(language)
            self.assertRegex(entry["sha256"],r"^[a-f0-9]{64}$")
        with self.assertRaises(ValueError):
            security.entry_for("../unknown")

if __name__=="__main__":
    unittest.main()
