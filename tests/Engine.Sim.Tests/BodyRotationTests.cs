using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 7: analytic body spin — acceptance (f) surface speed and
/// the Invariant-5 discipline (θ from multiply-add, never accumulated).</summary>
public class BodyRotationTests
{
    private static BodyRotation TerraLike(double period = 86164.0) =>
        new(period, 0.0, Vec3d.UnitY, 0.0);

    [Fact]
    public void EquatorialSurfaceSpeed_Is_TwoPiROverT()
    {
        // Acceptance (f): 2πR/T to 1e-12 relative.
        const double radius = 6.371e6;
        const double period = 86164.0;
        BodyRotation rotation = TerraLike(period);

        Vec3d surfacePoint = new(radius, 0.0, 0.0);   // on the equator (+Y spin)
        double speed = rotation.SurfaceVelocityAt(surfacePoint).Length;
        double expected = 2.0 * Math.PI * radius / period;
        Assert.True(Math.Abs(speed - expected) <= 1e-12 * expected,
            $"surface speed {speed} vs 2piR/T {expected}");
    }

    /// <summary>Maps, terrain and latitude take the body-fixed +Y for the pole. It has to be the pole the body turns about.</summary>
    [Theory]
    [InlineData(-0.10569003670618683, 0.9510565162951536, -0.2903809893115787)]   // Rust in content/core
    [InlineData(-0.758589351257642, 0.13917310096006547, 0.6365320448552998)]    // Sable
    [InlineData(0.0, -1.0, 0.0)]
    public void ATiltedBodyTurnsAboutThePoleOfItsOwnMap(double x, double y, double z)
    {
        var axis = new Vec3d(x, y, z).Normalized(); var rotation = new BodyRotation(30000.0, 0.4, axis, 0.0);
        foreach (double t in new[] { 0.0, 7000.0, 1e9 })
        {
            Assert.True((rotation.ToParentRelative(Vec3d.UnitY, t) - axis).Length < 1e-12);
            Vec3d point = new Vec3d(0.3, 0.5, -0.8).Normalized() * 1e6; double height = Vec3d.Dot(rotation.ToParentRelative(point, t), axis);
            Assert.Equal(point.Y, height, 1e-5); Assert.True((rotation.ToBodyFixed(rotation.ToParentRelative(point, t), t) - point).Length < 1e-6);
            // The map moves as the surface does.
            Vec3d moved = (rotation.ToParentRelative(point, t + 0.5) - rotation.ToParentRelative(point, t - 0.5)); Vec3d expected = rotation.SurfaceVelocityAt(rotation.ToParentRelative(point, t));
            Assert.True((moved - expected).Length < 1e-4 * expected.Length);
        }
    }

    /// <summary>An upright body keeps the exact bits it always had.</summary>
    [Fact]
    public void AnUprightBodyIsUntouchedByTheTilt()
    {
        var rotation = new BodyRotation(21600.0, 1.25, Vec3d.UnitY, 10.0);
        foreach (double t in new[] { 0.0, 1234.5, 3.2e9 }) Assert.Equal(QuatD.FromAxisAngle(Vec3d.UnitY, rotation.AngleAt(t)), rotation.OrientationAt(t));
    }

    [Fact]
    public void PoleHasZeroSurfaceVelocity()
    {
        BodyRotation rotation = TerraLike();
        Assert.Equal(0.0, rotation.SurfaceVelocityAt(new Vec3d(0.0, 1e6, 0.0)).Length);
    }

    [Fact]
    public void Angle_IsAnalytic_NoAccumulation()
    {
        // 100 simulated years in one evaluation must equal the closed form
        // exactly — there is nothing to accumulate (Invariant 5).
        BodyRotation rotation = new(86164.0, 1.25, Vec3d.UnitY, 10.0);
        double t = 10.0 + 100.0 * 365.25 * 86400.0;
        double expected = 1.25 + 2.0 * Math.PI * (t - 10.0) / 86164.0;
        Assert.Equal(expected, rotation.AngleAt(t));
    }

