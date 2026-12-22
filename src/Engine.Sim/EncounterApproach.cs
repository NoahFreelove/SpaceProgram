using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>Aims a star-orbiting intruder so that it passes a chosen body at a chosen distance, from wherever
/// the planets happen to be. The path is a plain two-body orbit round the star; close-range gravity bends it
/// a little, which is what the n-body window is for.</summary>
/// <param name="AfterSeconds">Earliest time until closest approach.</param>
/// <param name="MissDistance">Centre-to-centre distance aimed for, on the target's trailing side, so the pull
/// slows a moon instead of throwing it out of its planet's sphere.</param>
/// <param name="SemiMajorAxis">Of the intruder's orbit; more than half the target's distance from the star.</param>
/// <param name="ApproachAngle">Between the intruder's path and the line to the star, radians. Positive
/// overtakes in the planets' direction, negative meets them head-on.</param>
/// <param name="Inclination">Of the path out of the target planet's orbital plane, radians.</param>
/// <param name="Phase">For a moon: wait until it is this far round its planet, radians from the point farthest
/// from the star.</param>
public readonly record struct EncounterApproach(double AfterSeconds, double MissDistance, double SemiMajorAxis, double ApproachAngle, double Inclination, double? Phase)
{
    /// <summary>Root-relative state now, and the time of closest approach it leads to.</summary>
    /// <exception cref="ArgumentException">The orbit is too small to reach the target, or a phase was asked of a planet.</exception>
    public (OrbitalState State, double AtSeconds) Aim(CelestialBody target, double nowSeconds)
    {
        ArgumentNullException.ThrowIfNull(target);
        var planet = target.Parent?.Parent is null ? target : target.Parent;
        if (planet.Parent is not { Parent: null } star) throw new ArgumentException($"'{target.Name}' must orbit the star or one of its planets.", nameof(target));
        double at = nowSeconds + AfterSeconds;
        if (Phase is { } wanted) at = NextPhase(target, planet, wanted, at);

        var home = planet.AbsoluteState(at); var aim = target.AbsoluteState(at);
        Vec3d outward = home.Position.Normalized(), normal = Vec3d.Cross(home.Position, home.Velocity).Normalized(), onward = Vec3d.Cross(normal, outward);
        double speedSquared = star.GravitationalParameter * (2 / aim.Position.Length - 1 / SemiMajorAxis);
        if (!(speedSquared > 0)) throw new ArgumentException($"A semi-major axis of {SemiMajorAxis} m never reaches '{target.Name}'.");
        Vec3d velocity = (outward * -Math.Cos(ApproachAngle) + (onward * Math.Cos(Inclination) + normal * Math.Sin(Inclination)) * Math.Sin(ApproachAngle)) * Math.Sqrt(speedSquared);
        Vec3d relative = (velocity - aim.Velocity).Normalized(), motion = ReferenceEquals(target, planet) ? aim.Velocity : aim.Velocity - home.Velocity;
        Vec3d side = motion - relative * Vec3d.Dot(motion, relative);
        if (side.Length < 1e-6 * motion.Length) side = Vec3d.Cross(relative, normal);
        var orbit = OrbitalMechanics.FromStateVectors(aim.Position - side.Normalized() * MissDistance, velocity, star.GravitationalParameter, at);
        return (OrbitalMechanics.ToStateVectors(orbit, nowSeconds), at);
    }

    private static double NextPhase(CelestialBody moon, CelestialBody planet, double phase, double from)
    {
        if (ReferenceEquals(moon, planet)) throw new ArgumentException($"'{moon.Name}' orbits the star, so it has no phase to wait for.");
        double step = 2 * Math.PI / moon.Orbit!.Value.MeanMotion / 48;
        double before = Offset(from);
        for (int i = 1; i <= 200; i++)
        {
            double time = from + i * step, now = Offset(time);
            if (before <= 0 && now > 0 && now - before < Math.PI)
            {
                double low = time - step, high = time;
                for (int k = 0; k < 60; k++) { double mid = (low + high) / 2; if (Offset(mid) <= 0) low = mid; else high = mid; }
                return high;
            }
            before = now;
        }
        throw new ArgumentException($"'{moon.Name}' never reaches that phase.");

        double Offset(double time)
        {
            var local = moon.ParentRelativeState(time); Vec3d normal = Vec3d.Cross(local.Position, local.Velocity).Normalized(), sunward = planet.AbsolutePosition(time);
            Vec3d zero = (sunward - normal * Vec3d.Dot(sunward, normal)).Normalized();
            return Math.IEEERemainder(Math.Atan2(Vec3d.Dot(Vec3d.Cross(zero, local.Position), normal), Vec3d.Dot(zero, local.Position)) - phase, 2 * Math.PI);
        }
    }
}
