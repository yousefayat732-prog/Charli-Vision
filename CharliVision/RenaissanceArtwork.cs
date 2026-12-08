using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CharliVision.Renaissance;
internal static class RenaissanceArtwork
{
    // User-selected local assets only; cap encoded size, decoded dimensions and output.
    internal static BitmapSource Load(string path){
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal))throw new InvalidDataException("Local artwork required.");
        string? root=Path.GetPathRoot(path);
        if(string.IsNullOrEmpty(root)||new DriveInfo(root).DriveType==DriveType.Network)throw new InvalidDataException("Network artwork is not supported.");
        var file=new FileInfo(path);
        if(!file.Exists||file.Length is <=0 or >8388608||(file.Attributes&FileAttributes.ReparsePoint)!=0||
           !new[]{".png",".jpg",".jpeg"}.Contains(file.Extension,StringComparer.OrdinalIgnoreCase))throw new InvalidDataException("Artwork file not supported.");
        for(var directory=file.Directory;directory!=null;directory=directory.Parent)
            if((directory.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Redirected artwork directory not supported.");
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None);
        var frame=decoder.Frames.FirstOrDefault()??throw new InvalidDataException("Missing image frame.");
        int width=frame.PixelWidth,height=frame.PixelHeight;
        if(width is <=0 or >4096||height is <=0 or >4096||(long)width*height>16777216)throw new InvalidDataException("Artwork dimensions exceed limit.");
        double scale=Math.Min(1,512.0/Math.Max(width,height));
        BitmapSource sized=scale<1?new TransformedBitmap(frame,new ScaleTransform(scale,scale)):frame;
        var converted=new FormatConvertedBitmap(sized,PixelFormats.Bgra32,null,0);
        int stride=checked(converted.PixelWidth*4);byte[] pixels=new byte[checked(stride*converted.PixelHeight)];
        converted.CopyPixels(pixels,stride,0);
        var image=BitmapSource.Create(converted.PixelWidth,converted.PixelHeight,96,96,PixelFormats.Bgra32,null,pixels,stride);
        image.Freeze();return image;
    }
}
