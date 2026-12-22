using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Two vessels pushing each other, joining and coming apart: what may never change is their common momentum.</summary>
public class VesselPairTests
{
    private const double Mu = 3.986004418e14;
    /// <summary>Relative. Positions are around 7e6 m and velocities 8e3 m/s, so one rounding is worth some 1e-9 m and 1e-12 m/s.</summary>
    private const double Tolerance = 1e-9;

    private static (SimulationModeController Controller, Vessel A, Vessel B) Pair(Vec3d offset, Vec3d drift, Vec3d spinA, Vec3d spinB)
    {
        var body = StarSystem.LoadFromJson("""{ "name": "Home", "mu": 3.986004418e14, "radius": 6.371e6 }""")["Home"]; var clock = new SimClock(.02); var controller = new SimulationModeController(clock);
        Vessel Make(string name, double mass, InertiaTensor inertia, QuatD attitude, Vec3d spin)
        {
            var v = new Vessel(name, body, new(6.8e6, 0, .3, .2, 0, .5, 0, Mu), mass); controller.Register(v);
            controller.SetMassProperties(v, new MassProperties(mass, new(0, 2, 0), inertia)); controller.SwitchToPhysics(v); controller.SetAttitude(v, attitude, spin); return v;
        }
        var a = Make("A", 4200, InertiaTensor.FromComponents(9000, 2600, 8800, 120, -40, 65), QuatD.FromAxisAngle(new Vec3d(.3, .8, -.1).Normalized(), .9), spinA);
        var b = Make("B", 1350, InertiaTensor.FromComponents(1500, 700, 1450, -20, 15, 5), QuatD.FromAxisAngle(new Vec3d(-.5, .2, .6).Normalized(), 2.1), spinB);
        controller.MoveApart(b, a, offset);
        // An exchange cannot give the pair a relative velocity without spinning it, so aim it at each centre in turn.
        controller.Push(b, null, drift * b.MassKg, b.PhysicsPosition);
        return (controller, a, b);
    }

    private static (Vec3d Center, Vec3d Velocity, Vec3d Momentum) Sum(params Vessel[] vessels)
    {
        double mass = 0; Vec3d origin = vessels[0].PhysicsPosition, flow = vessels[0].PhysicsVelocity, c = Vec3d.Zero, u = Vec3d.Zero, l = Vec3d.Zero;
        foreach (var v in vessels) { mass += v.MassKg; c += (v.PhysicsPosition - origin) * v.MassKg; u += (v.PhysicsVelocity - flow) * v.MassKg; }
        c /= mass; u /= mass;
        foreach (var v in vessels) l += Vec3d.Cross(v.PhysicsPosition - origin - c, v.PhysicsVelocity - flow - u) * v.MassKg + v.Orientation.Rotate(v.Inertia!.Value.Multiply(v.AngularVelocityBody));
        return (origin + c, flow + u, l);
    }
    private static void Same(Vec3d expected, Vec3d actual, double scale, string what) =>
        Assert.True((expected - actual).Length <= Tolerance * scale, $"{what}: {expected} became {actual}, off by {(expected - actual).Length / scale:E2}");

    [Fact]
    public void APushChangesNeitherTheMomentumNorTheSpinOfThePair()
    {
        var (controller, a, b) = Pair(new(3, 5, -2), new(.2, -.4, .1), new(.02, .3, -.01), new(-.2, .05, .1)); var before = Sum(a, b);
        controller.Push(a, b, new(900, -300, 1200), a.PhysicsPosition + new Vec3d(1, 2, -1), new(50, -20, 400));
        var after = Sum(a, b);
        Assert.True((a.PhysicsVelocity - b.PhysicsVelocity).Length > .1);
        Same(before.Velocity, after.Velocity, 1, "velocity"); Same(before.Momentum, after.Momentum, before.Momentum.Length, "angular momentum");
    }

    [Fact]
    public void MovingTwoHullsApartLeavesTheirCommonCentreAlone()
    {
        var (controller, a, b) = Pair(new(3, 5, -2), Vec3d.Zero, Vec3d.Zero, Vec3d.Zero); var before = Sum(a, b); Vec3d gap = b.PhysicsPosition - a.PhysicsPosition;
        controller.MoveApart(b, a, new(0, .25, 0)); var after = Sum(a, b);
        Same(before.Center, after.Center, 1, "centre"); Same(gap + new Vec3d(0, .25, 0), b.PhysicsPosition - a.PhysicsPosition, 1, "gap");
    }

    [Fact]
    public void JoiningAndPartingConserveLinearAndAngularMomentum()
    {
        var (controller, a, b) = Pair(new(.4, 6.5, -.3), new(.05, -.3, .02), new(.02, .1, -.01), new(-.03, .05, .04)); var before = Sum(a, b);
        double mass = a.MassKg + b.MassKg, share = b.MassKg / mass; QuatD turn = (a.Orientation.Conjugate() * b.Orientation).Normalized();
        Vec3d gap = a.Orientation.Conjugate().Rotate(b.PhysicsPosition - a.PhysicsPosition), center = a.CenterOfMass + gap * share;
        InertiaTensor own = a.Inertia!.Value, other = b.Inertia!.Value;
        var joined = new MassProperties(mass, center, own.Shifted(a.MassKg, gap * -share) + other.Rotated(turn).Shifted(b.MassKg, gap * (1 - share)));
        controller.Join(a, b, joined);
        Assert.Equal([a], controller.Vessels); var one = Sum(a);
        Same(before.Center, one.Center, 1, "centre"); Same(before.Velocity, one.Velocity, 1, "velocity"); Same(before.Momentum, one.Momentum, before.Momentum.Length, "angular momentum");

        var again = controller.Separate(a, "B", 1350, Vec3d.Zero, 0, 3000, new MassProperties(1350, new(0, 2, 0), other));
        controller.ShiftTrackedPoint(again, gap * (1 - share)); Vec3d spin = a.AngularVelocityBody;
        controller.ShiftTrackedPoint(a, gap * -share); controller.SetMassProperties(a, new MassProperties(4200, new(0, 2, 0), own));
        controller.SetAttitude(again, a.Orientation * turn, turn.Conjugate().Rotate(spin));
        var two = Sum(a, again);
        Same(before.Center, two.Center, 1, "centre after"); Same(before.Velocity, two.Velocity, 1, "velocity after"); Same(before.Momentum, two.Momentum, before.Momentum.Length, "angular momentum after");
        Same(gap, a.Orientation.Conjugate().Rotate(again.PhysicsPosition - a.PhysicsPosition), 1, "gap after");
    }

    [Fact]
    public void ImpossiblePairsAreRefused()
    {
        var (controller, a, b) = Pair(new(0, 8, 0), Vec3d.Zero, Vec3d.Zero, Vec3d.Zero);
        Assert.Throws<ArgumentException>(() => controller.Join(a, b, new MassProperties(9999, Vec3d.Zero, a.Inertia)));
        Assert.Throws<ArgumentException>(() => controller.Join(a, b, new MassProperties(a.MassKg + b.MassKg, Vec3d.Zero, null)));
        Assert.Throws<ArgumentException>(() => controller.Push(a, a, Vec3d.UnitX, a.PhysicsPosition));
        Assert.Throws<ArgumentOutOfRangeException>(() => controller.Push(a, b, new(double.NaN, 0, 0), a.PhysicsPosition));
        controller.SwitchToRails(b);
        Assert.Throws<InvalidOperationException>(() => controller.Push(a, b, Vec3d.UnitX, a.PhysicsPosition));
    }
}
