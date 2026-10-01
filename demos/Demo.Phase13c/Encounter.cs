using System;
using System.Linq;
using System.Text.Json;
using Engine.Core;
using Engine.Sim;

namespace Demo.Phase13c;

// Scenario policy belongs here: the engine detects contact and validates
// the transaction, but never chooses the survivor or invents a crater.
internal sealed partial class Encounter
{
    internal StarSystem System { get; }
    internal SimClock Clock { get; }
    internal SimulationModeController Vessels { get; }
    internal BodyStateController Bodies { get; }
    internal Vessel Ship => Vessels.Vessels[0];
    internal static OrbitalElements RangerInitialOrbit => new(5e5, .01, .2, 0, 0, Math.PI, 0, 1e14);
    internal bool Resolved => Bodies.NBodyWindows.Count == 0;
    internal double InitialEnergy { get; private set; }
    internal double MaximumEnergyDrift { get; private set; }
    internal long? ImpactTick { get; private set; }
    internal string Outcome { get; private set; } = "Two worlds approaching. Ranger orbits A.";

    internal Encounter(int debrisCount = 0, bool ship = true)
    {
        var a = new OrbitalElements(1e9, 0, 0, 0, 0, 0, 0, 1e20);
        var state = OrbitalMechanics.ToStateVectors(a, 0);
        var b = OrbitalMechanics.FromStateVectors(state.Position - Vec3d.UnitX * 8e5,
            state.Velocity + Vec3d.UnitX * 500 + Vec3d.UnitZ, 1e20, 0);
        // The debris stress fixture uses a distant second planet so its
        // setup transaction is a valid rails hierarchy before promotion.
        if (debrisCount > 0) b = new OrbitalElements(2e9, 0, 0, 0, 0, 1, 0, 1e20);
        System = StarSystem.LoadFromJson(JsonSerializer.Serialize(new {
            name = "Sun", mu = 1e20, radius = 1e7, children = new[] {
                new { name = "A", mu = 1e14, radius = 1e5, physicsAltitude = 10000, orbit = Orbit(a) },
                new { name = "B", mu = 1e12, radius = 2e4, physicsAltitude = 1000, orbit = Orbit(b) } } }));
        Clock = new SimClock(.02); Vessels = new SimulationModeController(Clock);
        Bodies = new BodyStateController(System, Clock, Vessels, 0x13C);
        if (debrisCount > 0)
        {
            var tx = Bodies.BeginTransaction();
            tx.SpawnDebris(new DebrisFieldSpec(System["A"], 123, debrisCount, debrisCount * 100,
                2e5, 3e5, .02, 1, 1));
            Bodies.Commit(tx);
        }
        if (ship) Vessels.Register(new Vessel("Ranger", System["A"],
            RangerInitialOrbit, 1000, 3000) { DragArea = Math.PI * 25 });
        Bodies.PromoteToNBody([System["A"], System["B"]], new());
        InitialEnergy = Energy();
        Bodies.BodyImpact += Resolve;
        Vessels.DebrisImpact += OnDebrisImpact;
    }

    private Encounter(Snapshot snapshot)
    {
        var loaded = SaveGame.Load(snapshot.World);
        System = loaded.System; Clock = loaded.Clock; Vessels = loaded.Controller; Bodies = loaded.BodyController;
        InitialEnergy = snapshot.InitialEnergy; MaximumEnergyDrift = snapshot.MaximumEnergyDrift;
        ImpactTick = snapshot.ImpactTick; Outcome = snapshot.Outcome;
        HazardHits = snapshot.HazardHits; LastHazardSpeed = snapshot.LastHazardSpeed;
        Bodies.BodyImpact += Resolve;
        Vessels.DebrisImpact += OnDebrisImpact;
    }

    private static object Orbit(OrbitalElements o) => new { a = o.SemiMajorAxis, e = o.Eccentricity,
        i = o.Inclination, raan = o.LongitudeOfAscendingNode, argPe = o.ArgumentOfPeriapsis,
        meanAnomalyAtEpoch = o.MeanAnomalyAtEpoch, epoch = o.EpochSeconds };

