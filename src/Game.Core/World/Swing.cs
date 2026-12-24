using System;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.World;

/// <summary>Another star to leave for.</summary>
/// <param name="Name">What it is called on the map.</param>
/// <param name="Way">Direction it lies in, seen from here.</param>
/// <param name="LightYears">How far that is.</param>
/// <param name="Least">Slowest speed left over, m/s, that still counts as leaving.</param>
/// <param name="Most">Fastest that whatever is sent survives at the other end, m/s.</param>
/// <param name="Within">How far off the direction may be, radians.</param>
/// <param name="By">Something heavy that comes by and can throw a craft that way, or null.</param>
public sealed record FarStar(string Name, Vec3d Way, double LightYears, double Least = 2000, double Most = 5000, double Within = Math.PI / 180, string? By = null)
{
    /// <summary>Speed to leave with where one is free to choose, m/s.</summary>
    public double Wanted => Math.Min(Most, Least + 1000);
}

/// <summary>What a path leads to in the end, seen from the star or the pair in the middle.</summary>
/// <param name="Excess">Speed left over far out, m/s; 0 for a path that stays.</param>
/// <param name="Out">Where it goes off to; the direction of its far end for a path that stays.</param>
/// <param name="Off">Angle between that and the way to the star, radians; NaN when no star is meant.</param>
public readonly record struct WayOut(OrbitalElements Orbit, double Excess, Vec3d Out, double Off)
{
    /// <summary>Whether it leaves for the star it is meant to leave for.</summary>
    public bool Suits(FarStar star) => Excess >= star.Least && Excess <= star.Most && Off <= star.Within;
}

/// <summary>How a world is passed, and what its pull makes of the path.</summary>
/// <param name="Lowest">The lowest point of the pass, from the middle of that world.</param>
/// <param name="Speed">Speed there, m/s against that world.</param>
/// <param name="Leaves">Velocity with which it lets go, against that world.</param>
public readonly record struct Turning(Vec3d Lowest, double Speed, Vec3d Leaves);

/// <summary>A pass that is meant for something: to be thrown out towards another star, or to be slowed down enough to be kept.</summary>
/// <remarks>The two are the same piece of flying. A craft leaves a world as fast as it came, against that world, but in another direction,
/// and the world itself is moving. How high and on which side it is passed settles the direction, and that settles everything else.
/// PRECISION.md §98.</remarks>
/// <param name="By">The world to pass.</param>
/// <param name="Star">Where to be thrown. Null for a craft that wants to stay.</param>
/// <param name="Then">For one that stays: the world to go to afterwards, round the same centre.</param>
public sealed record Swing(string By, FarStar? Star, string? Then = null)
{
    /// <summary>Speed at which to reach a world afterwards, m/s: slower is no better, faster is paid for.</summary>
    internal const double Gentle = 3000;

    /// <summary>Added to the way to the star while steering, for what the pull of others does to the path near the world passed.</summary>
    internal Vec3d Nudge { get; init; }
    /// <summary>Added to the lowest point, m, for the same reason.</summary>
    internal double Lift { get; init; }
    /// <summary>Only passes that leave with a speed well inside what is allowed. For choosing a date, where the cheapest would otherwise only just do.</summary>
    internal bool Roomy { get; init; }
    /// <summary>For one that comes down there: the lowest point, from the middle, over ground where it is late morning. Anything else lands wherever the way in happens to lead,
    /// and nobody at the other end switches a lamp on.</summary>
    internal double? ByDay { get; init; }

    /// <summary>Lowest that is worth the risk, from the middle of that world.</summary>
    public static double Floor(CelestialBody by)
    {
        ArgumentNullException.ThrowIfNull(by); double air = by.AtmosphereTopRadius - by.Radius;
        return Math.Max(Math.Max(TransferEstimates.LowOrbitRadius(by), by.Radius + 4 * air), Math.Min(250_000, .03 * by.SoiRadius));
    }

    /// <summary>Lowest that is still let pass on the way there, where a push could put it right.</summary>
    internal static double Bearable(CelestialBody by) { double floor = Floor(by); return floor - .15 * (floor - by.Radius); }

    /// <summary>The pass that does it, for a craft that comes in like this.</summary>
    /// <param name="time">When it passes, clock seconds.</param>
    /// <param name="approach">Velocity against that world before its pull has added any.</param>
    /// <returns>Null when no pass at this speed and on this day does.</returns>
    internal Turning? Pass(CelestialBody by, double time, in Vec3d approach) => ByDay is { } down ? Morning(by, time, approach, down + Lift) : Star is not { } star ? Hold(by, time, approach, Lift) : Throw(star, by, time, approach, .3) ?? (Roomy ? null : Throw(star, by, time, approach, .03));

