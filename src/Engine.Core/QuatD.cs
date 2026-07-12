// Phase 0 API proposal — signatures only, deliberately not compilable.
// Implementation begins after architect approval (workflow contract: interface first).

using System;

namespace Engine.Core;

/// <summary>
/// A double-precision quaternion for world-space orientations (Invariant 1).
/// Angles are radians (Invariant 8). Rotation quaternions are expected to be
/// unit length; no method normalizes implicitly.
/// </summary>
/// <remarks>
/// <para>
/// DECISION POINT (flagged for architect review): multiplication uses the
/// Hamilton / mathematical convention — <c>(a * b)</c> applies <c>b</c> first,
/// then <c>a</c>, i.e. <c>(a * b).Rotate(v) == a.Rotate(b.Rotate(v))</c>.
/// This is the convention of every orbital-mechanics text we will implement
/// from in Phase 2, but it is the REVERSE of
/// <see cref="System.Numerics.Quaternion"/>'s operator order. The two worlds
/// only meet at the <see cref="CameraRelative"/> chokepoint, which accounts
/// for the difference exactly once.
/// </para>
/// <para>
/// Equality is the record struct's componentwise double equality. Note that
/// q and −q represent the same rotation but are NOT equal; determinism tests
/// compare representations, not rotations.
/// </para>
/// </remarks>
public readonly record struct QuatD(double X, double Y, double Z, double W)
{
    /// <summary>The identity rotation (0, 0, 0, 1).</summary>
    public static readonly QuatD Identity;

    /// <summary>Euclidean norm of the 4-vector.</summary>
    public double Length { get; }

    /// <summary>Squared norm of the 4-vector.</summary>
    public double LengthSquared { get; }

    /// <summary>This quaternion scaled to unit length (NaNs for zero input,
    /// same policy as <see cref="Vec3d.Normalized"/>). Call after long
    /// composition chains (e.g. per-frame camera updates) to shed drift.</summary>
    public QuatD Normalized();

    /// <summary>(−X, −Y, −Z, W). Equals the inverse for unit quaternions.</summary>
    public QuatD Conjugate();

    /// <summary>True inverse: conjugate divided by squared norm. Prefer
    /// <see cref="Conjugate"/> when the quaternion is known to be unit.</summary>
    public QuatD Inverse();

    /// <summary>
    /// Rotation of <paramref name="angleRadians"/> about <paramref name="axis"/>,
    /// which MUST be unit length (not checked, not normalized here).
    /// Right-handed: positive angle is counterclockwise looking down the axis
    /// toward the origin.
    /// </summary>
    public static QuatD FromAxisAngle(in Vec3d axis, double angleRadians);

    /// <summary>
    /// Convenience for the debug fly camera: yaw about +Y, then pitch about the
    /// resulting local X, then roll about the resulting local Z (intrinsic
    /// Y·X·Z order). Radians. Not intended for orbital mechanics — Phase 2
    /// works in axis-angle and basis vectors.
    /// </summary>
    public static QuatD FromYawPitchRoll(double yaw, double pitch, double roll);

    /// <summary>4-component dot product (used for shortest-arc decisions).</summary>
    public static double Dot(in QuatD a, in QuatD b);

    /// <summary>
    /// Spherical linear interpolation along the shorter arc, t unclamped,
    /// inputs assumed unit. Falls back to normalized lerp below a documented
    /// small-angle threshold (threshold goes in PRECISION.md at implementation).
    /// </summary>
    public static QuatD Slerp(in QuatD a, in QuatD b, double t);

    /// <summary>Hamilton-convention composition — see the class remarks.</summary>
    public static QuatD operator *(in QuatD a, in QuatD b);

    /// <summary>Rotates a vector by this quaternion (assumed unit).</summary>
    public Vec3d Rotate(in Vec3d v);

    /// <summary>Round-trip ("R") formatting, invariant culture.</summary>
    public override string ToString();
}
