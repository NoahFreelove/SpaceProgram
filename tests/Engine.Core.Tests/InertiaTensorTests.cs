using System;
using Engine.Core;
using Xunit;

namespace Engine.Core.Tests;

/// <summary>
/// Phase 10 acceptance (c), tensor half. Reference values from
/// tools/make_attitude_reference.py (stdlib Python — this machine has no
/// SciPy); analytic cases are hand-derived and named in place.
/// </summary>
public class InertiaTensorTests
{
    private const double Tol = 1e-12;

    [Fact]
    public void Default_IsZero_AndZeroIsNotInvertible()
    {
        Assert.Equal(InertiaTensor.Zero, default);
        Assert.Equal(0.0, InertiaTensor.Zero.Ixx);
        Assert.False(InertiaTensor.Zero.IsInvertible);
    }

    [Fact]
    public void FromPrincipalMoments_RejectsNegativeAndNonFinite()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => InertiaTensor.FromPrincipalMoments(-1.0, 2.0, 3.0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => InertiaTensor.FromPrincipalMoments(double.NaN, 2.0, 3.0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => InertiaTensor.FromPrincipalMoments(1.0, double.PositiveInfinity, 3.0));
    }

    [Fact]
    public void FromComponents_RejectsNonSemiDefinite()
    {
        // Products of inertia too large for the diagonal: the 2x2 minor
        // Ixx*Iyy - Ixy^2 goes negative, i.e. negative inertia about some axis.
        Assert.Throws<ArgumentOutOfRangeException>(
            () => InertiaTensor.FromComponents(1.0, 1.0, 1.0, 2.0, 0.0, 0.0));
    }

    [Fact]
    public void FromComponents_AcceptsExactlySingular()
    {
        // The rod: zero about its own axis. Legal to CONSTRUCT (composition
        // intermediate); the chokepoint is what refuses it as a vessel tensor.
        var rod = InertiaTensor.FromPrincipalMoments(0.0, 4500.0, 4500.0);
        Assert.False(rod.IsInvertible);
    }

    [Fact]
    public void PointMass_MatchesClosedForm_AndIsSingularAlongItsOffset()
    {
        var d = new Vec3d(3.0, 0.0, 0.0);
        InertiaTensor t = InertiaTensor.PointMass(250.0, d);

        // m*(|d|^2 E - d d^T) = diag(0, m d^2, m d^2) for an axis-aligned offset.
        Assert.Equal(0.0, t.Ixx);
        Assert.Equal(2250.0, t.Iyy);
        Assert.Equal(2250.0, t.Izz);
        Assert.Equal(0.0, t.Ixy);
        // Zero inertia about the line through the mass.
        AssertMore.Equal(Vec3d.Zero, t.Multiply(Vec3d.UnitX), 0.0);
        Assert.False(t.IsInvertible);
    }

    [Fact]
    public void PointMass_OffAxis_HasProductsOfInertia()
    {
        var d = new Vec3d(1.0, 2.0, -3.0);
        InertiaTensor t = InertiaTensor.PointMass(5.0, d);
        double d2 = 14.0;
        Assert.Equal(5.0 * (d2 - 1.0), t.Ixx);
        Assert.Equal(5.0 * (d2 - 4.0), t.Iyy);
        Assert.Equal(5.0 * (d2 - 9.0), t.Izz);
        Assert.Equal(5.0 * 1.0 * 2.0, t.Ixy);
        Assert.Equal(5.0 * 1.0 * -3.0, t.Ixz);
        Assert.Equal(5.0 * 2.0 * -3.0, t.Iyz);
    }

    [Fact]
    public void Multiply_UsesNegatedOffDiagonalConvention()
    {
        var t = InertiaTensor.FromComponents(10.0, 20.0, 30.0, 1.0, 2.0, 3.0);
        var w = new Vec3d(1.0, 0.0, 0.0);
        // First column of [[Ixx, -Ixy, -Ixz], [-Ixy, Iyy, -Iyz], [-Ixz, -Iyz, Izz]].
        AssertMore.Equal(new Vec3d(10.0, -1.0, -2.0), t.Multiply(w), 0.0);
        AssertMore.Equal(new Vec3d(-1.0, 20.0, -3.0), t.Multiply(Vec3d.UnitY), 0.0);
        AssertMore.Equal(new Vec3d(-2.0, -3.0, 30.0), t.Multiply(Vec3d.UnitZ), 0.0);
    }

