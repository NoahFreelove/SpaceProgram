using System;
using System.Collections.Generic;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13b Task 7 (design record §12, spec pin k):
/// <see cref="SimulationModeController.OrphanVessel"/> — the chokepoint
/// operation a transaction commit runs when it removes a vessel's world (or
/// its parent chain otherwise changes) out from under it. The engine
/// reports, never kills (§2, §22.14): this converts the vessel to absolute
/// state at the exact tick (LANDED including the ω×r surface-velocity
/// term), reparents it to the post-transaction SOI owner, and enters
/// PHYSICS. Internals are reached by reflection — no InternalsVisibleTo,
/// house style, same as <see cref="MuCascadeTests"/>.
/// </summary>
public class OrphaningTests
{
    // Root <- Planet <- Moon (rotating). SOI budget mirrors MuCascadeTests'
    // CascadeSystemJson: Planet.SOI = 1e10*(1e16/1e20)^0.4 = 2.51188e8 m
    // (Moon's apoapsis 5.25e7 m sits comfortably inside), Moon.SOI =
    // 5e7*(1e12/1e16)^0.4 = 1.2559e6 m (a vessel at a=4e5 m, e=0.05,
    // apoapsis 4.2e5 m, sits comfortably inside that in turn).
    private const string SystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "Planet", "mu": 1.0e16, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0.2, "raan": 0.3, "argPe": 0.4,
                         "meanAnomalyAtEpoch": 0.5, "epoch": 0 },
              "children": [
                { "name": "Moon", "mu": 1.0e12, "radius": 2.0e5,
                  "orbit": { "a": 5.0e7, "e": 0.05, "i": 0.1, "raan": 0.2, "argPe": 0.3,
                             "meanAnomalyAtEpoch": 0.4, "epoch": 0 },
                  "rotation": { "period": 3600.0, "epochAngle": 0.7, "epoch": 0.0 } }
              ] } ] }
        """;

    // Root <- Planet <- {MoonM, MoonN}: the SIBLING fixture the whole-branch
    // review's finding G needs. Numbers are chosen so a vessel at MoonM sits
    // spatially INSIDE MoonN's sphere while MoonM's own centre stays outside
    // it (so the pre-commit hierarchy is itself ordinary):
    //   Planet.SOI = 1.0e10·(1e16/1e20)^0.4 = 2.51188e8 m
    //   MoonM.SOI  = 5.04e7·(1e12/1e16)^0.4 = 1.26599e6 m
    //   MoonN.SOI  = 6.00e7·(1e14/1e16)^0.4 = 9.50946e6 m
    // Both moons are circular, coplanar and at mean anomaly 0, so at t = 0
    // they sit on +x at 5.04e7 m and 6.00e7 m: 9.60e6 m apart, i.e. MoonM is
    // 9.06e4 m OUTSIDE MoonN's sphere, while a vessel 2.0e5 m up the +x face
    // of MoonM is 9.40e6 m from MoonN — 1.09e5 m INSIDE it.
    private const string TwoMoonSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "Planet", "mu": 1.0e16, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "MoonM", "mu": 1.0e12, "radius": 2.0e5,
                  "orbit": { "a": 5.04e7, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 },
                  "rotation": { "period": 3600.0, "epochAngle": 0.0, "epoch": 0.0 } },
                { "name": "MoonN", "mu": 1.0e14, "radius": 3.0e5,
                  "orbit": { "a": 6.0e7, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } }
              ] } ] }
        """;

    private sealed record World(StarSystem System, SimClock Clock, SimulationModeController Vessels)
    {
        public CelestialBody this[string name] => System[name];
    }

    /// <summary>A world with the BODY chokepoint too — the finding-G tests go
    /// through <see cref="BodyStateController.Commit"/> rather than calling
    /// <see cref="SimulationModeController.OrphanVessel"/> directly, because
    /// the defect is in how the COMMIT resolves the new parent, not in what
    /// OrphanVessel does once it is handed one.</summary>
    private sealed record CommitWorld(
        StarSystem System, SimClock Clock, SimulationModeController Vessels,
        BodyStateController Bodies)
    {
        public CelestialBody this[string name] => System[name];
    }

    private static World NewWorld()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        return new World(system, clock, vessels);
    }

    private static CommitWorld NewCommitWorld(string json)
    {
        StarSystem system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        return new CommitWorld(system, clock, vessels,
            new BodyStateController(system, clock, vessels, 0UL));
    }

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) --------

    private static void OrphanVessel(
        SimulationModeController vessels, Vessel vessel, CelestialBody newParent, string cause)
    {
        MethodInfo method = typeof(SimulationModeController)
            .GetMethod("OrphanVessel", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("OrphanVessel not found.");
        method.Invoke(vessels, [vessel, newParent, cause]);
    }

    private static void EnterLanded(Vessel vessel, in Vec3d bodyFixedPosition, double touchdownSpeed)
    {
        MethodInfo method = typeof(Vessel).GetMethod(
            "EnterLanded", BindingFlags.NonPublic | BindingFlags.Instance,
            null, [typeof(Vec3d).MakeByRefType(), typeof(double)], null)
            ?? throw new InvalidOperationException("EnterLanded(Vec3d, double) not found.");
        method.Invoke(vessel, [bodyFixedPosition, touchdownSpeed]);
    }

    private static void SetModeAuthority(Vessel vessel, bool engineManaged)
    {
        MethodInfo method = typeof(Vessel)
            .GetMethod("SetModeAuthority", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("SetModeAuthority not found.");
        method.Invoke(vessel, [engineManaged]);
    }

    private static void DetachChild(CelestialBody parent, CelestialBody child)
    {
        MethodInfo method = typeof(CelestialBody)
            .GetMethod("DetachChildInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("DetachChildInternal not found.");
        method.Invoke(parent, [child]);
    }

    private static void SetParent(CelestialBody body, CelestialBody? newParent)
    {
        MethodInfo method = typeof(CelestialBody)
            .GetMethod("SetParentInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("SetParentInternal not found.");
        method.Invoke(body, [newParent]);
    }

    /// <summary>The mode controller's pending transition-event handle for one
    /// vessel — same reflection target MuCascadeTests uses to observe
    /// cancel-then-reschedule by HANDLE identity.</summary>
    private static SimEventHandle? TransitionHandle(SimulationModeController vessels, Vessel vessel)
    {
        var map = (Dictionary<Vessel, SimEventHandle>)typeof(SimulationModeController)
            .GetField("_transitionEvents", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(vessels)!;
        return map.TryGetValue(vessel, out SimEventHandle? handle) ? handle : null;
    }

    // ---- absolute-state helper: the PUBLIC composition path (mirrors the
    // private SimulationModeController.AbsoluteState this task's
    // implementation reuses, and CelestialBody.AbsoluteState itself) -------

    private static OrbitalState Absolute(Vessel vessel, double t)
    {
        OrbitalState parent = vessel.Parent.AbsoluteState(t);
        OrbitalState local = vessel.ParentRelativeState(t);
        return new OrbitalState(
            parent.Position + local.Position, parent.Velocity + local.Velocity);
    }

    private static void AssertContinuous(in OrbitalState before, in OrbitalState after, string what)
    {
        AssertRelative(before.Position, after.Position, $"{what} position");
        AssertRelative(before.Velocity, after.Velocity, $"{what} velocity");
    }

    private static void AssertRelative(in Vec3d expected, in Vec3d actual, string what)
    {
        double scale = Math.Max(expected.Length, 1.0);
        double err = (actual - expected).Length / scale;
        Assert.True(err < 1e-9,
            $"{what}: relative error {err:E3} (expected {expected}, got {actual})");
    }

    // ---- vessel builders ---------------------------------------------------

    private static Vessel RegisterRailsVessel(
        World world, CelestialBody parent, string name, double semiMajorAxis)
    {
        var elements = new OrbitalElements(
            semiMajorAxis, 0.05, 0.1, 0.2, 0.3, 0.4,
            world.Clock.CurrentSeconds, parent.GravitationalParameter);
        var vessel = new Vessel(name, parent, elements);
        world.Vessels.Register(vessel);
        return vessel;
    }

    private static Vessel RegisterLandedVessel(
        World world, CelestialBody parent, string name,
        in Vec3d bodyFixedPosition, double touchdownSpeed)
    {
        // Any valid rails orbit works as the seed — EnterLanded overwrites
        // the mode immediately, exactly as an actual touchdown would.
        Vessel vessel = RegisterRailsVessel(world, parent, name, parent.Radius * 2.0);
        EnterLanded(vessel, bodyFixedPosition, touchdownSpeed);
        return vessel;
    }

    // ---- (1) LANDED continuity, including omega x r ------------------------

    [Fact]
    public void OrphanVessel_LandedOnRotatingMoon_AbsoluteStateContinuousIncludingOmegaCrossR()
    {
        World world = NewWorld();
        CelestialBody moon = world["Moon"];
        CelestialBody planet = world["Planet"];
        Vessel vessel = RegisterLandedVessel(
            world, moon, "Lander", new Vec3d(moon.Radius, 0.0, 0.0), touchdownSpeed: 12.3);

        double t = world.Clock.CurrentSeconds;
        OrbitalState before = Absolute(vessel, t);
        // Sanity: the ω×r contribution is genuinely present here (nonzero
        // surface speed under Moon's rotation) so this test cannot pass by
        // accident with a composition that silently drops velocity.
        Assert.True(before.Velocity.Length > 1.0,
            $"expected a nonzero surface velocity from Moon's rotation, got {before.Velocity}");

        OrphanVessel(world.Vessels, vessel, planet, "moon-destroyed");

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.Same(planet, vessel.Parent);
        OrbitalState after = Absolute(vessel, t);
        AssertContinuous(before, after, "LANDED orphan");
    }

    // ---- (2) RAILS continuity ----------------------------------------------

    [Fact]
    public void OrphanVessel_RailsVesselAroundMoon_AbsoluteStateContinuous()
    {
        World world = NewWorld();
        CelestialBody moon = world["Moon"];
        CelestialBody planet = world["Planet"];
        Vessel vessel = RegisterRailsVessel(world, moon, "Prober", 4.0e5);

        double t = world.Clock.CurrentSeconds;
        OrbitalState before = Absolute(vessel, t);

        OrphanVessel(world.Vessels, vessel, planet, "moon-destroyed");

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.Same(planet, vessel.Parent);
        OrbitalState after = Absolute(vessel, t);
        AssertContinuous(before, after, "RAILS orphan");
    }

    // ---- (3) PHYSICS continuity ---------------------------------------------

    [Fact]
    public void OrphanVessel_PhysicsVesselAroundMoon_AbsoluteStateContinuous()
    {
        World world = NewWorld();
        CelestialBody moon = world["Moon"];
        CelestialBody planet = world["Planet"];
        Vessel vessel = RegisterRailsVessel(world, moon, "Prober", 4.0e5);
        world.Vessels.SwitchToPhysics(vessel);
        Assert.Equal(VesselMode.Physics, vessel.Mode);

        double t = world.Clock.CurrentSeconds;
        OrbitalState before = Absolute(vessel, t);

        OrphanVessel(world.Vessels, vessel, planet, "moon-destroyed");

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.Same(planet, vessel.Parent);
        OrbitalState after = Absolute(vessel, t);
        AssertContinuous(before, after, "PHYSICS orphan");
    }

    // ---- (4) mode / parent / authority / reschedule ------------------------

    [Fact]
    public void OrphanVessel_SetsPhysicsModeNewParentEngineAuthorityAndReschedulesTransition()
    {
        World world = NewWorld();
        CelestialBody moon = world["Moon"];
        CelestialBody planet = world["Planet"];
        // Periapsis 1.8e5 m sits under Moon's PhysicsEntryRadius (radius
        // 2.0e5 m + 2% physics altitude = 2.04e5 m), apoapsis 1.02e6 m stays
        // inside Moon's SOI (1.2559e6 m) — the same shape MuCascadeTests'
        // moonProber uses, so registration is GUARANTEED a scheduled
        // forced-entry transition rather than "no predicted transition
        // within the horizon."
        var elements = new OrbitalElements(
            6.0e5, 0.7, 0.1, 0.2, 0.3, Math.PI, world.Clock.CurrentSeconds,
            moon.GravitationalParameter);
        var vessel = new Vessel("Prober", moon, elements);
        world.Vessels.Register(vessel);

        // Force authority OFF first so "forced back to engine-managed" is an
        // observable transition, not a default that was already true.
        SetModeAuthority(vessel, false);
        Assert.False(vessel.ModeIsEngineManaged);

        SimEventHandle? before = TransitionHandle(world.Vessels, vessel);
        Assert.NotNull(before);
        Assert.False(before!.Cancelled);

        OrphanVessel(world.Vessels, vessel, planet, "moon-destroyed");

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.Same(planet, vessel.Parent);
        Assert.True(vessel.ModeIsEngineManaged);
        Assert.True(before.Cancelled, "the pre-orphan rails transition prediction was not cancelled");
        // Now PHYSICS: RescheduleTransition cancels but schedules nothing new.
        Assert.Null(TransitionHandle(world.Vessels, vessel));
    }

    // ---- (5) TouchdownSpeed preserved; peaks zeroed by the entry path ------

    [Fact]
    public void OrphanVessel_PreservesTouchdownSpeedThroughEntryPath()
    {
        World world = NewWorld();
        CelestialBody moon = world["Moon"];
        CelestialBody planet = world["Planet"];
        Vessel vessel = RegisterLandedVessel(
            world, moon, "Lander", new Vec3d(moon.Radius, 0.0, 0.0), touchdownSpeed: 12.3);
        Assert.Equal(12.3, vessel.TouchdownSpeed);

        OrphanVessel(world.Vessels, vessel, planet, "moon-destroyed");

        // EnterPhysics's own semantics (Vessel.cs): TouchdownSpeed is not one
        // of its fields, so the chosen entry path (EnterPhysics +
        // ReparentPhysics) cannot touch it — preserved for post-mortem
        // reporting exactly as an ordinary SwitchToPhysics touchdown-to-
        // takeoff-and-back sequence would leave it.
        Assert.Equal(12.3, vessel.TouchdownSpeed);
        // EnterPhysics DOES zero the atmospheric peaks (a fresh physics
        // entry, same as SwitchToPhysics) — asserted here so the "not reset"
        // claim above is scoped to what it actually means.
        Assert.Equal(0.0, vessel.PeakDynamicPressure);
        Assert.Equal(0.0, vessel.PeakHeatFluxProxy);
    }

    // ---- (6) fix round 1: attitude genuinely captured BEFORE mutation -----

    /// <summary>
    /// Fix-round finding: the doc comment on <see cref="SimulationModeController.OrphanVessel"/>
    /// claims attitude is captured via <see cref="Vessel.ParentRelativeAttitude"/>
    /// BEFORE <see cref="Vessel.EnterPhysics(in OrbitalState, in AttitudeState)"/>/
    /// <see cref="Vessel.ReparentPhysics"/> mutate <see cref="Vessel.Mode"/> and
    /// <see cref="Vessel.Parent"/> — correct, but every other fixture in this
    /// file has <see cref="Vessel.Inertia"/> == null, which makes
    /// <see cref="Vessel.ParentRelativeAttitude"/> short-circuit to
    /// <see cref="AttitudeState.Identity"/> regardless of Mode/Parent
    /// (Vessel.cs:364-371) — so reordering the capture to AFTER the mutation
    /// would have passed every test above unnoticed. This test gives the
    /// vessel a real (non-null, non-degenerate) inertia tensor and a
    /// non-identity body-fixed pose on the rotating Moon, so the co-rotating
    /// attitude captured pre-orphan is genuinely non-identity with a genuinely
    /// nonzero angular velocity — a reordered capture (reading the vessel's
    /// never-touched default <see cref="Vessel.Orientation"/>/
    /// <see cref="Vessel.AngularVelocityBody"/> fields once Mode has already
    /// flipped away from Landed) would diverge from it and this test would
    /// catch that divergence where the other six cannot.
    /// </summary>
    [Fact]
    public void OrphanVessel_LandedWithInertiaOnRotatingMoon_CapturesAttitudeBeforeModeAndParentChange()
    {
        World world = NewWorld();
        CelestialBody moon = world["Moon"];
        CelestialBody planet = world["Planet"];
        Vessel vessel = RegisterLandedVessel(
            world, moon, "Lander", new Vec3d(moon.Radius, 0.0, 0.0), touchdownSpeed: 12.3);

        // Real rotational inertia — the public chokepoint (mirrors
        // AttitudeEvidence's pattern), not the raw internal mutator: this is
        // exactly the path any real caller uses to give a vessel attitude.
        world.Vessels.SetMassProperties(vessel, new MassProperties(
            1000.0, Vec3d.Zero, InertiaTensor.FromPrincipalMoments(1000.0, 2000.0, 3000.0)));
        // A non-identity body-fixed pose, via the public LANDED-aware
        // SetAttitude path (SimulationModeController.cs ~1200), so the
        // co-rotating orientation isn't ALSO accidentally identity at this
        // particular tick even before Moon's own spin is folded in.
        world.Vessels.SetAttitude(vessel, QuatD.FromAxisAngle(Vec3d.UnitZ, 0.9), Vec3d.Zero);

        double t = world.Clock.CurrentSeconds;
        AttitudeState expected = vessel.ParentRelativeAttitude(t);
        // Sanity: genuinely non-identity/non-zero, so this test cannot pass
        // by accident on a broken (or reordered) capture.
        Assert.NotEqual(QuatD.Identity, expected.Orientation);
        Assert.True(expected.AngularVelocityBody.Length > 0.0,
            $"expected a nonzero co-rotating angular velocity, got {expected.AngularVelocityBody}");

        OrphanVessel(world.Vessels, vessel, planet, "moon-destroyed");

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.Same(planet, vessel.Parent);
        // Straight field writes inside EnterPhysics (Vessel.cs:427-439) — the
        // tightest assert that holds is bit-equality against the pre-orphan
        // capture. Angular velocity first: it is the robust, non-coincidental
        // half of this pin (a reordered/AttitudeState-Identity-defaulting
        // capture leaves AngularVelocityBody at its never-touched Vec3d.Zero,
        // unambiguously wrong, whereas Orientation alone can coincidentally
        // land close to correct here — LANDED's SetAttitude stores the raw
        // pose as `rotation.OrientationAt(t).Conjugate() * pose`, so composing
        // back through `rotation.OrientationAt(t) *` that value very nearly
        // cancels to the original pose even along a wrong path — so ordering
        // this assert first keeps the failure signal on the genuinely robust
        // half of the pin).
        Assert.Equal(expected.AngularVelocityBody, vessel.AngularVelocityBody);
        Assert.Equal(expected.Orientation, vessel.Orientation);
    }

    // ---- (7) self-review: old parent detached from the tree mid-commit ----

    /// <summary>
    /// The REALISTIC removal shape: <see cref="CelestialBody.DetachChildInternal"/>
    /// is the documented list-side-only removal primitive (its own doc
    /// comment: "does NOT touch child's own Parent... where the removed
    /// object is discarded rather than reparented") — so a body removed from
    /// the system this way is unreachable via <see cref="CelestialBody.Children"/>
    /// traversal from the root (and, in the real flow, absent from
    /// <see cref="StarSystem.Bodies"/> too) while its OWN
    /// <see cref="CelestialBody.Parent"/> chain stays fully intact. This is
    /// exactly what the design record calls "the old parent object still
    /// exists as an object during commit even if removed from the system" —
    /// pinning that <see cref="SimulationModeController.OrphanVessel"/>
    /// composes correctly through it, using the OBJECT graph rather than any
    /// registry lookup.
    /// </summary>
    [Fact]
    public void OrphanVessel_OldParentDetachedFromParentsChildrenList_StillComposesCorrectly()
    {
        World world = NewWorld();
        CelestialBody moon = world["Moon"];
        CelestialBody planet = world["Planet"];
        Vessel vessel = RegisterLandedVessel(
            world, moon, "Lander", new Vec3d(moon.Radius, 0.0, 0.0), touchdownSpeed: 12.3);

        double t = world.Clock.CurrentSeconds;
        OrbitalState before = Absolute(vessel, t);

        // Simulate "removed from the system": strip Moon from Planet's
        // Children list. Moon.Parent itself is untouched (DetachChildInternal
        // never touches it) — the real removal shape.
        DetachChild(planet, moon);
        Assert.DoesNotContain(moon, planet.Children);

        OrphanVessel(world.Vessels, vessel, planet, "moon-destroyed");

        OrbitalState after = Absolute(vessel, t);
        AssertContinuous(before, after, "orphan after DetachChildInternal");
    }

    /// <summary>
    /// The STRICTER, adversarial variant of the test above:
    /// <see cref="CelestialBody.SetParentInternal"/>(null) severs BOTH
    /// directions — it also nulls the removed body's own
    /// <see cref="CelestialBody.Parent"/> ("a body becoming rootless," per
    /// that method's own doc comment). Composing an absolute position by
    /// walking <c>oldParent.Parent</c> is, BY CONSTRUCTION, unable to recover
    /// what Moon's absolute position used to be once its own upward pointer
    /// is gone (<see cref="CelestialBody.AbsoluteState"/> treats a null
    /// <see cref="CelestialBody.Parent"/> as the root and returns zero) — so
    /// this is pinned as a DOCUMENTED boundary, not silently assumed to work:
    /// <see cref="SimulationModeController.OrphanVessel"/> must be called
    /// (or the needed state captured) before a removed body's own Parent
    /// pointer is severed this way. The real removal primitive
    /// (<see cref="CelestialBody.DetachChildInternal"/>, pinned above) never
    /// puts a caller in this situation.
    /// </summary>
    [Fact]
    public void OrphanVessel_OldParentFullySeveredViaSetParentInternal_BreaksCompositionAsDocumented()
    {
        World world = NewWorld();
        CelestialBody moon = world["Moon"];
        CelestialBody planet = world["Planet"];
        Vessel vessel = RegisterLandedVessel(
            world, moon, "Lander", new Vec3d(moon.Radius, 0.0, 0.0), touchdownSpeed: 12.3);

        double t = world.Clock.CurrentSeconds;
        OrbitalState before = Absolute(vessel, t);

        // The stricter detach: Moon becomes fully rootless, both directions.
        SetParent(moon, null);
        Assert.Null(moon.Parent);

        OrphanVessel(world.Vessels, vessel, planet, "moon-destroyed");

        OrbitalState after = Absolute(vessel, t);
        // Documented boundary: this does NOT match `before` — Moon's own
        // pre-severance absolute contribution is unrecoverable once its
        // upward pointer is null. Asserting the mismatch (rather than
        // omitting the case) keeps this a pinned, known limitation instead
        // of an unstated assumption.
        double positionError = (after.Position - before.Position).Length
            / Math.Max(before.Position.Length, 1.0);
        Assert.True(positionError > 1e-6,
            "expected SetParentInternal(null) severance to break continuity — if this now " +
            "passes, OrphanVessel's composition strategy changed and this pin (and its doc " +
            "comment) need to be revisited.");
    }

    // ---- (8) whole-branch review, finding G: the commit must resolve an
    // orphan's new parent with the SOI-MEMBERSHIP predicate, not a bare
    // surviving-ANCESTOR walk (design record §12 "find the new SOI parent";
    // OrphanVessel's own doc comment: "the same predicate UpdateSoiParent
    // uses internally") -------------------------------------------------------

    private static Vessel RegisterRailsVessel(
        CommitWorld world, CelestialBody parent, string name,
        double semiMajorAxis, double meanAnomalyAtEpoch)
    {
        var elements = new OrbitalElements(
            semiMajorAxis, 0.0, 0.0, 0.0, 0.0, meanAnomalyAtEpoch,
            world.Clock.CurrentSeconds, parent.GravitationalParameter);
        var vessel = new Vessel(name, parent, elements);
        world.Vessels.Register(vessel);
        return vessel;
    }

    private static OrbitalState AbsoluteVia(CelestialBody parent, Vessel vessel, double t)
    {
        OrbitalState parentState = parent.AbsoluteState(t);
        OrbitalState local = vessel.ParentRelativeState(t);
        return new OrbitalState(
            parentState.Position + local.Position, parentState.Velocity + local.Velocity);
    }

    /// <summary>
    /// The defect: a vessel whose parent is removed but which sits INSIDE a
    /// surviving SIBLING's sphere of influence must be handed to that sibling,
    /// not to the nearest surviving ANCESTOR. Handing it to the grandparent
    /// fires <see cref="BodyStateController.VesselOrphaned"/> with state
    /// relative to the wrong SOI owner and leaves the (now PHYSICS) vessel
    /// integrating under the wrong μ until the end-of-chunk
    /// <see cref="SimulationModeController.UpdateSoiParent"/> safety net
    /// notices.
    /// </summary>
    [Fact]
    public void Commit_OrphanInsideSurvivingSiblingsSoi_HandsVesselToTheSiblingNotTheGrandparent()
    {
        CommitWorld world = NewCommitWorld(TwoMoonSystemJson);
        CelestialBody moonM = world["MoonM"], moonN = world["MoonN"], planet = world["Planet"];
        double t = world.Clock.CurrentSeconds;

        // LANDED on MoonM's +x face, which is where the fixture puts a vessel
        // inside MoonN's sphere. Registered rails first, exactly as
        // RegisterLandedVessel does, then EnterLanded.
        Vessel lander = RegisterRailsVessel(
            world, moonM, "Lander", moonM.Radius * 2.0, meanAnomalyAtEpoch: 0.0);
        EnterLanded(lander, new Vec3d(moonM.Radius, 0.0, 0.0), touchdownSpeed: 3.5);
        Assert.Equal(VesselMode.Landed, lander.Mode);

        // The fixture's whole point, asserted rather than assumed: the vessel
        // IS inside MoonN's sphere, and MoonM's own centre is NOT.
        OrbitalState before = AbsoluteVia(moonM, lander, t);
        double vesselToN = (before.Position - moonN.AbsolutePosition(t)).Length;
        double moonMToN = (moonM.AbsolutePosition(t) - moonN.AbsolutePosition(t)).Length;
        Assert.True(vesselToN < moonN.SoiRadius,
            $"fixture: vessel is {vesselToN:E6} m from MoonN, outside its SOI {moonN.SoiRadius:E6} m");
        Assert.True(moonMToN > moonN.SoiRadius,
            $"fixture: MoonM is {moonMToN:E6} m from MoonN, inside its SOI {moonN.SoiRadius:E6} m");
        // …and pin (k)'s ω×r term is genuinely present.
        Assert.True(before.Velocity.Length > 0.0);

        var orphaned = new List<VesselOrphanedEventArgs>();
        world.Bodies.VesselOrphaned += orphaned.Add;

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(moonM);
        world.Bodies.Commit(txn);

        Assert.Equal(VesselMode.Physics, lander.Mode);
        Assert.Same(moonN, lander.Parent);
        Assert.NotSame(planet, lander.Parent);

        // Absolute state (including ω×r) conserved through the handoff, now
        // measured in MoonN's frame.
        OrbitalState after = AbsoluteVia(moonN, lander, t);
        AssertContinuous(before, after, "sibling orphan");

        // …and the event reports the sibling's frame, not the grandparent's.
        VesselOrphanedEventArgs args = Assert.Single(orphaned);
        Assert.Same(lander, args.Vessel);
        Assert.Equal("MoonM", args.FormerParentName);
        OrbitalState relativeToN = lander.ParentRelativeState(t);
        Assert.Equal(relativeToN.Position, args.NewParentRelativeState.Position);
        Assert.Equal(relativeToN.Velocity, args.NewParentRelativeState.Velocity);
    }

    /// <summary>
    /// The other half of the same predicate, pinned so the fix above cannot
    /// quietly reroute the ordinary case: a vessel that no surviving sibling
    /// covers still goes to the grandparent, exactly as the ancestor walk did.
    /// </summary>
    [Fact]
    public void Commit_OrphanCoveredByNoSurvivingSibling_StillGoesToTheGrandparent()
    {
        CommitWorld world = NewCommitWorld(TwoMoonSystemJson);
        CelestialBody moonM = world["MoonM"], moonN = world["MoonN"], planet = world["Planet"];
        double t = world.Clock.CurrentSeconds;

        // Mean anomaly π on a circular orbit puts the vessel on MoonM's ANTI-N
        // face, 1.2e6 m out: 1.08e7 m from MoonN, outside its 9.51e6 m sphere,
        // while still inside MoonM's own 1.266e6 m sphere.
        Vessel prober = RegisterRailsVessel(
            world, moonM, "Prober", 1.2e6, meanAnomalyAtEpoch: Math.PI);

        OrbitalState before = AbsoluteVia(moonM, prober, t);
        double vesselToN = (before.Position - moonN.AbsolutePosition(t)).Length;
        Assert.True(vesselToN > moonN.SoiRadius,
            $"fixture: vessel is {vesselToN:E6} m from MoonN, inside its SOI {moonN.SoiRadius:E6} m");
        Assert.True(prober.Orbit.ApoapsisRadius < moonM.SoiRadius);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(moonM);
        world.Bodies.Commit(txn);

        Assert.Equal(VesselMode.Physics, prober.Mode);
        Assert.Same(planet, prober.Parent);
        OrbitalState after = AbsoluteVia(planet, prober, t);
        AssertContinuous(before, after, "grandparent orphan");
    }
}
