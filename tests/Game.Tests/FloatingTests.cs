using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Water is not a floor: what comes down in a sea sinks in and swims. And nobody is put there to begin with.</summary>
public sealed class FloatingTests(ITestOutputHelper output)
{
    private static readonly PartCatalog Catalog = new(TestWorld.Content);
    private static CraftLoadout Build(params DesignPart[] parts) => Catalog.Build(new("test", "Test", parts));
    private static CraftLoadout Capsule() => Build(new("pod", "command-S"), new("shield", "shield-S", "pod"), new("chute", "chute-S", "pod", DesignSocket.Top));
    private static CraftLoadout Tower() => Build(new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top), new("t", "tank-S-long", "pod"), new("t2", "tank-S-long", "t"), new("e", "vacuum-S", "t2"));

    public static TheoryData<string, string, string> Seas
    {
        get
        {
            var all = new TheoryData<string, string, string>();
            foreach (var s in TestWorld.Content.All<WorldDefinition>("systems")) foreach (var b in s.Build().Bodies.Where(b => b.SeaLevelAltitude is not null)) foreach (var p in Place.On(TestWorld.Content, b).Where(p => p.Kind == "sea")) all.Add(s.Id, b.Name, p.Id);
            return all;
        }
    }

    /// <summary>Whoever asks for a sea on the start screen gets the shore, standing or coming down.</summary>
    [Theory, MemberData(nameof(Seas))]
    public void NobodyIsPutOnWater(string system, string name, string id)
    {
        var world = TestWorld.Content.Get<WorldDefinition>("systems", system); var place = Place.On(TestWorld.Content, world.Build()[name]).First(p => p.Id == id);
        foreach (var way in new[] { StartWay.Ground, StartWay.Descent, StartWay.Pad })
        {
            var (s, spot, _) = FlightSession.Begin(TestWorld.Content, world, FlightStartTests.Lander(), new FlightStart(system, name, way).At(place.Latitude, place.Longitude)); var body = s.Vessel.Parent;
            Assert.True(spot!.Level); Assert.False(StartSpots.IsWater(body, spot.Direction)); if (way == StartWay.Descent) continue;
            for (int i = 0; i < 100; i++) s.Tick(); Assert.False(s.Active.Afloat); Assert.Equal(way == StartWay.Pad ? FlightSituation.Prelaunch : FlightSituation.Landed, s.Telemetry.Situation); Assert.InRange(NewGroundTests.Feet(s, s.Active), -.05, .05);
        }
    }

    /// <summary>A real splashdown: dropped over open sea under a canopy.</summary>
    private (FlightSession Flight, List<FlightEvent> Log) Splash(CraftLoadout craft, string body = "Terra", double latitude = 0, double longitude = 150, string system = "sol", double fuel = 1)
    {
        var world = TestWorld.Content.Get<WorldDefinition>("systems", system) with { LaunchSites = [new("sea", "At sea", body, latitude, longitude)] };
        var f = new FlightSession(TestWorld.Content, world, craft, LaunchKind.Descent, "Swimmer", "sea"); for (int t = 0; t < f.Active.Loadout.Fuel.Length; t++) f.Active.Loadout.Fuel[t] *= fuel; var log = new List<FlightEvent>(); f.EventRaised += log.Add;
        foreach (var chute in f.Active.Loadout.Parts.Where(p => p.Definition.Kind == PartKind.Parachute)) f.Deploy(chute.Id);
        for (int i = 0; i < 60000 && f.Vessel.Mode != VesselMode.Landed; i++) f.Tick(); Assert.Equal(VesselMode.Landed, f.Vessel.Mode); return (f, log);
    }
    private int Calm(FlightSession f) { int n = 0; while (!f.Active.Settled && n < 4000) { f.Tick(); n++; } output.WriteLine($"still after {n * .02:N0} s, draught {-NewGroundTests.Feet(f, f.Active):N2} m of {f.Active.Loadout.HeightMeters:N1}, pitch {f.Telemetry.PitchDegrees:N0}, {f.Active.Loadout.MassKg / 1000:N1} t"); return n; }

    [Fact]
    public void ACapsuleRidesUprightWithItsWindowsOutOfTheWater()
    {
        var (f, log) = Splash(Capsule()); int ticks = Calm(f); double draught = -NewGroundTests.Feet(f, f.Active);
        Assert.InRange(draught, .15, .55 * f.Active.Loadout.HeightMeters); Assert.True(f.Telemetry.PitchDegrees > 70); Assert.True(ticks < 1000); Assert.Equal(FlightSituation.Splashed, f.Telemetry.Situation); Assert.InRange(f.Telemetry.AltitudeTerrain, 0, .1);
        Assert.Single(log, e => e.Kind == FlightEventKind.Splashdown); Assert.DoesNotContain(log, e => e.Kind is FlightEventKind.TippedOver or FlightEventKind.PartFailed);
        // Lying there it needs no close attention, and nothing about it changes.
        double still = f.Telemetry.PitchDegrees; f.RequestedWarp = 1000; for (int i = 0; i < 200; i++) f.Tick(); Assert.Equal(1000, f.RequestedWarp); Assert.Equal(still, f.Telemetry.PitchDegrees, 6); Assert.Equal(draught, -NewGroundTests.Feet(f, f.Active), 4);
    }

    [Fact]
    public void ASpentRocketLiesDown()
    {
        var (f, log) = Splash(Tower(), fuel: 0); int ticks = Calm(f); double draught = -NewGroundTests.Feet(f, f.Active);
        Assert.True(f.Telemetry.PitchDegrees < 30); Assert.True(ticks < 3000); Assert.InRange(draught, .05, 2); Assert.DoesNotContain(log, e => e.Kind == FlightEventKind.TippedOver);
    }

    [Fact]
    public void SwimmingSurvivesASave()
    {
        var (f, _) = Splash(Tower()); for (int i = 0; i < 120; i++) f.Tick(); Assert.False(f.Active.Settled);
        string save = f.Save(); var g = FlightSession.Load(TestWorld.Content, save); Assert.Equal(save, g.Save()); for (int i = 0; i < 2000; i++) { f.Tick(); g.Tick(); } Assert.Equal(f.Save(), g.Save()); Assert.True(f.Active.Settled);
    }

    /// <summary>From before anything floated: the craft stood on the sea, and begins to swim when the save is opened.</summary>
    [Theory, InlineData("terra-afloat"), InlineData("teatime-afloat")]
    public void WhoStoodOnTheSeaBeginsToSwim(string save)
    {
        var f = FlightSession.Load(TestWorld.Content, NewGroundTests.Old[save]); Assert.InRange(NewGroundTests.Feet(f, f.Active), -.05, .05); Calm(f);
        Assert.True(NewGroundTests.Feet(f, f.Active) < -.3); Assert.Equal(FlightSituation.Splashed, f.Telemetry.Situation); Assert.Equal(HullCondition.Intact, f.Active.Condition);
    }

    /// <summary>Before it lies down it can be flown off again, and then has feet to land on.</summary>
    [Fact]
    public void ALanderCanLeaveTheWater()
    {
        var small = Build(new("pod", "command-S"), new("t", "tank-S-short", "pod"), new("chutes", "chute-side", "t", DesignSocket.Side, 0, .5, 4), new("e", "starter-S", "t"));
        var (f, log) = Splash(small, fuel: .3); for (int i = 0; i < 25; i++) f.Tick(); Assert.True(NewGroundTests.Feet(f, f.Active) < -.3);
        f.Stage(); f.Controls.Throttle = 1; f.Controls.Sas = SasMode.Hold; for (int i = 0; i < 500 && f.Telemetry.AltitudeTerrain < 5; i++) f.Tick();
        output.WriteLine($"{f.Telemetry.Situation}, {f.Telemetry.AltitudeTerrain:N1} m, {string.Join("; ", log.Select(e => e.Message))}");
        Assert.True(f.Telemetry.AltitudeTerrain >= 5); Assert.False(f.Active.Afloat); Assert.True(f.Vessel.GroundContactPoints.Count > 1); Assert.Single(log, e => e.Kind == FlightEventKind.Liftoff);
    }

    /// <summary>The night side of Teatime is frozen, sea and all. Ice is ground.</summary>
    [Fact]
    public void IceBears()
    {
        var body = TestWorld.Content.Get<WorldDefinition>("systems", "kitchen").Build()["Teatime"];
        var ice = (from lat in Enumerable.Range(-8, 17) from lon in Enumerable.Range(-18, 36) let d = Geography.Direction(lat * 5, lon * 10) where StartSpots.IsWater(body, d) && Climate.IsFrozen(TestWorld.Content, body, d) select (Lat: lat * 5.0, Lon: lon * 10.0)).First();
        Assert.False(Climate.IsFrozen(TestWorld.Content, body, Geography.Direction(40, -83)));
        var (f, log) = Splash(FlightStartTests.Lander(true), "Teatime", ice.Lat, ice.Lon, "kitchen"); for (int i = 0; i < 1000; i++) f.Tick(); output.WriteLine($"ice at {ice.Lat:N0} {ice.Lon:N0}, {f.Telemetry.Situation}, pitch {f.Telemetry.PitchDegrees:N0}");
        Assert.True(log.Any(e => e.Kind == FlightEventKind.Touchdown)); Assert.False(f.Active.Afloat); Assert.InRange(NewGroundTests.Feet(f, f.Active), -.05, .05);
        Assert.False(Climate.IsFrozen(TestWorld.Content, TestWorld.World.Build()["Terra"], Vec3d.UnitY));
    }
}
