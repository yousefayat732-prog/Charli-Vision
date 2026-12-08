using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;

namespace CharliVision.Renaissance;
internal static class OrbitQa
{
    internal static async Task<int> Run(string output)
    {
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"orbit-report.txt")){AutoFlush=true};
        int fails=0;void Check(string n,bool b){log.WriteLine((b?"PASS ":"FAIL ")+n);if(!b)fails++;}
        Window? host=null;OrbitWindow? orbit=null;
        try{
            host=new Window{Width=280,Height=140,ShowActivated=false,ShowInTaskbar=false,Title="Renaissance isolated ORBIT QA",WindowStartupLocation=WindowStartupLocation.CenterScreen,Content=new TextBlock{Text="ORBIT QA"}};
            host.Show();await Task.Delay(150);
            orbit=new OrbitWindow(host,_=>Task.CompletedTask,_=>{},"Ctrl+Alt+F9",1,false);
            orbit.Show();await Task.Delay(400);
            Check("Actual window PEEK visible",orbit.IsVisible&&orbit.QaState=="Peek"&&!orbit.QaControlsVisible);
            var handle=new WindowInteropHelper(orbit).Handle;
            var screen=System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(host).Handle);
            RECT rect;bool bounds=GetWindowRect(handle,out rect);
            Check("Window WorkArea position/footprint",bounds&&Math.Abs(rect.Left-screen.WorkingArea.Left)<=2&&Math.Abs(rect.Bottom-screen.WorkingArea.Bottom)<=2&&rect.Right<=screen.WorkingArea.Right&&rect.Top>=screen.WorkingArea.Top);
            log.WriteLine($"MEASURE actual HWND dimensions={rect.Right-rect.Left}x{rect.Bottom-rect.Top}; desktop Topmost={orbit.Topmost}");
            Check("No permanent Topmost",!orbit.Topmost);
            Check("Actual alternate OS hotkey registered",orbit.QaRegistered);
            bool rebound=orbit.Rebind("Ctrl+Alt+F10");
            Check("Actual rebind accepted",rebound&&orbit.QaRegistered);
            bool previousFree=RegisterHotKey(IntPtr.Zero,920,0x4003,0x78);if(previousFree)UnregisterHotKey(IntPtr.Zero,920);
            Check("Previous combination released on rebind",previousFree);
            // Register old chord on this QA thread: no foreign registration is removed.
            bool conflict=RegisterHotKey(IntPtr.Zero,921,0x4003,0x78);
            try{Check("Conflict preserves existing registration",conflict&&!orbit.Rebind("Ctrl+Alt+F9")&&orbit.QaRegistered);}finally{if(conflict)UnregisterHotKey(IntPtr.Zero,921);}
            // Exercise the real RegisterHotKey delivery, not a direct state setter.
            // Only synthesize a chord while our own QA host is foreground and the
            // chosen chord is registered to this Orbit. Never release user-held keys.
            if(rebound&&orbit.QaRegistered){
                host.Activate();await Task.Delay(150);
                IntPtr hostHandle=new WindowInteropHelper(host).Handle;
                bool safe=GetForegroundWindow()==hostHandle&&KeysFree();
                if(safe){
                    orbit.QaSet("Peek");await Task.Delay(100);
                    SendChord();await Task.Delay(250);
                    Check("OS global hotkey hides ORBIT while own host has focus",orbit.QaState=="Hidden"&&!orbit.IsVisible);
                    if(GetForegroundWindow()==hostHandle&&KeysFree()){
                        SendChord();await Task.Delay(350);
                        Check("OS global hotkey restores prior visible state",orbit.QaState=="Peek"&&orbit.IsVisible);
                    }else Check("Second global hotkey precondition",false);
                }else{log.WriteLine("NOT TESTED OS hotkey delivery: QA host not foreground or user keys held");fails++;}
            }else Check("Global hotkey registration prerequisite",false);
            orbit.QaSet("Open");await Task.Delay(350);
            Check("OPEN controls visible",orbit.QaState=="Open"&&orbit.QaControlsVisible);
            Save(orbit,Path.Combine(output,"orbit-open.png"));
            orbit.QaSet("Peek");await Task.Delay(100);orbit.QaSet("Open");await Task.Delay(350);
            Check("Reversible transition",orbit.QaState=="Open"&&orbit.QaControlsVisible);
            await Task.Delay(3300);
            log.WriteLine("MEASURE actual idle state after 3.3s="+orbit.QaState+"; pointer="+orbit.IsMouseOver+"; focus="+orbit.IsKeyboardFocusWithin);
            Check("Idle timer respects actual pointer and focus",orbit.IsMouseOver||orbit.IsKeyboardFocusWithin||orbit.QaState=="Peek");
            orbit.QaSet("Hidden");await Task.Delay(100);
            Check("HIDDEN stops rendering",!orbit.IsVisible&&!orbit.QaRendering);
            orbit.QaSet("Peek");await Task.Delay(300);
            Check("Restored PEEK starts rendering",orbit.IsVisible&&orbit.QaRendering);
            Save(orbit,Path.Combine(output,"orbit-peek.png"));
            orbit.Configure(.5,true);await Task.Delay(200);GetWindowRect(handle,out rect);
            Check("50% scale real window",rect.Right-rect.Left>0&&rect.Bottom<=screen.WorkingArea.Bottom+2);
            orbit.Configure(1.5,true);await Task.Delay(200);GetWindowRect(handle,out rect);
            Check("150% scale stays inside WorkArea",rect.Right<=screen.WorkingArea.Right&&rect.Top>=screen.WorkingArea.Top&&rect.Bottom<=screen.WorkingArea.Bottom+2);
            orbit.Close();orbit=null;
            bool free=RegisterHotKey(IntPtr.Zero,922,0x4003,0x79);if(free)UnregisterHotKey(IntPtr.Zero,922);
            Check("Registered alternate released on close",free);
            log.WriteLine("Scope: actual HWND, real hotkey registration/rebind, WPF state/timer. Actual OS hotkey delivery with QA host focused when safe; no physical mouse, Explorer restart or gaming test.");
        }catch(Exception e){log.WriteLine("FAIL "+e);fails++;}
        finally{orbit?.Close();host?.Close();}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
    private static void Save(Window window,string path){
        var v=(FrameworkElement)window.Content;v.UpdateLayout();var bmp=new RenderTargetBitmap(Math.Max(1,(int)Math.Ceiling(window.ActualWidth)),Math.Max(1,(int)Math.Ceiling(window.ActualHeight)),96,96,PixelFormats.Pbgra32);
        bmp.Render(v);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));using var fs=File.Create(path);enc.Save(fs);
    }
    [StructLayout(LayoutKind.Sequential)]private struct RECT{public int Left,Top,Right,Bottom;}
    private static bool KeysFree()=>new[]{0x11,0x12,0x10,0x79}.All(k=>(GetAsyncKeyState(k)&0x8000)==0);
    private static void SendChord(){
        keybd_event(0x11,0,0,UIntPtr.Zero);keybd_event(0x12,0,0,UIntPtr.Zero);
        try{keybd_event(0x79,0,0,UIntPtr.Zero);keybd_event(0x79,0,2,UIntPtr.Zero);}
        finally{keybd_event(0x12,0,2,UIntPtr.Zero);keybd_event(0x11,0,2,UIntPtr.Zero);}
    }
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]private static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
    [DllImport("user32.dll")]private static extern bool GetWindowRect(IntPtr h,out RECT rect);
    [DllImport("user32.dll")]private static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")]private static extern bool UnregisterHotKey(IntPtr hwnd,int id);
}
