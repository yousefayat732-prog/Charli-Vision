import hashlib
import pathlib
import tempfile
import unittest
from unittest.mock import Mock
from genesis_models import download_verified_file


class VerifiedDownloadTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.root=pathlib.Path(self.temp.name).resolve()
        self.target=self.root/"models--test--repo"/"snapshots"/("a"*40)/"model.bin"
        self.target.parent.mkdir(parents=True)
        self.target.write_bytes(b"evil")
        self.entry={"size":4,"sha256":hashlib.sha256(b"good").hexdigest()}

    def tearDown(self):
        self.temp.cleanup()

    def invoke(self,download):
        return download_verified_file(download,"test/repo","model.bin","a"*40,self.root,self.entry)

    def download(self,content):
        def fake(repo,filename,**kwargs):
            if not kwargs.get("force_download"):
                return self.target
            staging=pathlib.Path(kwargs["cache_dir"])
            self.assertNotEqual(staging,self.root)
            result=staging/"fresh.bin"
            result.write_bytes(content)
            return result
        return Mock(side_effect=fake)

    def test_valid_cache_not_downloaded_again(self):
        self.target.write_bytes(b"good")
        download=self.download(b"evil")
        self.assertEqual(self.invoke(download),self.target)
        self.assertEqual(download.call_count,1)

    def test_same_size_corruption_repaired_in_separate_cache(self):
        download=self.download(b"good")
        self.assertEqual(self.invoke(download),self.target)
        self.assertEqual(self.target.read_bytes(),b"good")
        self.assertEqual(download.call_count,2)
        self.assertTrue(download.call_args.kwargs["force_download"])
        self.assertEqual(download.call_args.kwargs["revision"],"a"*40)
        self.assertFalse(download.call_args.kwargs["token"])
        self.assertEqual(list(self.root.glob("repair-*")),[])

    def test_bad_replacement_fails_closed(self):
        download=self.download(b"evil")
        with self.assertRaisesRegex(ValueError,"SHA-256"):
            self.invoke(download)
        self.assertEqual(self.target.read_bytes(),b"evil")
        self.assertEqual(download.call_count,2)

    def test_unexpected_snapshot_rejected(self):
        outside=self.root/"unexpected.bin"
        outside.write_bytes(b"good")
        with self.assertRaisesRegex(ValueError,"Unexpected pinned"):
            self.invoke(Mock(return_value=outside))


if __name__=="__main__":
    unittest.main()