using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CharliVision;

public sealed class VinylVisual : FrameworkElement
{
	private const int Bars = 92;

	private const int PaletteSteps = 24;

	private const double RecordRadius = 139.0;

	private readonly float[] _display = new float[92];

	private readonly Pen _centerNeedle = PenFor(Color.FromArgb(112, 220, 224, 228), 0.55);

	private static readonly Geometry _discCutout = MakeDiscCutout();

	private static readonly Brush _darkSpindle = Solid(Color.FromRgb(17, 19, 23));

	private float[]? _audio;

	private double _angle;

	private double _speed;

	private double _coverFade = 1.0;

	private double _paletteFade = 1.0;

	private double _bassEnergy;

	private bool _playing;

	private BitmapSource? _cover;

	private BitmapSource? _previousCover;

	private BitmapSource? _coverTexture;

	private BitmapSource? _previousCoverTexture;

	private const int CoverTexturePixels = 512;

	private AlbumPalette _from = AlbumPalette.Default;

	private AlbumPalette _target = AlbumPalette.Default;

	private AlbumPalette _current = AlbumPalette.Default;

	private int _lastPaletteStep = -1;

	private DrawingGroup _grooves = new DrawingGroup();

	private BitmapSource? _grooveTexture;

	private Brush _body = Brushes.Black;

	private Brush _reflection = Brushes.Transparent;

	private Brush _ambientHalo = Brushes.Transparent;

	private Brush _coverFallback = Brushes.Black;

	private Brush _coverVignette = Brushes.Transparent;

	private Brush _arcLight = Brushes.Transparent;

	private Pen _outerEdge = PenFor(Colors.Gray, 1.0);

	private Pen _labelEdge = PenFor(Colors.Gray, 1.0);

	private Pen _labelShadow = PenFor(Colors.Black, 2.0);

	private Pen _innerSheen = PenFor(Colors.Gray, 1.0);


	private readonly Geometry _coverClip = new EllipseGeometry(new Point(0.0, 0.0), 63.1, 63.1);

	private readonly RotateTransform _rotateRecord = new RotateTransform();

	// The artwork and grooves share one rotation and one centre.
	private readonly ScaleTransform _recordScale = new ScaleTransform(0.78, 0.78);
	private const int WaveSamples = 144;
	private readonly double[] _waveCos = new double[WaveSamples];
	private readonly double[] _waveSin = new double[WaveSamples];
	private readonly double[] _waveRadius = new double[WaveSamples];
	private Brush _waveFill = Brushes.Transparent;
	private Pen _waveOutline = PenFor(Colors.DeepSkyBlue, 1.0);
	private Pen _renaissanceDetail = PenFor(Color.FromArgb(110,168,199,221), 1.0);
    private Pen _renaissanceCore = PenFor(Color.FromArgb(110,168,199,221), 1.0);
    private Pen _waveGlow = PenFor(Color.FromArgb(32, 0, 190, 255), 3.2);
	private double _flowAngle;
	private double _flowSpeed;
	private double _wavePhase1;
	private double _wavePhase2;
	private double _midEnergy;
	private double _highEnergy;
	private double _waveAge = 1;
	private StreamGeometry? _waveGeometry;
	private StreamGeometry? _waveOutlineGeometry;
    private bool _waveCachedHyper;
    private readonly float[] _waveRenderedLevels = new float[Bars];
    private double _waveRenderedAngle;
    private readonly FluidPulseRing _fluidRing = new();
    private double _fluidSafeLimit = -1;
    private static readonly Geometry HyperWaveClip = CreateHyperWaveClip();

    private static Geometry CreateHyperWaveClip()
    {
        var geometry = new GeometryGroup { FillRule = FillRule.EvenOdd };
        geometry.Children.Add(new EllipseGeometry(new Point(0, 0), 175, 175));
        geometry.Children.Add(new EllipseGeometry(new Point(0, 0), 108.6, 108.6));
        geometry.Freeze();
        return geometry;
    }

    private bool HyperWaveNeedsRefresh()
    {
        bool active = AnySpectrum();
        if (_waveAge >= 1.0 / 30 && active) return true;
        for (int i = 0; i < Bars; i++)
            if (Math.Abs(_display[i] - _waveRenderedLevels[i]) > .014f || (!active && _waveRenderedLevels[i] > .003f)) return true;
        return false;
    }

	private readonly TranslateTransform _centerShift = new TranslateTransform();

	private readonly ScaleTransform _drawingScale = new ScaleTransform();

	private readonly Geometry _arc1 = MakeArc(75.0, 136.0, -65.0, -5.0);

