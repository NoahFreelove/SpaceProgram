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

    /// <summary>Advances to EXACTLY <paramref name="targetTick"/>, never
    /// overshooting: each request is capped to the remaining distance,
    /// mirroring <c>AutoModeSwitchingTests.AdvanceTo</c>'s own shape. Used
    /// where a test needs the clock to land on a specific tick either side
    /// of a predicted crossing, not merely "somewhere past it".</summary>
    private static void AdvanceTo(SimulationModeController controller, SimClock clock, long targetTick)
    {
        while (clock.TickCount < targetTick)
            controller.Advance(Math.Min(1_000_000, targetTick - clock.TickCount));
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

    [Fact]
    public void ClampWarp_CraftNobodyIsFlying_LetsTimeGoByAsFastAsItLikes()
    {
        (StarSystem system, _, SimulationModeController controller, BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"]; SpawnField(bsc, ValidSpec(p, seed: 1UL));
        var left = new Vessel("Left behind", p, EnclosingOrbit(p)) { Unattended = true }; controller.Register(left);

        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));
        var orbit = left.Orbit; controller.Advance(1_000_000); Assert.Equal(orbit, left.Orbit);
        // Somebody taking the controls brings the ceiling back.
        left.Unattended = false; Assert.Equal(SimulationModeController.MaxDebrisWarpFactor, controller.ClampWarp(1_000_000));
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

    // ---- review fix round 1 ------------------------------------------------

    /// <summary>
    /// FINDING (Important): <c>Remove(Vessel)</c> cancelled
    /// <c>_transitionEvents</c> but not <c>_debrisCrossingEvents</c> —
    /// contradicting the class's own doc claiming the two mirror exactly.
    /// A removed vessel's still-armed debris-crossing event is a live
    /// <see cref="SimEventScheduler"/> entry closing over an object nothing
    /// else references (a GC leak) AND a phantom chunk boundary that
    /// throttles every OTHER vessel's warp until it fires — permanently, if
    /// the tick is never reached (an elliptic vessel that was still only
    /// "approaching" a not-yet-overlapping band never fires at all).
    /// </summary>
    [Fact]
    public void Remove_CancelsAPendingDebrisCrossingEvent_NoPhantomChunkBoundaryRemains()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller, BodyStateController bsc) =
            NewWorld();
        CelestialBody p = system["P"];
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 10UL, count: 1));
        double periapsis = (field.MinRadius + field.MaxRadius) / 2.0;

        OrbitalElements orbit = Hyperbolic(p, periapsis, eccentricity: 1.2, meanAnomalyAtEpoch: -0.3);
        var vessel = new Vessel("Flyby", p, orbit, massKg: 500.0);
        controller.Register(vessel);

        Assert.True(controller.Scheduler.PendingCount > 0,
            "registration must have armed the debris-crossing event (and possibly an " +
            "unrelated SOI-exit one)");

        controller.Remove(vessel);

        Assert.Equal(0, controller.Scheduler.PendingCount);

        // The strongest form of the regression: without the fix, the
        // orphaned debris-crossing event still lives in the scheduler and
        // forces Advance to chunk-split its clock jump AT the phantom
        // tick, so a single 1e6x request returns fewer ticks than
        // requested even though no vessel is registered anymore.
        long advanced = controller.Advance(1_000_000);
        Assert.Equal(1_000_000, advanced);
    }

    /// <summary>
    /// FOLD-IN (1): <c>AttachDebrisSource</c>'s own doc claims "EXACTLY
    /// ONCE" — a second attach (e.g. two <see cref="BodyStateController"/>
    /// instances wired to the same <see cref="SimulationModeController"/>,
    /// a wiring bug rather than a legitimate re-wiring) now fails loudly,
    /// matching <see cref="SimulationModeController.Register"/>'s own
    /// duplicate-vessel house style.
    /// </summary>
    [Fact]
    public void AttachDebrisSource_SecondBodyStateControllerOverSameVessels_ThrowsInvalidOperation()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels, _) = NewWorld();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => new BodyStateController(system, clock, vessels, 0UL));
        Assert.Contains("AttachDebrisSource", ex.Message);
    }

    /// <summary>
    /// FOLD-IN (2a): the mirror of the false-positive this task's TDD cycle
    /// caught (there: an elliptic orbit sitting entirely BELOW a band's
    /// inner edge). Here the orbit sits entirely ABOVE the band's outer
    /// edge (periapsis beyond the hard upper bound of every
    /// <see cref="ValidSpec"/> draw) — the orbit never dips low enough to
    /// reach it, so nothing should ever be scheduled and the clamp should
    /// never engage. Both guards (the elliptic branch of
    /// <c>VesselOverlapsField</c>, and <c>NextRadiusCrossing</c>'s own
    /// <c>PeriapsisRadius &gt;= rTop</c> short-circuit) already make this
    /// correct; this test pins it so a future change cannot silently break
    /// either one.
    /// </summary>
    [Fact]
    public void ClampWarp_RailsVesselOrbitEntirelyAboveBand_NeverClamps_AndSchedulesNoEvent()
    {
        (StarSystem system, _, SimulationModeController controller, BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 11UL));
        Assert.NotEmpty(field.Particles);

        // periapsis > 3.0e6 (ValidSpec's hard MaxApoapsis bound): the
        // vessel's minimum-ever radius is already beyond every possible
        // field.MaxRadius, regardless of the seed's exact draw.
        var vessel = new Vessel("High", p, Elliptic(p, periapsis: 3.5e6, apoapsis: 5.0e6));
        controller.Register(vessel);

        Assert.Equal(0, controller.Scheduler.PendingCount);
        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));
    }

    /// <summary>
    /// FOLD-IN (2b): a SPANNING orbit — [periapsis, apoapsis] fully
    /// CONTAINS [MinRadius, MaxRadius], the opposite extreme from
    /// <see cref="EnclosingOrbit"/>'s own "encloses the band" case only in
    /// name (they are the identical relationship — periapsis below
    /// MinRadius, apoapsis above MaxRadius) — pinned as its own named
    /// regression per the reviewer's request: already overlapping at
    /// registration, so the clamp engages immediately AND nothing is ever
    /// scheduled (there is nothing to wait for).
    /// </summary>
    [Fact]
    public void ClampWarp_SpanningOrbitFullyContainingTheBand_ClampsImmediately_AndSchedulesNoEvent()
    {
        (StarSystem system, _, SimulationModeController controller, BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 12UL));
        Assert.NotEmpty(field.Particles);

        var vessel = new Vessel("Spanning", p, EnclosingOrbit(p));
        controller.Register(vessel);

        Assert.Equal(SimulationModeController.MaxDebrisWarpFactor, controller.ClampWarp(1_000_000));
        Assert.Equal(0, controller.Scheduler.PendingCount);
    }

    /// <summary>
    /// FOLD-IN (3): strengthens pin (l) to the Phase 7 boundary standard —
    /// state either side of the EXACT tick, via targeted chunks that land
    /// precisely on <c>predicted - 1</c> and <c>predicted</c>, rather than
    /// only the wiring-equality check (<c>Scheduler.NextEventTime ==
    /// predicted</c>) the original pin (l) test relied on.
    /// </summary>
    [Fact]
    public void ClampWarp_HyperbolicVesselEnteringABand_UnclampedOneTickBefore_ClampedExactlyAtTheCrossingTick()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller, BodyStateController bsc) =
            NewWorld();
        CelestialBody p = system["P"];
        DebrisField field = SpawnField(bsc, ValidSpec(p, seed: 13UL, count: 1));
        double periapsis = (field.MinRadius + field.MaxRadius) / 2.0;

        OrbitalElements orbit = Hyperbolic(p, periapsis, eccentricity: 1.2, meanAnomalyAtEpoch: -0.3);
        var vessel = new Vessel("Flyby", p, orbit, massKg: 500.0);

        SimTime? predicted = TrajectoryPredictor.NextRadiusCrossing(
            p, orbit, clock, clock.Now, field.MaxRadius);
        Assert.NotNull(predicted);
        Assert.True(predicted!.Value.Ticks > 1,
            "test setup needs at least one tick of headroom before the crossing");

        controller.Register(vessel);

        AdvanceTo(controller, clock, predicted.Value.Ticks - 1);
        Assert.Equal(predicted.Value.Ticks - 1, clock.TickCount);
        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));

        AdvanceTo(controller, clock, predicted.Value.Ticks);
        Assert.Equal(predicted.Value.Ticks, clock.TickCount);
        Assert.Equal(SimulationModeController.MaxDebrisWarpFactor, controller.ClampWarp(1_000_000));
    }

    [Fact]
    public void RebuildBands_ReleasesStaleClampButKeepsRemainingHazardAndSaveIdentity()
    {
        var (system, clock, vessels, bodies) = NewWorld();
        var parent = system["P"];
        var field = SpawnField(bodies, ValidSpec(parent, 7));
        var particle = field.Particles[0];
        var original = particle.Orbit;
        var vessel = new Vessel("Outside", parent, Elliptic(parent, 4e6, 5e6));
        vessels.Register(vessel);
        Invoke(typeof(DebrisField), field, "RewriteRailsOrbitInternal", particle,
            Elliptic(parent, 2e6, 6e6));
        Assert.Equal(100, vessels.ClampWarp(1000000));
        bodies.RebuildDebrisBands();
        Assert.Equal(100, vessels.ClampWarp(1000000)); // genuine hazard remains
        Invoke(typeof(DebrisField), field, "RewriteRailsOrbitInternal", particle, original);
        Assert.Equal(100, vessels.ClampWarp(1000000)); // old hull still covers it
        Assert.Equal(1, bodies.RebuildDebrisBands());
        Assert.Equal(1000000, vessels.ClampWarp(1000000));
        var saved = SaveGame.Save(system, clock, vessels, bodies);
        var loaded = SaveGame.Load(saved);
        Assert.Equal(saved, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
        for (int i = 0; i < 30; i++)
        {
            vessels.Advance(100);
            loaded.Controller.Advance(100);
        }
        Assert.Equal(SaveGame.Save(system, clock, vessels, bodies),
            SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
    }

    [Fact]
    public void RebuildBands_DoesNotShrinkFieldWithIntegratedParticleOrEmptyField()
    {
        var (system, clock, vessels, bodies) = NewWorld();
        var field = SpawnField(bodies, ValidSpec(system["P"], 7));
        var particle = field.Particles[0];
        var original = particle.Orbit;
        Invoke(typeof(DebrisField), field, "RewriteRailsOrbitInternal", particle,
            Elliptic(system["P"], 2e6, 6e6));
        Invoke(typeof(DebrisField), field, "RewriteRailsOrbitInternal", particle, original);
        var state = OrbitalMechanics.ToStateVectors(original, clock.CurrentSeconds);
        Invoke(typeof(DebrisField), field, "PromoteParticleInternal", particle, state);
        double before = field.MaxRadius;
        Assert.Equal(0, bodies.RebuildDebrisBands());
        Assert.Equal(before, field.MaxRadius);
        EmptyField(field);
        Assert.Equal(0, bodies.RebuildDebrisBands());
    }

    [Fact]
    public void RebuildBands_RearmsHyperbolicEntryAtExactTick()
    {
        var (system, clock, controller, bodies) = NewWorld();
        var parent = system["P"];
        var field = SpawnField(bodies, ValidSpec(parent, 13, 1));
        var particle = field.Particles[0];
        var original = particle.Orbit;
        double min = field.MinRadius, max = field.MaxRadius;
        var orbit = Hyperbolic(parent, (min + max) / 2, 1.2, -.3);
        var predicted = TrajectoryPredictor.NextRadiusCrossing(parent, orbit, clock, clock.Now, max);
        Assert.NotNull(predicted);
        Invoke(typeof(DebrisField), field, "RewriteRailsOrbitInternal", particle,
            Elliptic(parent, min, 6e6));
        Invoke(typeof(DebrisField), field, "RewriteRailsOrbitInternal", particle, original);
        controller.Register(new Vessel("Flyby", parent, orbit));
        Assert.Equal(1, bodies.RebuildDebrisBands());
        AdvanceTo(controller, clock, predicted!.Value.Ticks - 1);
        Assert.Equal(1000000, controller.ClampWarp(1000000));
        AdvanceTo(controller, clock, predicted.Value.Ticks);
        Assert.Equal(100, controller.ClampWarp(1000000));
    }
}
