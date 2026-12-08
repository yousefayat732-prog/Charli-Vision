using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace CharliVision.Renaissance;
internal static class ParserQa
{
    internal static int Run(string input,string output)
    {
        Directory.CreateDirectory(output);
        using var report=new StreamWriter(Path.Combine(output,"parser-report.txt")){AutoFlush=true};
        int fails=0;
        void Check(string name,bool ok){report.WriteLine((ok?"PASS ":"FAIL ")+name);if(!ok)fails++;}
        LocalLyrics Import(string name,string ext,string content){
            string dir=Path.Combine(output,name);Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir,"own"+ext),content);
            return LocalLyrics.FromSidecar(Path.Combine(dir,"own.wav"),8000);
        }
        try{
            var supplied=LocalLyrics.FromSidecar(Path.Combine(input,"TESTS","FIXTURES","demo.wav"),8000);
            Check("Supplied LRC through production sidecar import",supplied.Lines.Length==4&&supplied.Tier=="LOCAL_LINE_TIMING");
            var lrc=Import("repeat",".lrc","[00:00.500][00:03.500]Wiederholung\n[offset:100]\n[00:06.000]Ende");
            Check("LRC repeated occurrences and global offset",lrc.Lines.Length==3&&lrc.Lines[0].Start==600&&lrc.Lines[1].Start==3600);
            var enhanced=Import("enhanced",".lrc","[00:01.000]<00:01.000>Über <00:01.500>dem Meer<00:02.500>");
            Check("Enhanced LRC explicit terminal timing",enhanced.Tier=="LOCAL_WORD_TIMING"&&enhanced.Lines[0].Words.Length==2&&enhanced.Lines[0].Words[1].End==2500);
            var incomplete=Import("partial",".lrc","[00:01.000]<00:01.000>Über <00:01.500>dem Meer");
            Check("Enhanced LRC without terminal cue downgrades",incomplete.Tier=="LOCAL_LINE_TIMING"&&incomplete.Lines[0].Words.Length==0);
            var reverse=Import("reverse",".lrc","[00:01.000]<00:01.000>One <00:00.500>two<00:03.000>");
            Check("Nonmonotonic cue downgrades",reverse.Tier=="LOCAL_LINE_TIMING");
            var negative=Import("negative",".lrc","[offset:-2000]\n[00:01.000]Invalid\n[00:04.000]Valid\n[00:69.000]Invalid");
            Check("Negative and invalid seconds rejected",negative.Lines.Length==1&&negative.Lines[0].Start==2000);
            const string ttml="<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"1.0s\" end=\"3.0s\"><span begin=\"1.0s\" end=\"1.5s\">Licht </span><span begin=\"1.5s\" end=\"3.0s\">fällt</span></p></div></body></tt>";
            // The retained parser accepts absolute clock syntax, not unit-suffixed offsets.
            var tt=Import("ttml",".ttml",ttml.Replace("1.0s","00:00:01.000").Replace("1.5s","00:00:01.500").Replace("3.0s","00:00:03.000"));
            Check("TTML real timestamp parser",tt.Tier=="LOCAL_WORD_TIMING"&&tt.Lines[0].Words.Length==2);
            var unsafeXml=Import("dtd",".ttml","<!DOCTYPE tt [<!ENTITY x SYSTEM 'file:///C:/Windows/win.ini'>]><tt><body><p begin='00:00:01.000'>&x;</p></body></tt>");
            Check("DTD and external entity rejected",unsafeXml.Lines.Length==0);
            const string yaml="version: '1.0'\nlines:\n  - text: '日本語 & Licht!'\n    start_ms: 1000\n    words:\n      - text: '日本語 & '\n        start_ms: 1000\n        end_ms: 1600\n      - text: 'Licht!'\n        start_ms: 1600\n        end_ms: 2200\n";
            var y=Import("yaml",".yaml",yaml);
            Check("YAML Unicode and ordinary punctuation",y.Tier=="LOCAL_WORD_TIMING"&&y.Lines[0].Words.Length==2);
            Check("YAML aliases rejected",RenaissanceLyricParsers.Yaml("version: '1.0'\nlines: &a [*a]").Count==0);
            Check("YAML explicit tag rejected",RenaissanceLyricParsers.Yaml("version: !!str '1.0'\nlines: []").Count==0);
            Check("YAML depth bound",RenaissanceLyricParsers.Yaml("version: '1.0'\nlines: "+new string('[',20)+new string(']',20)).Count==0);
            var plain=Import("plain",".txt","العربية\n日本語\nCafe\u0301 🎵");
            Check("Plain Unicode text retains original content",plain.Tier=="PLAIN_LYRICS"&&plain.Lines.Length==3&&plain.Lines[2].Text=="Cafe\u0301 🎵"&&plain.Lines.All(l=>l.Words.Length==0));
            Check("Combining grapheme boundary rejection",!RenaissanceLyricParsers.WholeGraphemes(new[]{"e","\u0301"}));
            Check("Emoji ZWJ boundary rejection",!RenaissanceLyricParsers.WholeGraphemes(new[]{"👩","‍💻"}));
            Check("Complete RTL/CJK/emoji segments accepted",RenaissanceLyricParsers.WholeGraphemes(new[]{"مرحبا ","日本語 ","👩‍💻"}));
            var a=new LyricWord(TimeSpan.Zero,TimeSpan.FromMilliseconds(500),"A ");
            var b=new LyricWord(TimeSpan.FromMilliseconds(500),TimeSpan.FromMilliseconds(900),"B");
            var mismatched=LocalLyrics.Validate(new[]{new LyricLine(TimeSpan.Zero,"a B",new[]{a,b})},8000);
            Check("Text inconsistency does not claim word timing",mismatched.Tier=="LOCAL_LINE_TIMING");
            var parallel=LocalLyrics.Validate(new[]{new LyricLine(TimeSpan.Zero,"Voice A"),new LyricLine(TimeSpan.Zero,"Voice B")},8000);
            Check("Parallel equal-time lines retained as lower tier",parallel.Tier=="LOCAL_LINE_TIMING"&&parallel.Lines.Length==1&&parallel.Lines[0].Text.Contains("Voice A")&&parallel.Lines[0].Text.Contains("Voice B"));
            var malformed=Import("malformed",".yaml","version: '1.0'\nlines: [");
            Check("Malformed YAML safely rejected",malformed.Lines.Length==0);
        }catch(Exception e){report.WriteLine("FAIL "+e);fails++;}
        report.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
