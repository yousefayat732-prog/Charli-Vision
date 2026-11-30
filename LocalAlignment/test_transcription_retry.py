import importlib.util
from pathlib import Path
spec=importlib.util.spec_from_file_location('transcription_retry_test',Path(__file__).with_name('genesis_transcribe.py'))
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
def result(words,confidence,coverage):return {'matched_words':words,'mean_confidence':confidence,'coverage':coverage}
raw=result(4,.826,.8);good=result(39,.897,.975)
assert m.select_sparse_vad_retry(raw,good,25), 'strong sparse-singing retry should be accepted'
assert not m.select_sparse_vad_retry(raw,result(39,.70,.975),25), 'low-confidence candidate must be rejected'
assert not m.select_sparse_vad_retry(raw,result(39,.897,.7),25), 'weaker coverage must be rejected'
assert not m.select_sparse_vad_retry(raw,result(100,.897,.975),25), 'implausible word density must be rejected'
assert not m.select_sparse_vad_retry(result(10,.826,.8),good,25), 'non-sparse original must remain'
assert not m.select_sparse_vad_retry(result(0,.0,0),good,25), 'empty detection uses separate fallback'
assert not m.select_sparse_vad_retry(raw,good,10), 'short inputs must not trigger sparse retry'
print('PASS: sparse singing retry rejects weak, implausible and inapplicable alternatives')
