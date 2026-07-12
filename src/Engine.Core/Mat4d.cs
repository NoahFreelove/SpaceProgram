// Phase 0 API proposal — signatures only, deliberately not compilable.
// Implementation begins after architect approval (workflow contract: interface first).

using System;

namespace Engine.Core;

/// <summary>
/// A double-precision 4×4 matrix for world-space transforms (Invariant 1).
/// </summary>
/// <remarks>
/// <para>
/// DECISION POINT (flagged for architect review): storage and conventions
/// mirror <see cref="System.Numerics.Matrix4x4"/> — row-major, row-vector
/// transforms (<c>v′ = v·M</c>), translation in row 4 (M41..M43). Keeping the
/// double and float worlds convention-identical means the render-side code
/// reads exactly like the sim-side code, and no transposes hide at the
/// boundary. The alternative (column-major math convention) was rejected to
/// avoid a permanent mental tax at every conversion.
/// </para>
/// <para>
/// Consequence of row-vector convention: in <c>a * b</c>, <c>a</c> is applied
/// first — <c>v·(a*b) == (v·a)·b</c>. Note this is the OPPOSITE composition
/// order of <see cref="QuatD"/>'s Hamilton convention; the CreateTRS helper
/// exists so call sites rarely compose by hand.
/// </para>
/// <para>
/// No projection or look-at builders here on purpose: view/projection matrices
/// are render-side float constructs (reversed-Z, infinite far — Invariant 4)
/// and belong to Engine.Rendering in Phase 1. Mat4d exists for world-space
/// hierarchy composition only.
/// </para>
/// </remarks>
public readonly struct Mat4d : IEquatable<Mat4d>
{
    public readonly double M11, M12, M13, M14;
    public readonly double M21, M22, M23, M24;
    public readonly double M31, M32, M33, M34;
    public readonly double M41, M42, M43, M44;

    /// <summary>All sixteen elements, row by row.</summary>
    public Mat4d(
        double m11, double m12, double m13, double m14,
        double m21, double m22, double m23, double m24,
        double m31, double m32, double m33, double m34,
        double m41, double m42, double m43, double m44);

    /// <summary>The identity matrix.</summary>
    public static readonly Mat4d Identity;

    /// <summary>Pure translation by <paramref name="translation"/>.</summary>
    public static Mat4d CreateTranslation(in Vec3d translation);

    /// <summary>Uniform scale.</summary>
    public static Mat4d CreateScale(double scale);

    /// <summary>Per-axis scale.</summary>
    public static Mat4d CreateScale(in Vec3d scale);

    /// <summary>Rotation matrix from a unit quaternion.</summary>
    public static Mat4d CreateRotation(in QuatD rotation);

    /// <summary>
    /// Scale, then rotate, then translate — the standard local→parent
    /// transform, composed in one call so call sites don't have to remember
    /// the row-vector multiplication order.
    /// </summary>
    public static Mat4d CreateTRS(in Vec3d translation, in QuatD rotation, in Vec3d scale);

    /// <summary>Row-vector composition: <c>a</c> applied first (see remarks).</summary>
    public static Mat4d operator *(in Mat4d a, in Mat4d b);

    /// <summary>Transforms a point (w = 1: rotation, scale, and translation).</summary>
    public Vec3d TransformPoint(in Vec3d point);

    /// <summary>Transforms a direction (w = 0: rotation and scale only).</summary>
    public Vec3d TransformDirection(in Vec3d direction);

    /// <summary>The transpose.</summary>
    public Mat4d Transposed();

    /// <summary>Determinant of the full 4×4.</summary>
    public double Determinant();

    /// <summary>
    /// General inverse via cofactor expansion. Returns false (identity in
    /// <paramref name="inverse"/>) when the determinant is exactly zero.
    /// </summary>
    public static bool TryInvert(in Mat4d matrix, out Mat4d inverse);

    public bool Equals(Mat4d other);
    public override bool Equals(object? obj);
    public override int GetHashCode();
    public static bool operator ==(in Mat4d a, in Mat4d b);
    public static bool operator !=(in Mat4d a, in Mat4d b);
}
