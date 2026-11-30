using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace CharliVision;

internal sealed class LyricMotion
{
	private readonly record struct Pose(double Center, double Scale, double Opacity, double Focus)
	{
		public Pose At(Pose target, double movement, double fade)
		{
			return new Pose(Center + (target.Center - Center) * movement, Scale + (target.Scale - Scale) * movement, Opacity + (target.Opacity - Opacity) * fade, Focus + (target.Focus - Focus) * fade);
		}
	}

	private sealed class Row
	{
		private sealed class Phrase(Run run, TimeSpan start, TimeSpan end)
		{
			private TranslateTransform? _lift;

			private TextEffectTarget[]? _targets;

			private bool _enabled;
            private double _lastLift;
			private List<(TranslateTransform Transform, TextEffectTarget[] Targets, double PhaseSin, double PhaseCos)>? _waveTargets;
			private bool _waveEnabled;
			private bool _waveUnavailable;

			internal Run Run { get; } = run;

			internal TimeSpan Start { get; } = start;

			internal TimeSpan End { get; } = end;

			internal void ClearWave()
			{
				if (!_waveEnabled || _waveTargets == null) return;
				foreach (var part in _waveTargets) foreach (var target in part.Targets) target.Disable();
				_waveEnabled = false;
			}

			internal bool SetWave(double progress, double amplitude)
			{
				if (_waveUnavailable) return false;
				if (_waveTargets == null)
				{
					int[] starts = System.Globalization.StringInfo.ParseCombiningCharacters(Run.Text);
					if (starts.Length == 0 || starts.Length > 80) { _waveUnavailable = true; return false; }
					var parts = new List<(TranslateTransform, TextEffectTarget[], double, double)>();
					try
					{
						for (int i = 0; i < starts.Length; i++)
						{
							var from = Run.ContentStart.GetPositionAtOffset(starts[i]);
							var to = Run.ContentStart.GetPositionAtOffset(i + 1 < starts.Length ? starts[i + 1] : Run.Text.Length);
							if (from == null || to == null) { _waveUnavailable = true; return false; }
							var transform = new TranslateTransform();
							var targets = TextEffectResolver.Resolve(from, to, new TextEffect());
							foreach (var target in targets) target.TextEffect.Transform = transform;
							double phase = starts.Length > 1 ? 2 * Math.PI * .45 * i / (starts.Length - 1) : 0;
							parts.Add((transform, targets, Math.Sin(phase), Math.Cos(phase)));
						}
						_waveTargets = parts;
					}
					catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
					{
						_waveUnavailable = true;
						return false;
					}
				}
				double p = double.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : 0;
				double envelope = Math.Sin(Math.PI * p), sine = Math.Sin(2 * Math.PI * p), cosine = Math.Cos(2 * Math.PI * p);
				for (int i = 0; i < _waveTargets.Count; i++)
				{
					var part = _waveTargets[i];
					double next = -amplitude * WordMotionCurve.WavePrepared(envelope, sine, cosine, part.PhaseSin, part.PhaseCos);
					if (Math.Abs(_waveTargets[i].Transform.Y - next) >= .04) _waveTargets[i].Transform.Y = next;
				}
				if (!_waveEnabled)
				{
					foreach (var part in _waveTargets) foreach (var target in part.Targets) target.Enable();
					_waveEnabled = true;
				}
				return true;
			}

