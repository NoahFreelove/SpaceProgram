using System;
using System.Linq;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Vessels landed on top of other vessels.</summary>
public class RestingTests
{
    private const string World = """{ "name": "Home", "mu": 3.986004418e14, "radius": 6.371e6, "rotation": { "period": 86164, "epochAngle": 0.4, "epoch": 0 } }""";

    /// <summary>A tower on the ground, a crate ten metres up on it, and a hat two metres above that.</summary>
    private static (StarSystem System, SimClock Clock, SimulationModeController Controller, BodyStateController Bodies, Vessel Tower, Vessel Crate, Vessel Hat) Stack()
    {
        var system = StarSystem.LoadFromJson(World); var body = system.Root; var clock = new SimClock(.02); var controller = new SimulationModeController(clock); var bodies = new BodyStateController(system, clock, controller, 1);
        Vessel Drop(string name, double height)
        {
            Vec3d at = new(body.Radius + height, 0, 0);
            var v = new Vessel(name, body, OrbitalMechanics.FromStateVectors(at, Vec3d.Cross(body.Rotation!.Value.AngularVelocity, at) + new Vec3d(-.01, 1e-6, 0), body.GravitationalParameter, clock.CurrentSeconds), 1000); controller.Register(v);
            controller.SetMassProperties(v, new MassProperties(1000, new(0, 1, 0), InertiaTensor.FromPrincipalMoments(500, 400, 500)));
            controller.SetGroundContactPoints(v, [Vec3d.Zero]); if (v.Mode != VesselMode.Physics) controller.SwitchToPhysics(v); controller.SetAttitude(v, QuatD.FromToRotation(Vec3d.UnitY, Vec3d.UnitX), Vec3d.Zero); return v;
        }
        var tower = Drop("tower", 1.0001); for (int i = 0; i < 100 && tower.Mode != VesselMode.Landed; i++) controller.Advance(1); Assert.Equal(VesselMode.Landed, tower.Mode);
        var crate = Drop("crate", 11); controller.SettleOn(crate, [tower], .5); var hat = Drop("hat", 13); controller.SettleOn(hat, [crate], .25);
        return (system, clock, controller, bodies, tower, crate, hat);
    }
    private static double Height(Vessel v, SimClock clock) => v.ParentRelativeState(clock.CurrentSeconds).Position.Length - v.Parent.Radius;

    [Fact]
    public void ItIsHeldWhereItIsAndGoesRoundWithTheGround()
    {
        var (_, clock, controller, _, _, crate, _) = Stack(); Assert.Equal(VesselMode.Landed, crate.Mode); Assert.Equal(.5, crate.TouchdownSpeed); double height = Height(crate, clock); Assert.InRange(height, 10.99, 11.001);
        Vec3d place = crate.LandedBodyFixedPosition; controller.Advance(50 * 86400 * 30L); Assert.Equal(place, crate.LandedBodyFixedPosition); Assert.Equal(height, Height(crate, clock), 6);
        // Contact points and fuel that moves about do not set it on the ground.
        controller.SetGroundContactPoints(crate, [new(0, -1, 0)]); controller.SetGroundContactPoints(crate, []); Assert.Equal(place, crate.LandedBodyFixedPosition);
        controller.SetMassProperties(crate, new MassProperties(900, new(0, 1.5, 0), InertiaTensor.FromPrincipalMoments(500, 400, 500))); Assert.Equal(height + .5, Height(crate, clock), 6); Assert.Single(crate.RestsOn);
    }

    [Theory, InlineData("removed"), InlineData("takes off"), InlineData("turned")]
    public void EverythingAboveFallsWhenOneGoes(string how)
    {
        var (_, clock, controller, _, tower, crate, hat) = Stack();
        if (how == "removed") controller.Remove(tower); else if (how == "takes off") controller.SwitchToPhysics(tower); else controller.SetAttitude(tower, QuatD.Identity, Vec3d.Zero);
        Assert.Equal((VesselMode.Physics, VesselMode.Physics), (crate.Mode, hat.Mode)); Assert.Empty(crate.RestsOn); Assert.Empty(hat.RestsOn);
        for (int i = 0; i < 200; i++) controller.Advance(1);
        Assert.Equal((VesselMode.Landed, VesselMode.Landed), (crate.Mode, hat.Mode)); Assert.InRange(Height(crate, clock), .9, 1.1); Assert.True(crate.TouchdownSpeed > 10);
    }

