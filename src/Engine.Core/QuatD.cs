using System;
using System.Globalization;

namespace Engine.Core;

/// <summary>
/// A double-precision quaternion for world-space orientations (Invariant 1).
/// Angles are radians (Invariant 8). Rotation quaternions are expected to be
/// unit length; no method normalizes implicitly.
/// </summary>
/// <remarks>
/// <para>
/// Multiplication uses the Hamilton / mathematical convention (architect-
/// approved): <c>(a * b)</c> applies <c>b</c> first, then <c>a</c>, i.e.
/// <c>(a * b).Rotate(v) == a.Rotate(b.Rotate(v))</c>. This is the convention
/// of the orbital-mechanics literature Phase 2 implements from, but it is the
/// REVERSE of <see cref="System.Numerics.Quaternion"/>'s operator order. The
/// two worlds only meet at the <see cref="CameraRelative"/> chokepoint.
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
    public static readonly QuatD Identity = new(0.0, 0.0, 0.0, 1.0);

    /// <summary>Threshold on |dot| above which <see cref="Slerp"/> falls back
    /// to normalized lerp (PRECISION.md §4).</summary>
    private const double SlerpNlerpDotThreshold = 1.0 - 1e-10;

    /// <summary>Euclidean norm of the 4-vector.</summary>
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z + W * W);

    /// <summary>Squared norm of the 4-vector.</summary>
    public double LengthSquared => X * X + Y * Y + Z * Z + W * W;

    /// <summary>This quaternion scaled to unit length (NaNs for zero input,
    /// same policy as <see cref="Vec3d.Normalized"/>). Call after long
    /// composition chains (e.g. per-frame camera updates) to shed drift.</summary>
    public QuatD Normalized()
    {
        // Division, not multiplication by 1/Length — see Vec3d.Normalized.
        double length = Length;
        return new QuatD(X / length, Y / length, Z / length, W / length);
    }

    /// <summary>(−X, −Y, −Z, W). Equals the inverse for unit quaternions.</summary>
    public QuatD Conjugate() => new(-X, -Y, -Z, W);

    /// <summary>True inverse: conjugate divided by squared norm. Prefer
    /// <see cref="Conjugate"/> when the quaternion is known to be unit.</summary>
    public QuatD Inverse()
    {
        double inv = 1.0 / LengthSquared;
        return new QuatD(-X * inv, -Y * inv, -Z * inv, W * inv);
    }

    /// <summary>
    /// Rotation of <paramref name="angleRadians"/> about <paramref name="axis"/>,
    /// which MUST be unit length (not checked, not normalized here).
    /// Right-handed: positive angle is counterclockwise looking down the axis
    /// toward the origin.
    /// </summary>
    public static QuatD FromAxisAngle(in Vec3d axis, double angleRadians)
    {
        double half = angleRadians * 0.5;
        double s = Math.Sin(half);
        return new QuatD(axis.X * s, axis.Y * s, axis.Z * s, Math.Cos(half));
    }

    /// <summary>
    /// Convenience for the debug fly camera: yaw about +Y, then pitch about the
    /// resulting local X, then roll about the resulting local Z (intrinsic
    /// Y·X·Z order — equals <c>qYaw * qPitch * qRoll</c> in Hamilton
    /// convention). Radians. Not intended for orbital mechanics — Phase 2
    /// works in axis-angle and basis vectors.
    /// </summary>
    public static QuatD FromYawPitchRoll(double yaw, double pitch, double roll) =>
        FromAxisAngle(Vec3d.UnitY, yaw) * FromAxisAngle(Vec3d.UnitX, pitch) * FromAxisAngle(Vec3d.UnitZ, roll);

    /// <summary>4-component dot product (used for shortest-arc decisions).</summary>
    public static double Dot(in QuatD a, in QuatD b) =>
        a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;

    /// <summary>
    /// Spherical linear interpolation along the shorter arc, t unclamped,
    /// inputs assumed unit. Falls back to normalized lerp when
    /// |dot| &gt; 1 − 1e-10 (PRECISION.md §4).
    /// </summary>
    public static QuatD Slerp(in QuatD a, in QuatD b, double t)
    {
        double dot = Dot(a, b);
        QuatD end = b;
        if (dot < 0.0)
        {
            end = new QuatD(-b.X, -b.Y, -b.Z, -b.W);
            dot = -dot;
        }

        double wa, wb;
        if (dot > SlerpNlerpDotThreshold)
        {
            wa = 1.0 - t;
            wb = t;
        }
        else
        {
            double theta = Math.Acos(dot);
            double invSinTheta = 1.0 / Math.Sin(theta);
            wa = Math.Sin((1.0 - t) * theta) * invSinTheta;
            wb = Math.Sin(t * theta) * invSinTheta;
        }

        var blended = new QuatD(
            a.X * wa + end.X * wb,
            a.Y * wa + end.Y * wb,
            a.Z * wa + end.Z * wb,
            a.W * wa + end.W * wb);
        return dot > SlerpNlerpDotThreshold ? blended.Normalized() : blended;
    }

    /// <summary>
    /// Componentwise sum. NOT a rotation composition — this exists for
    /// integrators, which take linear combinations of quaternion DERIVATIVES
    /// (Phase 10: q̇ = ½·q⊗(ω,0) inside RK4). The result of adding two unit
    /// quaternions is not a unit quaternion, by design.
    /// </summary>
    public static QuatD operator +(in QuatD a, in QuatD b) =>
        new(a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.W + b.W);

    /// <summary>Componentwise scale — same integrator rationale as
    /// <see cref="op_Addition"/>.</summary>
    public static QuatD operator *(in QuatD q, double scale) =>
        new(q.X * scale, q.Y * scale, q.Z * scale, q.W * scale);

    /// <summary>Componentwise scale — same integrator rationale as
    /// <see cref="op_Addition"/>.</summary>
    public static QuatD operator *(double scale, in QuatD q) => q * scale;

    /// <summary>Hamilton-convention composition — see the type remarks.</summary>
    public static QuatD operator *(in QuatD a, in QuatD b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

    /// <summary>The minimal rotation taking unit vector
    /// <paramref name="from"/> onto unit vector <paramref name="to"/>
    /// (half-vector construction; Phase 9 UAT round 2 — camera
    /// up-alignment). Antiparallel inputs rotate π about an arbitrary
    /// perpendicular axis. Identity when the vectors already coincide.</summary>
    public static QuatD FromToRotation(in Vec3d from, in Vec3d to)
    {
        Vec3d f = from.Normalized(), t = to.Normalized();
        double dot = Vec3d.Dot(f, t);
        if (dot > 1.0 - 1e-12)
            return Identity;
        if (dot < -1.0 + 1e-12)
        {
            Vec3d axis = Vec3d.Cross(
                Math.Abs(f.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY, f).Normalized();
            return FromAxisAngle(axis, Math.PI);
        }
        Vec3d half = (f + t).Normalized();
        Vec3d cross = Vec3d.Cross(f, half);
        return new QuatD(cross.X, cross.Y, cross.Z, Vec3d.Dot(f, half)).Normalized();
    }

    /// <summary>
    /// The time derivative of an orientation quaternion whose body is spinning
    /// at <paramref name="angularVelocityBody"/>: q̇ = ½·q⊗(ω, 0), radians/s.
    /// </summary>
    /// <remarks>
    /// ω is in the BODY frame — the frame Euler's equations work in and the
    /// frame an inertia tensor is constant in — which is why the pure
    /// quaternion multiplies on the RIGHT. With a world-frame ω it would
    /// multiply on the left, and the two are not interchangeable.
    /// </remarks>
    public QuatD Derivative(in Vec3d angularVelocityBody)
    {
        var omega = new QuatD(angularVelocityBody.X, angularVelocityBody.Y, angularVelocityBody.Z, 0.0);
        return (this * omega) * 0.5;
    }

    /// <summary>Rotates a vector by this quaternion (assumed unit):
    /// v′ = q·v·q*.</summary>
    public Vec3d Rotate(in Vec3d v)
    {
        var qv = new Vec3d(X, Y, Z);
        Vec3d t = 2.0 * Vec3d.Cross(qv, v);
        return v + W * t + Vec3d.Cross(qv, t);
    }

    /// <summary>Round-trip ("R") formatting, invariant culture.</summary>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture, $"({X:R}, {Y:R}, {Z:R}, {W:R})");
}
