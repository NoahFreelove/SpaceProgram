using System;

namespace Game.Rendering;

/// <summary>How a black hole bends light, from its gravitational parameter alone.</summary>
/// <remarks>
/// A real hole of planetary mass is smaller than a grain of sand and bends light by a few millionths of a degree:
/// nothing could be seen. The game keeps general relativity and changes one number, as if light here travelled at
/// <see cref="LightSpeed"/>, seven kilometres a second. Everything else follows from the simulated mass: the Visitor's
/// horizon is 80 km and its shadow 208 km, as wide as Luna. An Einstein ring grows with the square root of the horizon
/// over the distance, so the stars around it visibly shift from hundreds of times further away than its disc resolves.
/// </remarks>
public static class Lensing
{
    public const double LightSpeed = 7071.0678118654755;
    /// <summary>Impact parameter below which light falls in, in horizon radii: 3√3/2.</summary>
    public const double CriticalImpact = 2.598076211353316;

    /// <summary>Radius of the horizon in metres.</summary>
    public static double HorizonRadius(double gravitationalParameter) => 2 * gravitationalParameter / (LightSpeed * LightSpeed);

    /// <summary>Angle in radians by which light passing at <paramref name="impact"/> horizon radii is turned.</summary>
    /// <remarks>Fitted to the exact Schwarzschild integral within 3e-4 rad from grazing light to infinity: a logarithm that
    /// diverges at the photon sphere plus a small smooth remainder. lens.frag holds the same formula.</remarks>
    public static double Deflection(double impact)
    {
        double x = CriticalImpact / impact; if (x >= 1) return double.PositiveInfinity;
        double log = Math.Log(1 - x); return -log - .2301996 * x + .0560808 * x * x + .0208590 * x * x * x - .2463618 * ((1 - x) * log + x);
    }

    /// <summary>Angular radius of the ring into which something far behind the hole is drawn out.</summary>
    public static double EinsteinAngle(double horizonRadius, double distance) => Math.Sqrt(2 * horizonRadius / distance);

    /// <summary>Angular radius of the black disc.</summary>
    public static double ShadowAngle(double horizonRadius, double distance)
    {
        double near = horizonRadius / distance; return near >= 1 ? Math.PI : Math.Asin(Math.Min(1, CriticalImpact * near * Math.Sqrt(1 - near)));
    }
}
