using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace CharliVision;

// Opt-in desktop-only luminance estimate: a few nearby pixels, never an image capture.
internal sealed class SmartDesktopContrast
{
    private string _mode="Auto";
    private string _pending="Auto";
    private int _consecutive;
    internal string Mode => _mode;

    internal bool Observe(double luminance)
    {
        if(!double.IsFinite(luminance)) return false;
        string next=luminance>.48 ? "Black" : luminance<.26 ? "White" : _mode;
        if(next==_mode) { _pending=_mode;_consecutive=0;return false; }
        if(next!=_pending) { _pending=next;_consecutive=1;return false; }
        if(++_consecutive<3) return false;
        _mode=next;_consecutive=0;return true;
    }

    internal bool Reset()
    {
        bool changed=_mode!="Auto";
        _mode=_pending="Auto";_consecutive=0;return changed;
    }

    private static double Linear(double n) { n/=255;return n<=.04045?n/12.92:Math.Pow((n+.055)/1.055,2.4); }
    internal static double Luminance(uint color) => .2126*Linear(color&255)+.7152*Linear((color>>8)&255)+.0722*Linear((color>>16)&255);

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="GetClassNameW")] private static extern int GetClassName(nint hwnd,StringBuilder text,int count);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc,int x,int y);

    internal bool Sample(nint overlay)
    {
        nint foreground=GetForegroundWindow();
        var name=new StringBuilder(64);
        GetClassName(foreground,name,name.Capacity);
        if(name.ToString() is not ("Progman" or "WorkerW" or "SHELLDLL_DefView")) return false;
        if(DesktopGeometry.Bounds(overlay) is not Rectangle r) return false;
        var screen=Screen.FromHandle(overlay).Bounds;
        int left=r.Left+r.Width/2;
        var points=new[]{new Point(left+20,r.Top-8),new Point(r.Right-20,r.Top-8),
            new Point(left+20,r.Bottom+8),new Point(r.Right-20,r.Bottom+8),
            new Point(r.Right+8,r.Top+r.Height/2)};
        var values=new List<double>(5);
        nint dc=GetDC(0);
        if(dc==0)return false;
        try { foreach(var point in points) if(screen.Contains(point)){uint c=GetPixel(dc,point.X,point.Y);if(c!=0xffffffff)values.Add(Luminance(c));} }
        finally { ReleaseDC(0,dc); }
        if(values.Count<3)return false;
        values.Sort();
        return Observe(values[values.Count/2]);
    }
}
