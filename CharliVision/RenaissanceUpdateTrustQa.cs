using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
namespace CharliVision.Renaissance;
internal static class UpdateTrustQa
{
    internal static async Task<int> Run(string package,string output)
    {
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"trust-report.txt")){AutoFlush=true};
        int fails=0;void Check(string n,bool b){log.WriteLine((b?"PASS ":"FAIL ")+n);if(!b)fails++;}
        try{
            using var rsa=RSA.Create(3072);using var wrong=RSA.Create(3072);
            string pem=rsa.ExportSubjectPublicKeyInfoPem(),fp=Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()));
            string hash;using(var f=File.OpenRead(package))hash=Convert.ToHexString(await SHA256.HashDataAsync(f));
            long size=new FileInfo(package).Length;string version="13.1.0-alpha.1",previous="13.0.0-alpha.2";
            string name=Path.GetFileName(package),commit="50eb2a5da3a9c1a898c488a169282e2848eb3dea";
            byte[] Manifest(string id=RenaissanceUpdateTrust.PackageId,string channel=RenaissanceUpdateTrust.Channel,string? ver=null,string? filename=null,long? bytes=null,string? sha=null)=>JsonSerializer.SerializeToUtf8Bytes(new{schema=1,packageId=id,channel,version=ver??version,fileName=filename??name,size=bytes??size,sha256=sha??hash,sourceCommit=commit});
            byte[] Sign(byte[] b)=>rsa.SignData(b,HashAlgorithmName.SHA256,RSASignaturePadding.Pss);
            RenaissanceOffer Verify(byte[] b)=>RenaissanceUpdateTrust.Verify(b,Sign(b),pem,fp,previous);
            void Reject(string desc,Action act){try{act();Check(desc,false);}catch(Exception e)when(e is CryptographicException or InvalidDataException or JsonException or FormatException or ArgumentException or InvalidOperationException){Check(desc,true);}}
            byte[] manifest=Manifest(),sig=Sign(manifest);var offer=Verify(manifest);
            Check("Real package manifest RSA-PSS signature verified with isolated ephemeral test key",offer.Sha256==hash&&offer.Size==size);
            var modified=manifest.ToArray();modified[^2]^=1;
            Reject("Modified manifest rejected",()=>RenaissanceUpdateTrust.Verify(modified,sig,pem,fp,previous));
            Reject("Foreign signing key rejected",()=>RenaissanceUpdateTrust.Verify(manifest,wrong.SignData(manifest,HashAlgorithmName.SHA256,RSASignaturePadding.Pss),pem,fp,previous));
            Reject("Wrong pinned fingerprint rejected",()=>RenaissanceUpdateTrust.Verify(manifest,sig,pem,new string('0',64),previous));
            Reject("Beta trust anchor forbidden",()=>RenaissanceUpdateTrust.Verify(manifest,sig,pem,"DCE415E0098125C0172323B25189D8FAB1562CA6461607F4E7A744534FFA8CC7",previous));
            Reject("Beta package rejected even when signed",()=>Verify(Manifest(id:"CharliVision.Desktop")));
            Reject("Cross-channel update rejected",()=>Verify(Manifest(channel:"stable")));
            Reject("Rollback version rejected",()=>Verify(Manifest(ver:previous)));
            Reject("Same version rejected",()=>RenaissanceUpdateTrust.Verify(manifest,sig,pem,fp,version));
            Reject("Traversal filename rejected",()=>Verify(Manifest(filename:"../"+name)));
            Reject("Oversized signed package rejected",()=>Verify(Manifest(bytes:650000001)));
            Reject("Invalid hash rejected",()=>Verify(Manifest(sha:"invalid")));
            Reject("Duplicate manifest property rejected",()=>Verify(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(manifest)[..^1]+",\"schema\":1}")));
            Check("SemVer ordering alpha.10 > alpha.2, rc > beta, stable > rc",RenaissanceUpdateTrust.Newer("13.1.0-alpha.2","13.1.0-alpha.10")&&RenaissanceUpdateTrust.Newer("13.1.0-beta.3","13.1.0-rc.1")&&RenaissanceUpdateTrust.Newer("13.1.0-rc.2","13.1.0"));
            string stage=Path.Combine(output,"staged");Directory.CreateDirectory(stage);
            async Task RejectStage(string desc,RenaissanceOffer o,Stream input,CancellationToken cancel){
                using(input){try{await RenaissanceUpdateTrust.Stage(o,input,stage,cancel);Check(desc,false);}catch(Exception e)when(e is CryptographicException or InvalidDataException or IOException or OperationCanceledException){Check(desc,true);}}
                Check(desc+" leaves no temporary or accepted file",!Directory.EnumerateFiles(stage).Any());
            }
            await RejectStage("Truncated package rejected",offer,new MemoryStream(new byte[8]),CancellationToken.None);
            await RejectStage("Oversize download rejected",offer with{Size=2},new MemoryStream(new byte[3]),CancellationToken.None);
            await RejectStage("Same length wrong hash rejected",offer with{Size=3},new MemoryStream(new byte[3]),CancellationToken.None);
            using(var cts=new CancellationTokenSource()){cts.Cancel();await RejectStage("Cancelled stage rejected",offer,new MemoryStream(new byte[3]),cts.Token);}
            string staged;using(var input=File.OpenRead(package))staged=await RenaissanceUpdateTrust.Stage(offer,input,stage,CancellationToken.None);
            using(var f=File.OpenRead(staged))Check("Actual full nupkg staged and byte verified",Convert.ToHexString(await SHA256.HashDataAsync(f))==hash);
            using(var input=File.OpenRead(package)){try{await RenaissanceUpdateTrust.Stage(offer,input,stage,CancellationToken.None);Check("Existing staging artifact not overwritten",false);}catch(IOException){Check("Existing staging artifact not overwritten",true);}}
            File.Delete(staged);Check("No leftover downloads after success/failure",!Directory.EnumerateFiles(stage).Any());
            File.WriteAllBytes(Path.Combine(output,"qa-manifest.json"),manifest);File.WriteAllBytes(Path.Combine(output,"qa-manifest.sig"),sig);File.WriteAllText(Path.Combine(output,"qa-public.pem"),pem);
            log.WriteLine("Ephemeral QA trust only, no private key persisted, no production key, no installation or update application. Actual full artifact staged. Not Authenticode or production release.");
        }catch(Exception e){log.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);fails++;}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