	private readonly Geometry _arc2 = MakeArc(84.0, 135.0, 118.0, 166.0);

	private VinylQuality _quality = VinylQuality.Balanced;

	private bool _centerTransparent = true;

	internal static double SpectrumTipWithGlow => SpectrumTipRadius(1.0) + 4.65;

	public bool CachedCoverFrozen
	{
		get
		{
			if (_coverTexture != null)
			{
				return _coverTexture.IsFrozen;
			}
			return true;
		}
	}

	public int CachedCoverPixelWidth => _coverTexture?.PixelWidth ?? 0;

	public AlbumPalette CurrentPalette => _current;

	public VinylQuality Quality => _quality;

	public bool CoverRotates { get; set; } = true;

	public bool CenterTransparent
	{
		get
		{
			return _centerTransparent;
		}
		set
		{
			if (_centerTransparent != value)
			{
				_centerTransparent = value;
				InvalidateVisual();
			}
		}
	}

	public bool RotationEnabled { get; set; } = true;

	public double TargetRotationRpm { get; set; } = 33.333;

    public bool HyperPulseEnabled { get; set; } = true;

	public double SmoothingFactor { get; set; } = 1.0;

	public bool CachedMaterialFrozen
	{
		get
		{
			if (_grooves.IsFrozen)
			{
				return _grooveTexture?.IsFrozen ?? false;
			}
			return false;
		}
	}

	public double RotationDegrees => _angle;

	public double RotationSpeed => _speed;

	public double LastRenderMs { get; private set; }

    internal Action<long>? QaRendered { get; set; }
    internal double QaRenderedBand(double low,double high){
        double max=0;for(int i=0;i<Bars;i++){double f=HyperPulseDsp.BandCenter(i);if(f>=low&&f<high)max=Math.Max(max,_waveRenderedLevels[i]);}return max;
    }
    internal void QaDraw(DrawingContext dc) => OnRender(dc);
    internal double QaWaveMaxRadius
    {
        get
        {
            if (HyperPulseEnabled) return _fluidRing.MaxExtent > 0 ? _fluidRing.MaxExtent + _waveGlow.Thickness / 2 : 0;
            double maximum = 0;
            foreach (double radius in _waveRadius) maximum = Math.Max(maximum, radius);
            return maximum + _waveGlow.Thickness / 2;
        }
    }

	public int GrooveCount { get; private set; }

	internal static double SpectrumTipRadius(double normalized)
	{
		return 154.9 + 14.45 * Math.Pow(Math.Clamp(normalized, 0.0, 1.0), 0.83);
	}

	internal static double LiquidRadius(double angle, double audio, double phase1, double phase2, double bass, double mids, double highs)
	{
		double shape = .5 + (.20 + .08 * bass) * Math.Sin(5 * angle + .45 + phase1)
			+ (.13 + .07 * mids) * Math.Sin(7 * angle + 1.25 - phase2)
			+ .09 * Math.Sin(3 * angle - .7 + phase2)
			+ .035 * highs * Math.Sin(11 * angle + phase1);
		double level = Math.Clamp(audio, 0, 1);
		// A soft knee keeps strong transients inside the same safe drawing area.
		double compressed = (1.0 - Math.Exp(-2.0 * level)) / (1.0 - Math.Exp(-2.0));
		return Math.Clamp(116 + 22 * shape + 14 * compressed, 116, 150);
	}

    internal static double HyperPulseRadius(double angle, double audio, double phase1, double phase2, double bass, double mids, double highs)
    {
        double shape = .5 + (.20 + .08 * bass) * Math.Sin(5 * angle + .45 + phase1)
            + (.13 + .07 * mids) * Math.Sin(7 * angle + 1.25 - phase2)
            + .09 * Math.Sin(3 * angle - .7 + phase2)
            + .035 * highs * Math.Sin(11 * angle + phase1);
        double idleRadius = 116 + 11 * Math.Clamp(shape, 0, 1);
        // Keep a minimum 7px radial reserve for stroke/glow in the 350px viewport.
        double level = double.IsFinite(audio) ? Math.Clamp(audio, 0, 1) : 0;
        return idleRadius + (168 - idleRadius) * Math.Pow(level, .82);
    }

	internal double FlowDegrees => _flowAngle * 180.0 / Math.PI;
	internal double FlowSpeedDegrees => _flowSpeed * 180.0 / Math.PI;

	internal static (double X, double Y) SpectrumPoint(int bar, double normalized)
	{
		double num = Math.PI * 2.0 * (double)bar / 92.0 - Math.PI / 2.0;
		double num2 = SpectrumTipRadius(normalized);
		return (X: num2 * Math.Cos(num), Y: num2 * Math.Sin(num));
	}

