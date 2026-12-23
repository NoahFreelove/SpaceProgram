using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>A flight of the sandbox may begin on any world of any system, in any way that world allows.</summary>
public sealed class FlightStartTests(ITestOutputHelper output)
{
    private static ContentDatabase Content => TestWorld.Content;
    private static WorldDefinition System(string id) => Content.Get<WorldDefinition>("systems", id);
    private static readonly PartCatalog Parts = new(Content);

    /// <summary>Every world there is, so that a system added tomorrow is tested tomorrow.</summary>
    public static TheoryData<string, string> Worlds
    {
        get { var all = new TheoryData<string, string>(); foreach (var s in Content.All<WorldDefinition>("systems")) foreach (var b in s.Build().Bodies.Where(b => !b.IsBarycentre)) all.Add(s.Id, b.Name); return all; }
    }

    /// <summary>The piece of the Lunar Ferry that lands on its legs, with or without its parachute.</summary>
    internal static CraftLoadout Lander(bool chute = false)
    {
        string[] kept = ["pod", "shield", "split", "lander-tank", "lander-engine", "legs", "lander-panels", "lander-drop", "rcs", "whip", .. chute ? new[] { "chute" } : []];
        var whole = PartCatalog.StockCrafts(Content).First(d => d.Id == "lunar-ferry"); return Parts.Build(new(whole.Id, "Lander", [.. whole.Parts.Where(p => kept.Contains(p.Id))]));
    }

    private static CraftLoadout Lopsided() => Parts.Build(new("lopsided", "Lopsided", [new("core", "probe-S"), new("truss", "truss-S", "core"), new("foot", "truss-S", "truss"), new("hold", "radial-S", "truss") { At = DesignSocket.Side, Height = 1 }, new("strap", "tank-S-short", "hold") { At = DesignSocket.Side }]));

    private static double FeetClearance(FlightSession s)
    {
        double time = s.Clock.CurrentSeconds; Vec3d at = s.Vessel.ParentRelativeState(time).Position; var turned = s.Vessel.ParentRelativeAttitude(time).Orientation; var body = s.Vessel.Parent;
        return s.Vessel.GroundContactPoints.Min(p => { Vec3d foot = at + turned.Rotate(p - s.Vessel.CenterOfMass); return foot.Length - body.SurfaceRadiusAt(body.Rotation?.ToBodyFixed(foot, time) ?? foot); });
    }
    private static Vec3d Standing(FlightSession s) { double t = s.Clock.CurrentSeconds; Vec3d at = s.Vessel.ParentRelativeState(t).Position; return s.Vessel.Parent.Rotation?.ToBodyFixed(at, t) ?? at; }

    [Theory, MemberData(nameof(Worlds))]
    public void AnyWorldAnyWay(string system, string name)
    {
        var world = System(system); var body = world.Build()[name];
        foreach (var way in Enum.GetValues<StartWay>())
        {
            var asked = new FlightStart(system, name, way);
            if (!FlightStart.Allows(body, way)) { Assert.NotEqual(StartWay.Orbit, way); Assert.Throws<InvalidOperationException>(() => FlightSession.Begin(Content, world, Lander(), asked)); continue; }
            foreach (var craft in new[] { Lander(), TestWorld.Launcher() })
            {
                var begun = FlightSession.Begin(Content, world, craft, asked); var s = begun.Session; var t = s.Telemetry; string what = $"{name} {way} {craft.Parts.Count} parts";
                output.WriteLine($"{what}: day {s.StartTick * .02 / 21600:N2}, sun {StartPlan.SunHeight(s.Vessel.Parent, Standing(s).Normalized(), s.Clock.CurrentSeconds):N0}°, {t.Situation}, height {t.AltitudeTerrain:N1}, pitch {t.PitchDegrees:N1}, {t.SurfaceSpeed:N1} m/s, slope {begun.Spot?.SlopeDegrees:N1}, moved {begun.Spot?.MovedMeters:N0} m, held {begun.Held}");
                Assert.Equal(name, t.BodyName); Vec3d stood = Standing(s); double period = t.Orbit?.PeriapsisAltitude ?? 0; Assert.Equal(0, s.MissionSeconds); Assert.Null(FlightSession.Load(Content, s.Save()).Start?.Altitude is { } a && way != StartWay.Orbit ? a : null);
                for (int i = 0; i < 500; i++) s.Tick();
                t = s.Telemetry; Assert.Equal(HullCondition.Intact, t.Condition); Assert.DoesNotContain(s.Active.Loadout.Status, p => p.Broken); Assert.True(s.Active.HasControl); Assert.Equal(name, t.BodyName);
                if (way == StartWay.Orbit) { Assert.Equal(FlightSituation.Orbiting, t.Situation); Assert.InRange(t.Orbit!.PeriapsisAltitude / FlightStart.LowestAltitude(body), .999, 1.001); Assert.True(t.Orbit.Eccentricity < 1e-3); }
                if (way == StartWay.Descent) { Assert.True(t.VerticalSpeed < 0, what); Assert.True(t.AltitudeTerrain > 50, $"{what}: only {t.AltitudeTerrain:N0} m left"); }
                if (way is StartWay.Ground or StartWay.Pad) { Assert.True((Standing(s) - stood).Length < .01, $"{what} slid"); Assert.InRange(FeetClearance(s), -.05, .05); Assert.True(t.PitchDegrees > 82, $"{what} leans: {t.PitchDegrees:N1}"); Assert.Equal(way == StartWay.Pad ? FlightSituation.Prelaunch : FlightSituation.Landed, t.Situation); }
                var again = FlightSession.Load(Content, s.Save()); Assert.Equal(s.Save(), again.Save()); for (int i = 0; i < 100; i++) { s.Tick(); again.Tick(); } Assert.Equal(s.Save(), again.Save()); Assert.Equal(s.Start, again.Start);
            }
        }
    }

