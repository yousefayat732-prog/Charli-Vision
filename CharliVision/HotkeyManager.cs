using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace CharliVision;

public sealed class HotkeyManager : IDisposable
{
	private const int WmHotkey = 786;

	private const int ModAlt = 1;

	private const int ModControl = 2;

	private const int ModShift = 4;

	private const int ModNoRepeat = 16384;

	private readonly AppSettings _settings;

	private readonly Action<VisionAction> _execute;

	private readonly Action<AppSettings> _persist;

	private readonly nint _hwnd;

	private readonly HwndSource? _source;

	private readonly HwndSourceHook _hook;

	private readonly Dictionary<int, VisionAction> _registered = new Dictionary<int, VisionAction>();

	public string Status { get; private set; } = "Globale Hotkeys ausgeschaltet";

	public int RegisteredCount => _registered.Count;

	public bool Enabled => _settings.GlobalHotkeysEnabled;

	public static IReadOnlyList<VisionAction> Actions { get; } = Enum.GetValues<VisionAction>();

	public static IReadOnlyDictionary<VisionAction, string> Defaults { get; } = new Dictionary<VisionAction, string>
	{
		[VisionAction.PlayPause] = "Ctrl+Alt+P",
		[VisionAction.Next] = "Ctrl+Alt+Right",
		[VisionAction.Previous] = "Ctrl+Alt+Left",
		[VisionAction.VolumeUp] = "Ctrl+Alt+Up",
		[VisionAction.VolumeDown] = "Ctrl+Alt+Down",
		[VisionAction.Mute] = "Ctrl+Alt+M",
		[VisionAction.LyricsEarlier] = "Ctrl+Alt+PageUp",
		[VisionAction.LyricsLater] = "Ctrl+Alt+PageDown",
		[VisionAction.ToggleOverlay] = "Ctrl+Alt+V",
		[VisionAction.OpenSettings] = "Ctrl+Alt+O",
		[VisionAction.PositionMode] = "Ctrl+Alt+G",
		[VisionAction.CycleProfile] = "Ctrl+Alt+R"
	};

	public static string Label(VisionAction action)
	{
		return action switch
		{
			VisionAction.PlayPause => "Wiedergabe / Pause", 
			VisionAction.Next => "Nächster Titel", 
			VisionAction.Previous => "Vorheriger Titel", 
			VisionAction.VolumeUp => "Lauter", 
			VisionAction.VolumeDown => "Leiser", 
			VisionAction.Mute => "Stummschalten", 
			VisionAction.LyricsEarlier => "Lyrics früher", 
			VisionAction.LyricsLater => "Lyrics später", 
			VisionAction.ToggleOverlay => "Overlay zeigen / ausblenden", 
			VisionAction.OpenSettings => "Einstellungen öffnen", 
			VisionAction.PositionMode => "Positionierungsmodus aktivieren", 
			VisionAction.CycleProfile => "Animationsprofil wechseln", 
			_ => action.ToString(), 
		};
	}

	public HotkeyManager(Window overlay, AppSettings settings, Action<VisionAction> execute, Action<AppSettings>? persist = null)
	{
		_settings = settings;
		_execute = execute;
		_persist = persist ?? new Action<AppSettings>(SettingsStore.Save);
		AppSettings settings2 = _settings;
		if (settings2.Hotkeys == null)
		{
			Dictionary<string, string> dictionary = (settings2.Hotkeys = new Dictionary<string, string>());
		}
		_hwnd = new WindowInteropHelper(overlay).Handle;
		if (_hwnd == IntPtr.Zero)
		{
			throw new InvalidOperationException("Window handle unavailable");
		}
		_source = HwndSource.FromHwnd(_hwnd);
		_hook = WndHook;
		_source?.AddHook(_hook);
		Reload();
	}

	public string Binding(VisionAction action)
	{
		if (_settings.Hotkeys.TryGetValue(action.ToString(), out string value))
		{
			return value ?? "";
		}
		return Defaults[action];
	}

	public static string DisplayBinding(string binding)
	{
		if (!string.IsNullOrWhiteSpace(binding))
		{
			return binding;
		}
		return "Nicht belegt";
	}

	public static string? FromKey(Key key, ModifierKeys mods)
	{
		if (key == Key.System)
		{
			key = (Keyboard.IsKeyDown(Key.RightAlt) ? Key.RightAlt : Key.LeftAlt);
		}
		switch (key)
		{
		case Key.None:
		case Key.LWin:
		case Key.RWin:
		case Key.LeftShift:
		case Key.RightShift:
		case Key.LeftCtrl:
		case Key.RightCtrl:
		case Key.LeftAlt:
		case Key.RightAlt:
			return null;
		case Key.Escape:
			return "Escape";
		default:
		{
			List<string> list = new List<string>();
			if (mods.HasFlag(ModifierKeys.Control))
			{
				list.Add("Ctrl");
			}
			if (mods.HasFlag(ModifierKeys.Alt))
			{
				list.Add("Alt");
			}
			if (mods.HasFlag(ModifierKeys.Shift))
			{
				list.Add("Shift");
			}
			if (mods.HasFlag(ModifierKeys.Windows))
			{
				list.Add("Win");
			}
			list.Add(key.ToString());
			return string.Join("+", list);
		}
		}
	}

