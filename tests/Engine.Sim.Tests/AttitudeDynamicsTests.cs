using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 10 acceptance (a), (b), (d), (g): the rotational dynamics themselves,
/// at the integrator level. Reference values from
/// tools/make_attitude_reference.py (stdlib Python — no SciPy on this machine).
/// </summary>
public class AttitudeDynamicsTests
{
    private const double Mu = 3.986004418e14;
    private const double Dt = 0.02;

    private static readonly Vec3d Position = new(6.778e6, 0.0, 0.0);
    private static readonly Vec3d Velocity = new(0.0, 7669.0, 0.0);

    private static PhysicsIntegrator.RigidState Start(in QuatD orientation, in Vec3d omega) =>
        new(new PhysicsIntegrator.PhysicsState(Position, Velocity, 2000.0), orientation, omega);

    private static PhysicsIntegrator.RigidProperties Body(
        in InertiaTensor inertia, in Vec3d com = default,
        ReadOnlySpan<Thruster> thrusters = default, in Vec3d controlTorque = default,
        in Vec3d? centerOfPressure = null) =>
        new(inertia, com, thrusters, controlTorque, centerOfPressure);

    /// <summary>Componentwise absolute-tolerance vector comparison. Sim tests
    /// keep their own helpers (Engine.Core.Tests' AssertMore is internal to
    /// that assembly).</summary>
    private static void AssertVec(in Vec3d expected, in Vec3d actual, double tolerance)
    {
        Assert.True(
            Math.Abs(expected.X - actual.X) <= tolerance &&
            Math.Abs(expected.Y - actual.Y) <= tolerance &&
            Math.Abs(expected.Z - actual.Z) <= tolerance,
            $"Expected {expected} but got {actual} (tolerance {tolerance})");
    }

    private static PhysicsIntegrator.RigidState Run(
        PhysicsIntegrator.RigidState state, in PhysicsIntegrator.RigidProperties body,
        int steps, double dt = Dt)
    {
        for (int i = 0; i < steps; i++)
            state = PhysicsIntegrator.Step(
                state, Mu, body, Vec3d.UnitX, 0.0, 3000.0, null, dt);
        return state;
    }

    // ---- (a) torque-free symmetric body ---------------------------------

    [Fact]
    public void AcceptanceA_TorqueFreeSymmetric_OmegaIsConstant_AndOrientationAdvancesAtOmega()
    {
        // A sphere: every axis is principal, so omega is rigorously constant
        // and the orientation is a pure rotation about it at rate |omega|.
        var inertia = InertiaTensor.FromPrincipalMoments(500.0, 500.0, 500.0);
        var omega = new Vec3d(0.0, 0.35, 0.0);
        const int steps = 5000;   // 100 s

        PhysicsIntegrator.RigidState end = Run(Start(QuatD.Identity, omega), Body(inertia), steps);

        AssertVec(omega, end.AngularVelocityBody, 1e-18);

        QuatD exact = QuatD.FromAxisAngle(Vec3d.UnitY, 0.35 * steps * Dt);
        // Same rotation, allowing for the q/-q double cover.
        double dot = Math.Abs(QuatD.Dot(exact, end.Orientation));
        Assert.True(Math.Abs(dot - 1.0) < 1e-12,
            $"orientation drifted from the analytic rotation: |dot| = {dot:R}");
    }

    [Fact]
    public void AcceptanceA_OffAxisSymmetricSpin_StillRotatesAboutTheSameWorldAxis()
    {
        var inertia = InertiaTensor.FromPrincipalMoments(500.0, 500.0, 500.0);
        var axis = new Vec3d(1.0, 2.0, -3.0).Normalized();
        double rate = 0.2;
        PhysicsIntegrator.RigidState end =
            Run(Start(QuatD.Identity, axis * rate), Body(inertia), 2500);

        // The body axis the spin is about must be unmoved by the rotation.
        AssertVec(axis, end.Orientation.Rotate(axis), 1e-12);
        AssertVec(axis * rate, end.AngularVelocityBody, 1e-15);
    }

    // ---- (b) torque-free asymmetric body --------------------------------

