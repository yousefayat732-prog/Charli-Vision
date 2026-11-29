using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CharliVision;

internal static class AtmosphereMask
{
	internal static ImageBrush Create()
	{
		byte[] array = new byte[163840];
		for (int i = 0; i < 160; i++)
		{
			for (int j = 0; j < 256; j++)
			{
				double num = (double)j / 255.0;
				double num2 = (double)i / 159.0;
				double num3 = (num - 0.5) * 2.0;
				double num4 = (num2 - 0.5) * 2.0;
				double num5 = Math.Exp(-2.5 * (num3 * num3 + num4 * num4));
				double num6 = Smooth(Math.Min(Math.Min(num, 1.0 - num), Math.Min(num2, 1.0 - num2)) / 0.22);
				double num7 = (double)((j * 73 + i * 151) % 17 - 8) / 17.0;
				byte b = (byte)Math.Clamp(Math.Round(num5 * num6 * 255.0 + num7), 0.0, 255.0);
				if (j == 0 || i == 0 || j == 255 || i == 159)
				{
					b = 0;
				}
				int num8 = (i * 256 + j) * 4;
				array[num8] = (array[num8 + 1] = (array[num8 + 2] = (array[num8 + 3] = b)));
			}
		}
		BitmapSource bitmapSource = BitmapSource.Create(256, 160, 96.0, 96.0, PixelFormats.Pbgra32, null, array, 1024);
		bitmapSource.Freeze();
		ImageBrush imageBrush = new ImageBrush(bitmapSource);
		imageBrush.Stretch = Stretch.Fill;
		imageBrush.Freeze();
		return imageBrush;
		static double Smooth(double v)
		{
			v = Math.Clamp(v, 0.0, 1.0);
			return v * v * (3.0 - 2.0 * v);
		}
	}
}