	public float SpectrumValue(int index)
	{
		if (index < 0 || index >= 92)
		{
			return 0f;
		}
		return _display[index];
	}

	public VinylVisual()
	{
		for (int i = 0; i < WaveSamples; i++)
		{
			double a = Math.PI * 2.0 * i / WaveSamples - Math.PI / 2.0;
			_waveCos[i] = Math.Cos(a);
			_waveSin[i] = Math.Sin(a);
		}
		RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
		RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
		BuildGrooves();
		UpdateResources(_current);
		Cursor = Cursors.Hand;
		IsHitTestVisible = true;
	}

	private static SolidColorBrush Solid(Color color)
	{
		SolidColorBrush solidColorBrush = new SolidColorBrush(color);
		solidColorBrush.Freeze();
		return solidColorBrush;
	}

	private static Pen PenFor(Color color, double width)
	{
		Pen pen = new Pen(Solid(color), width);
		pen.StartLineCap = PenLineCap.Round;
		pen.EndLineCap = PenLineCap.Round;
		pen.LineJoin = PenLineJoin.Round;
		pen.Freeze();
		return pen;
	}

	private static Brush Radial(params GradientStop[] stops)
	{
		RadialGradientBrush radialGradientBrush = new RadialGradientBrush(new GradientStopCollection(stops));
		radialGradientBrush.Center = new Point(0.5, 0.5);
		radialGradientBrush.GradientOrigin = new Point(0.38, 0.31);
		radialGradientBrush.RadiusX = 0.65;
		radialGradientBrush.RadiusY = 0.68;
		radialGradientBrush.Freeze();
		return radialGradientBrush;
	}

	private static Geometry MakeArc(double inner, double outer, double a0, double a1)
	{
		StreamGeometry streamGeometry = new StreamGeometry();
		using (StreamGeometryContext streamGeometryContext = streamGeometry.Open())
		{
			streamGeometryContext.BeginFigure(P(outer, a0), isFilled: true, isClosed: true);
			streamGeometryContext.ArcTo(P(outer, a1), new Size(outer, outer), 0.0, Math.Abs(a1 - a0) > 180.0, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
			streamGeometryContext.LineTo(P(inner, a1), isStroked: true, isSmoothJoin: false);
			streamGeometryContext.ArcTo(P(inner, a0), new Size(inner, inner), 0.0, Math.Abs(a1 - a0) > 180.0, SweepDirection.Counterclockwise, isStroked: true, isSmoothJoin: false);
		}
		streamGeometry.Freeze();
		return streamGeometry;
		static Point P(double radius, double degrees)
		{
			double num = degrees * Math.PI / 180.0;
			return new Point(radius * Math.Cos(num), radius * Math.Sin(num));
		}
	}

	private static Geometry MakeDiscCutout()
	{
		CombinedGeometry combinedGeometry = new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(new Point(0.0, 0.0), 139.5, 139.5), new EllipseGeometry(new Point(0.0, 0.0), 4.0, 4.0));
		combinedGeometry.Freeze();
		return combinedGeometry;
	}

	private static double Hash01(int i)
	{
		int num = i * 747796405 + -1403630843;
		int num2 = (num ^ (num >>> 16)) * -2048144777;
		return (double)(uint)((num2 ^ (num2 >>> 13)) & 0xFFFF) / 65535.0;
	}

