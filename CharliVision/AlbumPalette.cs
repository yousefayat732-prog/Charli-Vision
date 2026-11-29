using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CharliVision;

public readonly record struct AlbumPalette(Color Accent, Color Secondary, Color Highlight, bool Monochrome)
{
	public static AlbumPalette Neutral => new AlbumPalette(Color.FromRgb(186, 204, 220), Color.FromRgb(141, 162, 180), Color.FromRgb(246, 249, 253), Monochrome: true);

	public static AlbumPalette Default => new AlbumPalette(Color.FromRgb(245, 108, 38), Color.FromRgb(249, 151, 66), Color.FromRgb(byte.MaxValue, 236, 219), Monochrome: false);

	public static Color Mix(Color a, Color b, double t)
	{
		t = Math.Clamp(t, 0.0, 1.0);
		return Color.FromArgb(lerp(a.A, b.A), lerp(a.R, b.R), lerp(a.G, b.G), lerp(a.B, b.B));
		byte lerp(byte x, byte y)
		{
			return (byte)Math.Clamp(Math.Round((double)(int)x + (double)(y - x) * t), 0.0, 255.0);
		}
	}

	public static AlbumPalette Lerp(AlbumPalette a, AlbumPalette b, double t)
	{
		return new AlbumPalette(Mix(a.Accent, b.Accent, t), Mix(a.Secondary, b.Secondary, t), Mix(a.Highlight, b.Highlight, t), (t >= 0.5) ? b.Monochrome : a.Monochrome);
	}

	public static AlbumPalette Analyze(BitmapSource? cover)
	{
		if (cover == null)
		{
			return Default;
		}
		try
		{
			if (!cover.IsFrozen)
			{
				return Default;
			}
			BitmapSource bitmapSource = cover;
			if (cover.PixelWidth > 96 || cover.PixelHeight > 96)
			{
				double num = Math.Min(96.0 / (double)cover.PixelWidth, 96.0 / (double)cover.PixelHeight);
				TransformedBitmap transformedBitmap = new TransformedBitmap(cover, new ScaleTransform(num, num));
				transformedBitmap.Freeze();
				bitmapSource = transformedBitmap;
			}
			if (bitmapSource.Format != PixelFormats.Bgra32 && bitmapSource.Format != PixelFormats.Pbgra32)
			{
				FormatConvertedBitmap formatConvertedBitmap = new FormatConvertedBitmap(bitmapSource, PixelFormats.Bgra32, null, 0.0);
				formatConvertedBitmap.Freeze();
				bitmapSource = formatConvertedBitmap;
			}
			int pixelWidth = bitmapSource.PixelWidth;
			int pixelHeight = bitmapSource.PixelHeight;
			byte[] array = new byte[checked(pixelWidth * pixelHeight * 4)];
			bitmapSource.CopyPixels(array, pixelWidth * 4, 0);
			double[] array2 = new double[24];
			double[] array3 = new double[24];
			double[] array4 = new double[24];
			double[] array5 = new double[24];
			double num2 = 0.0;
			double num3 = 0.0;
			for (int i = 0; i < array.Length; i += 4)
			{
				double num4 = (double)(int)array[i] / 255.0;
				double num5 = (double)(int)array[i + 1] / 255.0;
				double num6 = (double)(int)array[i + 2] / 255.0;
				if (array[i + 3] < 80)
				{
					continue;
				}
				double num7 = Math.Max(num6, Math.Max(num5, num4));
				double num8 = Math.Min(num6, Math.Min(num5, num4));
				double num9 = num7 - num8;
				double num10 = ((num7 <= 0.001) ? 0.0 : (num9 / num7));
				if (!(num7 < 0.075) && (!(num7 > 0.975) || !(num10 < 0.08)))
				{
					if (num10 < 0.2)
					{
						num2++;
						continue;
					}
					num3++;
					double num11;
					if (num9 < 0.0001)
					{
						num11 = 0.0;
					}
					else if (num7 == num6)
					{
						num11 = (num5 - num4) / num9;
					}
					else
					{
						num11 = ((num7 != num5) ? (4.0 + (num6 - num5) / num9) : (2.0 + (num4 - num6) / num9));
					}
					num11 = (num11 * 60.0 + 360.0) % 360.0;
					int num12 = Math.Clamp((int)(num11 / 15.0), 0, 23);
					double num13 = (0.3 + num10 * num10 * 1.7) * Math.Sqrt(Math.Max(0.06, num7));
					array2[num12] += num13;
					array3[num12] += num11 * num13;
					array4[num12] += num10 * num13;
					array5[num12] += num7 * num13;
				}
			}
			if (num3 < Math.Max(8.0, num2 * 0.12))
			{
				return new AlbumPalette(Color.FromRgb(204, 212, 221), Color.FromRgb(153, 166, 185), Color.FromRgb(250, 250, 250), Monochrome: true);
			}
			int num14 = 0;
			for (int j = 1; j < 24; j++)
			{
				if (array2[j] > array2[num14])
				{
					num14 = j;
				}
			}
			int num15 = (num14 + 1) % 24;
			int num16 = (num14 + 23) % 24;
			double num17 = array2[num14];
			double num18 = array3[num14];
			double num19 = array4[num14];
			double num20 = array5[num14];
			int[] array6 = new int[2] { num15, num16 };
			foreach (int num21 in array6)
			{
				if (!(array2[num21] < array2[num14] * 0.18))
				{
					num17 += array2[num21];
					num19 += array4[num21];
					num20 += array5[num21];
					double num22 = array3[num21] / Math.Max(0.001, array2[num21]);
					double num23 = array3[num14] / Math.Max(0.001, array2[num14]);
					if (num22 - num23 > 180.0)
					{
						num22 -= 360.0;
					}
					if (num23 - num22 > 180.0)
					{
						num22 += 360.0;
					}
					num18 += num22 * array2[num21];
				}
			}
			double num24 = (num18 / Math.Max(0.001, num17) + 360.0) % 360.0;
			double num25 = Math.Clamp(num19 / num17, 0.42, 0.82);
			double value = Math.Clamp(num20 / num17, 0.63, 0.93);
			Color color = FromHsv(num24, num25, value);
			int num26 = -1;
			for (int l = 0; l < 24; l++)
			{
				double num27 = Math.Abs((double)(l * 15) - num24);
				num27 = Math.Min(num27, 360.0 - num27);
				if (num27 > 24.0 && num27 < 105.0 && (num26 < 0 || array2[l] > array2[num26]))
				{
					num26 = l;
				}
			}
			Color secondary = FromHsv((num26 >= 0 && array2[num26] > 0.15 * array2[num14]) ? (array3[num26] / array2[num26]) : ((num24 + 27.0) % 360.0), Math.Clamp(num25 * 0.8, 0.3, 0.7), 0.92);
			Color highlight = Mix(color, Color.FromRgb(byte.MaxValue, byte.MaxValue, byte.MaxValue), 0.68);
			return new AlbumPalette(color, secondary, highlight, Monochrome: false);
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			return Default;
		}
	}

	private static Color FromHsv(double hue, double saturation, double value)
	{
		hue = (hue + 360.0) % 360.0;
		double num = value * saturation;
		double num2 = num * (1.0 - Math.Abs(hue / 60.0 % 2.0 - 1.0));
		double num3 = value - num;
		double num4 = hue / 60.0;
		var (num5, num6, num7) = ((num4 < 1.0) ? (num, num2, 0.0) : ((num4 < 2.0) ? (num2, num, 0.0) : ((num4 < 3.0) ? (0.0, num, num2) : ((num4 < 4.0) ? (0.0, num2, num) : ((!(num4 < 5.0)) ? (num, 0.0, num2) : (num2, 0.0, num))))));
		return Color.FromRgb((byte)((num5 + num3) * 255.0), (byte)((num6 + num3) * 255.0), (byte)((num7 + num3) * 255.0));
	}
}