			internal void SetLift(double pixels)
			{
				if (!double.IsFinite(pixels) || pixels <= 0.0)
				{
					if (_enabled)
					{
						TextEffectTarget[] targets = _targets ?? Array.Empty<TextEffectTarget>();
						for (int i = 0; i < targets.Length; i++)
						{
							targets[i].Disable();
						}
						_enabled = false;
                        _lastLift = 0;
					}
					return;
				}
				if (_lift == null)
				{
					_lift = new TranslateTransform();
				}
				if (!_enabled || Math.Abs(_lastLift - pixels) >= .015)
                {
                    _lift.Y = -pixels;
                    _lastLift = pixels;
                }
				if (_targets == null)
				{
					_targets = TextEffectResolver.Resolve(Run.ContentStart, Run.ContentEnd, new TextEffect());
					TextEffectTarget[] targets = _targets;
					for (int i = 0; i < targets.Length; i++)
					{
						targets[i].TextEffect.Transform = _lift;
					}
				}
				if (!_enabled)
				{
					TextEffectTarget[] targets = _targets;
					for (int i = 0; i < targets.Length; i++)
					{
						targets[i].Enable();
					}
					_enabled = true;
				}
			}
		}

		internal readonly TextBlock Text = new TextBlock
		{
			FontFamily = LyricFont,
			FontWeight = FontWeights.ExtraBold,
			TextWrapping = TextWrapping.Wrap
		};

		internal readonly ScaleTransform Scale = new ScaleTransform();

		internal readonly TranslateTransform Offset = new TranslateTransform();

		internal readonly DropShadowEffect Glow = new DropShadowEffect
		{
			BlurRadius = 4.0,
			ShadowDepth = 0.0
		};

		private readonly SolidColorBrush _ink = new SolidColorBrush();

		private readonly SolidColorBrush _sung = new SolidColorBrush();

		private readonly SolidColorBrush _pending = new SolidColorBrush();

		private readonly GradientStop _bright = new GradientStop(Colors.White, 0.0);

		private readonly GradientStop _soft = new GradientStop(Colors.Gray, 0.0);

		private readonly LinearGradientBrush _progress;
        private readonly BlackInkBrush _blackProgress=new();
        private BlackInkOptions _black;
        private Color _albumAccent, _originalGlow;
        private int _distance;
        private double _wordEnergy;
        internal void SetBlack(BlackInkOptions options,Color accent){
            _black=options;
            _albumAccent=accent;
            _blackProgress.Theme(options,accent);
            if(options.Enabled){
                _pending.Color=options.Pending;
                Glow.Color=options.AccentEnabled?options.AccentColor(accent):options.Finished;
            }else{
                _pending.Color=AlbumPalette.Mix(_muted,_primary,.28);
                Glow.Color=_originalGlow;
            }
            Paint();
        }
        internal void Context(int distance){_distance=distance;Paint();}

		private readonly List<Phrase> _phrases = new List<Phrase>();
		private string _animationMode = "Classic";
		internal void SetAnimationMode(string mode)
		{
			if (_animationMode == mode) return;
			foreach (var phrase in _phrases) { phrase.SetLift(0); phrase.ClearWave(); }
			_animationMode = mode;
		}

		private Color _primary = Colors.White;

		private Color _muted = Colors.LightGray;

		private double _glow;

		internal int Index = -1;

		internal double Height;

		internal Pose From;

		internal Pose Target;

		internal Pose Current;

		internal Row()
		{
			_progress = new LinearGradientBrush
			{
				StartPoint = new Point(0.0, 0.0),
				EndPoint = new Point(1.0, 0.0),
				GradientStops = { _bright, _soft }
			};
			Text.Opacity = 0.0;
			Text.Foreground = _ink;
			Text.RenderTransform = new TransformGroup
			{
				Children = 
				{
					(Transform)Scale,
					(Transform)Offset
				}
			};
		}

		internal void Apply(Pose pose)
		{
			if (!(Current == pose))
			{
				Current = pose;
				ScaleTransform scale = Scale;
				double scaleX = (Scale.ScaleY = pose.Scale);
				scale.ScaleX = scaleX;
				Offset.Y = pose.Center - Height * pose.Scale / 2.0;
				Text.Opacity = pose.Opacity;
				Paint();
			}
		}

