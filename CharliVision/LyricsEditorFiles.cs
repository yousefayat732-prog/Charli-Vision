using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Linq;
using System.Globalization;
using System.Xml.Linq;

namespace CharliVision;

internal static class LyricsEditorFiles
{
    internal sealed record Draft(int Schema,string Mode,string Content);
    private static string DraftPath(string root,string key)
    {
        if(!Regex.IsMatch(key,@"\A[0-9A-F]{24}\z"))throw new ArgumentException("Invalid song key.");
        return Path.Combine(root,"Lyrics","Drafts",key+".json");
    }
    internal static void SaveDraft(string root,string key,string mode,string content)
    {
        if(content.Length>250000 || mode is not ("Word" or "Line" or "Plain"))return;
        string path=DraftPath(root,key);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new IOException("Missing draft directory"));
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {File.WriteAllText(temp,JsonSerializer.Serialize(new Draft(1,mode,content)));File.Move(temp,path,true);}
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
    internal static Draft? LoadDraft(string root,string key)
    {
        string path=DraftPath(root,key);
        if(!File.Exists(path) || new FileInfo(path).Length>1600000)return null;
        try
        {
            var d=JsonSerializer.Deserialize<Draft>(File.ReadAllText(path));
            return d is {Schema:1,Content:not null} && d.Content.Length<=250000 && d.Mode is "Word" or "Line" or "Plain" ? d : null;
        }
        catch (JsonException){return null;}
    }
    internal static void ClearDraft(string root,string key)
    {
        string path=DraftPath(root,key);
        if(File.Exists(path))File.Delete(path);
    }

    internal static LyricResult ImportTtml(string raw)
    {
        var lines=BetterLyricsTtml.Parse(raw);
        if(lines.Count==0 || lines.Count>500)throw new InvalidDataException("No valid TTML timings.");
        bool words=lines.Any(l=>l.Words is {Count:>0});
        return new LyricResult(lines,"Local TTML",true,"Own file",words?"Word":"Line");
    }

    private static string Stamp(TimeSpan t)
    {
        if(t<TimeSpan.Zero || t>TimeSpan.FromHours(3))throw new InvalidDataException("TTML timestamp outside supported range.");
        return t.TotalSeconds.ToString("0.000",CultureInfo.InvariantCulture);
    }
    internal static string ExportTtml(LyricResult result)
    {
        if(!result.Synchronized || result.Lines.Count==0)throw new InvalidDataException("TTML requires synchronized lyrics.");
        XNamespace ns="http://www.w3.org/ns/ttml";
        var div=new XElement(ns+"div");
        foreach(var line in result.Lines)
        {
            var p=new XElement(ns+"p",new XAttribute("begin",Stamp(line.Time)));
            if(line.Words is {Count:>0} words)
            {
                if(words.Any(w=>!w.End.HasValue || w.End<=w.Start || w.Start<line.Time) ||
                    !string.Equals(string.Concat(words.Select(w=>w.Text)).Trim(),line.Text.Trim(),StringComparison.Ordinal))
                    throw new InvalidDataException("Word timings or spacing cannot be exported losslessly as TTML. Export YAML instead.");
                p.SetAttributeValue("end",Stamp(words.Max(w=>w.End.GetValueOrDefault())));
                foreach(var w in words)p.Add(new XElement(ns+"span",new XAttribute("begin",Stamp(w.Start)),new XAttribute("end",Stamp(w.End.GetValueOrDefault())),w.Text));
            }
            else p.Value=line.Text;
            div.Add(p);
        }
        var xml=new XDocument(new XElement(ns+"tt",new XElement(ns+"body",div))).ToString(SaveOptions.DisableFormatting);
        var check=ImportTtml(xml);
        if(check.Lines.Count!=result.Lines.Count || check.Lines.Zip(result.Lines).Any(pair=>pair.First.Time!=pair.Second.Time ||
            pair.First.Text.Trim()!=pair.Second.Text.Trim() || (pair.First.Words?.Count??0)!=(pair.Second.Words?.Count??0)))
            throw new InvalidDataException("TTML roundtrip could not preserve the content.");
        return xml;
    }
}