    private Turning? Throw(FarStar star, CelestialBody by, double time, in Vec3d approach, double room)
    {
        // As fast as it came, so of all the speeds with which it could leave the star only the one that fits is left.
        var at = by.ParentRelativeState(time); double mu = by.Parent!.GravitationalParameter, u = approach.Length; Vec3d way = (star.Way + Nudge).Normalized(), coming = approach; const int parts = 24;
        double Off(double left) => ((Toward(mu, at.Position, way, left) ?? new(1e9, 0, 0)) - at.Velocity).Length - u;
        double slow = star.Least + room * (star.Most - star.Least), step = (1 - 2 * room) * (star.Most - star.Least) / parts, before = Off(slow); Turning? best = null;
        for (int i = 1; i <= parts; i++)
        {
            double low = slow + (i - 1) * step, high = slow + i * step, after = Off(high); bool between = before < 0 != after < 0; double start = before; before = after; if (!between) continue;
            for (int k = 0; k < 50 && high - low > 1e-6; k++) { double middle = (low + high) / 2; if (Off(middle) < 0 == start < 0) low = middle; else high = middle; }
            if (Toward(mu, at.Position, way, low) is { } leaves && Bend(by, coming, leaves - at.Velocity) is { } turn && (best is null || turn.Lowest.Length > best.Value.Lowest.Length)) best = turn;
        }
        return best;
    }

    /// <summary>Taken into an orbit about the middle that leads on to the next world as gently as may be.</summary>
    private Turning? Hold(CelestialBody by, double time, in Vec3d approach, double lift)
    {
        var at = by.ParentRelativeState(time); double u = approach.Length, mu = by.GravitationalParameter, floor = Floor(by) + lift, about = by.Parent!.GravitationalParameter; Vec3d on = approach / u, side = Vec3d.Cross(on, at.Velocity); if (side.Length < 1e-6) return null;
        side = side.Normalized(); Vec3d other = Vec3d.Cross(side, on); CelestialBody? next = null; foreach (var world in by.Parent.Children) if (world.Name == Then) next = world; if (next?.Orbit is not { } goal) return null;
        Vec3d Leaves(double angle, double low) { double turn = 2 * Math.Asin(1 / (1 + low * u * u / mu)); return (on * Math.Cos(turn) - (side * Math.Cos(angle) + other * Math.Sin(angle)) * Math.Sin(turn)) * u; }
        double Price(double angle, double low) => low < floor || low > 4 * floor ? double.PositiveInfinity : Miss(new(at.Position, at.Velocity + Leaves(angle, low)), about, goal);
        const int angles = 36; double best = double.PositiveInfinity, way = 0, height = floor;
        foreach (double share in (ReadOnlySpan<double>)[1, 1.15, 1.4, 2, 3]) for (int i = 0; i < angles; i++) { double angle = 2 * Math.PI * i / angles, c = Price(angle, share * floor); if (c < best) (best, way, height) = (c, angle, share * floor); }
        if (!double.IsFinite(best)) return null;
        for (double step = 1; step > 1e-3;)
        {
            var (a, h, last) = (way, height, best); double x = step * .17, y = step * .15 * floor;
            foreach (var (p, q) in (ReadOnlySpan<(double, double)>)[(a + x, h), (a - x, h), (a, h + y), (a, Math.Max(floor, h - y))]) if (Price(p, q) is var c && c < best) (best, way, height) = (c, p, q);
            if (best == last) step /= 2;
        }
        return Bend(by, approach, Leaves(way, height), lift);
    }

    /// <summary>Round the side on which the sun, or the pair in the middle, stands as near as can be to 55 degrees high.</summary>
    private static Turning? Morning(CelestialBody by, double time, in Vec3d approach, double low)
    {
        double u = approach.Length, back = 1 / (1 + low * u * u / by.GravitationalParameter), high = Math.Sin(55 * Math.PI / 180), best = double.PositiveInfinity; Vec3d on = approach / u, sun = by.ParentRelativeState(time).Position.Normalized() * -1, side = Vec3d.Cross(on, Vec3d.UnitY), found = default;
        if (side.Length < 1e-6) return null; side = side.Normalized(); Vec3d other = Vec3d.Cross(side, on);
        for (int i = 0; i < 180; i++)
        {
            double a = i * Math.PI / 90; Vec3d across = side * Math.Cos(a) + other * Math.Sin(a), over = on * back + across * Math.Sqrt(1 - back * back), east = Vec3d.Cross(by.Rotation?.SpinAxis ?? Vec3d.UnitY, over);
            double off = Math.Abs(Vec3d.Dot(over, sun) - high) + .1 * Math.Abs(over.Y) + (Vec3d.Dot(east, sun) < 0 ? .1 : 0); if (off < best) (best, found) = (off, over);
        }
        // It leaves again as fast as it came, bent towards the world it passed.
        return new(found * low, Math.Sqrt(u * u + 2 * by.GravitationalParameter / low), on * u - found * (2 * u * back));
    }

