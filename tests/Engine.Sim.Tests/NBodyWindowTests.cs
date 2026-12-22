using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

public class NBodyWindowTests
{
    private const string Definition = """
        {"name":"Sun","mu":1e20,"radius":1e7,"children":[
          {"name":"Planet","mu":1e14,"radius":1e5,
           "orbit":{"a":1e9,"e":0,"i":0,"raan":0,"argPe":0,"meanAnomalyAtEpoch":0,"epoch":0}}]}
        """;
    private static (StarSystem System, SimClock Clock, SimulationModeController Vessels, BodyStateController Bodies) World(string json = Definition)
    {
        var system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(.02);
        var vessels = new SimulationModeController(clock);
        return (system, clock, vessels, new BodyStateController(system, clock, vessels, 42));
    }

    [Fact]
    public void SinglePromotedBodyTracksItsExternalRailsAttractor()
    {
        var world = World();
        var body = world.System["Planet"];
        var original = body.Orbit!.Value;
        var window = world.Bodies.PromoteToNBody([body], new());
        Assert.Single(world.Bodies.NBodyWindows);
        world.Vessels.Advance(1000);
        Assert.Equal(world.Clock.Now, window.CurrentTick);
        var expected = OrbitalMechanics.ToStateVectors(original, world.Clock.CurrentSeconds);
        var measured = body.AbsoluteState(world.Clock.CurrentSeconds);
        Assert.True((expected.Position - measured.Position).Length / expected.Position.Length < 1e-9);
        Assert.True((expected.Velocity - measured.Velocity).Length / expected.Velocity.Length < 1e-9);
    }

