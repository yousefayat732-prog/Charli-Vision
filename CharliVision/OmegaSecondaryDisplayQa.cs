using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace CharliVision;

// Developer-only guard: never fall back to a different display or inject input.
internal static class OmegaSecondaryDisplayQa
{
    const int WindowPosChanging = 0x0046;
    const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 0x10;
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Position { public nint Window, After; public int X, Y, Width, Height; public uint Flags; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll", SetLastError=true)] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);

    static string? Selection => Environment.GetEnvironmentVariable("CHARLI_QA_SECONDARY_DISPLAY");
    internal static bool Requested => !string.IsNullOrWhiteSpace(Selection);

    internal static string? SelectDevice(string? selection, (string Name,bool Primary)[] screens)
    {
        if (selection == "secondary")
        {
            var candidates = Array.FindAll(screens, s => !s.Primary);
            return candidates.Length == 1 ? candidates[0].Name : null;
        }
        if (!int.TryParse(selection, out int number) || number < 1 || number > 32 ||
            selection != number.ToString(System.Globalization.CultureInfo.InvariantCulture)) return null;
        string name = @"\\.\DISPLAY" + selection;
        var exact = Array.FindAll(screens, s => !s.Primary && s.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
        return exact.Length == 1 ? exact[0].Name : null;
    }
    static Forms.Screen? Find()
    {
        var screens = Forms.Screen.AllScreens;
        string? selected = SelectDevice(Selection,Array.ConvertAll(screens,s=>(s.DeviceName,s.Primary)));
        return selected == null ? null : Array.Find(screens,s=>s.DeviceName.Equals(selected,StringComparison.OrdinalIgnoreCase)&&!s.Primary);
    }
    static Forms.Screen? FindExact(string name)
        => Array.Find(Forms.Screen.AllScreens,s=>!s.Primary&&s.DeviceName.Equals(name,StringComparison.OrdinalIgnoreCase));
    static Forms.Screen SelectedScreen()
        => Find() ?? throw new InvalidOperationException("Requested non-primary QA display is unavailable or ambiguous. No fallback.");
    static Rectangle WindowRect(nint handle)
    {
        if(!GetWindowRect(handle, out var r)) throw new InvalidOperationException("Unable to read QA window bounds.");
        return Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
    }
    internal static string AssertOnScreen2(Window window)
    {
        var handle=new WindowInteropHelper(window).Handle;
        var screen=SelectedScreen();
        var area=screen.WorkingArea;
        var actual=WindowRect(handle);
        if(!area.Contains(actual) || actual.Width<=0 || actual.Height<=0)
            throw new InvalidOperationException("QA window bounds fall outside the selected secondary monitor.");
        return $"{screen.DeviceName}: {actual.X},{actual.Y} {actual.Width}x{actual.Height}";
    }
    internal static void Show(Window window)
    {
        if(!Requested){window.Show();return;}
        if(Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA")!="1" || window.IsVisible)
            throw new InvalidOperationException("Secondary display guard requires a fresh isolated QA window.");
        var screen=SelectedScreen();
        string device=screen.DeviceName;
        var area=screen.WorkingArea;
        window.WindowStartupLocation=WindowStartupLocation.Manual;
        window.ShowActivated=false;
        window.ShowInTaskbar=false;
        var handle=new WindowInteropHelper(window).EnsureHandle();
        var source=HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("No QA window handle.");
        var initial=WindowRect(handle);
        if(initial.Width>area.Width || initial.Height>area.Height || initial.IsEmpty)
            throw new InvalidOperationException("QA window does not fit on selected secondary monitor.");
        source.AddHook(Contain);
        try{
            if(!SetWindowPos(handle,0,area.X+(area.Width-initial.Width)/2,area.Y+(area.Height-initial.Height)/2,0,0,NoSize|NoZOrder|NoActivate))
                throw new InvalidOperationException("Could not place QA window on selected secondary monitor.");
            AssertOnScreen2(window);
            window.Show();
            AssertOnScreen2(window);
        }catch{window.Close();throw;}
        nint Contain(nint hwnd,int message,nint wparam,nint lparam,ref bool handled)
        {
            if(message!=WindowPosChanging||lparam==0)return 0;
            var target=FindExact(device)?.WorkingArea;
            if(target is null){
                source.Dispatcher.BeginInvoke(new Action(()=>{ShowWindow(hwnd,0);if(window.IsVisible)window.Close();}));
                return 0;
            }
            var b=target.Value;
            var p=Marshal.PtrToStructure<Position>(lparam);
            var prior=WindowRect(hwnd);
            int width=(p.Flags&NoSize)!=0?prior.Width:p.Width;
            int height=(p.Flags&NoSize)!=0?prior.Height:p.Height;
            if(width>b.Width || height>b.Height){
                p.Width=Math.Clamp(width,1,b.Width);
                p.Height=Math.Clamp(height,1,b.Height);
                p.Flags &= ~NoSize;
                width=p.Width;height=p.Height;
            }
            p.X=Math.Clamp((p.Flags&NoMove)!=0?prior.Left:p.X,b.Left,b.Right-Math.Max(1,width));
            p.Y=Math.Clamp((p.Flags&NoMove)!=0?prior.Top:p.Y,b.Top,b.Bottom-Math.Max(1,height));
            p.Flags=(p.Flags&~NoMove)|NoActivate;
            Marshal.StructureToPtr(p,lparam,false);
            return 0;
        }
    }
}