    /// <summary>What a player is given has to be survivable: the automatic lander of the career tests brings it down.</summary>
    [Theory, InlineData("Luna", false), InlineData("Rust", false), InlineData("Murk", true), InlineData("Terra", true), InlineData("Pebble", false), InlineData("Forge", false), InlineData("Veil", true)]
    public void AWayDownCanBeSurvived(string body, bool chute)
    {
        var begun = FlightSession.Begin(Content, TestWorld.World, Lander(chute), new("sol", body, StartWay.Descent)); var s = begun.Session; double from = s.Telemetry.AltitudeTerrain;
        if (chute) s.ToggleGear(); else s.Stage();
        var pilot = new TestPilot(Game.Core.Campaigns.Campaign.New(Content), s); bool down = pilot.Land(1500); if (down) for (int i = 0; i < 1000; i++) s.Tick();
        double off = begun.Spot!.Direction is var spot ? Math.Acos(Math.Clamp(Vec3d.Dot(spot, Standing(s).Normalized()), -1, 1)) * s.Vessel.Parent.Radius : 0;
        output.WriteLine($"{body}: from {from:N0} m in {s.MissionSeconds:N0} s, touched at {s.Vessel.TouchdownSpeed:N1} m/s, {off:N0} m from the spot, {s.Telemetry.Situation}, pitch {s.Telemetry.PitchDegrees:N0}, {s.Telemetry.Condition}");
        Assert.True(down); Assert.True(s.Telemetry.Situation is FlightSituation.Landed or FlightSituation.Splashed); Assert.True(off < 4000);
    }

    [Fact]
    public void BadGroundIsLeftForTheNearestGoodGround()
    {
        var terra = TestWorld.World.Build()["Terra"]; var random = new Random(5); int wet = 0, steep = 0;
        for (int i = 0; i < 300; i++)
        {
            double latitude = Math.Asin(random.NextDouble() * 2 - 1) * 180 / Math.PI, longitude = random.NextDouble() * 360 - 180; var asked = Geography.Direction(latitude, longitude); var spot = StartSpots.Near(terra, latitude, longitude);
            Assert.True(spot.Level); Assert.False(StartSpots.IsWater(terra, spot.Direction)); Assert.True(Ground.SlopeDegrees(terra, spot.Direction) < 5);
            Assert.Equal(SpotTrouble.None, StartSpots.Near(terra, spot.Latitude, spot.Longitude).Trouble);
            if (spot.Trouble == SpotTrouble.None) { Assert.Equal((latitude, longitude, 0.0), (spot.Latitude, spot.Longitude, spot.MovedMeters)); continue; }
            Assert.Equal(StartSpots.IsWater(terra, asked), spot.Trouble == SpotTrouble.Water); if (spot.Trouble == SpotTrouble.Water) wet++; else steep++; Assert.True(spot.MovedMeters > 0);
            Assert.Equal(Math.Acos(Math.Clamp(Vec3d.Dot(asked, spot.Direction), -1, 1)) * terra.Radius, spot.MovedMeters, 1.0);
        }
        output.WriteLine($"{wet} in the sea, {steep} too steep"); Assert.True(wet > 60); Assert.True(steep > 5);
    }

