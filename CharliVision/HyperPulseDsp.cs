using System;
using NAudio.Dsp;

namespace CharliVision;

// Isolated, allocation-free analysis after capture-format setup. NAudio's forward FFT
// is normalized by N; the Hann coherent gain and one-sided amplitude are corrected.
internal sealed class HyperPulseDsp
{
    internal const int Bands = 92;
    private const int LongN = 4096, ShortN = 1024;
    private readonly int _rate, _channels, _hop;
    private readonly float[][] _ring;
    private readonly Complex[] _long = new Complex[LongN], _short = new Complex[ShortN];
    private readonly float[] _longWindow = Hann(LongN), _shortWindow = Hann(ShortN);
    private readonly double[] _longPower = new double[LongN / 2], _shortPower = new double[ShortN / 2];
    private readonly double[] _amplitude = new double[Bands], _hold = new double[Bands], _held = new double[Bands];
    private readonly bool[] _open = new bool[Bands];
    private readonly bool[] _useLong = new bool[Bands];
    private readonly int[] _low = new int[Bands], _high = new int[Bands];
    internal readonly float[] Levels = new float[Bands];
    private int _write, _filled, _pending, _longCountdown, _longLimit, _shortLimit;
    private bool _longValid; private int _silentSamples;
    private double _sumSquares, _gainDb;
    private static readonly double[] Centers = CreateCenters();

    private static double[] CreateCenters()
    {
        var centers = new double[Bands];
        for (int i = 0; i < Bands; i++) centers[i] = 50 * Math.Pow(240.0, (i + .5) / Bands);
        return centers;
    }
    internal double LastRms { get; private set; }
    internal double Gain => Math.Pow(10, _gainDb / 20);
    internal int Rate => _rate;
    internal int Channels => _channels;

    internal HyperPulseDsp(int rate, int channels)
    {
        if (rate < 8000 || rate > 384000 || channels < 1 || channels > 32)
            throw new ArgumentOutOfRangeException(nameof(rate), "Unsupported capture format");
        _rate = rate; _channels = channels;
        _hop = Math.Clamp((int)Math.Round(rate * (256.0 / 48000)), 64, ShortN);
        _ring = new float[channels][];
        for (int c = 0; c < channels; c++) _ring[c] = new float[LongN];
        // Preserve the existing 92-band frequency layout and renderer compatibility.
        for (int b = 0; b < Bands; b++)
        {
            double lo = 50 * Math.Pow(240.0, b / (double)Bands);
            double hi = 50 * Math.Pow(240.0, (b + 1.0) / Bands);
            _useLong[b] = Math.Sqrt(lo * hi) < 650;
            int n = _useLong[b] ? LongN : ShortN;
            int k = Math.Clamp((int)Math.Ceiling(lo * n / rate), 1, n / 2 - 1);
            int end = Math.Clamp((int)Math.Ceiling(hi * n / rate), 1, n / 2);
            if (end <= k)
            {
                k = Math.Clamp((int)Math.Round(Math.Sqrt(lo * hi) * n / rate), 1, n / 2 - 1);
                end = k + 1;
            }
            // Bands above Nyquist contain no physical information.
            _low[b] = lo >= rate / 2.0 ? 0 : k;
            _high[b] = lo >= rate / 2.0 ? 0 : end;
            if (_useLong[b]) _longLimit = Math.Max(_longLimit, _high[b]);
            else _shortLimit = Math.Max(_shortLimit, _high[b]);
        }
    }

    private static float[] Hann(int n)
    {
        var result = new float[n];
        for (int i = 0; i < n; i++) result[i] = (float)(.5 - .5 * Math.Cos(2 * Math.PI * i / (n - 1)));
        return result;
    }

    internal static double BandCenter(int b) => Centers[b];

    internal bool Push(ReadOnlySpan<float> channels, double sensitivity)
    {
        for (int c = 0; c < _channels; c++)
        {
            float v = channels[c];
            v = float.IsFinite(v) ? Math.Clamp(v, -1, 1) : 0;
            _ring[c][_write] = v;
            _sumSquares += v * v;
        }
        _write = (_write + 1) & (LongN - 1);
        _filled = Math.Min(LongN, _filled + 1);
        if (++_pending < _hop) return false;
        int count = _pending; _pending = 0;
        LastRms = Math.Sqrt(_sumSquares / (count * (double)_channels)); _sumSquares = 0;
        double dt = count / (double)_rate;
        if (_filled < ShortN) return true;
        _silentSamples = LastRms < .00008 ? Math.Min(LongN, _silentSamples + count) : 0;
        if (_silentSamples >= LongN)
        {
            // Gate the digital-silence tail without pumping the adaptive reference.
            Array.Clear(_amplitude);
            _longValid = false;
            _longCountdown = 0;
            Map(dt, sensitivity, 0);
            return true;
        }
        // Bass windows overlap by 87.5% at 48kHz; their longer integration
        // does not need the same 5.3ms update cadence as short transients.
        bool updateLong = !_longValid || ++_longCountdown >= 2;
        if (updateLong)
        {
            _longValid = true; _longCountdown = 0;
            Array.Clear(_longPower);
        }
        Array.Clear(_shortPower);
        if (_channels == 2)
        {
            if (updateLong) TransformStereo(_long, _longWindow, _longPower, 12, _longLimit);
            TransformStereo(_short, _shortWindow, _shortPower, 10, _shortLimit);
        }
        else
        {
            for (int c = 0; c < _channels; c++)
            {
                if (updateLong) Transform(_ring[c], _long, _longWindow, _longPower, 12, _longLimit);
                Transform(_ring[c], _short, _shortWindow, _shortPower, 10, _shortLimit);
            }
        }
        double peak = 0;
        for (int b = 0; b < Bands; b++)
        {
            var power = _useLong[b] ? _longPower : _shortPower;
            double max = 0;
            for (int k = _low[b]; k < _high[b]; k++) max = Math.Max(max, power[k]);
            _amplitude[b] = Math.Sqrt(max / _channels);
            peak = Math.Max(peak, _amplitude[b]);
        }
        Map(dt, sensitivity, peak);
        return true;
    }

