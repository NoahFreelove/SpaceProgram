using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Scripts;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The programs that come with the game do what they say, on craft and worlds a player has.</summary>
public sealed class FlightProgramTests(ITestOutputHelper output)
{
    private static ContentDatabase Content => TestWorld.Content;
    private static readonly PartCatalog Parts = new(Content);
    private static ScriptProgram Program(string id) => ScriptLibrary.Programs(Content).Single(p => p.Id == id);
    private static CraftLoadout Stock(string id) => Parts.Build(PartCatalog.StockCrafts(Content).First(d => d.Id == id));

    /// <summary>Runs a program to its end, with nobody at the controls.</summary>
    private RunningScript Run(FlightSession s, string id, int seconds, long warp = 1)
    {
        var script = s.Computer.Start(Program(id)); double until = s.Clock.CurrentSeconds + seconds; s.RequestedWarp = warp;
        while (script.Machine is not null && s.Clock.CurrentSeconds < until) s.Tick();
        foreach (string line in script.Lines) output.WriteLine(line); output.WriteLine($"{id}: {script.State} {script.Details} at {s.MissionSeconds:N0} s, {s.Telemetry.Situation} {s.Telemetry.Orbit?.PeriapsisAltitude:N0} x {s.Telemetry.Orbit?.ApoapsisAltitude:N0}, {s.Telemetry.TotalDeltaV:N0} m/s left");
        return script;
    }

    [Theory, InlineData("first-light"), InlineData("lunar-ferry"), InlineData("clydesdale"), InlineData("switchboard"), InlineData("dray-horse")]
    public void TheAscentReachesOrbit(string craft)
    {
        var s = new FlightSession(Content, TestWorld.World, Stock(craft)); var script = Run(s, "ascent", 1500);
        Assert.Equal(ScriptState.Finished, script.State); Assert.Equal(FlightSituation.Orbiting, s.Telemetry.Situation); Assert.InRange(s.Telemetry.Orbit!.PeriapsisAltitude, 71000, 90000); Assert.Null(s.Computer.Pilot); Assert.Equal(0, s.Controls.Throttle);
    }

    /// <summary>Some worlds are kind to a lander. On the last four of these the ground straight below is a slope, and craft fell over there until the program looked for something better.</summary>
    [Theory, InlineData("", "Luna", 0), InlineData("", "Forge", 0), InlineData("", "Hush", 0), InlineData("", "Anvil", 5), InlineData("", "Pebble", 0), InlineData("gnat", "Luna", 2), InlineData("omnibus", "Anvil", 1)]
    public void TheLandingEndsUpright(string craft, string body, int place)
    {
        var s = FlightSession.Begin(Content, TestWorld.World, craft.Length == 0 ? FlightStartTests.Lander() : Stock(craft), new("sol", body, StartWay.Orbit) { Inclination = 8 * place }).Session; s.Tick();
        for (double go = s.Clock.CurrentSeconds + s.Telemetry.Orbit!.PeriodSeconds * place / 10; s.Clock.CurrentSeconds < go; s.Tick()) s.RequestedWarp = Math.Clamp((long)((go - s.Clock.CurrentSeconds) * 25), 1, 1000);
        var script = Run(s, "landing", 20000); Assert.Equal(ScriptState.Finished, script.State); Assert.Equal(VesselMode.Landed, s.Vessel.Mode); Assert.True(s.Vessel.TouchdownSpeed < 2.5, $"{s.Vessel.TouchdownSpeed} m/s");
        for (int i = 0; i < 1500; i++) s.Tick(); Assert.Equal(HullCondition.Intact, s.Active.Condition); Assert.True(s.Telemetry.PitchDegrees > 70, $"It leans at {s.Telemetry.PitchDegrees} degrees");
    }

