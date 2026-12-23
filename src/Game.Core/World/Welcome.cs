using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>The way into a system for something that has been falling towards it for ages. Nobody can say in which year it gets there, so the year is chosen,
/// and it is one in which the big world on the way stands where it can catch it and the small one behind stands where that leads.</summary>
/// <remarks>A pure function of its arguments. PRECISION.md §97.</remarks>
public static class Welcome
{
    private const int Years = 120, Days = 240, Seasons = 12, Parts = 180, Likely = 10;

    /// <summary>A way in.</summary>
    /// <param name="Coming">Where the craft wakes, and how it moves, seen from the point the big world goes round.</param>
    /// <param name="Onwards">What it takes from the pass to the small world, m/s, for whoever flies the pass as it is meant to be flown.</param>
    public sealed record WayIn(OrbitalState Coming, double AtSeconds, double PassSeconds, double Onwards);

    /// <param name="way">Direction of travel.</param>
    /// <param name="excess">Speed with which it left home, m/s.</param>
    /// <param name="by">The world that can catch it.</param>
    /// <param name="to">The one worth going to afterwards, round the same centre.</param>
    /// <param name="distance">How far from the middle it wakes, m.</param>
    /// <param name="beside">How far on the wrong side of the big world it would pass if nobody did anything, m.</param>
    /// <param name="after">It wakes later than this, because somebody is there already.</param>
    /// <returns>Null when there is no such way at this speed.</returns>
    public static WayIn? Find(StarSystem system, in Vec3d way, double excess, string by, string to, double distance, double beside, double after = 0)
    {
        ArgumentNullException.ThrowIfNull(system); var big = system[by]; var small = system[to]; if (big.Parent is not { } centre || small.Parent != centre || big.Orbit is not { } orbit) return null;
        double mu = centre.GravitationalParameter, year = orbit.Period, best = double.PositiveInfinity, at = 0; Vec3d from = way.Normalized(); var swing = new Swing(by, null, to); var goal = small.Orbit!.Value;
        // The big world is in the right place at the same time of each of its years. Where the small one is by then is another question, and most of the time the answer is elsewhere.
        var seasons = Enumerable.Range(0, Days).Select(i => (At: year * i / Days, Gap: Season(year * i / Days))).Where(s => double.IsFinite(s.Gap)).OrderBy(s => s.Gap).ThenBy(s => s.At).Take(Seasons).ToArray();
        // The likeliest years are then gone through as the pilot will, with the planner's own push.
        var years = Enumerable.Range(1 + (int)Math.Ceiling(Math.Max(0, after) / year), Years).SelectMany(k => seasons.Select(s => (At: s.At + k * year, Gap: Gap(s.At + k * year)))).Where(s => double.IsFinite(s.Gap)).OrderBy(s => s.Gap).ThenBy(s => s.At).Take(Likely).ToArray();
        foreach (var (t, _) in years) if (Cost(t) is var c && c < best) (best, at) = (c, t);
        if (!double.IsFinite(best)) return null;
        var there = big.ParentRelativeState(at); Vec3d speed = Falling(there.Position), approach = speed - there.Velocity; Vec3d side = Swing.Miss(big, approach, swing.Pass(big, at, approach)!.Value).Normalized();
        // Aimed a little wrong, and far out. Backwards along the path until it is where the craft wakes.
        Vec3d spot = there.Position - side * beside; var path = OrbitalMechanics.FromStateVectors(spot, Falling(spot), mu, at); double early = at, late = at, stride = 86400;
        while (Far(early) < distance) { late = early; early -= stride; stride *= 1.5; if (at - early > 1e10) return null; }
        for (int i = 0; i < 80 && late - early > .01; i++) { double middle = (early + late) / 2; if (Far(middle) < distance) late = middle; else early = middle; }
        return early <= after ? null : new(OrbitalMechanics.ToStateVectors(path, early), early, at, best);

        double Far(double t) => OrbitalMechanics.ToStateVectors(path, t).Position.Length;
        // The velocity at a place of whatever has come from far away along the way: leaving, played backwards.
        Vec3d Falling(in Vec3d place) => Swing.Toward(mu, place, -from, excess) is { } back ? -back : default;
        // The orbit that is left after the pass.
        OrbitalElements? Kept(double t)
        {
            var world = big.ParentRelativeState(t); Vec3d coming = Falling(world.Position); if (coming.Length < 1 || Vec3d.Dot(coming, world.Position) > 0) return null;
            if (swing.Pass(big, t, coming - world.Velocity) is not { } turn) return null;
            var orbit = OrbitalMechanics.FromStateVectors(world.Position, world.Velocity + turn.Leaves, mu, t); return orbit.IsHyperbolic || orbit.PeriapsisRadius < .3 * goal.SemiMajorAxis ? null : orbit;
        }
        // How near that comes to the way of the small world, wherever on it that one is.
        double Season(double t) => Kept(t) is { } kept ? Swing.Miss(OrbitalMechanics.ToStateVectors(kept, t), mu, goal) : double.PositiveInfinity;
        // And how near to the small world itself.
        double Gap(double t)
        {
            if (Kept(t) is not { } kept) return double.PositiveInfinity; double least = double.PositiveInfinity;
            for (int k = 0; k < Parts; k++)
            {
                double when = t + kept.Period * k / Parts; var s = OrbitalMechanics.ToStateVectors(kept, when); var world = small.ParentRelativeState(when);
                least = Math.Min(least, .15 * goal.MeanMotion * (s.Position - world.Position).Length + .5 * Math.Max(0, (s.Velocity - world.Velocity).Length - Swing.Gentle));
            }
            return least;
        }
        double Cost(double t)
        {
            var kept = Kept(t)!.Value; var clock = new SimClock(.02, 0); clock.Advance(TransferPlanner.Tick(clock, t + .02 * kept.Period)); double now = clock.CurrentSeconds, least = double.PositiveInfinity;
            double left = TrajectoryPlan.Closest(centre, kept, s => small.ParentRelativeState(s), now, now + kept.Period).TimeSeconds - now;
            foreach (double share in (double[])[0, .25, .5])
            {
                if (TransferPlanner.Correct(centre, kept, clock, small, now + 600 + share * left, TransferPlanner.PassingAltitude(small)) is not { ArrivalSeconds: { } meets } push) continue;
                var after = TransferPlanner.After(centre, kept, push.Node, clock); double speed = (OrbitalMechanics.ToStateVectors(after, meets).Velocity - small.ParentRelativeState(meets).Velocity).Length;
                least = Math.Min(least, push.DeltaV + .5 * Math.Max(0, speed - Swing.Gentle));
            }
            return least;
        }
    }
}
