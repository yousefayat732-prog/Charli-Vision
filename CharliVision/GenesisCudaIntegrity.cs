using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace CharliVision;

internal static class GenesisCudaIntegrity
{
    // Extracted DLL digests from the verified wheel installation receipt:
    // nvidia-cublas-cu12 12.6.4.1, nvidia-cudnn-cu12 9.4.0.58,
    // nvidia-cuda-runtime-cu12 12.6.77. Wheel digests are pinned in genesis_cuda_setup.py.
    // These anchors are packaged with the app, not read from a writable cache receipt.
    private static readonly IReadOnlyDictionary<string,string> Pinned =
        new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["cublas64_12.dll"]="01d8172b25d8e2d2cb6a276e76e719f5908c6124f484c8c8ca310fbe7b6634f3",
            ["cublasLt64_12.dll"]="0d59d264782cec2782b9ac72483e53c9ba485a9d3a1e19b34071a17b8152102e",
            ["nvblas64_12.dll"]="73456c112c896de801cada356312114ab301bbe7370f8a0208789c58875a7f64",
            ["cudnn64_9.dll"]="27beac6c04f99b87a9863e9c3b98c4512cd1bad3dbe2b8a6b26ded9215af6a88",
            ["cudnn_adv64_9.dll"]="a71fbe8c28cb1467124c9e17872847628590f03544c3a9c5d7e014af1b658c70",
            ["cudnn_cnn64_9.dll"]="05ca8c262d8acc3fcb2f482ebb798ae06377aa13b91b62e9f9c35cf9164380dd",
            ["cudnn_engines_precompiled64_9.dll"]="f657cc2ea8456be91ecd6bb61e42340c514f0169b2c4c276e149da285ee2fc32",
            ["cudnn_engines_runtime_compiled64_9.dll"]="49235055dc66e3f4ca4bd21e0316a38304c83b81334d2f279f12e7a19499ce78",
            ["cudnn_graph64_9.dll"]="b81f78f74927c945e3582a7c1706867d4d567c7132804c88ff17d2824b8479ed",
            ["cudnn_heuristic64_9.dll"]="53c31827921cb8a1e0a359d6b8f5448e7c96cb0d0d4adac132a6e05f74cf13d0",
            ["cudnn_ops64_9.dll"]="afad9337e4524208503f77c4bfd564fa25bf2b8287e896268bbabca6fb3465cf",
            ["cudart64_12.dll"]="d954ca542b3b6bcf03cc2b798a7d00051501cf734ca751050e986af505cf9dad",
        };

    internal static async Task VerifyAsync(string root,CancellationToken token)
    {
        try{await VerifyFilesAsync(root,Pinned,token).ConfigureAwait(false);}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {throw new InvalidOperationException("CUDA runtime integrity check failed; install the approved GPU runtime again.",ex);}
    }

    internal static async Task VerifyFilesAsync(string root,IReadOnlyDictionary<string,string> expected,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!Directory.Exists(root) || (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Missing or linked CUDA directory.");
        var files=Directory.EnumerateFiles(root,"*.dll",SearchOption.TopDirectoryOnly).ToArray();
        if(files.Length!=expected.Count || files.Any(path=>!expected.ContainsKey(Path.GetFileName(path))))
            throw new InvalidDataException("Unexpected CUDA library inventory.");
        foreach(var path in files)
        {
            token.ThrowIfCancellationRequested();
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Linked CUDA library.");
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,81920,FileOptions.SequentialScan|FileOptions.Asynchronous);
            var actual=Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false));
            if(!actual.Equals(expected[Path.GetFileName(path)],StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("CUDA library checksum mismatch: "+Path.GetFileName(path));
        }
    }
}
