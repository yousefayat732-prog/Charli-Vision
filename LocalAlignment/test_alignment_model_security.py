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

class AlignmentExport(unittest.TestCase):
    def test_missing_first_word_never_invents_line_start(self):
        from align_audio import export_alignment
        rows=[{"source_index":2,"word":"second","start":1.0,"end":1.5,"score":0.8},
              {"source_index":3,"word":"next","start":2.0,"end":2.5,"score":0.8}]
        lines,uncertain,good,exported,total=export_alignment(["first second","next"],rows,3)
        self.assertEqual([x["text"] for x in lines],["next"])
        self.assertEqual((uncertain,good,exported,total),([1],2,1,3))
    def test_punctuation_is_not_an_extra_spoken_word(self):
        from align_audio import export_alignment
        rows=[{"source_index":1,"word":"hello","start":0.2,"end":0.5,"score":0.8},
              {"source_index":2,"word":"world","start":0.6,"end":0.9,"score":0.8}]
        lines,uncertain,good,exported,total=export_alignment(["hello - world !"],rows,2)
        self.assertEqual("".join(w["text"] for w in lines[0]["words"]),"hello - world !")
        self.assertEqual((uncertain,good,exported,total),([],2,2,2))
    def test_invalid_scores_and_overlaps_are_not_exported(self):
        from align_audio import export_alignment
        rows=[{"source_index":1,"word":"first","start":0.2,"end":0.8,"score":0.8},
              {"source_index":2,"word":"second","start":0.5,"end":0.9,"score":0.8},
              {"source_index":3,"word":"third","start":1.0,"end":1.3,"score":float("nan")}]
        lines,uncertain,good,exported,total=export_alignment(["first second third"],rows,2)
        self.assertEqual(lines[0]["words"],[])
        self.assertEqual((uncertain,good,exported,total),([1],1,0,3))
    def test_duplicate_index_rejected(self):
        from align_audio import export_alignment
        row={"source_index":1,"word":"first","start":0.2,"end":0.8,"score":0.8}
        with self.assertRaisesRegex(ValueError,"Duplicate alignment index"):
            export_alignment(["first"],[row,row],2)

class IndependentTextCheck(unittest.TestCase):
    def score(self, raw, filtered, expected):
        from align_audio import independent_text_similarity
        calls=[]
        class ASR:
            def transcribe(self, samples, **kwargs):
                self_args=kwargs
                assert "initial_prompt" not in self_args
                calls.append(kwargs["vad_filter"])
                return [types.SimpleNamespace(text=filtered if calls[-1] else raw)],None
        return independent_text_similarity(ASR(), [], [expected], "en"),calls
    def test_strong_match_does_not_repeat(self):
        self.assertEqual(self.score("hello world","wrong","hello world"),(1.0,[False]))
    def test_vad_retry_when_initial_transcript_fails(self):
        self.assertEqual(self.score("wrong","hello world","hello world"),(1.0,[False,True]))
    def test_both_wrong_still_fail(self):
        self.assertEqual(self.score("wrong","unrelated","hello world"),(0.0,[False,True]))

class LocalAudioGuard(unittest.TestCase):
    def test_only_handle_and_allowed_demuxer_reach_av(self):
        from genesis_audio_input import open_local_audio
        from contextlib import contextmanager
        @contextmanager
        def fake_open(stream, **kwargs):
            self.assertEqual(stream.read(), b"test")
            self.assertEqual(kwargs["format"], "mov")
            self.assertEqual(kwargs["options"]["protocol_whitelist"], "file")
            self.assertEqual(kwargs["options"]["enable_drefs"], "0")
            with self.assertRaises(PermissionError):
                kwargs["io_open"]("external", 0, {})
            yield "fake"
        with tempfile.TemporaryDirectory() as root:
            path=pathlib.Path(root)/"audio.m4a"
            path.write_bytes(b"test")
            with patch.dict(sys.modules,{"av":types.SimpleNamespace(open=fake_open)}):
                with open_local_audio(path) as value:
                    self.assertEqual(value,"fake")
    def test_invalid_or_empty_input_never_reaches_av(self):
        from genesis_audio_input import open_local_audio
        with tempfile.TemporaryDirectory() as root:
            unknown=pathlib.Path(root)/"audio.m3u"
            unknown.write_bytes(b"test")
            empty=pathlib.Path(root)/"empty.wav"
            empty.touch()
            with patch.dict(sys.modules,{"av":types.SimpleNamespace()}):
                for path in (unknown,empty):
                    with self.assertRaises(ValueError):
                        with open_local_audio(path):
                            self.fail("unexpected decoder invocation")

class NativeVersionPolicy(unittest.TestCase):
    def test_exact_native_versions(self):
        from genesis_runtime_policy import verify_native_versions
        verify_native_versions((3,54,1),"OpenSSL 3.5.9 29 Sep 2026")
    def test_older_sqlite_rejected(self):
        from genesis_runtime_policy import verify_native_versions
        with self.assertRaisesRegex(RuntimeError,"SQLite"):
            verify_native_versions((3,53,1),"OpenSSL 3.5.9 29 Sep 2026")
    def test_different_tls_build_rejected(self):
        from genesis_runtime_policy import verify_native_versions
        for version in ("OpenSSL 3.5.8","OpenSSL 3.5.10-dev",""):
            with self.assertRaisesRegex(RuntimeError,"TLS"):
                verify_native_versions((3,54,1),version)

if __name__=="__main__":
    unittest.main()
