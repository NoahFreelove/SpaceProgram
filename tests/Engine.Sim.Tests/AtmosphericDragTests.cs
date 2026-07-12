using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 7 acceptance (a), (b), (f-drag): the RK4 drag term with
/// co-rotating wind, against closed forms and an offline reference.</summary>
public class AtmosphericDragTests
{
    private const double Mu = 3.986004418e14;
    private const double BodyRadius = 6.371e6;

    private static readonly AtmosphereModel EarthLike =
        new(SeaLevelDensity: 1.225, ScaleHeight: 8500.0, TopAltitude: 1.4e5, "N2/O2");

    private static readonly Vec3d SiderealOmega =
        Vec3d.UnitY * (2.0 * Math.PI / 86164.0);

    [Fact]
    public void TerminalVelocity_BalancesGravity()
    {
        // Acceptance (a): at v_t = sqrt(2·m·g/(ρ·CdA)), straight-down fall
        // through still air, net force ≈ 0 — one tiny step must leave the
        // speed unchanged to 1e-6 relative. Large scale height keeps the
        // density change over the step below that tolerance.
        var atmosphere = new AtmosphereModel(1.0, 1.0e5, 5.0e5, "test");
        const double cdA = 10.0;
        const double mass = 1000.0;
        double r0 = BodyRadius + 1.0e4;
        double g = Mu / (r0 * r0);
        double rho = atmosphere.DensityAt(1.0e4);
        double vT = Math.Sqrt(2.0 * mass * g / (rho * cdA));

        var drag = new PhysicsIntegrator.DragEnvironment(
            atmosphere, BodyRadius, Vec3d.Zero, cdA);
        var state = new PhysicsIntegrator.PhysicsState(
            new Vec3d(r0, 0.0, 0.0), new Vec3d(-vT, 0.0, 0.0), mass);

        const double dt = 1e-3;
        PhysicsIntegrator.PhysicsState after = PhysicsIntegrator.Step(
            state, Mu, Vec3d.UnitX, 0.0, 3000.0, drag, dt);

        double speedChange = Math.Abs(after.Velocity.Length - vT);
        Assert.True(speedChange <= 1e-6 * vT,
            $"terminal-velocity balance off: |dv| = {speedChange} over dt = {dt}");
    }

    [Fact]
    public void MovingWithTheWind_FeelsNoDragToFirstOrder()
    {
        // Velocity exactly ω × r: the drag force is identically zero at the
        // initial stage; later RK4 stages pick up only the gravity-induced
        // v_rel (~g·dt/2), so one step differs from the vacuum step by a
        // second-order sliver, not by a drag-sized amount.
        const double cdA = 50.0;
        Vec3d position = new(BodyRadius + 5.0e4, 0.0, 0.0);
        Vec3d wind = Vec3d.Cross(SiderealOmega, position);
        var state = new PhysicsIntegrator.PhysicsState(position, wind, 1000.0);
        var drag = new PhysicsIntegrator.DragEnvironment(
            EarthLike, BodyRadius, SiderealOmega, cdA);

        const double dt = 0.02;
        PhysicsIntegrator.PhysicsState withDrag = PhysicsIntegrator.Step(
            state, Mu, Vec3d.UnitX, 0.0, 3000.0, drag, dt);
        PhysicsIntegrator.PhysicsState vacuum = PhysicsIntegrator.Step(
            state, Mu, Vec3d.UnitX, 0.0, 3000.0, dt);

        double difference = (withDrag.Velocity - vacuum.Velocity).Length;
        // A vessel NOT moving with the wind at this altitude/density feels
        // ~0.5·ρ·v²·CdA/m ≈ tens of m/s² — the co-moving one must be many
        // orders below that over one step.
        Assert.True(difference <= 1e-9 * vacuum.Velocity.Length,
            $"co-moving vessel picked up {difference} m/s of drag in one step");
    }

    [Fact]
    public void DragDecay_MatchesOfflineReference()
    {
        // Acceptance (b): 60 s of powered-off reentry (80 km, 7.8 km/s,
        // rotating body) vs SciPy solve_ivp DOP853, rtol=1e-13, atol=1e-9
        // (generated 2026-07-12; same ODE, same constants):
        //   rho0=1.225, H=8500, top=1.4e5, CdA=10, m=1000,
        //   omega = 2*pi/86164 * +Y,
        //   y0 = (R+80e3, 0, 0, 0, 300, -7800).
        var drag = new PhysicsIntegrator.DragEnvironment(
            EarthLike, BodyRadius, SiderealOmega, 10.0);
        var state = new PhysicsIntegrator.PhysicsState(
            new Vec3d(BodyRadius + 8.0e4, 0.0, 0.0),
            new Vec3d(0.0, 300.0, -7800.0), 1000.0);

        const double dt = 0.02;
        for (int i = 0; i < 3000; i++)
            state = PhysicsIntegrator.Step(state, Mu, Vec3d.UnitX, 0.0, 3000.0, drag, dt);

        var referencePosition = new Vec3d(6434844.889762943, 16209.77181477713, -424236.1397381758);
        var referenceVelocity = new Vec3d(-520.3530657232279, 241.90234673796033, -6379.307963425559);

        double positionError = (state.Position - referencePosition).Length / referencePosition.Length;
        double velocityError = (state.Velocity - referenceVelocity).Length / referenceVelocity.Length;
        Assert.True(positionError <= 1e-6, $"position error {positionError}");
        Assert.True(velocityError <= 1e-6, $"velocity error {velocityError}");
        // Sanity: the run actually decelerated (drag did real work).
        Assert.True(state.Velocity.Length < 6500.0);
    }

    [Fact]
    public void VacuumOverload_IsBitIdenticalToPhase4Path()
    {
        // Invariant 9: the Phase 4 signature forwards to the drag overload
        // with null — same inputs must produce bit-identical outputs.
        var state = new PhysicsIntegrator.PhysicsState(
            new Vec3d(7.0e6, 1.0e5, -2.0e6), new Vec3d(100.0, 7400.0, 50.0), 1234.5);
        PhysicsIntegrator.PhysicsState a = PhysicsIntegrator.Step(
            state, Mu, Vec3d.UnitZ, 500.0, 3000.0, 0.02);
        PhysicsIntegrator.PhysicsState b = PhysicsIntegrator.Step(
            state, Mu, Vec3d.UnitZ, 500.0, 3000.0, null, 0.02);
        Assert.Equal(a, b);
    }

    [Fact]
    public void AboveTheTop_DragIsExactlyZero()
    {
        var drag = new PhysicsIntegrator.DragEnvironment(
            EarthLike, BodyRadius, SiderealOmega, 10.0);
        var state = new PhysicsIntegrator.PhysicsState(
            new Vec3d(BodyRadius + 2.0e5, 0.0, 0.0),   // above the 140 km top
            new Vec3d(0.0, 0.0, -7800.0), 1000.0);
        PhysicsIntegrator.PhysicsState withDrag = PhysicsIntegrator.Step(
            state, Mu, Vec3d.UnitX, 0.0, 3000.0, drag, 0.02);
        PhysicsIntegrator.PhysicsState vacuum = PhysicsIntegrator.Step(
            state, Mu, Vec3d.UnitX, 0.0, 3000.0, 0.02);
        Assert.Equal(vacuum, withDrag);
    }
}
