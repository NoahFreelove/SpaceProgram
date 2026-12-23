using System;

namespace Engine.Sim;

/// <summary>What becomes of two worlds that touch.</summary>
public enum CollisionKind
{
    /// <summary>Too slow to come apart again: they become one.</summary>
    Merger,
    /// <summary>The larger keeps part of what hit it, and the rest is thrown away.</summary>
    Accretion,
    /// <summary>A graze: both go on, each poorer for it.</summary>
    HitAndRun,
    /// <summary>The larger loses more than it gains.</summary>
    Erosion,
    /// <summary>Nothing worth the name of a world is left.</summary>
    Shattered,
}

/// <summary>The outcome of a giant impact in numbers. The masses add up to what went in.</summary>
/// <param name="LargestKg">What is left as the larger world, without its ring; 0 when it is shattered.</param>
/// <param name="SecondKg">What is left of the smaller world as a body of its own; 0 unless it was a graze.</param>
/// <param name="RingKg">Thrown up, but held by the larger world.</param>
/// <param name="LostKg">Thrown clear of both.</param>
/// <param name="EscapeSpeed">Mutual escape speed at contact, m/s.</param>
/// <param name="Energy">Energy of motion at contact, seen from the middle of the two, J.</param>
/// <param name="LeavingSpeed">How fast the two part after a graze, m/s: always more than the escape speed.</param>
public readonly record struct GiantImpactOutcome(CollisionKind Kind, double LargestKg, double SecondKg, double RingKg, double LostKg,
    double EscapeSpeed, double Energy, double LeavingSpeed = 0);

/// <summary>
/// The scaling laws for collisions between planets: Leinhardt and Stewart 2012 (ApJ 745:79) for who keeps what, Genda, Kokubo and Ida 2012
/// (ApJ 744:137) for the speed above which a graze goes on, and the disk mass of Canup 2008 (Icarus 196:518). See PRECISION.md §91.
/// </summary>
/// <remarks>The worlds of this game are ten times as dense as real ones. The laws measure size by the radius the total mass would have at the
/// density of water, so a real density of <see cref="LikeDensity"/> is put in its place: then only ratios of mass, radius and speed count.</remarks>
public static class GiantImpact
{
    /// <summary>Dissipated energy against binding energy, and the exponent of the speed law, for planets that behave as fluids (their §5).</summary>
    public const double CStar = 1.9, MuBar = 0.36;
    /// <summary>Density of the planets the laws were found with, in units of the reference density, 1000 kg/m³.</summary>
    public const double LikeDensity = 5;
    /// <summary>A world with less than this part of the mass is no longer the same world: the edge of the super-catastrophic regime.</summary>
    public const double Shattered = 0.1;
    /// <summary>Part of the smaller world thrown clear even when the two become one.</summary>
    public const double SplashFraction = 0.01;

    /// <param name="mass">Of the larger world, kg.</param>
    /// <param name="speed">Relative speed at contact, m/s.</param>
    /// <param name="impactParameter">Sine of the angle between the line of centres and the motion: 0 head on, 1 a touch.</param>
    public static GiantImpactOutcome Judge(double mass, double radius, double smallMass, double smallRadius, double speed, double impactParameter)
    {
        Positive(mass, nameof(mass)); Positive(radius, nameof(radius)); Positive(smallMass, nameof(smallMass)); Positive(smallRadius, nameof(smallRadius)); Positive(speed, nameof(speed));
        if (!double.IsFinite(impactParameter) || impactParameter is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(impactParameter));
        if (smallMass > mass) throw new ArgumentException("The larger world comes first.", nameof(smallMass));
        const double g = DisruptionPlanner.GravitationalConstant; double total = mass + smallMass, reach = radius + smallRadius, gamma = smallMass / mass;
        double reduced = mass * smallMass / total, energy = .5 * reduced * speed * speed, q = energy / total, escape = Math.Sqrt(2 * g * total / reach);
        double alpha = Overlap(radius, smallRadius, impactParameter);
        // Radius the whole would have at the reference density (their R_C1).
        double size = Math.Cbrt((radius * radius * radius + smallRadius * smallRadius * smallRadius) * LikeDensity);
        double threshold = Threshold(total, size, gamma, alpha);
        // Merging: slower than the escape speed of what really takes part (53), or too slow to get away again after a graze (Genda, 16).
        double taking = mass + alpha * smallMass, joined = Math.Cbrt(radius * radius * radius + alpha * smallRadius * smallRadius * smallRadius);
        bool grazing = impactParameter > radius / reach; double leaving = MergingSpeed(gamma, impactParameter) * escape;
        if (speed < Math.Sqrt(2 * g * taking / joined) || grazing && speed < leaving)
        {
            double lost = Math.Min(SplashFraction * smallMass, .5 * q / threshold * total), ring = Ring(total, smallMass, gamma, alpha);
            return new(CollisionKind.Merger, total - lost - ring, 0, ring, lost, escape, energy);
        }
        double largest = Largest(q / threshold);
        if (grazing && largest * total > .9 * mass)
        {
            double left = Survivor(mass, radius, smallMass, smallRadius, speed, impactParameter), kept = Math.Min(mass, largest * total);
            // The larger one hardly notices; of the smaller one there is not enough left to go on with.
            if (left < Shattered * smallMass) return new(CollisionKind.Erosion, kept, 0, 0, total - kept, escape, energy);
            return new(CollisionKind.HitAndRun, kept, left, 0, total - kept - left, escape, energy, speed * escape / leaving);
        }
        if (largest < Shattered) return new(CollisionKind.Shattered, 0, 0, 0, total, escape, energy);
        double bound = largest * total, held = Math.Min(Ring(total, smallMass, gamma, alpha), .25 * Math.Max(0, bound - mass) + .01 * smallMass); held = Math.Min(held, .5 * bound);
        return new(bound > mass ? CollisionKind.Accretion : CollisionKind.Erosion, bound - held, 0, held, total - bound, escape, energy);
    }

