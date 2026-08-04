using System;
using System.Collections.Generic;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13b Task 10 (design record §9.5, addendum B14/B17/B18): the SWEPT
/// debris narrowphase, the linear + angular impulse it applies, and the
/// <c>DebrisImpact</c> event it raises — acceptance pins (i) and (j).
/// </summary>
/// <remarks>
/// <para>
/// Reference values: <c>tools/gen_swept_collision_reference.py</c> (CPython
/// 3.12), captured 2026-08-04. That generator is stdlib-only (house rule —
/// no SciPy/numpy on this machine) and transcribes <c>Vec3d.Dot</c>/
/// <c>Cross</c> and <c>InertiaTensor.Solve</c> in the engine's own
/// association order, so the constants below are bit-reproducible against
/// Engine.Sim rather than merely close.
/// </para>
/// <para>
/// Pin (i) is tested TWICE, deliberately. Once at the geometry level, where
/// the test implements the discrete (endpoint-only) overlap check itself and
/// shows it missing the very intercept the swept test catches; and once end
/// to end through <see cref="SimulationModeController.Advance"/>, against a
/// CONTROL world that runs the identical trajectory with zero collision radii
/// — so every tick-boundary distance a discrete test could ever have sampled
/// is observable, and every one of them is ~120 m against a 2.45 m contact
/// radius.
/// </para>
/// <para>
/// Internals are reached by reflection (house pattern, shared with
/// <see cref="DebrisBroadphaseTests"/>) — no <c>InternalsVisibleTo</c>.
/// </para>
/// </remarks>
public class DebrisCollisionTests
{
    // Same world as DebrisBroadphaseTests: P's SOI is ~3.98e8 m and its
    // PhysicsEntryRadius is 5.1e5 m, so a 1e6 m orbit is inside the SOI and
    // above every forced-entry radius — nothing switches modes on its own.
    // P has no atmosphere, which is what makes the control run below exact:
    // DragArea cannot influence a trajectory around an airless body, so
    // giving the control vessel a zero DragArea (and hence a zero
    // CollisionRadius) changes the collision test and NOTHING else.
    private const string SystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.0e14, "radius": 5.0e5,
              "orbit": { "a": 1.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    private const double Dt = 0.02;

    // ---- reference constants (gen_swept_collision_reference.py) -----------

    private static readonly Vec3d ReferenceVesselStart = new(0.0, 0.0, 0.0);
    private static readonly Vec3d ReferenceVesselEnd = new(140.0, 4.0, -2.0);
    private static readonly Vec3d ReferenceParticleStart = new(120.0, 11.6, -6.8);
    private static readonly Vec3d ReferenceParticleEnd = new(20.0, -8.4, 3.2);
    private static readonly Vec3d ReferenceRelativeVelocity = new(-12000.0, -1200.0, 600.0);

    private const double ReferenceVesselMassKg = 2500.0;
    private const double ReferenceParticleMassKg = 12.0;
    private const double ReferenceVesselDragArea = 12.0;
    private const double ReferenceParticleRadius = 0.5;

    // Ixx Iyy Izz Ixy Ixz Iyz — deliberately non-diagonal.
    private static InertiaTensor ReferenceInertia =>
        InertiaTensor.FromComponents(1200.0, 2500.0, 3100.0, 150.0, -80.0, 60.0);

    private const double ReferenceVesselRadius = 1.9544100476116797;
    private const double ReferenceContactRadius = 2.4544100476116797;
    private const double ReferenceFraction = 0.5;
    private static readonly Vec3d ReferenceSeparation =
        new(0.0, 0.40000000000000036, 0.7999999999999998);
    private const double ReferenceDistance = 0.8944271909999159;
    private const double ReferenceStartDistance = 120.75098343284827;
    private const double ReferenceEndDistance = 120.75098343284829;
    private static readonly Vec3d ReferenceDeltaV =
        new(-57.599999999999994, -5.76, 2.88);
    private static readonly Vec3d ReferenceArm =
        new(-0.0, -0.40000000000000036, -0.7999999999999998);
    private static readonly Vec3d ReferenceLinearImpulse =
        new(-144000.0, -14400.0, 7200.0);
    private static readonly Vec3d ReferenceDeltaOmega =
        new(-5.160092364110877, 45.34872011438036, -17.569764323873663);

    /// <summary>Pin (j)'s tolerance: 1e-12 RELATIVE, compared on the vector as
    /// a whole (never on raw bits — a component that is legitimately 0 has no
    /// relative scale of its own).</summary>
    private const double PinTolerance = 1e-12;

    // ---- geometry-level pins ---------------------------------------------

    [Fact]
    public void SweptClosestApproach_MatchesTheReferenceIntercept()
    {
        bool hit = TrySweptContact(
            ReferenceVesselStart, ReferenceVesselEnd,
            ReferenceParticleStart, ReferenceParticleEnd,
            ReferenceContactRadius, out double fraction, out Vec3d separation);

        Assert.True(hit);
        AssertRelative(ReferenceFraction, fraction, PinTolerance);
        AssertRelative(ReferenceSeparation, separation, PinTolerance);
        AssertRelative(ReferenceDistance, separation.Length, PinTolerance);
    }

    /// <summary>
    /// Pin (i), geometry level: the swept test catches an intercept that a
    /// discrete (endpoint-only) overlap test — implemented right here, so
    /// there is nothing to take on trust — misses by a factor of ~49.
    /// </summary>
    [Fact]
    public void SweptIntercept_IsAHit_WhereTheDiscreteEndpointTestMisses()
    {
        // The discrete test the engine deliberately does NOT use: overlap
        // sampled at the substep's two endpoints only.
        double startDistance = Vec3d.Distance(ReferenceVesselStart, ReferenceParticleStart);
        double endDistance = Vec3d.Distance(ReferenceVesselEnd, ReferenceParticleEnd);
        bool discreteHit = startDistance < ReferenceContactRadius
            || endDistance < ReferenceContactRadius;

        AssertRelative(ReferenceStartDistance, startDistance, PinTolerance);
        AssertRelative(ReferenceEndDistance, endDistance, PinTolerance);
        Assert.False(discreteHit);
        Assert.True(startDistance > 45.0 * ReferenceContactRadius);
        Assert.True(endDistance > 45.0 * ReferenceContactRadius);

        bool sweptHit = TrySweptContact(
            ReferenceVesselStart, ReferenceVesselEnd,
            ReferenceParticleStart, ReferenceParticleEnd,
            ReferenceContactRadius, out _, out Vec3d separation);

        Assert.True(sweptHit);
        Assert.True(separation.Length < ReferenceContactRadius);
    }

    [Fact]
    public void LinearImpulse_MatchesTheReferenceClosedForm()
    {
        Vec3d deltaV = ImpulseDeltaV(
            ReferenceRelativeVelocity, ReferenceParticleMassKg, ReferenceVesselMassKg);
        AssertRelative(ReferenceDeltaV, deltaV, PinTolerance);
    }

    [Fact]
    public void AngularImpulse_MatchesTheReferenceClosedForm()
    {
        TrySweptContact(
            ReferenceVesselStart, ReferenceVesselEnd,
            ReferenceParticleStart, ReferenceParticleEnd,
            ReferenceContactRadius, out _, out Vec3d separation);

        // The arm runs FROM the vessel's centre of mass TO the closest-approach
        // point; the separation the narrowphase reports is (vessel − particle),
        // so the arm is its negation.
        Vec3d arm = -separation;
        AssertRelative(ReferenceArm, arm, PinTolerance);

        Vec3d linearImpulse = ReferenceRelativeVelocity * ReferenceParticleMassKg;
        AssertRelative(ReferenceLinearImpulse, linearImpulse, PinTolerance);

        Vec3d deltaOmega = ImpulseDeltaOmegaBody(ReferenceInertia, arm, linearImpulse);
        AssertRelative(ReferenceDeltaOmega, deltaOmega, PinTolerance);
    }

    /// <summary>The documented degenerate case (PRECISION §46): Δd·Δd == 0 —
    /// parallel motion, or no relative motion at all. Every t is equally
    /// close, so t* is 0 by definition and the distance is |Δp₀|.</summary>
    [Fact]
    public void ParallelMotion_ClampsToZeroAndReportsTheConstantSeparation()
    {
        Vec3d particleStart = new(10.0, 0.0, 0.0);
        Vec3d particleEnd = particleStart + (ReferenceVesselEnd - ReferenceVesselStart);

        bool hit = TrySweptContact(
            ReferenceVesselStart, ReferenceVesselEnd, particleStart, particleEnd,
            ReferenceContactRadius, out double fraction, out Vec3d separation);

        Assert.False(hit);                       // 10 m apart, 2.45 m contact
        Assert.Equal(0.0, fraction);
        Assert.Equal(new Vec3d(-10.0, 0.0, 0.0), separation);
        Assert.Equal(10.0, separation.Length);

        // Same geometry, a contact radius that swallows it: still t* = 0.
        Assert.True(TrySweptContact(
            ReferenceVesselStart, ReferenceVesselEnd, particleStart, particleEnd,
            11.0, out double closeFraction, out _));
        Assert.Equal(0.0, closeFraction);
    }

    /// <summary>B18: one new public member on <see cref="Vessel"/>, derived
    /// from <see cref="Vessel.DragArea"/> as sqrt(A/π) — the radius of a disc
    /// of that area.</summary>
    [Fact]
    public void CollisionRadius_IsDerivedFromDragArea()
    {
        (StarSystem system, _, SimulationModeController vessels, _) = NewWorld();
        CelestialBody parent = system["P"];
        var vessel = new Vessel("V", parent, Circular(parent, 1.0e6), ReferenceVesselMassKg);
        vessels.Register(vessel);

        Assert.Equal(0.0, vessel.CollisionRadius);        // no drag area, no extent

        vessel.DragArea = ReferenceVesselDragArea;
        AssertRelative(ReferenceVesselRadius, vessel.CollisionRadius, PinTolerance);
        AssertRelative(ReferenceVesselDragArea, Math.PI * vessel.CollisionRadius * vessel.CollisionRadius,
            PinTolerance);
    }

    // ---- end-to-end pins --------------------------------------------------

    /// <summary>
    /// Pin (i), end to end. The intercept's closest approach falls at 6.5 ticks
    /// — the MIDDLE of the seventh substep — so no tick boundary ever samples
    /// it. The control world runs the identical trajectory with zero collision
    /// radii, which makes every boundary distance a discrete test could have
    /// seen observable; all of them are ~120 m against a 2.45 m contact radius.
    /// </summary>
    [Fact]
    public void InterceptUnderAdvance_FiresAtTheInterceptTick_WhereNoTickBoundarySampleCouldSee()
    {
        InterceptWorld live = NewIntercept(collidable: true);
        InterceptWorld control = NewIntercept(collidable: false);

        var boundaryDistances = new List<double>
        {
            Vec3d.Distance(control.Vessel.PhysicsPosition, control.Particle.PhysicsPosition),
        };
        int hitTick = -1;
        for (int tick = 1; tick <= 10; tick++)
        {
            live.Vessels.Advance(1);
            control.Vessels.Advance(1);
            boundaryDistances.Add(
                Vec3d.Distance(control.Vessel.PhysicsPosition, control.Particle.PhysicsPosition));
            if (hitTick < 0 && live.Impacts.Count > 0)
                hitTick = tick;
        }

        Assert.Single(live.Impacts);
        Assert.Equal(7, hitTick);
        Assert.Empty(control.Impacts);

        double contact = live.Vessel.CollisionRadius + ReferenceParticleRadius;
        AssertRelative(ReferenceContactRadius, contact, PinTolerance);
        foreach (double distance in boundaryDistances)
            Assert.True(distance > 40.0 * contact,
                $"A tick-boundary sample was {distance} m away — close enough for a " +
                $"discrete test to have caught it, which would make this pin vacuous.");
    }

    /// <summary>Pin (j), end to end: the vessel's post-hit linear AND angular
    /// state match the closed form recomputed from the event's own reported
    /// numbers, to 1e-12 relative. The control world supplies the
    /// counterfactual — the same vessel, same tick, no impulse — so the
    /// OBSERVED Δv is a measurement, not an inference.</summary>
    [Fact]
    public void DebrisImpact_AppliesLinearAndAngularImpulseMatchingTheClosedForm()
    {
        InterceptWorld live = NewIntercept(collidable: true);
        InterceptWorld control = NewIntercept(collidable: false);
        for (int tick = 1; tick <= 6; tick++)
        {
            live.Vessels.Advance(1);
            control.Vessels.Advance(1);
        }
        // The seventh substep's window, read off the CONTROL world — whose
        // trajectory is bit-identical to the live one right through the hit
        // (the impulse lands on the velocity AFTER this substep's RK4, so
        // neither endpoint moves). This is what makes the checks below
        // independent: every expected value is recomputed from positions the
        // engine never labelled, not from the numbers the event reports.
        Vec3d vesselStart = control.Vessel.PhysicsPosition;
        Vec3d particleStart = control.Particle.PhysicsPosition;
        live.Vessels.Advance(1);
        control.Vessels.Advance(1);
        Vec3d vesselEnd = control.Vessel.PhysicsPosition;
        Vec3d particleEnd = control.Particle.PhysicsPosition;
        Assert.Equal(vesselEnd, live.Vessel.PhysicsPosition);

        // The closed form, spelled out here rather than borrowed.
        Vec3d relativeStart = vesselStart - particleStart;
        Vec3d relativeMotion = (vesselEnd - vesselStart) - (particleEnd - particleStart);
        double fraction = Math.Clamp(
            -Vec3d.Dot(relativeStart, relativeMotion)
                / Vec3d.Dot(relativeMotion, relativeMotion), 0.0, 1.0);
        Vec3d separation = relativeStart + relativeMotion * fraction;
        Vec3d armInertial = -separation;
        Assert.True(separation.Length < ReferenceContactRadius);
        Assert.InRange(fraction, 0.4, 0.6);   // mid-substep, as constructed

        DebrisImpactEventArgs args = Assert.Single(live.Impacts);
        Assert.Same(live.Vessel, args.Vessel);
        Assert.Equal(live.Particle.Id, args.ParticleId);
        Assert.Equal(live.Field.Id, args.FieldId);
        Assert.Equal(ReferenceParticleMassKg, args.ParticleMassKg);
        Assert.Equal(args.RelativeVelocity.Length, args.ImpactSpeed);
        // ~12 km/s, the regime the swept test exists for. Loose on purpose:
        // the pair falls through P's gravity for seven substeps before they
        // meet, so the closing speed at impact is a couple of centimetres per
        // second off the value they set out with. That drift is the physics,
        // not the pin — pin (j) below is exact at 1e-12 because it compares
        // the impulse against the velocity the event ITSELF reports.
        AssertRelative(ReferenceRelativeVelocity.Length, args.ImpactSpeed, 1e-4);

        // The reported relative velocity is the particle's minus the vessel's
        // at the end of the hit substep — checked against the control, not
        // taken on trust, because everything below is derived from it.
        AssertRelative(
            control.Particle.PhysicsVelocity - control.Vessel.PhysicsVelocity,
            args.RelativeVelocity, PinTolerance);

        // Linear: Δv = m_d·v_rel/m_v.
        Vec3d observedDeltaV = live.Vessel.PhysicsVelocity - control.Vessel.PhysicsVelocity;
        Vec3d expectedDeltaV =
            args.RelativeVelocity * (args.ParticleMassKg / live.Vessel.MassKg);
        AssertRelative(expectedDeltaV, observedDeltaV, PinTolerance);

        // A non-identity pose and a non-zero COM were deliberately set, so the
        // body frame is genuinely different from the parent's inertial frame.
        Assert.NotEqual(QuatD.Identity, live.Vessel.Orientation);
        Assert.NotEqual(Vec3d.Zero, live.Vessel.CenterOfMass);
        QuatD toBody = live.Vessel.Orientation.Conjugate();

        // The reported impact point is the closest-approach point ROTATED into
        // the body frame and offset from the body-frame origin. Derived from
        // the control geometry above, so an engine that forgot either step
        // fails here rather than reporting a self-consistently wrong point.
        Vec3d expectedImpactPointBody =
            live.Vessel.CenterOfMass + toBody.Rotate(armInertial);
        AssertRelative(expectedImpactPointBody, args.ImpactPointBody, PinTolerance);

        // Angular: Δω = I⁻¹(r × m_d·v_rel), everything in the BODY frame. The
        // control never spun, and the live vessel's ω was zero until the hit,
        // so its whole angular velocity IS the impulse.
        Assert.Equal(Vec3d.Zero, control.Vessel.AngularVelocityBody);
        InertiaTensor inertia = live.Vessel.Inertia!.Value;
        Vec3d armBody = toBody.Rotate(armInertial);
        Vec3d expectedDeltaOmega = inertia.Solve(Vec3d.Cross(
            armBody, toBody.Rotate(args.RelativeVelocity * args.ParticleMassKg)));
        AssertRelative(expectedDeltaOmega, live.Vessel.AngularVelocityBody, PinTolerance);

        // The arm is the closest-approach geometry, not a nominal offset: it
        // is under a metre, and it is not the COM.
        Assert.True(armBody.Length < ReferenceContactRadius);
        Assert.NotEqual(Vec3d.Zero, armBody);
    }

    [Fact]
    public void ConsumedParticle_IsGoneFromItsFieldAfterTheChunkThatHitIt()
    {
        InterceptWorld live = NewIntercept(collidable: true);
        for (int tick = 1; tick <= 6; tick++)
            live.Vessels.Advance(1);

        Assert.Empty(live.Impacts);
        Assert.Single(live.Field.Particles);
        Assert.False(live.Particle.Consumed);

        live.Vessels.Advance(1);

        Assert.Single(live.Impacts);
        Assert.True(live.Particle.Consumed);
        Assert.Empty(live.Field.Particles);
        Assert.Equal(0, PhysicsParticleCount(live.Field));

        // And nothing fires twice for a particle that no longer exists.
        for (int tick = 1; tick <= 5; tick++)
            live.Vessels.Advance(1);
        Assert.Single(live.Impacts);
    }

    /// <summary>B14: a vessel with no inertia tensor takes the linear impulse
    /// and no angular one — attitude is not simulated for it at all
    /// (Phase 10 decision 8), so there is nothing to torque.</summary>
    [Fact]
    public void VesselWithoutInertia_TakesTheLinearImpulseOnly()
    {
        InterceptWorld live = NewIntercept(collidable: true, rigid: false);
        InterceptWorld control = NewIntercept(collidable: false, rigid: false);
        for (int tick = 1; tick <= 7; tick++)
        {
            live.Vessels.Advance(1);
            control.Vessels.Advance(1);
        }

        DebrisImpactEventArgs args = Assert.Single(live.Impacts);
        Assert.Null(live.Vessel.Inertia);
        Assert.Equal(Vec3d.Zero, live.Vessel.AngularVelocityBody);
        Assert.Equal(QuatD.Identity, live.Vessel.Orientation);

        Vec3d observedDeltaV = live.Vessel.PhysicsVelocity - control.Vessel.PhysicsVelocity;
        Vec3d expectedDeltaV =
            args.RelativeVelocity * (args.ParticleMassKg / live.Vessel.MassKg);
        AssertRelative(expectedDeltaV, observedDeltaV, PinTolerance);

        // With no pose and no COM offset the impact point IS the arm, in the
        // parent's frame — the identity case of the body-frame rotation.
        Assert.Equal(Vec3d.Zero, live.Vessel.CenterOfMass);
        Assert.True(args.ImpactPointBody.Length < ReferenceContactRadius);
    }

    /// <summary>Invariant 6: the hit is a property of the trajectory, not of
    /// how the caller chunked the clock. Eight ticks as eight 1x calls and as
    /// two 4x calls produce the same impact, bit for bit — the impulse lands
    /// on the same substep either way, because the substep length never
    /// changes.</summary>
    [Fact]
    public void SameInterceptAtDifferentWarps_ProducesTheIdenticalImpact()
    {
        InterceptWorld oneTick = NewIntercept(collidable: true);
        for (int i = 0; i < 8; i++)
            oneTick.Vessels.Advance(1);
        InterceptWorld fourTick = NewIntercept(collidable: true);
        for (int i = 0; i < 2; i++)
            fourTick.Vessels.Advance(4);

        DebrisImpactEventArgs slow = Assert.Single(oneTick.Impacts);
        DebrisImpactEventArgs fast = Assert.Single(fourTick.Impacts);
        Assert.Equal(slow.ParticleId, fast.ParticleId);
        Assert.Equal(slow.FieldId, fast.FieldId);
        Assert.Equal(slow.ParticleMassKg, fast.ParticleMassKg);
        Assert.Equal(slow.ImpactSpeed, fast.ImpactSpeed);
        Assert.Equal(slow.RelativeVelocity, fast.RelativeVelocity);
        Assert.Equal(slow.ImpactPointBody, fast.ImpactPointBody);
        Assert.Equal(oneTick.Vessel.PhysicsVelocity, fourTick.Vessel.PhysicsVelocity);
        Assert.Equal(oneTick.Vessel.AngularVelocityBody, fourTick.Vessel.AngularVelocityBody);
        Assert.Empty(fourTick.Field.Particles);
    }

    /// <summary>Anti-vacuity: the same intercept, passed 4.47 m wide of the
    /// vessel instead of 0.89 m, fires nothing. Without this a narrowphase
    /// that reported a hit for every bubble particle would pass every test
    /// above.</summary>
    [Fact]
    public void InterceptOutsideTheContactRadius_FiresNothing()
    {
        InterceptWorld live = NewIntercept(collidable: true, missScale: 5.0);
        for (int tick = 1; tick <= 12; tick++)
            live.Vessels.Advance(1);

        Assert.Empty(live.Impacts);
        Assert.Single(live.Field.Particles);
        Assert.False(live.Particle.Consumed);
        Assert.Equal(Vec3d.Zero, live.Vessel.AngularVelocityBody);
    }

    // ---- world construction ----------------------------------------------

    private sealed record InterceptWorld(
        StarSystem System, SimClock Clock, SimulationModeController Vessels,
        BodyStateController Bodies, Vessel Vessel, DebrisField Field,
        DebrisParticle Particle, List<DebrisImpactEventArgs> Impacts);

    /// <summary>
    /// One vessel in PHYSICS at a 1e6 m circular orbit and one PHYSICS debris
    /// particle aimed at it, closing at ~12 km/s. The particle is placed so
    /// that (vessel − particle) starts at −6.5·Δd + n, with Δd the relative
    /// displacement per substep and n a 0.894 m offset PERPENDICULAR to it:
    /// closest approach lands halfway through the seventh substep, at |n|.
    /// </summary>
    /// <param name="collidable">False builds the CONTROL world — zero
    /// collision radii on both sides, so the trajectory is bit-identical and
    /// nothing can ever hit.</param>
    /// <param name="rigid">False leaves the vessel without an inertia tensor
    /// (no attitude at all, Phase 10 decision 8).</param>
    /// <param name="missScale">Multiplier on the perpendicular offset — 1.0
    /// hits, 5.0 passes wide.</param>
    private static InterceptWorld NewIntercept(
        bool collidable, bool rigid = true, double missScale = 1.0)
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
         BodyStateController bodies) = NewWorld();
        CelestialBody parent = system["P"];

