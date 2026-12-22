using System;
using Engine.Core;

namespace Game.Core.World;

/// <summary>The orbit that joins two points in a given time, in less than one turn or after a number of full ones.</summary>
/// <remarks>Universal variables after Curtis, "Orbital Mechanics for Engineering Students", algorithm 5.2, but solved by
/// bisection: the time of flight rises steadily with z, so it cannot run away the way Newton's method does near a half turn.</remarks>
public static class Lambert
{
    /// <param name="normal">Which way round to go: the way that turns to the left seen from this side.</param>
    /// <returns>Velocities at both ends, or null when the points are in line with the centre or no such orbit exists.</returns>
    public static (Vec3d Departure, Vec3d Arrival)? Solve(in Vec3d from, in Vec3d to, double seconds, double mu, in Vec3d normal)
    {
        if (Arc.Between(from, to, seconds, mu, normal) is not { } arc) return null;
        double low = -4 * Math.PI * Math.PI, high = 4 * Math.PI * Math.PI; while (arc.Time(low) > seconds) { low *= 2; if (low < -1e6) return null; }
        return arc.Ends(from, to, Bisect(arc, low, high, seconds, true));
    }

    /// <summary>The same, but going all the way round a number of times first. There are two such orbits, a short one and a long one, or none when the time is too short.</summary>
    public static ((Vec3d Departure, Vec3d Arrival) Short, (Vec3d Departure, Vec3d Arrival) Long)? Solve(in Vec3d from, in Vec3d to, double seconds, double mu,
        in Vec3d normal, int turns)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(turns, 1); if (Arc.Between(from, to, seconds, mu, normal) is not { } arc) return null;
        // Between the two ends, where the time runs off to infinity, it has a single lowest point.
        double low = 4 * Math.PI * Math.PI * turns * turns * (1 + 1e-9), high = 4 * Math.PI * Math.PI * (turns + 1) * (turns + 1) * (1 - 1e-9), a = low,
            b = high;
        const double g = .6180339887498949;
        for (int i = 0; i < 36; i++) { double p = b - (b - a) * g, q = a + (b - a) * g; if (arc.Time(p) < arc.Time(q)) b = q; else a = p; }
        double least = (a + b) / 2; if (arc.Time(least) > seconds) return null;
        var near = arc.Ends(from, to, Bisect(arc, least, high, seconds, true)); var far = arc.Ends(from, to, Bisect(arc, low, least, seconds, false));
        return near is { } one && far is { } two ? (one, two) : null;
    }

    private static double Bisect(in Arc arc, double low, double high, double seconds, bool rising)
    {
        for (int i = 0; i < 70 && high - low >= 1e-13 * Math.Max(1, Math.Abs(low)); i++)
        {
            double middle = (low + high) / 2; if (arc.Time(middle) < seconds == rising) low = middle; else high = middle;
        }
        return (low + high) / 2;
    }

    private readonly record struct Arc(double R1, double R2, double A, double Mu)
    {
        internal static Arc? Between(in Vec3d from, in Vec3d to, double seconds, double mu, in Vec3d normal)
        {
            double r1 = from.Length, r2 = to.Length; if (!(seconds > 0) || r1 <= 0 || r2 <= 0) return null;
            double cos = Math.Clamp(Vec3d.Dot(from, to) / (r1 * r2), -1, 1), angle = Math.Acos(cos);
            if (Vec3d.Dot(Vec3d.Cross(from, to), normal) < 0) angle = 2 * Math.PI - angle;
            double sin = Math.Sin(angle); return Math.Abs(sin) < 1e-7 ? null : new(r1, r2, sin * Math.Sqrt(r1 * r2 / (1 - cos)), mu);
        }
        private double Y(double z) { var (c, s) = Stumpff(z); return R1 + R2 + A * (z * s - 1) / Math.Sqrt(c); }
        internal double Time(double z) { double y = Y(z); if (y < 0) return -1; var (c, s) = Stumpff(z); double x = Math.Sqrt(y / c); return (x * x * x * s
            + A * Math.Sqrt(y)) / Math.Sqrt(Mu); }
        internal (Vec3d, Vec3d)? Ends(in Vec3d from, in Vec3d to, double z)
        {
            double size = Y(z); if (!(size > 0) || !double.IsFinite(size)) return null;
            double f = 1 - size / R1, g = A * Math.Sqrt(size / Mu), gDot = 1 - size / R2; if (Math.Abs(g) < 1e-12) return null;
            return ((to - from * f) / g, (to * gDot - from) / g);
        }
    }

    private static (double C, double S) Stumpff(double z)
    {
        if (z > 1e-3) { double r = Math.Sqrt(z); return ((1 - Math.Cos(r)) / z, (r - Math.Sin(r)) / (r * r * r)); }
        if (z < -1e-3) { double r = Math.Sqrt(-z); return ((Math.Cosh(r) - 1) / -z, (Math.Sinh(r) - r) / (r * r * r)); }
        return (.5 - z / 24 + z * z / 720, 1.0 / 6 - z / 120 + z * z / 5040);
    }
}