    [Fact]
    public void RetrogradeSpin_ReversesSurfaceVelocity()
    {
        BodyRotation prograde = TerraLike(86164.0);
        BodyRotation retrograde = TerraLike(-86164.0);
        Vec3d point = new(6.371e6, 0.0, 0.0);
        Vec3d forward = prograde.SurfaceVelocityAt(point);
        Vec3d backward = retrograde.SurfaceVelocityAt(point);
        Assert.Equal(forward.X, -backward.X, 12);
        Assert.Equal(forward.Y, -backward.Y, 12);
        Assert.Equal(forward.Z, -backward.Z, 12);
    }

    [Fact]
    public void BodyFixed_RoundTrips_AndRidesTheSpin()
    {
        // A body-fixed point converted at two times differs by exactly the
        // spin rotation; converting back recovers the original.
        BodyRotation rotation = new(3600.0, 0.4, Vec3d.UnitY, 0.0);
        Vec3d bodyFixed = new(5e6, 1e6, -2e6);

        Vec3d atT1 = rotation.ToParentRelative(bodyFixed, 100.0);
        Vec3d roundTrip = rotation.ToBodyFixed(atT1, 100.0);
        Assert.True((roundTrip - bodyFixed).Length <= 1e-9 * bodyFixed.Length);

        // Radius and Y (spin-axis component) are invariant under the spin.
        Vec3d atT2 = rotation.ToParentRelative(bodyFixed, 1000.0);
        Assert.True(Math.Abs(atT1.Length - atT2.Length) <= 1e-9 * atT1.Length);
        Assert.True(Math.Abs(atT1.Y - atT2.Y) <= 1e-9 * Math.Abs(atT1.Y) + 1e-12);

        // Quarter turn: t = T/4 from t0 with theta0=0 rotates +X to -Z
        // for a +Y axis (right-handed).
        BodyRotation quarter = new(3600.0, 0.0, Vec3d.UnitY, 0.0);
        Vec3d rotated = quarter.ToParentRelative(new Vec3d(1.0, 0.0, 0.0), 900.0);
        Assert.True(Math.Abs(rotated.X) < 1e-12 && Math.Abs(rotated.Z + 1.0) < 1e-12,
            $"quarter turn gave ({rotated.X}, {rotated.Y}, {rotated.Z})");
    }

    [Fact]
    public void TiltedAxis_KeepsAxisComponentInvariant()
    {
        Vec3d axis = new Vec3d(0.3, 0.9, -0.2).Normalized();
        BodyRotation rotation = new(7200.0, 0.0, axis, 0.0);
        Vec3d point = new(1e6, 2e6, 3e6);
        // Both in the parent's frame: until §84 this took the body-fixed point itself for the first one.
        double axisComponentBefore = Vec3d.Dot(rotation.ToParentRelative(point, 0.0), axis);
        Vec3d moved = rotation.ToParentRelative(point, 12345.0);
        double axisComponentAfter = Vec3d.Dot(moved, axis);
        Assert.True(Math.Abs(axisComponentBefore - axisComponentAfter)
                    <= 1e-9 * Math.Abs(axisComponentBefore));
    }

    [Fact]
    public void Validate_RejectsBadRotations()
    {
        Assert.Throws<ArgumentException>(() =>
            new BodyRotation(0.0, 0.0, Vec3d.UnitY, 0.0).Validate());
        Assert.Throws<ArgumentException>(() =>
            new BodyRotation(double.PositiveInfinity, 0.0, Vec3d.UnitY, 0.0).Validate());
        Assert.Throws<ArgumentException>(() =>
            new BodyRotation(3600.0, double.NaN, Vec3d.UnitY, 0.0).Validate());
        Assert.Throws<ArgumentException>(() =>
            new BodyRotation(3600.0, 0.0, new Vec3d(1.0, 1.0, 0.0), 0.0).Validate());
    }
}