		internal void Theme(Color accent, Color primary, Color muted)
		{
			_primary = primary;
			_muted = muted;
			SolidColorBrush sung = _sung;
			Color color = (_bright.Color = primary);
			sung.Color = color;
			SolidColorBrush pending = _pending;
			color = (_soft.Color = AlbumPalette.Mix(muted, primary, 0.28));
			pending.Color = color;
			_originalGlow=accent;
            Glow.Color=_black.Enabled?(_black.AccentEnabled?_black.AccentColor(_albumAccent):_black.Finished):accent;
            if(_black.Enabled) _pending.Color=_black.Pending;
			Paint();
		}

		internal void SetLine(LyricLine line, TimeSpan nextCue)
		{
			foreach (Phrase phrase in _phrases)
			{
				phrase.SetLift(0.0);
				phrase.ClearWave();
			}
			_phrases.Clear();
			Text.Text = line.Text;
			IReadOnlyList<LyricWord>? words = line.Words;
			if (words == null || words.Count <= 0)
			{
				return;
			}
			int num = 0;
			for (int i = 0; i < words.Count; i++)
			{
				LyricWord lyricWord = words[i];
				string text = lyricWord.Text.Trim();
				if (text.Length == 0)
				{
					continue;
				}
				int num2 = line.Text.IndexOf(text, num, StringComparison.Ordinal);
				if (num2 < 0)
				{
					_phrases.Clear();
					return;
				}
				int num3 = num2 + text.Length;
				TimeSpan timeSpan = ((i + 1 < words.Count) ? words[i + 1].Start : nextCue);
				TimeSpan? end = lyricWord.End;
				TimeSpan timeSpan2;
				if (end.HasValue)
				{
					TimeSpan valueOrDefault = end.GetValueOrDefault();
					if (valueOrDefault < timeSpan)
					{
						timeSpan2 = valueOrDefault;
						goto IL_0110;
					}
				}
				timeSpan2 = timeSpan;
				goto IL_0110;
				IL_0110:
				TimeSpan timeSpan3 = timeSpan2;
				string text2 = line.Text;
				int num4 = num;
				Run run = new Run(text2.Substring(num4, num3 - num4));
				_phrases.Add(new Phrase(run, lyricWord.Start, (timeSpan3 > lyricWord.Start) ? timeSpan3 : lyricWord.Start));
				num = num3;
			}
			if (_phrases.Count == 0)
			{
				return;
			}
			Text.Inlines.Clear();
			foreach (Phrase phrase2 in _phrases)
			{
				Text.Inlines.Add(phrase2.Run);
			}
			if (num < line.Text.Length)
			{
				Text.Inlines.Add(new Run(line.Text.Substring(num)));
			}
		}

		internal bool SetPlayback(TimeSpan? position, bool sweep, bool highlight = true)
		{
			bool flag = false;
            double energy=0;
			foreach (Phrase phrase in _phrases)
			{
				Run run = phrase.Run;
				TimeSpan start = phrase.Start;
				TimeSpan end = phrase.End;
				Brush? brush = null;
				double num = 0.0;
				double? activeProgress = null;
				if (position.HasValue)
				{
					TimeSpan valueOrDefault = position.GetValueOrDefault();
					if (highlight)
					{
						brush = ((valueOrDefault >= end) ? _sung : _pending);
					}
					if ((sweep & highlight) && valueOrDefault >= start && valueOrDefault < end)
					{
						double num2 = (double)(valueOrDefault - start).Ticks / (double)(end - start).Ticks;
						activeProgress = num2;
						_bright.Offset = Math.Max(0.0, num2 - 0.045);
						_soft.Offset = Math.Min(1.0, num2 + 0.045);
						if(_black.Enabled){
                            _blackProgress.Progress(num2);
                            brush=_blackProgress.Brush;
                            energy=Math.Sin(Math.PI*Math.Clamp(num2,0,1));
                        }else brush=_progress;
						num = _animationMode == "Pulse" ? WordMotionCurve.Pulse(num2, (end-start).TotalSeconds) : WordMotionCurve.Lift(num2, (end-start).TotalSeconds);
					}
					else if (_animationMode == "Classic" && sweep && end > start && valueOrDefault >= end)
					{
						num = WordMotionCurve.Landing((valueOrDefault - end).TotalMilliseconds, (end-start).TotalSeconds);
					}
				}
				if (run.ReadLocalValue(TextElement.ForegroundProperty) != brush)
				{
					if (brush == null)
					{
						run.ClearValue(TextElement.ForegroundProperty);
					}
					else
					{
						run.Foreground = brush;
					}
				}
				if (_animationMode == "Liquid" && activeProgress.HasValue)
				{
					phrase.SetLift(0);
					if (!phrase.SetWave(activeProgress.Value, Text.FontSize * .12 * (_black.Enabled ? _black.Lift : 1)))
						phrase.SetLift(num * .18 * Text.FontSize * (_black.Enabled ? _black.Lift : 1));
				}
				else
				{
					phrase.ClearWave();
					phrase.SetLift(num * 0.18 * Text.FontSize * (_black.Enabled?_black.Lift:1));
				}
				flag |= num > 0.0;
			}
			if(_black.Enabled && Math.Abs(_wordEnergy-energy)>.001){_wordEnergy=energy;Paint();}
            return flag;
		}

