using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Analytic body spin (Phase 7): θ(t) = θ₀ + 2π·(t − t₀)/T — one
/// multiply-add, never accumulated (Invariant 5 discipline applied to
/// rotation), so it is deterministic, warp-proof, and free. Negative
/// period = retrograde spin. Tidally locked moons set the period equal to
/// the orbital period in DATA; nothing is simulated. Design record:
/// docs/PROPOSAL-ATMOSPHERES-LANDING.md.
/// </summary>
/// <param name="SiderealPeriodSeconds">Sidereal rotation period, seconds.
/// Nonzero; negative spins retrograde.</param>
/// <param name="AngleAtEpochRadians">θ₀ at <paramref name="EpochSeconds"/>.</param>
/// <param name="SpinAxis">Unit spin axis, world frame (+Y = ecliptic
/// normal is the conventional default).</param>
/// <param name="EpochSeconds">Absolute sim time t₀ the angle refers to.</param>
public readonly record struct BodyRotation(
    double SiderealPeriodSeconds,
    double AngleAtEpochRadians,
    Vec3d SpinAxis,
    double EpochSeconds)
{
    private const double TwoPi = 2.0 * Math.PI;

    /// <summary>ω vector = (2π/T)·axis, rad/s.</summary>
    public Vec3d AngularVelocity => SpinAxis * (TwoPi / SiderealPeriodSeconds);

    /// <summary>Spin angle at absolute time t, radians. Unwrapped —
    /// consumers take trig (the Invariant 5 pattern for anomalies).</summary>
    public double AngleAt(double timeSeconds) =>
        AngleAtEpochRadians + TwoPi * (timeSeconds - EpochSeconds) / SiderealPeriodSeconds;

    /// <summary>Body orientation at t (rotation of the body-fixed frame
    /// into the parent-relative frame). The body-fixed +Y, the pole of its
    /// maps and latitudes, lies along <see cref="SpinAxis"/>: the globe is
    /// tilted first and then turned (PRECISION.md §84).</summary>
    public QuatD OrientationAt(double timeSeconds)
    {
        QuatD spin = QuatD.FromAxisAngle(SpinAxis, AngleAt(timeSeconds));
        return SpinAxis == Vec3d.UnitY ? spin : spin * QuatD.FromToRotation(Vec3d.UnitY, SpinAxis);
    }

    /// <summary>Velocity of the surface (or co-rotating air) at a
    /// parent-relative position: ω × r. Time-independent given r.</summary>
    public Vec3d SurfaceVelocityAt(in Vec3d parentRelative) =>
        Vec3d.Cross(AngularVelocity, parentRelative);

    /// <summary>Parent-relative → body-fixed at time t.</summary>
    public Vec3d ToBodyFixed(in Vec3d parentRelative, double timeSeconds) =>
        OrientationAt(timeSeconds).Conjugate().Rotate(parentRelative);

    /// <summary>Body-fixed → parent-relative at time t.</summary>
    public Vec3d ToParentRelative(in Vec3d bodyFixed, double timeSeconds) =>
        OrientationAt(timeSeconds).Rotate(bodyFixed);

    /// <summary>Throws when the rotation is outside the supported domain:
    /// zero/non-finite period, non-finite angle or epoch, or a spin axis
    /// that is not unit length (1e-9 tolerance).</summary>
    public void Validate()
    {
        if (SiderealPeriodSeconds == 0.0 || !double.IsFinite(SiderealPeriodSeconds))
            throw new ArgumentException("Rotation period must be finite and nonzero.");
        if (!double.IsFinite(AngleAtEpochRadians) || !double.IsFinite(EpochSeconds))
            throw new ArgumentException("Rotation angle and epoch must be finite.");
        if (Math.Abs(SpinAxis.Length - 1.0) > 1e-9)
            throw new ArgumentException($"Spin axis must be unit length (got {SpinAxis.Length}).");
    }
}