    [Fact]
    public void AcceptanceB_AsymmetricBody_ConservesAngularMomentumAndEnergy()
    {
        // I = diag(1000, 2000, 3000), omega0 = (0.3, 0.7, 0.1), dt = 0.02 —
        // the exact configuration in tools/make_attitude_reference.py.
        var inertia = InertiaTensor.FromPrincipalMoments(1000.0, 2000.0, 3000.0);
        var omega0 = new Vec3d(0.3, 0.7, 0.1);

        double l0 = inertia.Multiply(omega0).Length;
        double e0 = 0.5 * Vec3d.Dot(omega0, inertia.Multiply(omega0));

        PhysicsIntegrator.RigidState end =
            Run(Start(QuatD.Identity, omega0), Body(inertia), 180_000);   // 1 hour

        Vec3d omega = end.AngularVelocityBody;
        double l = inertia.Multiply(omega).Length;
        double e = 0.5 * Vec3d.Dot(omega, inertia.Multiply(omega));

        // Threshold documented in PRECISION.md §39; the offline RK4 drifts
        // 2.561e-10 (|L|) and 4.840e-10 (E) over the same hour, so 1e-9 is the
        // honest bound for "this integrator conserves as well as RK4 can".
        Assert.True(Math.Abs(l - l0) / l0 < 1e-9, $"|L| drift {Math.Abs(l - l0) / l0:e3}");
        Assert.True(Math.Abs(e - e0) / e0 < 1e-9, $"E drift {Math.Abs(e - e0) / e0:e3}");
    }

    [Fact]
    public void AcceptanceB_AsymmetricBody_MatchesOfflineReferenceTrajectory()
    {
        var inertia = InertiaTensor.FromPrincipalMoments(1000.0, 2000.0, 3000.0);
        var omega0 = new Vec3d(0.3, 0.7, 0.1);

        PhysicsIntegrator.RigidState after60 =
            Run(Start(QuatD.Identity, omega0), Body(inertia), 3000);

        // tools/make_attitude_reference.py, t = 60 s. Not bit-identical by
        // construction: the reference divides by the principal moments while
        // InertiaTensor.Solve forms a cofactor inverse, so the two agree to
        // rounding, not to the bit.
        var expected = new Vec3d(
            0.24532323770882125, -0.7209830157769889, 0.007820719478401059);
        AssertVec(expected, after60.AngularVelocityBody, 1e-12);
    }

    [Fact]
    public void AcceptanceB_DzhanibekovFlip_IsReproduced()
    {
        // The discriminator that catches a wrong Euler equation: spin about the
        // INTERMEDIATE axis is unstable, and omega_y periodically reverses.
        // A sign error, a transposed tensor, or omega in the wrong frame all
        // produce a stable spin here instead.
        var inertia = InertiaTensor.FromPrincipalMoments(1.0, 2.0, 3.0);
        var omega0 = new Vec3d(0.05, 5.0, 0.0);
        const double dt = 0.001;

        PhysicsIntegrator.RigidState state = Start(QuatD.Identity, omega0);
        double? firstFlip = null;
        double? secondFlip = null;
        Vec3d omegaAtFirstFlip = default;
        for (int i = 0; i < 40_000; i++)
        {
            double previous = state.AngularVelocityBody.Y;
            state = Run(state, Body(inertia), 1, dt);
            if (Math.Sign(previous) == Math.Sign(state.AngularVelocityBody.Y))
                continue;
            if (firstFlip is null)
            {
                firstFlip = (i + 1) * dt;
                omegaAtFirstFlip = state.AngularVelocityBody;
            }
            else
            {
                secondFlip = (i + 1) * dt;
                break;
            }
        }

        Assert.NotNull(firstFlip);
        Assert.NotNull(secondFlip);
        // tools/make_attitude_reference.py: 2.076 s and 6.227 s.
        Assert.Equal(2.076, firstFlip!.Value, 0.002);
        Assert.Equal(6.227, secondFlip!.Value, 0.002);

        // The TIMING alone does not pin the sign of ω × (I·ω): the flip is
        // time-symmetric, so a flipped sign still flips, on the same schedule.
        // Mutation testing caught that. What does discriminate is WHERE the
        // spin goes — the handedness of the tumble. Reference at the first
        // flip: (5.000243940404453, −0.007780517249195184, −2.88674785087253).
        Assert.Equal(5.000243940404453, omegaAtFirstFlip.X, 1e-6);
        Assert.Equal(-2.88674785087253, omegaAtFirstFlip.Z, 1e-6);
    }

