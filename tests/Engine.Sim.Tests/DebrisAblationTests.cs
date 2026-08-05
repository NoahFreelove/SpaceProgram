using System;
using System.Collections.Generic;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13b Task 11 (design record §9.6, addendum B19): atmospheric ABLATION
/// of PHYSICS debris, per-particle exact-tick FORCED ENTRY off rails (the
/// meteor-shower path), and SURFACE IMPACT — silent removal below
/// <see cref="SimulationModeController.CraterMassThresholdKg"/>, a crater
/// through the internal (clamping) path above it.
/// </summary>
/// <remarks>
/// <para>
/// Reference values: <c>tools/gen_ablation_reference.py</c> (CPython 3.14.4),
/// captured 2026-08-04. Stdlib-only (house rule — no SciPy/numpy on this
/// machine); it transcribes <c>PhysicsIntegrator</c>'s RK4 and Task 11's
/// ablation recurrence in the engine's own association order, with an explicit
/// <c>naive_sum</c> because CPython 3.12+'s builtin <c>sum()</c> is
/// Neumaier-compensated and would silently be MORE accurate than the C# it
/// mirrors.
/// </para>
/// <para>
/// <b>Tolerance is 1e-12 RELATIVE, not bit-exact, and deliberately so.</b>
/// Every pinned number here is the end of a 200–2000 substep integration whose
/// every RK4 stage calls <c>exp</c> and <c>sqrt</c>, plus one <c>cbrt</c> per
/// substep for the constant-density radius. Those are libm calls that CPython
/// and the CLR are not contractually obliged to round identically, and a
/// sub-ULP disagreement compounds through the recurrence. Task 10's
/// single-substep collision pins can be bit-exact precisely because nothing
/// accumulates; a decay curve cannot be.
/// </para>
/// <para>
/// Internals are reached by reflection (house pattern, shared with
/// <see cref="DebrisBroadphaseTests"/> and <see cref="DebrisCollisionTests"/>)
/// — no <c>InternalsVisibleTo</c>.
/// </para>
/// </remarks>
public class DebrisAblationTests
{
    // Terra, verbatim from demos/Demo.Phase11/system.json — the same
    // (rho0, H, top) profile every Phase 7/8 reentry test already uses.
    private const string TerraJson = """
        { "name": "Star", "mu": 1.32712440018e20, "radius": 6.96e8,
          "children": [
            { "name": "Terra", "mu": 3.986004418e14, "radius": 6.371e6,
              "rotation": { "period": 86164.0905, "epochAngle": 0.0, "epoch": 0.0 },
              "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                              "topAltitude": 1.4e5, "composition": "N2/O2" },
              "orbit": { "a": 1.49598e11, "e": 0.0167, "i": 0.0, "raan": 0.0,
                         "argPe": 1.7966, "meanAnomalyAtEpoch": 6.24, "epoch": 0.0 } }
          ] }
        """;

