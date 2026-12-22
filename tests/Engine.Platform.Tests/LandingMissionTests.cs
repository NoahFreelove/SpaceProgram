using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Demo.Sandbox;
using Engine.Core;
using Engine.Sim;
using Xunit;
namespace Engine.Platform.Tests;
public class LandingMissionTests
{
    private static SandboxSession Lander(FlightStart start, PartSize size = PartSize.S)
    {
        var catalog = SandboxSession.LoadCatalog();
        return new(start, blueprint: catalog.Starter(size).WithLandingGear(catalog));
    }
    internal static double Clearance(SandboxSession f)
    {
        var v = f.Ship; double t = f.Clock.CurrentSeconds;
        var state = v.ParentRelativeState(t); var q = v.ParentRelativeAttitude(t).Orientation;
        return v.GroundContactPoints.Min(p => {
            var world = state.Position + q.Rotate(p - v.CenterOfMass);
            return world.Length - v.Parent.SurfaceRadiusAt(v.Parent.Rotation?.ToBodyFixed(world, t) ?? world);
        });
    }
    [Theory]
    [InlineData(PartSize.XS)] [InlineData(PartSize.S)] [InlineData(PartSize.M)] [InlineData(PartSize.L)] [InlineData(PartSize.XL)]
    public void LandingAssistActuallyBrakesAndLandsOnDeployedFeet(PartSize size)
    {
        var f = Lander(FlightStart.Landing, size); f.LandingAssist = true;
        double fuel = f.Fuel;
        for (int i = 0; i < 10000 && f.Ship.Mode != VesselMode.Landed; i++) f.Tick();
        Assert.Equal(VesselMode.Landed, f.Ship.Mode);
        Assert.Equal(CraftCondition.Intact, f.Condition);
        Assert.InRange(f.Ship.TouchdownSpeed, 0, 8);
        Assert.True(f.Fuel < fuel);
        Assert.InRange(Clearance(f), -1e-7, 1e-7);
        Assert.Equal(f.Save(), SandboxSession.Load(f.Save()).Save());
    }
    [Fact]
    public void GearToggleAndTiltReseatActualFootprintAndSurviveWarp()
    {
        var f = Lander(FlightStart.Surface); double deployed = f.Altitude;
        Assert.True(f.ToggleGear()); Assert.True(f.Altitude < deployed);
        Assert.InRange(Clearance(f), -1e-7, 1e-7);
        var q = f.Ship.ParentRelativeAttitude(f.Clock.CurrentSeconds).Orientation;
        f.Controller.SetAttitude(f.Ship, q * QuatD.FromYawPitchRoll(0, 0, Math.PI / 2), Vec3d.Zero);
        Assert.InRange(Clearance(f), -1e-7, 1e-7);
        var saved = f.Save(); var copy = SandboxSession.Load(saved); Assert.Equal(saved, copy.Save());
        f.RequestedWarp = copy.RequestedWarp = 1000000; f.Tick(); copy.Tick();
        Assert.Equal(f.Save(), copy.Save()); Assert.InRange(Clearance(f), -1e-6, 1e-6);
    }
    [Fact]
    public void UnbrakedImpactPersistsWreckAndPreventsThrust()
    {
        var f = Lander(FlightStart.Landing);
        for (int i = 0; i < 5000 && f.Ship.Mode != VesselMode.Landed; i++) f.Tick();
        Assert.Equal(CraftCondition.Wrecked, f.Condition);
        f = SandboxSession.Load(f.Save()); double fuel = f.Fuel;
        f.Throttle = 1; f.Tick();
        Assert.Equal(0, f.Throttle); Assert.Equal(fuel, f.Fuel); Assert.False(f.Stage());
    }
    [Fact]
    public void PressureCurveUsesEffectiveExhaustForFuelAndDefaultsPreserveOldDefinitions()
    {
        var f = Lander(FlightStart.Orbit);
        var state = f.Craft.State with { Engines = f.Craft.State.Engines.Select(e => e with { Throttle = 1 }).ToArray() };
        var vacuum = f.Craft.Assembly.PlanBurn(state, .02, 0);
        var sea = f.Craft.Assembly.PlanBurn(state, .02, 1);
        var middle = f.Craft.Assembly.PlanBurn(state, .02, .5);
        Assert.True(sea.Engines[0].MaxThrustNewtons < vacuum.Engines[0].MaxThrustNewtons);
        Assert.Equal((sea.Engines[0].MaxThrustNewtons + vacuum.Engines[0].MaxThrustNewtons) / 2, middle.Engines[0].MaxThrustNewtons, 8);
        double debit = state.Tanks.Sum(t => t.MassKg) - sea.AfterTick.Tanks.Sum(t => t.MassKg);
        Assert.Equal(sea.Engines[0].MaxThrustNewtons / sea.Engines[0].ExhaustVelocity * .02, debit, 9);
        Assert.Throws<InvalidDataException>(() => f.Craft.Assembly.PlanBurn(state, .02, double.NaN));
        var legacy = f.Craft.Assembly.Blueprint with { Definitions = f.Craft.Assembly.Blueprint.Definitions.Select(d => d with { SeaLevelThrustFactor = 1, SeaLevelExhaustFactor = 1 }).ToArray() };
        var assembly = CraftAssembly.Compile(legacy);
        Assert.Equal(assembly.PlanBurn(state, .02).Engines, assembly.PlanBurn(state, .02, 1).Engines);
    }
    [Fact]
    public void InvalidFootprintRejectedWithoutMutationAndV10Migrates()
    {
        var f = Lander(FlightStart.Surface); var save = f.Save();
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Controller.SetGroundContactPoints(f.Ship, [new(double.NaN, 0, 0)]));
        Assert.Equal(save, f.Save());
        var root = JsonNode.Parse(save)!; var world = JsonNode.Parse(root["World"]!.GetValue<string>())!;
        root["Version"] = 3; world["Version"] = 10;
        foreach (var vessel in world["Vessels"]!.AsArray()) vessel!.AsObject().Remove("GroundContactPoints");
        root["World"] = world.ToJsonString();
        var migrated = SandboxSession.Load(root.ToJsonString());
        Assert.NotEmpty(migrated.Ship.GroundContactPoints);
        Assert.InRange(Clearance(migrated), -1e-6, 1e-6);
    }
    [Fact]
    public void MissionCannotStartInOrbitAndProgressSurvivesReload()
    {
        Assert.Throws<InvalidOperationException>(() => Lander(FlightStart.Orbit).BeginMission());
        var f = Lander(FlightStart.Surface); f.BeginMission(); f.Throttle = 1;
        for (int i = 0; i < 500; i++) f.Tick();
        Assert.Equal(MissionPhase.Orbit, f.Mission!.Phase);
        Assert.Equal(f.Save(), SandboxSession.Load(f.Save()).Save());
    }
    [Fact]
    public void CraterAndComChangeReseatFootprintWithoutDroppingPose()
    {
        var f = Lander(FlightStart.Surface);
        var direction = f.Ship.LandedBodyFixedPosition.Normalized();
        var orientation = f.Ship.LandedBodyFixedOrientation;
        f.Bodies.AddCrater(f.Ship.Parent, new Crater(direction, 6000, 800, 200));
        Assert.InRange(Clearance(f), -1e-7, 1e-7);
        Assert.Equal(orientation, f.Ship.LandedBodyFixedOrientation);
        var mass = f.Craft.MassAt(f.Ship.MassKg);
        f.Controller.SetMassProperties(f.Ship, mass with { CenterOfMass = mass.CenterOfMass + Vec3d.UnitY });
        Assert.InRange(Clearance(f), -1e-7, 1e-7);
        f.Controller.SetGroundContactPoints(f.Ship, []);
        Assert.InRange(f.Altitude, -1e-6, 1e-6);
    }
    [Fact]
    public void FootprintIsDefensivelyCopiedAndBounded()
    {
        var f = Lander(FlightStart.Orbit); var points = f.Craft.ContactPoints(true);
        f.Controller.SetGroundContactPoints(f.Ship, points);
        var first = f.Ship.GroundContactPoints[0]; points[0] = Vec3d.Zero;
        Assert.Equal(first, f.Ship.GroundContactPoints[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Controller.SetGroundContactPoints(f.Ship, new Vec3d[1025]));
        Assert.Equal(first, f.Ship.GroundContactPoints[0]);
    }
    [Fact]
    public void LandingAssistResumeIsExactAndRejectsForeignFootprint()
    {
        var f = Lander(FlightStart.Landing); f.LandingAssist = true;
        for (int i = 0; i < 400; i++) f.Tick();
        var copy = SandboxSession.Load(f.Save());
        for (int i = 0; i < 300; i++) { f.Tick(); copy.Tick(); }
        Assert.Equal(f.Save(), copy.Save());
        var root = JsonNode.Parse(f.Save())!; var world = JsonNode.Parse(root["World"]!.GetValue<string>())!;
        world["Vessels"]![0]!["GroundContactPoints"] = new JsonArray();
        root["World"] = world.ToJsonString();
        Assert.Throws<InvalidDataException>(() => SandboxSession.Load(root.ToJsonString()));
    }
    [Fact]
    public void NewFlightsDoNotConsumeTheirReusableBuilderBlueprint()
    {
        var catalog = SandboxSession.LoadCatalog(); var design = catalog.Starter().WithLandingGear(catalog);
        var first = new SandboxSession(FlightStart.Surface, blueprint: design) { Throttle = 1 };
        for (int i = 0; i < 100; i++) first.Tick();
        var next = new SandboxSession(FlightStart.Surface, blueprint: design);
        Assert.Equal(design.FuelKg, next.Fuel, 7);
        Assert.True(first.Fuel < next.Fuel);
        Assert.Equal(design.FuelKg, design.State.Tanks.Sum(t => t.MassKg));
    }
    [Fact]
    public void FirstFlightCompletesThroughRealBurnsStagingCoastAndReturn()
    {
        Assert.NotNull(MissionVerification.Run());
    }
}