	private void BuildGrooves()
	{
		DrawingGroup drawingGroup = new DrawingGroup();
		int grooveCount = 0;
		using (DrawingContext drawingContext = drawingGroup.Open())
		{
			double num = 67.1;
			while (num < 137.2)
			{
				int num2 = grooveCount++;
				double num3 = Hash01(num2 + 7);
				double num4 = ((_quality == VinylQuality.UltraLight) ? 2.1 : 0.83) + ((_quality == VinylQuality.UltraLight) ? 0.33 : 0.41) * num3;
				num += num4;
				if (num > 137.6)
				{
					break;
				}
				if (num2 % 17 == 9)
				{
					continue;
				}
				int num5;
				int num6;
				if (num2 % 21 != 5)
				{
					num5 = ((num2 % 29 == 14) ? 1 : 0);
					if (num5 == 0)
					{
						num6 = 10 + (int)(num3 * 18.0);
						goto IL_00c0;
					}
				}
				else
				{
					num5 = 1;
				}
				num6 = 28;
				goto IL_00c0;
				IL_00c0:
				byte a = (byte)num6;
				double width = ((num5 != 0) ? 0.65 : (0.25 + 0.24 * Hash01(num2 + 167)));
				Color color = Color.FromArgb(a, (byte)(120.0 + 25.0 * num3), (byte)(127.0 + 19.0 * num3), (byte)(136.0 + 19.0 * num3));
				drawingContext.DrawEllipse(null, PenFor(color, width), new Point(0.0, 0.0), num, num);
				if (_quality == VinylQuality.Cinematic && num2 % 12 == 2)
				{
					Geometry geometry = MakeArc(num - 0.03, num + 0.03, 12.0 + 65.0 * Hash01(num2 + 77), 46.0 + 65.0 * Hash01(num2 + 77));
					drawingContext.DrawGeometry(Solid(Color.FromArgb(19, 211, 221, 239)), null, geometry);
				}
			}
		}
		drawingGroup.Freeze();
		_grooves = drawingGroup;
		GrooveCount = grooveCount;
		int num7 = _quality switch
		{
			VinylQuality.UltraLight => 448, 
			VinylQuality.Cinematic => 768, 
			_ => 640, 
		};
		DrawingVisual drawingVisual = new DrawingVisual();
		using (DrawingContext drawingContext2 = drawingVisual.RenderOpen())
		{
			drawingContext2.PushTransform(new TranslateTransform((double)num7 / 2.0, (double)num7 / 2.0));
			double num8 = (double)num7 / 278.0;
			drawingContext2.PushTransform(new ScaleTransform(num8, num8));
			drawingContext2.DrawDrawing(drawingGroup);
			drawingContext2.Pop();
			drawingContext2.Pop();
		}
		RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(num7, num7, 96.0, 96.0, PixelFormats.Pbgra32);
		renderTargetBitmap.Render(drawingVisual);
		renderTargetBitmap.Freeze();
		_grooveTexture = renderTargetBitmap;
	}

	public void SetQuality(VinylQuality quality)
	{
		if (_quality != quality)
		{
			_quality = quality;
			_waveAge = 1;
			BuildGrooves();
			InvalidateVisual();
		}
	}

	public void SetPalette(AlbumPalette palette)
	{
		if (!_target.Equals(palette))
		{
			_from = _current;
			_target = palette;
			_paletteFade = 0.0;
			_lastPaletteStep = -1;
			InvalidateVisual();
		}
	}

	public void SetPaletteImmediate(AlbumPalette palette)
	{
		if (!_current.Equals(palette))
		{
			_from = palette;
			_target = palette;
			_current = palette;
			_paletteFade = 1.0;
			_lastPaletteStep = 24;
			UpdateResources(palette);
			InvalidateVisual();
		}
	}

	private static BitmapSource? RasterizeCover(BitmapSource? art)
	{
		if (art == null)
		{
			return null;
		}
		DrawingVisual drawingVisual = new DrawingVisual();
		using (DrawingContext drawingContext = drawingVisual.RenderOpen())
		{
			drawingContext.PushClip(new EllipseGeometry(new Point(256.0, 256.0), 255.5, 255.5));
			double num = (double)art.PixelWidth / (double)Math.Max(1, art.PixelHeight);
			double num2 = ((num >= 1.0) ? (512.0 * num) : 512.0);
			double num3 = ((num >= 1.0) ? 512.0 : (512.0 / num));
			drawingContext.DrawImage(art, new Rect((512.0 - num2) / 2.0, (512.0 - num3) / 2.0, num2, num3));
			drawingContext.Pop();
		}
		RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(512, 512, 96.0, 96.0, PixelFormats.Pbgra32);
		renderTargetBitmap.Render(drawingVisual);
		renderTargetBitmap.Freeze();
		return renderTargetBitmap;
	}

	public void SetTrack(bool playing, BitmapSource? cover, bool changed)
	{
		_playing = playing;
		if (changed)
		{
			_previousCover = _cover;
			_previousCoverTexture = _coverTexture;
			_cover = cover;
			_coverTexture = RasterizeCover(cover);
			_coverFade = 0.0;
		}
		InvalidateVisual();
	}