    /// <summary>Part of the smaller world that runs into the larger one instead of past it (11).</summary>
    public static double Overlap(double radius, double smallRadius, double impactParameter)
    {
        double b = impactParameter * (radius + smallRadius); if (radius > b + smallRadius) return 1; double l = Math.Clamp(radius + smallRadius - b, 0, 2 * smallRadius);
        return (3 * smallRadius * l * l - l * l * l) / (4 * smallRadius * smallRadius * smallRadius);
    }

    /// <summary>Speed above which a graze goes on, in mutual escape speeds: Genda's (16).</summary>
    /// <remarks>The preprint prints the difference of the masses to the first power. Only its square gives back the speeds they measured, so
    /// it is squared here (PRECISION.md §91).</remarks>
    public static double MergingSpeed(double gamma, double impactParameter)
    {
        double uneven = Math.Pow((1 - gamma) / (1 + gamma), 2), steep = Math.Pow(1 - impactParameter, 2.5); return 2.43 * uneven * steep - .0408 * uneven + 1.86 * steep + 1.08;
    }

    /// <summary>Energy per kilogram that leaves half the mass together, J/kg: (28), corrected for the ratio of masses (23) and the angle (15).</summary>
    private static double Threshold(double total, double size, double gamma, double alpha)
    {
        double even = CStar * .6 * DisruptionPlanner.GravitationalConstant * total / size; double uneven = even * Math.Pow((gamma + 1) * (gamma + 1) / (4 * gamma), 2 / (3 * MuBar) - 1);
        double mass = total / (1 + gamma), small = total - mass, reduced = mass * small / total, taking = alpha * mass * small / (alpha * small + mass);
        return alpha <= 0 ? double.PositiveInfinity : uneven * Math.Pow(reduced / taking, 2 - 1.5 * MuBar);
    }

    /// <summary>Largest piece as a part of the whole: the universal law (5), and the tail beyond it (44).</summary>
    private static double Largest(double strength) => strength <= 1.8 ? 1 - .5 * strength : Shattered * Math.Pow(strength / 1.8, -1.5);

    /// <summary>Canup's disk, from the part of the smaller world that misses.</summary>
    private static double Ring(double total, double smallMass, double gamma, double alpha)
    {
        double passing = (1 - alpha) * smallMass; return Math.Min(.5 * passing, 2.8 * Math.Pow(.1 / gamma, 1.25) * passing * passing / total);
    }

    /// <summary>What is left of the smaller world after a graze: the same law the other way round, the larger one's cap hitting it (46 to 52).</summary>
    private static double Survivor(double mass, double radius, double smallMass, double smallRadius, double speed, double impactParameter)
    {
        double l = Math.Clamp((radius + smallRadius) * (1 - impactParameter), 0, 2 * smallRadius); if (l <= 0) return smallMass;
        double phi = 2 * Math.Acos(Math.Clamp((l - smallRadius) / smallRadius, -1, 1)), area = smallRadius * smallRadius * (Math.PI - (phi - Math.Sin(phi)) / 2);
        double chord = 2 * Math.Sqrt(Math.Max(0, radius * radius - (radius - l / 2) * (radius - l / 2))), density = mass / (4.0 / 3 * Math.PI * radius * radius * radius);
        double cap = Math.Min(area * chord * density, mass), total = cap + smallMass, gamma = Math.Min(cap, smallMass) / Math.Max(cap, smallMass);
        double size = Math.Cbrt(LikeDensity * (smallRadius * smallRadius * smallRadius + cap / density * 3 / (4 * Math.PI)));
        double q = .5 * cap * smallMass / total * speed * speed / total;
        return Math.Min(smallMass, Math.Max(0, Largest(q / Threshold(total, size, gamma, 1))) * total);
    }

    private static void Positive(double value, string name) { if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(name, "A positive finite SI value is required."); }
}
