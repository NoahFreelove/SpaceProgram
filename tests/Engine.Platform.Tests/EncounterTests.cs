using Demo.Phase13c;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Platform.Tests;

public class EncounterTests
{
    [Fact]
    public void RangerOrbitIsPerturbedByTheEncounterAndBIsConsumed()
    {
        var world = new Encounter();
        var original = world.Ship.Orbit;
        while (world.Clock.TickCount < 4000) world.Advance(System.Math.Min(100, 4000 - world.Clock.TickCount));
        var untouched = Engine.Sim.OrbitalMechanics.ToStateVectors(original, world.Clock.CurrentSeconds);
        var actual = world.Ship.ParentRelativeState(world.Clock.CurrentSeconds);
        Assert.True((actual.Position - untouched.Position).Length > 100);
        Assert.True((actual.Velocity - untouched.Velocity).Length > 1);
        Assert.DoesNotContain(world.System.Bodies, b => b.Name == "B");
        Assert.Equal("Ranger", world.Ship.Name);
    }

    [Fact]
    public void CollisionEnergyAndReloadMeetTheAcceptanceGates()
    {
        var whole = new Encounter();
        whole.Advance(17);
        var split = Encounter.Load(whole.Save());
        Assert.Equal(whole.Save(), split.Save());
        while (whole.Clock.TickCount < 4000) whole.Advance(System.Math.Min(100, 4000 - whole.Clock.TickCount));
        while (split.Clock.TickCount < 4000) split.Advance(1);
        Assert.True(whole.Resolved);
        Assert.Equal(3701, whole.ImpactTick);
        Assert.True(whole.MaximumEnergyDrift < 1e-8);
        Assert.Single(whole.System["A"].Craters);
        // Diagnostic maximum depends on sample cadence; authoritative
        // engine state must not depend on the caller's Advance partitions.
        Assert.Equal(Engine.Sim.SaveGame.Save(whole.System, whole.Clock, whole.Vessels, whole.Bodies),
            Engine.Sim.SaveGame.Save(split.System, split.Clock, split.Vessels, split.Bodies));
    }

    [Fact]
    public void MaximumDebrisPopulationResumesTheSameRootFrameTrajectory()
    {
        var world = new Encounter(2048, ship: false);
        world.Advance(1);
        string saved = world.Save();
        var loaded = Encounter.Load(saved);
        Assert.Equal(saved, loaded.Save());
        world.Advance(1); loaded.Advance(1);
        Assert.Equal(world.Save(), loaded.Save());
    }
    [Fact]
    public void ImpactSpawnsBoundedLocalizedHazardsWithoutAddingMassOrMomentum()
    {
        var world = new Encounter();
        Vec3d expectedMomentum = Vec3d.Zero;
        world.Bodies.BodyImpact += hit => expectedMomentum = hit.StateA.Velocity * 1e14 + hit.StateB.Velocity * 1e12;
        while (!world.Resolved) world.Advance(1);
        var field = Assert.Single(world.Bodies.DebrisFields);
        Assert.Equal(Encounter.HazardCount, field.Particles.Count);
        double mu = world.System["A"].GravitationalParameter;
        var parent = world.System["A"].ParentRelativeState(world.Clock.CurrentSeconds);
        Vec3d momentum = parent.Velocity * mu;
        foreach (var particle in field.Particles)
        {
            double particleMu = particle.MassKg * DisruptionPlanner.GravitationalConstant;
            mu += particleMu;
            var state = Encounter.HazardState(particle, world.Clock.CurrentSeconds);
            Assert.InRange(state.Position.Length, 102499, 102501);
            Assert.True(Vec3d.Dot(state.Position, state.Velocity) > 0);
            momentum += (parent.Velocity + state.Velocity) * particleMu;
        }
        Assert.Equal(1.01e14, mu);
        Assert.True((momentum - expectedMomentum).Length / expectedMomentum.Length < 1e-14);
        var loaded = Encounter.Load(world.Save());
        for (int tick = 0; tick < 200; tick++) { world.Advance(1); loaded.Advance(1); }
        Assert.Equal(world.Save(), loaded.Save());
    }

    [Fact]
    public void InterceptConsumesAFragmentAndReportsShipContactAfterReload()
    {
        var world = new Encounter();
        while (!world.Resolved) world.Advance(1);
        Assert.True(world.InterceptHazard());
        var loaded = Encounter.Load(world.Save());
        for (int tick = 0; tick < 500 && world.HazardHits == 0; tick++)
        { world.Advance(1); loaded.Advance(1); }
        Assert.True(world.HazardHits > 0);
        Assert.True(world.LastHazardSpeed > 0);
        Assert.True(world.LiveHazards < Encounter.HazardCount);
        Assert.Equal(world.Save(), loaded.Save());
    }

    [Fact]
    public void EjectaReturnsToTheSurfaceAndIsConsumed()
    {
        var world = new Encounter(ship: false);
        while (!world.Resolved) world.Advance(1);
        for (int tick = 0; tick < 20000 && world.LiveHazards > 0; tick++) world.Advance(1);
        Assert.Equal(0, world.LiveHazards);
    }
}