    /// <summary>A craft with all its weight on one side falls over wherever it is put, so somebody has to hold it.</summary>
    [Fact]
    public void ACraftThatCannotStandIsHeldUntilItsEngineTakesTheWeight()
    {
        var pole = Lopsided();
        var begun = FlightSession.Begin(Content, TestWorld.World, pole, new("sol", "Luna", StartWay.Ground)); output.WriteLine($"held {begun.Held}, pitch {begun.Session.Telemetry.PitchDegrees}"); Assert.True(begun.Held);
        for (int i = 0; i < 500; i++) begun.Session.Tick(); Assert.True(begun.Session.Telemetry.PitchDegrees > 85); Assert.Equal(HullCondition.Intact, begun.Session.Telemetry.Condition);
    }

    /// <summary>The sun is up unless somebody asks for something else, and dates count from the start.</summary>
    [Fact]
    public void AStartIsInDaylightUnlessAskedOtherwise()
    {
        foreach (var body in TestWorld.World.Build().Bodies.Where(FlightStart.HasGround))
        {
            var spot = StartSpots.Default(Content, body); double Sun(StartHour hour) => StartPlan.SunHeight(body, spot.Direction, StartPlan.TimeFor(body, spot.Direction, hour));
            Assert.True(Sun(StartHour.Daylight) >= 12, body.Name); Assert.InRange(Sun(StartHour.Dawn), 1, 9); Assert.InRange(Sun(StartHour.Dusk), 1, 9); Assert.True(Sun(StartHour.Noon) > 25); Assert.True(Sun(StartHour.Night) < -20);
        }
    }

    /// <summary>A flight that starts at the launch site is the flight that has always started there.</summary>
    [Fact]
    public void TheRealLaunchSiteStaysAsItIs()
    {
        var begun = FlightSession.Begin(Content, TestWorld.World, TestWorld.Launcher(), new("sol", "Terra", StartWay.Pad)); var old = TestWorld.Flight(); Assert.Null(begun.Session.Start!.FieldPad); Assert.Single(begun.Session.World.LaunchSites);
        Assert.Equal(old.StartTick * .02, begun.Session.StartTick * .02, 2.0); Assert.True((Standing(old) - Standing(begun.Session)).Length < .05); Assert.Equal(old.Telemetry.AltitudeDatum, begun.Session.Telemetry.AltitudeDatum, .02);
        var away = FlightSession.Begin(Content, TestWorld.World, TestWorld.Launcher(), new("sol", "Luna", StartWay.Pad)).Session; Assert.Equal(2, away.World.LaunchSites.Length); Assert.Equal("Terra", away.Home.Name); Assert.Equal("Luna", away.Origin.Name);
        Assert.Equal(2, FlightSession.Load(Content, away.Save()).World.LaunchSites.Length); Assert.DoesNotContain("\"start\"", old.Save());
    }

    /// <summary>Terra is too far from Hush for a small antenna, but the people who put the craft there can hear it, and fetch it.</summary>
    [Fact]
    public void WhereverItStartsSomebodyListens()
    {
        foreach (string body in new[] { "Hush", "Luna", "Goliath" })
        {
            var s = FlightSession.Begin(Content, TestWorld.World, Lander(), new("sol", body, FlightStart.HasGround(TestWorld.World.Build()[body]) ? StartWay.Ground : StartWay.Orbit)).Session; for (int i = 0; i < 60; i++) s.Tick();
            Assert.True(s.Telemetry.Connected, body); Assert.True(s.Active.HasControl); if (body != "Goliath") Assert.Null(s.RecoveryProblem(s.Active));
        }
    }

    [Fact]
    public void ChosenEventsHappenDuringTheFlight()
    {
        var begun = FlightSession.Begin(Content, TestWorld.World, Lander(), new("sol", "Luna", StartWay.Ground), events: ["strays", "sandbox-asteroid"]); Assert.True(begun.Session.HasEvents("strays")); Assert.True(begun.Session.HasEvents("sandbox-asteroid"));
        bool Coming() => begun.Session.Controller.Vessels.Any(v => v.Name == "Bolide"); Assert.False(Coming()); for (int i = 0; i < 121 * 50; i++) begun.Session.Tick(); Assert.True(Coming());
        Assert.Equal(begun.Session.Save(), FlightSession.Load(Content, begun.Session.Save()).Save());
    }
}