    // The airless world Task 9/10 already use: P's SOI is ~3.98e8 m, its
    // PhysicsEntryRadius is 5.1e5 m. No atmosphere, so nothing ablates here
    // and a surface crossing is the only way a particle can end.
    private const string AirlessJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.0e14, "radius": 5.0e5,
              "orbit": { "a": 1.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    private const double Dt = 0.02;

    // ---- reference constants (gen_ablation_reference.py) ------------------
    //
    // Entry at the atmosphere top, speed EXACTLY 7800 m/s (the 3-4-5 triple
    // scaled by 600: 3000^2 + 7200^2 = 7800^2 with no rounding in doubles).

    private static readonly Vec3d EntryPosition = new(6.371e6 + 1.4e5, 0.0, 0.0);
    private static readonly Vec3d EntryVelocity = new(-3000.0, 0.0, -7200.0);
    private const double DecayMass0 = 1000.0;
    private const double DecayRadius0 = 1.0;
    private const double DecayDragArea = 2.0;

    /// <summary>(tick, mass kg, radius m) — case 'decay'.</summary>
    private static readonly (long Tick, double Mass, double Radius)[] DecayCurve =
    [
        (200, 997.8500851470312, 0.99928284753096),
        (400, 993.4714011189747, 0.9978190472761502),
        (600, 984.5630193210997, 0.9948276325144084),
        (800, 966.5107233288622, 0.9887099216060357),
        (1000, 930.3280197747856, 0.9762147540730035),
        (1200, 859.9535530734705, 0.9509514210107907),
        (1400, 734.7820742550754, 0.9023731911077716),
        (1600, 566.7363686413672, 0.8275489545570991),
        (1800, 455.2053479580439, 0.7692528582025725),
        (2000, 424.91458896089654, 0.7517969291917188),
    ];

    /// <summary>Case 'burnup': m0 = 5 kg, R0 = 1 m — the mass crosses
    /// <see cref="SimulationModeController.MinParticleMassKg"/> during substep
    /// 540 (final mass 0.09963783130475783 kg).</summary>
    private const long BurnUpSubstep = 540;

    private const double PinTolerance = 1e-12;

    // ---- world helpers ----------------------------------------------------

    private static (StarSystem System, SimClock Clock, SimulationModeController Vessels,
        BodyStateController Bodies) NewWorld(string json)
    {
        StarSystem system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(Dt);
        var vessels = new SimulationModeController(clock);
        // BodyStateController's constructor is what wires AttachDebrisSource
        // (BSC -> SMC) — including, from Task 11, the crater sink.
        var bodies = new BodyStateController(system, clock, vessels, 0UL);
        return (system, clock, vessels, bodies);
    }

    private static OrbitalElements Circular(CelestialBody parent, double radius) =>
        new(radius, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, parent.GravitationalParameter);

    private static OrbitalElements Elliptic(
        CelestialBody parent, double periapsis, double apoapsis,
        double meanAnomalyAtEpoch = 0.0)
    {
        double a = (periapsis + apoapsis) / 2.0;
        double e = (apoapsis - periapsis) / (apoapsis + periapsis);
        return new OrbitalElements(
            a, e, 0.0, 0.0, 0.0, meanAnomalyAtEpoch, 0.0, parent.GravitationalParameter);
    }

    /// <summary>A one-particle field, injected into the controller's own
    /// registry and immediately promoted to PHYSICS at an exact state — the
    /// only way to place a particle on a KNOWN entry trajectory (spawn draws
    /// its orbits from a seed).</summary>
    private static (DebrisField Field, DebrisParticle Particle) EnteringParticle(
        BodyStateController bodies, CelestialBody parent,
        in Vec3d position, in Vec3d velocity,
        double massKg, double radiusMeters, double dragArea)
    {
        DebrisParticle particle = NewParticle(
            0, parent, Circular(parent, position.Length), massKg, radiusMeters, dragArea);
        DebrisField field = InjectField(bodies, 0, parent, [particle]);
        PromoteParticle(field, particle, new OrbitalState(position, velocity));
        return (field, particle);
    }

    // ---- (1) the generator-pinned decay curve -----------------------------

    [Fact]
    public void AblationDecayCurve_MatchesTheOfflineReference_AtTenFixedTicks()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(TerraJson);
        CelestialBody terra = system["Terra"];
        (DebrisField field, DebrisParticle particle) = EnteringParticle(
            bodies, terra, EntryPosition, EntryVelocity,
            DecayMass0, DecayRadius0, DecayDragArea);

        int next = 0;
        while (next < DecayCurve.Length)
        {
            vessels.Advance(1);
            if (clock.TickCount != DecayCurve[next].Tick)
                continue;
            (long tick, double mass, double radius) = DecayCurve[next];
            AssertRelative(mass, particle.MassKg, PinTolerance,
                $"mass at tick {tick}");
            AssertRelative(radius, particle.RadiusMeters, PinTolerance,
                $"radius at tick {tick}");
            next++;
        }

        // The particle is still integrating with NO vessel anywhere: a
        // PHYSICS particle inside its parent's atmosphere may not be demoted
        // back onto rails (rails cannot represent drag — the debris half of
        // the Phase 7 rule).
        Assert.Equal(DebrisMode.Physics, particle.Mode);
        Assert.Single(field.Particles);
    }

    /// <summary>
    /// The (mass, radius) pair is the ablation recurrence's WHOLE state, and
    /// both are committed at every chunk boundary — so the curve cannot depend
    /// on how the chunking happened to split the run. Warp 1 (one substep per
    /// chunk) against warp 4 (the full <c>PhysicsChunkTicks</c> chunk), 2000
    /// substeps, BIT-identical.
    /// </summary>
    [Fact]
    public void AblationDecayCurve_IsBitIdentical_AcrossChunkLengths()
    {
        static (double Mass, double Radius) Run(long warp)
        {
            (StarSystem system, SimClock clock, SimulationModeController vessels,
                BodyStateController bodies) = NewWorld(TerraJson);
            (_, DebrisParticle particle) = EnteringParticle(
                bodies, system["Terra"], EntryPosition, EntryVelocity,
                DecayMass0, DecayRadius0, DecayDragArea);
            while (clock.TickCount < 2000)
                vessels.Advance(warp);
            Assert.Equal(2000, clock.TickCount);
            return (particle.MassKg, particle.RadiusMeters);
        }

        (double mass1, double radius1) = Run(1);
        (double mass4, double radius4) = Run(4);
        Assert.Equal(mass1, mass4);
        Assert.Equal(radius1, radius4);
    }

    // ---- (2) burn-up ------------------------------------------------------

    [Fact]
    public void BurnUp_RemovesTheParticle_AtTheExactSubstepTheThresholdCrosses()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(TerraJson);
        (DebrisField field, DebrisParticle particle) = EnteringParticle(
            bodies, system["Terra"], EntryPosition, EntryVelocity, 5.0, 1.0, 2.0);

        while (clock.TickCount < BurnUpSubstep - 1)
            vessels.Advance(1);
        Assert.Single(field.Particles);
        Assert.True(particle.MassKg >= SimulationModeController.MinParticleMassKg,
            $"burned up early: {particle.MassKg} kg at tick {clock.TickCount}");

