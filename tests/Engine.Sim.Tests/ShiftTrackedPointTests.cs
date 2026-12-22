using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public class ShiftTrackedPointTests
{
    private static (SimulationModeController Controller, Vessel Vessel) Spinning()
    {
        var system = StarSystem.LoadFromJson("""{ "name": "Rock", "mu": 3.5316e12, "radius": 600000 }""");
        var controller = new SimulationModeController(new SimClock(.02));
        var vessel = new Vessel("stack", system.Root, new(800000, 0, 0, 0, 0, 0, 0, 3.5316e12), 1000); controller.Register(vessel);
        controller.SetMassProperties(vessel, new MassProperties(1000, new(0, 5, 0), InertiaTensor.FromPrincipalMoments(4000, 500, 4000)));
        controller.SetAttitude(vessel, QuatD.FromAxisAngle(new Vec3d(1, 2, 3).Normalized(), 1.1), new(.3, .1, -.2));
        return (controller, vessel);
    }

    [Fact]
    public void PiecesOfASpinningBodyKeepTheirPlaceAndTogetherItsMomentum()
    {
        var (controller, vessel) = Spinning(); controller.SwitchToPhysics(vessel);
        Vec3d position = vessel.PhysicsPosition, velocity = vessel.PhysicsVelocity, spin = vessel.Orientation.Rotate(vessel.AngularVelocityBody);
        // 300 kg sits 7 m below the common centre of mass, so the other 700 kg sit 3 m above it.
        Vec3d low = new(0, -7, 0), high = new(0, 3, 0); QuatD r = vessel.Orientation;
        var piece = controller.Separate(vessel, "lower", 300, Vec3d.Zero, debrisProperties: new MassProperties(300, new(0, 1, 0), InertiaTensor.FromPrincipalMoments(100, 50, 100)));
        controller.ShiftTrackedPoint(piece, low); controller.ShiftTrackedPoint(vessel, high);

        Assert.Equal(0, (piece.PhysicsPosition - position - r.Rotate(low)).Length, 9);
        Assert.Equal(0, (piece.PhysicsVelocity - velocity - Vec3d.Cross(spin, r.Rotate(low))).Length, 12);
        Vec3d before = velocity * 1000, after = piece.PhysicsVelocity * 300 + vessel.PhysicsVelocity * 700;
        Assert.InRange((before - after).Length / before.Length, 0, 1e-14);
        // Interpolated drawing must not see a jump: both ends of the interval moved.
        Assert.Equal(0, (vessel.InterpolatedPhysicsPosition(0) - vessel.InterpolatedPhysicsPosition(1)).Length, 9);
    }

    [Fact]
    public void OnlyIntegratedVesselsAndSaneOffsetsAreAccepted()
    {
        var (controller, vessel) = Spinning();
        Assert.Throws<InvalidOperationException>(() => controller.ShiftTrackedPoint(vessel, Vec3d.UnitX));
        controller.SwitchToPhysics(vessel);
        Assert.Throws<ArgumentOutOfRangeException>(() => controller.ShiftTrackedPoint(vessel, new(double.NaN, 0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => controller.ShiftTrackedPoint(vessel, new(20000, 0, 0)));
    }
}