    // Pack two real signals into one complex FFT. For real L/R, the sum of
    // their bin powers is (|Z[k]|^2 + |Z[N-k]|^2)/2. No channel cancellation.
    private void TransformStereo(Complex[] fft, float[] window, double[] power, int order, int limit)
    {
        int n = fft.Length;
        int start = (_write - n + LongN) & (LongN - 1);
        var left = _ring[0];
        var right = _ring[1];
        for (int i = 0; i < n; i++)
        {
            int index = (start + i) & (LongN - 1);
            fft[i].X = left[index] * window[i];
            fft[i].Y = right[index] * window[i];
        }
        FastFourierTransform.FFT(true, order, fft);
        double correction = 4.0 * n / (n - 1);
        double scale = correction * correction * .5;
        for (int k = 1; k < limit; k++)
        {
            double re = fft[k].X, im = fft[k].Y;
            double mirrorRe = fft[n - k].X, mirrorIm = fft[n - k].Y;
            power[k] += scale * (re * re + im * im + mirrorRe * mirrorRe + mirrorIm * mirrorIm);
        }
    }


    private void Transform(float[] ring, Complex[] fft, float[] window, double[] power, int order, int limit)
    {
        int n = fft.Length;
        int start = (_write - n + LongN) & (LongN - 1);
        for (int i = 0; i < n; i++)
        {
            fft[i].X = ring[(start + i) & (LongN - 1)] * window[i];
            fft[i].Y = 0;
        }
        FastFourierTransform.FFT(true, order, fft);
        double correction = 4.0 * n / (n - 1);
        for (int k = 1; k < limit; k++)
        {
            double re = fft[k].X * correction, im = fft[k].Y * correction;
            power[k] += re * re + im * im;
        }
    }

    private void Map(double dt, double sensitivity, double peak)
    {
        const double floor = -66;
        double peakDb = 20 * Math.Log10(Math.Max(peak, 1e-12));
        // Slow and bounded adaptation, frozen for quiet passages or silence.
        if (peakDb > -35)
        {
            double desired = Math.Clamp(-12 - peakDb, -4, 4);
            _gainDb += (desired - _gainDb) * (1 - Math.Exp(-dt / 2.5));
        }
        double userDb = 20 * Math.Log10(double.IsFinite(sensitivity) ? Math.Clamp(sensitivity, .5, 2.5) : 1);
        double bassAttack = 1 - Math.Exp(-dt / .012), midAttack = 1 - Math.Exp(-dt / .009), highAttack = 1 - Math.Exp(-dt / .005);
        double bassRelease = 1 - Math.Exp(-dt / .105), midRelease = 1 - Math.Exp(-dt / .085), highRelease = 1 - Math.Exp(-dt / .065);
        for (int b = 0; b < Bands; b++)
        {
            double db = 20 * Math.Log10(Math.Max(_amplitude[b], 1e-12));
            // Reject numerical/window leakage without flattening quiet signals.
            double threshold = Math.Max(floor, peakDb - 36);
            _open[b] = peak > 0 && db >= threshold + (_open[b] ? 0 : 3);
            double target = 0;
            if (_open[b])
            {
                double u = Math.Max(0, (db + _gainDb + userDb - floor) / 60.0);
                // Soft, asymptotic knee: no hard clipping or automatic normalization to 1.
                double relative = Math.Clamp(_amplitude[b] / Math.Max(peak, 1e-12), 0, 1);
                target = .94 * (1 - Math.Exp(-2.2 * Math.Pow(u, .85))) * (.20 + .80 * Math.Pow(relative, .45));
            }
            _hold[b] = Math.Max(0, _hold[b] - dt);
            if (target >= _held[b] && target > 0)
            {
                _held[b] = target;
                _hold[b] = .030;
            }
            else if (_hold[b] == 0) _held[b] = target;
            double desired = Math.Max(target, _held[b]);
            double hz = BandCenter(b);
            double alpha = desired > Levels[b] ? (hz < 180 ? bassAttack : hz > 2500 ? highAttack : midAttack)
                                               : (hz < 180 ? bassRelease : hz > 2500 ? highRelease : midRelease);
            Levels[b] = (float)(Levels[b] + (desired - Levels[b]) * alpha);
            if (Levels[b] < .0001f) Levels[b] = 0;
        }
    }
}
