using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace CharliVision.Renaissance;

// Detached RSA-PSS signature authenticates exact manifest bytes; pinned SPKI
// is supplied by a trusted, independently provisioned application configuration.
// The Beta trust anchor and channel are never accepted as Renaissance trust.
internal sealed record RenaissanceOffer(string Version,string FileName,long Size,string Sha256,string SourceCommit);
internal static class RenaissanceUpdateTrust
{
    internal const string PackageId="CharliVision.Renaissance";
    internal const string Channel="renaissance-preview";
    private const long MaximumPackageBytes=650000000;
    private static readonly string[] Fields={"schema","packageId","channel","version","fileName","size","sha256","sourceCommit"};
    internal static RenaissanceOffer Verify(byte[] manifest,byte[] signature,string trustedPublicPem,string pinnedFingerprint,string installedVersion)
    {
        if(manifest.Length is <=0 or >65536||signature.Length is <384 or >1024)throw new InvalidDataException("Invalid signed metadata size.");
        if(!Hex(pinnedFingerprint,64)||pinnedFingerprint.Equals("DCE415E0098125C0172323B25189D8FAB1562CA6461607F4E7A744534FFA8CC7",StringComparison.OrdinalIgnoreCase))throw new CryptographicException("Separate Renaissance trust anchor required.");
        if(trustedPublicPem.Length>16384||trustedPublicPem.Contains("PRIVATE KEY",StringComparison.Ordinal))throw new CryptographicException("Expected public SPKI only.");
        using var rsa=RSA.Create();rsa.ImportFromPem(trustedPublicPem);
        byte[] fp=SHA256.HashData(rsa.ExportSubjectPublicKeyInfo());
        if(rsa.KeySize<3072||!CryptographicOperations.FixedTimeEquals(fp,Convert.FromHexString(pinnedFingerprint)))throw new CryptographicException("Wrong Renaissance trust anchor.");
        if(!rsa.VerifyData(manifest,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pss))throw new CryptographicException("Manifest signature invalid.");
        using var doc=JsonDocument.Parse(manifest,new JsonDocumentOptions{MaxDepth=4});
        var obj=doc.RootElement;
        if(obj.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Expected manifest object.");
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in obj.EnumerateObject())if(!names.Add(p.Name)||!Fields.Contains(p.Name,StringComparer.Ordinal))throw new InvalidDataException("Duplicate or unknown manifest property.");
        if(names.Count!=Fields.Length||obj.GetProperty("schema").GetInt32()!=1)throw new InvalidDataException("Invalid manifest schema.");
        string Read(string k)=>obj.GetProperty(k).GetString()??throw new InvalidDataException("Missing field.");
        if(Read("packageId")!=PackageId||Read("channel")!=Channel)throw new InvalidDataException("Wrong package or channel.");
        string version=Read("version"),name=Read("fileName"),hash=Read("sha256"),commit=Read("sourceCommit");
        long size=obj.GetProperty("size").GetInt64();
        if(!Newer(installedVersion,version)||name!=PackageId+"-"+version+"-"+Channel+"-full.nupkg"||!Hex(hash,64)||!Hex(commit,40)||size is <=0 or >MaximumPackageBytes)throw new InvalidDataException("Invalid update offer.");
        return new(version,name,size,hash.ToUpperInvariant(),commit.ToLowerInvariant());
    }
    private static bool Hex(string s,int n)=>s.Length==n&&s.All(Uri.IsHexDigit);
    private static (Version Core,int Rank,int Number) Parse(string text)
    {
        if(text.Length>64)throw new InvalidDataException("Version length.");
        var match=System.Text.RegularExpressions.Regex.Match(text,@"\A(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:-(alpha|beta|rc)\.([1-9][0-9]{0,8}))?\z",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if(!match.Success)throw new InvalidDataException("Unsupported semantic version.");
        var v=new Version(int.Parse(match.Groups[1].Value),int.Parse(match.Groups[2].Value),int.Parse(match.Groups[3].Value));
        int rank=match.Groups[4].Value switch{"alpha"=>0,"beta"=>1,"rc"=>2,_=>3};
        return(v,rank,match.Groups[5].Success?int.Parse(match.Groups[5].Value):0);
    }
    internal static bool Newer(string current,string target)
    {
        var a=Parse(current);var b=Parse(target);
        return b.Core>a.Core||b.Core==a.Core&&(b.Rank>a.Rank||b.Rank==a.Rank&&b.Number>a.Number);
    }
    // Stage exact bytes using a new file, bounded streaming, atomic rename.
    // No executable is launched by this trust layer.
    internal static async Task<string> Stage(RenaissanceOffer offer,Stream input,string directory,CancellationToken cancel)
    {
        _=Parse(offer.Version);
        if(offer.FileName!=PackageId+"-"+offer.Version+"-"+Channel+"-full.nupkg"||offer.Size is <=0 or >MaximumPackageBytes||!Hex(offer.Sha256,64))throw new InvalidDataException("Invalid staged offer.");
        Directory.CreateDirectory(directory);
        for(DirectoryInfo? info=new(directory);info!=null;info=info.Parent)if((info.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Redirected staging directory.");
        string target=Path.Combine(directory,offer.FileName),temp=Path.Combine(directory,"."+Guid.NewGuid().ToString("N")+".download");
        try{
            using(var h=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous)){
                    long total=0;byte[] b=new byte[65536];int n;
                    while((n=await input.ReadAsync(b.AsMemory(),cancel))>0){
                        total+=n;if(total>offer.Size)throw new InvalidDataException("Oversized package.");
                        h.AppendData(b,0,n);await f.WriteAsync(b.AsMemory(0,n),cancel);
                    }
                    if(total!=offer.Size||!CryptographicOperations.FixedTimeEquals(h.GetHashAndReset(),Convert.FromHexString(offer.Sha256)))throw new CryptographicException("Package hash or size mismatch.");
                    await f.FlushAsync(cancel);f.Flush(true);
                }
            }
            cancel.ThrowIfCancellationRequested();File.Move(temp,target,false);
            return target;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
