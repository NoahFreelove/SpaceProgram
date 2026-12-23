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
            if (body != home && !body.IsCentre && (body.Parent == home || (home.Parent is not null && (body.Parent == home.Parent || body.Parent is { IsCentre: false } planet && planet.Parent == home.Parent) && body.Parent != home.Parent!.Parent)))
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
        double landing = Landing(target);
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

    // ---- pieces for planning a trip step by step ------------------------

    /// <summary>From a low orbit to the surface; NaN where there is none. Air does nearly all of it.</summary>
    internal static double Landing(CelestialBody target)
    {
        if (target.IsCentre || target.Parent!.IsCentre && target.Terrain is null) return double.NaN;
        double low = LowOrbitRadius(target); if (target.Atmosphere is not null) return .1 * Circular(target, low);
        return 1.1 * (Circular(target, low) - Burn(target.GravitationalParameter, low, target.Radius) + Speed(target.GravitationalParameter, target.Radius, (low + target.Radius) / 2));
    }

    /// <summary>From the surface to a low orbit: going sideways fast enough, on top of the climb out of the air. Within a
    /// tenth of what the stock craft spend at Terra; too low where the air is much thicker.</summary>
    /// <param name="help">How much of the turning ground's speed goes the right way: 1 due east from the equator, 0 over the poles, -1 due west.</param>
    internal static double Ascent(CelestialBody body, double help = 1)
    {
        double low = LowOrbitRadius(body), gravity = body.GravitationalParameter / (body.Radius * body.Radius);
        double turning = body.Rotation is { } spin ? Math.Abs(spin.AngularVelocity.Length) * body.Radius : 0;
        return body.Atmosphere is { } air ? Circular(body, low) - turning * help + Math.Sqrt(2 * gravity * air.TopAltitude) : Landing(body);
    }

    /// <summary>Into a low orbit from a hyperbolic pass with this much speed to spare.</summary>
    internal static double StopFrom(CelestialBody target, double excess) => Hyperbolic(target, LowOrbitRadius(target), Math.Abs(excess));

    /// <summary>The same for a craft reaching the neighbourhood of the target's planet with this much to spare, when the target is a moon.</summary>
    internal static double Arriving(CelestialBody target, double excess)
    {
        // Another sun is like a planet in this: whoever comes from outside falls towards it first.
        if (target.Parent is not { Parent: not null } planet) return StopFrom(target, excess);
        double r = target.Orbit!.Value.SemiMajorAxis;
        return StopFrom(target, Math.Sqrt(excess * excess + 2 * planet.GravitationalParameter / r) - Circular(planet, r) * Math.Cos(target.Orbit.Value.Inclination));
    }

    /// <summary>Into a low orbit of a planet after falling to it from one of its moons.</summary>
    internal static double StopAfterFall(CelestialBody planet, CelestialBody moon)
    {
        double low = LowOrbitRadius(planet), r = moon.Orbit!.Value.SemiMajorAxis; return Speed(planet.GravitationalParameter, low, (low + r) / 2) - Circular(planet, low);
    }

    /// <summary>From a low orbit of one world back into the air of another, waiting for the right day. NaN if no way is known.</summary>
    internal static double HomeFrom(CelestialBody target, CelestialBody home)
    {
        if (target == home) return 0;
        double low = LowOrbitRadius(target), into = home.Atmosphere is null ? StopFrom(home, 0) : 0;
        if (target.Parent == home)
        {
            double r = target.Orbit!.Value.SemiMajorAxis; return into + Hyperbolic(target, low, Circular(home, r) - Speed(home.GravitationalParameter, r, (r + home.Radius) / 2));
        }
        if (target.Centre != home.Centre && !target.IsCentre)
        {
            // From another sun: out of its reach first, and all but nothing after that.
            var world = target; while (world.Parent != target.Centre) world = world.Parent!; double from = world.Orbit!.Value.SemiMajorAxis, away = Math.Sqrt(2) * Circular(target.Centre, from) - Circular(target.Centre, from);
            return into + (target == world ? Hyperbolic(target, low, away) : Arriving(target, away));
        }
        var planet = target.Parent == home.Parent ? target : target.Parent; if (planet is null || planet.Parent != home.Parent || home.Parent is not { } centre)
        {
            // From a moon of a moon the way leads round the moon first.
            if (planet is not { Parent.IsCentre: false } || target.Parent != planet) return double.NaN;
            double r = target.Orbit!.Value.SemiMajorAxis; return Hyperbolic(target, low, Circular(planet, r) - Speed(planet.GravitationalParameter, r, (r + LowOrbitRadius(planet)) / 2)) + StopAfterFall(planet, target) + HomeFrom(planet, home);
        }
        double r1 = planet.Orbit!.Value.SemiMajorAxis, r2 = home.Orbit!.Value.SemiMajorAxis, leave = Math.Abs(Speed(centre.GravitationalParameter, r1, (r1 + r2) / 2) - Circular(centre, r1));
        return into + (target == planet ? Hyperbolic(target, low, leave) : Arriving(target, leave));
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
