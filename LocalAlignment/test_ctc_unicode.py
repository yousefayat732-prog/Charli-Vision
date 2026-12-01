import unittest
from genesis_ctc import prepare_targets
from align_audio import normalized, export_alignment


class CanonicalTargets(unittest.TestCase):
    def decode(self,text,labels):
        targets,words=prepare_targets([text],tuple(labels))
        return ["".join(labels[i] for i in targets[begin:end]) for _,begin,end,_ in words],words

    def test_german_sharp_s_and_decomposed_umlaut(self):
        labels="-|grüßedich"
        decoded,words=self.decode("Gru\u0308ße dich",labels)
        self.assertEqual(decoded,["grüße","dich"])
        self.assertEqual(words[0][0],"Gru\u0308ße")
        self.assertEqual([w[3] for w in words],[1,2])
        self.assertEqual(normalized("Gru\u0308ße"),normalized("Grüße"))

    def test_curly_apostrophe_matches_acoustic_label(self):
        decoded,words=self.decode("don\u2019t go","-|dont'g")
        self.assertEqual(decoded,["don't","go"])
        self.assertEqual(words[0][0],"don\u2019t")

    def test_unsupported_punctuation_is_not_unknown_spoken_token(self):
        decoded,words=self.decode("l'amour","-|lamour")
        self.assertEqual(decoded,["lamour"])
        self.assertEqual(words[0][3],1)

    def test_unknown_lexical_token_not_transliterated(self):
        decoded,words=self.decode("abc - ü abc","-|abc")
        self.assertEqual(decoded,["abc","abc"])
        self.assertEqual([w[3] for w in words],[1,3])

    def test_export_preserves_original_decomposed_text(self):
        rows=[{"source_index":1,"word":"Grüße","start":0.1,"end":0.4,"score":.9}]
        lines,_,_,count,total=export_alignment(["Gru\u0308ße"],rows,1)
        self.assertEqual(count,1)
        self.assertEqual(total,1)
        self.assertEqual(lines[0]["words"][0]["text"],"Gru\u0308ße")


if __name__=="__main__":
    unittest.main()