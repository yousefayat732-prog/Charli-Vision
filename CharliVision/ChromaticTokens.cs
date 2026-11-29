using System;
using System.Windows.Media;

namespace CharliVision;

public readonly record struct ChromaticTokens(AlbumPalette Palette, Color Accent, Color Icon, Color TextPrimary, Color TextSecondary, Color TextActive, Color MicroText, Color GlassBorder, Color GlassGlow, Color GlassSurface, Color HoverSurface, Color KaraokeHighlight)
{
	private static readonly Color Canvas = Color.FromRgb(18, 29, 39);

	private static double Linear(byte channel)
	{
		double num = (double)(int)channel / 255.0;
		if (!(num <= 0.04045))
		{
			return Math.Pow((num + 0.055) / 1.055, 2.4);
		}
		return num / 12.92;
	}

	private static double Luminance(Color c)
	{
		return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
	}

	public static double Contrast(Color a, Color b)
	{
		double val = Luminance(a);
		double val2 = Luminance(b);
		return (Math.Max(val, val2) + 0.05) / (Math.Min(val, val2) + 0.05);
	}

	public static Color Readable(Color proposed, double minimum = 4.5)
	{
		if (Contrast(proposed, Canvas) >= minimum)
		{
			return proposed;
		}
		Color white = Colors.White;
		for (int i = 1; i <= 32; i++)
		{
			Color color = AlbumPalette.Mix(proposed, white, (double)i / 32.0);
			if (Contrast(color, Canvas) >= minimum)
			{
				return color;
			}
		}
		return white;
	}

	public static ChromaticTokens From(AlbumPalette palette)
	{
		Color accent = palette.Accent;
		Color icon = Readable(AlbumPalette.Mix(palette.Highlight, Colors.White, 0.27), 5.0);
		Color textPrimary = Readable(AlbumPalette.Mix(Color.FromRgb(248, 250, 253), palette.Highlight, 0.2), 7.0);
		Color textSecondary = Readable(AlbumPalette.Mix(Color.FromRgb(178, 194, 207), palette.Secondary, 0.2));
		Color textActive = Readable(AlbumPalette.Mix(accent, palette.Highlight, 0.48));
		Color microText = Readable(AlbumPalette.Mix(Color.FromRgb(169, 189, 201), palette.Secondary, 0.14));
		return new ChromaticTokens(palette, accent, icon, textPrimary, textSecondary, textActive, microText, Color.FromArgb(130, accent.R, accent.G, accent.B), Color.FromArgb(90, accent.R, accent.G, accent.B), Color.FromArgb(223, (byte)(16 + accent.R / 22), (byte)(23 + accent.G / 24), (byte)(31 + accent.B / 24)), Color.FromArgb(50, accent.R, accent.G, accent.B), Readable(AlbumPalette.Mix(accent, palette.Highlight, 0.53)));
	}
}
