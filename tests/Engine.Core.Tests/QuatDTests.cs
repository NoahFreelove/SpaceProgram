using System;
using Engine.Core;
using Xunit;

namespace Engine.Core.Tests;

public class QuatDTests
{
    private const double Tol = 1e-14;

    [Fact]
    public void Identity_RotatesNothing()
    {
        var v = new Vec3d(1.2, -3.4, 5.6);
        Assert.Equal(v, QuatD.Identity.Rotate(v));
    }

    [Fact]
    public void FromAxisAngle_90AboutZ_TakesXToY()
    {
        var q = QuatD.FromAxisAngle(Vec3d.UnitZ, Math.PI / 2.0);
        AssertMore.Equal(Vec3d.UnitY, q.Rotate(Vec3d.UnitX), Tol);
        AssertMore.Equal(-Vec3d.UnitX, q.Rotate(Vec3d.UnitY), Tol);
        AssertMore.Equal(Vec3d.UnitZ, q.Rotate(Vec3d.UnitZ), Tol);
    }

    [Fact]
    public void Multiplication_IsHamilton_BThenA()
    {
        // (a * b).Rotate(v) must equal a.Rotate(b.Rotate(v)): b applied first.
        var a = QuatD.FromAxisAngle(Vec3d.UnitY, 0.7);
        var b = QuatD.FromAxisAngle(Vec3d.UnitX, -1.3);
        var v = new Vec3d(0.2, -4.0, 1.5);

        AssertMore.Equal(a.Rotate(b.Rotate(v)), (a * b).Rotate(v), Tol);
    }

    [Fact]
    public void ConjugateAndInverse_UndoRotation()
    {
        var q = QuatD.FromAxisAngle(new Vec3d(1.0, 2.0, 2.0).Normalized(), 1.1);
        var v = new Vec3d(3.0, -1.0, 0.5);

        AssertMore.Equal(v, q.Conjugate().Rotate(q.Rotate(v)), Tol);
        AssertMore.Equal(v, q.Inverse().Rotate(q.Rotate(v)), Tol);

        // Inverse also works for non-unit quaternions: q * q⁻¹ = identity.
        var scaled = new QuatD(q.X * 3.0, q.Y * 3.0, q.Z * 3.0, q.W * 3.0);
        AssertMore.Equal(QuatD.Identity, scaled * scaled.Inverse(), Tol);
    }

    [Fact]
    public void FromYawPitchRoll_MatchesExplicitComposition()
    {
        const double yaw = 0.4, pitch = -0.9, roll = 2.2;
        QuatD expected = QuatD.FromAxisAngle(Vec3d.UnitY, yaw)
                       * QuatD.FromAxisAngle(Vec3d.UnitX, pitch)
                       * QuatD.FromAxisAngle(Vec3d.UnitZ, roll);
        Assert.Equal(expected, QuatD.FromYawPitchRoll(yaw, pitch, roll));
    }

    [Fact]
    public void PositiveYaw_TurnsForwardTowardLeft()
    {
        // Camera convention: forward is −Z; +90° yaw about +Y takes −Z to −X (left).
        var q = QuatD.FromYawPitchRoll(Math.PI / 2.0, 0.0, 0.0);
        AssertMore.Equal(-Vec3d.UnitX, q.Rotate(-Vec3d.UnitZ), Tol);
    }

    [Fact]
    public void PositivePitch_LooksUp()
    {
        // +90° pitch takes forward (−Z) to up (+Y).
        var q = QuatD.FromYawPitchRoll(0.0, Math.PI / 2.0, 0.0);
        AssertMore.Equal(Vec3d.UnitY, q.Rotate(-Vec3d.UnitZ), Tol);
    }

    [Fact]
    public void Slerp_Endpoints_And_HalfwayIsHalfAngle()
    {
        var a = QuatD.Identity;
        var b = QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI / 2.0);

