using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CharliVision;

public sealed class DesktopLayer : IDisposable
{
	private struct RECT
	{
		public int Left;

		public int Top;

		public int Right;

		public int Bottom;
	}

	private struct POINT
	{
		public int X;

		public int Y;
	}

	private delegate void WinEventProc(nint hook, uint ev, nint h, int obj, int child, uint thread, uint ms);

	private const int GWL_EXSTYLE = -20;

	private const int WS_EX_NOACTIVATE = 134217728;

	private const int WS_EX_TOOLWINDOW = 128;

	private const int WS_EX_APPWINDOW = 262144;

	private const int GW_HWNDPREV = 3;

	private const uint EVENT_SYSTEM_FOREGROUND = 3u;

	private const uint WINEVENT_OUTOFCONTEXT = 0u;

	private const uint SWP_NOSIZE = 1u;

	private const uint SWP_NOMOVE = 2u;

	private const uint SWP_NOACTIVATE = 16u;

	private const uint SWP_NOOWNERZORDER = 512u;

	private const uint SWP_FRAMECHANGED = 32u;

	private static readonly nint HWND_BOTTOM = new IntPtr(1);

	private static readonly nint HWND_NOTOPMOST = new IntPtr(-2);

	private readonly Window _window; private readonly bool _allowActivation;

	private readonly Dispatcher _dispatcher;

	private nint _hwnd;

	private nint _eventHook;

	private HwndSource? _source;

	private WinEventProc? _callback;

	private HwndSourceHook? _shellCallback;

	private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

	private bool _pending;

	private bool _disposed;

	public DesktopLayer(Window window,bool allowActivation=false)
	{
		_window = window; _allowActivation=allowActivation;
		_dispatcher = window.Dispatcher;
	}

	public void Attach()
	{
		if (!_disposed && _hwnd == IntPtr.Zero)
		{
			_hwnd = new WindowInteropHelper(_window).Handle;
			if (_hwnd != IntPtr.Zero)
			{
				_source = HwndSource.FromHwnd(_hwnd);
				_shellCallback = ShellMessage;
				_source?.AddHook(_shellCallback);
				_callback = ForegroundChanged;
				_eventHook = SetWinEventHook(3u, 3u, IntPtr.Zero, _callback, 0u, 0u, 0u);
				PlaceAboveDesktop();
			}
		}
	}

	private nint ShellMessage(nint hwnd, int message, nint wp, nint lp, ref bool handled)
	{
		if (message == (int)_taskbarCreated)
		{
			QueuePlacement();
		}
		return IntPtr.Zero;
	}

	private void ForegroundChanged(nint hook, uint ev, nint h, int obj, int child, uint thread, uint ms)
	{
		if (!_disposed)
		{
			_dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(QueuePlacement));
		}
	}

	public void QueuePlacement()
	{
		if (!_disposed && !_pending && !_window.Topmost && _window.IsVisible)
		{
			_pending = true;
			_dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
			{
				_pending = false;
				PlaceAboveDesktop();
			}));
		}
	}

	public bool PlaceAboveDesktop()
	{
		if (_disposed || _hwnd == IntPtr.Zero || _window.Topmost || !_window.IsVisible)
		{
			return false;
		}
		try
		{
			int windowLong = GetWindowLong(_hwnd, -20);
			windowLong = (windowLong | 0x80) & -262145; if(_allowActivation)windowLong &= ~0x8000000;else windowLong |= 0x8000000;
			SetWindowLong(_hwnd, -20, windowLong);
			if ((windowLong & 8) != 0)
			{
				SetWindowPos(_hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, 531u);
			}
			nint num = FindWindow("Progman", null);
			if (num == IntPtr.Zero)
			{
				return SetWindowPos(_hwnd, HWND_BOTTOM, 0, 0, 0, 0, 531u);
			}
			nint window = GetWindow(num, 3);
			if (window == _hwnd)
			{
				return true;
			}
			return SetWindowPos(_hwnd, (window == IntPtr.Zero) ? HWND_BOTTOM : window, 0, 0, 0, 0, 563u);
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			return false;
		}
	}

	public bool IsFullyOccluded()
	{
		if (_disposed || _hwnd == IntPtr.Zero || !_window.IsVisible)
		{
			return false;
		}
		if (!GetWindowRect(_hwnd, out var rect))
		{
			return false;
		}
		if (rect.Right <= rect.Left || rect.Bottom <= rect.Top)
		{
			return false;
		}
		if ((GetWindowLong(_hwnd, -20) & 0x20) != 0)
		{
			return false;
		}
		if (WindowFromPoint(new POINT
		{
			X = rect.Left + (rect.Right - rect.Left) * 18 / 100,
			Y = rect.Top + (rect.Bottom - rect.Top) / 2
		}) == _hwnd)
		{
			return false;
		}
		nint window = GetWindow(_hwnd, 3);
		for (int i = 0; i < 180; i++)
		{
			if (window == IntPtr.Zero)
			{
				break;
			}
			if (IsWindowVisible(window) && !IsIconic(window) && (GetWindowLong(window, -20) & 0x80000) == 0 && GetWindowRect(window, out var rect2) && rect2.Left <= rect.Left + 3 && rect2.Top <= rect.Top + 3 && rect2.Right >= rect.Right - 3 && rect2.Bottom >= rect.Bottom - 3 && !IsNonVisualInputWindow(window))
			{
				return true;
			}
			window = GetWindow(window, 3);
		}
		return false;
	}

	private static bool IsNonVisualInputWindow(nint hwnd)
	{
		GetWindowThreadProcessId(hwnd, out var processId);
		try
		{
			using Process process = Process.GetProcessById((int)processId);
			return process.ProcessName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

	[DllImport("user32.dll")]
	private static extern nint WindowFromPoint(POINT p);

	[DllImport("user32.dll")]
	private static extern bool GetWindowRect(nint hwnd, out RECT rect);

	[DllImport("user32.dll")]
	private static extern bool IsWindowVisible(nint hwnd);

	[DllImport("user32.dll")]
	private static extern bool IsIconic(nint hwnd);

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			if (_eventHook != IntPtr.Zero)
			{
				UnhookWinEvent(_eventHook);
				_eventHook = IntPtr.Zero;
			}
			if (_source != null && _shellCallback != null)
			{
				_source.RemoveHook(_shellCallback);
			}
			_source = null;
			_callback = null;
		}
	}

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern nint FindWindow(string name, string? title);

	[DllImport("user32.dll")]
	private static extern nint GetWindow(nint hwnd, int cmd);

	[DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
	private static extern int GetWindowLong(nint hwnd, int index);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
	private static extern int SetWindowLong(nint hwnd, int index, int flags);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern uint RegisterWindowMessage(string name);

	[DllImport("user32.dll")]
	private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc callback, uint process, uint thread, uint flags);

	[DllImport("user32.dll")]
	private static extern bool UnhookWinEvent(nint handle);
}