		internal void SetGlow(double glow)
		{
			double next = 0.16 * Math.Clamp(glow, 0.0, 1.0);
            if (_glow == next) return;
            _glow = next;
			Paint();
		}

		private void Paint()
		{
			Color color=_black.Enabled
                ? AlbumPalette.Mix(_black.Context(_distance),_black.Finished,Current.Focus)
                : AlbumPalette.Mix(_muted,_primary,Current.Focus);
			if (_ink.Color != color)
			{
				_ink.Color = color;
			}
			Glow.Opacity=_black.Enabled?_black.Glow*(.025+.15*_wordEnergy)*Current.Focus:_glow*Current.Focus;
            Glow.BlurRadius=_black.Enabled?(_black.White?5:3):4;
			DropShadowEffect? dropShadowEffect = ((Glow.Opacity > 0.001) ? Glow : null);
			if (Text.Effect != dropShadowEffect)
			{
				Text.Effect = dropShadowEffect;
			}
		}
	}

	private const double FocusY = 154.0;

	private const int Radius = 3;

	private const int VisibleRadius = 2;

	private static readonly FontFamily LyricFont = new FontFamily("Segoe UI Variable Display,Segoe UI");

	private readonly Row[] _rows = new Row[7];

	private IReadOnlyList<LyricLine>? _source;

	private Row? _active;

	private Row? _landing;

	private double _start;

	private double _duration;

	private double _width;

	private double _size;

	private bool _highContrast;
	private string _animationMode = "Classic";
	internal void SetAnimationMode(string? mode)
	{
		string next = WordMotionCurve.NormalizeMode(mode);
		if (_animationMode == next) return;
		_animationMode = next;
		foreach (var row in _rows) row.SetAnimationMode(next);
		if (_lastPlayback.HasValue) SetPlayback(_lastPlayback.Value, _lastSweep);
	}
    private BlackInkOptions _black;
    private Color _albumAccent;
    private TimeSpan? _lastPlayback;
    private bool _lastSweep;
    private int _contextIndex=-1;
    internal void ConfigureBlack(BlackInkOptions options,Color albumAccent){
        if(_black==options && _albumAccent==albumAccent)return;
        bool changedMode=_black.Enabled!=options.Enabled || (_black.Enabled && _black.White!=options.White);
        _black=options;_albumAccent=albumAccent;
        foreach(var row in _rows){
            row.SetBlack(options,albumAccent);
            if(row.Index<0)continue;
            int distance=row.Index-_contextIndex;
            row.Context(distance);
            if(changedMode && distance!=0 && Math.Abs(distance)<=2 && row.Target.Opacity>0){
                double opacity=ContextOpacity(distance);
                row.Target=row.Target with {Opacity=opacity};
                row.From=row.From with {Opacity=opacity};
                row.Apply(row.Current with {Opacity=opacity});
            }
        }
        if(_lastPlayback.HasValue) SetPlayback(_lastPlayback.Value,_lastSweep);
    }
    private double ContextOpacity(int distance)=>_black.Enabled
        ? (_black.White ? (Math.Abs(distance)==1 ? .94 : .55) : (Math.Abs(distance)==1 ? .98 : .64))
        : (Math.Abs(distance)==1 ? (_highContrast ? .88 : (distance<0 ? .53 : .43)) : (_highContrast ? .42 : .19));

