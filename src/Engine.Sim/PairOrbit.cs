using System;

namespace Engine.Sim;

/// <summary>Two bodies that go round each other, seen from the point between them (PRECISION.md §86).</summary>
/// <remarks>An author describes one orbit, that of the second as seen from the first. Each of the two then follows the same ellipse, made
/// smaller by the share of mass the other has, on opposite sides and in step. The point itself has no mass: farther out, both together pull
/// as if they stood in it.</remarks>
public static class PairOrbit
{
    /// <summary>Radius of a barycentre in metres. There is nothing there to touch, but a body needs one.</summary>
    public const double PointRadius = 1;

    /// <summary>The orbit of one of the two round the point.</summary>
    /// <param name="relative">How the second goes round the first. Its gravitational parameter is not used.</param>
    /// <param name="other">Gravitational parameter of the other one.</param>
    /// <param name="second">True for the second of the two.</param>
    /// <remarks>Its gravitational parameter is not that of the point, but what a mass standing there would need to hold this ellipse at
    /// the period of the pair: other³ / (own + other)².</remarks>
    public static OrbitalElements Member(in OrbitalElements relative, double own, double other, bool second)
    {
        double share = other / (own + other);
        return relative with
        {
            SemiMajorAxis = relative.SemiMajorAxis * share, GravitationalParameter = other * share * share,
            ArgumentOfPeriapsis = second ? relative.ArgumentOfPeriapsis : relative.ArgumentOfPeriapsis + Math.PI,
        };
    }

    /// <summary>How far one of the two holds on to things. The heavier one's sphere reaches past the point between them at all times and never
    /// as far as the lighter one, whose own is smaller by the usual power of their masses.</summary>
    public static double SphereOfInfluence(in OrbitalElements relative, double own, double other)
    {
        double least = relative.SemiMajorAxis * (1 - relative.Eccentricity), most = relative.SemiMajorAxis * (1 + relative.Eccentricity);
        double light = Math.Min(own, other), heavy = Math.Max(own, other), sphere = .5 * (least + most * light / (own + other));
        return own >= other ? sphere : sphere * Math.Pow(light / heavy, .4);
    }

    /// <summary>The most eccentric orbit that two such masses may have. Beyond it the point between them would now and then lie bare, and a
    /// craft could fall towards nothing.</summary>
    public static double GreatestEccentricity(double first, double second)
    {
        double share = Math.Min(first, second) / (first + second); return (.8 - share) / (1 + share);
    }

    /// <summary>Nearest a third body can go round both for good: the empirical limit of Holman and Wiegert (1999, eq. 3) for a planet
    /// of two stars, as a semi-major axis in metres.</summary>
    public static double StableFrom(in OrbitalElements relative, double first, double second)
    {
        double e = relative.Eccentricity, m = Math.Min(first, second) / (first + second);
        return relative.SemiMajorAxis * (1.60 + 5.10 * e - 2.22 * e * e + 4.12 * m - 4.27 * e * m - 5.09 * m * m + 4.61 * e * e * m * m);
    }
}
