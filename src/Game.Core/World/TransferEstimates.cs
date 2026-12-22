using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.World;

/// <summary>Rough cost of reaching one body from a low parking orbit, all in m/s.</summary>
/// <param name="Departure">Burn that leaves the parking orbit on the transfer.</param>
/// <param name="PlaneChange">Worst case for the inclination difference; often much less from a good window.</param>
/// <param name="Capture">Burn into a low circular orbit; near zero for a patient pilot with a heat shield
/// where <see cref="Aerobraking"/> is set.</param>
/// <param name="Landing">From low orbit to the surface, with a tenth added for gravity losses. NaN where there is no surface.</param>
/// <param name="FlightSeconds">Coast time.</param>
/// <param name="WindowSeconds">Time until the next departure opportunity.</param>
/// <param name="WindowPeriodSeconds">Time between opportunities.</param>
public sealed record TransferEstimate(string Body, double Departure, double PlaneChange, double Capture, double Landing,
    bool Aerobraking, double FlightSeconds, double WindowSeconds, double WindowPeriodSeconds)
{
    /// <summary>Low orbit to low orbit, braking with the engine.</summary>
    public double Total => Departure + PlaneChange + Capture;
}

/// <summary>Hohmann transfers between circular orbits at each body's semi-major axis, patched at the spheres
/// of influence. Good to about 15% for planning; eccentric targets can be cheaper or dearer.</summary>
public static class TransferEstimates
{
    /// <summary>Every body that can be reached from an orbit around <paramref name="home"/> at time <paramref name="now"/>.</summary>
    public static IReadOnlyList<TransferEstimate> From(StarSystem system, CelestialBody home, double parkingAltitude, double now = 0)
    {
        ArgumentNullException.ThrowIfNull(system); ArgumentNullException.ThrowIfNull(home);
        var result = new List<TransferEstimate>();
        foreach (var body in system.Bodies)
            if (body != home && body.Orbit is not null && (body.Parent == home || (home.Parent is not null && (body.Parent == home.Parent || body.Parent?.Parent == home.Parent) && body.Parent != home.Parent!.Parent)))
                result.Add(Estimate(home, body, parkingAltitude, now));
        return result;
    }

    /// <summary>A comfortable low orbit: clear of the atmosphere and of the highest ground.</summary>
    public static double LowOrbitRadius(CelestialBody body) =>
        body.PhysicsEntryRadius + Math.Max(10_000, .02 * body.Radius) * Math.Min(1, body.Radius / 200_000);

    private static TransferEstimate Estimate(CelestialBody home, CelestialBody target, double parkingAltitude, double now)
    {
        double parking = home.Radius + parkingAltitude, low = LowOrbitRadius(target);
        bool air = target.Atmosphere is not null;
        double landing = target.Parent!.Parent is null && target.Terrain is null ? double.NaN
            : air ? .1 * Circular(target, low) : 1.1 * (Circular(target, low) - Burn(target.GravitationalParameter, low, target.Radius) + Speed(target.GravitationalParameter, target.Radius, (low + target.Radius) / 2));
        if (target.Parent == home)
        {
            double r = target.Orbit!.Value.SemiMajorAxis, mu = home.GravitationalParameter, transfer = (parking + r) / 2;
            double arrive = Circular(home, r) - Speed(mu, r, transfer);
            return new(target.Name, Speed(mu, parking, transfer) - Circular(home, parking), Tilt(Speed(mu, r, transfer), Plane(home, target)),
                Hyperbolic(target, low, arrive), landing, air, HalfPeriod(mu, transfer), 0, 2 * Math.PI * Math.Sqrt(parking * parking * parking / mu));
        }
        var planet = target.Parent == home.Parent ? target : target.Parent!;
        double sun = home.Parent!.GravitationalParameter, r1 = home.Orbit!.Value.SemiMajorAxis, r2 = planet.Orbit!.Value.SemiMajorAxis, a = (r1 + r2) / 2;
        double leave = Math.Abs(Speed(sun, r1, a) - Circular(home.Parent, r1)), meet = Math.Abs(Speed(sun, r2, a) - Circular(home.Parent, r2));
        double plane = Tilt(Math.Min(Speed(sun, r1, a), Speed(sun, r2, a)), Plane(home, planet)), flight = HalfPeriod(sun, a);
        if (target != planet)
        {
            // Fall past the planet with periapsis on the moon's orbit and match the moon there.
            double r = target.Orbit!.Value.SemiMajorAxis;
            meet = Math.Sqrt(meet * meet + 2 * planet.GravitationalParameter / r) - Circular(planet, r) * Math.Cos(target.Orbit.Value.Inclination);
        }
        var (wait, period) = Window(home, planet, flight, now);
        return new(target.Name, Hyperbolic(home, parking, leave), plane, Hyperbolic(target, low, Math.Abs(meet)), landing, air, flight, wait, period);
    }

    private static double Circular(CelestialBody body, double radius) => Math.Sqrt(body.GravitationalParameter / radius);
    private static double Speed(double mu, double radius, double semiMajorAxis) => Math.Sqrt(mu * (2 / radius - 1 / semiMajorAxis));
    /// <summary>Slowing from a low circular orbit until the far side of the orbit touches the ground.</summary>
    private static double Burn(double mu, double low, double ground) => Speed(mu, low, (low + ground) / 2);
    private static double Hyperbolic(CelestialBody body, double radius, double excess) =>
        Math.Sqrt(excess * excess + 2 * body.GravitationalParameter / radius) - Circular(body, radius);
    private static double HalfPeriod(double mu, double a) => Math.PI * Math.Sqrt(a * a * a / mu);
    private static double Tilt(double speed, double angle) => 2 * speed * Math.Sin(angle / 2);

    private static double Plane(CelestialBody home, CelestialBody target)
    {
        // A moon is reached from a parking orbit in the reference plane, whatever its planet is doing.
        Vec3d reference = target.Parent == home ? Vec3d.UnitY : Normal(home), other = Normal(target);
        return Math.Acos(Math.Clamp(Vec3d.Dot(reference, other), -1, 1));
    }
    private static Vec3d Normal(CelestialBody body)
    {
        var state = body.ParentRelativeState(0); return Vec3d.Cross(state.Position, state.Velocity).Normalized();
    }

    /// <summary>First time the target will be half a turn away from here when the transfer gets there.</summary>
    private static (double Wait, double Period) Window(CelestialBody home, CelestialBody target, double flight, double now)
    {
        double n1 = home.Orbit!.Value.MeanMotion, n2 = target.Orbit!.Value.MeanMotion, period = 2 * Math.PI / Math.Abs(n1 - n2);
        double Miss(double t)
        {
            Vec3d from = home.ParentRelativeState(t).Position, to = target.ParentRelativeState(t + flight).Position, normal = Normal(home);
            return Math.Atan2(Vec3d.Dot(Vec3d.Cross(from, to), normal), Vec3d.Dot(from, to));   // ±pi at a window
        }
        const int steps = 720; double previous = Miss(now);
        for (int i = 1; i <= steps + 60; i++)
        {
            double t = now + i * period / steps, miss = Miss(t);
            if (Math.Abs(miss - previous) > Math.PI) return (t - now, period);
            previous = miss;
        }
        return (double.NaN, period);
    }
}