	internal bool HasVisibleText { get; private set; }

	internal string ActiveText => _active?.Text.Text ?? "";

	internal bool HasContext
	{
		get
		{
			if (_active != null && ContextIsVisible(_active.Index - 1))
			{
				return ContextIsVisible(_active.Index + 1);
			}
			return false;
		}
	}

	private static double SmoothStep(double progress)
	{
		return progress * progress * (3.0 - 2.0 * progress);
	}

	internal LyricMotion(Canvas surface)
	{
		for (int i = 0; i < _rows.Length; i++)
		{
			_rows[i] = new Row();
			surface.Children.Add(_rows[i].Text);
		}
	}

	private bool ContextIsVisible(int index)
	{
		if (index >= 0)
		{
			Row row = _rows[index % _rows.Length];
			if (row != null && row.Index == index && row.Target.Opacity > 0.0)
			{
				return !string.IsNullOrWhiteSpace(row.Text.Text);
			}
		}
		return false;
	}

	internal bool Configure(double width, double size, bool highContrast, double glow)
	{
		bool flag = _width != width || _size != size || _highContrast != highContrast;
		if (flag)
		{
			Clear();
		}
		_width = width;
		_size = size;
		_highContrast = highContrast;
		Row[] rows = _rows;
		for (int i = 0; i < rows.Length; i++)
		{
			rows[i].SetGlow(glow);
		}
		return flag;
	}

	internal void ApplyTheme(Color accent, Color primary, Color muted)
	{
		Row[] rows = _rows;
		for (int i = 0; i < rows.Length; i++)
		{
			rows[i].Theme(accent, primary, muted);
		}
	}

	internal void Clear()
	{
		_source = null;
        _lastPlayback=null;
		_active = null;
		_landing = null;
		_duration = 0.0;
		HasVisibleText = false;
		Row[] rows = _rows;
		foreach (Row obj in rows)
		{
			obj.SetPlayback(null, sweep: false);
			obj.Index = -1;
			obj.Apply(default);
			obj.Text.Text = "";
		}
	}

