using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;

namespace CharliVision;

internal static class NamedVisionProfiles
{
    internal sealed record Appearance(bool CoverRotates, bool VinylCenterTransparent, bool VinylRotationEnabled,
        double LyricsSpacing, bool BlackInkTransitions, double BlackInkAccent, double BlackInkGlow,
        double BlackInkLift, double BlackInkContrast, bool WhiteInkTransitions, double WhiteInkAccent,
        double WhiteInkGlow, double WhiteInkLift, double WhiteInkContrast, bool SmartBackgroundContrast=false);
    internal sealed record Document(int Schema, string Name, VisionProfiles.Profile Visual, Appearance Ink);
    private static string Folder(string root)
    {
        string folder = Path.Combine(root, "Profiles");
        Directory.CreateDirectory(folder);
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Profile directory must not be a link.");
        return folder;
    }
    private static string Name(string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 48 || !name.All(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_'))
            throw new ArgumentException("Use 1-48 letters, digits, spaces, hyphens or underscores.");
        return name;
    }
    private static string PathFor(string root, string name) => Path.Combine(Folder(root), "named-" + Name(name) + ".json");
    internal static string[] List(string root) => Directory.EnumerateFiles(Folder(root), "named-*.json")
        .Where(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0)
        .Select(p => Path.GetFileNameWithoutExtension(p).Substring(6)).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToArray();

    private static Document Capture(string name, AppSettings s) => new(1, Name(name), VisionProfiles.Capture(s),
        new(s.CoverRotates,s.VinylCenterTransparent,s.VinylRotationEnabled,s.LyricsSpacing,
        s.BlackInkTransitions,s.BlackInkAccent,s.BlackInkGlow,s.BlackInkLift,s.BlackInkContrast,
        s.WhiteInkTransitions,s.WhiteInkAccent,s.WhiteInkGlow,s.WhiteInkLift,s.WhiteInkContrast,s.SmartBackgroundContrast));
    private static Document Read(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > 65536 || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Invalid profile file.");
        var doc = JsonSerializer.Deserialize<Document>(File.ReadAllText(path));
        if (doc == null || doc.Schema != 1 || doc.Visual == null || doc.Ink == null || doc.Name == null)
            throw new InvalidDataException("Unsupported or incomplete profile.");
        _ = Name(doc.Name);
        return doc;
    }
    private static void Write(string path, Document doc, bool overwrite = false)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked profile.");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true })); File.Move(temp, path, overwrite); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    internal static void Create(string root, string name, AppSettings s) => Write(PathFor(root,name), Capture(name,s));
    internal static void Load(string root,string name,AppSettings s)
    {
        var doc=Read(PathFor(root,name));
        VisionProfiles.Apply(s,doc.Visual);
        var a=doc.Ink;
        s.SmartBackgroundContrast=a.SmartBackgroundContrast;s.CoverRotates=a.CoverRotates;s.VinylCenterTransparent=a.VinylCenterTransparent;s.VinylRotationEnabled=a.VinylRotationEnabled;
        s.LyricsSpacing=Finite(a.LyricsSpacing,0,70,0);
        s.BlackInkTransitions=a.BlackInkTransitions;s.BlackInkAccent=Finite(a.BlackInkAccent,0,1,.72);s.BlackInkGlow=Finite(a.BlackInkGlow,0,1,.38);
        s.BlackInkLift=Finite(a.BlackInkLift,0,1,1);s.BlackInkContrast=Finite(a.BlackInkContrast,0,1,.5);
        s.WhiteInkTransitions=a.WhiteInkTransitions;s.WhiteInkAccent=Finite(a.WhiteInkAccent,0,1,.8);s.WhiteInkGlow=Finite(a.WhiteInkGlow,0,1,.55);
        s.WhiteInkLift=Finite(a.WhiteInkLift,0,1,1);s.WhiteInkContrast=Finite(a.WhiteInkContrast,0,1,.5);
    }
    private static double Finite(double n,double min,double max,double fallback) => double.IsFinite(n) ? Math.Clamp(n,min,max) : fallback;
    internal static void Duplicate(string root,string oldName,string newName) => Write(PathFor(root,newName),Read(PathFor(root,oldName)) with { Name=Name(newName) });
    internal static void Rename(string root,string oldName,string newName)
    {
        string old=PathFor(root,oldName), target=PathFor(root,newName);
        if (string.Equals(old,target,StringComparison.OrdinalIgnoreCase)) throw new IOException("Choose a different profile name.");
        Duplicate(root,oldName,newName);
        File.Delete(old);
    }
    internal static void Export(string root,string name,string destination) => Write(destination,Read(PathFor(root,name)));
    internal static void Import(string root,string source,string name) => Write(PathFor(root,name),Read(source) with { Name=Name(name) });
    internal static void ResetAppearance(AppSettings s)
    {
        var defaults = new AppSettings(); s.SmartBackgroundContrast=false;
        VisionProfiles.Apply(s, VisionProfiles.Capture(defaults));
        s.CoverRotates=defaults.CoverRotates;s.VinylCenterTransparent=defaults.VinylCenterTransparent;s.VinylRotationEnabled=defaults.VinylRotationEnabled;s.LyricsSpacing=defaults.LyricsSpacing;
        s.BlackInkTransitions=true;s.BlackInkAccent=.72;s.BlackInkGlow=.38;s.BlackInkLift=1;s.BlackInkContrast=.5;
        s.WhiteInkTransitions=true;s.WhiteInkAccent=.8;s.WhiteInkGlow=.55;s.WhiteInkLift=1;s.WhiteInkContrast=.5;
    }
}