	public void Tick(double dt, float[]? levels)
	{
		dt = (double.IsFinite(dt) ? Math.Max(0.0, dt) : 0.0);
		_waveAge += dt;
		double num = (double.IsFinite(TargetRotationRpm) ? Math.Clamp(TargetRotationRpm, 8.0, 52.0) : 33.333);
		double num2 = ((_playing && RotationEnabled) ? (num * 6.0) : 0.0);
		double num3;
		if (_playing)
		{
			num3 = ((Math.Abs(num - 33.333) > 0.05) ? 2.6 : 0.36);
		}
		else
		{
			num3 = 0.48;
		}
		double speed = _speed;
		double num4 = Math.Exp((0.0 - dt) / num3);
		_speed = num2 + (speed - num2) * num4;
		double num5 = num2 * dt + (speed - num2) * num3 * (1.0 - num4);
		_angle = (_angle + num5) % 360.0;
		if (_speed < 0.0001)
		{
			_speed = 0.0;
		}
		_coverFade = Math.Min(1.0, _coverFade + dt / 0.44);
		_paletteFade = Math.Min(1.0, _paletteFade + dt / 0.75);
		int num6 = (int)Math.Round(_paletteFade * 24.0);
		_current = AlbumPalette.Lerp(_from, _target, _paletteFade);
		if (num6 != _lastPaletteStep)
		{
			_lastPaletteStep = num6;
			UpdateResources(AlbumPalette.Lerp(_from, _target, (double)num6 / 24.0));
		}
		_audio = levels != null && levels.Length == 92 ? levels : null;
		double smooth = double.IsFinite(SmoothingFactor) ? Math.Clamp(SmoothingFactor, 0.5, 2.5) : 1;
		double attack = 1.0 - Math.Exp(-dt / (.036 * smooth));
		double release = 1.0 - Math.Exp(-dt / (.165 * smooth));
		for (int i = 0; i < 92; i++)
		{
			double num7 = 0.0;
			if (_playing && _audio != null)
			{
				float num8 = _audio[i];
				num7 = (float.IsFinite(num8) ? Math.Clamp(num8, 0f, 1f) : 0f);
				if (num7 < 0.005)
				{
					num7 = 0.0;
				}
			}
			double num9 = _display[i];
            double response = num7 > num9 ? attack : release;
            if (HyperPulseEnabled)
            {
                double hz = HyperPulseDsp.BandCenter(i);
                double tau = num7 > num9 ? (hz < 180 ? .010 : hz > 2500 ? .006 : .008)
                    : (hz < 180 ? .075 : hz > 2500 ? .045 : .060);
                response = 1 - Math.Exp(-dt / (tau * smooth));
            }
			_display[i] = (float)(num9 + (num7 - num9) * response);
			if ((double)_display[i] < 0.0003)
			{
				_display[i] = 0f;
			}
		}
		double num11 = 0.0;
        int bassEnd = HyperPulseEnabled ? 22 : 12;
        int midEnd = HyperPulseEnabled ? 66 : 56;
		for (int j = 0; j < bassEnd; j++)
		{
			num11 += (double)_display[j];
		}
		num11 = (_playing ? Math.Clamp(num11 / bassEnd, 0.0, 1.0) : 0.0);
        double bassTau = HyperPulseEnabled ? (_bassEnergy < num11 ? .025 : .12) : (_bassEnergy < num11 ? .08 : .19);
		_bassEnergy += (num11 - _bassEnergy) * (1.0 - Math.Exp(-dt / bassTau));
		double mids = 0, highs = 0;
		for (int i = bassEnd; i < midEnd; i++) mids += _display[i];
		for (int i = midEnd; i < Bars; i++) highs += _display[i];
		mids /= midEnd - bassEnd; highs /= Bars - midEnd;
		double energyAlpha = 1.0 - Math.Exp(-dt / (HyperPulseEnabled ? .09 : .35));
		_midEnergy += (mids - _midEnergy) * energyAlpha;
		_highEnergy += (highs - _highEnergy) * energyAlpha;
		double energy = Math.Clamp(_bassEnergy * .5 + _midEnergy * .35 + _highEnergy * .15, 0, 1);
		// FFT energy drives a smoothed flow rate; this is not an inferred BPM.
		double targetFlow = _playing && energy > .004 ? (5.0 + 35.0 * Math.Sqrt(energy)) * Math.PI / 180.0 : 0.0;
		_flowSpeed += (targetFlow - _flowSpeed) * (1.0 - Math.Exp(-dt / (targetFlow > _flowSpeed ? .65 : 1.1)));
		_flowAngle = (_flowAngle + _flowSpeed * dt) % (2 * Math.PI);
		double motion = Math.Clamp(_flowSpeed / (12 * Math.PI / 180.0), 0, 2);
		_wavePhase1 = (_wavePhase1 + dt * (.34 + .48 * _midEnergy) * motion) % (2 * Math.PI);
		_wavePhase2 = (_wavePhase2 + dt * (.22 + .36 * _bassEnergy) * motion) % (2 * Math.PI);
		if (_coverFade >= 1.0)
		{
			_previousCover = null;
			_previousCoverTexture = null;
		}
		if (_playing || _speed > 0.025 || _coverFade < 1.0 || _paletteFade < 1.0 || _bassEnergy > 0.004 || AnySpectrum())
		{
			InvalidateVisual();
		}
	}