    [Fact]
    public void SolveInvertsMultiply()
    {
        var t = InertiaTensor.FromComponents(1000.0, 2000.0, 3000.0, 120.0, -80.0, 45.0);
        var w = new Vec3d(0.3, -0.7, 0.11);
        Vec3d roundTrip = t.Solve(t.Multiply(w));
        AssertMore.Equal(w, roundTrip, 1e-15);
    }

    [Fact]
    public void Solve_ThrowsOnSingularTensor()
    {
        var rod = InertiaTensor.FromPrincipalMoments(0.0, 4500.0, 4500.0);
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => rod.Solve(Vec3d.UnitX));
        Assert.Contains("singular", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeterminantAndIsInvertible_NeverDisagree()
    {
        // IsInvertible is what the chokepoint gates on; Solve throws on its own
        // determinant. They share one expression precisely so that a tensor
        // accepted at the gate can never throw on the hot path.
        var t = InertiaTensor.FromComponents(1e-9, 1e-9, 1e-9, 0.0, 0.0, 0.0);
        Assert.True(t.IsInvertible);
        Assert.Equal(1e-27, t.Determinant, 1e-40);
        _ = t.Solve(Vec3d.UnitX);   // must not throw
    }

    [Fact]
    public void Shifted_IsParallelAxis()
    {
        var own = InertiaTensor.FromPrincipalMoments(100.0, 200.0, 300.0);
        var offset = new Vec3d(0.5, -1.5, 2.0);
        InertiaTensor shifted = own.Shifted(42.0, offset);
        InertiaTensor expected = own + InertiaTensor.PointMass(42.0, offset);
        Assert.Equal(expected, shifted);
    }

    [Fact]
    public void Rotated_By90AboutZ_SwapsXAndYMoments()
    {
        var t = InertiaTensor.FromPrincipalMoments(100.0, 200.0, 300.0);
        InertiaTensor r = t.Rotated(QuatD.FromAxisAngle(Vec3d.UnitZ, Math.PI / 2.0));

        Assert.Equal(200.0, r.Ixx, Tol);
        Assert.Equal(100.0, r.Iyy, Tol);
        Assert.Equal(300.0, r.Izz, Tol);
        Assert.Equal(0.0, r.Ixy, Tol);
        Assert.Equal(0.0, r.Ixz, Tol);
        Assert.Equal(0.0, r.Iyz, Tol);
    }

    [Fact]
    public void Rotated_PreservesTraceAndDeterminant()
    {
        var t = InertiaTensor.FromComponents(1000.0, 2000.0, 3000.0, 120.0, -80.0, 45.0);
        var q = QuatD.FromYawPitchRoll(0.6, -1.1, 2.3).Normalized();
        InertiaTensor r = t.Rotated(q);

        double trace0 = t.Ixx + t.Iyy + t.Izz;
        double trace1 = r.Ixx + r.Iyy + r.Izz;
        Assert.Equal(trace0, trace1, 1e-9);
        Assert.Equal(t.Determinant, r.Determinant, Math.Abs(t.Determinant) * 1e-12);
    }

    [Fact]
    public void Rotated_IsInverseOfItsOwnConjugate()
    {
        var t = InertiaTensor.FromComponents(500.0, 900.0, 1300.0, 30.0, 20.0, -10.0);
        var q = QuatD.FromAxisAngle(new Vec3d(1, 2, 3).Normalized(), 1.234);
        InertiaTensor back = t.Rotated(q).Rotated(q.Conjugate());

        Assert.Equal(t.Ixx, back.Ixx, 1e-9);
        Assert.Equal(t.Iyy, back.Iyy, 1e-9);
        Assert.Equal(t.Izz, back.Izz, 1e-9);
        Assert.Equal(t.Ixy, back.Ixy, 1e-9);
        Assert.Equal(t.Ixz, back.Ixz, 1e-9);
        Assert.Equal(t.Iyz, back.Iyz, 1e-9);
    }

    [Fact]
    public void Rotated_ConjugatesInTheRIRtDirection_NotItsTranspose()
    {
        // Adversarial review, finding 3/4: acceptance (c) claimed the
        // rotated-part case was pinned, but every test of Rotated used a
        // rotation about a principal axis, where R·I·Rᵀ and Rᵀ·I·R differ only
        // in the sign of the products of inertia — and no test asserted a
        // product's sign. Swapping the two rotations in Rotated left all 494
        // tests green. A general axis makes the transposition visible in all
        // six components at once.
        //
        // Reference: tools/make_attitude_reference.py, "rotated part"
        // (stdlib Python — no SciPy on this machine), which builds R by
        // Rodrigues and multiplies the matrices out independently of the C#.
        var own = InertiaTensor.FromPrincipalMoments(100.0, 200.0, 300.0);
        var q = QuatD.FromAxisAngle(new Vec3d(1.0, 2.0, 3.0).Normalized(), 0.7);

        InertiaTensor r = own.Rotated(q);

        Assert.Equal(154.4859710076236, r.Ixx, 1e-12);
        Assert.Equal(170.24679214552992, r.Iyy, 1e-12);
        Assert.Equal(275.26723684684646, r.Izz, 1e-12);
        Assert.Equal(45.817463857111036, r.Ixy, 1e-12);
        Assert.Equal(-59.13565958934531, r.Ixz, 1e-12);
        Assert.Equal(-9.6314688900842, r.Iyz, 1e-12);

        // And the transposed conjugation is a DIFFERENT tensor, named here so
        // the pin cannot be satisfied by the mirror image.
        InertiaTensor transposed = own.Rotated(q.Conjugate());
        Assert.Equal(147.5451436110055, transposed.Ixx, 1e-12);
        Assert.Equal(-29.723878048273654, transposed.Ixy, 1e-12);
        Assert.NotEqual(r.Ixy, transposed.Ixy, 1e-6);
    }

    [Fact]
    public void IsInvertible_RefusesATensorWhoseDeterminantOverflows()
    {
        // Adversarial review, finding 7: IsInvertible tested only
        // `Determinant > 0`, which +∞ passes, while Solve additionally
        // requires the determinant to be finite. The chokepoint therefore
        // accepted a tensor that the integrator then threw on mid-Advance —
        // contradicting PRECISION.md §39's claim that "IsInvertible can never
        // accept a tensor that Solve then throws on".
        var huge = InertiaTensor.FromComponents(1e200, 1e200, 1e200, 0.0, 0.0, 0.0);

        Assert.False(double.IsFinite(huge.Determinant));
        Assert.False(huge.IsInvertible);
        Assert.Throws<InvalidOperationException>(() => huge.Solve(Vec3d.UnitX));
    }

    [Theory]
    [InlineData(1e200, 1e200, 1e200)]   // determinant overflows to +∞
    [InlineData(1e-200, 1e-200, 1e-200)]  // determinant underflows to 0
    [InlineData(1000.0, 2000.0, 3000.0)]  // ordinary
    [InlineData(0.0, 4500.0, 4500.0)]     // rod: singular by construction
    public void IsInvertible_ImpliesSolveDoesNotThrow(double ixx, double iyy, double izz)
    {
        // The pairing PRECISION §39 promises, asserted as an implication
        // rather than case by case.
        var t = InertiaTensor.FromComponents(ixx, iyy, izz, 0.0, 0.0, 0.0);
        if (!t.IsInvertible)
            return;
        Vec3d solved = t.Solve(Vec3d.UnitX);
        Assert.True(double.IsFinite(solved.X) && double.IsFinite(solved.Y) &&
                    double.IsFinite(solved.Z), $"Solve returned {solved}");
    }

    [Fact]
    public void Rotated_StaysSymmetricUnderRounding()
    {
        // Structural symmetry is the type's whole promise; the off-diagonals of
        // R I R^T are averaged so rounding cannot break it. Nothing to assert
        // about a stored value here — the point is that only six components
        // exist, so this round-trip cannot produce an asymmetric matrix.
        var t = InertiaTensor.FromComponents(7.0, 11.0, 13.0, 1.0, 2.0, 3.0);
        InertiaTensor r = t.Rotated(QuatD.FromYawPitchRoll(0.31, 0.72, -1.4));
        AssertMore.Equal(r.Multiply(Vec3d.UnitX),
            new Vec3d(r.Ixx, -r.Ixy, -r.Ixz), 0.0);
        AssertMore.Equal(r.Multiply(Vec3d.UnitY),
            new Vec3d(-r.Ixy, r.Iyy, -r.Iyz), 0.0);
    }
}
