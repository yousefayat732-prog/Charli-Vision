using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace CharliVision.Renaissance;
internal static class RenaissanceLyricParsers
{
    private static readonly Regex LineStamp=new(@"\G\[(\d{1,3}):(\d{2})(?:\.(\d{1,3}))?\]",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
    private static readonly Regex WordStamp=new(@"<(\d{1,3}):(\d{2})(?:\.(\d{1,3}))?>",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
    private static readonly Regex Offset=new(@"^\[offset:([+-]?\d{1,6})\]$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
    private static double Stamp(Match m,int offset)
    {
        int seconds=int.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture);
        if(seconds>=60)return -1;
        double ms=(int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)*60+seconds)*1000.0;
        if(m.Groups[3].Success)ms+=int.Parse(m.Groups[3].Value.PadRight(3,'0'),CultureInfo.InvariantCulture);
        return ms+offset;
    }
    internal static IReadOnlyList<LyricLine> Lrc(string raw)
    {
        if(raw.Length>250000)return Array.Empty<LyricLine>();
        var rows=raw.Replace("\r","").Split('\n');if(rows.Length>10000)return Array.Empty<LyricLine>();
        int offset=0;
        foreach(string row in rows){var m=Offset.Match(row.Trim());if(m.Success&&int.TryParse(m.Groups[1].Value,out int n))offset=Math.Clamp(n,-15000,15000);}
        var result=new List<LyricLine>();
        foreach(string row in rows)
        {
            string s=row.Trim();int pos=0;var starts=new List<double>();
            for(int j=0;j<20;j++){var m=LineStamp.Match(s,pos);if(!m.Success)break;double t=Stamp(m,offset);if(t>=0)starts.Add(t);pos=m.Index+m.Length;}
            if(starts.Count==0)continue;
            string body=s[pos..];var stamps=WordStamp.Matches(body);
            string plain=WordStamp.Replace(body,"").Trim();
            if(string.IsNullOrWhiteSpace(plain)||plain.Length>400||plain.Contains('<')||plain.Contains('>'))continue;
            List<LyricWord>? words=null;
            // Each word needs an explicit start AND subsequent timestamp, including
            // an explicit terminal marker; never invent the final duration.
            if(starts.Count==1&&stamps.Count>=2&&stamps.Count<=81&&string.IsNullOrWhiteSpace(body[..stamps[0].Index])&&string.IsNullOrWhiteSpace(body[(stamps[^1].Index+stamps[^1].Length)..]))
            {
                var parsed=new List<LyricWord>();double last=starts[0];bool valid=true;
                for(int i=0;i<stamps.Count-1;i++){
                    var a=stamps[i];var b=stamps[i+1];double start=Stamp(a,offset),end=Stamp(b,offset);
                    string word=body[(a.Index+a.Length)..b.Index];
                    if(start<last||end<=start||string.IsNullOrEmpty(word)){valid=false;break;}
                    parsed.Add(new(TimeSpan.FromMilliseconds(start),TimeSpan.FromMilliseconds(end),word));last=end;
                }
                if(valid&&SameText(string.Concat(parsed.Select(x=>x.Text)),plain))words=parsed;
            }
            foreach(double start in starts){result.Add(new LyricLine(TimeSpan.FromMilliseconds(start),plain,words));if(result.Count>500)return Array.Empty<LyricLine>();}
        }
        return result.OrderBy(x=>x.Time).ToArray();
    }
    internal static bool SameText(string a,string b)=>string.Equals(NormalText(a),NormalText(b),StringComparison.Ordinal);
    private static string NormalText(string text)=>Regex.Replace(text.Normalize(NormalizationForm.FormC),@"\s+"," ").Trim();
    internal static bool WholeGraphemes(IEnumerable<string> words){
        var parts=words.ToArray();string text=string.Concat(parts);
        var boundaries=StringInfo.ParseCombiningCharacters(text).ToHashSet();boundaries.Add(text.Length);
        int i=0;foreach(string part in parts){i+=part.Length;if(!boundaries.Contains(i))return false;}return true;
    }
    internal static IReadOnlyList<LyricLine> Yaml(string raw){
        if(raw.Length>250000)return Array.Empty<LyricLine>();
        try{
            var parser=new Parser(new StringReader(raw));int depth=0,events=0,docs=0;
            while(parser.MoveNext()){
                if(++events>30000)return Array.Empty<LyricLine>();
                var e=parser.Current;
                if(e is AnchorAlias)return Array.Empty<LyricLine>();
                if(e is NodeEvent node&&(!node.Anchor.IsEmpty||!node.Tag.IsEmpty))return Array.Empty<LyricLine>();
                if(e is DocumentStart&&++docs>1)return Array.Empty<LyricLine>();
                if(e is MappingStart or SequenceStart){if(++depth>10)return Array.Empty<LyricLine>();}
                if(e is MappingEnd or SequenceEnd)depth--;
            }
            if(depth!=0||docs!=1)return Array.Empty<LyricLine>();
            return WordLyricsParser.ParseLyricsfile(raw);
        }catch(YamlException){return Array.Empty<LyricLine>();}
    }
}
