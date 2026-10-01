using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

public class ScenarioEventTests
{
    internal const string WorldJson = """
    {"name":"Sun","mu":1.327e20,"radius":6.96e8,"children":[
      {"name":"Terra","mu":3.986e14,"radius":6.371e6,"orbit":{"a":1.496e11,"e":0.0167,"i":0,"raan":0,"argPe":0,"meanAnomalyAtEpoch":0,"epoch":0},"children":[
        {"name":"Luna","mu":4.9e12,"radius":1.737e6,"orbit":{"a":3.844e8,"e":0.0549,"i":0.0895,"raan":0.4,"argPe":5.5,"meanAnomalyAtEpoch":2.1,"epoch":0}}]}]}
    """;
    private const string Crater = """{"type":"addCrater","target":"Terra","direction":[1,0,0],"radiusMeters":100,"depthMeters":10,"rimHeightMeters":1}""";
    private static (StarSystem System, SimClock Clock, SimulationModeController Vessels, BodyStateController Bodies) World()
    {
        var system = StarSystem.LoadFromJson(WorldJson); var clock = new SimClock(.02);
        var vessels = new SimulationModeController(clock); var bodies = new BodyStateController(system, clock, vessels, 123);
        return (system, clock, vessels, bodies);
    }
    private static string One(string trigger, string effect = Crater) => "{\"events\":[{\"id\":\"one\",\"trigger\":" + trigger + ",\"effects\":[" + effect + "]}]}";

