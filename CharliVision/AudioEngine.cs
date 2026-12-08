using System;
using NAudio.Dsp;
using NAudio.CoreAudioApi;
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

    internal Action<long, double, double>? QaCaptureObserver { get; set; }
    private HyperPulseDsp? _hyper;
    private volatile bool _hyperPulseEnabled = true;

    public bool HyperPulseEnabled
    {
        get => _hyperPulseEnabled;
        set
        {
            if (_hyperPulseEnabled == value) return;
            lock (_captureGate)
            {
                _hyperPulseEnabled = value;
                _hyper = null;
                _position = 0;
                _sumSquares = 0;
                _autoGain = 1;
                LastRms = 0;
                System.Threading.Interlocked.Exchange(ref _lastAudioStamp, 0);
                lock (_sync) Array.Clear(_levels);
            }
        }
    }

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

	public void Start() => StartCore(null);

    internal void StartForQa(MMDevice endpoint) => StartCore(endpoint);

    private void StartCore(MMDevice? endpoint)
	{
		if (_capture != null)
		{
			return;
		}
		try
		{
			WasapiLoopbackCapture wasapiLoopbackCapture = endpoint == null ? new WasapiLoopbackCapture() : new WasapiLoopbackCapture(endpoint);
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
        WaveFormat? format = _capture?.WaveFormat;
        if (format == null) return;
        int bytes = format.BitsPerSample / 8;
        int channels = format.Channels;
        int align = format.BlockAlign;
        if (bytes is < 2 or > 4 || channels is < 1 or > 32 || align < bytes * channels) return;
        bool ieee = format.Encoding == WaveFormatEncoding.IeeeFloat ||
            (format is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubtype);
        Span<float> frame = stackalloc float[channels];
        var observer = QaCaptureObserver;
        long arrival = observer != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        double blockPeak = 0, blockSquares = 0;
        int blockSamples = 0;
        int limit = Math.Min(e.BytesRecorded, e.Buffer.Length);
        for (int i = 0; i + align <= limit; i += align)
        {
            float mono = 0;
            for (int c = 0; c < channels; c++)
            {
                int offset = i + c * bytes;
                float sample;
                if (bytes == 4) sample = ieee ? BitConverter.ToSingle(e.Buffer, offset) : BitConverter.ToInt32(e.Buffer, offset) / 2147483648f;
                else if (bytes == 2) sample = BitConverter.ToInt16(e.Buffer, offset) / 32768f;
                else
                {
                    int raw = e.Buffer[offset] | (e.Buffer[offset + 1] << 8) | (e.Buffer[offset + 2] << 16);
                    if ((raw & 0x800000) != 0) raw |= unchecked((int)0xff000000);
                    sample = raw / 8388608f;
                }
                frame[c] = float.IsFinite(sample) ? sample : 0;
                if (observer != null)
                {
                    double v = Math.Clamp(frame[c], -1, 1);
                    blockPeak = Math.Max(blockPeak, Math.Abs(v));
                    blockSquares += v * v;
                    blockSamples++;
                }
                mono += frame[c];
            }
            if (_hyperPulseEnabled) ProcessHyperFrame(frame, format.SampleRate);
            else ProcessMonoSample(mono / channels);
        }
        if (observer != null && blockSamples > 0) observer(arrival, blockPeak, Math.Sqrt(blockSquares / blockSamples));
    }

    private void ProcessHyperFrame(ReadOnlySpan<float> frame, int rate)
    {
        if (_hyper == null || _hyper.Rate != rate || _hyper.Channels != frame.Length)
            _hyper = new HyperPulseDsp(rate, frame.Length);
        if (!_hyper.Push(frame, Sensitivity)) return;
        LastRms = _hyper.LastRms;
        _autoGain = _hyper.Gain;
        System.Threading.Interlocked.Exchange(ref _lastAudioStamp, System.Diagnostics.Stopwatch.GetTimestamp());
        lock (_sync) Array.Copy(_hyper.Levels, _levels, BandCount);
    }

    // Same per-channel processing as the actual loopback callback.
    internal void ProcessInterleavedSamplesForTest(float[] samples, int channels, int sampleRate)
    {
        if (Running) throw new InvalidOperationException("Synthetic samples require an inactive capture.");
        if (channels is < 1 or > 32 || samples.Length % channels != 0) throw new ArgumentException("Invalid audio frames");
        lock (_captureGate)
        {
            _sampleRate = sampleRate;
            if (!_hyperPulseEnabled) UpdateBins();
            for (int i = 0; i < samples.Length; i += channels)
            {
                if (_hyperPulseEnabled) ProcessHyperFrame(samples.AsSpan(i, channels), sampleRate);
                else
                {
                    float mono = 0;
                    for (int c = 0; c < channels; c++) mono += samples[i + c];
                    ProcessMonoSample(mono / channels);
                }
            }
        }
    }

	// The loopback callback and isolated signal tests share the same FFT path.
	internal void ProcessMonoSamplesForTest(float[] samples, int sampleRate)
	{
        ProcessInterleavedSamplesForTest(samples, 1, sampleRate);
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
            if (stamp == 0) Array.Clear(destination, 0, destination.Length);
            else if (_hyperPulseEnabled)
            {
                double age = System.Diagnostics.Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                double decay = Math.Exp(-Math.Max(0, age - 65) / 95);
                for (int i = 0; i < BandCount; i++) destination[i] = (float)(_levels[i] * decay);
            }
            else if (System.Diagnostics.Stopwatch.GetElapsedTime(stamp).TotalMilliseconds > 300)
                Array.Clear(destination, 0, destination.Length);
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
        _hyper = null;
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
