using System;
using NAudio.Dsp;
using NAudio.Wave;

namespace CharliVision;

public sealed class AudioEngine : IDisposable
{
	private const int FftSize = 2048;

	private const int BandCount = 92;

	private static readonly Guid IeeeFloatSubtype = new Guid("00000003-0000-0010-8000-00AA00389B71");

	private readonly object _sync = new object();
    private readonly object _captureGate = new object();

	private readonly Complex[] _input = new Complex[2048];

	private readonly float[] _levels = new float[92];

	private readonly float[] _raw = new float[92];

	private readonly int[] _binLow = new int[92];

	private readonly int[] _binHigh = new int[92];

	private readonly float[] _window = new float[2048];

	private volatile WasapiLoopbackCapture? _capture;

	private int _position;

	private int _sampleRate = 48000;

	private double _sumSquares;

	private double _autoGain = 1.0;
    private long _lastAudioStamp;
    private readonly double[] _magnitudes = new double[1024];

	public double Sensitivity { get; set; } = 1.0;

	public bool Running => _capture != null;

	public bool Available { get; private set; }

	public double LastRms { get; private set; }

	public double NormalizationGain => _autoGain;

	public AudioEngine()
	{
		for (int i = 0; i < 2048; i++)
		{
			_window[i] = (float)(0.5 - 0.5 * Math.Cos(Math.PI * 2.0 * (double)i / 2047.0));
		}
		UpdateBins();
	}

	private void UpdateBins()
	{
		for (int i = 0; i < 92; i++)
		{
			double num = 50.0 * Math.Pow(240.0, (double)i / 92.0);
			double num2 = 50.0 * Math.Pow(240.0, ((double)i + 1.0) / 92.0);
			int num3 = Math.Clamp((int)(num * 2048.0 / (double)_sampleRate), 1, 1023);
			int num4 = Math.Clamp((int)(num2 * 2048.0 / (double)_sampleRate), num3 + 1, 1024);
			_binLow[i] = num3;
			_binHigh[i] = num4;
		}
	}

	public void Start()
	{
		if (_capture != null)
		{
			return;
		}
		try
		{
			WasapiLoopbackCapture wasapiLoopbackCapture = new WasapiLoopbackCapture();
			_sampleRate = wasapiLoopbackCapture.WaveFormat.SampleRate;
			UpdateBins();
			wasapiLoopbackCapture.DataAvailable += CaptureData;
			wasapiLoopbackCapture.RecordingStopped += (object? sender, StoppedEventArgs args) =>
            {
                if (!ReferenceEquals(sender, _capture)) return;
                Available = false;
                if (args.Exception != null) SettingsStore.Log(args.Exception);
			};
			_capture = wasapiLoopbackCapture;
			wasapiLoopbackCapture.StartRecording();
			Available = true;
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			Stop();
		}
	}

	private void CaptureData(object? sender, WaveInEventArgs e)
    {
        lock (_captureGate) { ProcessCaptureData(sender,e); }
    }

    internal static float SmoothBand(float previous, double target, double seconds)
    {
        target = double.IsFinite(target) ? Math.Clamp(target,0,1) : 0;
        previous = float.IsFinite(previous) ? Math.Clamp(previous,0,1) : 0;
        double duration = target > previous ? .025 : .13;
        double alpha = 1 - Math.Exp(-Math.Clamp(seconds,0,1) / duration);
        return (float)(previous + (target-previous)*alpha);
    }

    private void ProcessCaptureData(object? sender, WaveInEventArgs e)
    {
		if (!ReferenceEquals(sender, _capture)) return;
        WaveFormat? waveFormat = _capture?.WaveFormat;
		if (waveFormat == null)
		{
			return;
		}
		int num = waveFormat.BitsPerSample / 8;
		int blockAlign = waveFormat.BlockAlign;
		if (num is < 2 or > 4 || waveFormat.Channels <= 0 || blockAlign < num * waveFormat.Channels)
		{
			return;
		}
		bool flag = waveFormat.Encoding == WaveFormatEncoding.IeeeFloat || (waveFormat is WaveFormatExtensible waveFormatExtensible && waveFormatExtensible.SubFormat == IeeeFloatSubtype);
		for (int i = 0; i + blockAlign <= Math.Min(e.BytesRecorded, e.Buffer.Length); i += blockAlign)
		{
			float num2 = 0f;
			for (int j = 0; j < waveFormat.Channels; j++)
			{
				int num3 = i + j * num;
				switch (num)
				{
				case 4:
					num2 += (flag ? BitConverter.ToSingle(e.Buffer, num3) : ((float)BitConverter.ToInt32(e.Buffer, num3) / 2.1474836E+09f));
					break;
				case 2:
					num2 += (float)BitConverter.ToInt16(e.Buffer, num3) / 32768f;
					break;
				case 3:
				{
					int num4 = e.Buffer[num3] | (e.Buffer[num3 + 1] << 8) | (e.Buffer[num3 + 2] << 16);
					if ((num4 & 0x800000) != 0)
					{
						num4 |= -16777216;
					}
					num2 += (float)num4 / 8388608f;
					break;
				}
				}
			}
			num2 /= (float)waveFormat.Channels;
			if (!float.IsFinite(num2))
			{
				num2 = 0f;
			}
			ProcessMonoSample(num2);
		}
	}

