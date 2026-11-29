using System;

namespace CharliVision;

public sealed class ChromaticDesignEngine
{
	private const int Steps = 24;

	private const double Seconds = 0.72;

	private AlbumPalette _from = AlbumPalette.Neutral;

	private AlbumPalette _target = AlbumPalette.Neutral;

	private AlbumPalette _current = AlbumPalette.Neutral;

	private double _elapsed = 0.72;

	private int _lastStep = 24;

	public ChromaticTokens Tokens { get; private set; } = ChromaticTokens.From(AlbumPalette.Neutral);

	public bool Transitioning => _elapsed < 0.72;

	public int UpdatesEmitted { get; private set; }

	public event Action<ChromaticTokens>? Changed;

	public void SetTarget(AlbumPalette target, bool immediate = false)
	{
		if (!target.Equals(_target) || immediate)
		{
			_from = _current;
			_target = target;
			_elapsed = (immediate ? 0.72 : 0.0);
			_lastStep = -1;
			if (immediate)
			{
				Publish(24);
			}
		}
	}

	public bool Tick(double elapsedSeconds, bool reducedMotion = false)
	{
		if (_lastStep == 24 && !Transitioning)
		{
			return false;
		}
		_elapsed = Math.Min(0.72, _elapsed + (reducedMotion ? 0.72 : Math.Clamp(elapsedSeconds, 0.0, 0.72)));
		int num = Math.Clamp((int)Math.Floor(_elapsed / 0.72 * 24.0), 0, 24);
		if (num == _lastStep)
		{
			return false;
		}
		Publish(num);
		return true;
	}

	private void Publish(int step)
	{
		_lastStep = step;
		double num = (double)step / 24.0;
		num = num * num * (3.0 - 2.0 * num);
		_current = AlbumPalette.Lerp(_from, _target, num);
		Tokens = ChromaticTokens.From(_current);
		UpdatesEmitted++;
		Changed?.Invoke(Tokens);
	}
}
