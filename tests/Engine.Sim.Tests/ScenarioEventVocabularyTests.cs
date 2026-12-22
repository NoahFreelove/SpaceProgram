using System;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>The campaign-facing half of the event vocabulary: flags, named impactors, craters where things
/// really land, nudged bodies, and events added to a world that is already running.</summary>
public class ScenarioEventVocabularyTests
{
    private const string WorldJson = """
    { "name": "Sun", "mu": 1.17e18, "radius": 2.6e8, "children": [
      { "name": "Terra", "mu": 3.5316e12, "radius": 600000, "rotation": { "period": 21600, "epochAngle": 1, "epoch": 0 },
        "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 5000, "topAltitude": 70000 },
        "orbit": { "a": 1.36e10, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 }, "children": [
        { "name": "Luna", "mu": 6.5138398e10, "radius": 200000, "orbit": { "a": 1.2e7, "e": 0.01, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 1, "epoch": 0 } } ] } ] }
    """;
    private sealed record World(StarSystem System, SimClock Clock, SimulationModeController Vessels, BodyStateController Bodies)
    {
        internal string Save() => SaveGame.Save(System, Clock, Vessels, Bodies);
        internal World Reload() { var l = SaveGame.Load(Save()); return new(l.System, l.Clock, l.Controller, l.BodyController); }
        internal void Run(double seconds) { long end = Clock.TickCount + (long)(seconds * 50); while (Clock.TickCount < end) Vessels.Advance(end - Clock.TickCount); }
        internal ScenarioEventState State(string id) => Bodies.Events!.States.Single(s => s.Id == id);
        internal EventScenario Load(string events) => EventScenario.LoadFromJson("{\"events\":[" + events + "]}", System);
    }
    private static World New()
    {
        var system = StarSystem.LoadFromJson(WorldJson); var clock = new SimClock(.02); var vessels = new SimulationModeController(clock);
        return new(system, clock, vessels, new(system, clock, vessels, 5));
    }
    private const string Pit = """{ "type": "addCrater", "target": "Luna", "direction": [1, 0, 0], "radiusMeters": 900, "depthMeters": 100, "rimHeightMeters": 20 }""";

    [Fact]
    public void A_flag_releases_waiting_events_and_suppresses_others_across_a_save()
    {
        var w = New();
        w.Bodies.InstallEvents(w.Load($$"""
            { "id": "go", "triggers": [{ "type": "onFlag", "flag": "ready" }, { "type": "atTime", "seconds": 5 }], "effects": [{{Pit}}] },
            { "id": "never", "trigger": { "type": "atTime", "seconds": 8 }, "unlessFlag": "ready", "effects": [{{Pit}}] },
            { "id": "after-never", "trigger": { "type": "afterEvent", "eventId": "never", "delaySeconds": 0 }, "effects": [{{Pit}}] }
            """));
        w.Run(6); Assert.Equal(ScenarioEventPhase.Armed, w.State("go").Phase);
        w.Bodies.Events!.SetFlag("ready"); w.Bodies.Events.SetFlag("ready");
        var loaded = w.Reload(); Assert.Equal(w.Save(), loaded.Save()); Assert.True(loaded.Bodies.Events!.HasFlag("ready"));
        foreach (var world in new[] { w, loaded })
        {
            world.Run(4);
            Assert.Equal(ScenarioEventPhase.Resolved, world.State("go").Phase);
            Assert.Equal((ScenarioEventPhase.Skipped, "event-flag-suppressed"), (world.State("never").Phase, world.State("never").Rule));
            Assert.Equal(ScenarioEventPhase.Skipped, world.State("after-never").Phase);
            Assert.Single(world.System["Luna"].Craters);
        }
        Assert.Equal(w.Save(), loaded.Save());
    }