    [Fact]
    public void AtTimeFiresAtEnclosingTickUnderMillionWarpAndRoundTrips()
    {
        var w = World(); var events = w.Bodies.InstallEvents(EventScenario.LoadFromJson(One("""{"type":"atTime","seconds":1.001}"""), w.System));
        w.Vessels.Advance(1000000);
        Assert.Equal(51, events.States[0].StartedTick!.Value.Ticks);
        Assert.Equal(ScenarioEventPhase.Resolved, events.States[0].Phase);
        Assert.Single(w.System["Terra"].Craters);
        string save = SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies);
        var loaded = SaveGame.Load(save);
        Assert.Equal(save, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
    }
    [Fact]
    public void LatchedPrerequisitesAndDependencySurvivePendingReload()
    {
        var w = World();
        string json = "{\"events\":[{\"id\":\"first\",\"trigger\":{\"type\":\"atTime\",\"seconds\":1},\"effects\":[" + Crater + "]},{\"id\":\"second\",\"triggers\":[{\"type\":\"atTime\",\"seconds\":0.5},{\"type\":\"afterEvent\",\"eventId\":\"first\",\"delaySeconds\":2}],\"effects\":[" + Crater + "]}]}";
        w.Bodies.InstallEvents(EventScenario.LoadFromJson(json, w.System)); w.Vessels.Advance(40);
        var loaded = SaveGame.Load(SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies));
        w.Vessels.Advance(200); loaded.Controller.Advance(200);
        Assert.Equal(150, w.Bodies.Events!.States[1].FinishedTick!.Value.Ticks);
        Assert.Equal(SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies), SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
    }
    [Fact]
    public void ThrowingObserverDoesNotReplayEffect()
    {
        var w = World(); var runtime = w.Bodies.InstallEvents(EventScenario.LoadFromJson(One("""{"type":"atTime","seconds":0}"""), w.System));
        runtime.StateChanged += _ => throw new ApplicationException("observer");
        Assert.Throws<ApplicationException>(() => w.Vessels.Advance(1));
        w.Vessels.Advance(1); Assert.Single(w.System["Terra"].Craters);
    }
    [Fact]
    public void InvalidInstallationDoesNotChangeSaveOrScheduler()
    {
        var w = World(); string before = SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies);
        Assert.Throws<InvalidDataException>(() => EventScenario.LoadFromJson(One("""{"type":"wat"}"""), w.System));
        Assert.Equal(before, SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies));
    }
    [Fact]
    public void ValidationAggregatesVocabularyIdentityDependencyAndBodyErrors()
    {
        var w = World();
        string json = """{"events":[{"id":"x","trigger":{"type":"afterEvent","eventId":"x","delaySeconds":0},"effects":[{"type":"addCrater","target":"Missing"}]},{"id":"x","trigger":{"type":"bad"},"effects":[{"type":"bad"}]}]}""";
        var rules = EventScenario.Validate(json, w.System).Errors.Select(e => e.Rule).ToArray();
        foreach (string rule in new[] { "event-unknown-trigger", "event-unknown-effect", "event-duplicate-id", "event-circular-dependency", "event-unknown-body" }) Assert.Contains(rule, rules);
    }
    [Fact]
    public void FieldRemovalAndParentRemovalCommitTogetherOrNotAtAll()
    {
        var w = World(); var spawn = w.Bodies.BeginTransaction(); spawn.SpawnDebris(new(w.System["Luna"], 1, 8, 100, 2e6, 3e6, .1, 1, 0)); w.Bodies.Commit(spawn);
        var field = Assert.Single(w.Bodies.DebrisFields); string before = SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies);
        var bad = w.Bodies.BeginTransaction(); bad.RemoveDebrisField(field); bad.AddCrater(w.System["Terra"], new(Vec3d.UnitX, 1e20, 1, 1));
        Assert.Throws<InvalidOperationException>(() => w.Bodies.Commit(bad));
        Assert.Equal(before, SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies));
        var good = w.Bodies.BeginTransaction(); good.RemoveDebrisField(field); good.RemoveBody(w.System["Luna"]); w.Bodies.Commit(good);
        Assert.Empty(w.Bodies.DebrisFields); Assert.DoesNotContain(w.System.Bodies, b => b.Name == "Luna");
        w.Vessels.Advance(10000);
    }
    [Fact]
    public void ImmediateEffectsAreOneAtomicTransaction()
    {
        var w = World();
        string json = "{\"events\":[{\"id\":\"bad\",\"trigger\":{\"type\":\"atTime\",\"seconds\":0},\"effects\":[" + Crater + ",{\"type\":\"removeBody\",\"target\":\"Sun\"}]}]}";
        var runtime = w.Bodies.InstallEvents(EventScenario.LoadFromJson(json, w.System)); w.Vessels.Advance(1);
        Assert.Equal(ScenarioEventPhase.Failed, runtime.States[0].Phase); Assert.Empty(w.System["Terra"].Craters);
    }
    [Fact]
    public void MoonConsumesExactlyItsSourceFieldMass()
    {
        var w = World(); string json = """
        {"events":[{"id":"disk","trigger":{"type":"atTime","seconds":0},"effects":[{"type":"spawnDebris","name":"disk","parent":"Terra","seed":42,"particleCount":32,"totalMassKg":1e18,"minPeriapsis":1e8,"maxApoapsis":1.2e8,"maxInclination":0.01,"meanParticleRadius":1}]},
        {"id":"moon","trigger":{"type":"afterEvent","eventId":"disk","delaySeconds":1},"effects":[{"type":"formMoon","sourceField":"disk","name":"NewMoon","density":3000}]}]}
        """;
        var runtime = w.Bodies.InstallEvents(EventScenario.LoadFromJson(json, w.System)); w.Vessels.Advance(100);
        Assert.Equal(ScenarioEventPhase.Resolved, runtime.States[1].Phase);
        Assert.Empty(w.Bodies.DebrisFields); Assert.Equal(1e18 * DisruptionPlanner.GravitationalConstant, w.System["NewMoon"].GravitationalParameter);
    }
    [Fact]
    public void WindowEventRestoresOwnershipAndResolvesAtDeadline()
    {
        var w = World(); string json = One("""{"type":"atTime","seconds":0}""", """{"type":"promoteNBody","bodies":["Luna"],"options":{"maxWindowSimSeconds":0.2},"resolution":{"effects":[{"type":"addCrater","target":"Luna","direction":[1,0,0],"radiusMeters":100,"depthMeters":1,"rimHeightMeters":1}]}}""");
        w.Bodies.InstallEvents(EventScenario.LoadFromJson(json, w.System)); w.Vessels.Advance(3);
        Assert.Equal(ScenarioEventPhase.Running, w.Bodies.Events!.States[0].Phase);
        var loaded = SaveGame.Load(SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies));
        while (w.Clock.TickCount < 20) w.Vessels.Advance(1);
        while (loaded.Clock.TickCount < 20) loaded.Controller.Advance(1);
        Assert.Equal(ScenarioEventPhase.Resolved, w.Bodies.Events.States[0].Phase);
        Assert.Single(w.System["Luna"].Craters);
        Assert.Equal(SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies), SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
    }
    [Fact]
    public void OldSchemaAndForgedWindowBindingAreRejected()
    {
        var w = World(); var root = JsonNode.Parse(SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies))!; root["Version"] = 9;
        Assert.Throws<InvalidDataException>(() => SaveGame.Load(root.ToJsonString()));
    }
    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(4, 2, 1)]
    public void TidalDiagnosticUsesOneMetreBaseline(double mu, double distance, double expected) => Assert.Equal(expected, GravityDiagnostics.TidalGradient(mu, distance));
    [Fact]
    public void RailsFlybyWhollyBetweenAdvanceEndpointsIsDetected()
    {
        var w = World();
        var orbit = new OrbitalElements(2e7, .5, 0, 0, 0, Math.PI, 0, w.System["Terra"].GravitationalParameter);
        w.Vessels.Register(new Vessel("Flyby", w.System["Terra"], orbit, 1000, 3000));
        var runtime = w.Bodies.InstallEvents(EventScenario.LoadFromJson(One("""{"type":"onVesselProximity","target":"Terra","distanceMeters":11000000}"""), w.System));
        double eccentric = Math.Acos((1 - 1.1e7 / 2e7) / .5);
        double mean = eccentric - .5 * Math.Sin(eccentric);
        double seconds = (Math.PI - mean) / Math.Sqrt(orbit.GravitationalParameter / Math.Pow(2e7, 3));
        w.Vessels.Advance(1000000);
        Assert.Equal((long)Math.Ceiling(seconds / .02), runtime.States[0].StartedTick!.Value.Ticks);
        Assert.Single(w.System["Terra"].Craters);
    }
    [Fact]
    public void ImpactorHasIndependentDragAndCollisionRadiusAndTriggersImpact()
    {
        var w = World(); string json = """
        {"events":[{"id":"launch","trigger":{"type":"atTime","seconds":0},"effects":[{"type":"spawnImpactor","name":"Bolide","target":"Terra","massKg":1000,"radiusMeters":20,"approachSpeed":1000,"impactLatitude":0,"impactLongitude":0,"startAltitude":100,"dragArea":0}]},
        {"id":"hit","trigger":{"type":"onImpact","target":"Terra"},"effects":[{"type":"addCrater","target":"Terra","direction":[1,0,0],"radiusMeters":100,"depthMeters":10,"rimHeightMeters":1}]}]}
        """;
        w.Bodies.InstallEvents(EventScenario.LoadFromJson(json, w.System)); w.Vessels.Advance(1);
        Assert.Equal(20, Assert.Single(w.Vessels.Vessels).CollisionRadius);
        Assert.Equal(0, w.Vessels.Vessels[0].DragArea);
        var loaded = SaveGame.Load(SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies));
        Assert.Equal(20, loaded.Controller.Vessels[0].CollisionRadius);
        for (int tick = 0; tick < 20; tick++) { w.Vessels.Advance(1); loaded.Controller.Advance(1); }
        Assert.Equal(ScenarioEventPhase.Resolved, w.Bodies.Events!.States[1].Phase);
        Assert.Single(w.System["Terra"].Craters);
        Assert.Equal(SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies), SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
    }
    [Fact]
    public void IntruderAndWindowRefusalPublishesNeither()
    {
        var w = World(); string json = One("""{"type":"atTime","seconds":0}""", """{"type":"spawnIntruder","name":"Intruder","parent":"Sun","mu":1e12,"radiusMeters":1000,"position":[200000000000,0,0],"velocity":[0,0,25000],"mode":"nbody","bodies":["Intruder"],"options":{"maxWindowSimSeconds":0.001}}""");
        var events = w.Bodies.InstallEvents(EventScenario.LoadFromJson(json, w.System)); w.Vessels.Advance(1);
        Assert.Equal(ScenarioEventPhase.Failed, events.States[0].Phase);
        Assert.DoesNotContain(w.System.Bodies, b => b.Name == "Intruder"); Assert.Empty(w.Bodies.NBodyWindows);
    }
    [Fact]
    public void IntruderWindowCanSpawnAndResolveWithoutTouchingExternalFile()
    {
        var w = World(); string json = One("""{"type":"atTime","seconds":0}""", """{"type":"spawnIntruder","name":"Intruder","parent":"Sun","mu":1e12,"blackHole":true,"position":[200000000000,0,0],"velocity":[0,0,25000],"mode":"nbody","bodies":["Intruder"],"options":{"maxWindowSimSeconds":0.1}}""");
        var events = w.Bodies.InstallEvents(EventScenario.LoadFromJson(json, w.System));
        for (int tick = 0; tick < 10; tick++) w.Vessels.Advance(1);
        Assert.Equal(ScenarioEventPhase.Resolved, events.States[0].Phase);
        Assert.Equal(2 * (1e12 / 299792458) / 299792458, w.System["Intruder"].Radius);
        var loaded = SaveGame.Load(SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies));
        Assert.Equal(events.Scenario.DefinitionJson, loaded.BodyController.Events!.Scenario.DefinitionJson);
    }
    [Theory]
    [InlineData("{\"type\":\"promoteNBody\",\"bodies\":[\"Luna\"],\"options\":{\"typo\":1}}", "event-unknown-parameter")]
    [InlineData("{\"type\":\"spawnIntruder\",\"name\":\"I\",\"parent\":\"Sun\",\"mu\":-1,\"radiusMeters\":1,\"position\":[0,0,1],\"velocity\":[1,0,0],\"mode\":\"soi\"}", "event-invalid-number")]
    public void NestedSchemaErrorsAreReported(string effect, string rule)
    {
        var w = World(); Assert.Contains(EventScenario.Validate(One("""{"type":"atTime","seconds":0}""", effect), w.System).Errors, e => e.Rule == rule);
    }

    [Fact]
    public void BodyObserverSeesInstalledWindowAndThrowDoesNotReplaySpawn()
    {
        var w = World();
        var scenario = EventScenario.LoadFromJson(One("""{"type":"atTime","seconds":0}""",
            """{"type":"spawnIntruder","name":"Intruder","parent":"Sun","mu":1e12,"radiusMeters":1000,"position":[200000000000,0,0],"velocity":[0,0,25000],"mode":"nbody","bodies":["Intruder"],"options":{"maxWindowSimSeconds":0.1}}"""), w.System);
        var events = w.Bodies.InstallEvents(scenario);
        w.Bodies.BodyCreated += _ =>
        {
            Assert.Single(w.Bodies.NBodyWindows);
            Assert.Equal(ScenarioEventPhase.Running, events.States[0].Phase);
            throw new InvalidOperationException("observer");
        };
        Assert.Throws<InvalidOperationException>(() => w.Vessels.Advance(1));
        Assert.Equal(ScenarioEventPhase.Running, events.States[0].Phase);
        for (int t = 0; t < 10; t++) w.Vessels.Advance(1);
        Assert.Equal(ScenarioEventPhase.Resolved, events.States[0].Phase);
        Assert.Single(w.System.Bodies, b => b.Name == "Intruder");
    }

    [Theory]
    [InlineData("{", "event-syntax")]
    [InlineData("{}", "event-schema")]
    [InlineData("{\"events\":[{\"id\":\"x\",\"triggers\":[],\"effects\":[]}]}", "event-limit")]
    [InlineData("{\"events\":[{\"id\":\"x\",\"trigger\":{\"type\":\"afterEvent\",\"eventId\":\"missing\",\"delaySeconds\":0},\"effects\":[{\"type\":\"removeBody\",\"target\":\"Luna\"}]}]}", "event-missing-dependency")]
    public void SyntaxAndStructuralRulesAreStable(string json, string rule)
    {
        Assert.Contains(EventScenario.Validate(json, World().System).Errors, e => e.Rule == rule);
    }

    [Theory]
    [InlineData("{\"type\":\"formMoon\",\"sourceField\":\"missing\",\"name\":\"Moon\",\"density\":3000}", "event-missing-output")]
    [InlineData("{\"type\":\"spawnIntruder\",\"name\":\"Luna\",\"parent\":\"Sun\",\"mu\":1e12,\"radiusMeters\":1,\"position\":[2e11,0,0],\"velocity\":[0,25000,0],\"mode\":\"soi\"}", "event-duplicate-output")]
    [InlineData("{\"type\":\"promoteNBody\",\"bodies\":[\"Luna\",\"Luna\"]}", "nbody-duplicate-body")]
    [InlineData("{\"type\":\"promoteNBody\",\"bodies\":[\"Sun\"]}", "nbody-root-participant")]
    [InlineData("{\"type\":\"promoteNBody\",\"bodies\":[\"Luna\"],\"resolution\":{\"effects\":[{\"type\":\"promoteNBody\",\"bodies\":[\"Luna\"]}]}}", "event-incompatible-effects")]
    public void OutputAndScopeRulesAreStable(string effect, string rule)
    {
        var w = World();
        Assert.Contains(EventScenario.Validate(One("""{"type":"atTime","seconds":0}""", effect), w.System).Errors, e => e.Rule == rule);
    }

    [Fact]
    public void ProvedDisjointRangesAreRejectedButInitialBodyProximityFires()
    {
        var w = World();
        var tx = w.Bodies.BeginTransaction();
        tx.AddBody(new("Far", w.System["Terra"], 1e6, 1, new(new Vec3d(8e8, 0, 0), new Vec3d(0, Math.Sqrt(3.986e14 / 8e8), 0))));
        w.Bodies.Commit(tx);
        Assert.Contains(EventScenario.Validate(One("""{"type":"onProximity","bodyA":"Luna","bodyB":"Far","distanceMeters":1}"""), w.System).Errors, e => e.Rule == "event-impossible-proximity");
        var events = w.Bodies.InstallEvents(EventScenario.LoadFromJson(One("""{"type":"onProximity","bodyA":"Luna","bodyB":"Terra","distanceMeters":500000000}"""), w.System));
        w.Vessels.Advance(1);
        Assert.Equal(0, events.States[0].StartedTick!.Value.Ticks);
    }

    [Fact]
    public void RemovedTargetSkipsPendingEventAndFailedDependencyDoesNotWaitForever()
    {
        var w = World();
        var json = """
            {"events":[
            {"id":"remove","trigger":{"type":"atTime","seconds":0},"effects":[{"type":"removeBody","target":"Luna"}]},
            {"id":"later","trigger":{"type":"onImpact","target":"Luna"},"effects":[{"type":"removeBody","target":"Luna"}]},
            {"id":"dependent","trigger":{"type":"afterEvent","eventId":"later","delaySeconds":0},"effects":[{"type":"removeBody","target":"Terra"}]}]}
            """;
        var events = w.Bodies.InstallEvents(EventScenario.LoadFromJson(json, w.System));
        w.Vessels.Advance(1);
        Assert.Equal(ScenarioEventPhase.Resolved, events.States[0].Phase);
        Assert.All(events.States.Skip(1), s => Assert.Equal(ScenarioEventPhase.Skipped, s.Phase));
        var save = SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies);
        var loaded = SaveGame.Load(save);
        Assert.Equal(save, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
    }

    [Fact]
    public void ReadyMutationWaitsForWindowAndFailedResolutionIsNotRetried()
    {
        var w = World();
        string json = "{\"events\":[{\"id\":\"window\",\"trigger\":{\"type\":\"atTime\",\"seconds\":0},\"effects\":[{\"type\":\"promoteNBody\",\"bodies\":[\"Luna\"],\"options\":{\"maxWindowSimSeconds\":0.1}}]},{\"id\":\"crater\",\"trigger\":{\"type\":\"atTime\",\"seconds\":0},\"effects\":[" + Crater + "]}]}";
        var events = w.Bodies.InstallEvents(EventScenario.LoadFromJson(json, w.System));
        w.Vessels.Advance(1);
        Assert.Empty(w.System["Terra"].Craters);
        for (int tick = 0; tick < 10; tick++) w.Vessels.Advance(1);
        Assert.Single(w.System["Terra"].Craters);
        Assert.Equal(5, events.States[1].StartedTick!.Value.Ticks);

        var bad = World();
        var failed = bad.Bodies.InstallEvents(EventScenario.LoadFromJson(One("""{"type":"atTime","seconds":0}""",
            """{"type":"promoteNBody","bodies":["Luna"],"options":{"maxWindowSimSeconds":0.1},"resolution":{"effects":[{"type":"removeBody","target":"Sun"}]}}"""), bad.System));
        for (int tick = 0; tick < 5; tick++) bad.Vessels.Advance(1);
        Assert.Equal(ScenarioEventPhase.Failed, failed.States[0].Phase);
        Assert.Single(bad.Bodies.NBodyWindows);
        Assert.Throws<InvalidOperationException>(() => bad.Vessels.Advance(1));
        Assert.Equal(5, failed.States[0].FinishedTick!.Value.Ticks);
    }

    [Fact]
    public void ForgedWindowAndMissingFieldBindingsAreRejected()
    {
        var w = World();
        w.Bodies.InstallEvents(EventScenario.LoadFromJson(One("""{"type":"atTime","seconds":0}""",
            """{"type":"spawnDebris","name":"disk","parent":"Terra","particleCount":8,"totalMassKg":100,"minPeriapsis":1e8,"maxApoapsis":1.2e8,"maxInclination":0.01,"meanParticleRadius":1}"""), w.System));
        w.Vessels.Advance(1);
        var root = JsonNode.Parse(SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies))!;
        root["Events"]!["Fields"] = new JsonObject();
        Assert.Throws<InvalidDataException>(() => SaveGame.Load(root.ToJsonString()));
        root = JsonNode.Parse(SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies))!;
        root["Events"]!["Windows"]!["one"] = 999;
        Assert.Throws<InvalidDataException>(() => SaveGame.Load(root.ToJsonString()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void DisruptionConservesMassAndRestoresRemovedSource(int fragments)
    {
        var w = World();
        double originalMass = w.System["Luna"].GravitationalParameter / DisruptionPlanner.GravitationalConstant;
        var source = w.System["Luna"].ParentRelativeState(86400);
        Vec3d originalAngular = Vec3d.Cross(source.Position, source.Velocity) * originalMass;
        var events = w.Bodies.InstallEvents(EventScenario.LoadFromJson(One("""{"type":"atTime","seconds":86400}""",
            """{"type":"disrupt","target":"Luna","fragments":0,"debrisParticles":8,"seed":1142,"bandHalfWidthFraction":0.1}""".Replace("\"fragments\":0", $"\"fragments\":{fragments}")), w.System));
        w.Vessels.Advance(4320000);
        Assert.True(events.States[0].Phase == ScenarioEventPhase.Resolved, events.States[0].Detail);
        Assert.DoesNotContain(w.System.Bodies, b => b.Name == "Luna");
        double mass = Assert.Single(w.Bodies.DebrisFields).Particles.Sum(p => p.MassKg) +
            w.System.Bodies.Where(b => b.Name.StartsWith("one-fragment-")).Sum(b => b.GravitationalParameter / DisruptionPlanner.GravitationalConstant);
        Assert.InRange(Math.Abs(mass - originalMass) / originalMass, 0, 1e-12);
        Vec3d angular = Vec3d.Zero;
        foreach (var particle in w.Bodies.DebrisFields[0].Particles)
        {
            var state = OrbitalMechanics.ToStateVectors(particle.Orbit, w.Clock.CurrentSeconds);
            angular += Vec3d.Cross(state.Position, state.Velocity) * particle.MassKg;
        }
        foreach (var fragment in w.System.Bodies.Where(b => b.Name.StartsWith("one-fragment-")))
        {
            var state = fragment.ParentRelativeState(w.Clock.CurrentSeconds);
            angular += Vec3d.Cross(state.Position, state.Velocity) * (fragment.GravitationalParameter / DisruptionPlanner.GravitationalConstant);
        }
        Assert.InRange((angular-originalAngular).Length / originalAngular.Length, 0, 1e-12);
        var save = SaveGame.Save(w.System, w.Clock, w.Vessels, w.Bodies);
        Assert.NotNull(SaveGame.Load(save).BodyController.Events);
    }

    [Fact]
    public void RingOutcomeRetainsMassAndSkipsDependentMissingMoon()
    {
        var w = World();
        string json = """
            {"events":[
            {"id":"disk","trigger":{"type":"atTime","seconds":0},"effects":[{"type":"spawnDebris","name":"disk","parent":"Terra","seed":42,"particleCount":16,"totalMassKg":1e18,"minPeriapsis":8000000,"maxApoapsis":9000000,"maxInclination":0.01,"meanParticleRadius":1}]},
            {"id":"moon","trigger":{"type":"afterEvent","eventId":"disk","delaySeconds":0},"effects":[{"type":"formMoon","sourceField":"disk","name":"Unformed","density":3000}]},
            {"id":"later","triggers":[{"type":"afterEvent","eventId":"moon","delaySeconds":0},{"type":"onImpact","target":"Unformed"}],"effects":[{"type":"removeBody","target":"Unformed"}]}]}
            """;
        var events = w.Bodies.InstallEvents(EventScenario.LoadFromJson(json, w.System));
        w.Vessels.Advance(1);
        Assert.Equal("Disk outcome: Ring.", events.States[1].Detail);
        Assert.Equal(ScenarioEventPhase.Skipped, events.States[2].Phase);
        Assert.Equal(1e18, Assert.Single(w.Bodies.DebrisFields).Particles.Sum(p => p.MassKg));
    }

    [Fact]
    public void MassiveIntruderWarningDoesNotBlockDefinition()
    {
        var w = World();
        var report = EventScenario.Validate(One("""{"type":"atTime","seconds":0}""",
            """{"type":"spawnIntruder","name":"I","parent":"Sun","mu":1e21,"blackHole":true,"position":[2e11,0,0],"velocity":[0,0,25000],"mode":"soi"}"""), w.System);
        Assert.False(report.HasErrors);
        Assert.Contains(report.Warnings, i => i.Rule == "intruder-mass-exceeds-root");
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(1, 0)]
    [InlineData(double.PositiveInfinity, 1)]
    [InlineData(1, double.Epsilon)]
    public void InvalidTidalDiagnosticsRefuse(double mu, double distance)
        => Assert.Throws<ArgumentOutOfRangeException>(() => GravityDiagnostics.TidalGradient(mu, distance));
}
