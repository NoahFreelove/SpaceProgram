using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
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

    /// <summary>The crew of every ship with a shield comes home alive, and the lander for thin air stands on its legs. The ship is as it would be after a trip: the first stages are gone.</summary>
    [Theory, InlineData("reentry", "first-light", "Terra", 1, 0), InlineData("reentry", "omnibus", "Terra", 3, 4), InlineData("reentry", "calling-card", "Terra", 1, 1), InlineData("reentry", "first-light", "Veil", 1, 0),
        InlineData("landing", "sandpiper", "Rust", 4, 0), InlineData("landing", "sandpiper", "Rust", 4, 7), InlineData("landing", "lunar-ferry", "Rust", 3, 2)]
    public void ThroughTheAirAndDownInOnePiece(string program, string craft, string body, int gone, int place)
    {
        var s = FlightSession.Begin(Content, TestWorld.World, Stock(craft), new("sol", body, StartWay.Orbit) { Inclination = 8 * place }).Session; double hottest = 0;
        for (int i = 0; i < gone * 100; i++) { if (i % 100 == 0) Assert.True(s.Stage()); s.Tick(); }
        for (double go = s.Clock.CurrentSeconds + s.Telemetry.Orbit!.PeriodSeconds * place / 10; s.Clock.CurrentSeconds < go; s.Tick()) s.RequestedWarp = Math.Clamp((long)((go - s.Clock.CurrentSeconds) * 25), 1, 1000);
        s.EventRaised += _ => hottest = Math.Max(hottest, s.Telemetry.HeatLoad); int seats = s.Active.Loadout.CrewCapacity; var script = Run(s, program, 12000); Assert.Equal(ScriptState.Finished, script.State);
        Assert.Equal(VesselMode.Landed, s.Vessel.Mode); Assert.Equal(HullCondition.Intact, s.Active.Condition); Assert.True(hottest < .9, $"heat {hottest}"); Assert.Equal(seats, s.Active.Loadout.CrewCapacity);
        Assert.True(s.Vessel.TouchdownSpeed < (program == "landing" ? 2.5 : 8), $"{s.Vessel.TouchdownSpeed} m/s"); for (int i = 0; i < 1500; i++) s.Tick(); Assert.True(s.Telemetry.PitchDegrees > 60, $"It leans at {s.Telemetry.PitchDegrees} degrees");
    }

    /// <summary>Over the open sea the program is over as soon as the capsule touches the water, and what a script reads there makes sense: down, in the water, at height 0, and no ground to look at.</summary>
    [Fact]
    public void TheProgramEndsInTheWater()
    {
        var world = TestWorld.World with { LaunchSites = [new("sea", "At sea", "Terra", 0, 150)] }; var s = new FlightSession(Content, world, Stock("first-light"), LaunchKind.Descent, "Swimmer", "sea");
        s.Computer.Start(ScriptProgram.Own("watch.lua", _ => "wait_until(function() return flight.landed end) print(flight.situation, flight.height, ground.look(0, 0), ground.look(300, 0)) wait(45) print(flight.landed, flight.situation, flight.height)"));
        var script = Run(s, "reentry", 3000); Assert.Equal(ScriptState.Finished, script.State); Assert.Equal("Afloat on Terra", script.Lines[^1]); Assert.Equal(FlightSituation.Splashed, s.Telemetry.Situation); Assert.Null(s.Computer.Pilot); Assert.False(s.Active.Settled);
        for (int i = 0; i < 50 * 50; i++) s.Tick(); var watch = s.Computer.Scripts.Single(x => x.Program.IsOwn); output.WriteLine(string.Join(" / ", watch.Lines)); Assert.Equal(["splashed\t0\tnil\tnil", "true\tsplashed\t0"], watch.Lines.TakeLast(2).Select(l => l.Replace("0.0", "0")));
        Assert.True(s.Active.Settled); Assert.Equal(HullCondition.Intact, s.Active.Condition); Assert.True(s.Telemetry.PitchDegrees > 60); s.RequestedWarp = 1000; s.Tick(); Assert.Equal(1000, s.RequestedWarp);
    }

    /// <summary>Started in the wrong place, a program says so and leaves everything as it is. On the pad it would otherwise fire every stage there is.</summary>
    [Theory, InlineData("landing", "first-light", "Terra", StartWay.Orbit, "parachutes"), InlineData("reentry", "sandpiper", "Rust", StartWay.Orbit, "engines"), InlineData("reentry", "first-light", "Luna", StartWay.Orbit, "engines"),
        InlineData("landing", "sandpiper", "Rust", StartWay.Pad, "ground already"), InlineData("reentry", "first-light", "Terra", StartWay.Pad, "ground already"), InlineData("reentry", "clydesdale", "Terra", StartWay.Orbit, "no parachute")]
    public void TheWrongProgramDoesNothing(string program, string craft, string body, StartWay way, string says)
    {
        var s = FlightSession.Begin(Content, TestWorld.World, Stock(craft), new("sol", body, way)).Session; int stages = s.Active.Loadout.RemainingStages.Count; var script = Run(s, program, 60);
        Assert.Equal(ScriptState.Finished, script.State); Assert.Contains(script.Lines, l => l.Contains(says)); Assert.Equal(stages, s.Active.Loadout.RemainingStages.Count); Assert.Equal(0, s.Controls.Throttle);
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

    /// <summary>A sea is as level as can be. Nobody is sent into it, nor to its very edge.</summary>
    [Theory, InlineData("sol", "Terra"), InlineData("kitchen", "Teatime")]
    public void NobodyIsPointedIntoTheSea(string system, string name)
    {
        var body = Content.Get<WorldDefinition>("systems", system).Build()[name]; int coasts = 0, shown = 0; var random = new Random(7);
        for (int n = 0; n < 400000 && coasts < 300; n++)
        {
            Vec3d at = Geography.Direction(-70 + 140 * random.NextDouble(), 360 * random.NextDouble()); double height = body.SurfaceRadiusAt(at) - body.Radius; if (height is < 1 or > 60) continue;
            bool Wet(Vec3d of, double metres, int around) { Vec3d e = Vec3d.Cross(Vec3d.UnitY, of).Normalized(), u = Vec3d.Cross(of, e); return Enumerable.Range(0, around).Any(k => StartSpots.IsWater(body, (of + (e * Math.Cos(k * 2 * Math.PI / around) + u * Math.Sin(k * 2 * Math.PI / around)) * (metres / body.Radius)).Normalized())); }
            if (!Wet(at, 100, 8)) continue; coasts++; if (FlightSession.FlatNear(body, at, body.SurfaceRadiusAt(at)) is not { } flat) continue;
            shown++; Assert.False(StartSpots.IsWater(body, flat.Direction)); Assert.False(Wet(flat.Direction, 12, 24), $"{flat.AwayMeters} m from coast {coasts} there is water within 12 m");
        }
        output.WriteLine($"{coasts} coasts, a spot at {shown}"); Assert.True(coasts > 100 && shown > coasts / 3);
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
