using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>A planned burn: when, and how much along prograde/normal/radial (m/s).</summary>
public sealed record PlannedManeuver(long Tick, Vec3d DeltaVPnr);

/// <summary>The player's burn plan for the active craft.</summary>
public sealed class ManeuverPlan
{
    private readonly List<PlannedManeuver> _nodes = [];
    /// <summary>Nodes in time order.</summary>
    public IReadOnlyList<PlannedManeuver> Nodes => _nodes;
    public PlannedManeuver? Next => _nodes.FirstOrDefault();

    public void Set(IEnumerable<PlannedManeuver> nodes) { var ordered = nodes.OrderBy(n => n.Tick).ToArray(); _nodes.Clear(); _nodes.AddRange(ordered); }
    public void Add(PlannedManeuver node) => Set(_nodes.Append(node));
    public void Remove(PlannedManeuver node) => _nodes.Remove(node);
    public void Clear() => _nodes.Clear();

    /// <summary>Remaining burn of the next node in inertial parent-relative axes, or null without a plan.</summary>
    public Vec3d? NextBurnVector(in OrbitalElements orbit, SimClock clock)
    {
        if (Next is not { } node) return null;
        var state = OrbitalMechanics.ToStateVectors(orbit, clock.ToSeconds(new SimTime(node.Tick)));
        return ManeuverFrame.ToInertial(node.DeltaVPnr, state);
    }
}
