using System;
using Engine.Core;
using Xunit;

namespace Engine.Core.Tests;

/// <summary>
/// Phase 10 acceptance (c): multi-part composition. The two reference bodies
/// come from tools/make_attitude_reference.py (stdlib Python — no SciPy on
/// this machine), which derives them independently rather than transcribing
/// the C#.
/// </summary>
public class MassPropertiesTests
{
    [Fact]
    public void TwoPointMassesOnARod_MatchHandComputedTensor()
    {
        // 250 kg at x = +-3 m. Analytically diag(0, 2md^2, 2md^2) about the
        // combined centre — ZERO about the rod axis, which is exactly why
        // InertiaTensor is only semi-definite at construction.
        MassProperties rod = MassProperties.Combine(
            MassProperties.PointMass(250.0, new Vec3d(+3.0, 0.0, 0.0)),
            MassProperties.PointMass(250.0, new Vec3d(-3.0, 0.0, 0.0)));

        Assert.Equal(500.0, rod.MassKg);
        AssertMore.Equal(Vec3d.Zero, rod.CenterOfMass, 0.0);
        Assert.NotNull(rod.InertiaAboutCom);
        InertiaTensor t = rod.InertiaAboutCom.Value;
        Assert.Equal(0.0, t.Ixx);          // tools/make_attitude_reference.py
        Assert.Equal(4500.0, t.Iyy);       // tools/make_attitude_reference.py
        Assert.Equal(4500.0, t.Izz);       // tools/make_attitude_reference.py
        Assert.Equal(0.0, t.Ixy);
        Assert.Equal(0.0, t.Ixz);
        Assert.Equal(0.0, t.Iyz);
        Assert.False(t.IsInvertible);
    }

    [Fact]
    public void OffsetStack_MatchesOfflineReference()
    {
        // Three solid cylinders (axis +Z), one deliberately off-axis so the
        // parallel-axis theorem lights up a product of inertia. Values from
        // tools/make_attitude_reference.py.
        MassProperties stack = MassProperties.Combine([
            Cylinder(1200.0, new Vec3d(0.0, 0.0, 0.0), 1.8, 6.0),
            Cylinder(300.0, new Vec3d(0.0, 0.0, 5.0), 1.2, 3.0),
            Cylinder(45.0, new Vec3d(2.4, 0.0, -1.0), 0.6, 4.0),
        ]);

        Assert.Equal(1545.0, stack.MassKg);
        AssertMore.Equal(
            new Vec3d(0.06990291262135923, 0.0, 0.941747572815534),
            stack.CenterOfMass, 1e-12);

        InertiaTensor t = stack.InertiaAboutCom!.Value;
        Assert.Equal(11143.807281553398, t.Ixx, 1e-9);
        Assert.Equal(11395.457766990292, t.Iyy, 1e-9);
        Assert.Equal(2419.7504854368935, t.Izz, 1e-9);
        Assert.Equal(0.0, t.Ixy, 1e-12);
        Assert.Equal(-209.70873786407765, t.Ixz, 1e-9);
        Assert.Equal(0.0, t.Iyz, 1e-12);
        Assert.True(t.IsInvertible);
    }

    [Fact]
    public void Combine_SpanEqualsRepeatedPairwise_BitIdentical()
    {
        MassProperties[] parts = [
            Cylinder(1200.0, new Vec3d(0.0, 0.0, 0.0), 1.8, 6.0),
            Cylinder(300.0, new Vec3d(0.0, 0.0, 5.0), 1.2, 3.0),
            Cylinder(45.0, new Vec3d(2.4, 0.0, -1.0), 0.6, 4.0),
        ];
        MassProperties folded = MassProperties.Combine(parts);
        MassProperties pairwise = MassProperties.Combine(
            MassProperties.Combine(parts[0], parts[1]), parts[2]);

        Assert.Equal(pairwise, folded);   // record equality: componentwise doubles
    }

    [Fact]
    public void Combine_FoldsLeftToRight_AndNeverSorts()
    {
        // The engine does not reorder parts: whatever order comes in is the
        // order summed, so a game that keeps a stable part order gets a
        // bit-identical aggregate every run (Invariant 6 is the game's to keep
        // here). Pinned structurally rather than by hunting for an FP triple
        // that happens to differ — most do not.
        MassProperties[] parts = [
            MassProperties.PointMass(1e12, new Vec3d(1e-3, 0.0, 0.0)),
            MassProperties.PointMass(1e-3, new Vec3d(7.0, 0.0, 0.0)),
            MassProperties.PointMass(3.0, new Vec3d(-2.5, 1.0, 0.0)),
        ];

        Assert.Equal(
            MassProperties.Combine(MassProperties.Combine(parts[0], parts[1]), parts[2]),
            MassProperties.Combine(parts));
        Assert.Equal(
            MassProperties.Combine(MassProperties.Combine(parts[2], parts[1]), parts[0]),
            MassProperties.Combine([parts[2], parts[1], parts[0]]));
        Assert.Equal(MassProperties.Combine(parts), MassProperties.Combine(parts));
    }

