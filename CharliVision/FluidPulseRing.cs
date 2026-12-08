using System;
using System.Windows;
using System.Windows.Media;

namespace CharliVision;

// 92 DSP bands remain intact. 48 visual anchors, fixed angular mapping.
internal sealed class FluidPulseRing
{
    internal const int Count = 48;
    private const int Bands = 92;
    private const double Step = 2 * Math.PI / Count;
    private static readonly double[] Cos = new double[Count], Sin = new double[Count];
    private static readonly (int Band,double Weight)[][] Weights = new (int,double)[Count][];
    private static readonly double[] WeightSums = new double[Count];
    private static readonly double[] BisectorX = new double[Count], BisectorY = new double[Count];
    private readonly double[] _input = new double[Bands];
    private static readonly double ResponseScale = 1.0 / (1 - Math.Exp(-1.65));
    private readonly double[] _radius = new double[Count];
    private readonly Point[] _point = new Point[Count];
    private readonly Vector[] _handle = new Vector[Count];
    internal double MaxExtent { get; private set; }
    internal double MinRadius { get; private set; }

    static FluidPulseRing()
    {
        for (int i = 0; i < Count; i++)
        {
            double angle = Step * i - Math.PI / 2;
            Cos[i] = Math.Cos(angle); Sin[i] = Math.Sin(angle);
            BisectorX[i] = Math.Cos(angle + Step/2);
            BisectorY[i] = Math.Sin(angle + Step/2);
            var active = new System.Collections.Generic.List<(int,double)>(32);
            for (int b = 0; b < Bands; b++)
            {
                double position = (b + .5) * Count / Bands - .5;
                double distance = Math.Abs(i - position);
                distance = Math.Min(distance, Count - distance);
                double hz = HyperPulseDsp.BandCenter(b);
                double sigma = hz < 180 ? 2.45 : hz < 2500 ? 1.55 : 1.02;
                if (distance > 3.2 * sigma) continue;
                double w = Math.Exp(-.5 * distance * distance / (sigma * sigma));
                active.Add((b,w)); WeightSums[i] += w;
            }
            Weights[i] = active.ToArray();
        }
    }

    internal static double SafeLimit(double width, double height, double scale, double dpiScale, double glowWidth)
    {
        if (scale <= 0 || dpiScale <= 0) return 0;
        double edge = Math.Min(width,height) / (2 * scale);
        return edge - glowWidth / 2 - Math.Max(1.5, 2.5 / (scale * dpiScale));
    }

    internal StreamGeometry? Build(float[] levels, double safe)
    {
        MaxExtent = 0; MinRadius = 0;
        const double inner = 112.5, idle = 115;
        if (!double.IsFinite(safe) || safe < idle + 1.5) return null;
        double cap = Math.Min(168, safe - .06 * (safe - idle));
        if (cap <= idle) return null;
        for (int b = 0; b < Bands; b++) _input[b] = float.IsFinite(levels[b]) ? Math.Clamp(levels[b],0,1) : 0;
        for (int i = 0; i < Count; i++)
        {
            double peak = 0, sum = 0;
            foreach (var (b,w) in Weights[i])
            {
                double v = _input[b] * w;
                peak = Math.Max(peak,v);
                sum += v;
            }
            double u = .86 * peak + .14 * (WeightSums[i] > 0 ? sum / WeightSums[i] : 0);
            double amplitude = (1 - Math.Exp(-1.65 * u)) * ResponseScale;
            _radius[i] = idle + (cap - idle) * amplitude;
            _point[i] = new Point(_radius[i] * Cos[i], _radius[i] * Sin[i]);
        }

        for (int i = 0; i < Count; i++)
        {
            int prev = (i + Count - 1) % Count, next = (i + 1) % Count;
            double left = _radius[i] - _radius[prev], right = _radius[next] - _radius[i];
            double dr = left * right > 0 ? 2 * left * right / (left + right) : 0;
            double r = _radius[i];
            var h = new Vector((dr * Cos[i] - r * Step * Sin[i]) / 3,
                               (dr * Sin[i] + r * Step * Cos[i]) / 3);
            // Shared handles preserve C1, including the seam. Bezier convex hull
            // constrains the curve to the outer disk and inner half-plane.
            for (int k = 0; k < 12 && !HandleSafe(i,h,safe,inner); k++) h *= .5;
            if (!HandleSafe(i,h,safe,inner)) return null;
            _handle[i] = h;
        }

        var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var c = g.Open())
        {
            c.BeginFigure(_point[0], true, true);
            for (int i = 0; i < Count; i++)
            {
                int next = (i + 1) % Count;
                Point p = _point[i], q = _point[next], a = p + _handle[i], b = q - _handle[next];
                c.BezierTo(a,b,q,true,true);
                MaxExtent = Math.Max(MaxExtent, Math.Max(Math.Max(Norm(p),Norm(q)), Math.Max(Norm(a),Norm(b))));
            }
        }
        MinRadius = inner;
        g.Freeze();
        return g;
    }

    private static double Norm(Point p) => Math.Sqrt(p.X*p.X + p.Y*p.Y);

    private bool HandleSafe(int i, Vector h, double outer, double inner)
    {
        int prev = (i + Count - 1) % Count;
        Point a = _point[i] + h, b = _point[i] - h;
        double outer2 = outer*outer;
        return a.X*a.X + a.Y*a.Y <= outer2 && b.X*b.X + b.Y*b.Y <= outer2 &&
            a.X*BisectorX[i] + a.Y*BisectorY[i] >= inner &&
            b.X*BisectorX[prev] + b.Y*BisectorY[prev] >= inner;
    }

    internal bool VerifyLastCurve(double outer)
    {
        if (MinRadius <= 0 || MaxExtent > outer + 1e-8) return false;
        for (int i = 0; i < Count; i++)
        {
            int j = (i + 1) % Count;
            Point p = _point[i], a = p + _handle[i], q = _point[j], b = q - _handle[j];
            Vector incoming = q - b, outgoing = (q + _handle[j]) - q;
            if ((incoming - outgoing).Length > 1e-8) return false;
            for (int k = 0; k <= 32; k++)
            {
                double t = k / 32.0, u = 1 - t;
                Point v = new Point(u*u*u*p.X+3*u*u*t*a.X+3*u*t*t*b.X+t*t*t*q.X,
                                    u*u*u*p.Y+3*u*u*t*a.Y+3*u*t*t*b.Y+t*t*t*q.Y);
                double norm = Norm(v);
                if (!double.IsFinite(norm) || norm < MinRadius - 1e-8 || norm > outer + 1e-8) return false;
            }
        }
        return true;
    }
}