        vessels.Advance(1);   // the substep that crosses
        Assert.Equal(BurnUpSubstep, clock.TickCount);
        Assert.Empty(field.Particles);
        // A burned-up particle leaves nothing behind — it is removed from its
        // field by the same consumption/compaction pass a vessel hit uses.
        Assert.True(particle.Consumed);
    }

    /// <summary>
    /// Removal is driven by ABLATION crossing the threshold, never by the mass
    /// value on its own: there is no sweep that culls light particles. Two
    /// particles in vacuum — one exactly ON
    /// <see cref="SimulationModeController.MinParticleMassKg"/>, one well below
    /// it — both survive indefinitely.
    /// </summary>
    /// <remarks>
    /// Honest about what it does and does not pin (review fix round 1,
    /// fold-in 1). The 0.01 kg particle is what makes this discriminating: a
    /// commit-time <c>MassKg &lt; MinParticleMassKg</c> sweep, or a burn-up
    /// check hoisted out of the ablation branch, kills it here. The strictness
    /// of the <c>&lt;</c> at the ablation site itself is NOT reachable from a
    /// scenario — <c>ablated = mass − loss</c> with <c>loss</c> the product of
    /// four transcendentals, so no authored start state lands the difference
    /// exactly on 0.1 — and this test never claimed to reach it.
    /// </remarks>
    [Fact]
    public void LowMassParticlesInVacuum_AreNeverSwept_OnlyAblationRemoves()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(AirlessJson);
        CelestialBody p = system["P"];
        // Both conditions matter for this to stay a PHYSICS test: below
        // PhysicsExitRadius (5.11e5) so the altitude test does not release
        // them, and on a ground-intersecting conic (periapsis ~2.9e5, inside
        // the 5.0e5 surface) so the escape valve does not either. Purely
        // tangential at 5.05e5 with 12 km/s puts them at apoapsis, so 50 ticks
        // of falling covers ~200 m and nothing reaches the ground.
        var position = new Vec3d(5.05e5, 0.0, 0.0);
        var velocity = new Vec3d(0.0, 0.0, 1.2e4);
        DebrisParticle onThreshold = NewParticle(
            0, p, Circular(p, position.Length),
            SimulationModeController.MinParticleMassKg, 1.0, 2.0);
        DebrisParticle wellBelow = NewParticle(1, p, Circular(p, position.Length), 0.01, 1.0, 2.0);
        DebrisField field = InjectField(bodies, 0, p, [onThreshold, wellBelow]);
        PromoteParticle(field, onThreshold, new OrbitalState(position, velocity));
        PromoteParticle(field, wellBelow, new OrbitalState(position, velocity));

        for (int i = 0; i < 50; i++)
            vessels.Advance(1);

        Assert.Equal(2, field.Particles.Count);
        Assert.Equal(SimulationModeController.MinParticleMassKg, onThreshold.MassKg);
        Assert.Equal(0.01, wellBelow.MassKg);
        // Still INTEGRATING — otherwise this would pass without the removal
        // path ever having been reached, which is exactly how the first
        // version of this test was vacuous.
        Assert.Equal(DebrisMode.Physics, onThreshold.Mode);
        Assert.Equal(DebrisMode.Physics, wellBelow.Mode);
        _ = clock;
    }

    // ---- (2b) the airless low-orbit trap (review fix round 1, finding 2) ---

    /// <summary>
    /// A rails ring INSIDE an airless body's physics-entry radius but clear of
    /// its ground needs no integration at all, so nothing may arm it — and if
    /// something promotes it anyway (a passing vessel's bubble), it must be
    /// allowed home. Otherwise it integrates forever: the demotion altitude
    /// test wants <c>PhysicsExitRadius</c> = 1.022·R, which such an orbit never
    /// reaches, so every chunk in the session would be pinned to
    /// <c>PhysicsChunkTicks</c>.
    /// </summary>
    [Fact]
    public void AirlessRingBelowTheEntryRadius_IsNeverArmed_AndAlwaysMayComeHome()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(AirlessJson);
        CelestialBody p = system["P"];
        // 5.05e5: above the surface (5.0e5), below BOTH the entry radius
        // (5.1e5) and the exit radius (5.11e5) — the trap's exact geometry.
        Assert.InRange(5.05e5, p.Radius, p.PhysicsEntryRadius);
        Assert.True(5.05e5 < p.PhysicsExitRadius);

        DebrisParticle particle = NewParticle(0, p, Circular(p, 5.05e5), 100.0, 1.0, 2.0);
        DebrisField field = InjectField(bodies, 0, p, [particle]);

        // (a) never armed — it can reach neither air nor ground.
        ScheduleDebrisEntries(vessels, field);
        Assert.Equal(0, vessels.Scheduler.PendingCount);

        // (b) promoted anyway (what a passing bubble does), it comes straight
        //     home at the next chunk boundary rather than integrating forever.
        OrbitalState state = OrbitalMechanics.ToStateVectors(particle.Orbit, clock.CurrentSeconds);
        PromoteParticle(field, particle, state);
        Assert.Equal(DebrisMode.Physics, particle.Mode);

        vessels.Advance(1);

        Assert.Equal(DebrisMode.Rails, particle.Mode);
        Assert.Single(field.Particles);
        // ...and coming home did not re-arm it into an immediate re-promotion
        // loop, which is the churn the two-radius split exists to prevent.
        Assert.Equal(0, vessels.Scheduler.PendingCount);
        vessels.Advance(1);
        Assert.Equal(DebrisMode.Rails, particle.Mode);
    }

    /// <summary>The control: a genuinely ground-intersecting airless conic is
    /// still armed, still promotes, and still ends at the surface.</summary>
    [Fact]
    public void AirlessGroundIntersectingConic_StillPromotesAndCraters()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(AirlessJson);
        CelestialBody p = system["P"];
        // Periapsis 4.9e5 is INSIDE the 5.0e5 m surface: this one really does
        // hit the ground, so it must be armed and must stay in PHYSICS once it
        // is promoted (its radius never reaches PhysicsExitRadius on the way
        // down).
        DebrisParticle particle = NewParticle(
            0, p, Elliptic(p, periapsis: 4.9e5, apoapsis: 8.0e5, meanAnomalyAtEpoch: Math.PI),
            2.5e12, 1.0, 0.0);
        DebrisField field = InjectField(bodies, 0, p, [particle]);
        ScheduleDebrisEntries(vessels, field);
        Assert.Equal(1, vessels.Scheduler.PendingCount);

        long safety = 0;
        while (field.Particles.Count > 0 && safety++ < 200_000)
            vessels.Advance(100);

        Assert.Empty(field.Particles);
        Assert.Single(p.Craters);
        Assert.Equal(0, vessels.Scheduler.PendingCount);
        _ = clock;
    }

    // ---- (1b) the mu cascade re-arm (review fix round 1, finding 1) --------

    /// <summary>
    /// <c>SetMass</c> re-derives every rails particle's authoritative orbit
    /// under μ′, which moves its periapsis — so a particle that legitimately
    /// had NO forced entry can acquire the need for one. Unarmed, it flies
    /// through the entry band and into the ground on rails, forever.
    /// </summary>
    [Fact]
    public void MuRaise_ArmsAForcedEntry_ForAParticleThatPreviouslyNeededNone()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(TerraJson);
        CelestialBody terra = system["Terra"];

        // Periapsis 20 km ABOVE the atmosphere top at the authored μ: safe,
        // and correctly unarmed.
        double boundary = terra.AtmosphereTopRadius;
        DebrisParticle particle = NewParticle(
            0, terra, Elliptic(terra, boundary + 2.0e4, 4.0e7, Math.PI), 1000.0, 1.0, 2.0);
        DebrisField field = InjectField(bodies, 0, terra, [particle]);
        ScheduleDebrisEntries(vessels, field);
        Assert.Equal(0, vessels.Scheduler.PendingCount);

        // Raise μ: the state vectors are the invariant, so a stronger parent
        // pulls the same state onto a tighter, lower-periapsis conic.
        bodies.SetMass(terra, terra.GravitationalParameter * 1.6);

        Assert.True(particle.Orbit.PeriapsisRadius < boundary,
            $"periapsis {particle.Orbit.PeriapsisRadius:R} did not drop below the " +
            $"atmosphere top {boundary:R} — the scenario no longer tests anything");
        Assert.Equal(1, vessels.Scheduler.PendingCount);
        SimTime predicted = TrajectoryPredictor.NextRadiusCrossing(
            terra, particle.Orbit, clock, clock.Now, terra.AtmosphereTopRadius)
            ?? throw new InvalidOperationException("no crossing predicted");
        Assert.Equal(predicted.Ticks, vessels.Scheduler.NextEventTime!.Value.Ticks);
    }

    /// <summary>The same repair through the transaction path, which applies its
    /// mass changes via the shared <c>ApplyMassChange</c>.</summary>
    [Fact]
    public void CommitWithAMassChange_ArmsForcedEntries_ForItsDebris()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(TerraJson);
        CelestialBody terra = system["Terra"];
        double boundary = terra.AtmosphereTopRadius;
        DebrisParticle particle = NewParticle(
            0, terra, Elliptic(terra, boundary + 2.0e4, 4.0e7, Math.PI), 1000.0, 1.0, 2.0);
        DebrisField field = InjectField(bodies, 0, terra, [particle]);
        ScheduleDebrisEntries(vessels, field);
        Assert.Equal(0, vessels.Scheduler.PendingCount);

        BodyTransaction transaction = bodies.BeginTransaction();
        transaction.SetMass(terra, terra.GravitationalParameter * 1.6);
        bodies.Commit(transaction);

        Assert.True(particle.Orbit.PeriapsisRadius < boundary);
        Assert.Equal(1, vessels.Scheduler.PendingCount);
        _ = clock;
    }

    /// <summary>
    /// Ablation is driven by the particle's own geometric cross-section
    /// (π·R²), NOT by its <see cref="DebrisParticle.DragArea"/> — the same
    /// uniform rule Phase 7 applies to forced entry and to peak-q sampling, so
    /// a later DragArea change can never make an in-atmosphere history
    /// retroactively wrong.
    /// </summary>
    [Fact]
    public void Ablation_IsIndependentOfDragArea()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(TerraJson);
        (_, DebrisParticle particle) = EnteringParticle(
            bodies, system["Terra"], EntryPosition, EntryVelocity,
            DecayMass0, DecayRadius0, dragArea: 0.0);

        while (clock.TickCount < 200)
            vessels.Advance(1);

        Assert.True(particle.MassKg < DecayMass0,
            $"a zero-DragArea particle did not ablate ({particle.MassKg} kg)");
        Assert.True(particle.RadiusMeters < DecayRadius0);
    }

    // ---- (3) the meteor-shower path: per-particle forced entry ------------

    [Fact]
    public void RailsParticleWithSubBoundaryPeriapsis_PromotesAtTheExactPredictedTick_UnderMaxWarp()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(TerraJson);
        CelestialBody terra = system["Terra"];
        double boundary = terra.AtmosphereTopRadius;

        // Periapsis 5 km INSIDE the atmosphere top, apoapsis well clear:
        // the meteor-shower geometry, verbatim from the brief.
        OrbitalElements orbit = Elliptic(
            terra, periapsis: boundary - 5.0e3, apoapsis: 4.0e7, meanAnomalyAtEpoch: Math.PI);
        DebrisParticle particle = NewParticle(0, terra, orbit, 1000.0, 1.0, 2.0);
        DebrisField field = InjectField(bodies, 0, terra, [particle]);
        ScheduleDebrisEntries(vessels, field);

        SimTime predicted = TrajectoryPredictor.NextRadiusCrossing(
            terra, orbit, clock, clock.Now, boundary)
            ?? throw new InvalidOperationException("no crossing predicted");
        Assert.Equal(predicted.Ticks, vessels.Scheduler.NextEventTime!.Value.Ticks);

        // Probes scheduled AFTER the particle's own entry event, so at the
        // shared tick they fire second and observe the post-promotion state
        // (same-tick order is scheduling order — SimEventScheduler's contract).
        DebrisMode? before = null;
        DebrisMode? at = null;
        vessels.Scheduler.Schedule(new SimTime(predicted.Ticks - 1), "probe-before",
            () => before = particle.Mode);
        vessels.Scheduler.Schedule(predicted, "probe-at", () => at = particle.Mode);

        vessels.Advance(1_000_000);

        Assert.Equal(DebrisMode.Rails, before);
        Assert.Equal(DebrisMode.Physics, at);
        // First-tick-inside semantics of the prediction itself.
        double atEntry = OrbitalMechanics.ToStateVectors(
            orbit, clock.ToSeconds(predicted)).Position.Length;
        double oneBefore = OrbitalMechanics.ToStateVectors(
            orbit, clock.ToSeconds(new SimTime(predicted.Ticks - 1))).Position.Length;
        Assert.True(atEntry < boundary);
        Assert.True(oneBefore >= boundary);
        _ = field;
    }

    /// <summary>
    /// Scheduling is CAPPED to the particles that can actually cross: only a
    /// sub-boundary periapsis gets an event. Three of five here — the ARMED
    /// COUNT is the contract (a ring of thousands that can never reach the air
    /// must cost nothing and queue nothing), which is what this pins;
    /// <c>RescheduleDebrisEntry</c>'s periapsis test is the cheap half of it
    /// and deliberately duplicates the predicate
    /// <see cref="TrajectoryPredictor.NextRadiusCrossing"/> opens with.
    /// </summary>
    [Fact]
    public void ForcedEntryScheduling_CoversOnlySubBoundaryPeriapsisParticles()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(TerraJson);
        CelestialBody terra = system["Terra"];
        double boundary = terra.AtmosphereTopRadius;

        var particles = new List<DebrisParticle>
        {
            NewParticle(0, terra, Elliptic(terra, boundary - 5.0e3, 4.0e7), 100.0, 1.0, 1.0),
            NewParticle(1, terra, Elliptic(terra, boundary + 5.0e3, 4.0e7), 100.0, 1.0, 1.0),
            NewParticle(2, terra, Elliptic(terra, boundary - 1.0e5, 3.0e7), 100.0, 1.0, 1.0),
            NewParticle(3, terra, Circular(terra, 2.0e7), 100.0, 1.0, 1.0),
            NewParticle(4, terra, Elliptic(terra, boundary - 1.0, 1.0e7), 100.0, 1.0, 1.0),
        };
        DebrisField field = InjectField(bodies, 0, terra, particles);

        int before = vessels.Scheduler.PendingCount;
        ScheduleDebrisEntries(vessels, field);
        Assert.Equal(3, vessels.Scheduler.PendingCount - before);
        _ = clock;
    }

    /// <summary>Spawning through the chokepoint is what arms the entries in
    /// the real game — the wiring, not just the scheduler call.</summary>
    [Fact]
    public void SpawnFieldInternal_ArmsForcedEntries_ForSubBoundaryParticlesOnly()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(TerraJson);
        CelestialBody terra = system["Terra"];

        // Every draw's periapsis lands in [3.0e7, 4.0e7) — nothing can reach
        // the atmosphere, so nothing may be scheduled.
        SpawnField(bodies, new DebrisFieldSpec(
            terra, 7UL, 8, 800.0, 3.0e7, 4.0e7, 0.3, 1.0, 1.0));
        Assert.Equal(0, vessels.Scheduler.PendingCount);

        // Every draw's periapsis lands in [Radius+1e4, Radius+3e4) — strictly
        // inside the 1.4e5 m atmosphere top, so all eight are armed.
        SpawnField(bodies, new DebrisFieldSpec(
            terra, 11UL, 8, 800.0, terra.Radius + 1.0e4, terra.Radius + 3.0e4,
            0.3, 1.0, 1.0));
        Assert.Equal(8, vessels.Scheduler.PendingCount);
        _ = clock;
    }

    /// <summary>A particle that leaves before its armed entry fires must take
    /// the event with it (Task 8's "Remove() cancels crossing events"
    /// invariant, applied to the per-particle events).</summary>
    [Fact]
    public void BurnUp_CancelsTheParticlesArmedForcedEntry()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(TerraJson);
        CelestialBody terra = system["Terra"];
        DebrisParticle particle = NewParticle(
            0, terra, Elliptic(terra, terra.AtmosphereTopRadius - 5.0e3, 4.0e7),
            5.0, 1.0, 2.0);
        DebrisField field = InjectField(bodies, 0, terra, [particle]);
        ScheduleDebrisEntries(vessels, field);
        Assert.Equal(1, vessels.Scheduler.PendingCount);

        // Force the entry state directly rather than waiting for the orbit:
        // this test is about the event's lifetime, not the crossing time.
        PromoteParticle(field, particle, new OrbitalState(EntryPosition, EntryVelocity));
        while (field.Particles.Count > 0 && clock.TickCount < 2000)
            vessels.Advance(1);

        Assert.Empty(field.Particles);
        Assert.Equal(0, vessels.Scheduler.PendingCount);
    }

    // ---- (4) surface impact and the crater path ---------------------------

    /// <summary>A radial plunge one substep from the ground: 3000 m/s covers
    /// 60 m per 0.02 s substep, so a particle 45 m up crosses the surface
    /// during the very first substep.</summary>
    private static (DebrisField Field, DebrisParticle Particle) PlungingParticle(
        BodyStateController bodies, CelestialBody parent, double massKg,
        double radiusMeters = 5.0) =>
        EnteringParticle(
            bodies, parent,
            new Vec3d(parent.Radius + 45.0, 0.0, 0.0), new Vec3d(-3000.0, 0.0, 0.0),
            massKg, radiusMeters, dragArea: 0.0);

    [Fact]
    public void SurfaceImpact_AboveTheCraterMassThreshold_AddsACrater()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(AirlessJson);
        CelestialBody p = system["P"];
        (DebrisField field, DebrisParticle particle) = PlungingParticle(bodies, p, 2.5e12);
        long generation = bodies.Generation;

        vessels.Advance(1);

        Assert.Empty(field.Particles);
        Assert.Single(p.Craters);
        Crater crater = p.Craters[0];
        // CraterScaling's shape, so the crater provably came from that path.
        AssertRelative(crater.RadiusMeters * CraterScaling.DepthToRadiusRatio,
            crater.DepthMeters, 1e-12, "depth/radius ratio");
        AssertRelative(crater.DepthMeters * CraterScaling.RimToDepthRatio,
            crater.RimHeightMeters, 1e-12, "rim/depth ratio");
        // Straight down the +X axis: the impact direction, body-fixed (P does
        // not rotate, so body-fixed == parent-relative).
        AssertRelative(1.0, crater.BodyFixedDirection.X, 1e-9, "crater direction X");
        // The internal path bumps Generation exactly once, like AddCrater.
        Assert.Equal(generation + 1, bodies.Generation);
        _ = (clock, particle);
    }

    [Fact]
    public void SurfaceImpact_AtTheCraterMassThreshold_RemovesSilently()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(AirlessJson);
        CelestialBody p = system["P"];
        (DebrisField field, _) = PlungingParticle(
            bodies, p, SimulationModeController.CraterMassThresholdKg);
        long generation = bodies.Generation;

        vessels.Advance(1);

        Assert.Empty(field.Particles);
        Assert.Empty(p.Craters);
        Assert.Equal(generation, bodies.Generation);
        _ = clock;
    }

    /// <summary>
    /// B4's bounds still apply to a debris crater, but mid-step there is no
    /// caller to hear a refusal — so an over-bound crater is CLAMPED, never
    /// dropped and never thrown. Post-ratification decision, Task 11.
    /// </summary>
    [Fact]
    public void OverBoundCraterFromDebris_IsClampedNotRefused()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(AirlessJson);
        CelestialBody p = system["P"];
        // 2.5e22 kg at 3 km/s gives R ≈ 1.5e6 m against a 5e5 m body: the
        // radius blows past π·R, the depth past the body radius, and the rim
        // past the physics altitude — all three B4 bounds at once.
        (DebrisField field, _) = PlungingParticle(bodies, p, 2.5e22);

        vessels.Advance(1);

        Assert.Empty(field.Particles);
        Crater crater = Assert.Single(p.Craters);
        Assert.Null(FirstCraterViolation(crater, p));
        Assert.True(crater.RadiusMeters < Math.PI * p.Radius);
        Assert.True(crater.DepthMeters < p.Radius);
        Assert.True(crater.RimHeightMeters < p.PhysicsAltitude);
        _ = clock;
    }

    /// <summary>Craters from debris are appended through
    /// <c>CelestialBody.AddCraterInternal</c>, so a body already at the 64
    /// cap evicts its smallest rather than refusing — the structural rule,
    /// unchanged.</summary>
    [Fact]
    public void CraterCap_IsEnforcedByEviction_OnTheDebrisPath()
    {
        (StarSystem system, SimClock _, SimulationModeController __,
            BodyStateController bodies) = NewWorld(AirlessJson);
        CelestialBody p = system["P"];

        for (int i = 0; i < CelestialBody.MaxCratersPerBody + 1; i++)
            AddCraterFromDebris(bodies, p,
                new Crater(Vec3d.UnitX, 1000.0 + i, 100.0, 10.0));

        Assert.Equal(CelestialBody.MaxCratersPerBody, p.Craters.Count);
        // The smallest (the first, radius 1000) was the one evicted.
        Assert.Equal(1001.0, p.Craters[0].RadiusMeters);
    }

    // ---- (5) precedence: a vessel hit beats the same substep's impact -----

    /// <summary>
    /// The pinned precedence rule. Debris integrates BEFORE the vessel loop,
    /// so a particle's surface crossing is STAGED before any vessel has been
    /// stepped — but a vessel that claims the particle during that same
    /// substep wins, and the staged crater never lands. A particle is consumed
    /// exactly once, by exactly one mechanism.
    /// </summary>
    [Fact]
    public void VesselHit_BeatsTheSameSubstepsSurfaceImpact()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(AirlessJson);
        CelestialBody p = system["P"];

        // Directly in the plunging particle's path, 30 m above the ground —
        // the particle's 60 m substep segment passes straight through it and
        // continues below the surface.
        var vessel = new Vessel("Target", p, Circular(p, p.Radius + 30.0), 2500.0, 3000.0)
        {
            DragArea = 12.0,
        };
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);
        SetPhysicsState(vessel, new Vec3d(p.Radius + 30.0, 0.0, 0.0), Vec3d.Zero);

        (DebrisField field, _) = PlungingParticle(bodies, p, 2.5e12, radiusMeters: 20.0);
        var impacts = new List<DebrisImpactEventArgs>();
        vessels.DebrisImpact += impacts.Add;

        vessels.Advance(1);

        Assert.Empty(field.Particles);
        Assert.Single(impacts);
        Assert.Empty(p.Craters);           // the staged crater was cancelled
        _ = clock;
    }

    /// <summary>
    /// The other half of the terminal-segment guard: once a particle has ended,
    /// the PADDED path samples that fill out the chunk's stride are frozen
    /// copies, not a trajectory, and a vessel must not be able to collide with
    /// them. Off-by-one here (<c>sample &gt; Segments</c> instead of
    /// <c>&gt;=</c>) turns a burned-up rock into a stationary target that can
    /// still be hit — which also steals the ending, since a vessel claim wins.
    /// </summary>
    /// <remarks>
    /// Geometry (review fix round 1, fold-in 4): the particle burns up during
    /// substep 0 of a 4-tick chunk and freezes at x ≈ 6 470 940 m, z ≈ 0. The
    /// vessel sweeps +Z at 15 km/s = 300 m per substep, starting 600 m short —
    /// so its closest approach is 300 m during substep 0 (no hit at the only
    /// segment the particle really travelled, against a ~52 m contact radius)
    /// and exactly 0 m during substep 1 (a hit, if and only if the guard lets
    /// the frozen sample through). The particle's 50 m radius makes the contact
    /// radius large enough that the metre-scale error in the predicted freeze
    /// point cannot matter, and its zero DragArea keeps that point a pure
    /// two-body arc.
    /// </remarks>
    [Fact]
    public void FrozenPathSamples_AfterAParticleEnds_AreNotCollidable()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(TerraJson);
        CelestialBody terra = system["Terra"];
        double entryX = terra.Radius + 1.0e5;   // 100 km: real air, ~9.7e-6 kg/m^3

        // 50 m radius against 1 kg: one substep's ablation is ~14 kg, so the
        // mass clamps to zero and the particle burns up during substep 0.
        (DebrisField field, _) = EnteringParticle(
            bodies, terra, new Vec3d(entryX, 0.0, 0.0), new Vec3d(-3000.0, 0.0, 0.0),
            massKg: 1.0, radiusMeters: 50.0, dragArea: 0.0);

        var vessel = new Vessel("Sweeper", terra, Circular(terra, entryX - 60.0), 2500.0, 3000.0)
        {
            DragArea = 12.0,
        };
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);
        SetPhysicsState(vessel,
            new Vec3d(entryX - 60.0, 0.0, -600.0), new Vec3d(0.0, 0.0, 15000.0));

        var impacts = new List<DebrisImpactEventArgs>();
        vessels.DebrisImpact += impacts.Add;

        vessels.Advance(4);   // one full PhysicsChunkTicks chunk

        Assert.Empty(field.Particles);            // burned up during substep 0
        Assert.Empty(impacts);                    // nothing hit the frozen copies
        _ = clock;
    }

    /// <summary>The control for the test above: with no vessel in the way the
    /// identical particle DOES crater the body.</summary>
    [Fact]
    public void WithNoVesselInTheWay_TheSameParticleCratersTheBody()
    {
        (StarSystem system, SimClock _, SimulationModeController vessels,
            BodyStateController bodies) = NewWorld(AirlessJson);
        CelestialBody p = system["P"];
        (DebrisField field, _) = PlungingParticle(bodies, p, 2.5e12, radiusMeters: 20.0);

        vessels.Advance(1);

        Assert.Empty(field.Particles);
        Assert.Single(p.Craters);
    }

    // ---- assertions -------------------------------------------------------

    private static void AssertRelative(
        double expected, double actual, double tolerance, string what)
    {
        double scale = Math.Max(Math.Abs(expected), 1.0);
        Assert.True(Math.Abs(actual - expected) <= tolerance * scale,
            $"{what}: expected {expected:R}, got {actual:R} " +
            $"(relative {Math.Abs(actual - expected) / scale:R})");
    }

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) --------

    private static DebrisParticle NewParticle(
        int id, CelestialBody parent, in OrbitalElements orbit,
        double massKg, double radiusMeters, double dragArea)
    {
        ConstructorInfo ctor = typeof(DebrisParticle).GetConstructor(
            BindingFlags.NonPublic | BindingFlags.Instance, null,
            [typeof(int), typeof(CelestialBody), typeof(OrbitalElements).MakeByRefType(),
             typeof(double), typeof(double), typeof(double)], null)
            ?? throw new InvalidOperationException("DebrisParticle ctor not found.");
        return (DebrisParticle)ctor.Invoke([id, parent, orbit, massKg, radiusMeters, dragArea]);
    }

    private static DebrisField InjectField(
        BodyStateController controller, int id, CelestialBody parent,
        IReadOnlyList<DebrisParticle> particles)
    {
        ConstructorInfo ctor = typeof(DebrisField).GetConstructor(
            BindingFlags.NonPublic | BindingFlags.Instance, null,
            [typeof(int), typeof(CelestialBody), typeof(ulong),
             typeof(IReadOnlyList<DebrisParticle>)], null)
            ?? throw new InvalidOperationException("DebrisField ctor not found.");
        var field = (DebrisField)ctor.Invoke([id, parent, 0UL, particles]);
        FieldInfo registry = typeof(BodyStateController).GetField(
            "_debrisFields", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("_debrisFields not found.");
        ((List<DebrisField>)registry.GetValue(controller)!).Add(field);
        return field;
    }

    private static void PromoteParticle(
        DebrisField field, DebrisParticle particle, in OrbitalState state)
    {
        MethodInfo method = typeof(DebrisField).GetMethod(
            "PromoteParticleInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("PromoteParticleInternal not found.");
        method.Invoke(field, [particle, state]);
    }

    private static void ScheduleDebrisEntries(
        SimulationModeController vessels, DebrisField field)
    {
        MethodInfo method = typeof(SimulationModeController).GetMethod(
            "ScheduleDebrisEntriesInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("ScheduleDebrisEntriesInternal not found.");
        method.Invoke(vessels, [field]);
    }

    private static void AddCraterFromDebris(
        BodyStateController bodies, CelestialBody body, in Crater crater)
    {
        MethodInfo method = typeof(BodyStateController).GetMethod(
            "AddCraterFromDebrisInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("AddCraterFromDebrisInternal not found.");
        method.Invoke(bodies, [body, crater]);
    }

    private static DebrisField SpawnField(BodyStateController controller, in DebrisFieldSpec spec)
    {
        MethodInfo method = typeof(BodyStateController).GetMethod(
            "SpawnFieldInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("SpawnFieldInternal not found.");
        return (DebrisField)method.Invoke(controller, [spec])!;
    }

    /// <summary>The SHARED B4 predicate — the clamp's output must satisfy the
    /// very validator <c>AddCrater</c> refuses on.</summary>
    private static string? FirstCraterViolation(in Crater crater, CelestialBody body)
    {
        Type validation = typeof(CelestialBody).Assembly.GetType("Engine.Sim.CraterValidation")
            ?? throw new InvalidOperationException("CraterValidation not found.");
        MethodInfo method = validation.GetMethod(
            "FirstViolation", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("FirstViolation not found.");
        return (string?)method.Invoke(null,
            [crater, body.Radius, body.PhysicsAltitude, body.Terrain?.AmplitudeMeters ?? 0.0]);
    }

    /// <summary>Places a PHYSICS vessel at an exact state — the chokepoint's
    /// own per-substep mutator, which is what <c>StepBy</c> itself uses.</summary>
    private static void SetPhysicsState(Vessel vessel, in Vec3d position, in Vec3d velocity)
    {
        MethodInfo method = typeof(Vessel).GetMethod(
            "StepPhysics", BindingFlags.NonPublic | BindingFlags.Instance, null,
            [typeof(Vec3d).MakeByRefType(), typeof(Vec3d).MakeByRefType(), typeof(double)], null)
            ?? throw new InvalidOperationException("Vessel.StepPhysics not found.");
        method.Invoke(vessel, [position, velocity, vessel.MassKg]);
    }
}