    [Fact]
    public void OnlyWhatIsAboveFalls()
    {
        var (_, _, controller, _, tower, crate, hat) = Stack(); controller.SwitchToPhysics(hat); Assert.Equal((VesselMode.Landed, VesselMode.Landed), (tower.Mode, crate.Mode));
        // The weight of what is below may change without anybody noticing.
        controller.SettleOn(hat, [crate, tower], 0); controller.SetMassProperties(tower, new MassProperties(700, new(0, 1, 0), InertiaTensor.FromPrincipalMoments(400, 300, 400))); Assert.Equal(VesselMode.Landed, crate.Mode);
        Assert.Throws<InvalidOperationException>(() => controller.SettleOn(crate, [tower], 0)); controller.SwitchToPhysics(crate); Assert.Equal(VesselMode.Physics, hat.Mode);
        Assert.Throws<InvalidOperationException>(() => controller.SettleOn(hat, [crate], 0)); Assert.Throws<ArgumentException>(() => controller.SettleOn(hat, [], 0));
    }

    /// <summary>Over the surface and no higher or lower; what lies on it is left behind and falls.</summary>
    [Fact]
    public void WhatDriftsKeepsItsHeight()
    {
        var (_, clock, controller, _, tower, crate, hat) = Stack(); double height = Height(tower, clock); Vec3d at = tower.ParentRelativeState(clock.CurrentSeconds).Position, up = at.Normalized(), side = Vec3d.Cross(Vec3d.UnitY, up).Normalized(); QuatD turned = tower.ParentRelativeAttitude(clock.CurrentSeconds).Orientation;
        controller.Drift(tower, side * 3 + up * 40); Vec3d moved = tower.ParentRelativeState(clock.CurrentSeconds).Position - at; Assert.InRange(Vec3d.Dot(moved, side), 2.999, 3.001); Assert.Equal(height, Height(tower, clock), 5); Assert.Equal(VesselMode.Landed, tower.Mode);
        QuatD now = tower.ParentRelativeAttitude(clock.CurrentSeconds).Orientation; Assert.True((now.Rotate(Vec3d.UnitY) - turned.Rotate(Vec3d.UnitY)).Length < 1e-9); Assert.Equal((VesselMode.Physics, VesselMode.Physics), (crate.Mode, hat.Mode));
        Assert.Throws<InvalidOperationException>(() => controller.Drift(crate, side)); Assert.Throws<ArgumentOutOfRangeException>(() => controller.Drift(tower, side * 101)); Assert.Throws<ArgumentOutOfRangeException>(() => controller.Drift(tower, new(double.NaN, 0, 0)));
        (_, clock, controller, _, _, crate, hat) = Stack(); Assert.Throws<InvalidOperationException>(() => controller.Drift(crate, side)); Assert.Equal((VesselMode.Landed, VesselMode.Landed), (crate.Mode, hat.Mode));
    }

    [Fact]
    public void GroundThatSinksTakesTheWholePileAlong()
    {
        var (system, clock, controller, bodies, tower, crate, hat) = Stack(); double[] before = [Height(tower, clock), Height(crate, clock), Height(hat, clock)];
        bodies.AddCrater(system.Root, new Crater(tower.LandedBodyFixedPosition.Normalized(), 2000, 300, 50)); double sunk = before[0] - Height(tower, clock);
        Assert.True(sunk > 100, $"{sunk} m"); Assert.Equal(before[1] - sunk, Height(crate, clock), 6); Assert.Equal(before[2] - sunk, Height(hat, clock), 6); Assert.Single(crate.RestsOn); Assert.Single(hat.RestsOn);
        _ = controller;
    }

    [Fact]
    public void ASaveKeepsWhatLiesOnWhat()
    {
        var (system, clock, controller, bodies, _, _, _) = Stack(); string save = SaveGame.Save(system, clock, controller, bodies); var loaded = SaveGame.Load(save);
        Assert.Equal(save, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController)); Assert.Equal("crate", loaded.Controller.Vessels.Single(v => v.Name == "hat").RestsOn.Single().Name);
        // A save that somebody took the tower out of, or tied into a knot, lets go of the rest.
        foreach (string broken in new[] { save.Replace("\"RestsOn\": [\n        \"tower\"\n      ]", "\"RestsOn\": [\"nobody\"]"), save.Replace("\"RestsOn\": [\n        \"tower\"\n      ]", "\"RestsOn\": [\"hat\"]") })
        { Assert.NotEqual(save, broken); Assert.Equal(["tower"], SaveGame.Load(broken).Controller.Vessels.Where(v => v.Mode == VesselMode.Landed).Select(v => v.Name)); }
    }
}
