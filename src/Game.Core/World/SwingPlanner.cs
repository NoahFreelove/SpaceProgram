using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>A trip that hangs on one pass, for the map to draw: where to pass, and what comes of it.</summary>
/// <param name="By">The world to pass, or null for a craft that leaves on its own engine.</param>
/// <param name="Star">Where to be thrown, or null for a craft that wants to be kept.</param>
/// <param name="Wanted">The pass that does it.</param>
/// <param name="Now">The pass as the present path has it, if it leads there at all.</param>
/// <param name="Leads">What the present path leads to in the end.</param>
public sealed record SwingView(string? By, FarStar? Star, Turning? Wanted, Turning? Now, WayOut? Leads)
{
    /// <summary>Lowest that is safe, from the middle of the world passed; 0 where nothing is passed.</summary>
    public double Lowest { get; init; }
    /// <summary>The present path goes through the ground or the air of the world it passes, or only just clears them.</summary>
    public bool TooLow => Now is { } pass && pass.Lowest.Length < Lowest;
    /// <summary>The present path is kept, but the way on from there is a dear one.</summary>
    public bool Astray { get; init; }
    /// <summary>Whether the present path does what it is meant to.</summary>
    public bool Done => !TooLow && !Astray && Leads is { } way && (Star is { } star ? way.Suits(star) : way.Excess <= 0);
}

/// <summary>The part of <see cref="TripPlanner"/> for trips that end with a star instead of a world, and for passes that are meant for something.</summary>
/// <remarks>Pure functions of a <see cref="TripStart"/>, like all of it: the same start gives the same answer, bit for bit, on every run and after loading.</remarks>
public static class SwingPlanner
{
    /// <summary>With less time than this to the lowest point, steering is over, seconds.</summary>
    private const double Late = 600;

    /// <summary>The world that can slow down a craft that comes in from outside, so that the middle keeps it and it gets to another one in peace.</summary>
    /// <returns>Null when nothing can, or nothing has to.</returns>
    internal static CelestialBody? Catcher(TripStart start, CelestialBody target)
    {
        if (target.Parent is not { IsCentre: true } centre || start.Orbit is not { IsHyperbolic: true } orbit) return null; double now = start.Clock.CurrentSeconds, mu = centre.GravitationalParameter;
        if (start.Here != centre) return start.Here != target && start.Here.Parent == centre && !start.Here.IsOfPair && Holds(start.Here, now, Swing.Coming(orbit).Approach) ? start.Here : null;
        CelestialBody? best = null; double heaviest = 0;
        foreach (var by in centre.Children)
        {
            if (by == target || by.IsCentre || by.IsOfPair || by.GravitationalParameter <= heaviest || Passage.IsPassing(by)) continue;
            var near = TrajectoryPlan.Closest(centre, orbit, t => by.ParentRelativeState(t), now, now + TransferPlanner.TimeAhead(orbit, by.Orbit!.Value, now));
            if (near.TimeSeconds < now + 21600 || near.Distance > .1 * by.Orbit!.Value.SemiMajorAxis || !Holds(by, near.TimeSeconds, OrbitalMechanics.ToStateVectors(orbit, near.TimeSeconds).Velocity - by.ParentRelativeState(near.TimeSeconds).Velocity)) continue;
            best = by; heaviest = by.GravitationalParameter;
        }
        return best;
        bool Holds(CelestialBody by, double time, in Vec3d approach) => !Stays(by, time, approach) && new Swing(by.Name, null, target.Name).Pass(by, time, approach) is not null;
        bool Stays(CelestialBody by, double time, in Vec3d speed) { var world = by.ParentRelativeState(time); return (world.Velocity + speed).LengthSquared < 2 * mu / world.Position.Length; }
    }

    /// <summary>To a world by way of another that takes the speed off.</summary>
    internal static TripPlan ByWayOf(TripStart start, CelestialBody by, CelestialBody target, TripArrival arrival, TripPlan trip, IProgress<double>? progress, CancellationToken cancel)
    {
        var past = TripPlanner.Plan(start with { Swing = new(by.Name, null, target.Name) }, by.Name, TripArrival.Swing, progress, cancel);
        return past with { To = target.Name, Arrival = arrival, Air = trip.Air, LandingDeltaV = trip.LandingDeltaV, Options = [.. past.Options.Select(o => o with { HomeDeltaV = double.NaN })], Route = [new(TripHopKind.ToMoon, start.Here.Name, by.Name), new(TripHopKind.ToMoon, by.Parent!.Name, target.Name)] };
    }

