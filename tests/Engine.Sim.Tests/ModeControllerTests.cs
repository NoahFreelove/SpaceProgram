using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public class ModeControllerTests
{
    private const string SystemJson = """
        {
          "name": "Helios", "mu": 1.32712440018e20, "radius": 6.96e8,
          "children": [
            {
              "name": "Terra", "mu": 3.986004418e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0,
                         "raan": 0.0, "argPe": 1.79, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
              "children": [
                {
                  "name": "Luna", "mu": 4.9048695e12, "radius": 1.7374e6,
                  "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0898,
                             "raan": 2.18, "argPe": 5.55, "meanAnomalyAtEpoch": 2.36, "epoch": 0.0 }
                }
              ]
            }
          ]
        }
        """;

    private static (StarSystem system, SimClock clock, SimulationModeController controller, Vessel vessel)
        Setup(OrbitalElements? orbit = null)
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        CelestialBody terra = system["Terra"];
        var clock = new SimClock(0.02);
        var controller = new SimulationModeController(clock);
        var vessel = new Vessel("Test", terra, orbit ?? new OrbitalElements(
            6.771e6, 0.01, 0.9, 0.3, 0.7, 0.25, 0.0, terra.GravitationalParameter));
        controller.Register(vessel);
        return (system, clock, controller, vessel);
    }

    private static void AssertRelative(double expected, double actual, double relTol, string what)
    {
        double scale = Math.Max(1.0, Math.Abs(expected));
        Assert.True(Math.Abs(expected - actual) <= relTol * scale,
            $"{what}: expected {expected:R}, got {actual:R}");
    }

    private static void AssertAngle(double expected, double actual, double tol, string what)
    {
        double diff = Math.Abs(Math.IEEERemainder(expected - actual, 2.0 * Math.PI));
        Assert.True(diff <= tol, $"{what}: expected {expected:R}, got {actual:R} (Δ={diff})");
    }

    // ------------------------------------------------------------------
    // ACCEPTANCE (a): rails→physics→rails, zero thrust, 10 physics minutes,
    // elements reproduce to 1e-9 relative.
    // ------------------------------------------------------------------
    [Fact]
    public void Acceptance_RailsPhysicsRails_ZeroThrust_1e9After10Minutes()
    {
        (_, SimClock clock, SimulationModeController controller, Vessel vessel) = Setup();
        OrbitalElements original = vessel.Orbit;

        controller.SwitchToPhysics(vessel);
        const long ticks = 30_000;                    // 600 s at dt = 0.02
        for (long i = 0; i < ticks; i++)
            controller.Advance(1);
        controller.SwitchToRails(vessel);

        OrbitalElements recovered = vessel.Orbit;
        AssertRelative(original.SemiMajorAxis, recovered.SemiMajorAxis, 1e-9, "a");
        AssertRelative(original.Eccentricity, recovered.Eccentricity, 1e-9, "e");
        AssertAngle(original.Inclination, recovered.Inclination, 1e-9, "i");
        AssertAngle(original.LongitudeOfAscendingNode, recovered.LongitudeOfAscendingNode, 1e-9, "Ω");
        AssertAngle(original.ArgumentOfPeriapsis, recovered.ArgumentOfPeriapsis, 1e-9, "ω");
        // Timing: compare mean anomaly AT the recovery epoch.
        AssertAngle(original.MeanAnomalyAt(clock.CurrentSeconds),
            recovered.MeanAnomalyAtEpoch, 1e-8, "M at t");
    }

    // ------------------------------------------------------------------
    // ACCEPTANCE (b): SOI handoff conserves absolute position and velocity
    // to 1e-9 relative.
    // ------------------------------------------------------------------
    [Fact]
    public void Acceptance_SoiHandoff_ConservesAbsoluteState()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        CelestialBody terra = system["Terra"];
        CelestialBody luna = system["Luna"];
        var clock = new SimClock(0.02);
        var controller = new SimulationModeController(clock);

        // Park the vessel INSIDE Luna's SOI but parented to Terra: place it
        // 1e7 m from Luna's center (SOI ≈ 6.6e7 m).
        double t = clock.CurrentSeconds;
        OrbitalState lunaRel = luna.ParentRelativeState(t);
        Vec3d position = lunaRel.Position + new Vec3d(1.0e7, 2.0e6, -3.0e6);
        Vec3d velocity = lunaRel.Velocity + new Vec3d(-800.0, 100.0, 1200.0);
        OrbitalElements terraElements = OrbitalMechanics.FromStateVectors(
            position, velocity, terra.GravitationalParameter, t);
        var vessel = new Vessel("Probe", terra, terraElements);
        controller.Register(vessel);

        Vec3d absBefore = vessel.AbsolutePosition(t);
        OrbitalState relBefore = vessel.ParentRelativeState(t);
        Vec3d absVelBefore = terra.AbsoluteState(t).Velocity + relBefore.Velocity;

        Assert.True(controller.UpdateSoiParent(vessel));
        Assert.Same(luna, vessel.Parent);

        Vec3d absAfter = vessel.AbsolutePosition(t);
        OrbitalState relAfter = vessel.ParentRelativeState(t);
        Vec3d absVelAfter = luna.AbsoluteState(t).Velocity + relAfter.Velocity;

        Assert.True((absBefore - absAfter).Length <= 1e-9 * absBefore.Length,
            $"position drift {(absBefore - absAfter).Length} m");
        Assert.True((absVelBefore - absVelAfter).Length <= 1e-9 * absVelBefore.Length,
            $"velocity drift {(absVelBefore - absVelAfter).Length} m/s");
    }

    [Fact]
    public void SoiExit_ReparentsToGrandparent_AndConserves()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        CelestialBody terra = system["Terra"];
        CelestialBody luna = system["Luna"];
        var clock = new SimClock(0.02);
        var controller = new SimulationModeController(clock);

        // Parented to Luna but 2e8 m out — far outside Luna's ~6.6e7 m SOI.
        double t = clock.CurrentSeconds;
        var vessel = new Vessel("Escaper", luna, OrbitalMechanics.FromStateVectors(
            new Vec3d(2.0e8, 0.0, 0.0), new Vec3d(0.0, 0.0, -900.0),
            luna.GravitationalParameter, t));
        controller.Register(vessel);
        Vec3d absBefore = vessel.AbsolutePosition(t);

        Assert.True(controller.UpdateSoiParent(vessel));
        Assert.Same(terra, vessel.Parent);
        Assert.True((absBefore - vessel.AbsolutePosition(t)).Length <= 1e-9 * absBefore.Length);
    }

    // ------------------------------------------------------------------
    // ACCEPTANCE (c): energy drift of an unpowered physics orbit over one
    // hour stays below the documented threshold (PRECISION.md §16: 1e-10).
    // ------------------------------------------------------------------
    [Fact]
    public void Acceptance_UnpoweredPhysicsHour_EnergyDriftBelowThreshold()
    {
        (_, SimClock clock, SimulationModeController controller, Vessel vessel) = Setup();
        double mu = vessel.Parent.GravitationalParameter;

        controller.SwitchToPhysics(vessel);
        double energy0 = SpecificEnergy(vessel, mu);
        for (long i = 0; i < 180_000; i++)            // 3600 s at dt = 0.02
            controller.Advance(1);
        double energy1 = SpecificEnergy(vessel, mu);

        double drift = Math.Abs((energy1 - energy0) / energy0);
        Assert.True(drift < 1e-10, $"relative energy drift {drift} over one hour");

        static double SpecificEnergy(Vessel v, double mu) =>
            v.PhysicsVelocity.LengthSquared / 2.0 - mu / v.PhysicsPosition.Length;
    }

    // ------------------------------------------------------------------
    // Physics behavior and chokepoint discipline
    // ------------------------------------------------------------------
    [Fact]
    public void PhysicsWarp_IsClampedToMax_RailsWarpIsNot()
    {
        (_, SimClock clock, SimulationModeController controller, Vessel vessel) = Setup();

        Assert.Equal(1_000_000L, controller.Advance(1_000_000));   // rails: unclamped
        Assert.Equal(1_000_000L, clock.TickCount);

        controller.SwitchToPhysics(vessel);
        const long max = SimulationModeController.MaxPhysicsWarpFactor;
        Assert.Equal(max, controller.Advance(1_000_000));          // physics: clamped
        Assert.Equal(1_000_000L + max, clock.TickCount);

        controller.SwitchToRails(vessel);
        Assert.Equal(100L, controller.Advance(100));
    }

    [Fact]
    public void ProgradeBurn_RaisesSemiMajorAxis_AndDepletesMass()
    {
        (_, SimClock clock, SimulationModeController controller, Vessel vessel) = Setup();
        double a0 = vessel.Orbit.SemiMajorAxis;
        double m0 = vessel.MassKg;

        controller.SwitchToPhysics(vessel);
        vessel.ThrustNewtons = 5_000.0;
        for (long i = 0; i < 5_000; i++)               // 100 s burn
        {
            vessel.ThrustDirection = vessel.PhysicsVelocity.Normalized();
            controller.Advance(1);
        }
        vessel.ThrustNewtons = 0.0;
        controller.SwitchToRails(vessel);

        Assert.True(vessel.Orbit.SemiMajorAxis > a0 * 1.001,
            $"a {vessel.Orbit.SemiMajorAxis} did not rise from {a0}");
        AssertRelative(m0 - 5_000.0 / vessel.ExhaustVelocity * 100.0, vessel.MassKg, 1e-9, "mass");
    }

    [Fact]
    public void Tsiolkovsky_GravityFreeBurn_MatchesClosedForm()
    {
        // Negligible gravity (huge radius), pure thrust along +X for 200 s:
        // Δv = vₑ·ln(m0/m1) to high accuracy.
        var state = new PhysicsIntegrator.PhysicsState(
            new Vec3d(1.0e15, 0.0, 0.0), Vec3d.Zero, 1000.0);
        const double thrust = 2_000.0, ve = 3_000.0, dt = 0.02;
        for (int i = 0; i < 10_000; i++)
            state = PhysicsIntegrator.Step(state, mu: 1.0, Vec3d.UnitX, thrust, ve, dt);

        double m1 = 1000.0 - thrust / ve * 200.0;
        double expected = ve * Math.Log(1000.0 / m1);
        AssertRelative(m1, state.Mass, 1e-12, "final mass");
        AssertRelative(expected, state.Velocity.X, 1e-9, "Tsiolkovsky Δv");
    }

    [Fact]
    public void Rk4_IsFourthOrder()
    {
        // Halving dt must shrink the one-period position error ~16x (allow slack).
        double mu = 3.986004418e14;
        var elements = new OrbitalElements(8.0e6, 0.15, 0.4, 0.9, 1.2, 0.0, 0.0, mu);
        OrbitalState s0 = OrbitalMechanics.ToStateVectors(elements, 0.0);
        double period = elements.Period;

        double ErrorAt(double dt)
        {
            long steps = (long)Math.Round(period / dt);
            var state = new PhysicsIntegrator.PhysicsState(s0.Position, s0.Velocity, 1000.0);
            for (long i = 0; i < steps; i++)
                state = PhysicsIntegrator.Step(state, mu, Vec3d.UnitX, 0.0, 3000.0, period / steps);
            return (state.Position - s0.Position).Length;
        }

        double coarse = ErrorAt(4.0);
        double fine = ErrorAt(2.0);
        Assert.True(fine < coarse / 10.0, $"coarse {coarse}, fine {fine} — not ~4th order");
    }

    [Fact]
    public void Chokepoint_RejectsDoubleTransitionsAndUnregisteredVessels()
    {
        (StarSystem system, _, SimulationModeController controller, Vessel vessel) = Setup();

        Assert.Throws<InvalidOperationException>(() => controller.SwitchToRails(vessel));
        controller.SwitchToPhysics(vessel);
        Assert.Throws<InvalidOperationException>(() => controller.SwitchToPhysics(vessel));

        var stranger = new Vessel("Stranger", system["Terra"], vessel.Orbit);
        Assert.Throws<ArgumentException>(() => controller.SwitchToPhysics(stranger));
        Assert.Throws<ArgumentException>(() => controller.Register(vessel));
    }

    [Fact]
    public void SetRailsOrbit_ReplacesElements_RejectsPhysicsModeAndWrongMu()
    {
        (StarSystem system, _, SimulationModeController controller, Vessel vessel) = Setup();
        CelestialBody terra = system["Terra"];

        var transfer = new OrbitalElements(
            1.9e8, 0.93, 0.0, 0.0, 1.0, 0.0, 0.0, terra.GravitationalParameter);
        controller.SetRailsOrbit(vessel, transfer);
        Assert.Equal(transfer, vessel.Orbit);

        var wrongMu = transfer with { GravitationalParameter = 1.0e12 };
        Assert.Throws<ArgumentException>(() => controller.SetRailsOrbit(vessel, wrongMu));

        controller.SwitchToPhysics(vessel);
        Assert.Throws<InvalidOperationException>(() => controller.SetRailsOrbit(vessel, transfer));
    }

    // Review wf_54df589b-40a findings, tests written before the fixes:
    // NOTE (§30): this pins the SINGLE-CHUNK case (warp 1). For multi-chunk
    // calls the contract is discard-only-the-failing-chunk — pinned at the
    // 100x cap in PhysicsWarpCapTests.
    [Fact]
    public void Advance_IsAtomic_DepletionThrowLeavesClockAndVesselUntouched()
    {
        (_, SimClock clock, SimulationModeController controller, Vessel vessel) = Setup();
        controller.SwitchToPhysics(vessel);
        controller.Advance(1);
        long tickBefore = clock.TickCount;
        Vec3d posBefore = vessel.PhysicsPosition;
        double massBefore = vessel.MassKg;

        // massFlow·dt = 2e8/3000·0.02 ≈ 1333 kg > vessel mass: Step throws.
        vessel.ThrustNewtons = 2e8;
        vessel.ThrustDirection = Vec3d.UnitX;
        Assert.Throws<InvalidOperationException>(() => controller.Advance(1));

        Assert.Equal(tickBefore, clock.TickCount);       // clock NOT advanced
        Assert.Equal(posBefore, vessel.PhysicsPosition); // vessel NOT half-stepped
        Assert.Equal(massBefore, vessel.MassKg);
    }

    [Fact]
    public void Integrator_RejectsStateAtParentCenter_InsteadOfSilentNaN()
    {
        var state = new PhysicsIntegrator.PhysicsState(Vec3d.Zero, new Vec3d(1.0, 0.0, 0.0), 1000.0);
        Assert.Throws<InvalidOperationException>(() =>
            PhysicsIntegrator.Step(state, 3.986e14, Vec3d.UnitX, 0.0, 3000.0, 0.02));
    }

    [Fact]
    public void SoiRadius_MatchesLaplaceFormula()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        // Luna: a·(μ/μ_parent)^0.4 = 3.844e8 · (4.9048695e12/3.986004418e14)^0.4 ≈ 6.62e7 m.
        AssertRelative(6.62e7, system["Luna"].SoiRadius, 0.01, "Luna SOI");
        Assert.True(double.IsPositiveInfinity(system.Root.SoiRadius));
    }
}