        var vessel = new Vessel("V", parent, Circular(parent, 1.0e6), ReferenceVesselMassKg);
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);
        vessel.DragArea = collidable ? ReferenceVesselDragArea : 0.0;
        if (rigid)
        {
            vessels.SetMassProperties(vessel, new MassProperties(
                ReferenceVesselMassKg, new Vec3d(0.3, -0.2, 0.1), ReferenceInertia));
            vessels.SetAttitude(
                vessel,
                QuatD.FromAxisAngle(new Vec3d(0.3, -0.5, 0.8).Normalized(), 0.7),
                Vec3d.Zero);
        }

        DebrisParticle particle = NewParticle(
            0, parent, Circular(parent, 1.0e6), massKg: ReferenceParticleMassKg,
            radiusMeters: collidable ? ReferenceParticleRadius : 0.0);
        DebrisField field = InjectField(bodies, 1, parent, [particle]);

        // Δd — the per-substep relative displacement of vessel MINUS particle —
        // is exactly the reference intercept's, so the geometry the engine sees
        // is the generator's geometry translated into orbit.
        Vec3d relativeDisplacement = -ReferenceRelativeVelocity * Dt;
        Vec3d perpendicular = new Vec3d(0.0, 0.4, 0.8) * missScale;
        Vec3d startSeparation = relativeDisplacement * -6.5 + perpendicular;
        PromoteParticle(field, particle, new OrbitalState(
            vessel.PhysicsPosition - startSeparation,
            vessel.PhysicsVelocity + ReferenceRelativeVelocity));

        var impacts = new List<DebrisImpactEventArgs>();
        vessels.DebrisImpact += impacts.Add;
        return new InterceptWorld(
            system, clock, vessels, bodies, vessel, field, particle, impacts);
    }

    private static (StarSystem System, SimClock Clock, SimulationModeController Vessels,
        BodyStateController Controller) NewWorld()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(Dt);
        var vessels = new SimulationModeController(clock);
        // BodyStateController's constructor is what calls AttachDebrisSource.
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        return (system, clock, vessels, controller);
    }

    private static OrbitalElements Circular(CelestialBody parent, double radius) =>
        new(radius, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, parent.GravitationalParameter);

    // ---- assertions -------------------------------------------------------

    /// <summary>Relative comparison on the VECTOR, not component by component:
    /// a component that is legitimately zero has no relative scale of its own,
    /// and pin (j) is a statement about the impulse, which is a vector. No
    /// bit-level comparison anywhere (pin (j), "BitConverter-free").</summary>
    private static void AssertRelative(in Vec3d expected, in Vec3d actual, double tolerance)
    {
        double scale = Math.Max(expected.Length, actual.Length);
        double error = (expected - actual).Length;
        Assert.True(error <= tolerance * Math.Max(scale, double.Epsilon),
            $"Expected {expected} but got {actual} — error {error}, " +
            $"relative {(scale > 0.0 ? error / scale : 0.0)} > {tolerance}.");
    }

    private static void AssertRelative(double expected, double actual, double tolerance)
    {
        double scale = Math.Max(Math.Abs(expected), Math.Abs(actual));
        double error = Math.Abs(expected - actual);
        Assert.True(error <= tolerance * Math.Max(scale, double.Epsilon),
            $"Expected {expected:R} but got {actual:R} — error {error:R}, " +
            $"relative {(scale > 0.0 ? error / scale : 0.0):R} > {tolerance:R}.");
    }

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) --------

    private static bool TrySweptContact(
        in Vec3d vesselStart, in Vec3d vesselEnd,
        in Vec3d particleStart, in Vec3d particleEnd, double contactRadius,
        out double fraction, out Vec3d separation)
    {
        MethodInfo method = typeof(SimulationModeController).GetMethod(
            "TrySweptContact", BindingFlags.NonPublic | BindingFlags.Static, null,
            [typeof(Vec3d).MakeByRefType(), typeof(Vec3d).MakeByRefType(),
             typeof(Vec3d).MakeByRefType(), typeof(Vec3d).MakeByRefType(),
             typeof(double), typeof(double).MakeByRefType(), typeof(Vec3d).MakeByRefType()],
            null)
            ?? throw new InvalidOperationException("TrySweptContact not found.");
        object[] arguments =
        [
            vesselStart, vesselEnd, particleStart, particleEnd, contactRadius,
            0.0, Vec3d.Zero,
        ];
        bool hit = (bool)method.Invoke(null, arguments)!;
        fraction = (double)arguments[5];
        separation = (Vec3d)arguments[6];
        return hit;
    }

    private static Vec3d ImpulseDeltaV(
        in Vec3d relativeVelocity, double particleMassKg, double vesselMassKg)
    {
        MethodInfo method = typeof(SimulationModeController).GetMethod(
            "ImpulseDeltaV", BindingFlags.NonPublic | BindingFlags.Static, null,
            [typeof(Vec3d).MakeByRefType(), typeof(double), typeof(double)], null)
            ?? throw new InvalidOperationException("ImpulseDeltaV not found.");
        return (Vec3d)method.Invoke(
            null, [relativeVelocity, particleMassKg, vesselMassKg])!;
    }

    private static Vec3d ImpulseDeltaOmegaBody(
        in InertiaTensor inertia, in Vec3d armBody, in Vec3d linearImpulseBody)
    {
        MethodInfo method = typeof(SimulationModeController).GetMethod(
            "ImpulseDeltaOmegaBody", BindingFlags.NonPublic | BindingFlags.Static, null,
            [typeof(InertiaTensor).MakeByRefType(), typeof(Vec3d).MakeByRefType(),
             typeof(Vec3d).MakeByRefType()], null)
            ?? throw new InvalidOperationException("ImpulseDeltaOmegaBody not found.");
        return (Vec3d)method.Invoke(null, [inertia, armBody, linearImpulseBody])!;
    }

    private static DebrisParticle NewParticle(
        int id, CelestialBody parent, in OrbitalElements orbit,
        double massKg, double radiusMeters, double dragArea = 0.0)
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

    private static int PhysicsParticleCount(DebrisField field)
    {
        PropertyInfo property = typeof(DebrisField).GetProperty(
            "PhysicsParticleCountInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("PhysicsParticleCountInternal not found.");
        return (int)property.GetValue(field)!;
    }
}