    [Fact]
    public void StableAxes_DoNotFlip()
    {
        // Control for the test above: the same body spun about its MINOR and
        // MAJOR axes is stable, so a "flip" detector that fires on everything
        // would be caught here.
        var inertia = InertiaTensor.FromPrincipalMoments(1.0, 2.0, 3.0);
        foreach (Vec3d omega0 in new[] { new Vec3d(5.0, 0.05, 0.0), new Vec3d(0.0, 0.05, 5.0) })
        {
            PhysicsIntegrator.RigidState end =
                Run(Start(QuatD.Identity, omega0), Body(inertia), 20_000, 0.001);
            Assert.True(Vec3d.Dot(end.AngularVelocityBody.Normalized(), omega0.Normalized()) > 0.99,
                $"spin about {omega0} should be stable, ended at {end.AngularVelocityBody}");
        }
    }

    // ---- (d) torque geometry --------------------------------------------

    [Fact]
    public void AcceptanceD_ThrustThroughTheCenterOfMass_ProducesExactlyZeroTorque()
    {
        var inertia = InertiaTensor.FromPrincipalMoments(1000.0, 2000.0, 3000.0);
        var com = new Vec3d(0.0, 0.0, 1.5);
        // Mounted exactly AT the centre of mass: the arm is bit-exactly zero,
        // so the cross product is bit-exactly zero — no tolerance needed.
        //
        // The thrust points along −X, NOT along the mount vector. Adversarial
        // review, finding 9: with a −Z thrust the torque was zero even when
        // the centre of mass was ignored entirely (the arm from the ORIGIN,
        // (0,0,1.5), is parallel to a −Z force), so this test proved "arm
        // parallel to force" rather than "arm exactly zero". Off-axis thrust
        // makes the origin arm produce −7500 ŷ, so only a genuinely zero arm
        // passes.
        Thruster[] thrusters = [new Thruster(com, -Vec3d.UnitX, 5000.0, 3000.0, 1.0)];

        PhysicsIntegrator.RigidState end =
            Run(Start(QuatD.Identity, Vec3d.Zero), Body(inertia, com, thrusters), 500);

        Assert.Equal(Vec3d.Zero, end.AngularVelocityBody);
        Assert.Equal(QuatD.Identity, end.Orientation);
    }

    [Fact]
    public void AcceptanceD_OffsetThrust_ProducesExactlyRCrossF()
    {
        var inertia = InertiaTensor.FromPrincipalMoments(1000.0, 2000.0, 3000.0);
        var com = Vec3d.Zero;
        var mount = new Vec3d(0.8, 0.0, -3.0);
        var direction = -Vec3d.UnitZ;
        const double thrust = 5000.0;
        Thruster[] thrusters = [new Thruster(mount, direction, thrust, 3000.0, 1.0)];

        // One step from rest: omega ~= I^-1 tau dt to O(dt^2), so compare the
        // torque the integrator implies against the closed form.
        PhysicsIntegrator.RigidState end =
            Run(Start(QuatD.Identity, Vec3d.Zero), Body(inertia, com, thrusters), 1);

        Vec3d expectedTorque = Vec3d.Cross(mount - com, direction * thrust);
        Vec3d impliedTorque = inertia.Multiply(end.AngularVelocityBody) / Dt;
        AssertVec(expectedTorque, impliedTorque, Math.Abs(expectedTorque.Y) * 1e-9);

        // And the sign is the physical one: +x arm with -z thrust yanks the
        // nose about +y.
        Assert.True(expectedTorque.Y > 0.0);
        Assert.True(end.AngularVelocityBody.Y > 0.0);
    }

