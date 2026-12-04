using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Formats.Tar;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace CharliVision;

internal static class GenesisRuntimeInstaller
{
    internal sealed class SynchronousProgress(Action<string> write) : IProgress<string> { public void Report(string value) => write(value); }
    private const string UvUrl="https://files.pythonhosted.org/packages/dd/ef/ceeabf3631117f7354787d9fb1ffe943899e59ed4b887a696ed547e47e76/uv-0.13.9-py3-none-win_amd64.whl";
    private const string UvSha="6a44b2ed8111d2f60d2b92627c5dccda3f7ed7570b18ce115e569cd68c28246b";
    private const string PythonUrl="https://github.com/astral-sh/python-build-standalone/releases/download/20261201/cpython-3.11.18%2B20261201-x86_64-pc-windows-msvc-install_only.tar.gz";
    private const string PythonSha="d43c7fd5ee3382cc92cdc4f7de18d075f9d8354565a7d47b2ca8d83ae0750e0d";
    private const long PythonArchiveSize=49086960;
    private static async Task<string> InstallPinnedPythonAsync(string root,CancellationToken token)
    {
        string archive=Path.Combine(root,"python.tar.gz");
        using(var client=new HttpClient{Timeout=TimeSpan.FromMinutes(10)})
        using(var response=await client.GetAsync(PythonUrl,HttpCompletionOption.ResponseHeadersRead,token))
        {
            response.EnsureSuccessStatusCode();
            var uri=response.RequestMessage?.RequestUri;
            if(uri?.Scheme!="https" || (uri.Host!="github.com" && uri.Host!="release-assets.githubusercontent.com" && uri.Host!="objects.githubusercontent.com"))
                throw new IOException("Unexpected Python package origin.");
            if(response.Content.Headers.ContentLength!=PythonArchiveSize)throw new IOException("Unexpected Python archive length.");
            await using var input=await response.Content.ReadAsStreamAsync(token);
            await using var output=new FileStream(archive,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            byte[] buffer=new byte[128*1024];long total=0;int count;
            while((count=await input.ReadAsync(buffer,token))!=0)
            {
                total+=count;
                if(total>PythonArchiveSize)throw new IOException("Oversized Python archive.");
                await output.WriteAsync(buffer.AsMemory(0,count),token);
            }
            if(total!=PythonArchiveSize)throw new IOException("Incomplete Python archive.");
        }
        using(var file=File.OpenRead(archive))
            if(!Convert.ToHexString(await SHA256.HashDataAsync(file,token)).Equals(PythonSha,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Python archive SHA256 mismatch.");
        // The entire vendor archive is pinned; .NET rejects extraction outside the target directory.
        using(var file=File.OpenRead(archive))
        using(var gzip=new GZipStream(file,CompressionMode.Decompress))
            TarFile.ExtractToDirectory(gzip,root,overwriteFiles:false);
        File.Delete(archive);
        string python=Path.Combine(root,"python","python.exe");
        if(!File.Exists(python))throw new IOException("Pinned Python executable missing.");
        return python;
    }
    private static async Task Execute(string exe,string[] args,string root,IProgress<string>? progress,CancellationToken token)
    {
        using var p=new Process();
        var psi=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=root};
        foreach(var a in args)psi.ArgumentList.Add(a);
        psi.Environment["UV_PYTHON_INSTALL_DIR"]=Path.Combine(root,"python");
        psi.Environment["UV_CACHE_DIR"]=Path.Combine(root,"download-cache");
        psi.Environment["UV_NO_CONFIG"]="1";
        psi.Environment["HF_HUB_DISABLE_TELEMETRY"]="1";
        psi.Environment["PYTHONUTF8"]="1";
        psi.Environment["PYTHONNOUSERSITE"]="1";
        p.StartInfo=psi;
        if(!p.Start())throw new IOException("Runtime installer process did not start.");
        using var cancel=token.Register(()=>{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
        async Task<string> Read(System.IO.StreamReader reader)
        {
            string last="";
            while(await reader.ReadLineAsync(token) is string line)
            {
                last=line[..Math.Min(line.Length,350)];
                progress?.Report(last);
            }
            return last;
        }
        try
        {
            var stdout=Read(p.StandardOutput);var stderr=Read(p.StandardError);
            await p.WaitForExitAsync(token);
            var lines=await Task.WhenAll(stdout,stderr);
            if(p.ExitCode!=0)throw new IOException("Runtime installer failed: "+Path.GetFileName(exe)+" "+p.ExitCode+" "+lines[1]);
        }
        finally{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
    }

    internal static Task RunCudaSetup(string python,string root,IProgress<string>? progress,CancellationToken token)
    {
        return Execute(python,new[]{"-I","-B","-u",Path.Combine(AppContext.BaseDirectory,"LocalAlignment","genesis_cuda_setup.py"),root},Path.GetDirectoryName(python)!,progress,token);
    }
    internal static void ActivateConfig(string staged,string config)
    {
        var raw=File.ReadAllText(staged);
        using var j=JsonDocument.Parse(raw);
        foreach(string name in new[]{"python","worker"})
        {
            string path=j.RootElement.GetProperty(name).GetString()??"";
            if(!Path.IsPathFullyQualified(path)||!File.Exists(path))throw new InvalidDataException("Invalid replacement runtime.");
        }
        string cache=j.RootElement.GetProperty("cache").GetString()??"";
        if(!Path.IsPathFullyQualified(cache)||!Directory.Exists(cache))throw new InvalidDataException("Replacement model cache missing.");
        if(File.Exists(config))
            File.Replace(staged,config,config+".rollback-"+Guid.NewGuid().ToString("N"),true);
        else File.Move(staged,config);
    }

    internal static async Task InstallAsync(string root,string config,IProgress<string>? progress,CancellationToken token)
    {
        if(Directory.Exists(root)||File.Exists(root)||File.Exists(config))throw new IOException("Existing runtime and config will not be overwritten.");
        Directory.CreateDirectory(root);
        string source=Path.Combine(AppContext.BaseDirectory,"LocalAlignment");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(45));token=timeout.Token;
        progress?.Report("5%: Download verified uv package");
        string wheel=Path.Combine(root,"uv.zip");
        using(var client=new HttpClient{Timeout=TimeSpan.FromMinutes(5)})
        using(var response=await client.GetAsync(UvUrl,HttpCompletionOption.ResponseHeadersRead,token))
        {
            response.EnsureSuccessStatusCode();
            if(response.RequestMessage?.RequestUri?.Host!="files.pythonhosted.org")throw new IOException("Unexpected package origin.");
            if(response.Content.Headers.ContentLength!=15662317)throw new IOException("Unexpected uv wheel length.");
            using var output=File.Create(wheel);
            await response.Content.CopyToAsync(output,token);
        }
        using(var file=File.OpenRead(wheel))
            if(!Convert.ToHexString(await SHA256.HashDataAsync(file,token)).Equals(UvSha,StringComparison.OrdinalIgnoreCase))throw new IOException("uv SHA256 mismatch.");
        string uv=Path.Combine(root,"uv.exe");
        using(var zip=ZipFile.OpenRead(wheel))
        {
            var entry=zip.Entries.Single(e=>e.Name=="uv.exe");
            if(entry.Length>70000000)throw new IOException("Unexpected uv binary size.");
            entry.ExtractToFile(uv);
        }
        File.Delete(wheel);
        progress?.Report("15%: Install hash-pinned Python build 20261201");
        string basePython=await InstallPinnedPythonAsync(root,token);
        await Execute(basePython,new[]{"-I","-B","-c","import sys,sqlite3,ssl; assert sys.version_info[:3]==(3,11,18) and sqlite3.sqlite_version_info==(3,54,1) and ssl.OPENSSL_VERSION.split()[1:2]==['3.5.10']; print('NATIVE_BUILD_OK')"},root,progress,token);
        string venv=Path.Combine(root,"venv");
        await Execute(uv,new[]{"venv","--python",basePython,"--no-python-downloads","--no-project",venv},root,progress,token);
        string python=Path.Combine(venv,"Scripts","python.exe");
        progress?.Report("30%: Install pinned CPU dependencies");
        string lockText=await File.ReadAllTextAsync(Path.Combine(source,"requirements-lock.txt"),token);
        string installLock=Path.Combine(root,"runtime-lock.txt");
        await File.WriteAllTextAsync(installLock,lockText,token);
        await Execute(uv,new[]{"pip","sync","--python",python,"--require-hashes","--only-binary",":all:","--default-index","https://pypi.org/simple",installLock},root,progress,token);
        progress?.Report("65%: Check engine imports");
        await Execute(python,new[]{"-I","-B","-c","import faster_whisper,ctranslate2,torch,torchaudio; assert hasattr(torchaudio.functional,'forced_align') and hasattr(torchaudio.models,'hdemucs_high'); print('IMPORTS_OK')"},root,progress,token);
        string workers=Path.Combine(root,"workers");Directory.CreateDirectory(workers);
        foreach(string name in new[]{"align_audio.py","genesis_models.py","genesis_transcribe.py","genesis_vocals.py","genesis_cuda_setup.py","genesis_model_security.py","asr-model-manifest.json","genesis_alignment_model.py","genesis_ctc.py","alignment-model-manifest.json","genesis_runtime_policy.py","genesis_audio_input.py","requirements-lock.txt"})
            File.Copy(Path.Combine(source,name),Path.Combine(workers,name));
        await Execute(python,new[]{"-I","-B",Path.Combine(workers,"genesis_runtime_policy.py")},root,progress,token);
        string cache=Path.Combine(root,"models");
        foreach(string model in new[]{"tiny","tiny.en"})
            await Execute(python,new[]{"-I","-B","-u",Path.Combine(workers,"genesis_models.py"),"--cache",cache,"--action","download","--model",model},root,progress,token);
        await Execute(uv,new[]{"pip","check","--python",python},root,progress,token);
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(config))!);
        string temp=config+".tmp-"+Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(new{python,worker=Path.Combine(workers,"align_audio.py"),cache}),token);
            File.Move(temp,config,false);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
        progress?.Report("100%: Runtime and speech models installed");
    }
}