    [Fact]
    public void An_event_whose_moment_has_passed_is_skipped_rather_than_armed_forever()
    {
        var w = New();
        w.Bodies.InstallEvents(w.Load($$"""
            { "id": "chance", "trigger": { "type": "onFlag", "flag": "now" }, "expiresWith": "over", "effects": [{{Pit}}] },
            { "id": "taken", "trigger": { "type": "atTime", "seconds": 1 }, "expiresWith": "over", "effects": [{{Pit}}] },
            { "id": "over", "trigger": { "type": "atTime", "seconds": 3 }, "effects": [{{Pit}}] }
            """));
        w.Run(2); Assert.Equal(ScenarioEventPhase.Armed, w.State("chance").Phase);
        w.Run(2); Assert.Equal((ScenarioEventPhase.Skipped, "event-expired"), (w.State("chance").Phase, w.State("chance").Rule));
        Assert.Equal(ScenarioEventPhase.Resolved, w.State("taken").Phase);
        w.Bodies.Events!.SetFlag("now"); w.Run(2); Assert.Equal(2, w.System["Luna"].Craters.Count);
        Assert.Contains(EventScenario.Validate($$"""{"events":[{ "id": "a", "trigger": { "type": "atTime", "seconds": 1 }, "expiresWith": "a", "effects": [{{Pit}}] }]}""", w.System).Errors, e => e.Rule == "event-missing-dependency");
    }

    [Fact]
    public void Worlds_without_flags_save_as_they_did_before()
    {
        var w = New(); w.Bodies.InstallEvents(w.Load($$"""{ "id": "a", "trigger": { "type": "atTime", "seconds": 1 }, "effects": [{{Pit}}] }"""));
        Assert.DoesNotContain("Flags", w.Save(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, 45, 35, 300, 6000)]
    [InlineData(40, -100, 20, 80, 4000)]
    [InlineData(-65, 10, 70, 190, 9000)]
    [InlineData(5, 170, 12, 0, 3000)]
    public void An_angled_impactor_strikes_the_named_spot_and_its_crater_is_there(double latitude, double longitude, double angle, double heading, double speed)
    {
        var w = New();
        w.Bodies.InstallEvents(w.Load($$"""
            { "id": "throw", "trigger": { "type": "atTime", "seconds": 30 }, "effects": [ { "type": "spawnImpactor", "name": "Rock", "target": "Terra", "massKg": 1e11, "radiusMeters": 20,
              "approachSpeed": {{speed}}, "impactLatitude": {{latitude}}, "impactLongitude": {{longitude}}, "startAltitude": 400000, "entryAngleDegrees": {{angle}}, "headingDegrees": {{heading}} } ] },
            { "id": "scar", "triggers": [ { "type": "afterEvent", "eventId": "throw", "delaySeconds": 0 }, { "type": "onImpact", "target": "Terra", "impactor": "Rock" } ],
              "effects": [ { "type": "addCrater", "target": "Terra", "impactor": "Rock" } ] }
            """));
        w.Run(31); var rock = w.Vessels.Vessels.Single(v => v.Name == "Rock");
        Assert.InRange(rock.ParentRelativeState(w.Clock.CurrentSeconds).Position.Length, 960000, 1000100);
        w.Run(600);
        Assert.Equal(ScenarioEventPhase.Resolved, w.State("scar").Phase);
        var crater = Assert.Single(w.System["Terra"].Craters);
        double lat = latitude * Math.PI / 180, lon = longitude * Math.PI / 180;
        Vec3d aim = new(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), Math.Cos(lat) * Math.Sin(lon));
        Assert.True((crater.BodyFixedDirection - aim).Length * 600000 < 150, $"missed by {(crater.BodyFixedDirection - aim).Length * 600000:F0} m");
        Assert.InRange(crater.RadiusMeters, 1000, 20000);
        Assert.DoesNotContain(w.Vessels.Vessels, v => v.Name == "Rock");
    }

    [Fact]
    public void Someone_elses_landing_does_not_count_as_the_impact()
    {
        var w = New();
        w.Bodies.InstallEvents(w.Load($$"""
            { "id": "throw", "trigger": { "type": "atTime", "seconds": 9000 }, "effects": [ { "type": "spawnImpactor", "name": "Rock", "target": "Luna", "massKg": 1e11, "radiusMeters": 20, "approachSpeed": 3000, "impactLatitude": 0, "impactLongitude": 0 } ] },
            { "id": "named", "trigger": { "type": "onImpact", "target": "Luna", "impactor": "Rock" }, "effects": [{{Pit}}] },
            { "id": "any", "trigger": { "type": "onImpact", "target": "Luna" }, "effects": [{{Pit}}] }
            """));
        var luna = w.System["Luna"]; var ship = new Vessel("Ship", luna, OrbitalMechanics.FromStateVectors(new(200050, 0, 0), new(-1, 2, 0), luna.GravitationalParameter, 0), 1000, 3000);
        w.Vessels.Register(ship); w.Vessels.SwitchToPhysics(ship); w.Run(60);
        Assert.Equal(VesselMode.Landed, ship.Mode);
        Assert.Equal(ScenarioEventPhase.Resolved, w.State("any").Phase); Assert.Equal(ScenarioEventPhase.Armed, w.State("named").Phase);
    }