    /// <summary>A trip to another star: past something that throws a craft there, or straight.</summary>
    internal static TripPlan Away(TripStart start, FarStar star, IProgress<double>? progress, CancellationToken cancel)
    {
        var here = start.Here; var sun = here.Centre; double now = start.Clock.CurrentSeconds; var by = start.System.Bodies.FirstOrDefault(b => b.Name == star.By && b.Parent == sun && Passage.IsPassing(b));
        var trip = new TripPlan { From = here.Name, To = star.Name, Step = TripStep.Coast, Arrival = TripArrival.Swing, Swing = new(by?.Name, star, null, null, null) };
        if (here.IsCentre) return Underway(start, trip, star, by, progress, cancel);
        // On the way out of a world's reach, what comes after it already tells most of the story.
        if (here != by && start.Orbit is { } leaving && (leaving.IsHyperbolic || leaving.ApoapsisRadius > here.SoiRadius) && Follow(start) is { } on && on.Seconds > now && here.Parent == sun && Swing.Beyond(on.Orbit, star) is var way && way.Suits(star))
            return trip with { Step = TripStep.Coast, NextSeconds = on.Seconds, Swing = trip.Swing! with { By = null, Leads = way }, Options = [new(now, on.Seconds - now, 0, 0, double.NaN)] };
        if (by is null) return Straight(start, star, cancel) is { } alone ? trip with { Step = alone.Grounded ? TripStep.Launch : TripStep.Leave, AscentDeltaV = alone.Grounded ? TransferEstimates.Ascent(here) : 0, Options = [alone.Way] }
            : trip with { Step = TripStep.Leave, Problem = $"No way out to {star.Name} was found from here." };
        var past = TripPlanner.Plan(start with { Beyond = null, Swing = new(by.Name, star) }, by.Name, TripArrival.Pass, progress, cancel);
        past = past with { To = star.Name, Arrival = TripArrival.Swing, Swing = past.Swing ?? trip.Swing, Options = [.. past.Options.Select(o => o with { Past = by.Name })] };
        if (here == by || past.Step is not (TripStep.Leave or TripStep.Launch) || Straight(start, star, cancel) is not { } road) return past;
        return past with { Problem = null, Options = [.. past.Options.Append(road.Way).OrderBy(o => o.DepartureSeconds)] };
    }

    /// <summary>Round the sun already: thrown, on the way to being thrown, or neither.</summary>
    private static TripPlan Underway(TripStart start, TripPlan trip, FarStar star, CelestialBody? by, IProgress<double>? progress, CancellationToken cancel)
    {
        var here = start.Here; var orbit = start.Orbit!.Value; double now = start.Clock.CurrentSeconds; var way = Swing.Beyond(orbit, star); trip = trip with { Swing = trip.Swing! with { Leads = way } };
        TripPlan? past = null; bool clear = Follow(start) is null;
        if (by is not null && !(way.Suits(star) && clear))
        {
            past = TripPlanner.Plan(start with { Beyond = null, Swing = new(by.Name, star) }, by.Name, TripArrival.Pass, progress, cancel);
            past = past with { To = star.Name, Arrival = TripArrival.Swing, Swing = past.Swing is { } seen ? seen with { Leads = seen.Leads ?? way } : trip.Swing };
            if (past.Problem is null && past.Step == TripStep.Coast) return past;
        }
        if (way.Suits(star) && clear) return trip with { Step = TripStep.Arrived, Swing = trip.Swing! with { By = null }, Options = [new(now, 0, 0, 0, double.NaN)] };
        var push = Push(here, orbit, start.Clock, star); double shove = push?.DeltaV ?? double.PositiveInfinity;
        if (past is { Problem: null, Burn: { } steer } && steer.DeltaV <= shove) return past;
        return push is null ? past ?? trip with { Step = TripStep.Correct, Problem = $"No push from here leads to {star.Name}." }
            : trip with { Step = TripStep.Correct, Burn = push, Swing = trip.Swing! with { By = null }, Options = [new(now, push.AtSeconds - now, push.DeltaV, 0, double.NaN)] };
    }

