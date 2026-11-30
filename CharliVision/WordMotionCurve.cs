using System;

namespace CharliVision;

internal static class WordMotionCurve
{
    private static double Unit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    internal static double Peak(double durationSeconds) => .88 + .27 * Unit((durationSeconds - .15) / 2.5);
    internal static double LandingMs(double durationSeconds) => Math.Clamp(95 + Math.Max(0, durationSeconds) * 33.0, 95, 220);
    private static double Ease(double t) { t = Unit(t); return t * t * (3 - 2 * t); }
    internal static double Lift(double progress, double durationSeconds) => Peak(durationSeconds) * Ease(progress);
    internal static double Landing(double elapsedMs, double durationSeconds) => Peak(durationSeconds) * (1 - Ease(elapsedMs / LandingMs(durationSeconds)));
    internal static double Pulse(double progress, double durationSeconds) => Peak(durationSeconds) * Math.Sin(Math.PI * Unit(progress));
    internal static double Wave(double progress, int index, int count)
    {
        double p = Unit(progress);
        double phase = count > 1 ? Math.Clamp((double)index / (count - 1), 0, 1) : 0;
        return Math.Sin(Math.PI * p) * Math.Sin(2 * Math.PI * (p - phase * .45));
    }
    internal static double WavePrepared(double envelope, double sine, double cosine, double phaseSin, double phaseCos) =>
        envelope * (sine * phaseCos - cosine * phaseSin);
    internal static string NormalizeMode(string? mode) => mode is "Liquid" or "Pulse" ? mode : "Classic";
}
