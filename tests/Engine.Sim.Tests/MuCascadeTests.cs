using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 13a Task 6 (design record §5.2/§8.2, addendum §3.6, decision
/// A10): <c>BodyStateController.SetMass</c> — the μ cascade. State vectors are
/// the invariant and elements are derived, so the pins here are continuity of
/// the ABSOLUTE state at the mutation tick (acceptance (c), 1e-12 relative),
/// bit-equality of every recomputed SOI radius against
/// <c>CelestialBody.LaplaceSoiRadius</c> (acceptance (d)), and total atomicity
/// on every refusal path (13b pin (g), applied early). Internals are reached
/// by reflection — no InternalsVisibleTo, house style, same as
/// <see cref="SystemValidationTests"/> and
/// <see cref="CelestialBodyMutabilityTests"/>.</summary>
public class MuCascadeTests
{
    // Root ← P ← {MoonA, MoonB}. Numbers chosen so every body is comfortably
    // inside its parent's sphere and the validator reports neither errors nor
    // warnings:
    //   P.SOI      = 1.0e10·(1e16/1e20)^0.4 = 2.51188…e8 m
    //   MoonA apo  = 5.25e7 m, own SOI 1.2559e6 m
    //   MoonB apo  = 1.10e8 m, own SOI 1.9034e6 m
    private const string CascadeSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.0e16, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0.2, "raan": 0.3, "argPe": 0.4,
                         "meanAnomalyAtEpoch": 0.5, "epoch": 0 },
              "children": [
                { "name": "MoonA", "mu": 1.0e12, "radius": 2.0e5,
                  "orbit": { "a": 5.0e7, "e": 0.05, "i": 0.1, "raan": 0.2, "argPe": 0.3,
                             "meanAnomalyAtEpoch": 0.4, "epoch": 0 } },
                { "name": "MoonB", "mu": 5.0e11, "radius": 1.0e5,
                  "orbit": { "a": 1.0e8, "e": 0.1, "i": 0.05, "raan": 1.0, "argPe": 2.0,
                             "meanAnomalyAtEpoch": 0.0, "epoch": 0 } }
              ] } ] }
        """;

    // Root ← P ← Moon ← Submoon: three levels below the root, so a SetMass on
    // P moves Moon's sphere while Submoon's elements stay exactly as they are.
    //   Moon.SOI    = 1.0e8·(1e14/1e16)^0.4 = 1.5849e7 m
    //   Submoon apo = 1.4e7 m, own SOI 3.517e5 m  (1.435e7 m total, inside)
    private const string DeepSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "P", "mu": 1.0e16, "radius": 1.0e6,
            "orbit": { "a": 1.0e10, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                       "meanAnomalyAtEpoch": 0, "epoch": 0 },
            "children": [
              { "name": "Moon", "mu": 1.0e14, "radius": 3.0e5,
                "orbit": { "a": 1.0e8, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 },
                "children": [
                  { "name": "Submoon", "mu": 1.0e10, "radius": 5.0e4,
                    "orbit": { "a": 1.4e7, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                               "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] } ] } ] }
        """;

    private sealed record World(
        StarSystem System, SimClock Clock, SimulationModeController Vessels,
        BodyStateController Bodies)
    {
        public CelestialBody this[string name] => System[name];
    }

    private static World NewWorld(string json = CascadeSystemJson)
    {
        StarSystem system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        return new World(system, clock, vessels,
            new BodyStateController(system, clock, vessels, 0UL));
    }

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) -------

    private static double LaplaceSoiRadius(double a, double mu, double parentMu) =>
        (double)typeof(CelestialBody)
            .GetMethod("LaplaceSoiRadius", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [a, mu, parentMu])!;

    /// <summary>The mode controller's pending transition-event handle for one
    /// vessel (the private <c>_transitionEvents</c> map) — the only way to
    /// observe cancel-then-reschedule by HANDLE identity rather than by a
    /// pending count that a coincidental re-schedule would keep equal.</summary>
    private static SimEventHandle? TransitionHandle(SimulationModeController vessels, Vessel vessel)
    {
        var map = (Dictionary<Vessel, SimEventHandle>)typeof(SimulationModeController)
            .GetField("_transitionEvents", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(vessels)!;
        return map.TryGetValue(vessel, out SimEventHandle? handle) ? handle : null;
    }

    // ---- assertion helpers ----------------------------------------------

    private static void AssertBitEqual(double expected, double actual, string what) =>
        Assert.True(
            BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual),
            $"{what}: expected {expected:R} (bits {BitConverter.DoubleToInt64Bits(expected)}), " +
            $"got {actual:R} (bits {BitConverter.DoubleToInt64Bits(actual)})");

    private static void AssertBitEqual(in Vec3d expected, in Vec3d actual, string what)
    {
        AssertBitEqual(expected.X, actual.X, $"{what}.X");
        AssertBitEqual(expected.Y, actual.Y, $"{what}.Y");
        AssertBitEqual(expected.Z, actual.Z, $"{what}.Z");
    }

    private static void AssertBitEqual(
        in OrbitalElements expected, in OrbitalElements actual, string what)
    {
        AssertBitEqual(expected.SemiMajorAxis, actual.SemiMajorAxis, $"{what}.a");
        AssertBitEqual(expected.Eccentricity, actual.Eccentricity, $"{what}.e");
        AssertBitEqual(expected.Inclination, actual.Inclination, $"{what}.i");
        AssertBitEqual(expected.LongitudeOfAscendingNode, actual.LongitudeOfAscendingNode,
            $"{what}.raan");
        AssertBitEqual(expected.ArgumentOfPeriapsis, actual.ArgumentOfPeriapsis, $"{what}.argPe");
        AssertBitEqual(expected.MeanAnomalyAtEpoch, actual.MeanAnomalyAtEpoch, $"{what}.M0");
        AssertBitEqual(expected.EpochSeconds, actual.EpochSeconds, $"{what}.epoch");
        AssertBitEqual(expected.GravitationalParameter, actual.GravitationalParameter, $"{what}.mu");
    }

    /// <summary>Acceptance (c): the absolute state at the mutation tick is
    /// physically continuous through the cascade — the elements changed, the
    /// world did not.</summary>
    private static void AssertContinuous(
        in OrbitalState before, in OrbitalState after, string what)
    {
        double positionError = (after.Position - before.Position).Length;
        double velocityError = (after.Velocity - before.Velocity).Length;
        Assert.True(positionError <= 1e-12 * before.Position.Length,
            $"{what}: absolute position moved {positionError} m " +
            $"({positionError / before.Position.Length:E3} relative), pin is 1e-12");
        Assert.True(velocityError <= 1e-12 * before.Velocity.Length,
            $"{what}: absolute velocity moved {velocityError} m/s " +
            $"({velocityError / before.Velocity.Length:E3} relative), pin is 1e-12");
    }

    private static OrbitalState AbsoluteState(Vessel vessel, double t)
    {
        OrbitalState parent = vessel.Parent.AbsoluteState(t);
        OrbitalState local = vessel.ParentRelativeState(t);
        return new OrbitalState(parent.Position + local.Position, parent.Velocity + local.Velocity);
    }

    /// <summary>A registered RAILS vessel on a circular orbit of radius
    /// <paramref name="radius"/> around <paramref name="parent"/>.</summary>
    private static Vessel Orbiter(
        World world, CelestialBody parent, string name, double radius, double eccentricity = 0.0)
    {
        var elements = new OrbitalElements(
            radius / (1.0 - eccentricity), eccentricity, 0.4, 0.5, 0.6, 0.0,
            world.Clock.CurrentSeconds, parent.GravitationalParameter);
        var vessel = new Vessel(name, parent, elements);
        world.Vessels.Register(vessel);
        return vessel;
    }

    // ---- acceptance (c): re-derivation is state-vector continuous ---------

    [Fact]
    public void SetMass_RederivesChildElements_AbsoluteStateContinuous()
    {
        World world = NewWorld();
        CelestialBody p = world["P"], moonA = world["MoonA"], moonB = world["MoonB"];
        world.Clock.Advance(12_345);                     // an arbitrary, non-epoch tick
        double t = world.Clock.CurrentSeconds;
        Vessel vessel = Orbiter(world, p, "Orbiter", 2.0e8);

        OrbitalState beforeA = moonA.AbsoluteState(t);
        OrbitalState beforeB = moonB.AbsoluteState(t);
        OrbitalState beforeVessel = AbsoluteState(vessel, t);
        OrbitalState beforeP = p.AbsoluteState(t);

        const double newMu = 1.05e16;
        world.Bodies.SetMass(p, newMu);

        AssertContinuous(beforeA, moonA.AbsoluteState(t), "MoonA");
        AssertContinuous(beforeB, moonB.AbsoluteState(t), "MoonB");
        AssertContinuous(beforeVessel, AbsoluteState(vessel, t), "Orbiter");
        // P itself orbits under the ROOT's mu, which did not change: its own
        // elements are untouched, so its absolute state is bit-identical.
        AssertBitEqual(beforeP.Position, p.AbsoluteState(t).Position, "P absolute position");
        AssertBitEqual(beforeP.Velocity, p.AbsoluteState(t).Velocity, "P absolute velocity");

        // Elements now carry the new mu EXACTLY — the constructor's
        // "orbit mu must equal parent mu" rule holds bit-for-bit after the
        // cascade, which is what makes the hierarchy re-loadable.
        AssertBitEqual(newMu, p.GravitationalParameter, "P mu");
        AssertBitEqual(newMu, moonA.Orbit!.Value.GravitationalParameter, "MoonA orbit mu");
        AssertBitEqual(newMu, moonB.Orbit!.Value.GravitationalParameter, "MoonB orbit mu");
        AssertBitEqual(newMu, vessel.Orbit.GravitationalParameter, "Orbiter orbit mu");
        Assert.Equal(VesselMode.Rails, vessel.Mode);
        Assert.Equal(1, world.Bodies.Generation);
    }

    [Fact]
    public void SetMass_CapturesEveryStateAtOneTick()
    {
        // The captured epoch IS the mutation tick for every re-derived
        // element set — one clock read, not one per subject (addendum §3.6
        // step 1: "at the current tick").
        World world = NewWorld();
        CelestialBody p = world["P"];
        world.Clock.Advance(7_919);
        double t = world.Clock.CurrentSeconds;
        Vessel vessel = Orbiter(world, p, "Orbiter", 2.0e8);

        world.Bodies.SetMass(p, 1.05e16);

        AssertBitEqual(t, world["MoonA"].Orbit!.Value.EpochSeconds, "MoonA epoch");
        AssertBitEqual(t, world["MoonB"].Orbit!.Value.EpochSeconds, "MoonB epoch");
        AssertBitEqual(t, vessel.Orbit.EpochSeconds, "Orbiter epoch");
    }

    // ---- acceptance (d): SOI radii are Laplace, bit-for-bit ---------------

    [Fact]
    public void SetMass_SoiRadius_BitEqualsLaplace()
    {
        World world = NewWorld();
        CelestialBody root = world["Root"], p = world["P"];
        CelestialBody moonA = world["MoonA"], moonB = world["MoonB"];
        world.Clock.Advance(1_000);

        const double newMu = 1.05e16;
        world.Bodies.SetMass(p, newMu);

        AssertBitEqual(
            LaplaceSoiRadius(p.Orbit!.Value.SemiMajorAxis, newMu, root.GravitationalParameter),
            p.SoiRadius, "P SOI");
        AssertBitEqual(
            LaplaceSoiRadius(moonA.Orbit!.Value.SemiMajorAxis,
                moonA.GravitationalParameter, newMu),
            moonA.SoiRadius, "MoonA SOI");
        AssertBitEqual(
            LaplaceSoiRadius(moonB.Orbit!.Value.SemiMajorAxis,
                moonB.GravitationalParameter, newMu),
            moonB.SoiRadius, "MoonB SOI");
    }

    [Fact]
    public void SetMass_RootBody_KeepsInfiniteSoi_AndCascadesOneLevel()
    {
        // The root has no parent, so its own SOI stays +∞ (no Laplace radius
        // exists for it) while its children re-derive normally. The moons are
        // GRANDchildren: P's mu did not change, so their elements must be
        // bit-identical — the cascade is exactly one level deep (§3.6:
        // "every direct child of B").
        World world = NewWorld();
        CelestialBody root = world["Root"], p = world["P"], moonA = world["MoonA"];
        world.Clock.Advance(500);
        double t = world.Clock.CurrentSeconds;
        OrbitalElements moonBefore = moonA.Orbit!.Value;
        double moonSoiBefore = moonA.SoiRadius;
        OrbitalState pBefore = p.AbsoluteState(t);

        const double newRootMu = 1.02e20;
        world.Bodies.SetMass(root, newRootMu);

        Assert.Equal(double.PositiveInfinity, root.SoiRadius);
        AssertBitEqual(newRootMu, p.Orbit!.Value.GravitationalParameter, "P orbit mu");
        AssertContinuous(pBefore, p.AbsoluteState(t), "P");
        AssertBitEqual(
            LaplaceSoiRadius(p.Orbit.Value.SemiMajorAxis, p.GravitationalParameter, newRootMu),
            p.SoiRadius, "P SOI");
        AssertBitEqual(moonBefore, moonA.Orbit!.Value, "MoonA elements (grandchild)");
        AssertBitEqual(moonSoiBefore, moonA.SoiRadius, "MoonA SOI (grandchild)");
    }

    // ---- acceptance (c): the ENVELOPE, honestly (wf_0b509b36-4f3) ---------

    // Root ← P ← Moon, with P's surface at 1.0e4 m so a mu large enough to
    // collapse Moon onto a near-parabolic ellipse still clears check 8's
    // periapsis rule. Moon starts genuinely eccentric and is sampled at a
    // non-apsidal tick on purpose: an exactly circular child re-derives onto
    // an APSIS, where recovering the mean anomaly goes through arccos(±1) and
    // loses half the mantissa — a separate regime, documented in PRECISION
    // §44, that would swamp the eccentricity law this fixture is measuring.
    private const string EccentricEnvelopeSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "P", "mu": 1.0e16, "radius": 1.0e4,
            "orbit": { "a": 2.0e10, "e": 0.05, "i": 0.1, "raan": 0.2, "argPe": 0.3,
                       "meanAnomalyAtEpoch": 0.4, "epoch": 0 },
            "children": [
              { "name": "Moon", "mu": 1.0e12, "radius": 1.0e3,
                "orbit": { "a": 2.0e8, "e": 0.3, "i": 0.2, "raan": 0.4, "argPe": 0.6,
                           "meanAnomalyAtEpoch": 0.8, "epoch": 0 } } ] } ] }
        """;

    /// <summary>The μ that re-derives <paramref name="state"/> onto exactly
    /// <paramref name="eccentricity"/>. From the vis-viva/angular-momentum
    /// pair with x = 1/μ: <c>h²v²x² − (2h²/r)x + (1 − e²) = 0</c>. The smaller
    /// root is the LARGER μ — the orbit-collapsing branch, which keeps the
    /// child inside its parent's sphere instead of flinging it out.</summary>
    private static double MuForRederivedEccentricity(
        in OrbitalState state, double eccentricity)
    {
        double r = state.Position.Length, v = state.Velocity.Length;
        double h = Vec3d.Cross(state.Position, state.Velocity).Length;
        double a = h * h * v * v;
        double b = -2.0 * h * h / r;
        double c = 1.0 - eccentricity * eccentricity;
        double discriminant = b * b - 4.0 * a * c;
        Assert.True(discriminant > 0.0, "no mu reaches that eccentricity from this state");
        return 2.0 * a / (-b - Math.Sqrt(discriminant));
    }

    /// <summary>Re-derives Moon onto exactly <paramref name="eccentricity"/>
    /// and returns the PARENT-RELATIVE continuity errors — the frame the
    /// re-derivation actually happens in, and therefore the strictest reading.
    /// The absolute-state form §44 quotes divides the SAME error by a larger
    /// norm (the parent's own orbital radius), so it is both smaller and
    /// fixture-dependent, which is exactly why the envelope is stated
    /// here.</summary>
    private static (double Position, double Velocity) ContinuityAt(double eccentricity)
    {
        World world = NewWorld(EccentricEnvelopeSystemJson);
        CelestialBody p = world["P"], moon = world["Moon"];
        world.Clock.Advance(9_973);
        double t = world.Clock.CurrentSeconds;
        OrbitalState before = moon.ParentRelativeState(t);
        // Not at an apsis: an apsidal state re-derives through arccos(±1) and
        // loses half the mantissa, a separate regime that would swamp this one.
        Assert.NotEqual(0.0, Vec3d.Dot(before.Position, before.Velocity));

        world.Bodies.SetMass(p, MuForRederivedEccentricity(before, eccentricity));
        Assert.Equal(eccentricity, moon.Orbit!.Value.Eccentricity, 1e-9);

        OrbitalState after = moon.ParentRelativeState(t);
        return ((after.Position - before.Position).Length / before.Position.Length,
                (after.Velocity - before.Velocity).Length / before.Velocity.Length);
    }

    [Fact]
    public void SetMass_ContinuityEnvelope_HoldsWithMargin_UpToModerateEccentricity()
    {
        // Acceptance (c)'s 1e-12 was documented as unconditional; measurement
        // says it is not, and this is the half where it genuinely holds.
        // Measured at e = 0.9: position 5.1e-16, velocity 2.9e-15 — the pins
        // below sit an order above those, so this fails on a real regression
        // rather than on a last-ulp wobble.
        (double position, double velocity) = ContinuityAt(0.9);
        Assert.True(position < 1.0e-14,
            $"position continuity at e = 0.9 was {position:E3} relative, pin is 1e-14");
        Assert.True(velocity < 3.0e-14,
            $"velocity continuity at e = 0.9 was {velocity:E3} relative, pin is 3e-14");
    }

    [Fact]
    public void SetMass_ContinuityEnvelope_DegradesAtNearParabolicRederivation()
    {
        // The other half, pinned as the FACT it is rather than left as a
        // documentation claim: past e ≈ 0.9 the velocity leg climbs steeply
        // (the state → elements → state round trip recovers the anomaly
        // through a division that goes singular as e → 1), while position
        // plateaus. Measured: velocity 8.7e-12 at e = 0.99 and 1.24e-10 at
        // e = 0.999, against position 9.3e-14 and 1.33e-13.
        //
        // Bracketed on BOTH sides on purpose. The lower bound is what makes
        // this a pin and not a tautology — it fails if someone "fixes" the
        // round trip without updating PRECISION §44's envelope, which is the
        // regression that would quietly re-open the documentation gap this
        // whole entry exists to close.
        (double position99, double velocity99) = ContinuityAt(0.99);
        Assert.InRange(velocity99, 1.0e-12, 1.0e-10);
        Assert.InRange(position99, 1.0e-15, 1.0e-12);

        (double position999, double velocity999) = ContinuityAt(0.999);
        Assert.InRange(velocity999, 1.0e-11, 1.0e-9);
        Assert.InRange(position999, 1.0e-15, 1.0e-12);

        // Velocity degrades with eccentricity; position does not follow it.
        Assert.True(velocity999 > velocity99 * 5.0,
            $"velocity error barely moved from e=0.99 ({velocity99:E3}) to e=0.999 " +
            $"({velocity999:E3}) — the documented law no longer describes the code");
        Assert.True(position999 < position99 * 5.0,
            $"position error tracked the velocity leg ({position99:E3} -> {position999:E3}) — " +
            "the documented 'position stays flat' half no longer holds");
    }

    [Fact]
    public void SetMass_CheckEightCapsHowFarTheEnvelopeCanBePushed()
    {
        // The saving grace, and the reason the envelope is a documentation
        // problem rather than a correctness one: pushing a real child body to
        // e ≳ 0.9999 requires collapsing its periapsis into its primary, which
        // check 8 (adversarial finding 1) now refuses outright. On this
        // fixture — P's surface at 1.0e4 m — the refusal arrives at e = 0.9999
        // with a periapsis of ≈8561 m.
        World world = NewWorld(EccentricEnvelopeSystemJson);
        CelestialBody p = world["P"], moon = world["Moon"];
        world.Clock.Advance(9_973);
        OrbitalState before = moon.ParentRelativeState(world.Clock.CurrentSeconds);
        var snapshot = Snapshot(world);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, MuForRederivedEccentricity(before, 0.9999)));
        Assert.Contains("periapsis", ex.Message);
        AssertUnchanged(world, snapshot, generation: 0);
    }

    // ---- refusal: atomicity (13b pin (g), applied early) ------------------

    /// <summary>Every mutable number the cascade could touch, for the
    /// bit-unchanged assertion after a refusal.</summary>
    private static (double Mu, double Soi, OrbitalElements? Orbit)[] Snapshot(World world)
    {
        var bodies = new List<(double, double, OrbitalElements?)>();
        foreach (CelestialBody body in world.System.Bodies)
            bodies.Add((body.GravitationalParameter, body.SoiRadius, body.Orbit));
        return [.. bodies];
    }

    private static void AssertUnchanged(
        World world, (double Mu, double Soi, OrbitalElements? Orbit)[] before, long generation)
    {
        int i = 0;
        foreach (CelestialBody body in world.System.Bodies)
        {
            AssertBitEqual(before[i].Mu, body.GravitationalParameter, $"{body.Name} mu");
            AssertBitEqual(before[i].Soi, body.SoiRadius, $"{body.Name} SOI");
            Assert.Equal(before[i].Orbit is null, body.Orbit is null);
            if (before[i].Orbit is { } expected)
                AssertBitEqual(expected, body.Orbit!.Value, $"{body.Name} elements");
            i++;
        }
        Assert.Equal(generation, world.Bodies.Generation);
    }

    [Fact]
    public void SetMass_RefusesMembershipChange_Atomically()
    {
        World world = NewWorld();
        CelestialBody p = world["P"];
        world.Clock.Advance(100);
        var before = Snapshot(world);

        // 0.7·mu shrinks P's sphere to 2.1779e8 m while loosening MoonB's
        // orbit to a = 2.1e8 m, e = 0.5714 — apoapsis 3.3e8 m, outside. That
        // is an SOI membership change: body reparenting is §8.3 / Phase 13b.
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, 0.7e16));
        Assert.Contains("MoonB", ex.Message);
        Assert.Contains("P", ex.Message);
        Assert.Contains($"{0.7e16:R}", ex.Message);   // the offending new mu, named
        Assert.Contains("sphere of influence", ex.Message);

        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void SetMass_RefusesVesselMembershipChange()
    {
        World world = NewWorld();
        CelestialBody p = world["P"];
        world.Clock.Advance(100);
        // Circular at 2.0e8 m, inside P's 2.51188e8 m sphere. At 0.9·mu the
        // sphere shrinks to 2.4082e8 m and the orbit opens to apoapsis
        // 2.50e8 m — the vessel would be stranded outside.
        Vessel vessel = Orbiter(world, p, "Edge", 2.0e8);
        OrbitalElements vesselBefore = vessel.Orbit;
        var before = Snapshot(world);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, 0.9e16));
        Assert.Contains("Edge", ex.Message);

        AssertUnchanged(world, before, generation: 0);
        AssertBitEqual(vesselBefore, vessel.Orbit, "Edge elements");
        Assert.Equal(VesselMode.Rails, vessel.Mode);
    }

    [Fact]
    public void SetMass_RefusesSilentCapture_OfVesselAroundParent()
    {
        // The other direction: a vessel orbiting P's PARENT, 3.0e8 m from P
        // and therefore outside P's 2.51188e8 m sphere today. Doubling P's mu
        // grows the sphere to 3.3145e8 m, which would swallow the vessel at
        // the next Advance (UpdateSoiParent reparents on the spot) — silent
        // capture, refused.
        World world = NewWorld();
        CelestialBody root = world["Root"], p = world["P"];
        world.Clock.Advance(100);
        double t = world.Clock.CurrentSeconds;

        OrbitalState pState = p.ParentRelativeState(t);
        Vec3d offset = Vec3d.Cross(pState.Position, pState.Velocity).Normalized() * 3.0e8;
        var elements = OrbitalMechanics.FromStateVectors(
            pState.Position + offset, pState.Velocity, root.GravitationalParameter, t);
        var cruiser = new Vessel("Cruiser", root, elements);
        world.Vessels.Register(cruiser);
        var before = Snapshot(world);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, 2.0e16));
        Assert.Contains("Cruiser", ex.Message);

        AssertUnchanged(world, before, generation: 0);
        AssertBitEqual(elements, cruiser.Orbit, "Cruiser elements");
    }

    [Fact]
    public void SetMass_RefusesPhysicsVesselMembershipChange()
    {
        World world = NewWorld();
        CelestialBody p = world["P"];
        world.Clock.Advance(100);
        Vessel vessel = Orbiter(world, p, "Integrated", 2.4e8);
        world.Vessels.SwitchToPhysics(vessel);
        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Vec3d positionBefore = vessel.PhysicsPosition;
        var before = Snapshot(world);

        // A PHYSICS vessel keeps its state vectors through a mu change (they
        // ARE the invariant, so no re-derivation touches it), but it still has
        // to stay inside the sphere: 0.8·mu pulls the boundary in to 2.2974e8 m,
        // inside the vessel's 2.4e8 m radius, so the vessel would be stranded.
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, 0.8e16));
        Assert.Contains("Integrated", ex.Message);

        AssertUnchanged(world, before, generation: 0);
        AssertBitEqual(positionBefore, vessel.PhysicsPosition, "Integrated position");
        Assert.Equal(VesselMode.Physics, vessel.Mode);
    }

    [Fact]
    public void SetMass_RefusesStrandingVesselAroundAChild()
    {
        // The cascade rewrites the DIRECT CHILDREN's spheres too, and their
        // occupants are in scope for the same membership rule (§3.6: "any
        // body's or any rails/physics vessel's SOI membership").
        World world = NewWorld();
        CelestialBody p = world["P"], moon = world["MoonA"];
        world.Clock.Advance(100);
        // Circular at 1.2e6 m, inside MoonA's 1.255943e6 m sphere today. At
        // 1.2·mu MoonA's own orbit tightens to a' = 4.2280e7 m AND the
        // (mu_moon / mu_P) ratio drops, so its sphere contracts to 9.8732e5 m
        // — the vessel is left in the shell MoonA vacated, and
        // UpdateSoiParent would hand it to P at the next Advance.
        Vessel vessel = Orbiter(world, moon, "Selenaut", 1.2e6);
        Assert.True(vessel.Orbit.ApoapsisRadius < moon.SoiRadius, "the vessel starts inside");
        OrbitalElements vesselBefore = vessel.Orbit;
        var before = Snapshot(world);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, 1.2e16));
        Assert.Contains("Selenaut", ex.Message);
        Assert.Contains("orbits 'MoonA'", ex.Message);
        Assert.Contains("RECOMPUTED sphere of influence", ex.Message);

        AssertUnchanged(world, before, generation: 0);
        AssertBitEqual(vesselBefore, vessel.Orbit, "Selenaut elements");
        Assert.Equal(VesselMode.Rails, vessel.Mode);
    }

    [Fact]
    public void SetMass_RefusesCaptureByAChildsGrownSphere()
    {
        // The inward capture case: lowering P's mu loosens MoonA's orbit AND
        // raises the (mu_moon / mu_P) ratio, so MoonA's sphere GROWS —
        // 1.255943e6 m → 1.491586e6 m at 0.9·mu. A vessel orbiting P that sits
        // 1.35e6 m from MoonA is outside the sphere today and inside the
        // recomputed one, so UpdateSoiParent would hand it to MoonA at the
        // next Advance without anyone asking.
        World world = NewWorld();
        CelestialBody p = world["P"], moon = world["MoonA"];
        world.Clock.Advance(100);
        double t = world.Clock.CurrentSeconds;

        OrbitalState moonState = moon.ParentRelativeState(t);
        Vec3d offset = Vec3d.Cross(moonState.Position, moonState.Velocity).Normalized() * 1.35e6;
        var elements = OrbitalMechanics.FromStateVectors(
            moonState.Position + offset, moonState.Velocity, p.GravitationalParameter, t);
        var vessel = new Vessel("Tagalong", p, elements);
        world.Vessels.Register(vessel);
        Assert.True(offset.Length > moon.SoiRadius, "the vessel starts outside the moon's sphere");
        var before = Snapshot(world);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, 0.9e16));
        Assert.Contains("Tagalong", ex.Message);
        Assert.Contains("'MoonA'", ex.Message);
        Assert.Contains("RECOMPUTED sphere of influence", ex.Message);

        AssertUnchanged(world, before, generation: 0);
        AssertBitEqual(elements, vessel.Orbit, "Tagalong elements");
        Assert.Same(p, vessel.Parent);
    }

    [Fact]
    public void SetMass_RefusesStrandingGrandchildBody()
    {
        // Worse than the vessel case: nothing EVER reparents a body, so a
        // grandchild left outside its parent's shrunken sphere is stranded
        // permanently — in exactly the state StarSystemValidator reports as
        // the child-outside-soi ERROR, which would refuse to load the save.
        World world = NewWorld(DeepSystemJson);
        CelestialBody p = world["P"], moon = world["Moon"], submoon = world["Submoon"];
        world.Clock.Advance(100);
        Assert.True(submoon.Orbit!.Value.ApoapsisRadius < moon.SoiRadius,
            "the grandchild starts inside");
        var before = Snapshot(world);

        // 1.5·mu: Moon's orbit tightens to a' = 7.5e7 m, e' = 1/3, and its
        // sphere contracts to 1.010706e7 m — inside Submoon's 1.4e7 m orbit.
        // Moon itself stays well inside P's grown 2.9542e8 m sphere, so the
        // direct-child check passes and this one is what fires.
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, 1.5e16));
        Assert.Contains("Submoon", ex.Message);
        Assert.Contains("orbits 'Moon'", ex.Message);
        Assert.Contains("never be reparented", ex.Message);

        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void SetMass_RefusesPhysicsAltitudeBeyondSoi_LikeTheConstructor()
    {
        // The constructor refuses a body whose physics-exit radius reaches its
        // own SOI — vessels could never return to rails (CelestialBody.cs
        // :104-108). A mu cascade can create exactly that state on a CHILD:
        // raising the parent's mu both tightens the child's orbit and shrinks
        // the (mu_child / mu_parent) ratio, so the child's sphere contracts
        // twice over.
        //   Rock today: SOI = 1.0e7·(1e12/1e16)^0.4 = 2.5119e5 m,
        //               exit radius = 1.0e5 + 1.1·0.02·1.0e5 = 1.0220e5 m — legal.
        //   At 4·mu:    a' = 5.714e6 m, SOI = 8.25e4 m — below the exit radius.
        const string json = """
            { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
              { "name": "P", "mu": 1.0e16, "radius": 1.0e6,
                "orbit": { "a": 1.0e10, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 },
                "children": [
                  { "name": "Rock", "mu": 1.0e12, "radius": 1.0e5,
                    "orbit": { "a": 1.0e7, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                               "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] } ] }
            """;
        World world = NewWorld(json);
        CelestialBody p = world["P"], rock = world["Rock"];
        Assert.True(rock.PhysicsExitRadius < rock.SoiRadius, "the body starts legal");
        var before = Snapshot(world);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, 4.0e16));
        Assert.Contains("Rock", ex.Message);
        Assert.Contains("rails", ex.Message);

        AssertUnchanged(world, before, generation: 0);
    }

    // Root ← P ← Moon, with P's surface (1.0e6 m) close enough under Moon's
    // 2.0e6 m circular orbit that a modest mu RAISE re-derives the moon onto
    // an ellipse whose periapsis dips under it. Adversarial find
    // wf_0b509b36-4f3, check 8's fixture:
    //   at 1.6·mu: a' = 1.454545…e6 m, e' = 0.375, periapsis 909090.909… m
    //   — below P's 1.0e6 m surface, which is the validator's
    //   periapsis-below-surface ERROR, i.e. an unloadable save.
    private const string ShallowMoonSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "P", "mu": 1.0e16, "radius": 1.0e6,
            "orbit": { "a": 1.0e10, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                       "meanAnomalyAtEpoch": 0, "epoch": 0 },
            "children": [
              { "name": "Moon", "mu": 1.0e12, "radius": 1.0e4,
                "orbit": { "a": 2.0e6, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] } ] }
        """;

    [Fact]
    public void SetMass_RefusesChildPeriapsisBelowParentSurface_Atomically()
    {
        // Check 8 (adversarial find wf_0b509b36-4f3). Without it the cascade
        // ACCEPTS this mu and leaves Moon on an orbit that grazes 909 km
        // inside P's 1000 km surface — a state StarSystemValidator reports as
        // the periapsis-below-surface ERROR, so SaveGame.Load refuses the
        // resulting file FOREVER: the save is written happily and can never be
        // read back.
        World world = NewWorld(ShallowMoonSystemJson);
        CelestialBody p = world["P"], moon = world["Moon"];
        world.Clock.Advance(100);
        Assert.True(moon.Orbit!.Value.PeriapsisRadius > p.Radius, "the moon starts legal");
        var before = Snapshot(world);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, 1.6e16));
        Assert.Contains("Moon", ex.Message);
        Assert.Contains("periapsis", ex.Message);
        Assert.Contains("909090.909", ex.Message);               // the offending periapsis
        Assert.Contains($"{1.0e6:R}", ex.Message);               // P's surface radius
        Assert.Contains("periapsis-below-surface", ex.Message);  // the validator rule it mirrors

        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void SetMass_AllowsChildPeriapsisAboveParentSurface()
    {
        // The same fixture with a mu change small enough to keep the re-derived
        // periapsis (1.818181…e6 m) clear of P's 1.0e6 m surface: check 8
        // refuses a real hazard, not every mu that reshapes a child's orbit.
        // NOTE, deliberately not asserted here: this fixture's moon is EXACTLY
        // circular, so the re-derived conic puts it exactly at an apsis, where
        // recovering the mean anomaly goes through arccos(±1) and loses half
        // the mantissa (≈1.5e-8 rad → ≈3 cm of along-track offset). That is
        // the circular-child regime documented in PRECISION §44's continuity
        // section, not a property of check 8; continuity is pinned on
        // well-conditioned fixtures by
        // SetMass_RederivesChildElements_AbsoluteStateContinuous and
        // SetMass_ContinuityEnvelope_DegradesAtNearParabolicRederivation.
        World world = NewWorld(ShallowMoonSystemJson);
        CelestialBody p = world["P"], moon = world["Moon"];
        world.Clock.Advance(100);

        world.Bodies.SetMass(p, 1.05e16);

        Assert.True(moon.Orbit!.Value.PeriapsisRadius > p.Radius,
            $"re-derived periapsis {moon.Orbit.Value.PeriapsisRadius:R} m must clear " +
            $"P's surface {p.Radius:R} m");
        AssertBitEqual(1.05e16, moon.Orbit.Value.GravitationalParameter, "Moon orbit mu");
        Assert.Equal(1, world.Bodies.Generation);
    }

    [Fact]
    public void SetMass_RejectsNonFiniteOrNonPositiveMu()
    {
        World world = NewWorld();
        CelestialBody p = world["P"];
        var before = Snapshot(world);

        foreach (double bad in new[]
                 { 0.0, -1.0e16, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Throws<ArgumentException>(() => world.Bodies.SetMass(p, bad));
            AssertUnchanged(world, before, generation: 0);
        }
    }

    [Fact]
    public void SetMass_ForeignBody_Throws()
    {
        World world = NewWorld();
        World other = NewWorld();
        var before = Snapshot(other);

        Assert.Throws<ArgumentException>(() => world.Bodies.SetMass(other["P"], 1.05e16));
        AssertUnchanged(other, before, generation: 0);
        Assert.Equal(0, world.Bodies.Generation);
    }

    // ---- bump + re-prediction (§3.7) --------------------------------------

    [Fact]
    public void SetMass_Bumps_And_Repredicts()
    {
        World world = NewWorld();
        CelestialBody p = world["P"];
        world.Clock.Advance(100);
        // Periapsis 9.0e5 m is under P's surface (1.0e6 m), so registration
        // schedules a forced-entry transition; starting at apoapsis 5.1e6 m
        // keeps the vessel on rails until then.
        var elements = new OrbitalElements(
            3.0e6, 0.7, 0.3, 0.4, 0.5, Math.PI, world.Clock.CurrentSeconds, 1.0e16);
        var vessel = new Vessel("Prober", p, elements);
        world.Vessels.Register(vessel);
        // A SECOND vessel, around a MOON, whose elements the cascade never
        // rewrites (MoonA's mu did not change, so SetRailsOrbit is never
        // called for it). Only the RepredictForBodyChange call at the end of
        // the cascade can re-arm this one — which is what makes dropping that
        // call a test failure rather than a silent regression. Periapsis
        // 1.8e5 m is under MoonA's 2.04e5 m entry radius, apoapsis 1.02e6 m
        // stays inside MoonA's sphere before AND after the cascade.
        var moonProber = new Vessel("MoonProber", world["MoonA"], new OrbitalElements(
            6.0e5, 0.7, 0.1, 0.2, 0.3, Math.PI, world.Clock.CurrentSeconds, 1.0e12));
        world.Vessels.Register(moonProber);

        SimEventHandle? old = TransitionHandle(world.Vessels, vessel);
        SimEventHandle? oldMoon = TransitionHandle(world.Vessels, moonProber);
        Assert.NotNull(old);
        Assert.NotNull(oldMoon);
        Assert.False(old!.Cancelled);
        Assert.False(oldMoon!.Cancelled);

        world.Bodies.SetMass(p, 1.05e16);

        Assert.Equal(1, world.Bodies.Generation);
        Assert.True(old.Cancelled, "the pre-cascade transition prediction was not cancelled");
        SimEventHandle? fresh = TransitionHandle(world.Vessels, vessel);
        Assert.NotNull(fresh);
        Assert.NotSame(old, fresh);
        Assert.False(fresh!.Cancelled);
        Assert.False(fresh.Fired);

        Assert.True(oldMoon.Cancelled,
            "the cascade did not re-predict a vessel it left untouched (RepredictForBodyChange)");
        SimEventHandle? freshMoon = TransitionHandle(world.Vessels, moonProber);
        Assert.NotNull(freshMoon);
        Assert.NotSame(oldMoon, freshMoon);
        Assert.False(freshMoon!.Cancelled);
    }

    [Fact]
    public void RepredictForBodyChange_ReschedulesEveryRegisteredVessel()
    {
        // The deterministic superset (§3.7): 13a re-predicts EVERY registered
        // vessel, not just the ones whose prediction referenced the mutated
        // body. Pinned directly so the SMC-side entry point is covered even
        // when SetMass refuses to run.
        World world = NewWorld();
        CelestialBody p = world["P"];
        world.Clock.Advance(100);
        var a = new Vessel("A", p, new OrbitalElements(
            3.0e6, 0.7, 0.0, 0.0, 0.0, Math.PI, world.Clock.CurrentSeconds, 1.0e16));
        var b = new Vessel("B", p, new OrbitalElements(
            4.0e6, 0.8, 0.1, 0.2, 0.3, Math.PI, world.Clock.CurrentSeconds, 1.0e16));
        world.Vessels.Register(a);
        world.Vessels.Register(b);
        SimEventHandle? oldA = TransitionHandle(world.Vessels, a);
        SimEventHandle? oldB = TransitionHandle(world.Vessels, b);
        Assert.NotNull(oldA);
        Assert.NotNull(oldB);

        world.Vessels.RepredictForBodyChange(p);

        Assert.True(oldA!.Cancelled);
        Assert.True(oldB!.Cancelled);
        Assert.NotSame(oldA, TransitionHandle(world.Vessels, a));
        Assert.NotSame(oldB, TransitionHandle(world.Vessels, b));
        Assert.Throws<ArgumentNullException>(() => world.Vessels.RepredictForBodyChange(null!));
    }

    // ---- LANDED is body-fixed and therefore mu-blind ----------------------

    [Fact]
    public void SetMass_LandedVessel_Unaffected()
    {
        World world = NewWorld();
        CelestialBody p = world["P"];
        // Periapsis 5.0e5 m is inside P (radius 1.0e6 m): the vessel starts on
        // rails at apoapsis, is forced into PHYSICS at the entry radius, and
        // touches down a few thousand ticks later.
        var elements = new OrbitalElements(
            1.0e6, 0.5, 0.0, 0.0, 0.0, Math.PI, 0.0, 1.0e16);
        var lander = new Vessel("Lander", p, elements);
        world.Vessels.Register(lander);
        int safety = 0;
        while (lander.Mode != VesselMode.Landed && safety++ < 10_000)
            world.Vessels.Advance(100);
        Assert.Equal(VesselMode.Landed, lander.Mode);

        Vec3d bodyFixed = lander.LandedBodyFixedPosition;
        double touchdownSpeed = lander.TouchdownSpeed;
        // P has no authored rotation here, so LandedState's velocity is
        // ALWAYS exactly zero (Vessel.cs's zero-velocity branch) — a radial
        // state with no orbital plane. RederiveDisplayOrbit's fallback is
        // what fires below: the SHAPE (a, e, i, ...) stays exactly what it
        // was on rails, only mu is patched (B6).
        OrbitalElements orbitBeforeMutation = lander.Orbit;

        world.Bodies.SetMass(p, 1.05e16);

        Assert.Equal(VesselMode.Landed, lander.Mode);
        AssertBitEqual(bodyFixed, lander.LandedBodyFixedPosition, "Lander body-fixed position");
        AssertBitEqual(touchdownSpeed, lander.TouchdownSpeed, "Lander touchdown speed");
        AssertBitEqual(1.05e16, lander.Orbit.GravitationalParameter,
            "Lander display orbit mu (fallback path: P has no BodyRotation)");
        AssertBitEqual(orbitBeforeMutation.SemiMajorAxis, lander.Orbit.SemiMajorAxis,
            "Lander display orbit a (fallback keeps the shape verbatim)");
        AssertBitEqual(orbitBeforeMutation.Eccentricity, lander.Orbit.Eccentricity,
            "Lander display orbit e (fallback keeps the shape verbatim)");
        Assert.Equal(1, world.Bodies.Generation);
    }

    // Same shape as CascadeSystemJson's P but WITH an authored rotation
    // (default axis +Y, per StarSystem's Build) and no children — a LANDED
    // vessel here has a genuine ω×r surface velocity, so its display Orbit
    // gets the PRIMARY re-derivation path (real FromStateVectors), not the
    // degenerate-state fallback the test above exercises.
    private const string RotatingLandingSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "P", "mu": 1.0e16, "radius": 1.0e6,
            "rotation": { "period": 86400.0, "epochAngle": 0.0, "epoch": 0.0 },
            "orbit": { "a": 1.0e10, "e": 0.1, "i": 0.2, "raan": 0.3, "argPe": 0.4,
                       "meanAnomalyAtEpoch": 0.5, "epoch": 0 } } ] }
        """;

    [Fact]
    public void SetMass_LandedVessel_DisplayOrbitFullyRederives_WhenBodyRotates()
    {
        World world = NewWorld(RotatingLandingSystemJson);
        CelestialBody p = world["P"];
        // Same descent fixture as SetMass_LandedVessel_Unaffected: periapsis
        // 5.0e5 m inside P (radius 1.0e6 m), inclination 0 so the touchdown
        // direction sits in the orbital (X-Z) plane, well away from the
        // +Y spin axis — ω×r there is comfortably nonzero.
        var elements = new OrbitalElements(
            1.0e6, 0.5, 0.0, 0.0, 0.0, Math.PI, 0.0, 1.0e16);
        var lander = new Vessel("Lander", p, elements);
        world.Vessels.Register(lander);
        int safety = 0;
        while (lander.Mode != VesselMode.Landed && safety++ < 10_000)
            world.Vessels.Advance(100);
        Assert.Equal(VesselMode.Landed, lander.Mode);
        Vec3d bodyFixed = lander.LandedBodyFixedPosition;
        double touchdownSpeed = lander.TouchdownSpeed;

        const double newMu = 1.05e16;
        world.Bodies.SetMass(p, newMu);

        // Mode/landed-state pins, same as the fallback-path test.
        Assert.Equal(VesselMode.Landed, lander.Mode);
        AssertBitEqual(bodyFixed, lander.LandedBodyFixedPosition, "Lander body-fixed position");
        AssertBitEqual(touchdownSpeed, lander.TouchdownSpeed, "Lander touchdown speed");
        AssertBitEqual(newMu, lander.Orbit.GravitationalParameter, "Lander display orbit mu");
        // The REAL re-derivation, not the fallback: FromStateVectors at a
        // rotating body's nonzero surface velocity produces elements whose
        // shape has no reason to coincide with the original rails values.
        Assert.NotEqual(1.0e6, lander.Orbit.SemiMajorAxis);
        Assert.Equal(1, world.Bodies.Generation);
    }

    // ---- PHYSICS vessels: display orbit tracks mu' immediately (B6) -------

    [Fact]
    public void SetMass_PhysicsVessel_DisplayOrbitRefreshes_ToNewMu()
    {
        // The ledgered 13a finding (9% Period jump), pinned directly: the
        // refresh must be IMMEDIATE — no save/load needed — and must not
        // touch anything but the display Orbit. The save/load-specific half
        // (no jump across a round trip) is pinned in Phase5Tests.
        World world = NewWorld();
        CelestialBody p = world["P"];
        world.Clock.Advance(100);
        Vessel vessel = Orbiter(world, p, "Cruiser", 2.0e8);
        world.Vessels.SwitchToPhysics(vessel);
        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Vec3d positionBefore = vessel.PhysicsPosition;
        Vec3d velocityBefore = vessel.PhysicsVelocity;

        const double newMu = 1.05e16;
        world.Bodies.SetMass(p, newMu);

        AssertBitEqual(newMu, vessel.Orbit.GravitationalParameter, "Cruiser display orbit mu");
        Assert.Equal(VesselMode.Physics, vessel.Mode);
        AssertBitEqual(positionBefore, vessel.PhysicsPosition, "Cruiser physics position (untouched)");
        AssertBitEqual(velocityBefore, vessel.PhysicsVelocity, "Cruiser physics velocity (untouched)");
        Assert.Equal(1, world.Bodies.Generation);
    }

    [Fact]
    public void SetMass_RailsVessel_DisplayOrbitPath_Unaffected_AlreadyRederived()
    {
        // B6 adds two NEW capture buckets (physics/landed display orbit)
        // alongside the EXISTING rails path; this pins that the rails path
        // itself is untouched — same elements, same mode, same everything
        // MuCascadeTests already asserts throughout this file.
        World world = NewWorld();
        CelestialBody p = world["P"];
        world.Clock.Advance(100);
        Vessel vessel = Orbiter(world, p, "Railer", 2.0e8);

        const double newMu = 1.05e16;
        world.Bodies.SetMass(p, newMu);

        Assert.Equal(VesselMode.Rails, vessel.Mode);
        AssertBitEqual(newMu, vessel.Orbit.GravitationalParameter, "Railer orbit mu");
        Assert.Equal(1, world.Bodies.Generation);
    }

    // ---- debris fields: mu cascades to RAILS particle orbits (Phase 13b
    // Task 4 fix round 1, task review finding 1) -------------------------
    //
    // A debris particle's rails Orbit is its ONLY authoritative state (Tasks
    // 9-10 read it as collision/broadphase truth) — unlike a vessel's
    // PHYSICS/LANDED display Orbit (B6), there is no "cosmetic, never
    // refuses" fallback. P has NO children of its own in this fixture
    // (unlike CascadeSystemJson's MoonA/MoonB) so the refusal test below is
    // isolated to exactly the debris particle it targets — nothing else in
    // the cascade can throw first or steal the exception's message.

    private const string DebrisCascadeSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.0e16, "radius": 1.0e4,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0.2, "raan": 0.3, "argPe": 0.4,
                         "meanAnomalyAtEpoch": 0.5, "epoch": 0 } }
          ] }
        """;

    private static DebrisField SpawnField(BodyStateController controller, in DebrisFieldSpec spec)
    {
        MethodInfo method = typeof(BodyStateController).GetMethod(
            "SpawnFieldInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("SpawnFieldInternal not found.");
        object?[] args = [spec];
        return (DebrisField)method.Invoke(controller, args)!;
    }

    private static void PromoteToPhysics(DebrisParticle particle, in OrbitalState state)
    {
        MethodInfo method = typeof(DebrisParticle).GetMethod(
            "PromoteToPhysicsInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("PromoteToPhysicsInternal not found.");
        method.Invoke(particle, [state]);
    }

    [Fact]
    public void SetMass_RederivesDebrisParticleOrbit_ContinuousAndMuUpdated()
    {
        World world = NewWorld(DebrisCascadeSystemJson);
        CelestialBody p = world["P"];
        world.Clock.Advance(12_345);
        double t = world.Clock.CurrentSeconds;

        var spec = new DebrisFieldSpec(
            p, Seed: 55UL, ParticleCount: 6, TotalMassKg: 60.0,
            MinPeriapsis: 1.0e6, MaxApoapsis: 2.0e6, MaxInclination: 0.2,
            MeanParticleRadius: 1.0, DragArea: 1.0);
        DebrisField field = SpawnField(world.Bodies, spec);
        // SpawnFieldInternal bumps Generation itself (the documented Task 4
        // seam, pending Task 6's transaction restructuring) -- captured
        // AFTER spawn so this test measures SetMass's OWN bump, not spawn's.
        long generationBeforeSetMass = world.Bodies.Generation;

        var before = new OrbitalState[field.Particles.Count];
        for (int i = 0; i < field.Particles.Count; i++)
            before[i] = OrbitalMechanics.ToStateVectors(field.Particles[i].Orbit, t);

        const double newMu = 1.05e16;
        world.Bodies.SetMass(p, newMu);

        for (int i = 0; i < field.Particles.Count; i++)
        {
            DebrisParticle particle = field.Particles[i];
            Assert.Equal(DebrisMode.Rails, particle.Mode);
            AssertBitEqual(newMu, particle.Orbit.GravitationalParameter, $"particle {particle.Id} mu");
            OrbitalState after = OrbitalMechanics.ToStateVectors(particle.Orbit, t);
            // Moderate eccentricity by construction (MaxApoapsis/MinPeriapsis
            // <= 2, so e <= 1/3): the 1e-12 pin the task review asked for is
            // comfortably inside SetMass_ContinuityEnvelope_HoldsWithMargin_
            // UpToModerateEccentricity's measured 1e-14/3e-14 margins for the
            // SAME re-derivation machinery.
            AssertContinuous(before[i], after, $"particle {particle.Id}");
        }
        Assert.Equal(generationBeforeSetMass + 1, world.Bodies.Generation);
    }

    [Fact]
    public void SetMass_PhysicsDebrisParticle_UntouchedByMuCascade()
    {
        // "PHYSICS-mode particles need nothing" (finding 1): their state
        // vectors are already authoritative, so the cascade must skip them
        // entirely rather than trying (and failing, since PHYSICS particles
        // have no meaningful rails Orbit to re-derive FROM) to touch them.
        World world = NewWorld(DebrisCascadeSystemJson);
        CelestialBody p = world["P"];
        world.Clock.Advance(500);

        var spec = new DebrisFieldSpec(
            p, Seed: 61UL, ParticleCount: 2, TotalMassKg: 20.0,
            MinPeriapsis: 1.0e6, MaxApoapsis: 2.0e6, MaxInclination: 0.2,
            MeanParticleRadius: 1.0, DragArea: 1.0);
        DebrisField field = SpawnField(world.Bodies, spec);
        DebrisParticle physicsParticle = field.Particles[0];
        OrbitalElements railsOrbitBeforePromotion = physicsParticle.Orbit;
        var physicsState = new OrbitalState(new Vec3d(1.5e6, 0.0, 0.0), new Vec3d(0.0, 2000.0, 0.0));
        PromoteToPhysics(physicsParticle, physicsState);
        Assert.Equal(DebrisMode.Physics, physicsParticle.Mode);

        world.Bodies.SetMass(p, 1.05e16);

        Assert.Equal(DebrisMode.Physics, physicsParticle.Mode);
        AssertBitEqual(physicsState.Position, physicsParticle.PhysicsPosition, "physics position");
        AssertBitEqual(physicsState.Velocity, physicsParticle.PhysicsVelocity, "physics velocity");
        // The stale rails Orbit from before promotion is left exactly as it
        // was -- nothing re-derives it, since it is no longer authoritative.
        AssertBitEqual(railsOrbitBeforePromotion, physicsParticle.Orbit, "stale rails orbit untouched");
    }

    [Fact]
    public void SetMass_RefusesDebrisParticleWithNoRepresentableConic_Atomically()
    {
        World world = NewWorld(DebrisCascadeSystemJson);
        CelestialBody p = world["P"];
        world.Clock.Advance(9_973);
        double t = world.Clock.CurrentSeconds;

        var spec = new DebrisFieldSpec(
            p, Seed: 77UL, ParticleCount: 4, TotalMassKg: 40.0,
            MinPeriapsis: 1.0e6, MaxApoapsis: 2.0e6, MaxInclination: 0.2,
            MeanParticleRadius: 1.0, DragArea: 1.0);
        DebrisField field = SpawnField(world.Bodies, spec);
        DebrisParticle particle = field.Particles[0];
        OrbitalState state = OrbitalMechanics.ToStateVectors(particle.Orbit, t);

        // Same technique as SetMass_CheckEightCapsHowFarTheEnvelopeCanBePushed
        // et al.: solve for the mu that re-derives THIS state onto
        // e = 1 - 5e-10, comfortably inside the unsupported parabolic band
        // (OrbitalMechanics.cs's own |e-1| < 1e-9 guard) while staying away
        // from the solver's own degenerate c=0 case at e EXACTLY 1.0 (the
        // quadratic's c = 1-e^2 term would vanish and the citardauq-form
        // division would see a zero denominator).
        double parabolicMu = MuForRederivedEccentricity(state, 1.0 - 5.0e-10);
        // SpawnFieldInternal already bumped Generation once (the documented
        // Task 4 seam) -- the atomicity pin is about SetMass's OWN attempt
        // leaving THAT starting point untouched, not about Generation being
        // literally zero.
        var snapshot = Snapshot(world);
        long generationBeforeAttempt = world.Bodies.Generation;
        OrbitalElements particleOrbitBefore = particle.Orbit;

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => world.Bodies.SetMass(p, parabolicMu));
        Assert.Contains("debris particle", ex.Message);
        Assert.Contains("no conic", ex.Message);

        AssertUnchanged(world, snapshot, generation: generationBeforeAttempt);
        AssertBitEqual(particleOrbitBefore, particle.Orbit, "particle orbit unchanged after refusal");
        Assert.Equal(DebrisMode.Rails, particle.Mode);
    }

    // ---- debris fields: SOI ESCAPE under a mu cut (design record §9.6,
    // "Escaping the SOI: reparent if there is a valid new parent, otherwise
    // remove"; 13b whole-branch review finding F) -------------------------
    //
    // P's sphere is deliberately TIGHT around the spawn band so a modest mu
    // cut can shrink it below particle apoapses that the same cut has just
    // loosened:
    //   P.SOI = 1.0e10·(7.18e10/1e20)^0.4 = 2.19981e6 m, band [1.0e6, 2.0e6].
    // P has no children and no vessels orbit it, so nothing else in the
    // cascade can throw first or absorb the behavior under test.

    private const string TightSoiDebrisSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 7.18e10, "radius": 1.0e4,
              "orbit": { "a": 1.0e10, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    private static DebrisFieldSpec TightSoiSpec(CelestialBody parent, ulong seed, int count) =>
        new(parent, seed, count, TotalMassKg: 10.0 * count,
            MinPeriapsis: 1.0e6, MaxApoapsis: 2.0e6, MaxInclination: 0.2,
            MeanParticleRadius: 1.0, DragArea: 1.0);

    /// <summary>What §9.6's escape rule SHOULD decide for each live particle,
    /// computed straight from the pre-change state exactly as the cascade's own
    /// capture pass does: re-derive under μ′, then compare the apoapsis with the
    /// RECOMPUTED sphere. Returns (survivor ids, escapee ids, re-derived
    /// elements by id) so a test can pin the exact population AND the exact
    /// orbits, not merely a count.</summary>
    private static (List<int> Survivors, List<int> Escapees, Dictionary<int, OrbitalElements> Rederived)
        ExpectedEscapes(World world, DebrisField field, CelestialBody body, double newMu, double t)
    {
        double newSoi = LaplaceSoiRadius(
            body.Orbit!.Value.SemiMajorAxis, newMu, body.Parent!.GravitationalParameter);
        List<int> survivors = [], escapees = [];
        var rederived = new Dictionary<int, OrbitalElements>();
        foreach (DebrisParticle particle in field.Particles)
        {
            OrbitalState state = OrbitalMechanics.ToStateVectors(particle.Orbit, t);
            OrbitalElements elements = OrbitalMechanics.FromStateVectors(
                state.Position, state.Velocity, newMu, t);
            rederived[particle.Id] = elements;
            if (elements.ApoapsisRadius < newSoi) survivors.Add(particle.Id);
            else escapees.Add(particle.Id);
        }
        return (survivors, escapees, rederived);
    }

    private static void AssertEveryParticleInsideItsSphere(BodyStateController controller)
    {
        foreach (DebrisField field in controller.DebrisFields)
            foreach (DebrisParticle particle in field.Particles)
            {
                if (particle.Mode != DebrisMode.Rails) continue;
                Assert.True(particle.Orbit.ApoapsisRadius < field.Parent.SoiRadius,
                    $"field {field.Id} particle {particle.Id} reaches " +
                    $"{particle.Orbit.ApoapsisRadius:E6} m, at or beyond '{field.Parent.Name}'s " +
                    $"sphere of influence ({field.Parent.SoiRadius:E6} m) — a rails particle out " +
                    "there propagates in the wrong frame forever (design record §9.6)");
            }
    }

    [Fact]
    public void SetMass_MuCutStrandingSomeRailsParticles_RemovesExactlyThoseAndKeepsTheRestInside()
    {
        World world = NewWorld(TightSoiDebrisSystemJson);
        CelestialBody p = world["P"];
        world.Clock.Advance(4_321);
        double t = world.Clock.CurrentSeconds;

        DebrisField field = SpawnField(world.Bodies, TightSoiSpec(p, seed: 91UL, count: 8));
        long generationBeforeSetMass = world.Bodies.Generation;

        // A 10% mu cut: enough to loosen the particles' orbits AND shrink P's
        // sphere past the widest of them, not enough to unbind them all.
        const double newMu = 0.9 * 7.18e10;
        (List<int> survivors, List<int> escapees, Dictionary<int, OrbitalElements> rederived) =
            ExpectedEscapes(world, field, p, newMu, t);
        // The fixture's whole point, asserted rather than assumed: this cut
        // strands SOME particles and leaves others comfortably inside.
        Assert.NotEmpty(escapees);
        Assert.NotEmpty(survivors);

        world.Bodies.SetMass(p, newMu);

        // The stranded particles are gone; the rest are untouched by the
        // removal and carry exactly the elements the cascade re-derived.
        DebrisField live = Assert.Single(world.Bodies.DebrisFields);
        Assert.Equal(survivors, live.Particles.Select(particle => particle.Id).ToList());
        foreach (DebrisParticle particle in live.Particles)
        {
            Assert.Equal(DebrisMode.Rails, particle.Mode);
            AssertBitEqual(rederived[particle.Id], particle.Orbit, $"particle {particle.Id} orbit");
        }
        AssertEveryParticleInsideItsSphere(world.Bodies);
        Assert.Equal(generationBeforeSetMass + 1, world.Bodies.Generation);
    }

    [Fact]
    public void SetMass_MuCutMakingEveryRailsParticleHyperbolic_RemovesThemAndDropsTheEmptiedField()
    {
        World world = NewWorld(TightSoiDebrisSystemJson);
        CelestialBody p = world["P"];
        world.Clock.Advance(2_468);
        double t = world.Clock.CurrentSeconds;

        DebrisField field = SpawnField(world.Bodies, TightSoiSpec(p, seed: 92UL, count: 6));
        long generationBeforeSetMass = world.Bodies.Generation;

        // A hundred-fold mu cut: every particle's re-derived conic is OPEN
        // (apoapsis +infinity, the widest possible "at or beyond the sphere"),
        // which is the case the band cannot even represent — MaxRadius caps at
        // the parent's SOI.
        const double newMu = 7.18e8;
        (_, List<int> escapees, _) = ExpectedEscapes(world, field, p, newMu, t);
        Assert.Equal(field.Particles.Count, escapees.Count);
        foreach (DebrisParticle particle in field.Particles)
        {
            OrbitalState state = OrbitalMechanics.ToStateVectors(particle.Orbit, t);
            Assert.True(OrbitalMechanics.FromStateVectors(
                state.Position, state.Velocity, newMu, t).IsHyperbolic);
        }

        world.Bodies.SetMass(p, newMu);

        // Every particle escaped, so the field itself is gone — the same
        // "never left as an empty husk" rule cap culling already follows.
        Assert.Empty(world.Bodies.DebrisFields);
        Assert.Equal(generationBeforeSetMass + 1, world.Bodies.Generation);
    }

    [Fact]
    public void SetMass_MassChangeStrandingNothing_LeavesEveryParticleExactlyAsBefore()
    {
        // The regression pin for finding F's fix: a mass change that strands
        // nothing must be bit-for-bit what it was before the escape rule
        // existed — same population, same ids, same re-derived elements.
        World world = NewWorld(TightSoiDebrisSystemJson);
        CelestialBody p = world["P"];
        world.Clock.Advance(7_777);
        double t = world.Clock.CurrentSeconds;

        DebrisField field = SpawnField(world.Bodies, TightSoiSpec(p, seed: 93UL, count: 8));
        List<int> idsBefore = field.Particles.Select(particle => particle.Id).ToList();

        // A mu RAISE: orbits tighten and the sphere grows, so nothing can
        // possibly reach it.
        const double newMu = 1.05 * 7.18e10;
        (List<int> survivors, List<int> escapees, Dictionary<int, OrbitalElements> rederived) =
            ExpectedEscapes(world, field, p, newMu, t);
        Assert.Empty(escapees);

        world.Bodies.SetMass(p, newMu);

        DebrisField live = Assert.Single(world.Bodies.DebrisFields);
        Assert.Same(field, live);
        Assert.Equal(idsBefore, live.Particles.Select(particle => particle.Id).ToList());
        Assert.Equal(survivors, idsBefore);
        foreach (DebrisParticle particle in live.Particles)
            AssertBitEqual(rederived[particle.Id], particle.Orbit, $"particle {particle.Id} orbit");
        AssertEveryParticleInsideItsSphere(world.Bodies);
    }

    [Fact]
    public void SetMass_AfterAStrandingMuCut_SaveLoadRoundTripsWithABandThatStillCoversEveryParticle()
    {
        World world = NewWorld(TightSoiDebrisSystemJson);
        CelestialBody p = world["P"];
        world.Clock.Advance(1_357);

        DebrisField field = SpawnField(world.Bodies, TightSoiSpec(p, seed: 94UL, count: 8));
        int spawnedCount = field.Particles.Count;

        world.Bodies.SetMass(p, 0.9 * 7.18e10);
        DebrisField live = Assert.Single(world.Bodies.DebrisFields);
        Assert.True(live.Particles.Count < spawnedCount, "fixture: nothing was stranded");

        // f4165f7's load-time band-coverage validation is the assertion that
        // matters here: a saved band that does not cover every RAILS particle
        // it is saved with is REFUSED, so this round trip only passes if the
        // escape rule left field and band consistent.
        string first = SaveGame.Save(world.System, world.Clock, world.Vessels, world.Bodies);
        SaveGame.LoadResult loaded = SaveGame.Load(first);
        string second = SaveGame.Save(
            loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);
        Assert.Equal(first, second);

        DebrisField reloaded = Assert.Single(loaded.BodyController.DebrisFields);
        Assert.Equal(live.Particles.Count, reloaded.Particles.Count);
        AssertEveryParticleInsideItsSphere(loaded.BodyController);
    }

    [Fact]
    public void Commit_StagedMassChangeStrandingRailsParticles_AppliesTheSameEscapeRule()
    {
        // The transactional half of the same fix: SetMass and Commit share the
        // capture/apply machinery, so the escape rule must reach both.
        World world = NewWorld(TightSoiDebrisSystemJson);
        CelestialBody p = world["P"];
        world.Clock.Advance(8_642);
        double t = world.Clock.CurrentSeconds;

        DebrisField field = SpawnField(world.Bodies, TightSoiSpec(p, seed: 95UL, count: 8));
        long generationBeforeCommit = world.Bodies.Generation;

        const double newMu = 0.9 * 7.18e10;
        (List<int> survivors, List<int> escapees, Dictionary<int, OrbitalElements> rederived) =
            ExpectedEscapes(world, field, p, newMu, t);
        Assert.NotEmpty(escapees);
        Assert.NotEmpty(survivors);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SetMass(p, newMu);
        world.Bodies.Commit(txn);

        DebrisField live = Assert.Single(world.Bodies.DebrisFields);
        Assert.Equal(survivors, live.Particles.Select(particle => particle.Id).ToList());
        foreach (DebrisParticle particle in live.Particles)
            AssertBitEqual(rederived[particle.Id], particle.Orbit, $"particle {particle.Id} orbit");
        AssertEveryParticleInsideItsSphere(world.Bodies);
        // ONE bump for the whole transaction (§8.2 step 7), escape removals
        // included.
        Assert.Equal(generationBeforeCommit + 1, world.Bodies.Generation);
    }
}
