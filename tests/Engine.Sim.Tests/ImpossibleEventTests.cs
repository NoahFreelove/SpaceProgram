using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Definitions that keep the vocabulary but ask for what no simulation can do. None may stop the clock.</summary>
public class ImpossibleEventTests
{
    private static (StarSystem System, SimClock Clock, SimulationModeController Vessels, BodyStateController Bodies) World()
    {
        var system = StarSystem.LoadFromJson(ScenarioEventTests.WorldJson); var clock = new SimClock(.02);
        var vessels = new SimulationModeController(clock); return (system, clock, vessels, new(system, clock, vessels, 123));
    }
    private static string One(string trigger, string effect) => $$"""{"events":[{"id":"one","trigger":{{trigger}},"effects":[{{effect}}]}]}""";
    private const string Now = """{"type":"atTime","seconds":0}""";

    [Theory]
    [InlineData("""{"type":"atTime","seconds":1e29}""", """{"type":"nudgeBody","target":"Luna","deltaV":[1,0,0]}""")]
    [InlineData("""{"type":"atTime","seconds":-1e29}""", """{"type":"nudgeBody","target":"Luna","deltaV":[1,0,0]}""")]
    [InlineData(Now, """{"type":"nudgeBody","target":"Luna","deltaV":[1e200,0,0]}""")]
    [InlineData(Now, """{"type":"promoteNBody","bodies":["Luna"],"options":{"relativeTolerance":1e-300}}""")]
    [InlineData(Now, """{"type":"promoteNBody","bodies":["Luna"],"options":{"absolutePositionToleranceMeters":1e-300}}""")]
    [InlineData(Now, """{"type":"promoteNBody","bodies":["Luna"],"options":{"absoluteVelocityToleranceMetersPerSecond":1e-300}}""")]
    [InlineData(Now, """{"type":"setAtmosphere","target":"Luna","atmosphere":{"seaLevelDensity":1e300,"scaleHeight":1e300,"topAltitude":1e300}}""")]
    [InlineData(Now, """{"type":"spawnImpactor","target":"Luna","massKg":1e300,"radiusMeters":1e300,"approachSpeed":1e300,"impactLatitude":0,"impactLongitude":0}""")]
    public void NumbersBeyondAnyWorldAreRefused(string trigger, string effect) =>
        Assert.Contains("event-invalid-number", EventScenario.Validate(One(trigger, effect), World().System).Errors.Select(e => e.Rule));

    [Theory]
    // Endings the hierarchy cannot hold.
    [InlineData("""{"type":"promoteNBody","bodies":["Luna"],"options":{"maxWindowSimSeconds":2},"resolution":{"effects":[{"type":"nudgeBody","target":"Luna","deltaV":[0,0,400000000]}]}}""")]
    [InlineData("""{"type":"promoteNBody","bodies":["Luna"],"options":{"maxWindowSimSeconds":2},"resolution":{"effects":[{"type":"spawnIntruder","name":"X","parent":"Luna","mu":1e19,"radiusMeters":1,"position":[1e7,0,0],"velocity":[0,0,1],"mode":"soi"}]}}""")]
    public void AnEncounterWithAnImpossibleEndingIsGivenUp(string opener) => GivenUp(World(), opener, "event-resolution-refused");

    [Fact]
    public void AnEncounterThatCannotBeWorkedOutIsGivenUp()
    {
        // Two pinpoints as heavy as planets pass at arm's length: no step is short enough.
        var system = StarSystem.LoadFromJson("""{"name":"Sun","mu":1.327e20,"radius":6.96e8,"children":[{"name":"Luna","mu":4e14,"radius":0.5,"physicsAltitude":1,"orbit":{"a":1.496e11,"e":0,"i":0,"raan":0,"argPe":0,"meanAnomalyAtEpoch":0,"epoch":0}}]}""");
        var clock = new SimClock(.02); var vessels = new SimulationModeController(clock);
        GivenUp((system, clock, vessels, new(system, clock, vessels, 1)), """{"type":"spawnIntruder","name":"Pin","parent":"Luna","mu":1e14,"radiusMeters":0.5,"position":[1e6,0,0],"velocity":[-20000,0,200],"mode":"nbody","bodies":["Luna"],"options":{"maxWindowSimSeconds":4e6}}""", "event-window-abandoned");
    }

    private static void GivenUp((StarSystem System, SimClock Clock, SimulationModeController Vessels, BodyStateController Bodies) w, string opener, string rule)
    {
        w.Bodies.GivesUpHopelessWindows = true; var events = w.Bodies.InstallEvents(EventScenario.LoadFromJson(One(Now, opener), w.System));
        double orbit = w.System["Luna"].Orbit!.Value.SemiMajorAxis;
        for (int i = 0; i < 20000 && events.States[0].Phase is ScenarioEventPhase.Armed or ScenarioEventPhase.Running; i++) w.Vessels.Advance(1_000_000);
        Assert.Equal((ScenarioEventPhase.Failed, rule), (events.States[0].Phase, events.States[0].Rule == rule ? rule : events.States[0].Detail));
        long now = w.Clock.TickCount;
        w.Vessels.Advance(1000); Assert.Equal(now + 1000, w.Clock.TickCount); Assert.Empty(w.Bodies.NBodyWindows);
        Assert.InRange(w.System["Luna"].Orbit!.Value.SemiMajorAxis, orbit * .5, orbit * 2);
        string save = SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies); var loaded = SaveGame.Load(save);
        Assert.Equal(save, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
    }

    [Fact]
    public void AMeetingThatCannotBeTimedFailsOnItsOwn()
    {
        // Two moons on one circle, and a distance they keep to within rounding.
        string Moon(string name, double angle) =>
            $$"""{"name":"{{name}}","mu":1e10,"radius":1000,"orbit":{"a":2e9,"e":0,"i":0,"raan":0,"argPe":0,"epoch":0,"meanAnomalyAtEpoch":{{angle}} } }""";
        var system = StarSystem.LoadFromJson($$"""{"name":"Sun","mu":1.327e20,"radius":6.96e8,"children":[{{Moon("A", 0)}},{{Moon("B", 1)}}]}""");
        var clock = new SimClock(.02);
        var vessels = new SimulationModeController(clock); var bodies = new BodyStateController(system, clock, vessels, 1);
        double apart = (system["A"].AbsolutePosition(0) - system["B"].AbsolutePosition(0)).Length;
        var events = bodies.InstallEvents(EventScenario.LoadFromJson(One($$"""{"type":"onProximity","bodyA":"A","bodyB":"B","distanceMeters":{{apart * (1 - 1e-13):R}}}""", """{"type":"nudgeBody","target":"A","deltaV":[1,0,0]}"""), system));
        for (int i = 0; i < 20; i++) vessels.Advance(1_000_000);
        Assert.Equal(20_000_000, clock.TickCount); Assert.NotEqual(ScenarioEventPhase.Running, events.States[0].Phase);
    }

    [Fact]
    public void ASystemHoldsOnlySoManyBodies()
    {
        IEnumerable<string> moons = Enumerable.Range(0, 5000).Select(i => $$"""{"name":"M{{i}}","mu":1,"radius":10,"orbit":{"a":{{1e10 + i * 1e6}},"e":0,"i":0,"raan":0,"argPe":0,"meanAnomalyAtEpoch":0,"epoch":0 } }""");
        var error = Assert.Single(StarSystem.Validate($$"""{"name":"Sun","mu":1e20,"radius":1e8,"children":[{{string.Join(",", moons)}}]}""").Errors);
        Assert.Equal("body-limit", error.Rule);
    }
}