    /// <summary>How far a closed orbit stays from the way of a world, and how hard it would meet it, both in m/s: a small push half a turn earlier moves the meeting a long way.
    /// Where on its way that world is does not count.</summary>
    internal static double Miss(in OrbitalState from, double mu, in OrbitalElements goal)
    {
        double r = from.Position.Length, energy = from.Velocity.LengthSquared / 2 - mu / r; if (energy >= -.02 * mu / goal.SemiMajorAxis) return double.PositiveInfinity;
        Vec3d spin = Vec3d.Cross(from.Position, from.Velocity), axis = spin.Normalized(), lean = Vec3d.Cross(from.Velocity, spin) / mu - from.Position / r; double p = spin.LengthSquared / mu, e = lean.Length; if (p / (1 + e) < .3 * goal.SemiMajorAxis) return double.PositiveInfinity;
        // Two planes meet in a line, and only there can the two orbits.
        Vec3d up = TransferPlanner.Normal(goal, goal.EpochSeconds), line = Vec3d.Cross(up, axis); line = line.Length < .01 ? lean.Normalized() : line.Normalized(); double least = double.PositiveInfinity;
        foreach (double sign in (ReadOnlySpan<double>)[1, -1])
        {
            Vec3d place = line * sign; double there = p / (1 + Vec3d.Dot(lean, place)); Vec3d speed = Vec3d.Cross(axis, lean + place) * Math.Sqrt(mu / p), own = Vec3d.Cross(up, place) * (goal.MeanMotion * goal.SemiMajorAxis);
            least = Math.Min(least, .15 * goal.MeanMotion * Math.Abs(there - goal.SemiMajorAxis) + .5 * Math.Max(0, (speed - own).Length - Gentle));
        }
        return least;
    }

    /// <summary>The pass that turns one velocity into another of the same size, or null when it would have to be too low.</summary>
    private static Turning? Bend(CelestialBody by, in Vec3d comes, in Vec3d leaves, double lift = 0)
    {
        double u = comes.Length, mu = by.GravitationalParameter, half = Math.Sin(Math.Acos(Math.Clamp(Vec3d.Dot(comes, leaves) / (u * leaves.Length), -1, 1)) / 2); if (half < 1e-6) return null;
        double low = mu / (u * u) * (1 / half - 1); if (low < (Floor(by) + lift) * (1 - 1e-9) || low > .45 * by.SoiRadius) return null;
        return new((comes - leaves).Normalized() * low, Math.Sqrt(u * u + 2 * mu / low), leaves);
    }

    /// <summary>Whether a pass does what it is meant for, and not only just.</summary>
    internal bool Good(CelestialBody by, in OrbitalElements near, in WayOut after)
    {
        if (near.PeriapsisRadius < Bearable(by)) return false;
        if (Star is not { } star) return after.Excess <= 0 && !Astray(by, near, after);
        double room = .02 * (star.Most - star.Least); return after.Off < .3 * star.Within && after.Excess > star.Least + room && after.Excess < star.Most - room;
    }

    /// <summary>How much worse than the best pass one may be, counted as <see cref="Miss(in OrbitalState, double, in OrbitalElements)"/> does, before it is worth steering for that one.
    /// It comes to something like 500 m/s with the engine afterwards.</summary>
    private const double Slack = 1200;
    /// <summary>For a craft that wants to be kept: it is, but from there the world it is going to is dear to reach.</summary>
    internal bool Astray(CelestialBody by, in OrbitalElements near, in WayOut after)
    {
        if (Star is not null || after.Excess > 0 || by.Parent is not { } middle) return false; OrbitalElements? goal = null; foreach (var world in middle.Children) if (world.Name == Then) goal = world.Orbit; if (goal is not { } there) return false;
        double low = near.EpochSeconds - near.MeanAnomalyAtEpoch / near.MeanMotion, mu = middle.GravitationalParameter; var at = by.ParentRelativeState(low); if (Hold(by, low, Coming(near).Approach, 0) is not { } best) return false;
        return Miss(OrbitalMechanics.ToStateVectors(after.Orbit, after.Orbit.EpochSeconds), mu, there) > Miss(new(at.Position, at.Velocity + best.Leaves), mu, there) + Slack;
    }

