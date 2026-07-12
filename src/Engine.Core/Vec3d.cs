using System;
using System.Globalization;

namespace Engine.Core;

/// <summary>
/// A 3-component double-precision vector: the only vector type permitted for
/// world-space positions, velocities, accelerations, and every other
/// simulation-side quantity (Invariant 1). All values are SI: meters,
/// meters/second, meters/second².
/// </summary>
/// <remarks>
/// <para>
/// World-frame convention (PRECISION.md §1): right-handed, +Y up, −Z forward.
/// The ecliptic/orbital-plane convention is deferred to Phase 2.
/// </para>
/// <para>
/// This type never exposes or accepts <see cref="float"/>. The only permitted
/// double→float crossing in the codebase is <see cref="CameraRelative"/>
/// (Invariant 2).
/// </para>
/// <para>
/// Equality is the record struct's componentwise <see cref="double"/> equality
/// (NaN == NaN, +0 == −0), which is what the determinism tests (Invariant 6)
/// want. No epsilon comparisons live on this type; tolerance-based assertions
/// belong in test helpers.
/// </para>
/// </remarks>
public readonly record struct Vec3d(double X, double Y, double Z)
{
    /// <summary>(0, 0, 0).</summary>
    public static readonly Vec3d Zero = new(0.0, 0.0, 0.0);

    /// <summary>(1, 1, 1).</summary>
    public static readonly Vec3d One = new(1.0, 1.0, 1.0);

    /// <summary>(1, 0, 0).</summary>
    public static readonly Vec3d UnitX = new(1.0, 0.0, 0.0);

    /// <summary>(0, 1, 0).</summary>
    public static readonly Vec3d UnitY = new(0.0, 1.0, 0.0);

    /// <summary>(0, 0, 1).</summary>
    public static readonly Vec3d UnitZ = new(0.0, 0.0, 1.0);

    /// <summary>Euclidean length. One square root; prefer
    /// <see cref="LengthSquared"/> for comparisons.</summary>
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

    /// <summary>Squared Euclidean length.</summary>
    public double LengthSquared => X * X + Y * Y + Z * Z;

    /// <summary>
    /// This vector scaled to unit length. For a zero-length input the result is
    /// componentwise NaN — deterministic, loud in tests, never silently "fixed".
    /// Callers that can legitimately see zero vectors must branch beforehand.
    /// </summary>
    public Vec3d Normalized()
    {
        // Per-component division, not multiplication by 1/Length: one correctly
        // rounded operation instead of two roundings (PRECISION.md §5).
        double length = Length;
        return new Vec3d(X / length, Y / length, Z / length);
    }

    /// <summary>Dot product.</summary>
    public static double Dot(in Vec3d a, in Vec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>Cross product (right-handed: UnitX × UnitY = UnitZ).</summary>
    public static Vec3d Cross(in Vec3d a, in Vec3d b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X);

    /// <summary>Linear interpolation a + (b − a)·t. t is not clamped.</summary>
    public static Vec3d Lerp(in Vec3d a, in Vec3d b, double t) => new(
        a.X + (b.X - a.X) * t,
        a.Y + (b.Y - a.Y) * t,
        a.Z + (b.Z - a.Z) * t);

    /// <summary>Euclidean distance between two points.</summary>
    public static double Distance(in Vec3d a, in Vec3d b) => (a - b).Length;

    /// <summary>Squared Euclidean distance between two points.</summary>
    public static double DistanceSquared(in Vec3d a, in Vec3d b) => (a - b).LengthSquared;

    public static Vec3d operator +(in Vec3d a, in Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3d operator -(in Vec3d a, in Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3d operator -(in Vec3d v) => new(-v.X, -v.Y, -v.Z);
    public static Vec3d operator *(in Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);
    public static Vec3d operator *(double s, in Vec3d v) => new(v.X * s, v.Y * s, v.Z * s);
    public static Vec3d operator /(in Vec3d v, double s) => new(v.X / s, v.Y / s, v.Z / s);

    /// <summary>
    /// Round-trip ("R") formatting, invariant culture — a printed vector always
    /// parses back to the identical bits. Also the formatting contract for the
    /// Phase 5 save system and all debug overlays.
    /// </summary>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture, $"({X:R}, {Y:R}, {Z:R})");
}
