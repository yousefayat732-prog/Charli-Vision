import hashlib, importlib.util, json, pathlib, sys, tempfile, types
from unittest.mock import patch
source = pathlib.Path(__file__).with_name("genesis_vocals.py")
spec = importlib.util.spec_from_file_location('vocal_integrity_qa', source)
m = importlib.util.module_from_spec(spec); spec.loader.exec_module(m)
m.EXPECTED_BYTES=3; m.EXPECTED_SHA256=hashlib.sha256(b'abc').hexdigest()
class Remote:
    headers={'Content-Length':'3'}
    def __init__(self): self.i=0
    def __enter__(self): return self
    def __exit__(self,*args): pass
    def geturl(self): return m.URL
    def read(self,n):
        if self.i: return b''
        self.i=1; return b'xyz'
with tempfile.TemporaryDirectory() as td:
    p,r=m.paths(td); p.parent.mkdir(parents=True)
    p.write_bytes(b'abc'); r.write_text(json.dumps({'url':m.URL,'sha256':m.EXPECTED_SHA256}))
    assert m.ready(td,True), 'valid model must be accepted'
    p.write_bytes(b'xyz'); r.write_text(json.dumps({'url':m.URL,'sha256':hashlib.sha256(b'xyz').hexdigest()}))
    assert not m.ready(td,True), 'replaced model and forged receipt must be rejected'
    r.write_text(json.dumps({'url':m.URL,'sha256':m.EXPECTED_SHA256}))
    assert not m.ready(td,True), 'tampered model with pinned receipt must be rejected'
    invoked=[]
    fake_torch=types.SimpleNamespace(load=lambda *a,**kw:invoked.append(True),is_tensor=lambda value:True)
    with patch.dict(sys.modules,{'torch':fake_torch}):
        try: m.load_pinned_checkpoint(p)
        except ValueError as ex: assert 'checksum mismatch' in str(ex)
        else: raise AssertionError('tampered checkpoint was loaded')
    assert not invoked, 'tampered checkpoint must be rejected before torch.load'
    with patch.object(m.urllib.request,'urlopen',return_value=Remote()), patch.dict(sys.modules,{'torch':fake_torch}):
        try: m.install(td)
        except ValueError as ex: assert 'checksum mismatch' in str(ex)
        else: raise AssertionError('bad download was accepted')
    assert not invoked, 'bad download must be rejected before torch.load'
print('PASS: valid file accepted; replaced files, forged receipt and corrupt download rejected before loading')
