using System;
using Engine.Core;

namespace Game.Core.World;

/// <summary>The orbit that joins two points in a given time, in less than one turn.</summary>
/// <remarks>Universal variables after Curtis, "Orbital Mechanics for Engineering Students", algorithm 5.2, but solved by
/// bisection: the time of flight rises steadily with z, so it cannot run away the way Newton's method does near a half turn.</remarks>
public static class Lambert
{
    /// <param name="normal">Which way round to go: the way that turns to the left seen from this side.</param>
    /// <returns>Velocities at both ends, or null when the points are in line with the centre or no such orbit exists.</returns>
    public static (Vec3d Departure, Vec3d Arrival)? Solve(in Vec3d from, in Vec3d to, double seconds, double mu, in Vec3d normal)
    {
        double r1 = from.Length, r2 = to.Length; if (!(seconds > 0) || r1 <= 0 || r2 <= 0) return null;
        double cos = Math.Clamp(Vec3d.Dot(from, to) / (r1 * r2), -1, 1), angle = Math.Acos(cos);
        if (Vec3d.Dot(Vec3d.Cross(from, to), normal) < 0) angle = 2 * Math.PI - angle;
        double sin = Math.Sin(angle); if (Math.Abs(sin) < 1e-7) return null;
        double a = sin * Math.Sqrt(r1 * r2 / (1 - cos)), low = -4 * Math.PI * Math.PI, high = 4 * Math.PI * Math.PI, root = Math.Sqrt(mu);
        double Y(double z) { var (c, s) = Stumpff(z); return r1 + r2 + a * (z * s - 1) / Math.Sqrt(c); }
        double Time(double z) { double y = Y(z); if (y < 0) return -1; var (c, s) = Stumpff(z); double x = Math.Sqrt(y / c); return (x * x * x * s + a * Math.Sqrt(y)) / root; }
        while (Time(low) > seconds) { low *= 2; if (low < -1e6) return null; }
        for (int i = 0; i < 70; i++) { double middle = (low + high) / 2; if (Time(middle) < seconds) low = middle; else high = middle; if (high - low < 1e-13 * Math.Max(1, Math.Abs(low))) break; }
        double end = (low + high) / 2, size = Y(end); if (!(size > 0) || !double.IsFinite(size)) return null;
        double f = 1 - size / r1, g = a * Math.Sqrt(size / mu), gDot = 1 - size / r2; if (Math.Abs(g) < 1e-12) return null;
        return ((to - from * f) / g, (to * gDot - from) / g);
    }

    private static (double C, double S) Stumpff(double z)
    {
        if (z > 1e-3) { double r = Math.Sqrt(z); return ((1 - Math.Cos(r)) / z, (r - Math.Sin(r)) / (r * r * r)); }
        if (z < -1e-3) { double r = Math.Sqrt(-z); return ((Math.Cosh(r) - 1) / -z, (Math.Sinh(r) - r) / (r * r * r)); }
        return (.5 - z / 24 + z * z / 720, 1.0 / 6 - z / 120 + z * z / 5040);
    }
}
