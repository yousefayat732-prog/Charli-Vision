using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace CharliVision;

internal readonly record struct RenderPlan(double LyricsMs, double DecorationMs);

internal static class RenderPolicy
{
    internal static RenderPlan Evaluate(string profile, bool occluded, bool autopilot, bool playing,
        bool gaming, double monitorHz, double measuredWorkMs)
    {
        double target = profile switch
        {
            "Ultra Light" => 1000.0 / 30,
            "Balanced" => 1000.0 / 60,
            "High Refresh" => 1000.0 / 180,
            "Adaptive" => 1000.0 / Math.Clamp(double.IsFinite(monitorHz) ? monitorHz : 60, 30, 180),
            _ => 1000.0 / 120
        };
        if (occluded && (autopilot || gaming || profile == "Adaptive"))
            return new RenderPlan(Math.Max(target, 50), Math.Max(target, 50));
        if (!playing && (autopilot || profile == "Adaptive"))
            target = Math.Max(target, 1000.0 / 30);
        double decoration = target;
        if (gaming) decoration = Math.Max(decoration, 1000.0 / 30);
        else if (autopilot && measuredWorkMs > target * .72)
            decoration = Math.Max(decoration, 1000.0 / 60);
        return new RenderPlan(target, decoration);
    }
}

internal static class DisplayProbe
{
    [StructLayout(LayoutKind.Explicit, Size = 220, CharSet = CharSet.Unicode)]
    private struct DeviceMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(184)] public uint DisplayFrequency;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DeviceMode result);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int count);

    internal static double RefreshHz(IntPtr window)
    {
        try
        {
            var mode = new DeviceMode { Size = 220 };
            if (EnumDisplaySettings(Screen.FromHandle(window).DeviceName, -1, ref mode) &&
                mode.DisplayFrequency >= 30 && mode.DisplayFrequency <= 360)
                return mode.DisplayFrequency;
        }
        catch { }
        return 60;
    }

    internal static bool FullscreenForeground()
    {
        try
        {
            IntPtr window = GetForegroundWindow();
            if (window == IntPtr.Zero || window == GetShellWindow() || !IsWindowVisible(window) || IsIconic(window)) return false;
            GetWindowThreadProcessId(window, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId || !GetWindowRect(window, out Rect rect)) return false;
            var name = new StringBuilder(80);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
            var bounds = Screen.FromHandle(window).Bounds;
            return rect.Left <= bounds.Left + 2 && rect.Top <= bounds.Top + 2 &&
                   rect.Right >= bounds.Right - 2 && rect.Bottom >= bounds.Bottom - 2;
        }
        catch { return false; }
    }
}
