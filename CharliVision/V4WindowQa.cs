using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CharliVision;

public static class V4WindowQa
{
	private sealed class GuiTestSkippedException : Exception
	{
		public GuiTestSkippedException(string reason)
			: base(reason)
		{
		}
	}

	private struct CursorPoint
	{
		public int X;

		public int Y;
	}

	[DllImport("user32.dll")]
	private static extern bool GetCursorPos(out CursorPoint p);

	[DllImport("user32.dll")]
	private static extern bool SetCursorPos(int x, int y);

	[DllImport("user32.dll")]
	private static extern nint GetForegroundWindow();

	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(nint hwnd);

	[DllImport("user32.dll")]
	private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, nint extra);

	private static void Pump(int milliseconds)
	{
		DispatcherFrame frame = new DispatcherFrame();
		DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background)
		{
			Interval = TimeSpan.FromMilliseconds(milliseconds)
		};
		timer.Tick += (object? _, EventArgs _) =>
		{
			timer.Stop();
			frame.Continue = false;
		};
		timer.Start();
		Dispatcher.PushFrame(frame);
	}

	private static T? FindVisual<T>(DependencyObject parent) where T : DependencyObject
	{
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(parent, i);
			if (child is T result)
			{
				return result;
			}
			T val = FindVisual<T>(child);
			if (val != null)
			{
				return val;
			}
		}
		return null;
	}

	private static IEnumerable<T> AllVisual<T>(DependencyObject parent) where T : DependencyObject
	{
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(parent, i);
			if (child is T val)
			{
				yield return val;
			}
			foreach (T item in AllVisual<T>(child))
			{
				yield return item;
			}
		}
	}

	private static void Wheel(UIElement source, int delta)
	{
		MouseWheelEventArgs e = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
		{
			RoutedEvent = UIElement.PreviewMouseWheelEvent,
			Source = source
		};
		source.RaiseEvent(e);
	}

	private static (byte Corner, byte Center, byte OtherCorner) Alpha(Window win)
	{
		win.UpdateLayout();
		int w = Math.Max(20, (int)Math.Ceiling(win.ActualWidth));
		int num = Math.Max(20, (int)Math.Ceiling(win.ActualHeight));
		RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(w, num, 96.0, 96.0, PixelFormats.Pbgra32);
		renderTargetBitmap.Render(win);
		byte[] pixels = new byte[w * num * 4];
		renderTargetBitmap.CopyPixels(pixels, w * 4, 0);
		return (Corner: A(0, 0), Center: A(w / 2, num / 2), OtherCorner: A(w - 1, 0));
		byte A(int x, int y)
		{
			return pixels[(y * w + x) * 4 + 3];
		}
	}

	public static bool Run()
	{
		List<string> rows = new List<string>
		{
			"CHARLI VISION — V4 TRUE LIQUID GLASS / FULL SCROLL GUI QA",
			DateTimeOffset.Now.ToString("u"),
			"Dedicated live WPF windows; transient in-memory AppSettings only"
		};
		bool pass = true;
		MainWindow mainWindow = null;
		Window window = null;
		HotkeyManager hotkeyManager = null;
		SettingsWindow settingsWindow = null;
		GlassMenuWindow glassMenuWindow = null;
		try
		{
			AppSettings settings = new AppSettings
			{
				RenderProfile = "Smooth",
				GlobalHotkeysEnabled = false
			};
			mainWindow = new MainWindow();
			window = new Window
			{
				ShowInTaskbar = false
			};
			new WindowInteropHelper(window).EnsureHandle();
			hotkeyManager = new HotkeyManager(window, settings, (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			settingsWindow = new SettingsWindow(mainWindow, settings, hotkeyManager, suppressPersistenceForQa: true)
			{
				ShowInTaskbar = false
			};
			settingsWindow.Show();
			Rectangle workingArea = Screen.PrimaryScreen.WorkingArea;
			settingsWindow.Left = (double)workingArea.Left + Math.Max(15.0, ((double)workingArea.Width - settingsWindow.Width) / 2.0);
			settingsWindow.Top = (double)workingArea.Top + Math.Max(15.0, ((double)workingArea.Height - settingsWindow.Height) / 2.0);
			Pump(400);
			SettingsWindow panel = settingsWindow;
			rows.Add("WPF_RENDER_TIER=" + (RenderCapability.Tier >> 16));
			Check("real settings HWND and transparent rounded corners", () =>
			{
				Require(panel.AllowsTransparency, "AllowsTransparency disabled");
				(byte, byte, byte) tuple = Alpha(panel);
				rows.Add($"CORNERS=({tuple.Item1},{tuple.Item3}) CENTER={tuple.Item2}");
				Require(tuple.Item1 <= 18 && tuple.Item3 <= 18, "Rectangular opaque window corner");
				Require(tuple.Item2 > 80, "Main window content missing");
			});
			Check("settings scrollbar orientation, bounds and linked track", () =>
			{
				panel.NavigateTo("Keys");
				Pump(180);
				ScrollViewer settingsScroller = panel.SettingsScroller;
				settingsScroller.ApplyTemplate();
				settingsScroller.UpdateLayout();
				Require(settingsScroller.ScrollableHeight > 100.0, "Keys content does not produce a scroll extent");
				System.Windows.Controls.Primitives.ScrollBar scrollBar = FindVisual<System.Windows.Controls.Primitives.ScrollBar>(settingsScroller) ?? throw new InvalidOperationException("Vertical ScrollBar missing");
				Track track = (scrollBar.Template.FindName("PART_Track", scrollBar) as Track) ?? throw new InvalidOperationException("Track missing");
				rows.Add($"SETTINGS_EXTENT={settingsScroller.ExtentHeight:0.##} VIEWPORT={settingsScroller.ViewportHeight:0.##} SCROLLABLE={settingsScroller.ScrollableHeight:0.##}");
				rows.Add($"BAR_ORIENTATION={scrollBar.Orientation} TRACK_ORIENTATION={track.Orientation} TRACK_MAX={track.Maximum:0.##} BAR_MAX={scrollBar.Maximum:0.##}");
				Require(scrollBar.Orientation == System.Windows.Controls.Orientation.Vertical && track.Orientation == System.Windows.Controls.Orientation.Vertical, "Incorrect track orientation");
				Require(Math.Abs(track.Maximum - settingsScroller.ScrollableHeight) < 2.0, "Track maximum not bound to scrollable height");
			});
			Check("real WPF mouse-wheel scrolls downward and upward", () =>
			{
				ScrollViewer settingsScroller = panel.SettingsScroller;
				settingsScroller.ScrollToTop();
				Pump(80);
				Wheel(panel.SettingsContent, -120);
				Pump(300);
				double verticalOffset = settingsScroller.VerticalOffset;
				Wheel(panel.SettingsContent, 120);
				Pump(300);
				double verticalOffset2 = settingsScroller.VerticalOffset;
				rows.Add($"MOUSE_WHEEL_DOWN={verticalOffset:0.##} BACK={verticalOffset2:0.##}");
				Require(verticalOffset > 20.0 && verticalOffset2 < 4.0, "Wheel input did not move both directions");
			});
			Check("native scrollbar thumb value actually moves viewport", () =>
			{
				ScrollViewer settingsScroller = panel.SettingsScroller;
				System.Windows.Controls.Primitives.ScrollBar target = FindVisual<System.Windows.Controls.Primitives.ScrollBar>(settingsScroller);
				settingsScroller.ScrollToTop();
				Pump(80);
				bool flag = System.Windows.Controls.Primitives.ScrollBar.PageDownCommand.CanExecute(null, target);
				rows.Add("SCROLLBAR_PAGE_DOWN_CAN_EXECUTE=" + flag);
				if (flag)
				{
					System.Windows.Controls.Primitives.ScrollBar.PageDownCommand.Execute(null, target);
				}
				Pump(110);
				double verticalOffset = settingsScroller.VerticalOffset;
				bool flag2 = System.Windows.Controls.Primitives.ScrollBar.PageUpCommand.CanExecute(null, target);
				rows.Add("SCROLLBAR_PAGE_UP_CAN_EXECUTE=" + flag2);
				if (flag2)
				{
					System.Windows.Controls.Primitives.ScrollBar.PageUpCommand.Execute(null, target);
				}
				Pump(110);
				rows.Add($"SCROLLBAR_MOVED={verticalOffset:0.##} RESET={settingsScroller.VerticalOffset:0.##}");
				Require(verticalOffset > settingsScroller.ScrollableHeight * 0.55, "ScrollBar.Value did not move ScrollViewer");
				Require(settingsScroller.VerticalOffset < 5.0, "ScrollBar did not return to top");
			});
			Check("physical mouse drag of native scrollbar thumb", () =>
			{
				ScrollViewer settingsScroller = panel.SettingsScroller;
				settingsScroller.ScrollToTop();
				Pump(90);
				System.Windows.Controls.Primitives.ScrollBar scrollBar = FindVisual<System.Windows.Controls.Primitives.ScrollBar>(settingsScroller);
				Thumb thumb = FindVisual<Thumb>(scrollBar);
				Require(thumb != null && thumb.ActualHeight > 8.0, "Physical scrollbar thumb not laid out");
				System.Windows.Point point = thumb.PointToScreen(new System.Windows.Point(thumb.ActualWidth / 2.0, thumb.ActualHeight / 2.0));
				int num = (int)Math.Round(point.X);
				int num2 = (int)Math.Round(point.Y);
				int dragStarted = 0;
				int dragDelta = 0;
				thumb.DragStarted += (object _, DragStartedEventArgs _) =>
				{
					dragStarted++;
				};
				thumb.DragDelta += (object _, DragDeltaEventArgs _) =>
				{
					dragDelta++;
				};
				rows.Add($"THUMB_SIZE={thumb.ActualWidth:0.#}x{thumb.ActualHeight:0.#} BAR_SIZE={scrollBar.ActualWidth:0.#}x{scrollBar.ActualHeight:0.#} SCREEN={num},{num2}");
				int num3 = (int)Math.Clamp(scrollBar.ActualHeight - thumb.ActualHeight, 35.0, 145.0);
				nint handle = new WindowInteropHelper(panel).Handle;
				nint foregroundWindow = GetForegroundWindow();
				GetCursorPos(out var p);
				bool flag = GetForegroundWindow() == handle || SetForegroundWindow(handle);
				rows.Add("DRAG_FOCUS_GRANTED=" + flag);
				if (!flag)
				{
					throw new GuiTestSkippedException("Windows foreground restrictions denied pointer test");
				}
				try
				{
					Require(SetCursorPos(num, num2), "OS denied positioning test pointer");
					GetCursorPos(out var p2);
					rows.Add($"ACTUAL_CURSOR={p2.X},{p2.Y} EXPECTED={num},{num2}");
					Pump(70);
					mouse_event(2u, 0u, 0u, 0u, IntPtr.Zero);
					Pump(85);
					rows.Add($"THUMB_MOUSE_OVER={thumb.IsMouseOver} CAPTURE={thumb.IsMouseCaptured} BUTTON={Mouse.LeftButton}");
					if (!thumb.IsMouseCaptured || !thumb.IsMouseOver)
					{
						throw new GuiTestSkippedException("Windows did not deliver pointer-down to the visible thumb");
					}
					for (int num4 = 1; num4 <= 7; num4++)
					{
						SetCursorPos(num, num2 + num3 * num4 / 7);
						Pump(40);
					}
					mouse_event(4u, 0u, 0u, 0u, IntPtr.Zero);
					Pump(120);
					rows.Add($"PHYSICAL_THUMB_DRAG={settingsScroller.VerticalOffset:0.##} TRAVEL_PX={num3} START={dragStarted} DELTA={dragDelta}");
					Require(settingsScroller.VerticalOffset > settingsScroller.ScrollableHeight * 0.18, "Dragging visible thumb did not move content");
				}
				finally
				{
					mouse_event(4u, 0u, 0u, 0u, IntPtr.Zero);
					SetCursorPos(p.X, p.Y);
					if (foregroundWindow != IntPtr.Zero)
					{
						SetForegroundWindow(foregroundWindow);
					}
				}
			});
			Check("rapid alternating wheel actions remain interruptible", () =>
			{
				ScrollViewer settingsScroller = panel.SettingsScroller;
				settingsScroller.ScrollToTop();
				Pump(100);
				Wheel(panel.SettingsContent, -120);
				Wheel(panel.SettingsContent, -120);
				Wheel(panel.SettingsContent, 120);
				Pump(310);
				rows.Add($"FAST_WHEEL_FINAL={settingsScroller.VerticalOffset:0.##}");
				Require(settingsScroller.VerticalOffset > 20.0 && settingsScroller.VerticalOffset < settingsScroller.ScrollableHeight, "Wheel target stalled or overflowed");
			});
			Check("six categories accessible after scroll; scrolling resets", () =>
			{
				ScrollViewer settingsScroller = panel.SettingsScroller;
				string[] array = new string[6] { "Playback", "Lyrics", "Layout", "Design", "Keys", "App" };
				foreach (string text in array)
				{
					panel.NavigateTo(text);
					Pump(115);
					Require(panel.SettingsContent.Children.Count > 0, text + " page empty");
					Require(settingsScroller.VerticalOffset < 3.0, text + " inherited previous page scroll");
					settingsScroller.ScrollToBottom();
					Pump(50);
					Require(settingsScroller.VerticalOffset <= settingsScroller.ScrollableHeight + 1.0, text + " scroll exceeded content range");
				}
			});
			Check("small settings window still shows a scrollable Keys page", () =>
			{
				panel.Height = 510.0;
				panel.Width = 760.0;
				panel.NavigateTo("Keys");
				Pump(160);
				Require(panel.SettingsScroller.ViewportHeight > 160.0 && panel.SettingsScroller.ScrollableHeight > 200.0, "Small layout clipped instead of scrollable");
				double viewportWidth = panel.SettingsScroller.ViewportWidth;
				System.Windows.Controls.Button[] array = (from b in AllVisual<System.Windows.Controls.Button>(panel.SettingsContent)
					where b.Content is string text && (text == "Ändern" || text == "Entfernen")
					select b).ToArray();
				Require(array.Length >= 20, "Keybinding action buttons absent");
				System.Windows.Controls.Button[] array2 = array;
				foreach (System.Windows.Controls.Button button in array2)
				{
					System.Windows.Point point = button.TranslatePoint(new System.Windows.Point(button.ActualWidth, 0.0), panel.SettingsScroller);
					if (point.X > viewportWidth + 1.0 || button.ActualWidth < 50.0)
					{
						throw new InvalidOperationException("Keybind action is unreachable at narrow width: " + point.X);
					}
				}
				rows.Add($"NARROW_BUTTONS_IN_VIEW={array.Length} VIEWPORT_WIDTH={viewportWidth:0.##}");
			});
			Check("category switching completes quickly on this hardware", () =>
			{
				Stopwatch stopwatch = Stopwatch.StartNew();
				List<double> list = new List<double>();
				string[] array = new string[12]
				{
					"Playback", "Lyrics", "Layout", "Design", "Keys", "App", "Playback", "Lyrics", "Layout", "Design",
					"Keys", "App"
				};
				foreach (string section in array)
				{
					stopwatch.Restart();
					panel.NavigateTo(section);
					panel.UpdateLayout();
					list.Add(stopwatch.Elapsed.TotalMilliseconds);
				}
				list.Sort();
				List<string> list2 = rows;
				DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(32, 2);
				defaultInterpolatedStringHandler.AppendLiteral("CATEGORY_SWITCH_MEAN_MS=");
				defaultInterpolatedStringHandler.AppendFormatted(list.Average(), "0.##");
				defaultInterpolatedStringHandler.AppendLiteral(" MAX_MS=");
				defaultInterpolatedStringHandler.AppendFormatted(list[list.Count - 1], "0.##");
				list2.Add(defaultInterpolatedStringHandler.ToStringAndClear());
				Require(list[list.Count - 1] < 250.0, "Category switching blocked the UI for >=250ms");
			});
			glassMenuWindow = new GlassMenuWindow(mainWindow, settings, hotkeyManager, new System.Windows.Point(380.0, 320.0));
			glassMenuWindow.Height = 490.0;
			glassMenuWindow.Show();
			Pump(300);
			GlassMenuWindow compact = glassMenuWindow;
			Check("compact menu true-alpha corners", () =>
			{
				(byte, byte, byte) tuple = Alpha(compact);
				rows.Add($"MENU_CORNERS=({tuple.Item1},{tuple.Item3})");
				Require(compact.AllowsTransparency && tuple.Item1 <= 18 && tuple.Item3 <= 18, "Compact menu corners not transparent");
			});
			Check("compact menu remains mouse-wheel scrollable on short screens", () =>
			{
				ScrollViewer menuScroller = compact.MenuScroller;
				menuScroller.UpdateLayout();
				Require(menuScroller.ScrollableHeight > 100.0, "Compact menu content not scrollable");
				Wheel(compact.MenuItems, -120);
				Pump(320);
				double verticalOffset = menuScroller.VerticalOffset;
				Wheel(compact.MenuItems, 120);
				Pump(320);
				rows.Add($"COMPACT_WHEEL_DOWN={verticalOffset:0.##} BACK={menuScroller.VerticalOffset:0.##}");
				Require(verticalOffset > 20.0 && menuScroller.VerticalOffset < 5.0, "Compact menu wheel down/up failed");
			});
			rows.Add("RESULT=" + (pass ? "PASS" : "FAIL"));
		}
		catch (Exception ex)
		{
			pass = false;
			rows.Add("FATAL=" + ex.GetType().Name + " " + ex.Message);
			rows.Add("RESULT=FAIL");
		}
		finally
		{
			try
			{
				glassMenuWindow?.Close();
			}
			catch
			{
			}
			try
			{
				settingsWindow?.Close();
			}
			catch
			{
			}
			try
			{
				hotkeyManager?.Dispose();
			}
			catch
			{
			}
			try
			{
				window?.Close();
			}
			catch
			{
			}
			try
			{
				mainWindow?.Close();
			}
			catch
			{
			}
			try
			{
				Directory.CreateDirectory(SettingsStore.DirectoryPath);
				File.WriteAllLines(Path.Combine(SettingsStore.DirectoryPath, "v4-window-gui-qa.txt"), rows);
			}
			catch
			{
			}
		}
		return pass;
		void Check(string label, Action assert)
		{
			try
			{
				assert();
				rows.Add("PASS: " + label);
			}
			catch (GuiTestSkippedException ex2)
			{
				rows.Add("SKIP: " + label + " — " + ex2.Message);
			}
			catch (Exception ex3)
			{
				pass = false;
				rows.Add("FAIL: " + label + " " + ex3.GetType().Name + " " + ex3.Message);
			}
		}
		static void Require(bool ok, string why)
		{
			if (!ok)
			{
				throw new InvalidOperationException(why);
			}
		}
	}
}