    /// <summary>What takes over next, and when.</summary>
    private static (OrbitalElements Orbit, double Seconds)? Follow(TripStart start) =>
        start.Orbit is { } orbit && TransferPlanner.Handover(start.Here, orbit, start.Clock, start.Clock.TickCount) is { } next ? (next.Orbit, start.Clock.ToSeconds(new(next.Tick))) : null;

    /// <summary>The cheapest push, on the present way round the sun, that leaves for a star.</summary>
    private static PlannedBurn? Push(CelestialBody sun, in OrbitalElements orbit, SimClock clock, FarStar star)
    {
        double now = clock.CurrentSeconds, first = now + 600, span = orbit.IsHyperbolic ? 4e5 : Math.Min(orbit.Period, 4e7), best = double.PositiveInfinity, at = first; var path = orbit; Vec3d push = default;
        double Cost(double t, out Vec3d kick)
        {
            var s = OrbitalMechanics.ToStateVectors(path, t); kick = default; if (s.Position.Length < 2 * sun.Radius) return double.PositiveInfinity; double least = double.PositiveInfinity;
            for (int i = 0; i <= 8; i++) if (Swing.Toward(sun.GravitationalParameter, s.Position, star.Way.Normalized(), star.Least + (star.Most - star.Least) * (.05 + .1125 * i)) is { } v && (v - s.Velocity) is var k && k.Length < least) { least = k.Length; kick = k; }
            return least * (1 + .1 * (t - first) / 4e7);
        }
        const int parts = 240; for (int i = 0; i <= parts; i++) { double t = first + span * i / parts, c = Cost(t, out _); if (c < best) (best, at) = (c, t); }
        for (double step = span / parts; step > 60; step /= 2) foreach (double t in (double[])[at - step, at + step]) if (t >= first && Cost(t, out _) is var c && c < best) (best, at) = (c, t);
        long tick = TransferPlanner.Tick(clock, at); if (!double.IsFinite(best) || tick <= clock.TickCount) return null; Cost(clock.ToSeconds(new(tick)), out push);
        return TransferPlanner.Burn(TransferPlanner.Node(orbit, clock, tick, push), $"Leave for {star.Name}", clock, null);
    }

    /// <summary>Leaving on one's own engine, on the best day within a year.</summary>
    private static (TripOption Way, bool Grounded)? Straight(TripStart start, FarStar star, CancellationToken cancel)
    {
        var here = start.Here; if (here.Parent is not { } sun || sun != here.Centre || here.Orbit is not { } home || Passage.IsPassing(here)) return null;
        bool grounded = !start.Steady; var orbit = grounded ? TripPlanner.LowOrbit(here, start.Clock.CurrentSeconds) : start.Orbit!.Value; if (orbit.Eccentricity > .3) return null;
        double now = start.Clock.CurrentSeconds, first = now + orbit.Period / 2 + 60, best = double.PositiveInfinity, at = first; Vec3d up = TransferPlanner.Normal(orbit, now), way = star.Way.Normalized();
        Vec3d? Lacks(double t) { var s = here.ParentRelativeState(t); return Swing.Toward(sun.GravitationalParameter, s.Position, way, star.Wanted) - s.Velocity; }
        double Cost(double t) => Lacks(t) is { } excess ? TransferPlanner.Leaving(here, orbit.SemiMajorAxis, excess, up) : double.PositiveInfinity;
        const int parts = 240; for (int i = 0; i < parts; i++) { double t = first + home.Period * i / parts, c = Cost(t); if (c < best) (best, at) = (c, t); }
        for (double step = home.Period / parts; step > 300; step /= 2) foreach (double t in (double[])[at - step, at + step]) if (t >= first && Cost(t) is var c && c < best) (best, at) = (c, t);
        if (Lacks(at) is not { } excess) return null; cancel.ThrowIfCancellationRequested();
        if (grounded) return (new(at, 0, best, 0, double.NaN), true);
        return TransferPlanner.EjectFor(here, orbit, start.Clock, star, at, excess) is { } burn ? (new(burn.AtSeconds, 0, burn.DeltaV, 0, double.NaN, null, burn), false) : null;
    }

