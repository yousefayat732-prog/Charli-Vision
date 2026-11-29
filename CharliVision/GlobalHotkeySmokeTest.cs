using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CharliVision;

public static class GlobalHotkeySmokeTest
{
	private struct KeyboardInput
	{
		public ushort VirtualKey;

		public ushort Scan;

		public uint Flags;

		public uint Time;

		public nint ExtraInfo;
	}

	[StructLayout(LayoutKind.Explicit)]
	private struct InputUnion
	{
		[FieldOffset(0)]
		public KeyboardInput Keyboard;
	}

	private struct Input
	{
		public uint Type;

		public InputUnion Data;
	}

	[DllImport("user32.dll", SetLastError = true)]
	private static extern uint SendInput(uint count, [In] Input[] inputs, int size);

	[DllImport("user32.dll")]
	private static extern nint GetForegroundWindow();

	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(nint handle);

	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

	private static Input Key(ushort vk, bool up)
	{
		return new Input
		{
			Type = 1u,
			Data = new InputUnion
			{
				Keyboard = new KeyboardInput
				{
					VirtualKey = vk,
					Flags = (up ? 2u : 0u)
				}
			}
		};
	}

	private static bool SendTestChord()
	{
		Input[] array = new Input[6]
		{
			Key(17, up: false),
			Key(18, up: false),
			Key(121, up: false),
			Key(121, up: true),
			Key(18, up: true),
			Key(17, up: true)
		};
		return SendInput((uint)array.Length, array, Marshal.SizeOf<Input>()) == (uint)array.Length;
	}

	private static void Pump(double seconds)
	{
		DispatcherFrame frame = new DispatcherFrame();
		DispatcherTimer timer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(seconds)
		};
		timer.Tick += (object? _, EventArgs _) =>
		{
			timer.Stop();
			frame.Continue = false;
		};
		timer.Start();
		Dispatcher.PushFrame(frame);
	}

	public static bool Run()
	{
		List<string> list = new List<string>
		{
			"CHARLI VISION — GLOBAL HOTKEY TRUE SYSTEM SMOKE TEST",
			DateTimeOffset.Now.ToString("u"),
			"Only CTRL+ALT+F10 is emitted, no logging of physical keystrokes."
		};
		bool flag = false;
		nint foregroundWindow = GetForegroundWindow();
		GetWindowThreadProcessId(foregroundWindow, out var pid);
		AppSettings appSettings = new AppSettings
		{
			GlobalHotkeysEnabled = true
		};
		foreach (VisionAction action in HotkeyManager.Actions)
		{
			appSettings.Hotkeys[action.ToString()] = "";
		}
		appSettings.Hotkeys[VisionAction.OpenSettings.ToString()] = "Ctrl+Alt+F10";
		Window window = new Window
		{
			Title = "Charli Vision Hotkey QA (no media actions)",
			Width = 1.0,
			Height = 1.0,
			ShowInTaskbar = false,
			WindowStyle = WindowStyle.ToolWindow
		};
		try
		{
			new WindowInteropHelper(window).EnsureHandle();
			int called = 0;
			using HotkeyManager hotkeyManager = new HotkeyManager(window, appSettings, (VisionAction action) =>
			{
				if (action == VisionAction.OpenSettings)
				{
					called++;
				}
			}, (AppSettings _) =>
			{
			});
			list.Add("REGISTRATION_STATUS=" + hotkeyManager.Status);
			if (!hotkeyManager.Status.StartsWith("Aktiv: 1", StringComparison.Ordinal))
			{
				throw new InvalidOperationException("Test chord not registered");
			}
			List<(string, nint)> list2 = new List<(string, nint)>();
			if (foregroundWindow != IntPtr.Zero && pid != (uint)Process.GetCurrentProcess().Id)
			{
				try
				{
					string processName = Process.GetProcessById((int)pid).ProcessName;
					if (!processName.Contains("Valorant", StringComparison.OrdinalIgnoreCase) && !processName.Contains("RocketLeague", StringComparison.OrdinalIgnoreCase) && !processName.Contains("Roblox", StringComparison.OrdinalIgnoreCase))
					{
						list2.Add(("Foreground-" + processName, foregroundWindow));
					}
				}
				catch
				{
				}
			}
			string[] array = new string[3] { "chrome", "Discord", "Spotify" };
			foreach (string text in array)
			{
				Process process = Process.GetProcessesByName(text).FirstOrDefault((Process p) => p.MainWindowHandle != IntPtr.Zero);
				if (process == null)
				{
					list.Add(text.ToUpperInvariant() + "=NOT_RUNNING");
				}
				else if (list2.All(((string Name, nint Hwnd) t) => t.Hwnd != process.MainWindowHandle))
				{
					list2.Add((text, process.MainWindowHandle));
				}
			}
			int num2 = 0;
			foreach (var item in list2.Take(4))
			{
				if (item.Item2 != GetForegroundWindow() && !SetForegroundWindow(item.Item2))
				{
					list.Add(item.Item1 + "=FOREGROUND_NOT_PERMITTED");
					continue;
				}
				Pump(0.18);
				if (GetForegroundWindow() != item.Item2)
				{
					list.Add(item.Item1 + "=FOREGROUND_NOT_CONFIRMED");
					continue;
				}
				int num3 = called;
				if (!SendTestChord())
				{
					list.Add(item.Item1 + "=INPUT_NOT_PERMITTED");
					continue;
				}
				Pump(0.65);
				bool flag2 = called == num3 + 1;
				list.Add(item.Item1 + "=" + (flag2 ? "PASS" : "NO_WM_HOTKEY"));
				if (flag2)
				{
					num2++;
				}
			}
			flag = num2 > 0;
			list.Add("EXTERNAL_WINDOWS_TESTED=" + list2.Count);
			list.Add("EXTERNAL_WINDOWS_VERIFIED=" + num2);
		}
		catch (Exception ex)
		{
			list.Add("FAILED=" + ex.GetType().Name + ": " + ex.Message);
			SettingsStore.Log(ex);
		}
		finally
		{
			if (foregroundWindow != IntPtr.Zero)
			{
				SetForegroundWindow(foregroundWindow);
			}
			window.Close();
			list.Add("RESULT=" + (flag ? "PASS" : "NOT_VERIFIED"));
			try
			{
				Directory.CreateDirectory(SettingsStore.DirectoryPath);
				File.WriteAllLines(Path.Combine(SettingsStore.DirectoryPath, "global-hotkey-e2e.txt"), list);
			}
			catch
			{
			}
		}
		return flag;
	}
}
