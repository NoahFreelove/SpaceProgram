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

    /// <summary>Worlds with a sixth to a third of a g, and flat ground where it happens to come down.</summary>
    [Theory, InlineData("Luna"), InlineData("Forge"), InlineData("Hush")]
    public void TheLandingComesDownWhole(string body)
    {
        var s = FlightSession.Begin(Content, TestWorld.World, FlightStartTests.Lander(), new("sol", body, StartWay.Orbit)).Session; var script = Run(s, "landing", 20000);
        Assert.Equal(ScriptState.Finished, script.State); Assert.Equal(VesselMode.Landed, s.Vessel.Mode); Assert.Equal(HullCondition.Intact, s.Active.Condition); for (int i = 0; i < 500; i++) s.Tick(); Assert.True(s.Telemetry.PitchDegrees > 70);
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