    [Fact]
    public void CoincidentPointMasses_StayTensorless()
    {
        MassProperties merged = MassProperties.Combine(
            MassProperties.PointMass(10.0, new Vec3d(1.0, 2.0, 3.0)),
            MassProperties.PointMass(90.0, new Vec3d(1.0, 2.0, 3.0)));

        Assert.Null(merged.InertiaAboutCom);
        Assert.Equal(100.0, merged.MassKg);
        AssertMore.Equal(new Vec3d(1.0, 2.0, 3.0), merged.CenterOfMass, 1e-15);
    }

    [Fact]
    public void PointMass_HasNullTensor()
    {
        MassProperties p = MassProperties.PointMass(5.0, new Vec3d(1.0, 0.0, 0.0));
        Assert.Null(p.InertiaAboutCom);
    }

    [Fact]
    public void Part_RotatesTheTensorIntoTheVesselFrame()
    {
        // A part whose own frame is rolled 90 degrees about Z presents swapped
        // lateral moments to the vessel.
        var own = InertiaTensor.FromPrincipalMoments(100.0, 200.0, 300.0);
        MassProperties part = MassProperties.Part(
            50.0, Vec3d.Zero, QuatD.FromAxisAngle(Vec3d.UnitZ, Math.PI / 2.0), own);

        InertiaTensor t = part.InertiaAboutCom!.Value;
        Assert.Equal(200.0, t.Ixx, 1e-12);
        Assert.Equal(100.0, t.Iyy, 1e-12);
        Assert.Equal(300.0, t.Izz, 1e-12);
    }

    [Fact]
    public void Part_MountedAtAGeneralAngle_MatchesTheOfflineReference()
    {
        // Adversarial review, finding 3/4: the only rotated-part test used a
        // 90° turn about Z, a case that is bit-identical under transposing the
        // conjugation inside InertiaTensor.Rotated — so the game-facing
        // mounting API's frame direction was unpinned. This is the composed
        // act a builder actually performs: rotate the part's own tensor into
        // the vessel frame, THEN shift it by the parallel-axis theorem.
        //
        // Reference: tools/make_attitude_reference.py, "mounted part"
        // (stdlib Python — no SciPy on this machine).
        var own = InertiaTensor.FromPrincipalMoments(100.0, 200.0, 300.0);
        var offset = new Vec3d(0.4, -1.1, 2.0);
        var rotation = QuatD.FromAxisAngle(new Vec3d(1.0, 2.0, 3.0).Normalized(), 0.7);

        MassProperties part = MassProperties.Part(50.0, offset, rotation, own);

        // Part reports the tensor about the PART's centre; the reference is
        // about the vessel-frame origin, so shift it there to compare.
        InertiaTensor aboutOrigin = part.InertiaAboutCom!.Value.Shifted(50.0, -offset);

        Assert.Equal(414.98597100762356, aboutOrigin.Ixx, 1e-11);
        Assert.Equal(378.2467921455299, aboutOrigin.Iyy, 1e-11);
        Assert.Equal(343.76723684684646, aboutOrigin.Izz, 1e-11);
        Assert.Equal(23.817463857111036, aboutOrigin.Ixy, 1e-11);
        Assert.Equal(-19.13565958934531, aboutOrigin.Ixz, 1e-11);
        Assert.Equal(-119.63146889008422, aboutOrigin.Iyz, 1e-11);
    }

    [Fact]
    public void Part_PointMassStaysNull()
    {
        MassProperties part = MassProperties.Part(
            50.0, new Vec3d(1.0, 0.0, 0.0), QuatD.FromAxisAngle(Vec3d.UnitZ, 0.3), null);
        Assert.Null(part.InertiaAboutCom);
    }

    [Fact]
    public void Validate_RejectsBadMassAndCenter()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new MassProperties(0.0, Vec3d.Zero, null).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new MassProperties(-1.0, Vec3d.Zero, null).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new MassProperties(1.0, new Vec3d(double.NaN, 0, 0), null).Validate());
    }

    [Fact]
    public void CombineSpan_RejectsEmpty()
    {
        Assert.Throws<ArgumentException>(() => MassProperties.Combine([]));
    }

    /// <summary>A solid cylinder about its own centre, axis +Z:
    /// Ixx = Iyy = m(3r² + h²)/12, Izz = m r²/2.</summary>
    private static MassProperties Cylinder(double mass, in Vec3d center, double radius, double height)
    {
        double lateral = mass * (3.0 * radius * radius + height * height) / 12.0;
        return new MassProperties(mass, center,
            InertiaTensor.FromPrincipalMoments(lateral, lateral, mass * radius * radius / 2.0));
    }
}