    internal long Advance(long ticks)
    {
        // Keep the short post-impact hazard demonstration at one tick per
        // call; debris mode retries otherwise depend on chunk boundaries.
        long advanced = Vessels.Advance(Resolved && LiveHazards > 0 ? Math.Min(ticks, 1) : ticks);
        if (!Resolved) MeasureEnergy();
        return advanced;
    }

    private void MeasureEnergy() => MaximumEnergyDrift = Math.Max(MaximumEnergyDrift,
        Math.Abs((Energy() - InitialEnergy) / InitialEnergy));

    // G times mechanical energy, including the fixed star's potential.
    // The demo has no other prescribed moving attractors, so this is a
    // conserved quantity until the intentionally inelastic resolution.
    internal double Energy()
    {
        var bodies = Bodies.NBodyWindows[0].States;
        double energy = 0;
        for (int i = 0; i < bodies.Count; i++)
        {
            var a = bodies[i]; double mu = a.Body.GravitationalParameter;
            energy += mu * (.5 * a.RootFrameState.Velocity.LengthSquared -
                System.Root.GravitationalParameter / a.RootFrameState.Position.Length);
            for (int j = 0; j < i; j++)
                energy -= mu * bodies[j].Body.GravitationalParameter /
                    (a.RootFrameState.Position - bodies[j].RootFrameState.Position).Length;
        }
        return energy;
    }

    private void Resolve(BodyImpactEventArgs hit)
    {
        MeasureEnergy();
        var a = hit.BodyA; var b = hit.BodyB;
        double totalMu = a.GravitationalParameter + b.GravitationalParameter;
        // Authored merger keeps the mass-weighted position and momentum;
        // dissipated kinetic energy is not an integrator error.
        var merged = new OrbitalState(
            (hit.StateA.Position * a.GravitationalParameter + hit.StateB.Position * b.GravitationalParameter) / totalMu,
            (hit.StateA.Velocity * a.GravitationalParameter + hit.StateB.Velocity * b.GravitationalParameter) / totalMu);
        var tx = Bodies.BeginTransaction();
        Vec3d direction = (hit.StateB.Position - hit.StateA.Position).Normalized();
        var ejecta = PlanImpactDebris(a, direction, totalMu - HazardMu);
        // Reserve ejecta mass and recoil the survivor so the combined centre
        // of mass and linear momentum still match the original merger.
        double particleMu = HazardMu / HazardCount;
        Vec3d offset = Vec3d.Zero, impulse = Vec3d.Zero;
        foreach (var orbit in ejecta.ParticleOrbits)
        {
            var state = OrbitalMechanics.ToStateVectors(orbit, Clock.CurrentSeconds);
            offset += state.Position * particleMu;
            impulse += state.Velocity * particleMu;
        }
        tx.RemoveBody(b); tx.SetMass(a, totalMu - HazardMu);
        tx.SetState(a, new OrbitalState(merged.Position - offset / totalMu, merged.Velocity - impulse / totalMu));
        tx.SpawnDebrisFromPlan(ejecta);
        tx.AddCrater(a, new Crater((hit.StateB.Position - hit.StateA.Position).Normalized(), 30000, 5000, 1000));
        Bodies.ResolveWindow(hit.Window, tx);
        // A diagnostic disk is hypothetical; it is not extra mass spawned
        // on top of the merger. This panel exposes the approved pure API.
        var disk = MoonFormation.Resolve(a, 1e12, Vec3d.UnitY * (1e12 * Math.Sqrt(totalMu * 2e5)), 3000);
        ImpactTick = hit.Tick.Ticks;
        Outcome = $"Merger at tick {hit.Tick.Ticks}; crater persists. Test disk: {disk.Outcome}, a={disk.CircularRadiusMeters:N0} m.";
    }

    private sealed record Snapshot(string World, double InitialEnergy, double MaximumEnergyDrift, long? ImpactTick, string Outcome, int HazardHits = 0, double LastHazardSpeed = 0);
    internal string Save() => JsonSerializer.Serialize(new Snapshot(
        SaveGame.Save(System, Clock, Vessels, Bodies), InitialEnergy, MaximumEnergyDrift, ImpactTick, Outcome, HazardHits, LastHazardSpeed));
    internal static Encounter Load(string json) => new(JsonSerializer.Deserialize<Snapshot>(json)!);
}