    [Fact]
    public void AcceptanceD_ControlTorque_IsAppliedAsGiven_Uncapped()
    {
        // Decision 4: authority limits are game policy. A wildly large torque
        // is integrated, not clamped.
        var inertia = InertiaTensor.FromPrincipalMoments(1000.0, 1000.0, 1000.0);
        var torque = new Vec3d(0.0, 5e6, 0.0);

        PhysicsIntegrator.RigidState end = Run(
            Start(QuatD.Identity, Vec3d.Zero), Body(inertia, controlTorque: torque), 1);

        AssertVec(new Vec3d(0.0, 5e6 / 1000.0 * Dt, 0.0), end.AngularVelocityBody, 1e-9);
    }

    [Fact]
    public void ThrusterForce_IsBodyFixed_SoAttitudeSteersTheBurn()
    {
        // The phase in one test: the same thruster, two orientations, opposite
        // accelerations.
        var inertia = InertiaTensor.FromPrincipalMoments(1000.0, 1000.0, 1000.0);
        Thruster[] thrusters = [new Thruster(Vec3d.Zero, -Vec3d.UnitZ, 5000.0, 3000.0, 1.0)];

        PhysicsIntegrator.RigidState forward =
            Run(Start(QuatD.Identity, Vec3d.Zero), Body(inertia, thrusters: thrusters), 1);
        PhysicsIntegrator.RigidState flipped = Run(
            Start(QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI), Vec3d.Zero),
            Body(inertia, thrusters: thrusters), 1);

        double dvForward = forward.Linear.Velocity.Z - Velocity.Z;
        double dvFlipped = flipped.Linear.Velocity.Z - Velocity.Z;
        Assert.True(dvForward < 0.0);
        Assert.True(dvFlipped > 0.0);
        Assert.Equal(dvForward, -dvFlipped, Math.Abs(dvForward) * 1e-9);
    }

    [Fact]
    public void MassFlow_SumsPerThrusterExhaustVelocities()
    {
        // Decision 5: RCS and a main engine bill propellant at their own Isp.
        var inertia = InertiaTensor.FromPrincipalMoments(1000.0, 1000.0, 1000.0);
        Thruster[] thrusters = [
            new Thruster(Vec3d.Zero, -Vec3d.UnitZ, 6000.0, 3000.0, 1.0),   // main
            new Thruster(Vec3d.Zero, Vec3d.UnitX, 100.0, 800.0, 0.5),      // RCS
        ];

        PhysicsIntegrator.RigidState end =
            Run(Start(QuatD.Identity, Vec3d.Zero), Body(inertia, thrusters: thrusters), 1);

        double expectedFlow = 6000.0 / 3000.0 + 50.0 / 800.0;
        Assert.Equal(2000.0 - expectedFlow * Dt, end.Linear.Mass, 1e-12);
    }

    // ---- (g) quaternion norm --------------------------------------------

    [Fact]
    public void AcceptanceG_QuaternionStaysUnitOverAnHour()
    {
        var inertia = InertiaTensor.FromPrincipalMoments(1000.0, 2000.0, 3000.0);
        var omega0 = new Vec3d(0.3, 0.7, 0.1);

        PhysicsIntegrator.RigidState end =
            Run(Start(QuatD.Identity, omega0), Body(inertia), 180_000);

        double norm = end.Orientation.Length;
        // Renormalized once per completed step, so this is a few ULP, not a
        // drift budget. Threshold in PRECISION.md §39.
        Assert.True(Math.Abs(norm - 1.0) < 1e-12, $"|q| = {norm:R}");
    }

    [Fact]
    public void SingularTensor_ThrowsRatherThanReturningInfinities()
    {
        // A rod of point masses reaching the integrator would mean the
        // chokepoint let it through; fail loudly if it ever does.
        var rod = InertiaTensor.FromPrincipalMoments(0.0, 4500.0, 4500.0);
        Assert.Throws<InvalidOperationException>(() =>
            Run(Start(QuatD.Identity, new Vec3d(0.0, 0.1, 0.0)),
                Body(rod, controlTorque: Vec3d.UnitY), 1));
    }
}
