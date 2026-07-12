// Phase 0 API proposal — signatures only, deliberately not compilable.
// Implementation begins after architect approval (workflow contract: interface first).

using System;

namespace Engine.Core;

/// <summary>
/// A 3-component double-precision vector: the only vector type permitted for
/// world-space positions, velocities, accelerations, and every other
/// simulation-side quantity (Invariant 1). All values are SI: meters,
/// meters/second, meters/second².
/// </summary>
/// <remarks>
/// <para>
/// Proposed world-frame convention (to be ratified and logged in PRECISION.md):
/// right-handed, +Y up, −Z forward — matching OpenGL clip-space expectations so
/// the render-side conversion stays a pure narrowing. The ecliptic/orbital-plane
/// convention is deliberately deferred to Phase 2.
/// </para>
/// <para>
/// This type never exposes or accepts <see cref="float"/>. The only permitted
/// double→float crossing in the codebase is <see cref="CameraRelative"/>
/// (Invariant 2).
/// </para>
/// <para>
/// Equality is the record struct's componentwise <see cref="double"/> equality
/// (bitwise-style: NaN == NaN, +0 == −0), which is exactly what the
/// determinism tests (Invariant 6) want. No epsilon comparisons live on this
/// type; tolerance-based assertions belong in test helpers.
/// </para>
/// </remarks>
public readonly record struct Vec3d(double X, double Y, double Z)
{
    /// <summary>(0, 0, 0).</summary>
    public static readonly Vec3d Zero;

    /// <summary>(1, 1, 1).</summary>
    public static readonly Vec3d One;

    /// <summary>(1, 0, 0).</summary>
    public static readonly Vec3d UnitX;

    /// <summary>(0, 1, 0).</summary>
    public static readonly Vec3d UnitY;

    /// <summary>(0, 0, 1).</summary>
    public static readonly Vec3d UnitZ;

    /// <summary>Euclidean length. One square root; prefer
    /// <see cref="LengthSquared"/> for comparisons.</summary>
    public double Length { get; }

    /// <summary>Squared Euclidean length.</summary>
    public double LengthSquared { get; }

    /// <summary>
    /// This vector scaled to unit length. For a zero-length input the result is
    /// componentwise NaN — deterministic, loud in tests, never silently "fixed".
    /// Callers that can legitimately see zero vectors must branch beforehand.
    /// </summary>
    public Vec3d Normalized();

    /// <summary>Dot product.</summary>
    public static double Dot(in Vec3d a, in Vec3d b);

    /// <summary>Cross product (right-handed: UnitX × UnitY = UnitZ).</summary>
    public static Vec3d Cross(in Vec3d a, in Vec3d b);

    /// <summary>Linear interpolation a + (b − a)·t. t is not clamped.</summary>
    public static Vec3d Lerp(in Vec3d a, in Vec3d b, double t);

    /// <summary>Euclidean distance between two points.</summary>
    public static double Distance(in Vec3d a, in Vec3d b);

    /// <summary>Squared Euclidean distance between two points.</summary>
    public static double DistanceSquared(in Vec3d a, in Vec3d b);

    public static Vec3d operator +(in Vec3d a, in Vec3d b);
    public static Vec3d operator -(in Vec3d a, in Vec3d b);
    public static Vec3d operator -(in Vec3d v);
    public static Vec3d operator *(in Vec3d v, double s);
    public static Vec3d operator *(double s, in Vec3d v);
    public static Vec3d operator /(in Vec3d v, double s);

    /// <summary>
    /// Round-trip ("R") formatting, invariant culture — a printed vector always
    /// parses back to the identical bits. Also the formatting contract for the
    /// Phase 5 save system and all debug overlays.
    /// </summary>
    public override string ToString();
}