    /// <summary>What a script sees of the ground is what the instruments show, and no more than can be seen.</summary>
    [Fact]
    public void TheGroundCanBeLookedAt()
    {
        var s = FlightSession.Begin(Content, TestWorld.World, FlightStartTests.Lander(), new("sol", "Anvil", StartWay.Descent)).Session; for (int i = 0; i < 50 * 300 && s.Telemetry.AltitudeTerrain > 3000; i++) s.Tick();
        var body = s.Vessel.Parent; var here = s.LookAt(0, 0)!.Value; Assert.Equal(StartSpots.Slope(body, Geography.Direction(s.Telemetry.LatitudeDegrees, s.Telemetry.LongitudeDegrees)), here.SlopeDegrees, 3); Assert.Equal(0, here.Rise, 6);
        var aside = Geography.Direction(s.Telemetry.LatitudeDegrees + 800 / body.Radius * 180 / Math.PI, s.Telemetry.LongitudeDegrees); var north = s.LookAt(0, 800)!.Value;
        Assert.Equal(s.Telemetry.LatitudeDegrees + 800 / body.Radius * 180 / Math.PI, north.Latitude, 3); Assert.Equal(s.Telemetry.LongitudeDegrees, north.Longitude, 6);
        Assert.InRange(north.Rise - (body.SurfaceRadiusAt(aside) - body.SurfaceRadiusAt(Geography.Direction(s.Telemetry.LatitudeDegrees, s.Telemetry.LongitudeDegrees))), -1, 1);
        Assert.Null(s.LookAt(6000, 0)); Assert.Null(s.LookAt(double.NaN, 0)); Assert.Null(FlightSession.Begin(Content, TestWorld.World, FlightStartTests.Lander(), new("sol", "Anvil", StartWay.Orbit)).Session.LookAt(0, 0));
    }

    /// <summary>The player is shown better ground only where the ground ahead is bad.</summary>
    [Fact]
    public void SomewhereFlatterIsPointedOut()
    {
        int steep = 0, shown = 0;
        for (int place = 0; place < 12; place++)
        {
            var s = FlightSession.Begin(Content, TestWorld.World, FlightStartTests.Lander(), new FlightStart("sol", "Luna", StartWay.Descent).At(-50 + 9 * place, 31 * place)).Session; for (int i = 0; i < 50 * 300 && s.Telemetry.AltitudeTerrain > 1500; i++) s.Tick();
            var ahead = s.Landing!; if (ahead.SlopeDegrees < FlightSession.GentleSlope) { Assert.Null(s.Flatter); continue; }
            steep++; if (s.Flatter is not { } flat) continue; shown++; Assert.True(flat.SlopeDegrees < StartSpots.Steepest); Assert.InRange(flat.AwayMeters, 1, 400);
            Assert.InRange((flat.Direction - ahead.SiteDirection).Length * ahead.SiteRadius, flat.AwayMeters * .9, flat.AwayMeters * 1.1);
        }
        output.WriteLine($"{steep} of 12 steep, somewhere better for {shown}"); Assert.True(steep > 1 && shown > 0);
    }

    /// <summary>Longer than the tanks of one stage last: the next one is lit on the way, and not a push too much is given.</summary>
    [Fact]
    public void ABurnGoesOnWithTheNextStage()
    {
        var s = new FlightSession(Content, TestWorld.World, Stock("lunar-ferry"), LaunchKind.Orbit); s.Tick(); int stages = s.Active.Loadout.RemainingStages.Count; double first = s.Telemetry.StageDeltaV;
        s.Plan.Add(new(s.Clock.TickCount + 50 * 600, new(2200, 0, 0))); var script = Run(s, "burn", 3000);
        Assert.Equal(ScriptState.Finished, script.State); Assert.Empty(s.Plan.Nodes); Assert.True(s.Active.Loadout.RemainingStages.Count < stages - 1, $"{stages} stages before, {first} m/s in the first");
    }

    /// <summary>A craft that cannot get there is told so in words, not in arithmetic.</summary>
    [Fact]
    public void AProgramSaysWhenNoEngineIsLeft()
    {
        var s = FlightSession.Begin(Content, TestWorld.World, FlightStartTests.Lander(), new("sol", "Terra", StartWay.Orbit)).Session; s.Plan.Add(new(s.Clock.TickCount + 50 * 300, new(9000, 0, 0))); var script = Run(s, "burn", 3000);
        Assert.Equal(ScriptState.Failed, script.State); Assert.Contains("no engine", script.Problem); Assert.DoesNotContain("inf", script.Problem);
    }

    [Fact]
    public void ABurnIsCarriedOutByItself()
    {
        var s = FlightSession.Begin(Content, TestWorld.World, FlightStartTests.Lander(), new("sol", "Terra", StartWay.Orbit)).Session; double before = s.Telemetry.Orbit!.ApoapsisAltitude;
        s.Plan.Add(new(s.Clock.TickCount + 50 * 1500, new(200, 0, 0))); var script = Run(s, "burn", 3000);
        Assert.Equal(ScriptState.Finished, script.State); Assert.Empty(s.Plan.Nodes); Assert.True(s.Telemetry.Orbit!.ApoapsisAltitude > before + 300000); Assert.InRange(s.MissionSeconds, 1500, 1620);
    }
}