    [Fact]
    public void Nudging_a_moon_changes_its_orbit_by_exactly_that_much()
    {
        var w = New(); var luna = w.System["Luna"]; w.Run(10); double speed = luna.ParentRelativeState(10.02).Velocity.Length, a = luna.Orbit!.Value.SemiMajorAxis;
        w.Bodies.InstallEvents(w.Load("""{ "id": "push", "trigger": { "type": "atTime", "seconds": 10.02 }, "effects": [ { "type": "nudgeBody", "target": "Luna", "deltaV": [2, 0, 0] } ] }"""));
        w.Vessels.Advance(1);
        Assert.Equal(speed + 2, luna.ParentRelativeState(10.02).Velocity.Length, 9);
        Assert.InRange(luna.Orbit!.Value.SemiMajorAxis / a - 1, .007, .0076);   // 2 dv / v
    }

    [Fact]
    public void Events_can_join_a_running_world_and_be_saved_with_it()
    {
        var w = New(); string Timed(string id, double at) => $$"""{ "id": "{{id}}", "trigger": { "type": "atTime", "seconds": {{at}} }, "effects": [{{Pit}}] }""";
        var events = w.Bodies.AddEvents(w.Load(Timed("early", 5) + "," + Timed("late", 500)));
        w.Run(20);
        string before = w.Save();
        Assert.Throws<InvalidDataException>(() => w.Bodies.AddEvents(w.Load(Timed("early", 30)))); Assert.Equal(before, w.Save());
        Assert.Same(events, w.Bodies.AddEvents(w.Load(Timed("joined", 100) + "," + $$"""{ "id": "follow", "trigger": { "type": "afterEvent", "eventId": "joined", "delaySeconds": 10 }, "effects": [{{Pit}}] }""")));
        Assert.Equal(["early", "late", "joined", "follow"], events.States.Select(s => s.Id));
        Assert.Equal(ScenarioEventPhase.Resolved, w.State("early").Phase);
        var loaded = w.Reload(); Assert.Equal(w.Save(), loaded.Save());
        w.Run(600); loaded.Run(600); Assert.Equal(w.Save(), loaded.Save());
        Assert.All(w.Bodies.Events!.States, s => Assert.Equal(ScenarioEventPhase.Resolved, s.Phase));
        Assert.Equal(110 * 50, w.State("follow").FinishedTick!.Value.Ticks);
    }

    [Fact]
    public void A_heavy_comet_passing_a_planet_does_not_adopt_it()
    {
        // At periapsis 8e8 m inside Terra's orbit, well within the sphere its semi-major axis would give it.
        string comet = """{ "name": "Visitor", "mu": 2e13, "radius": 9000, "orbit": { "a": 3.2e11, "e": 0.96, "i": 0.05, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 } },""";
        string world = WorldJson.Replace("{ \"name\": \"Terra\"", comet + "{ \"name\": \"Terra\"");
        var system = StarSystem.LoadFromJson(world); var visitor = system["Visitor"];
        Assert.Equal(3.2e11 * .04 * Math.Pow(2e13 / 1.17e18, .4), visitor.SoiRadius, 0);
        double gap = (visitor.AbsolutePosition(0) - system["Terra"].AbsolutePosition(0)).Length;
        Assert.InRange(gap, visitor.SoiRadius, 3.2e11 * Math.Pow(2e13 / 1.17e18, .4));
        var clock = new SimClock(.02); var bodies = new BodyStateController(system, clock, new SimulationModeController(clock), 1);
        var tx = bodies.BeginTransaction(); tx.SetState(system["Luna"], system["Luna"].ParentRelativeState(0)); bodies.Commit(tx);
        Assert.Same(system.Root, system["Terra"].Parent);
    }

