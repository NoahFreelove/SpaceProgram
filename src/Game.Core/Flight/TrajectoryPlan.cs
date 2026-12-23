using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>One conic of the road ahead.</summary>
/// <param name="AfterNode">Index of the planned burn this follows, or -1 for the orbit being flown now.</param>
public sealed record PlannedLeg(TrajectoryPredictor.Leg Leg, int AfterNode)
{
    public CelestialBody Body => Leg.Body;
    public long StartTick => Leg.StartTick.Ticks;
    /// <summary>Null when the leg never ends.</summary>
    public long? EndTick => Leg.TransitionTick?.Ticks;
}

/// <summary>Nearest pass between two objects around the same body.</summary>
/// <param name="Self">Parent-relative position of the craft at that moment.</param>
public sealed record ClosestApproach(CelestialBody Body, double TimeSeconds, double Distance, double RelativeSpeed, Vec3d Self, Vec3d Other);

/// <summary>The current trajectory and everything the maneuver plan turns it into.</summary>
/// <remarks>All conics come from <see cref="TrajectoryPredictor"/> and <see cref="ManeuverPlanner"/>, the
/// code that also schedules real sphere-of-influence changes, so the map cannot disagree with the flight.</remarks>
public sealed class TrajectoryPlan
{
    public IReadOnlyList<PlannedLeg> Legs { get; }
    /// <summary>Leg on which each node sits, in node order. Shorter than the plan when a node cannot be reached.</summary>
    public IReadOnlyList<PlannedLeg> NodeLegs { get; }
    private TrajectoryPlan(List<PlannedLeg> legs, List<PlannedLeg> nodeLegs) { Legs = legs; NodeLegs = nodeLegs; }

    /// <summary>How many conics to look ahead: enough to leave every world on the way out, meet another one, and see how high that one is passed.</summary>
    internal static int LegsFrom(CelestialBody body) { int legs = 2; for (var b = body.Parent; b is not null; b = b.Parent) legs++; return Math.Max(4, legs); }

    public static TrajectoryPlan Predict(StarSystem system, CelestialBody parent, in OrbitalElements orbit, SimClock clock, IReadOnlyList<PlannedManeuver> nodes)
    {
        var legs = new List<PlannedLeg>(); var nodeLegs = new List<PlannedLeg>();
        var group = TrajectoryPredictor.Predict(parent, orbit, clock, clock.Now, LegsFrom(parent)); legs.AddRange(group.Select(l => new PlannedLeg(l, -1)));
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i]; var start = new SimTime(node.Tick);
            try
            {
                if (node.Burn is { } burn && system.Bodies.FirstOrDefault(b => b.Name == burn.Body) is { } body)
                {
                    // Partly flown: the goal stays where it was planned while the current orbit moves towards it.
                    double t = clock.ToSeconds(start); var before = OrbitalMechanics.FromStateVectors(burn.Position, burn.Velocity - burn.Initial, body.GravitationalParameter, t);
                    nodeLegs.Add(legs.LastOrDefault(l => l.AfterNode == i - 1 && l.Body == body && l.StartTick <= node.Tick) ?? new(new(body, before, clock.Now, null, TrajectoryTransition.None, null), i - 1));
                    group = TrajectoryPredictor.Predict(body, OrbitalMechanics.FromStateVectors(burn.Position, burn.Velocity, body.GravitationalParameter, t), clock, start, LegsFrom(body));
                }
                else
                {
                    if (LegAt(group, node.Tick) is not { } on) break;
                    nodeLegs.Add(legs.Last(l => l.Leg == on)); group = ManeuverPlanner.PredictAfterManeuver(on.Body, on.Elements, new(start, node.DeltaVPnr), clock, LegsFrom(on.Body));
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { break; } // momentarily parabolic or straight down
            legs.AddRange(group.Select(l => new PlannedLeg(l, i)));
        }
        return new(legs, nodeLegs);
    }

    /// <summary>The first stretch, all burns done, that goes round a world the craft is not at yet. After a pass the course often comes back to the same world, and how high that is says nothing about the first time.</summary>
    public PlannedLeg? Arrival(string world) => Legs.FirstOrDefault(l => l.Body.Name == world && l != Legs[0] && l.AfterNode == Legs[^1].AfterNode);

    internal static TrajectoryPredictor.Leg? LegAt(IReadOnlyList<TrajectoryPredictor.Leg> legs, long tick) =>
        legs.FirstOrDefault(l => l.StartTick.Ticks <= tick && (l.TransitionTick is not { } end || tick < end.Ticks));

    /// <summary>Best pass by a target along the last leg group that shares its parent; null when none does.</summary>
    public ClosestApproach? ApproachTo(Func<double, OrbitalState> target, CelestialBody targetParent, double targetPeriod, SimClock clock)
    {
        for (int i = Legs.Count - 1; i >= 0; i--)
            if (Legs[i].Body == targetParent)
            {
                var leg = Legs[i]; double from = clock.ToSeconds(new(leg.StartTick)), own = leg.Leg.Elements.Period, cycle = double.IsFinite(own) ? Math.Max(own, Math.Min(targetPeriod, own * 4)) : targetPeriod;
                double until = leg.EndTick is { } end ? clock.ToSeconds(new(end)) : from + cycle * 1.5;
                return Closest(targetParent, leg.Leg.Elements, target, from, Math.Max(until, from + 1));
            }
        return null;
    }

    /// <summary>Global minimum separation over a time span: a coarse scan, then golden-section refinement of the best few dips.</summary>
    public static ClosestApproach Closest(CelestialBody body, OrbitalElements orbit, Func<double, OrbitalState> target, double from, double until)
    {
        double period = orbit.Period; int samples = double.IsFinite(period) ? (int)Math.Clamp((until - from) / period * 90, 180, 1500) : 360; double step = (until - from) / samples;
        double Distance(double t) => (OrbitalMechanics.ToStateVectors(orbit, t).Position - target(t).Position).Length;
        var d = new double[samples + 1]; for (int i = 0; i <= samples; i++) d[i] = Distance(from + step * i);
        double best = double.PositiveInfinity, at = from;
        foreach (int i in Enumerable.Range(0, samples + 1).Where(i => (i == 0 || d[i] <= d[i - 1]) && (i == samples || d[i] <= d[i + 1])).OrderBy(i => d[i]).Take(4))
        {
            double lo = from + step * Math.Max(0, i - 1), hi = from + step * Math.Min(samples, i + 1); const double g = .6180339887498949;
            for (int k = 0; k < 48; k++) { double a = hi - (hi - lo) * g, b = lo + (hi - lo) * g; if (Distance(a) < Distance(b)) hi = b; else lo = a; }
            double t = (lo + hi) / 2, found = Distance(t); if (found < best) { best = found; at = t; }
        }
        var self = OrbitalMechanics.ToStateVectors(orbit, at); var other = target(at);
        return new(body, at, best, (self.Velocity - other.Velocity).Length, self.Position, other.Position);
    }
}
