"""Regression for preserving the vendor notice when staging verified DLLs."""
import hashlib,io,os,tempfile,unittest,warnings,zipfile
from pathlib import Path
from genesis_cuda_setup import PACKAGES,NOTICE_HASHES,preserve_license

class CudaLicenseTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.stage=Path(self.temp.name)
        self.name,self.version,_=PACKAGES[0]
        self.member=f"{self.name.replace('-','_')}-{self.version}.dist-info/License.txt"
        self.original=b"Fixture license bytes.\r\n"
        self.hash=hashlib.sha256(self.original).hexdigest()
    def wheel(self,items):
        f=io.BytesIO()
        with warnings.catch_warnings(),zipfile.ZipFile(f,"w") as w:
            warnings.simplefilter("ignore",UserWarning)
            for path,raw in items:w.writestr(path,raw)
        return zipfile.ZipFile(f)
    def test_notice_passes_byte_for_byte(self):
        with self.wheel([(self.member,self.original),("other/LICENSE.txt",b"ignored")]) as w:
            preserve_license(w,self.stage,self.name,self.version,self.hash)
        folder=self.stage/"licenses"
        self.assertEqual(list(folder.iterdir())[0].read_bytes(),self.original)
        self.assertEqual(len(list(folder.iterdir())),1)
    def test_fail_closed_missing_duplicate_modified_oversize_or_traversal(self):
        for entries in [[],[(self.member,self.original)]*2,[(self.member,b"modified")],[(self.member,b"x"*100001)],[("../"+self.member,self.original)]]:
            with self.subTest(entries=len(entries)),self.wheel(entries) as w:
                with self.assertRaises(ValueError):
                    preserve_license(w,self.stage,self.name,self.version,self.hash)
        self.assertFalse((self.stage/"licenses").exists())
    def test_each_pinned_package_has_notice_identity(self):
        self.assertEqual({name for name,_,_ in PACKAGES},set(NOTICE_HASHES))

if __name__=="__main__":unittest.main()