    [Theory]
    [InlineData(-20, 4, 90, 1.0e6)]
    [InlineData(40, -10, 200, 3.0e6)]
    public void An_encounter_brings_the_intruder_past_the_moon_at_the_distance_asked(double angle, double inclination, double phase, double miss)
    {
        var w = New(); var luna = w.System["Luna"]; var terra = w.System["Terra"]; w.Run(1000);
        w.Bodies.InstallEvents(w.Load($$"""
            { "id": "come", "trigger": { "type": "atTime", "seconds": 1000.02 }, "effects": [ { "type": "spawnIntruder", "name": "Visitor", "parent": "Sun", "mu": 2e12, "blackHole": true, "mode": "soi",
            "encounter": { "body": "Luna", "afterSeconds": 6000000, "missDistance": {{miss}}, "semiMajorAxis": 1.2e11, "approachAngleDegrees": {{angle}}, "inclinationDegrees": {{inclination}}, "phaseDegrees": {{phase}} } }
            ] }
            """));
        w.Vessels.Advance(1); var state = w.State("come"); Assert.Equal(ScenarioEventPhase.Resolved, state.Phase);
        double at = double.Parse(state.Detail!.Split("t = ")[1].Split(' ')[0]); Assert.InRange(at, 6001000, 6001000 + 2 * 1.45e5);
        var visitor = w.System["Visitor"];
        double nearest = Enumerable.Range(-300, 601).Min(k => (visitor.AbsolutePosition(at + k) - luna.AbsolutePosition(at + k)).Length);
        Assert.InRange(nearest, miss * .999, miss * 1.001);
        Vec3d out1 = terra.AbsolutePosition(at).Normalized(), moon = luna.ParentRelativeState(at).Position.Normalized();
        Assert.Equal(Math.Cos(phase * Math.PI / 180), Vec3d.Dot(out1, moon), 4);
        Vec3d behind = visitor.AbsolutePosition(at) - luna.AbsolutePosition(at); Assert.True(Vec3d.Dot(behind, luna.ParentRelativeState(at).Velocity) <= 0);
        Assert.InRange(visitor.Orbit!.Value.SemiMajorAxis, 1.19e11, 1.21e11);
    }

    [Theory]
    [InlineData("""{ "type": "spawnIntruder", "name": "V", "parent": "Sun", "mu": 1, "radiusMeters": 1, "mode": "soi", "position": [1, 2, 3] }""", "event-schema")]
    [InlineData("""{ "type": "spawnIntruder", "name": "V", "parent": "Terra", "mu": 1, "radiusMeters": 1, "mode": "soi", "encounter": { "body": "Luna", "afterSeconds": 1, "missDistance": 1, "semiMajorAxis": 1 } }""", "event-schema")]
    [InlineData("""{ "type": "spawnIntruder", "name": "V", "parent": "Sun", "mu": 1, "radiusMeters": 1, "mode": "soi", "encounter": { "body": "Nowhere", "afterSeconds": 1, "missDistance": 1, "semiMajorAxis": 1 } }""", "event-unknown-body")]
    [InlineData("""{ "type": "addCrater", "target": "Luna", "impactor": "Ghost" }""", "event-missing-output")]
    [InlineData("""{ "type": "addCrater", "target": "Luna", "direction": [1, 0, 0] }""", "event-schema")]
    [InlineData("""{ "type": "addCrater", "target": "Luna", "radiusMeters": 5, "depthMeters": 1, "rimHeightMeters": 1 }""", "event-schema")]
    [InlineData("""{ "type": "nudgeBody", "target": "Luna", "deltaV": [1, 0] }""", "event-schema")]
    [InlineData("""{ "type": "spawnImpactor", "target": "Luna", "massKg": 1, "radiusMeters": 1, "approachSpeed": 9, "impactLatitude": 0, "impactLongitude": 0, "entryAngleDegrees": 30 }""", "event-schema")]
    [InlineData("""{ "type": "spawnImpactor", "target": "Luna", "massKg": 1, "radiusMeters": 1, "approachSpeed": 9, "impactLatitude": 0, "impactLongitude": 0, "entryAngleDegrees": 90, "headingDegrees": 0 }""", "event-invalid-number")]
    public void Mistakes_are_named(string effect, string rule) =>
        Assert.Contains(EventScenario.Validate("{\"events\":[{\"id\":\"x\",\"trigger\":{\"type\":\"atTime\",\"seconds\":0},\"effects\":[" + effect + "]}]}", New().System).Errors, e => e.Rule == rule);
}
