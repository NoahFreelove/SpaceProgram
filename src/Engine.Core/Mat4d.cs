using System;

namespace Engine.Core;

/// <summary>
/// A double-precision 4×4 matrix for world-space transforms (Invariant 1).
/// </summary>
/// <remarks>
/// <para>
/// Storage and conventions mirror <see cref="System.Numerics.Matrix4x4"/>
/// (architect-approved): row-major, row-vector transforms (<c>v′ = v·M</c>),
/// translation in row 4 (M41..M43). Keeping the double and float worlds
/// convention-identical means render-side code reads exactly like sim-side
/// code, and no transposes hide at the boundary.
/// </para>
/// <para>
/// Consequence of the row-vector convention: in <c>a * b</c>, <c>a</c> is
/// applied first — <c>v·(a*b) == (v·a)·b</c>. Note this is the OPPOSITE
/// composition order of <see cref="QuatD"/>'s Hamilton convention; the
/// <see cref="CreateTRS"/> helper exists so call sites rarely compose by hand.
/// </para>
/// <para>
/// No projection or look-at builders here on purpose: view/projection matrices
/// are render-side float constructs (reversed-Z, infinite far — Invariant 4)
/// and belong to Engine.Rendering in Phase 1. Mat4d exists for world-space
/// hierarchy composition only, so <see cref="TransformPoint"/> assumes affine
/// matrices (no w-divide).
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
        double m41, double m42, double m43, double m44)
    {
        M11 = m11; M12 = m12; M13 = m13; M14 = m14;
        M21 = m21; M22 = m22; M23 = m23; M24 = m24;
        M31 = m31; M32 = m32; M33 = m33; M34 = m34;
        M41 = m41; M42 = m42; M43 = m43; M44 = m44;
    }

    /// <summary>The identity matrix.</summary>
    public static readonly Mat4d Identity = new(
        1.0, 0.0, 0.0, 0.0,
        0.0, 1.0, 0.0, 0.0,
        0.0, 0.0, 1.0, 0.0,
        0.0, 0.0, 0.0, 1.0);

    /// <summary>Pure translation by <paramref name="translation"/>.</summary>
    public static Mat4d CreateTranslation(in Vec3d translation) => new(
        1.0, 0.0, 0.0, 0.0,
        0.0, 1.0, 0.0, 0.0,
        0.0, 0.0, 1.0, 0.0,
        translation.X, translation.Y, translation.Z, 1.0);

    /// <summary>Uniform scale.</summary>
    public static Mat4d CreateScale(double scale) => CreateScale(new Vec3d(scale, scale, scale));

    /// <summary>Per-axis scale.</summary>
    public static Mat4d CreateScale(in Vec3d scale) => new(
        scale.X, 0.0, 0.0, 0.0,
        0.0, scale.Y, 0.0, 0.0,
        0.0, 0.0, scale.Z, 0.0,
        0.0, 0.0, 0.0, 1.0);

    /// <summary>Rotation matrix from a unit quaternion.</summary>
    public static Mat4d CreateRotation(in QuatD q)
    {
        double xx = q.X * q.X, yy = q.Y * q.Y, zz = q.Z * q.Z;
        double xy = q.X * q.Y, wz = q.Z * q.W;
        double xz = q.Z * q.X, wy = q.Y * q.W;
        double yz = q.Y * q.Z, wx = q.X * q.W;

        return new Mat4d(
            1.0 - 2.0 * (yy + zz), 2.0 * (xy + wz),       2.0 * (xz - wy),       0.0,
            2.0 * (xy - wz),       1.0 - 2.0 * (zz + xx), 2.0 * (yz + wx),       0.0,
            2.0 * (xz + wy),       2.0 * (yz - wx),       1.0 - 2.0 * (yy + xx), 0.0,
            0.0,                   0.0,                   0.0,                   1.0);
    }

    /// <summary>
    /// Scale, then rotate, then translate — the standard local→parent
    /// transform, composed in one call so call sites don't have to remember
    /// the row-vector multiplication order.
    /// </summary>
    public static Mat4d CreateTRS(in Vec3d translation, in QuatD rotation, in Vec3d scale) =>
        CreateScale(scale) * CreateRotation(rotation) * CreateTranslation(translation);

    /// <summary>Row-vector composition: <c>a</c> applied first (see remarks).</summary>
    public static Mat4d operator *(in Mat4d a, in Mat4d b) => new(
        a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31 + a.M14 * b.M41,
        a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32 + a.M14 * b.M42,
        a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33 + a.M14 * b.M43,
        a.M11 * b.M14 + a.M12 * b.M24 + a.M13 * b.M34 + a.M14 * b.M44,

        a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31 + a.M24 * b.M41,
        a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32 + a.M24 * b.M42,
        a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33 + a.M24 * b.M43,
        a.M21 * b.M14 + a.M22 * b.M24 + a.M23 * b.M34 + a.M24 * b.M44,

        a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31 + a.M34 * b.M41,
        a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32 + a.M34 * b.M42,
        a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33 + a.M34 * b.M43,
        a.M31 * b.M14 + a.M32 * b.M24 + a.M33 * b.M34 + a.M34 * b.M44,

        a.M41 * b.M11 + a.M42 * b.M21 + a.M43 * b.M31 + a.M44 * b.M41,
        a.M41 * b.M12 + a.M42 * b.M22 + a.M43 * b.M32 + a.M44 * b.M42,
        a.M41 * b.M13 + a.M42 * b.M23 + a.M43 * b.M33 + a.M44 * b.M43,
        a.M41 * b.M14 + a.M42 * b.M24 + a.M43 * b.M34 + a.M44 * b.M44);

    /// <summary>Transforms a point (w = 1: rotation, scale, and translation).</summary>
    public Vec3d TransformPoint(in Vec3d p) => new(
        p.X * M11 + p.Y * M21 + p.Z * M31 + M41,
        p.X * M12 + p.Y * M22 + p.Z * M32 + M42,
        p.X * M13 + p.Y * M23 + p.Z * M33 + M43);

    /// <summary>Transforms a direction (w = 0: rotation and scale only).</summary>
    public Vec3d TransformDirection(in Vec3d d) => new(
        d.X * M11 + d.Y * M21 + d.Z * M31,
        d.X * M12 + d.Y * M22 + d.Z * M32,
        d.X * M13 + d.Y * M23 + d.Z * M33);

    /// <summary>The transpose.</summary>
    public Mat4d Transposed() => new(
        M11, M21, M31, M41,
        M12, M22, M32, M42,
        M13, M23, M33, M43,
        M14, M24, M34, M44);

    /// <summary>Determinant of the full 4×4 (first-row cofactor expansion).</summary>
    public double Determinant()
    {
        double kp_lo = M33 * M44 - M34 * M43;
        double jp_ln = M32 * M44 - M34 * M42;
        double jo_kn = M32 * M43 - M33 * M42;
        double ip_lm = M31 * M44 - M34 * M41;
        double io_km = M31 * M43 - M33 * M41;
        double in_jm = M31 * M42 - M32 * M41;

        return M11 * (M22 * kp_lo - M23 * jp_ln + M24 * jo_kn)
             - M12 * (M21 * kp_lo - M23 * ip_lm + M24 * io_km)
             + M13 * (M21 * jp_ln - M22 * ip_lm + M24 * in_jm)
             - M14 * (M21 * jo_kn - M22 * io_km + M23 * in_jm);
    }

    /// <summary>
    /// General inverse via the adjugate (same algorithm as
    /// <see cref="System.Numerics.Matrix4x4"/>, in doubles). Returns false
    /// (identity in <paramref name="inverse"/>) when the determinant is
    /// exactly zero.
    /// </summary>
    public static bool TryInvert(in Mat4d m, out Mat4d inverse)
    {
        double a = m.M11, b = m.M12, c = m.M13, d = m.M14;
        double e = m.M21, f = m.M22, g = m.M23, h = m.M24;
        double i = m.M31, j = m.M32, k = m.M33, l = m.M34;
        double mm = m.M41, n = m.M42, o = m.M43, p = m.M44;

        double kp_lo = k * p - l * o;
        double jp_ln = j * p - l * n;
        double jo_kn = j * o - k * n;
        double ip_lm = i * p - l * mm;
        double io_km = i * o - k * mm;
        double in_jm = i * n - j * mm;

        double a11 = +(f * kp_lo - g * jp_ln + h * jo_kn);
        double a12 = -(e * kp_lo - g * ip_lm + h * io_km);
        double a13 = +(e * jp_ln - f * ip_lm + h * in_jm);
        double a14 = -(e * jo_kn - f * io_km + g * in_jm);

        double det = a * a11 + b * a12 + c * a13 + d * a14;
        if (det == 0.0)
        {
            inverse = Identity;
            return false;
        }
        double invDet = 1.0 / det;

        double gp_ho = g * p - h * o;
        double fp_hn = f * p - h * n;
        double fo_gn = f * o - g * n;
        double ep_hm = e * p - h * mm;
        double eo_gm = e * o - g * mm;
        double en_fm = e * n - f * mm;

        double gl_hk = g * l - h * k;
        double fl_hj = f * l - h * j;
        double fk_gj = f * k - g * j;
        double el_hi = e * l - h * i;
        double ek_gi = e * k - g * i;
        double ej_fi = e * j - f * i;

        inverse = new Mat4d(
            a11 * invDet,
            -(b * kp_lo - c * jp_ln + d * jo_kn) * invDet,
            +(b * gp_ho - c * fp_hn + d * fo_gn) * invDet,
            -(b * gl_hk - c * fl_hj + d * fk_gj) * invDet,

            a12 * invDet,
            +(a * kp_lo - c * ip_lm + d * io_km) * invDet,
            -(a * gp_ho - c * ep_hm + d * eo_gm) * invDet,
            +(a * gl_hk - c * el_hi + d * ek_gi) * invDet,

            a13 * invDet,
            -(a * jp_ln - b * ip_lm + d * in_jm) * invDet,
            +(a * fp_hn - b * ep_hm + d * en_fm) * invDet,
            -(a * fl_hj - b * el_hi + d * ej_fi) * invDet,

            a14 * invDet,
            +(a * jo_kn - b * io_km + c * in_jm) * invDet,
            -(a * fo_gn - b * eo_gm + c * en_fm) * invDet,
            +(a * fk_gj - b * ek_gi + c * ej_fi) * invDet);
        return true;
    }

    /// <summary>Componentwise equality with <see cref="double.Equals(double)"/>
    /// semantics (NaN == NaN), matching the record-struct math types.</summary>
    public bool Equals(Mat4d other) =>
        M11.Equals(other.M11) && M12.Equals(other.M12) && M13.Equals(other.M13) && M14.Equals(other.M14) &&
        M21.Equals(other.M21) && M22.Equals(other.M22) && M23.Equals(other.M23) && M24.Equals(other.M24) &&
        M31.Equals(other.M31) && M32.Equals(other.M32) && M33.Equals(other.M33) && M34.Equals(other.M34) &&
        M41.Equals(other.M41) && M42.Equals(other.M42) && M43.Equals(other.M43) && M44.Equals(other.M44);

    public override bool Equals(object? obj) => obj is Mat4d other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(M11); hash.Add(M12); hash.Add(M13); hash.Add(M14);
        hash.Add(M21); hash.Add(M22); hash.Add(M23); hash.Add(M24);
        hash.Add(M31); hash.Add(M32); hash.Add(M33); hash.Add(M34);
        hash.Add(M41); hash.Add(M42); hash.Add(M43); hash.Add(M44);
        return hash.ToHashCode();
    }

    public static bool operator ==(in Mat4d a, in Mat4d b) => a.Equals(b);
    public static bool operator !=(in Mat4d a, in Mat4d b) => !a.Equals(b);
}