    /// <summary>The same, steered by what the last try came to; null once there is nothing left to learn.</summary>
    internal Swing? Learn(CelestialBody by, in OrbitalElements near, in WayOut after)
    {
        if (Star is { } star) { Vec3d lacks = star.Way.Normalized() - after.Out; return lacks.Length < 2e-4 ? null : this with { Nudge = Nudge + lacks }; }
        if (ByDay is { } down) { double error = down - near.PeriapsisRadius; return Math.Abs(error) < 500 ? null : this with { Lift = Lift + error }; }
        double off = Floor(by) - near.PeriapsisRadius; return off < 2000 ? null : this with { Lift = Lift + off };
    }

    /// <summary>Where to steer for, from the middle of the world, so that its pull bends the path down to a lowest point.</summary>
    internal static Vec3d Miss(CelestialBody by, in Vec3d approach, in Turning turn)
    {
        double u = approach.Length, low = turn.Lowest.Length; Vec3d on = approach / u, side = turn.Lowest - on * Vec3d.Dot(turn.Lowest, on);
        return side.Normalized() * (low * Math.Sqrt(1 + 2 * by.GravitationalParameter / (low * u * u)));
    }

    /// <summary>The velocity at a place that leaves for good in a direction with a speed left over; null right behind the middle, from where nothing does.</summary>
    internal static Vec3d? Toward(double mu, in Vec3d from, in Vec3d way, double excess)
    {
        double r = from.Length; Vec3d up = from / r; double along = 1 + Vec3d.Dot(up, way); if (along < 1e-6) return null;
        double d = Math.Sqrt(mu / (along * r) + excess * excess / 4); return way * (d + excess / 2) + up * (d - excess / 2);
    }

    /// <summary>What a path about the middle leads to.</summary>
    internal static WayOut Beyond(in OrbitalElements orbit, FarStar? star)
    {
        double time = orbit.EpochSeconds, mu = orbit.GravitationalParameter; var s = OrbitalMechanics.ToStateVectors(orbit, time); Vec3d spin = Vec3d.Cross(s.Position, s.Velocity), axis = spin.Normalized();
        Vec3d lean = Vec3d.Cross(s.Velocity, spin) / mu - s.Position.Normalized(); double e = Math.Max(orbit.Eccentricity, 1e-12); Vec3d low = lean.Normalized();
        Vec3d out_ = orbit.IsHyperbolic ? low * (-1 / e) + Vec3d.Cross(axis, low) * Math.Sqrt(1 - 1 / (e * e)) : -low;
        return new(orbit, orbit.IsHyperbolic ? Math.Sqrt(-mu / orbit.SemiMajorAxis) : 0, out_, star is null ? double.NaN : Math.Acos(Math.Clamp(Vec3d.Dot(out_, star.Way.Normalized()), -1, 1)));
    }

    /// <summary>How a craft comes in, before the pull of a world has bent its path: its velocity, and how far beside the middle it would go by.</summary>
    internal static (Vec3d Approach, Vec3d Miss) Coming(in OrbitalElements orbit)
    {
        double mu = orbit.GravitationalParameter, e = orbit.Eccentricity, u = Math.Sqrt(-mu / orbit.SemiMajorAxis); var s = OrbitalMechanics.ToStateVectors(orbit, orbit.EpochSeconds - orbit.MeanAnomalyAtEpoch / orbit.MeanMotion);
        Vec3d low = s.Position.Normalized(), on = low / e + s.Velocity.Normalized() * Math.Sqrt(1 - 1 / (e * e)); return (on * u, Vec3d.Cross(on, Vec3d.Cross(s.Position, s.Velocity)) / u);
    }

    /// <summary>A pass as it really is, from the orbit round the world passed.</summary>
    internal static Turning Of(in OrbitalElements orbit)
    {
        double low = orbit.PeriapsisRadius, mu = orbit.GravitationalParameter, time = orbit.EpochSeconds - orbit.MeanAnomalyAtEpoch / orbit.MeanMotion; var s = OrbitalMechanics.ToStateVectors(orbit, time); var gone = Beyond(orbit, null);
        return new(s.Position.Normalized() * low, s.Velocity.Length, gone.Out * gone.Excess);
    }
}