    /// <summary>Inside the reach of the world to pass: a last touch before the lowest point, and then watching.</summary>
    internal static TripPlan Beside(TripStart start, TripPlan trip, Swing swing)
    {
        var by = start.Here; var orbit = start.Orbit!.Value; var clock = start.Clock; double now = clock.CurrentSeconds, ahead = -orbit.MeanAnomalyAt(now) / orbit.MeanMotion; var as_ = Swing.Of(orbit);
        if (!orbit.IsHyperbolic) return trip with { Step = TripStep.Correct, Problem = $"{Passage.The(by, true)} has caught you instead of throwing you. A push at the lowest point gets you away again." };
        var leads = Follow(start) is { } on ? Swing.Beyond(on.Orbit, swing.Star) : (WayOut?)null; bool good = leads is { } way && swing.Good(by, orbit, way);
        trip = trip with { PassAltitude = as_.Lowest.Length - by.Radius, PassSpeed = as_.Speed, NextSeconds = ahead > 0 ? now + ahead : Follow(start)?.Seconds, Swing = new(by.Name, swing.Star, null, as_, leads) { Lowest = Swing.Bearable(by), Astray = leads is { } kept && swing.Astray(by, orbit, kept) } };
        if (ahead < 0) return trip with { Step = TripStep.Coast, WantedAltitude = trip.PassAltitude!.Value, Options = [new(now, 0, 0, 0, double.NaN)] };
        if (good || ahead < Late) return trip with { Step = TripStep.Coast, WantedAltitude = trip.PassAltitude!.Value, Options = [new(now, ahead, 0, 0, double.NaN)], Swing = trip.Swing! with { Wanted = as_ } };
        long tick = TransferPlanner.Tick(clock, now + Math.Min(300, ahead / 10)); double at = clock.ToSeconds(new(tick)); var s = OrbitalMechanics.ToStateVectors(orbit, at); Vec3d push = default; Turning? wanted = null; OrbitalElements then = orbit; WayOut? after = null;
        for (int round = 0; round < 12; round++)
        {
            then = OrbitalMechanics.FromStateVectors(s.Position, s.Velocity + push, by.GravitationalParameter, at); if (!then.IsHyperbolic) return trip with { Step = TripStep.Coast };
            if (round > 0 && TransferPlanner.Handover(by, then, clock, tick) is { } gone) { after = Swing.Beyond(gone.Orbit, swing.Star); if (swing.Learn(by, then, after.Value) is { } better) swing = better; }
            var (comes, miss) = Swing.Coming(then); if (swing.Pass(by, now + ahead, comes) is not { } turn) break; wanted = turn;
            Vec3d lacks = Swing.Miss(by, comes, turn) - miss; if (lacks.Length < 200) break; push += lacks / Math.Max(60, now + ahead - at);
        }
        if (wanted is null) return trip with { Step = TripStep.Correct, Problem = swing.Star is { } star ? $"At this speed {Passage.The(by)} cannot throw you to {star.Name}, however you pass it. Fly on, and see what a push costs afterwards." : $"You are too fast for {by.Name} to slow you down enough." };
        return trip with { Step = TripStep.Correct, WantedAltitude = wanted.Value.Lowest.Length - by.Radius, Burn = TransferPlanner.Burn(TransferPlanner.Node(orbit, clock, tick, push), $"Pass {Passage.The(by)}", clock, now + ahead),
            Options = [new(now, ahead, push.Length, 0, double.NaN)], Swing = trip.Swing! with { Wanted = Swing.Of(then) } };
    }

    /// <summary>How a path from the sun's side passes a world, and what comes after.</summary>
    internal static (Turning Pass, WayOut? After) See(CelestialBody by, in OrbitalElements near, SimClock clock, long tick, FarStar? star) =>
        (Swing.Of(near), TransferPlanner.Handover(by, near, clock, tick) is { } gone && gone.Body == by.Parent ? Swing.Beyond(gone.Orbit, star) : null);
}
