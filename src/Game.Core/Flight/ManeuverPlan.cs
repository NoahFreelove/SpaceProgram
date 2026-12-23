using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>Execution state of a planned burn, fixed against the orbit it was planned on.</summary>
/// <param name="Body">Body whose sphere of influence the node lies in; the vectors are relative to it, in inertial axes.</param>
/// <param name="Position">Where the node is.</param>
/// <param name="Velocity">Velocity wanted just after the burn.</param>
/// <param name="Initial">Whole burn, m/s.</param>
/// <param name="Remaining">Part of the burn not yet delivered, m/s.</param>
public sealed record ManeuverBurn(string Body, Vec3d Position, Vec3d Velocity, Vec3d Initial, Vec3d Remaining);

/// <summary>A planned burn: when, and how much along prograde/normal/radial (m/s).</summary>
/// <param name="Burn">Set by the session once the plan is fixed against the current orbit; editing a node drops it.</param>
public sealed record PlannedManeuver(long Tick, Vec3d DeltaVPnr, ManeuverBurn? Burn = null);

/// <summary>The player's burn plan for the active craft.</summary>
public sealed class ManeuverPlan
{
    private readonly List<PlannedManeuver> _nodes = [];
    /// <summary>Nodes in time order.</summary>
    public IReadOnlyList<PlannedManeuver> Nodes => _nodes;
    public PlannedManeuver? Next => _nodes.FirstOrDefault();
    /// <summary>Changes on every edit, so predictions know when to recompute.</summary>
    public int Revision { get; private set; }

    public void Set(IEnumerable<PlannedManeuver> nodes) { var ordered = nodes.OrderBy(n => n.Tick).ToArray(); _nodes.Clear(); _nodes.AddRange(ordered); Refit(); }
    public void Add(PlannedManeuver node) => Set(_nodes.Append(node));
    public void Remove(PlannedManeuver node) { if (_nodes.Remove(node)) Refit(); }
    public void Clear() { _nodes.Clear(); Revision++; }
    /// <summary>Swaps in an edited node and returns its index, which changes when it moves past a neighbour.</summary>
    public int Replace(PlannedManeuver old, PlannedManeuver edited)
    {
        int at = _nodes.IndexOf(old); if (at < 0) return -1;
        edited = edited with { Burn = null }; _nodes[at] = edited; Set(_nodes.ToArray()); return _nodes.IndexOf(edited);
    }
    /// <summary>Later nodes sit on the orbit left by earlier ones, so an earlier change invalidates their fix.</summary>
    private void Refit() { for (int i = 1; i < _nodes.Count; i++) if (_nodes[i].Burn is not null) _nodes[i] = _nodes[i] with { Burn = null }; Revision++; }

    /// <summary>Remaining burn of the next node in inertial parent-relative axes, or null without a plan.</summary>
    public Vec3d? NextBurnVector(in OrbitalElements orbit, SimClock clock)
    {
        if (Next is not { } node) return null;
        if (node.Burn is { } burn) return burn.Remaining;
        var state = OrbitalMechanics.ToStateVectors(orbit, clock.ToSeconds(new SimTime(node.Tick)));
        return ManeuverFrame.ToInertial(node.DeltaVPnr, state);
    }

    /// <summary>Fixes the next node to the orbit it lies on, so that thrusting does not move the goal.</summary>
    internal void Fix(CelestialBody parent, in OrbitalElements orbit, SimClock clock)
    {
        if (Next is not { Burn: null } node || node.Tick < clock.TickCount) return;
        if (TrajectoryPlan.LegAt(TrajectoryPredictor.Predict(parent, orbit, clock, clock.Now, TrajectoryPlan.LegsFrom(parent)), node.Tick) is not { } leg) return;
        var state = OrbitalMechanics.ToStateVectors(leg.Elements, clock.ToSeconds(new SimTime(node.Tick))); Vec3d burn = ManeuverFrame.ToInertial(node.DeltaVPnr, state);
        _nodes[0] = node with { Burn = new(leg.Body.Name, state.Position, state.Velocity + burn, burn, burn) };
    }

    /// <summary>Subtracts velocity gained. Returns true when that finishes the burn, which removes the node.</summary>
    internal bool Deliver(in Vec3d deltaV, bool thrusting)
    {
        if (Next is not { Burn: { } burn } node) return false;
        Vec3d remaining = burn.Remaining - deltaV; _nodes[0] = node with { Burn = burn with { Remaining = remaining } };
        // The last tick usually overshoots a little: past the goal counts as done.
        if (!thrusting || burn.Initial == Vec3d.Zero || remaining.Length > CompletionSpeed && Vec3d.Dot(remaining, burn.Initial) > 0) return false;
        _nodes.RemoveAt(0); Refit(); return true;
    }
    public const double CompletionSpeed = .05;
}