    [Fact]
    public void QueryingFutureStatesDoesNotAdvanceTheWindow()
    {
        var world = World(); var body = world.System["Planet"];
        var window = world.Bodies.PromoteToNBody([body], new());
        var current = window.States[0];
        string beforeSave = SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies);
        var future = body.AbsoluteState(100);
        Assert.NotEqual(current.RootFrameState, future);
        Assert.Equal(current, window.States[0]);
        Assert.Equal(0, world.Clock.TickCount);
        Assert.Equal(new SimTime(0), window.CurrentTick);
        Assert.Equal(beforeSave, SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies));
    }

    [Fact]
    public void PromotionAndDemotionPreserveBodyAndOrbitingVesselState()
    {
        var world = World(); var body = world.System["Planet"];
        var vessel = new Vessel("Ship", body, new OrbitalElements(1e6, .01, 0, 0, 0, 0, 0, body.GravitationalParameter), 1000, 3000);
        world.Vessels.Register(vessel);
        var beforeBody = body.AbsoluteState(0);
        var beforeVessel = vessel.AbsolutePosition(0);
        double originalSoi = body.SoiRadius;
        var window = world.Bodies.PromoteToNBody([body], new());
        Assert.NotEqual(originalSoi, body.SoiRadius);
        Assert.Equal(beforeBody, body.AbsoluteState(0));
        Assert.Equal(beforeVessel, vessel.AbsolutePosition(0));
        world.Bodies.ResolveWindow(window);
        Assert.True(window.IsResolved);
        Assert.Empty(world.Bodies.NBodyWindows);
        Assert.True((body.AbsolutePosition(0) - beforeBody.Position).Length < .001);
        Assert.True((vessel.AbsolutePosition(0) - beforeVessel).Length < .001);
        Assert.True(Math.Abs(body.SoiRadius / originalSoi - 1) < 1e-9);
    }

    [Fact]
    public void FailedPhysicsStepLeavesWindowAndClockAtTheirOriginalTick()
    {
        var world = World(); var body = world.System["Planet"];
        var vessel = new Vessel("Ship", body, new OrbitalElements(1e6, .01, 0, 0, 0, 0, 0, body.GravitationalParameter), 1000, 1);
        world.Vessels.Register(vessel); world.Vessels.SwitchToPhysics(vessel);
        var window = world.Bodies.PromoteToNBody([body], new());
        var before = window.States[0];
        vessel.ThrustNewtons = 1e12;
        Assert.Throws<InvalidOperationException>(() => world.Vessels.Advance(1));
        Assert.Equal(0, world.Clock.TickCount);
        Assert.Equal(new SimTime(0), window.CurrentTick);
        Assert.Equal(before, window.States[0]);
        vessel.ThrustNewtons = 0;
        world.Vessels.Advance(1);
        Assert.Equal(new SimTime(1), window.CurrentTick);
    }

    [Fact]
    public void RefusedResolutionLeavesWindowActiveAndBodiesUnchanged()
    {
        var world = World(); var body = world.System["Planet"];
        var window = world.Bodies.PromoteToNBody([body], new());
        var state = window.States[0]; long generation = world.Bodies.Generation;
        var resolution = world.Bodies.BeginTransaction();
        resolution.SetState(body, new OrbitalState(Vec3d.Zero, Vec3d.Zero));
        Assert.Throws<InvalidOperationException>(() => world.Bodies.ResolveWindow(window, resolution));
        Assert.False(window.IsResolved);
        Assert.Equal(generation, world.Bodies.Generation);
        Assert.Equal(state, window.States[0]);
        Assert.Single(world.Bodies.NBodyWindows);
    }

    [Fact]
    public void SecondWindowAndDirectMassMutationAreRefused()
    {
        var world = World(); var body = world.System["Planet"];
        var window = world.Bodies.PromoteToNBody([body], new());
        Assert.Contains("nbody-nested-window", Assert.Throws<InvalidOperationException>(() => world.Bodies.PromoteToNBody([body], new())).Message);
        Assert.Throws<InvalidOperationException>(() => world.Bodies.SetMass(body, body.GravitationalParameter * 2));
        Assert.Equal(1e14, body.GravitationalParameter);
        Assert.Equal(window, Assert.Single(world.Bodies.NBodyWindows));
    }

    [Fact]
    public void TimeoutResolvesAtTheExactTickAndRemainingAdvanceStaysOnRails()
    {
        var world = World(); var body = world.System["Planet"];
        var window = world.Bodies.PromoteToNBody([body], new(MaxWindowSimSeconds: .1));
        world.Vessels.Advance(100);
        Assert.True(window.IsResolved);
        Assert.Equal(new SimTime(5), window.CurrentTick);
        Assert.Equal(100, world.Clock.TickCount);
        Assert.Empty(world.Bodies.NBodyWindows);
    }

    [Fact]
    public void MidWindowSaveRoundTripAndContinuationAreBitIdentical()
    {
        var world = World();
        world.Bodies.PromoteToNBody([world.System["Planet"]], new());
        world.Vessels.Advance(123);
        string saved = SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies);
        var loaded = SaveGame.Load(saved);
        Assert.Equal(saved, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
        world.Vessels.Advance(1000); loaded.Controller.Advance(1000);
        Assert.Equal(SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies),
            SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
    }

    [Fact]
    public void AdvancePartitionIsBitIdenticalAcrossPromotionAndTimeout()
    {
        var a = World(); var b = World();
        foreach (var world in new[] { a, b })
            world.Vessels.Scheduler.Schedule(new SimTime(5), "promote", () =>
                world.Bodies.PromoteToNBody([world.System["Planet"]], new(MaxWindowSimSeconds: .16)));
        a.Vessels.Advance(20);
        for (int i = 0; i < 20; i++) b.Vessels.Advance(1);
        Assert.Equal(SaveGame.Save(a.System, a.Clock, a.Vessels, a.Bodies),
            SaveGame.Save(b.System, b.Clock, b.Vessels, b.Bodies));
    }

    [Fact]
    public void ALandedVesselDoesNotChangeHowAnEncounterIsStepped()
    {
        var a = World(); var b = World();
        foreach (var world in new[] { a, b })
        {
            var body = world.System["Planet"]; var vessel = new Vessel("Lander", body, new OrbitalElements(body.Radius * 2, 0, 0, 0, 0, 0, 0, body.GravitationalParameter), 1000, 3000);
            typeof(Vessel).GetMethod("EnterLanded", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                null, [typeof(Vec3d).MakeByRefType(), typeof(double)], null)!.Invoke(vessel, [Vec3d.UnitX * body.Radius, 0.0]);
            world.Vessels.Register(vessel); world.Bodies.PromoteToNBody([body], new(MaxWindowSimSeconds: 5000));
        }
        a.Vessels.Advance(20000); for (int i = 0; i < 20000; i += 50) b.Vessels.Advance(50);
        Assert.Equal(SaveGame.Save(a.System, a.Clock, a.Vessels, a.Bodies), SaveGame.Save(b.System, b.Clock, b.Vessels, b.Bodies));
        Assert.True(a.Vessels.Vessels[0].Mode == VesselMode.Landed && a.Bodies.NBodyWindows.Count == 1);
    }

    [Fact]
    public void HillEntryAndLaplaceExitPreserveVesselAbsoluteState()
    {
        var world = World(); var body = world.System["Planet"];
        var parentState = body.AbsoluteState(0);
        var local = OrbitalMechanics.ToStateVectors(new OrbitalElements(5e6, 0, 0, 0, 0, 0, 0, body.GravitationalParameter), 0);
        var orbit = OrbitalMechanics.FromStateVectors(parentState.Position + local.Position,
            parentState.Velocity + local.Velocity, world.System.Root.GravitationalParameter, 0);
        var vessel = new Vessel("Boundary ship", world.System.Root, orbit, 1000, 3000);
        world.Vessels.Register(vessel);
        Vec3d before = vessel.AbsolutePosition(0);
        var window = world.Bodies.PromoteToNBody([body], new());
        Assert.Same(body, vessel.Parent);
        Assert.True((before - vessel.AbsolutePosition(0)).Length < .001);
        world.Bodies.ResolveWindow(window);
        Assert.Same(world.System.Root, vessel.Parent);
        Assert.True((before - vessel.AbsolutePosition(0)).Length < .001);
    }

    [Fact]
    public void InvalidWindowContinuationAndPreviousSaveVersionAreRejected()
    {
        var world = World();
        world.Bodies.PromoteToNBody([world.System["Planet"]], new());
        world.Vessels.Advance(3);
        string saved = SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies);
        var root = JsonNode.Parse(saved)!;
        root["NBodyWindow"]!["Solver"]!["Dense"] = new JsonArray();
        Assert.Throws<InvalidDataException>(() => SaveGame.Load(root.ToJsonString()));
        root = JsonNode.Parse(saved)!;
        root["Version"] = 8;
        Assert.Contains("Unsupported save version 8", Assert.Throws<InvalidDataException>(() => SaveGame.Load(root.ToJsonString())).Message);
    }

    [Fact]
    public void WindowIdentitiesAreNotReusedAfterResolutionAndReload()
    {
        var world = World();
        var first = world.Bodies.PromoteToNBody([world.System["Planet"]], new());
        world.Bodies.ResolveWindow(first);
        var loaded = SaveGame.Load(SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies));
        var second = loaded.BodyController.PromoteToNBody([loaded.System["Planet"]], new());
        Assert.Equal(first.Id + 1, second.Id);
    }

    [Fact]
    public void FastBodyContactResolvesAtomicallyAtItsExactTick()
    {
        var world = World(CollisionDefinition()); int count = 0;
        var window = world.Bodies.PromoteToNBody([world.System["B"], world.System["A"]], new());
        world.Bodies.BodyImpact += impact =>
        {
            count++;
            Assert.Equal(new SimTime(1), impact.Tick);
            Assert.Equal("A", impact.BodyA.Name);
            Assert.Equal("B", impact.BodyB.Name);
            Assert.InRange((impact.StateA.Position - impact.StateB.Position).Length, 19.99, 20.01);
            var transaction = world.Bodies.BeginTransaction(); transaction.RemoveBody(impact.BodyB);
            world.Bodies.ResolveWindow(impact.Window, transaction);
        };
        world.Vessels.Advance(100);
        Assert.Equal(1, count);
        Assert.True(window.IsResolved);
        Assert.Equal(100, world.Clock.TickCount);
        Assert.Equal(2, world.System.Bodies.Count);
    }

    [Fact]
    public void ContactWithAnUnpromotedBodyRefusesWithoutPublishingAPartialStep()
    {
        var world = World(CollisionDefinition());
        world.Bodies.PromoteToNBody([world.System["A"]], new());
        string before = SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies);
        Assert.Contains("nbody-unpromoted-contact", Assert.Throws<InvalidOperationException>(() => world.Vessels.Advance(1)).Message);
        Assert.Equal(before, SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies));
    }

    [Fact]
    public void IntegratedDebrisAndVesselContinueExactlyAfterMidWindowReload()
    {
        var world = World(); var parent = world.System["Planet"];
        var transaction = world.Bodies.BeginTransaction();
        transaction.SpawnDebris(new DebrisFieldSpec(parent, 123, 4, 400, 2e5, 3e5, .1, 1, 1));
        world.Bodies.Commit(transaction);
        var vessel = new Vessel("Ship", parent, new OrbitalElements(1e6, .01, 0, 0, 0, 0, 0, parent.GravitationalParameter), 1000, 3000);
        world.Vessels.Register(vessel);
        var window = world.Bodies.PromoteToNBody([parent], new());
        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.Throws<InvalidOperationException>(() => world.Vessels.SwitchToRails(vessel));
        world.Vessels.Advance(17);
        Assert.All(world.Bodies.DebrisFields[0].Particles, p => Assert.Equal(DebrisMode.Physics, p.Mode));
        string saved = SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies);
        var loaded = SaveGame.Load(saved);
        Assert.Equal(saved, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
        world.Vessels.Advance(29); loaded.Controller.Advance(29);
        Assert.Equal(SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies),
            SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
        Vec3d before = world.Bodies.DebrisFields[0].Particles[0].PhysicsPosition + parent.AbsolutePosition(world.Clock.CurrentSeconds);
        world.Bodies.ResolveWindow(window);
        Vec3d after = world.Bodies.DebrisFields[0].Particles[0].PhysicsPosition + parent.AbsolutePosition(world.Clock.CurrentSeconds);
        Assert.True((after - before).Length < .001);
        string resolved = SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies);
        Assert.DoesNotContain("\"RootPosition\": {", resolved);
        SaveGame.Load(resolved);
    }

    [Fact]
    public void OrphanedLanderKeepsItsRootStateWhenResolutionMovesTheSurvivor()
    {
        string definition = Definition.Replace("\"epoch\":0}}]}", "\"epoch\":0},\"children\":[{\"name\":\"Moon\",\"mu\":1e4,\"radius\":10,\"orbit\":{\"a\":1e6,\"e\":0,\"i\":0,\"raan\":0,\"argPe\":0,\"meanAnomalyAtEpoch\":0,\"epoch\":0}}]}]}");
        var world = World(definition); var planet = world.System["Planet"]; var moon = world.System["Moon"];
        var lander = new Vessel("Lander", moon, new OrbitalElements(20, 0, 0, 0, 0, 0, 0, moon.GravitationalParameter), 1000, 3000);
        typeof(Vessel).GetMethod("EnterLanded", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
            null, [typeof(Vec3d).MakeByRefType(), typeof(double)], null)!.Invoke(lander, [Vec3d.UnitX * moon.Radius, 0.0]);
        world.Vessels.Register(lander);
        var window = world.Bodies.PromoteToNBody([planet, moon], new());
        Vec3d before = lander.AbsolutePosition(0);
        Vec3d beforeVelocity = moon.AbsoluteState(0).Velocity + lander.ParentRelativeState(0).Velocity;
        var planetState = planet.ParentRelativeState(0);
        var tx = world.Bodies.BeginTransaction(); tx.RemoveBody(moon);
        tx.SetState(planet, new OrbitalState(planetState.Position + Vec3d.UnitX * 1000, planetState.Velocity + Vec3d.UnitY * 10));
        world.Bodies.ResolveWindow(window, tx);
        Assert.Equal(VesselMode.Physics, lander.Mode);
        Assert.Same(planet, lander.Parent);
        Assert.True((lander.AbsolutePosition(0) - before).Length < .001);
        Assert.True((planet.AbsoluteState(0).Velocity + lander.PhysicsVelocity - beforeVelocity).Length < 1e-6);
    }

    [Fact]
    public void NonInteractingPromotionResolutionPreservesNondegenerateElements()
    {
        var world = World(Definition.Replace("\"e\":0,\"i\":0,\"raan\":0,\"argPe\":0", "\"e\":0.1,\"i\":0.2,\"raan\":0.3,\"argPe\":0.4"));
        var body = world.System["Planet"]; var before = body.Orbit!.Value;
        var window = world.Bodies.PromoteToNBody([body], new());
        world.Bodies.ResolveWindow(window);
        var after = body.Orbit!.Value;
        Assert.True(Math.Abs(after.SemiMajorAxis / before.SemiMajorAxis - 1) < 1e-9);
        Assert.True(Math.Abs(after.Eccentricity / before.Eccentricity - 1) < 1e-9);
        Assert.True(Math.Abs(after.Inclination / before.Inclination - 1) < 1e-9);
        Assert.True(Math.Abs(after.LongitudeOfAscendingNode / before.LongitudeOfAscendingNode - 1) < 1e-9);
        Assert.True(Math.Abs(after.ArgumentOfPeriapsis / before.ArgumentOfPeriapsis - 1) < 1e-9);
        Assert.True((OrbitalMechanics.ToStateVectors(before, 0).Position - OrbitalMechanics.ToStateVectors(after, 0).Position).Length < .001);
    }

    [Fact]
    public void PendingContactRoundTripsAndCannotAdvanceBeforeResolution()
    {
        var world = World(CollisionDefinition());
        world.Bodies.PromoteToNBody([world.System["A"], world.System["B"]], new());
        world.Vessels.Advance(1);
        string saved = SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies);
        var loaded = SaveGame.Load(saved);
        Assert.Equal(saved, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
        Assert.Contains("nbody-unresolved-contact", Assert.Throws<InvalidOperationException>(() => loaded.Controller.Advance(1)).Message);
        Assert.Equal(1, loaded.Clock.TickCount);
        var tx = loaded.BodyController.BeginTransaction(); tx.RemoveBody(loaded.System["B"]);
        loaded.BodyController.ResolveWindow(loaded.BodyController.NBodyWindows[0], tx);
        loaded.Controller.Advance(1);
        Assert.Equal(2, loaded.Clock.TickCount);
    }

    [Fact]
    public void VesselFullFieldAgreesWithAnIndependentRootFrameRk4()
    {
        var world = World(); var planet = world.System["Planet"];
        var ship = new Vessel("Ship", planet, new OrbitalElements(1e6, 0, 0, 0, 0, 0, 0, 1e14), 1000, 3000);
        world.Vessels.Register(ship);
        var parentOrbit = planet.Orbit!.Value;
        var parent = planet.AbsoluteState(0); var local = ship.ParentRelativeState(0);
        var root = new OrbitalState(parent.Position + local.Position, parent.Velocity + local.Velocity);
        world.Bodies.PromoteToNBody([planet], new());
        Vec3d Gravity(Vec3d position, double time)
        {
            Vec3d delta = OrbitalMechanics.ToStateVectors(parentOrbit, time).Position - position;
            return position * (-1e20 / Math.Pow(position.Length, 3)) + delta * (1e14 / Math.Pow(delta.Length, 3));
        }
        const double dt = .02;
        for (int step = 0; step < 10; step++)
        {
            double t = step * dt;
            Vec3d p1 = root.Velocity, v1 = Gravity(root.Position, t);
            Vec3d p2 = root.Velocity + v1 * (dt / 2), v2 = Gravity(root.Position + p1 * (dt / 2), t + dt / 2);
            Vec3d p3 = root.Velocity + v2 * (dt / 2), v3 = Gravity(root.Position + p2 * (dt / 2), t + dt / 2);
            Vec3d p4 = root.Velocity + v3 * dt, v4 = Gravity(root.Position + p3 * dt, t + dt);
            root = new OrbitalState(root.Position + (p1 + 2 * p2 + 2 * p3 + p4) * (dt / 6),
                root.Velocity + (v1 + 2 * v2 + 2 * v3 + v4) * (dt / 6));
        }
        world.Vessels.Advance(10);
        parent = planet.AbsoluteState(world.Clock.CurrentSeconds);
        Assert.True((ship.AbsolutePosition(world.Clock.CurrentSeconds) - root.Position).Length < .001);
        Assert.True((ship.PhysicsVelocity + parent.Velocity - root.Velocity).Length < 1e-6);
    }

    private static string CollisionDefinition()
    {
        var orbitA = new OrbitalElements(1e9, 0, 0, 0, 0, 0, 0, 1e20);
        var stateA = OrbitalMechanics.ToStateVectors(orbitA, 0);
        var orbitB = OrbitalMechanics.FromStateVectors(stateA.Position + Vec3d.UnitX * 100,
            stateA.Velocity - Vec3d.UnitX * 12000, 1e20, 0);
        static object Orbit(OrbitalElements o) => new { a = o.SemiMajorAxis, e = o.Eccentricity,
            i = o.Inclination, raan = o.LongitudeOfAscendingNode, argPe = o.ArgumentOfPeriapsis,
            meanAnomalyAtEpoch = o.MeanAnomalyAtEpoch, epoch = o.EpochSeconds };
        return JsonSerializer.Serialize(new { name = "Sun", mu = 1e20, radius = 1e7,
            children = new[] {
                new { name = "A", mu = 1e4, radius = 10, orbit = Orbit(orbitA) },
                new { name = "B", mu = 1e4, radius = 10, orbit = Orbit(orbitB) } } });
    }
}