	internal void Show(IReadOnlyList<LyricLine> lines, int index, double now, double duration)
	{
		Tick(now);
		if (_source != lines)
		{
			Clear();
		}
		_source = lines;
		int num = index;
		if (index < 0)
		{
			int i;
			for (i = 0; i < lines.Count && string.IsNullOrWhiteSpace(lines[i].Text); i++)
			{
			}
			num = i - 1;
		}
		_contextIndex=num;
        int num2 = Math.Max(0, num - 2);
		int num3 = Math.Min(lines.Count - 1, num + 2);
		_landing?.SetPlayback(null, sweep: false);
		_landing = ((duration > 0.0 && _active?.Index == index - 1) ? _active : null);
		_active?.SetPlayback(null, sweep: false);
		_active = ((index >= 0) ? Prepare(lines, index) : null);
		for (int j = num2; j <= num3; j++)
		{
			Prepare(lines, j);
		}
		Pose target = new Pose(154.0, SizeAt(_active), 1.0, 1.0);
		if (_active != null)
		{
			_active.Context(0);
            Target(_active, target, duration);
		}
		for (int k = -1; k <= 1; k += 2)
		{
			double num4 = 154.0 + (double)k * ((_active == null) ? 20.0 : (_active.Height * target.Scale / 2.0));
			for (int l = 1; l <= 2; l++)
			{
				int num5 = num + k * l;
				if (num5 < num2 || num5 > num3)
				{
					break;
				}
				Row row = _rows[num5 % _rows.Length];
				double num6 = SizeAt(row);
				double num7 = row.Height * num6 / 2.0;
				double opacity = ContextOpacity(k*l);
                row.Context(k*l);
				num4 += (double)(k * ((l == 1) ? 16 : 12));
				double center = num4 + (double)k * num7;
				Target(row, new Pose(center, num6, opacity, 0.0), duration);
				num4 += (double)k * num7 * 2.0;
			}
		}
		Row[] rows = _rows;
		foreach (Row row2 in rows)
		{
			if (row2.Index < num2 || row2.Index > num3)
			{
				double center2 = row2.Current.Center + (double)((row2.Index < num2) ? (-24) : 24);
				Target(row2, row2.Current with
				{
					Center = center2,
					Opacity = 0.0,
					Focus = 0.0
				}, duration);
			}
		}
		_start = now;
		_duration = duration;
		HasVisibleText = ((_active != null) ? (!string.IsNullOrWhiteSpace(_active.Text.Text)) : (num + 1 < lines.Count));
	}

	private Row Prepare(IReadOnlyList<LyricLine> lines, int index)
	{
		Row row = _rows[index % _rows.Length];
		if (row.Index == index)
		{
			return row;
		}
		LyricLine lyricLine = lines[index];
		row.Index = index;
        row.Context(index-_contextIndex);
		row.Apply(default);
		row.From = (row.Target = default);
		row.Text.Width = _width;
		TimeSpan nextCue = ((index + 1 < lines.Count) ? lines[index + 1].Time : (lyricLine.Time + TimeSpan.FromSeconds(3L)));
		row.SetLine(lyricLine, nextCue);
		row.Text.FontSize = 38.0 * _size;
		row.Text.Measure(new Size(_width, double.PositiveInfinity));
		row.Height = row.Text.DesiredSize.Height;
		return row;
	}

	internal void SetPlayback(TimeSpan position, bool sweep)
	{
		_lastPlayback=position;
        _lastSweep=sweep;
        _active?.SetPlayback(position, sweep);
		if (_landing != null && !_landing.SetPlayback(position, sweep, highlight: false))
		{
			_landing = null;
		}
	}

	internal void PrepareNextEdge(IReadOnlyList<LyricLine> lines, int activeIndex)
	{
		int num = activeIndex + 3;
		if (_source == lines && activeIndex >= 0 && num < lines.Count)
		{
			Prepare(lines, num);
		}
	}

	private static double SizeAt(Row? row)
	{
		if (row == null)
		{
			return 1.0;
		}
		return Math.Min(1.0, 142.0 / Math.Max(1.0, row.Height));
	}

	private static void Target(Row row, Pose target, double duration)
	{
		row.From = ((row.Current.Opacity == 0.0) ? target with
		{
			Opacity = 0.0,
			Focus = 0.0
		} : row.Current);
		row.Target = target;
		if (duration <= 0.0)
		{
			row.Apply(target);
		}
	}

	internal void Tick(double now)
	{
		if (!(_duration <= 0.0))
		{
			double num = Math.Clamp((now - _start) / _duration, 0.0, 1.0);
			double movement = 1.0 - Math.Pow(1.0 - num, 3.0);
			double fade = 1.0 - Math.Pow(1.0 - Math.Min(1.0, num * 1.25), 2.0);
			Row[] rows = _rows;
			foreach (Row row in rows)
			{
				row.Apply(row.From.At(row.Target, movement, fade));
			}
			if (num >= 1.0)
			{
				_duration = 0.0;
			}
		}
	}
}