	private static bool TryParse(string binding, out int modifiers, out int vk, out Key key)
	{
		modifiers = 0;
		vk = 0;
		key = Key.None;
		if (string.IsNullOrWhiteSpace(binding))
		{
			return false;
		}
		string[] array = binding.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (array.Length == 0 || !Enum.TryParse<Key>(array[^1], ignoreCase: true, out key))
		{
			return false;
		}
		for (int i = 0; i < array.Length - 1; i++)
		{
			int num;
			switch (array[i].ToLowerInvariant())
			{
			case "ctrl":
			case "control":
				num = 2;
				break;
			case "alt":
				num = 1;
				break;
			case "shift":
				num = 4;
				break;
			default:
				num = -1;
				break;
			}
			int num2 = num;
			if (num2 < 0 || (modifiers & num2) != 0)
			{
				return false;
			}
			modifiers |= num2;
		}
		if (array.Length > 1 && modifiers == 0)
		{
			return false;
		}
		vk = KeyInterop.VirtualKeyFromKey(key);
		if (vk > 0 && vk <= 255)
		{
			return key != Key.None;
		}
		return false;
	}

	public string? Validate(VisionAction action, string binding)
	{
		if (binding == "Escape")
		{
			return "Escape ist für Abbrechen reserviert.";
		}
		if (string.IsNullOrWhiteSpace(binding))
		{
			return null;
		}
		if (binding.Contains("Win+", StringComparison.OrdinalIgnoreCase))
		{
			return "Windows-Tastenkombinationen sind reserviert.";
		}
		if (!TryParse(binding, out var modifiers, out var _, out var key))
		{
			return "Unbekannte Tastenkombination.";
		}
		if ((modifiers == 1 && (key == Key.Tab || key == Key.F4)) || (modifiers == 3 && key == Key.Delete) || (modifiers == 6 && key == Key.Escape))
		{
			return "Diese Kombination ist für Windows reserviert.";
		}
		if (modifiers == 0 && key != Key.Space)
		{
			return "Ohne Modifikatortaste wird nur Space im Einstellungsfenster unterstützt.";
		}
		if (modifiers != 0 && (modifiers & 3) == 0)
		{
			return "Bitte Strg oder Alt verwenden.";
		}
		foreach (VisionAction action2 in Actions)
		{
			if (action2 != action && string.Equals(Binding(action2), binding, StringComparison.OrdinalIgnoreCase))
			{
				return "Schon für " + Label(action2) + " vergeben.";
			}
		}
		return null;
	}

	public bool Configure(VisionAction action, string binding, out string status)
	{
		string text = Validate(action, binding);
		if (text != null)
		{
			status = text;
			return false;
		}
		string value = Binding(action);
		_settings.Hotkeys[action.ToString()] = binding;
		Reload();
		if (_settings.GlobalHotkeysEnabled && binding != "Space" && !string.IsNullOrEmpty(binding) && !_registered.ContainsValue(action))
		{
			_settings.Hotkeys[action.ToString()] = value;
			Reload();
			status = "Windows hat die Kombination nicht registriert (bereits belegt?).";
			return false;
		}
		_persist(_settings);
		status = (string.IsNullOrWhiteSpace(binding) ? "Tastenkombination entfernt." : "Gespeichert.");
		return true;
	}

	public void Reset()
	{
		_settings.Hotkeys.Clear();
		Reload();
		_persist(_settings);
	}

	public bool SetGlobal(bool enabled, out string message)
	{
		_settings.GlobalHotkeysEnabled = enabled;
		Reload();
		_persist(_settings);
		message = Status;
		if (enabled)
		{
			return !Status.Contains("nicht registriert", StringComparison.Ordinal);
		}
		return true;
	}

	public void Reload()
	{
		int[] array = _registered.Keys.ToArray();
		foreach (int id in array)
		{
			UnregisterHotKey(_hwnd, id);
		}
		_registered.Clear();
		if (!_settings.GlobalHotkeysEnabled)
		{
			Status = "Globale Hotkeys ausgeschaltet";
			return;
		}
		List<string> list = new List<string>();
		foreach (VisionAction action in Actions)
		{
			string text = Binding(action);
			if (string.IsNullOrWhiteSpace(text) || text == "Space")
			{
				continue;
			}
			if (Validate(action, text) != null)
			{
				list.Add(Label(action));
				continue;
			}
			if (!TryParse(text, out var modifiers, out var vk, out var _))
			{
				list.Add(Label(action));
				continue;
			}
			int num = (int)(100 + action);
			if (RegisterHotKey(_hwnd, num, modifiers | 0x4000, vk))
			{
				_registered[num] = action;
			}
			else
			{
				list.Add(Label(action));
			}
		}
		Status = ((list.Count == 0) ? $"Aktiv: {_registered.Count} Kombinationen registriert" : $"Aktiv: {_registered.Count}, nicht registriert: {string.Join(", ", list)}");
	}

	private nint WndHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
	{
		if (msg == 786 && _registered.TryGetValue(((IntPtr)wParam).ToInt32(), out var value))
		{
			handled = true;
			_execute(value);
		}
		return IntPtr.Zero;
	}

	public void ProcessFocusedKey(Key key, ModifierKeys modifiers)
	{
		string text = FromKey(key, modifiers);
		if (text == null)
		{
			return;
		}
		foreach (VisionAction action in Actions)
		{
			if (Binding(action).Equals(text, StringComparison.OrdinalIgnoreCase))
			{
				_execute(action);
				break;
			}
		}
	}

	public void Dispose()
	{
		int[] array = _registered.Keys.ToArray();
		foreach (int id in array)
		{
			UnregisterHotKey(_hwnd, id);
		}
		_registered.Clear();
		_source?.RemoveHook(_hook);
	}

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool RegisterHotKey(nint hwnd, int id, int modifiers, int key);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool UnregisterHotKey(nint hwnd, int id);
}