	private bool AnySpectrum()
	{
		for (int i = 0; i < 92; i++)
		{
			if ((double)_display[i] > 0.003)
			{
				return true;
			}
		}
		return false;
	}

	private void UpdateResources(AlbumPalette p)
	{
		Color accent = p.Accent;
		Color wave = AlbumPalette.Mix(accent, p.Highlight, 0.24);
		var flowBrush = new LinearGradientBrush(Color.FromArgb(24, accent.R, accent.G, accent.B), Color.FromArgb(42, p.Secondary.R, p.Secondary.G, p.Secondary.B), new Point(0, 0), new Point(1, 1));
		flowBrush.Freeze();
		_waveFill = Brushes.Transparent;
		_waveOutline = PenFor(Color.FromArgb(225, wave.R, wave.G, wave.B), 1.0);
		_waveGlow = PenFor(Color.FromArgb(40, accent.R, accent.G, accent.B), 6.0); _waveOutline = PenFor(Color.FromArgb(145, wave.R, wave.G, wave.B), 3.2); _renaissanceDetail = PenFor(Color.FromArgb(225,p.Highlight.R,p.Highlight.G,p.Highlight.B), 1.25); _renaissanceCore = PenFor(Color.FromArgb(90,accent.R,accent.G,accent.B), .8);
		Color color2 = AlbumPalette.Mix(Color.FromRgb(14, 15, 20), accent, 0.09);
		_body = Radial(new GradientStop(Color.FromRgb(50, 51, 59), 0.0), new GradientStop(Color.FromRgb(26, 27, 35), 0.31), new GradientStop(Color.FromRgb(14, 15, 22), 0.65), new GradientStop(color2, 0.88), new GradientStop(Color.FromRgb(7, 8, 12), 1.0));
		_reflection = new LinearGradientBrush(new GradientStopCollection
		{
			new GradientStop(Colors.Transparent, 0.0),
			new GradientStop(Color.FromArgb(32, p.Highlight.R, p.Highlight.G, p.Highlight.B), 0.21),
			new GradientStop(Colors.Transparent, 0.42),
			new GradientStop(Color.FromArgb(25, 173, 190, 220), 0.59),
			new GradientStop(Colors.Transparent, 0.77),
			new GradientStop(Color.FromArgb(18, 240, 245, byte.MaxValue), 1.0)
		}, new Point(0.08, 0.07), new Point(0.92, 0.9));
		_reflection.Freeze();
		_ambientHalo = Radial(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0.0), new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0.78), new GradientStop(Color.FromArgb(19, accent.R, accent.G, accent.B), 0.96), new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.0));
		_outerEdge = PenFor(Color.FromArgb(113, accent.R, accent.G, accent.B), 0.85);
		_innerSheen = PenFor(Color.FromArgb(58, p.Highlight.R, p.Highlight.G, p.Highlight.B), 0.7);
		_labelShadow = PenFor(Color.FromArgb(155, 0, 0, 4), 5.3);
		_labelEdge = PenFor(Color.FromArgb(131, p.Highlight.R, p.Highlight.G, p.Highlight.B), 0.9);
		_arcLight = new LinearGradientBrush(new GradientStopCollection
		{
			new GradientStop(Colors.Transparent, 0.0),
			new GradientStop(Color.FromArgb(14, p.Highlight.R, p.Highlight.G, p.Highlight.B), 0.44),
			new GradientStop(Color.FromArgb(24, p.Highlight.R, p.Highlight.G, p.Highlight.B), 0.51),
			new GradientStop(Colors.Transparent, 1.0)
		}, new Point(0.0, 0.0), new Point(1.0, 1.0));
		_arcLight.Freeze();
		_coverVignette = Radial(new GradientStop(Colors.Transparent, 0.0), new GradientStop(Colors.Transparent, 0.74), new GradientStop(Color.FromArgb(35, 1, 1, 5), 0.91), new GradientStop(Color.FromArgb(87, 1, 1, 4), 1.0));
		_coverFallback = Radial(new GradientStop(AlbumPalette.Mix(accent, Colors.Black, 0.7), 0.0), new GradientStop(AlbumPalette.Mix(accent, Colors.Black, 0.91), 1.0));
	}

	protected override void OnRender(DrawingContext dc)
	{
		long timestamp = Stopwatch.GetTimestamp();
		base.OnRender(dc);
		double num = Math.Min(ActualWidth, ActualHeight) / 350.0;
		if (num <= 0.0)
		{
			return;
		}
		Point point = new Point(ActualWidth * 0.5, ActualHeight * 0.5);
		_centerShift.X = point.X;
		_centerShift.Y = point.Y;
		_drawingScale.ScaleX = num;
		_drawingScale.ScaleY = num;
		dc.PushTransform(_centerShift);
		dc.PushTransform(_drawingScale);
		DrawSpectrum(dc, num);
		dc.PushTransform(_recordScale);
		double num2 = 142.0 + 1.6 * _bassEnergy;
		dc.DrawEllipse(_ambientHalo, null, new Point(0.0, 0.0), num2, num2);
		if (CenterTransparent)
		{
			dc.PushClip(_discCutout);
		}
		dc.DrawEllipse(_body, _outerEdge, new Point(0.0, 0.0), 139.0, 139.0);
		_rotateRecord.Angle = _angle;
		dc.PushTransform(_rotateRecord);
		if (_grooveTexture != null)
		{
			dc.DrawImage(_grooveTexture, new Rect(-139.0, -139.0, 278.0, 278.0));
		}
		else
		{
			dc.DrawDrawing(_grooves);
		}
		if (_quality != VinylQuality.UltraLight)
		{
			dc.DrawEllipse(_reflection, null, new Point(0.0, 0.0), 138.0, 138.0);
			dc.DrawGeometry(_arcLight, null, _arc1);
			if (_quality == VinylQuality.Cinematic)
			{
				dc.DrawGeometry(_arcLight, null, _arc2);
			}
		}
		dc.DrawEllipse(null, _innerSheen, new Point(0.0, 0.0), 67.9, 67.9);
		dc.DrawEllipse(null, _labelShadow, new Point(0.0, 0.0), 64.7, 64.7);
		if (CoverRotates)
		{
			// Already inside the same transform as the grooves.
		}
		else dc.Pop();
		DrawCover(dc, _previousCoverTexture, 1.0 - _coverFade);
		DrawCover(dc, _coverTexture, _coverFade);
		if (CoverRotates) dc.Pop();
		dc.DrawEllipse(_coverVignette, _labelEdge, new Point(0.0, 0.0), 63.3, 63.3);
		dc.DrawEllipse(null, _centerNeedle, new Point(0.0, 0.0), 4.5, 4.5);
		if (CenterTransparent)
		{
			dc.Pop();
		}
		else
		{
			dc.DrawEllipse(_darkSpindle, _centerNeedle, new Point(0.0, 0.0), 3.9, 3.9);
		}
		dc.Pop();
		dc.Pop();
		dc.Pop();
		LastRenderMs = (double)(Stopwatch.GetTimestamp() - timestamp) * 1000.0 / (double)Stopwatch.Frequency;
        QaRendered?.Invoke(Stopwatch.GetTimestamp());
	}

	private void DrawSpectrum(DrawingContext dc, double scale)
	{
        if (HyperPulseEnabled)
        {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double safe = FluidPulseRing.SafeLimit(ActualWidth, ActualHeight, scale, dpi, _waveGlow.Thickness);
            bool sameBounds = Math.Abs(safe - _fluidSafeLimit) < .001;
            if (!_waveCachedHyper || !sameBounds || _waveGeometry == null ||
                (_waveAge >= 1.0 / 90 && HyperWaveNeedsRefresh()))
            {
                _waveGeometry = _fluidRing.Build(_display, safe);
                _waveOutlineGeometry = _waveGeometry;
                _waveCachedHyper = true;
                _fluidSafeLimit = safe;
                _waveAge = 0;
                Array.Copy(_display, _waveRenderedLevels, Bars);
            }
            if (_waveGeometry != null) DrawCachedWave(dc);
            return;
        }
		// Reuse frozen geometry between audio updates while the disc keeps the
		// full render cadence. This avoids rebuilding hundreds of curves per frame.
		if (_waveGeometry != null && _waveOutlineGeometry != null && _waveCachedHyper == HyperPulseEnabled &&
			(_waveAge < 1.0 / (HyperPulseEnabled ? 90.0 : 30.0) ||
             (HyperPulseEnabled && !HyperWaveNeedsRefresh()) ||
             (_waveAge < 1.0 && _flowSpeed < .00005 && !AnySpectrum())))
		{
			DrawCachedWave(dc);
			return;
		}
		_waveAge = 0;
		// The supplied SVG uses curved flow lines between the disc and a closed contour.
		// The 92 real FFT bands are cyclically interpolated,
		// while a bounded low-frequency envelope gives the reference its soft lobes.
		for (int i = 0; i < WaveSamples; i++)
		{
			double a = Math.PI * 2.0 * i / WaveSamples;
			double band = ((double)i / WaveSamples - _flowAngle / (2 * Math.PI) + 1.0) % 1.0 * Bars;
			int b = (int)band;
			double f = band - b;
			double x = SmoothSpectrumBand(_display, b);
			double y = SmoothSpectrumBand(_display, (b + 1) % Bars);
			double audio = x + (y - x) * f;
			_waveRadius[i] = HyperPulseEnabled
                ? HyperPulseRadius(a - _flowAngle, audio, _wavePhase1, _wavePhase2, _bassEnergy, _midEnergy, _highEnergy)
                : LiquidRadius(a - _flowAngle, audio, _wavePhase1, _wavePhase2, _bassEnergy, _midEnergy, _highEnergy);
		}
		// A single translucent annulus links the disc and the contour without
		// radial spokes. EvenOdd keeps the inner disc itself untouched.
		var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
		using (var context = geometry.Open())
		{
			context.BeginFigure(new Point(_waveRadius[0] * _waveCos[0], _waveRadius[0] * _waveSin[0]), true, true);
			for (int i = 1; i < WaveSamples; i++) context.LineTo(new Point(_waveRadius[i] * _waveCos[i], _waveRadius[i] * _waveSin[i]), true, false);
            if (!HyperPulseEnabled)
            {
			    const double inner = 108.6;
			    context.BeginFigure(new Point(inner, 0), true, true);
			    context.ArcTo(new Point(-inner, 0), new Size(inner, inner), 0, false, SweepDirection.Clockwise, true, false);
			    context.ArcTo(new Point(inner, 0), new Size(inner, inner), 0, false, SweepDirection.Clockwise, true, false);
            }
		}
		geometry.Freeze();
		_waveGeometry = geometry;
        _waveCachedHyper = HyperPulseEnabled;
        if (HyperPulseEnabled)
        {
            // Fixed annular clip plus shared outer contour avoids constructing
            // and freezing a second geometry on every moving frame.
            _waveOutlineGeometry = geometry;
            Array.Copy(_display, _waveRenderedLevels, Bars);
            _waveRenderedAngle = _flowAngle;
            DrawCachedWave(dc);
            return;
        }
		var outline = new StreamGeometry();
		using (var context = outline.Open())
		{
			context.BeginFigure(new Point(_waveRadius[0] * _waveCos[0], _waveRadius[0] * _waveSin[0]), false, true);
			for (int i = 1; i < WaveSamples; i++) context.LineTo(new Point(_waveRadius[i] * _waveCos[i], _waveRadius[i] * _waveSin[i]), true, false);
		}
		outline.Freeze();
		_waveOutlineGeometry = outline;
		DrawCachedWave(dc);
	}

    internal static double HyperPulseSpatial(float[] bands, int index) =>
        bands[(index + Bars - 1) % Bars] * .12 + bands[index] * .76 + bands[(index + 1) % Bars] * .12;

	internal static double SmoothSpectrumBand(float[] bands, int index)
	{
		return bands[(index + Bars - 2) % Bars] * .06 + bands[(index + Bars - 1) % Bars] * .24 +
			bands[index] * .40 + bands[(index + 1) % Bars] * .24 + bands[(index + 2) % Bars] * .06;
	}

	private void DrawCachedWave(DrawingContext dc)
	{
        if (_waveCachedHyper) { dc.PushClip(HyperWaveClip); dc.DrawEllipse(null,_renaissanceCore,new Point(0,0),115,115); }
		dc.DrawGeometry(_waveFill, null, _waveGeometry);
		if (_quality != VinylQuality.UltraLight) dc.DrawGeometry(null, _waveGlow, _waveOutlineGeometry);
		dc.DrawGeometry(null, _waveOutline, _waveOutlineGeometry); if (_waveCachedHyper) dc.DrawGeometry(null,_renaissanceDetail,_waveOutlineGeometry);
        if (_waveCachedHyper) dc.Pop();
	}

	private void DrawCover(DrawingContext dc, BitmapSource? texture, double opacity)
	{
		if (!(opacity <= 0.0001))
		{
			dc.PushOpacity(opacity);
			if (texture == null)
			{
				dc.DrawEllipse(_coverFallback, null, new Point(0.0, 0.0), 63.1, 63.1);
			}
			else
			{
				dc.DrawImage(texture, new Rect(-63.1, -63.1, 126.2, 126.2));
			}
			dc.Pop();
		}
	}
}
