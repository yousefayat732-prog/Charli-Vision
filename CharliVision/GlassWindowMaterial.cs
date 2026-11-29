using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace CharliVision;

internal static class GlassWindowMaterial
{
	[DllImport("dwmapi.dll")]
	private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int valueBytes);

	internal static bool Apply(Window window, bool transient = false)
	{
		if (window.AllowsTransparency || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
		{
			return false;
		}
		try
		{
			nint handle = new WindowInteropHelper(window).Handle;
			if (handle == IntPtr.Zero)
			{
				return false;
			}
			int value = 1;
			DwmSetWindowAttribute(handle, 20, ref value, 4);
			value = 2;
			DwmSetWindowAttribute(handle, 33, ref value, 4);
			value = (transient ? 3 : 2);
			return DwmSetWindowAttribute(handle, 38, ref value, 4) == 0;
		}
		catch (DllNotFoundException)
		{
			return false;
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}
		catch (ArgumentException)
		{
			return false;
		}
	}

	private static Color Tone(Color color, int alpha, double towardNeutral = 0.14)
	{
		Color color2 = AlbumPalette.Mix(Color.FromRgb(23, 34, 46), color, towardNeutral);
		return Color.FromArgb((byte)alpha, color2.R, color2.G, color2.B);
	}

	private static LinearGradientBrush Gradient(Color a, Color b)
	{
		LinearGradientBrush linearGradientBrush = new LinearGradientBrush(a, b, new Point(0.0, 0.0), new Point(1.0, 1.0));
		linearGradientBrush.Freeze();
		return linearGradientBrush;
	}

	internal static Brush Header(ChromaticTokens t)
	{
		return Gradient(Tone(t.Accent, 176, 0.18), Tone(t.Palette.Secondary, 161, 0.08));
	}

	internal static Brush Sidebar(ChromaticTokens t)
	{
		return Gradient(Tone(t.Palette.Secondary, 149, 0.15), Color.FromArgb(131, 16, 30, 40));
	}

	internal static Brush Footer(ChromaticTokens t)
	{
		return Gradient(Tone(t.Accent, 165, 0.12), Color.FromArgb(142, 18, 33, 42));
	}

	internal static Brush Card(ChromaticTokens t)
	{
		var brush = new LinearGradientBrush { StartPoint=new Point(0,0), EndPoint=new Point(1,1) };
        brush.GradientStops.Add(new GradientStop(Tone(t.Palette.Highlight,160,.18),0));
        brush.GradientStops.Add(new GradientStop(Tone(t.Accent,145,.12),.26));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(133,25,41,51),1));
        brush.Freeze();
        return brush;
	}

	internal static Brush Button(ChromaticTokens t)
	{
		return Gradient(Tone(t.Accent, 131, 0.16), Color.FromArgb(123, 46, 67, 82));
	}

	internal static Brush IconTile(ChromaticTokens t)
	{
		return Gradient(Color.FromArgb(122, t.Palette.Highlight.R, t.Palette.Highlight.G, t.Palette.Highlight.B), Tone(t.Accent, 128));
	}

	internal static Brush Ambient(ChromaticTokens t)
	{
		Color accent = t.Accent;
		RadialGradientBrush radialGradientBrush = new RadialGradientBrush();
		radialGradientBrush.Center = new Point(0.64, 0.2);
		radialGradientBrush.GradientOrigin = new Point(0.64, 0.2);
		radialGradientBrush.RadiusX = 0.79;
		radialGradientBrush.RadiusY = 0.88;
		radialGradientBrush.GradientStops = new GradientStopCollection
		{
			new GradientStop(Color.FromArgb(78, accent.R, accent.G, accent.B), 0.0),
			new GradientStop(Color.FromArgb(25, accent.R, accent.G, accent.B), 0.43),
			new GradientStop(Colors.Transparent, 1.0)
		};
		radialGradientBrush.Freeze();
		return radialGradientBrush;
	}
}
