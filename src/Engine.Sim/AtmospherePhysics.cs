using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Pure, stateless atmospheric readouts (Phase 7). The RK4 integrator uses
/// <see cref="AirRelativeVelocity"/> for the drag force; the game reads
/// <see cref="DynamicPressure"/> and <see cref="HeatFluxProxy"/> to
/// implement burning-up rules — the engine itself never destroys vessels
/// (design record: docs/PROPOSAL-ATMOSPHERES-LANDING.md).
/// </summary>
public static class AtmospherePhysics
{
    /// <summary>Velocity relative to the co-rotating air: v − ω × r, where
    /// r and v are parent-relative and ω is the body's angular-velocity
    /// vector (zero for a non-rotating body — the air then sits still in
    /// the inertial parent frame).</summary>
    public static Vec3d AirRelativeVelocity(
        in Vec3d parentRelativePosition, in Vec3d parentRelativeVelocity,
        in Vec3d bodyAngularVelocity) =>
        parentRelativeVelocity - Vec3d.Cross(bodyAngularVelocity, parentRelativePosition);

    /// <summary>Dynamic pressure q = ½·ρ·v², Pa.</summary>
    public static double DynamicPressure(double density, double airSpeed) =>
        0.5 * density * airSpeed * airSpeed;

    /// <summary>Stagnation heat-flux proxy ∝ √ρ·v³ (the Sutton–Graves
    /// shape without the nose-radius constant — units are arbitrary but
    /// consistent, which is all a game-side heating rule needs).</summary>
    public static double HeatFluxProxy(double density, double airSpeed) =>
        Math.Sqrt(density) * airSpeed * airSpeed * airSpeed;
}
