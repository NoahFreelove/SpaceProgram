using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// A planned impulsive burn: an exact tick and a Δv expressed in the
/// prograde/normal/radial frame of the vessel's state at that tick
/// (Phase 5). Data model only — the draggable node UI is game-side, later,
/// and explicitly not the engine's to build.
/// </summary>
/// <param name="Time">The burn tick (fires exactly there, any warp).</param>
/// <param name="DeltaVPnr">Δv components (prograde, normal, radial), m/s.</param>
public readonly record struct ManeuverNode(SimTime Time, Vec3d DeltaVPnr);

/// <summary>
/// The prograde/normal/radial orthonormal frame of an orbital state:
/// prograde = v̂, normal = ĥ = (r×v)ˆ, radial = v̂×ĥ (outward-ish,
/// completing the right-handed triad — exactly radial only on circular
/// orbits, per the usual KSP-style convention).
/// </summary>
public static class ManeuverFrame
{
    /// <summary>The (prograde, normal, radial) unit vectors for a state.
    /// Throws for degenerate states (zero velocity or radial trajectories).</summary>
    public static (Vec3d Prograde, Vec3d Normal, Vec3d Radial) FromState(in OrbitalState state)
    {
        if (state.Velocity.LengthSquared <= 0.0)
            throw new ArgumentException("Zero velocity has no prograde direction.", nameof(state));
        Vec3d h = Vec3d.Cross(state.Position, state.Velocity);
        if (h.LengthSquared <= 0.0)
            throw new ArgumentException("Radial trajectory has no orbit normal.", nameof(state));

        Vec3d prograde = state.Velocity.Normalized();
        Vec3d normal = h.Normalized();
        Vec3d radial = Vec3d.Cross(prograde, normal);
        return (prograde, normal, radial);
    }

    /// <summary>Converts a PNR Δv to the parent's inertial frame at the
    /// given state.</summary>
    public static Vec3d ToInertial(in Vec3d deltaVPnr, in OrbitalState state)
    {
        (Vec3d prograde, Vec3d normal, Vec3d radial) = FromState(state);
        return prograde * deltaVPnr.X + normal * deltaVPnr.Y + radial * deltaVPnr.Z;
    }
}

/// <summary>
/// Engine-side maneuver prediction (Phase 5): what trajectory results from
/// executing a node — same math the controller runs at execution time, so
/// prediction and execution agree to rounding (acceptance b).
/// </summary>
public static class ManeuverPlanner
{
    /// <summary>
    /// Predicts the patched-conics trajectory after executing
    /// <paramref name="node"/> on <paramref name="elements"/> around
    /// <paramref name="parent"/>: applies the Δv at the node tick, recovers
    /// elements, and walks SOI transitions via
    /// <see cref="TrajectoryPredictor"/>.
    /// </summary>
    public static IReadOnlyList<TrajectoryPredictor.Leg> PredictAfterManeuver(
        CelestialBody parent, in OrbitalElements elements, in ManeuverNode node,
        SimClock clock, int maxLegs = 3)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(clock);

        double t = clock.ToSeconds(node.Time);
        OrbitalState state = OrbitalMechanics.ToStateVectors(elements, t);
        Vec3d newVelocity = state.Velocity + ManeuverFrame.ToInertial(node.DeltaVPnr, state);
        OrbitalElements postBurn = OrbitalMechanics.FromStateVectors(
            state.Position, newVelocity, parent.GravitationalParameter, t);
        return TrajectoryPredictor.Predict(parent, postBurn, clock, node.Time, maxLegs);
    }
}
