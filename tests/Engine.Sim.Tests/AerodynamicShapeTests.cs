using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public class AerodynamicShapeTests
{
    private const string World = """
        { "name": "Terra", "mu": 3.5316e12, "radius": 600000, "physicsAltitude": 80000,
          "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 5000, "topAltitude": 70000, "composition": "air" } }
        """;

    private static readonly AerodynamicShape Dart = new(.2, .9, 6, 8, 8, Vec3d.Zero, new(0, -.5, 0), new(0, -2, 0), 40, 5, 0, Vec3d.Zero);

    private static (SimulationModeController Controller, Vessel Vessel, StarSystem System, SimClock Clock) Falling(AerodynamicShape? shape, double tilt, double mass = 1000)
    {
        var system = StarSystem.LoadFromJson(World); var clock = new SimClock(.02); var controller = new SimulationModeController(clock);
        var position = new Vec3d(612000, 0, 0); var velocity = new Vec3d(400, 0, 0);
        var vessel = new Vessel("dart", system.Root, OrbitalMechanics.FromStateVectors(position, velocity + Vec3d.UnitY, system.Root.GravitationalParameter, 0), mass) { Aerodynamics = shape };
        controller.Register(vessel);
        controller.SetMassProperties(vessel, new MassProperties(mass, Vec3d.Zero, InertiaTensor.FromPrincipalMoments(mass * 2, mass * .3, mass * 2)));
        // Nose along +X (the direction of travel), tilted about Z.
        controller.SetAttitude(vessel, QuatD.FromAxisAngle(Vec3d.UnitZ, -Math.PI / 2 + tilt), Vec3d.Zero);
        controller.SwitchToPhysics(vessel);
        return (controller, vessel, system, clock);
    }
    private static double AngleOfAttack(Vessel v) =>
        Math.Acos(Math.Clamp(Vec3d.Dot(v.Orientation.Rotate(Vec3d.UnitY), v.PhysicsVelocity.Normalized()), -1, 1));

    [Fact]
    public void LiftBehindTheCentreOfMassWeathercocksAndSettles()
    {
        var (controller, vessel, _, _) = Falling(Dart, .2);
        double late = 0;
        for (int i = 0; i < 1000; i++) { controller.Advance(1); if (i > 800) late = Math.Max(late, AngleOfAttack(vessel)); }
        Assert.InRange(late, 0, .04); // trails a curving flight path slightly
    }

    [Fact]
    public void LiftAheadOfTheCentreOfMassFlipsTheCraft()
    {
        var (controller, vessel, _, _) = Falling(Dart with { LiftCenter = new(0, 2, 0), CrossflowCenter = new(0, .5, 0) }, .02);
        double worst = 0;
        for (int i = 0; i < 500; i++) { controller.Advance(1); worst = Math.Max(worst, AngleOfAttack(vessel)); }
        Assert.True(worst > 2, $"worst angle {worst}");
    }

    [Fact]
    public void AStiffTinyCraftStaysBoundedAtTheFixedStep()
    {
        // Natural frequency about 45 rad/s: 0.9 rad of phase per tick.
        var (controller, vessel, _, _) = Falling(Dart with { LiftSlopeX = 5, LiftSlopeZ = 5, PitchDamping = 0 }, .1, 20);
        for (int i = 0; i < 200; i++) controller.Advance(10);
        Assert.InRange(vessel.AngularVelocityBody.Length, 0, 10);
        Assert.InRange(AngleOfAttack(vessel), 0, .2);
    }

    [Fact]
    public void ATrailingDeviceHangsTheCraftBeneathIt()
    {
        var (controller, vessel, _, _) = Falling(Dart with { LiftSlopeX = 0, LiftSlopeZ = 0, TrailingArea = 60, TrailingPoint = new(0, 2, 0) }, .3);
        for (int i = 0; i < 6000 && vessel.Mode == VesselMode.Physics; i++) controller.Advance(1);
        Assert.True(vessel.PhysicsVelocity.Length < 45, $"speed {vessel.PhysicsVelocity.Length}");
        Assert.InRange(AngleOfAttack(vessel), Math.PI - .1, Math.PI);
    }

    [Fact]
    public void ShapeSurvivesSaveAndIsAbsentFromTextWhenUnset()
    {
        var (controller, vessel, system, clock) = Falling(Dart, .2);
        for (int i = 0; i < 50; i++) controller.Advance(1);
        string saved = SaveGame.Save(system, clock, controller, new BodyStateController(system, clock, controller, 1));
        var loaded = SaveGame.Load(saved);
        Assert.Equal(Dart, loaded.Controller.Vessels.Single().Aerodynamics);
        loaded.Controller.Advance(40); controller.Advance(40);
        Assert.Equal(vessel.PhysicsPosition, loaded.Controller.Vessels.Single().PhysicsPosition);
        Assert.Equal(vessel.Orientation, loaded.Controller.Vessels.Single().Orientation);
        var (plain, _, s2, c2) = Falling(null, 0);
        Assert.DoesNotContain("Aerodynamics", SaveGame.Save(s2, c2, plain, new BodyStateController(s2, c2, plain, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => vessel.Aerodynamics = Dart with { ForwardArea = -1 });
    }
}
