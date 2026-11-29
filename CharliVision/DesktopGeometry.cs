using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Drawing;

namespace CharliVision;

internal static class DesktopGeometry
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out NativeRect r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int cx,int cy,uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor,int type,out uint x,out uint y);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point,uint flags);

    internal static Rectangle Fit(Rectangle area,int width,int height,double x,double y)
    {
        width=Math.Max(1,width); height=Math.Max(1,height);
        x=double.IsFinite(x)?Math.Clamp(x,0,1):.5;
        y=double.IsFinite(y)?Math.Clamp(y,0,1):.5;
        return new Rectangle(area.Left+(int)Math.Round(Math.Max(0,area.Width-width)*x),
            area.Top+(int)Math.Round(Math.Max(0,area.Height-height)*y),width,height);
    }
    internal static (double X,double Y) Relative(Rectangle area,Rectangle window) =>
        (Math.Clamp((window.Left-area.Left)/(double)Math.Max(1,area.Width-window.Width),0,1),
         Math.Clamp((window.Top-area.Top)/(double)Math.Max(1,area.Height-window.Height),0,1));
    internal static Rectangle? Bounds(nint hwnd)
    {
        return hwnd!=0 && GetWindowRect(hwnd,out var r) ? Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom) : null;
    }
    internal static bool Move(nint hwnd,Screen screen,double widthDip,double heightDip,double x,double y)
    {
        if(hwnd==0 || !double.IsFinite(widthDip) || !double.IsFinite(heightDip)) return false;
        var area=screen.WorkingArea;
        uint dpi=96;
        try
        {
            var monitor=MonitorFromPoint(new Point(area.Left+area.Width/2,area.Top+area.Height/2),2);
            if(GetDpiForMonitor(monitor,0,out var dx,out _)==0 && dx>0) dpi=dx;
        }
        catch (DllNotFoundException) { dpi=Math.Max(96,GetDpiForWindow(hwnd)); }
        catch (EntryPointNotFoundException) { dpi=96; }
        var bounds=Fit(area,(int)Math.Round(widthDip*dpi/96),(int)Math.Round(heightDip*dpi/96),x,y);
        return SetWindowPos(hwnd,0,bounds.X,bounds.Y,0,0,0x0001|0x0004|0x0010|0x0200);
    }
    internal static bool SufficientlyVisible(Rectangle window,Screen[] screens)
    {
        foreach(var screen in screens)
        {
            var overlap=Rectangle.Intersect(window,screen.WorkingArea);
            if(overlap.Width>=Math.Min(window.Width,160) && overlap.Height>=Math.Min(window.Height,100)) return true;
        }
        return false;
    }
}