        AssertMore.Equal(a, QuatD.Slerp(a, b, 0.0), Tol);
        AssertMore.Equal(b, QuatD.Slerp(a, b, 1.0), Tol);
        AssertMore.Equal(QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI / 4.0), QuatD.Slerp(a, b, 0.5), Tol);
    }

    [Fact]
    public void Slerp_TakesShorterArc()
    {
        // b and −b are the same rotation; slerp toward −b must not go the long way.
        var a = QuatD.Identity;
        var b = QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI / 2.0);
        var negB = new QuatD(-b.X, -b.Y, -b.Z, -b.W);

        var mid = QuatD.Slerp(a, negB, 0.5);
        var expected = QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI / 4.0);
        // Compare as rotations (sign-insensitive) via the rotated basis.
        AssertMore.Equal(expected.Rotate(Vec3d.UnitX), mid.Rotate(Vec3d.UnitX), Tol);
        AssertMore.Equal(expected.Rotate(Vec3d.UnitZ), mid.Rotate(Vec3d.UnitZ), Tol);
    }

    [Fact]
    public void Slerp_NearlyIdenticalInputs_UsesStableFallback()
    {
        var a = QuatD.FromAxisAngle(Vec3d.UnitZ, 1.0);
        var b = QuatD.FromAxisAngle(Vec3d.UnitZ, 1.0 + 1e-13);
        var mid = QuatD.Slerp(a, b, 0.5);

        Assert.False(double.IsNaN(mid.X) || double.IsNaN(mid.W));
        Assert.Equal(1.0, mid.Length, 12);
    }

    [Fact]
    public void Normalized_RestoresUnitLength()
    {
        var q = new QuatD(0.2, -0.4, 0.6, 1.7).Normalized();
        Assert.Equal(1.0, q.Length, 15);
    }

    // ---- Phase 9 UAT round 2: FromToRotation (camera up-alignment) ----

    [Fact]
    public void FromToRotation_MapsFromOntoTo()
    {
        Vec3d[] cases =
        [
            new(0.0, 1.0, 0.0), new(1.0, 0.0, 0.0), new(0.3, -0.8, 0.52),
            new(-0.6, 0.7, -0.4),
        ];
        foreach (Vec3d from in cases)
            foreach (Vec3d to in cases)
            {
                QuatD q = QuatD.FromToRotation(from, to);
                Vec3d mapped = q.Rotate(from.Normalized());
                Assert.True((mapped - to.Normalized()).Length < 1e-12,
                    $"{from} -> {to}: got {mapped}");
                Assert.True(Math.Abs(q.Length - 1.0) < 1e-12);
            }
    }

    [Fact]
    public void FromToRotation_IdentityAndAntiparallel()
    {
        Assert.Equal(QuatD.Identity, QuatD.FromToRotation(Vec3d.UnitY, Vec3d.UnitY));
        QuatD flip = QuatD.FromToRotation(Vec3d.UnitY, -Vec3d.UnitY);
        Assert.True((flip.Rotate(Vec3d.UnitY) + Vec3d.UnitY).Length < 1e-12);
    }

    // ---- Phase 10: integrator-facing operators and kinematics -------------

    [Fact]
    public void AdditionAndScale_AreComponentwise_NotRotations()
    {
        var a = new QuatD(1.0, 2.0, 3.0, 4.0);
        var b = new QuatD(0.5, -1.0, 2.0, -4.0);

        Assert.Equal(new QuatD(1.5, 1.0, 5.0, 0.0), a + b);
        Assert.Equal(new QuatD(2.0, 4.0, 6.0, 8.0), a * 2.0);
        Assert.Equal(a * 2.0, 2.0 * a);
    }

    [Fact]
    public void Derivative_OfIdentity_IsHalfOmega()
    {
        // q_dot = 1/2 * q (x) (omega, 0); at identity that is just half omega
        // in the vector part.
        var omega = new Vec3d(0.2, -0.5, 1.5);
        QuatD d = QuatD.Identity.Derivative(omega);

        AssertMore.Equal(new QuatD(0.1, -0.25, 0.75, 0.0), d, 0.0);
    }

    [Fact]
    public void Derivative_UsesBodyFrameOmega_RightMultiplication()
    {
        // The discriminator between body-frame and world-frame conventions:
        // with a body-frame omega the pure quaternion multiplies on the RIGHT.
        var q = QuatD.FromAxisAngle(Vec3d.UnitZ, 1.1);
        var omega = new Vec3d(0.3, 0.0, 0.0);
        var omegaQuat = new QuatD(omega.X, omega.Y, omega.Z, 0.0);

        AssertMore.Equal((q * omegaQuat) * 0.5, q.Derivative(omega), 0.0);
        Assert.NotEqual((omegaQuat * q) * 0.5, q.Derivative(omega));
    }

    [Fact]
    public void Derivative_IntegratesToRotationAtOmega()
    {
        // Euler-step the kinematic equation and compare against the closed-form
        // axis-angle rotation: the first-order error must shrink like dt^2.
        var axis = new Vec3d(0.0, 1.0, 0.0);
        double rate = 0.75;
        double Error(double dt)
        {
            QuatD q = QuatD.Identity;
            q = (q + q.Derivative(axis * rate) * dt).Normalized();
            QuatD exact = QuatD.FromAxisAngle(axis, rate * dt);
            return Math.Abs(q.W - exact.W) + Math.Abs(q.Y - exact.Y);
        }

        double coarse = Error(1e-2);
        double fine = Error(1e-3);
        Assert.True(fine < coarse / 50.0, $"expected ~100x drop, got {coarse} -> {fine}");
    }
}
