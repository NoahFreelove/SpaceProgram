using System;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13b Task 8 (design record §9.3, addendum §5.4/B16, acceptance pin
/// l): the debris band warp rule wired through
/// <see cref="SimulationModeController.ClampWarp"/>. Reached via reflection
/// for every internal member (<c>SpawnFieldInternal</c>,
/// <c>MarkConsumedInternal</c>, <c>RemoveConsumedInternal</c>) — same house
/// pattern as <see cref="DebrisSpawnTests"/>, no InternalsVisibleTo.
/// </summary>
public class DebrisWarpRuleTests
{
    // Root star (mu=1e20) + two children "P"/"Q" (mu=1e12, radius=1e6),
    // spaced far enough apart (a=1e11 / 2e11) that neither's sphere of
    // influence (~6.31e7 m / ~1.26e8 m, same formula as DebrisSpawnTests)
    // comes anywhere near the other -- exactly what test 4 (a field around
    // a DIFFERENT parent must be ignored) needs.
    private const string SystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "Q", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 2.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    private static (StarSystem System, SimClock Clock, SimulationModeController Vessels,
        BodyStateController Controller) NewWorld()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        // BodyStateController's own constructor is what wires
        // AttachDebrisSource (BSC -> SMC) -- nothing else in this test file
        // ever needs to touch that plumbing directly.
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        return (system, clock, vessels, controller);
    }

    // A minimal, always-valid spec: every particle's periapsis/apoapsis
    // draw lands in the HALF-OPEN band [2.0e6, 3.0e6) (MinPeriapsis is the
    // hard lower bound, MaxApoapsis the hard upper bound on every draw --
    // SpawnFieldNoBumpInternal's own loop), so field.MinRadius is ALWAYS >=
    // 2.0e6 and field.MaxRadius is ALWAYS <= 3.0e6 regardless of the seed.
    private static DebrisFieldSpec ValidSpec(CelestialBody parent, ulong seed, int count = 6) =>
        new(parent, seed, count, count * 100.0, 2.0e6, 3.0e6, 0.3, 1.0, 1.0);

    // An elliptic orbit whose [periapsis, apoapsis] interval ENCLOSES the
    // hard [2.0e6, 3.0e6) draw band above -- guaranteed to overlap ANY
    // field spawned from ValidSpec, regardless of the seed's exact draw,
    // without ever having to read the field's actual MinRadius/MaxRadius.
    private static OrbitalElements EnclosingOrbit(CelestialBody parent) =>
        Elliptic(parent, periapsis: 1.5e6, apoapsis: 3.5e6);

    // An elliptic orbit whose apoapsis stays strictly BELOW the hard lower
    // bound of the draw band (2.0e6) -- guaranteed to NEVER reach any
    // ValidSpec field, regardless of the seed.
    private static OrbitalElements NeverReachingOrbit(CelestialBody parent) =>
        Elliptic(parent, periapsis: 1.1e6, apoapsis: 1.9e6);

    private static OrbitalElements Elliptic(
        CelestialBody parent, double periapsis, double apoapsis, double meanAnomalyAtEpoch = 0.0)
    {
        double a = (periapsis + apoapsis) / 2.0;
        double e = (apoapsis - periapsis) / (apoapsis + periapsis);
        return new OrbitalElements(
            a, e, 0.0, 0.0, 0.0, meanAnomalyAtEpoch, 0.0, parent.GravitationalParameter);
    }

    // a = periapsis / (1 - e): with e > 1, (1 - e) is negative, so this is
    // negative automatically -- the correct sign for the hyperbolic regime
    // (OrbitalElements.PeriapsisRadius = a*(1-e), which recovers +periapsis
    // exactly since the two negatives cancel).
    private static OrbitalElements Hyperbolic(
        CelestialBody parent, double periapsis, double eccentricity, double meanAnomalyAtEpoch) =>
        new(periapsis / (1.0 - eccentricity), eccentricity, 0.0, 0.0, 0.0,
            meanAnomalyAtEpoch, 0.0, parent.GravitationalParameter);

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) --------

    private static DebrisField SpawnField(BodyStateController controller, in DebrisFieldSpec spec)
    {
        MethodInfo method = typeof(BodyStateController).GetMethod(
            "SpawnFieldInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("SpawnFieldInternal not found.");
        object?[] args = [spec];
        return (DebrisField)method.Invoke(controller, args)!;
    }

    private static void MarkConsumed(DebrisParticle particle) =>
        Invoke(typeof(DebrisParticle), particle, "MarkConsumedInternal");

    private static void RemoveConsumed(DebrisField field) =>
        Invoke(typeof(DebrisField), field, "RemoveConsumedInternal");

    private static void Invoke(Type type, object target, string methodName, params object?[] args)
    {
        MethodInfo method = type.GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{methodName} not found.");
        method.Invoke(target, args);
    }

    /// <summary>Empties <paramref name="field"/> entirely via the SAME two
    /// internal steps a real hit-consumption pass would use (mark, then
    /// compact) -- deliberately NOT going through
    /// <see cref="BodyStateController"/> at all, so a test relying on this
    /// exercises <see cref="SimulationModeController.ClampWarp"/>'s OWN
    /// fresh-read guard rather than the BSC-side re-prediction hook.</summary>
    private static void EmptyField(DebrisField field)
    {
        foreach (DebrisParticle particle in field.Particles)
            MarkConsumed(particle);
        RemoveConsumed(field);
    }

    // ---- (2) overlap now -> clamped immediately ----------------------------

    [Fact]
    public void ClampWarp_RailsVesselOverlappingBandNow_ClampsImmediately()
    {
        (StarSystem system, _, SimulationModeController controller, BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 1UL));
        Assert.NotEmpty(field.Particles);

        var vessel = new Vessel("Runner", p, EnclosingOrbit(p));
        controller.Register(vessel);

        Assert.Equal(SimulationModeController.MaxDebrisWarpFactor, controller.ClampWarp(1_000_000));
        // No physics vessel, no other scheduled event: Advance(1e6) must
        // stop at exactly the debris cap, not the requested warp.
        Assert.Equal(SimulationModeController.MaxDebrisWarpFactor, controller.Advance(1_000_000));
    }

    // ---- (3) no overlap ever -> never clamped, nothing scheduled -----------

    [Fact]
    public void ClampWarp_RailsVesselOrbitNeverReachesBand_NeverClamps_AndSchedulesNoEvent()
    {
        (StarSystem system, _, SimulationModeController controller, BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 2UL));
        Assert.NotEmpty(field.Particles);

        var vessel = new Vessel("Low", p, NeverReachingOrbit(p));
        controller.Register(vessel);

        // Proven, not merely observed (see RescheduleDebrisCrossing's own
        // remarks): a fixed elliptic orbit whose apoapsis never reaches the
        // band can never cross into it, so NOTHING should be scheduled --
        // this is the "does a 2048-particle field explode the scheduler"
        // self-review question answered at zero.
        Assert.Equal(0, controller.Scheduler.PendingCount);
        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));
        Assert.Equal(1_000_000, controller.Advance(1_000_000));
    }

    // ---- (4) field around a DIFFERENT parent -> ignored --------------------

    [Fact]
    public void ClampWarp_FieldAroundDifferentParent_IsIgnored()
    {
        (StarSystem system, _, SimulationModeController controller, BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];
        CelestialBody q = system["Q"];
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 3UL));
        Assert.NotEmpty(field.Particles);

        // The SAME enclosing interval that clamps around P (test 2) does
        // NOT clamp around Q -- there is no field there.
        var vessel = new Vessel("Elsewhere", q, EnclosingOrbit(q));
        controller.Register(vessel);

        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));
    }

    // ---- (5) emptied field -> clamp releases -------------------------------

    [Fact]
    public void ClampWarp_EmptiedField_ReleasesTheClamp()
    {
        (StarSystem system, _, SimulationModeController controller, BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 4UL));
        Assert.NotEmpty(field.Particles);

        var vessel = new Vessel("Runner", p, EnclosingOrbit(p));
        controller.Register(vessel);
        Assert.Equal(SimulationModeController.MaxDebrisWarpFactor, controller.ClampWarp(1_000_000));

        // Empty the field via the SAME internal path a hit-consumption pass
        // would use, entirely bypassing BodyStateController -- this proves
        // the release comes from ClampWarp's own fresh (Particles.Count >
        // 0) read, not from any re-prediction hook firing.
        EmptyField(field);
        Assert.Empty(field.Particles);

        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));
    }

    // ---- (6) hyperbolic rails vessel: current-radius case ------------------

    [Fact]
    public void ClampWarp_HyperbolicVessel_UsesCurrentRadius_NotPeriapsisApoapsisInterval()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller, BodyStateController bsc) =
            NewWorld();
        CelestialBody p = system["P"];
        // ParticleCount 1: field.MinRadius/MaxRadius are exactly that one
        // particle's periapsis/apoapsis -- a known, narrow band to place a
        // hyperbolic periapsis inside vs. far outside.
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 5UL, count: 1));
        double bandMid = (field.MinRadius + field.MaxRadius) / 2.0;

        // AT periapsis (mean anomaly 0 == the epoch, so current radius at
        // t = 0 IS the periapsis) and comfortably inside the band.
        var inBand = new Vessel(
            "InBand", p, Hyperbolic(p, periapsis: bandMid, eccentricity: 1.2, meanAnomalyAtEpoch: 0.0));
        controller.Register(inBand);
        Assert.Equal(SimulationModeController.MaxDebrisWarpFactor, controller.ClampWarp(1_000_000));

        // A SEPARATE hyperbolic vessel whose periapsis -- and therefore its
        // t = 0 current radius, since it too starts exactly at periapsis --
        // sits far ABOVE the band's outer edge. Elliptic vessels compare
        // [periapsis, apoapsis] to the band; a hyperbolic one has no finite
        // apoapsis at all, so if this were (incorrectly) treated as an
        // open-ended "periapsis to infinity" interval it would ALSO always
        // overlap. It must not: the actual rule is the single current
        // radius, which here is outside the band.
        var farOutside = new Vessel(
            "FarOutside", p,
            Hyperbolic(p, periapsis: field.MaxRadius * 10.0, eccentricity: 1.2, meanAnomalyAtEpoch: 0.0));
        controller.Register(farOutside);

        // Remove the in-band vessel so only the far-outside one is left --
        // isolates the assertion to the hyperbolic branch actually being
        // false here, not merely "something else in the world clamps".
        controller.Remove(inBand);
        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));
    }

    // ---- (1) pin (l): exact-tick clamp on a hyperbolic entry ---------------

    /// <summary>
    /// Mirrors the Phase 7 forced-entry pin's shape exactly
    /// (<c>LandingAndEntryTests.AtmosphereEntry_ForcesPhysics_AtTheExactScheduledTick_UnderMaxWarp</c>):
    /// predict the crossing independently via the same
    /// <see cref="TrajectoryPredictor.NextRadiusCrossing"/> the controller
    /// uses, assert the controller SCHEDULED it there, then advance under a
    /// single 1e6x request and assert the clock lands within
    /// <see cref="SimulationModeController.MaxDebrisWarpFactor"/> ticks past
    /// it -- i.e. warp could not jump straight through.
    /// </summary>
    [Fact]
    public void ClampWarp_HyperbolicVesselEnteringABand_ClampsAtTheExactCrossingTick()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller, BodyStateController bsc) =
            NewWorld();
        CelestialBody p = system["P"];
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 6UL, count: 1));
        double periapsis = (field.MinRadius + field.MaxRadius) / 2.0;   // inside the band

        // Approaching from far away (negative mean anomaly = before
        // periapsis), current radius starts well outside the band.
        OrbitalElements orbit = Hyperbolic(p, periapsis, eccentricity: 1.2, meanAnomalyAtEpoch: -0.3);
        var vessel = new Vessel("Flyby", p, orbit, massKg: 500.0);

        SimTime? predicted = TrajectoryPredictor.NextRadiusCrossing(
            p, orbit, clock, clock.Now, field.MaxRadius);
        Assert.NotNull(predicted);
        Assert.True(predicted!.Value.Ticks is > 0 and < 900_000,
            "test setup must land the crossing well inside a single 1e6x warp jump");

        controller.Register(vessel);
        // The controller's OWN prediction (RescheduleDebrisCrossing, run
        // from Register via RescheduleTransition) agrees with the
        // independent one above, bit for bit -- same function, same inputs.
        SimTime? scheduled = controller.Scheduler.NextEventTime;
        Assert.NotNull(scheduled);
        Assert.Equal(predicted.Value.Ticks, scheduled!.Value.Ticks);

        // Not yet inside the band: no physics vessel, no debris overlap yet.
        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));

        long advanced = controller.Advance(1_000_000);

        Assert.True(advanced < 1_000_000,
            "a single 1e6x Advance must not jump straight through the band entry");
        Assert.InRange(clock.TickCount - predicted.Value.Ticks,
            0, SimulationModeController.MaxDebrisWarpFactor);
        // Clamped from here on: a fresh evaluation at the landed tick sees
        // the vessel's current radius inside the band.
        Assert.Equal(SimulationModeController.MaxDebrisWarpFactor, controller.ClampWarp(1_000_000));
    }

    // ---- (7) field spawn mid-run re-arms -----------------------------------

    [Fact]
    public void ClampWarp_FieldSpawnedMidRun_EngagesTheClampAtTheNextReClamp()
    {
        (StarSystem system, _, SimulationModeController controller, BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];

        // Registered BEFORE any field exists: the debris source returns an
        // empty list, so nothing overlaps and nothing is scheduled.
        var vessel = new Vessel("Runner", p, EnclosingOrbit(p));
        controller.Register(vessel);
        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));
        Assert.Equal(0, controller.Scheduler.PendingCount);

        // SpawnFieldInternal's own call to RepredictDebrisBands (BSC -> SMC)
        // is what makes this visible WITHOUT an intervening Advance call --
        // the vessel's orbit already statically overlaps the new field, so
        // there is nothing to wait for; ClampWarp's fresh read alone would
        // already have caught this on its very next call regardless.
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 7UL));
        Assert.NotEmpty(field.Particles);
        Assert.Equal(SimulationModeController.MaxDebrisWarpFactor, controller.ClampWarp(1_000_000));

        // Self-review: an emptied-then-refilled field re-arms too. Emptying
        // the ONLY active field releases the clamp again...
        EmptyField(field);
        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));

        // ...and spawning a FRESH field over the same band re-engages it,
        // again via RepredictDebrisBands, with no Advance in between.
        DebrisField refill = SpawnField(bsc, ValidSpec(p, seed: 8UL));
        Assert.NotEmpty(refill.Particles);
        Assert.Equal(SimulationModeController.MaxDebrisWarpFactor, controller.ClampWarp(1_000_000));
    }

    // ---- self-review: events are per-vessel, not per-particle --------------

    [Fact]
    public void RescheduleDebrisCrossing_WithA2000ParticleField_SchedulesOnlyOneEvent_NotOnePerParticle()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller, BodyStateController bsc) =
            NewWorld();
        CelestialBody p = system["P"];
        // A large field (under the 2048 system-wide cap, so no culling
        // complicates the count) -- the concern under test is whether
        // scheduling scales with PARTICLE count or VESSEL count.
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 9UL, count: 2000));
        Assert.Equal(2000, field.Particles.Count);

        // Three vessels: already overlapping (no event needed -- already
        // clamped), never reaches the band (no event needed -- proven
        // impossible), and a hyperbolic approach (exactly one event needed).
        var already = new Vessel("Already", p, EnclosingOrbit(p));
        var never = new Vessel("Never", p, NeverReachingOrbit(p));
        double periapsis = (field.MinRadius + field.MaxRadius) / 2.0;
        var approaching = new Vessel(
            "Approaching", p,
            Hyperbolic(p, periapsis, eccentricity: 1.2, meanAnomalyAtEpoch: -0.3));

        controller.Register(already);
        controller.Register(never);
        controller.Register(approaching);

        // Bounded by VESSEL count (3), nowhere near PARTICLE count (2000).
        // Exactly 2 in practice: one debris-crossing event for
        // "approaching", plus one ORDINARY (unrelated) SOI-exit event that
        // any hyperbolic rails vessel around a non-root body already gets
        // from Phase 5/6's own RescheduleTransition -- "already" and
        // "never" contribute zero. The upper bound below is the actual
        // claim under test; it is asserted loosely enough to not be
        // fragile against that orthogonal scheduling.
        Assert.True(controller.Scheduler.PendingCount <= 3,
            $"expected O(vessels)=3 pending events at most, got {controller.Scheduler.PendingCount}");
        Assert.True(controller.Scheduler.PendingCount >= 1,
            "the approaching hyperbolic vessel must have scheduled its debris crossing");
    }
}