	// The loopback callback and isolated signal tests share the same FFT path.
	internal void ProcessMonoSamplesForTest(float[] samples, int sampleRate)
	{
		if (Running) throw new InvalidOperationException("Synthetic samples require an inactive capture.");
		lock (_captureGate)
		{
			_sampleRate = sampleRate;
			UpdateBins();
			foreach (float sample in samples) ProcessMonoSample(sample);
		}
	}

	private void ProcessMonoSample(float num2)
	{
			num2 = float.IsFinite(num2) ? Math.Clamp(num2,-1f,1f) : 0f;
            _sumSquares += num2 * num2;
			_input[_position].X = num2 * _window[_position];
			_input[_position].Y = 0f;
			if (++_position != 2048)
			{
				return;
			}
			_position = 0;
			double num5 = Math.Sqrt(_sumSquares / 2048.0);
			_sumSquares = 0.0;
			LastRms = num5;
            double frameSeconds = 2048.0 / Math.Max(1,_sampleRate);
            System.Threading.Interlocked.Exchange(ref _lastAudioStamp,System.Diagnostics.Stopwatch.GetTimestamp());
			if (num5 < 0.00015)
			{
				lock (_sync)
				{
					for(int band=0;band<BandCount;band++) _levels[band]=SmoothBand(_levels[band],0,frameSeconds);
				}
				return;
			}
			FastFourierTransform.FFT(forward: true, 11, _input);
            for(int bin=1; bin<1024; bin++)
            {
                double x=_input[bin].X, y=_input[bin].Y;
                _magnitudes[bin]=x*x+y*y;
            }
            System.Threading.Interlocked.Exchange(ref _lastAudioStamp,System.Diagnostics.Stopwatch.GetTimestamp());
			double num6 = 0.0;
			for (int k = 0; k < 92; k++)
			{
				double num7 = 0.0;
				for (int l = _binLow[k]; l < _binHigh[k]; l++)
				{
					double num8 = _magnitudes[l];
					if (num8 > num7)
					{
						num7 = num8;
					}
				}
				float num9 = (float)Math.Sqrt(Math.Sqrt(num7) / 1024.0) * 3f;
				_raw[k] = num9;
				num6 = Math.Max(num6, num9);
			}
			double num10 = Math.Clamp(0.46 / Math.Max(num6, 0.005), 1.0, 55.0);
			_autoGain += (num10 - _autoGain) * ((num10 < _autoGain) ? 0.24 : 0.14);
			lock (_sync)
			{
				for (int m = 0; m < 92; m++)
				{
					double x2 = Math.Clamp((double)(((double)_raw[m] < Math.Max(0.0005, num6 * 0.018)) ? 0f : _raw[m]) * _autoGain * Math.Clamp(Sensitivity, 0.5, 2.5), 0.0, 1.0);
					_levels[m] = SmoothBand(_levels[m], Math.Pow(x2, 0.85),frameSeconds);
				}
			}
	}

	public float[] Snapshot()
	{
		lock (_sync)
		{
			return (float[])_levels.Clone();
		}
	}

	public void SnapshotInto(float[] destination)
	{
		if (destination == null || destination.Length != 92)
		{
			throw new ArgumentException("Expected 92 bands", "destination");
		}
		lock (_sync)
		{
			long stamp = System.Threading.Interlocked.Read(ref _lastAudioStamp);
            if(stamp==0 || System.Diagnostics.Stopwatch.GetElapsedTime(stamp).TotalMilliseconds>300)
                Array.Clear(destination,0,destination.Length);
            else Array.Copy(_levels, destination, 92);
		}
	}

	public void Stop()
	{
		WasapiLoopbackCapture? capture = _capture;
		_capture = null;
		if (capture != null)
		{
			try
			{
				capture.DataAvailable -= CaptureData; capture.StopRecording();
			}
			catch
			{
			}
			try
			{
				capture.Dispose();
			}
			catch
			{
			}
		}
		lock (_captureGate)
        {
        Available = false;
        LastRms = 0.0;
        System.Threading.Interlocked.Exchange(ref _lastAudioStamp,0);
		_autoGain = 1.0;
		_position = 0;
		_sumSquares = 0.0;
		lock (_sync)
		{
			Array.Clear(_levels, 0, _levels.Length);
        }
        }
    }

    public void Dispose()
	{
		Stop();
	}
}
