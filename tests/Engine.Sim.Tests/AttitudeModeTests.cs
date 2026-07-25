using System;
using System.Collections.Generic;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 10 acceptance (e), (f), (i), (j), (k) plus the chokepoint's refusals:
/// attitude as it behaves through the mode controller, across warp, and through
/// save/load. Design record: docs/PROPOSAL-PHASE-10-ATTITUDE.md.
/// </summary>
public class AttitudeModeTests
{
    private const string SystemJson = """
        {
          "name": "Helios", "mu": 1.32712440018e20, "radius": 6.96e8,
          "children": [
            {
              "name": "Terra", "mu": 3.986004418e14, "radius": 6.371e6,
              "rotation": { "period": 86164.0905, "epochAngle": 0.0,
                            "axis": [0.0, 1.0, 0.0], "epoch": 0.0 },
              "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                              "topAltitude": 1.4e5, "composition": "N2/O2" },
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0,
                         "raan": 0.0, "argPe": 1.79, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 }
            }
          ]
        }
        """;

    /// <summary>A 3 m x 12 m stack: a genuinely asymmetric, invertible tensor.</summary>
    private static MassProperties Stack(double massKg = 2000.0) =>
        new(massKg, new Vec3d(0.0, 0.0, 0.5),
            InertiaTensor.FromPrincipalMoments(24_000.0, 24_000.0, 2_250.0));

    private static (StarSystem System, SimClock Clock, SimulationModeController Controller)
        Setup(double fixedDt = 0.02)
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(fixedDt);
        return (system, clock, new SimulationModeController(clock));
    }

    private static Vessel Orbiting(
        StarSystem system, SimulationModeController controller, double altitude = 4.0e5)
    {
        CelestialBody terra = system["Terra"];
        var orbit = new OrbitalElements(
            terra.Radius + altitude, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
            terra.GravitationalParameter);
        var vessel = new Vessel("Ares", terra, orbit);
        controller.Register(vessel);
        return vessel;
    }

    // ---- (e) mass-property changes --------------------------------------

    [Fact]
    public void AcceptanceE_SetMassProperties_ChangesTheNextStepOnly()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        controller.SwitchToPhysics(vessel);
        controller.SetAttitude(vessel, QuatD.Identity, Vec3d.Zero);
        vessel.ControlTorque = new Vec3d(0.0, 1200.0, 0.0);

        controller.Advance(1);
        double omegaStiff = vessel.AngularVelocityBody.Y;

        // Same torque, a tenth of the inertia: ten times the response.
        controller.SetMassProperties(vessel, new MassProperties(
            2000.0, new Vec3d(0.0, 0.0, 0.5),
            InertiaTensor.FromPrincipalMoments(2_400.0, 2_400.0, 2_250.0)));
        double before = vessel.AngularVelocityBody.Y;
        controller.Advance(1);
        double delta = vessel.AngularVelocityBody.Y - before;

        Assert.Equal(10.0, delta / omegaStiff, 1e-6);
    }

    [Fact]
    public void AcceptanceE_DepletionNeverScalesTheTensor()
    {
        // Ratified decision 1, with its cost stated: burn off most of the mass
        // and the tensor is EXACTLY what the game last set.
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        controller.SwitchToPhysics(vessel);
        controller.SetThrusters(vessel, [
            new Thruster(new Vec3d(0.0, 0.0, 6.0), -Vec3d.UnitZ, 20_000.0, 3000.0, 1.0),
        ]);
        InertiaTensor before = vessel.Inertia!.Value;

        for (int i = 0; i < 1200; i++)   // 4800 ticks = 96 s at 6.67 kg/s
            controller.Advance(4);

        Assert.True(vessel.MassKg < 1500.0, $"expected a real burn, mass = {vessel.MassKg}");
        Assert.Equal(before, vessel.Inertia!.Value);
        Assert.Equal(new Vec3d(0.0, 0.0, 0.5), vessel.CenterOfMass);
    }

    [Fact]
    public void AcceptanceE_ThrusterArmTracksTheLiveCenterOfMass()
    {
        // The whole point of decision 1's cost: when the game DOES update the
        // centre of mass, the arm moves with it and the torque changes sign.
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        controller.SwitchToPhysics(vessel);
        controller.SetThrusters(vessel, [
            new Thruster(new Vec3d(1.0, 0.0, -6.0), -Vec3d.UnitZ, 20_000.0, 3000.0, 1.0),
        ]);

        controller.Advance(1);
        double torqueSign = Math.Sign(vessel.AngularVelocityBody.Y);

        // Move the centre of mass PAST the mount in x: the arm flips.
        controller.SetAttitude(vessel, QuatD.Identity, Vec3d.Zero);
        controller.SetMassProperties(vessel, new MassProperties(
            vessel.MassKg, new Vec3d(2.0, 0.0, 0.5), vessel.Inertia));
        controller.Advance(1);

        Assert.Equal(-torqueSign, Math.Sign(vessel.AngularVelocityBody.Y));
    }

    // ---- (f) determinism and save/load ----------------------------------

    [Fact]
    public void AcceptanceF_ScriptedAttitudeScenario_IsBitIdenticalAcrossRuns()
    {
        static (QuatD Orientation, Vec3d Omega, Vec3d Position) RunOnce()
        {
            (StarSystem system, _, SimulationModeController controller) = Setup();
            Vessel vessel = Orbiting(system, controller);
            controller.SetMassProperties(vessel, Stack());
            controller.SwitchToPhysics(vessel);
            controller.SetAttitude(vessel, QuatD.FromYawPitchRoll(0.3, -0.2, 1.1), new Vec3d(0.01, -0.02, 0.03));
            controller.SetThrusters(vessel, [
                new Thruster(new Vec3d(0.6, 0.0, -6.0), -Vec3d.UnitZ, 15_000.0, 3000.0, 0.0),
                new Thruster(new Vec3d(0.0, 1.5, 0.0), Vec3d.UnitX, 400.0, 900.0, 0.0),
            ]);

            for (int tick = 0; tick < 200; tick++)
            {
                vessel.SetThrottle(0, tick is >= 20 and < 120 ? 1.0 : 0.0);
                vessel.SetThrottle(1, tick % 7 == 0 ? 0.5 : 0.0);
                vessel.ControlTorque = new Vec3d(0.0, tick % 11 == 0 ? 250.0 : 0.0, 0.0);
                controller.Advance(4);
            }
            return (vessel.Orientation, vessel.AngularVelocityBody, vessel.PhysicsPosition);
        }

        var a = RunOnce();
        var b = RunOnce();
        Assert.Equal(a.Orientation, b.Orientation);
        Assert.Equal(a.Omega, b.Omega);
        Assert.Equal(a.Position, b.Position);
    }

    [Fact]
    public void AcceptanceF_SaveLoadSave_ByteIdentical_WithSpinningRailsAndLandedVessels()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();

        Vessel spinning = Orbiting(system, controller, 4.0e5);
        controller.SetMassProperties(spinning, Stack());
        controller.SwitchToPhysics(spinning);
        controller.SetAttitude(spinning, QuatD.FromYawPitchRoll(0.4, 0.9, -1.2), new Vec3d(0.05, -0.11, 0.02));
        controller.SetThrusters(spinning, [
            new Thruster(new Vec3d(0.7, 0.0, -6.0), -Vec3d.UnitZ, 15_000.0, 3000.0, 0.25),
        ]);
        spinning.CenterOfPressure = new Vec3d(0.0, 0.0, -2.0);
        spinning.ControlTorque = new Vec3d(1.0, -2.0, 3.0);

        Vessel frozen = new("Rails", system["Terra"], new OrbitalElements(
            system["Terra"].Radius + 8.0e5, 0.01, 0.2, 0.3, 0.4, 0.5, 0.0,
            system["Terra"].GravitationalParameter));
        controller.Register(frozen);
        controller.SetMassProperties(frozen, Stack(900.0));
        controller.SetAttitude(frozen, QuatD.FromAxisAngle(Vec3d.UnitZ, 0.77), new Vec3d(0.0, 0.3, 0.0));

        controller.Advance(4);

        string first = SaveGame.Save(system, clock, controller);
        SaveGame.LoadResult loaded = SaveGame.Load(first);
        string second = SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller);
        Assert.Equal(first, second);

        Vessel loadedSpinning = loaded.Controller.Vessels[0];
        Assert.Equal(spinning.Orientation, loadedSpinning.Orientation);
        Assert.Equal(spinning.AngularVelocityBody, loadedSpinning.AngularVelocityBody);
        Assert.Equal(spinning.CenterOfMass, loadedSpinning.CenterOfMass);
        Assert.Equal(spinning.Inertia, loadedSpinning.Inertia);
        Assert.Equal(spinning.CenterOfPressure, loadedSpinning.CenterOfPressure);
        Assert.Equal(spinning.ControlTorque, loadedSpinning.ControlTorque);
        Assert.Equal(spinning.Thrusters.Count, loadedSpinning.Thrusters.Count);
        Assert.Equal(spinning.Thrusters[0], loadedSpinning.Thrusters[0]);

        Vessel loadedFrozen = loaded.Controller.Vessels[1];
        Assert.Equal(frozen.Orientation, loadedFrozen.Orientation);
        Assert.Equal(frozen.AngularVelocityBody, loadedFrozen.AngularVelocityBody);
    }

    [Fact]
    public void AcceptanceF_LoadedVesselPropagatesIdentically()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        controller.SwitchToPhysics(vessel);
        controller.SetAttitude(vessel, QuatD.FromYawPitchRoll(0.2, 0.3, 0.4), new Vec3d(0.02, 0.05, -0.01));
        controller.SetThrusters(vessel, [
            new Thruster(new Vec3d(0.5, 0.0, -6.0), -Vec3d.UnitZ, 12_000.0, 3000.0, 0.6),
        ]);

        SaveGame.LoadResult loaded = SaveGame.Load(SaveGame.Save(system, clock, controller));
        for (int i = 0; i < 50; i++)
        {
            controller.Advance(4);
            loaded.Controller.Advance(4);
        }

        Vessel other = loaded.Controller.Vessels[0];
        Assert.Equal(vessel.Orientation, other.Orientation);
        Assert.Equal(vessel.AngularVelocityBody, other.AngularVelocityBody);
        Assert.Equal(vessel.PhysicsPosition, other.PhysicsPosition);
        Assert.Equal(vessel.MassKg, other.MassKg);
    }

    [Fact]
    public void PreviousSchemaIsRejected()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        string json = SaveGame.Save(system, clock, controller);

        Assert.Contains("\"Version\": 6", json);
        string asV5 = json.Replace("\"Version\": 6", "\"Version\": 5");
        Assert.Throws<System.IO.InvalidDataException>(() => SaveGame.Load(asV5));
    }

    // ---- (i) round-7 interaction ----------------------------------------

    [Fact]
    public void AcceptanceI_ThrusterBurnOnRails_ForcesPhysics()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        // Mount while on RAILS, throttle closed: no switch yet.
        controller.SetThrusters(vessel, [
            new Thruster(Vec3d.Zero, -Vec3d.UnitZ, 15_000.0, 3000.0, 0.0),
        ]);
        controller.Advance(1);
        Assert.Equal(VesselMode.Rails, vessel.Mode);

        // Open it: rails cannot represent a burn, whichever path commands it.
        vessel.SetThrottle(0, 0.4);
        Assert.Equal(6000.0, vessel.CommandedThrustNewtons);
        controller.Advance(1);
        Assert.Equal(VesselMode.Physics, vessel.Mode);
    }

    [Fact]
    public void AcceptanceI_ThrusterBurn_BlocksTheAutomaticReturnToRails()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        // Well above Terra's exit radius (1.1 x the 140 km atmosphere top), so
        // altitude alone would allow the return.
        Vessel vessel = Orbiting(system, controller, 1.5e6);
        controller.SetMassProperties(vessel, Stack());
        controller.SetThrusters(vessel, [
            new Thruster(Vec3d.Zero, -Vec3d.UnitZ, 15_000.0, 3000.0, 0.0),
        ]);
        // Let the ENGINE take it to physics via the thrust trigger: an explicit
        // SwitchToPhysics would clear ModeIsEngineManaged and the engine would
        // never take it back (round 7, §38).
        vessel.SetThrottle(0, 1.0);
        for (int i = 0; i < 50; i++)
            controller.Advance(4);
        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.True(vessel.ModeIsEngineManaged);

        vessel.SetThrottle(0, 0.0);
        Assert.Equal(0.0, vessel.CommandedThrustNewtons);
        controller.Advance(4);
        Assert.Equal(VesselMode.Rails, vessel.Mode);
    }

    [Fact]
    public void RailsFreezesOrientationAndPreservesOmega()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        controller.SwitchToPhysics(vessel);
        var omega = new Vec3d(0.0, 0.25, 0.0);
        controller.SetAttitude(vessel, QuatD.Identity, omega);
        controller.Advance(4);

        controller.SwitchToRails(vessel);
        QuatD frozen = vessel.Orientation;
        for (int i = 0; i < 100; i++)
            controller.Advance(1000);

        AttitudeState onRails = vessel.ParentRelativeAttitude(1e6);
        Assert.Equal(frozen, onRails.Orientation);           // frozen, decision 6
        Assert.Equal(vessel.AngularVelocityBody, onRails.AngularVelocityBody);

        // ...and it comes back spinning.
        controller.SwitchToPhysics(vessel);
        AssertVec(omega, vessel.AngularVelocityBody, 1e-9);
    }

    // ---- (j) LANDED attitude ---------------------------------------------

    [Fact]
    public void AcceptanceJ_LandedVesselCoRotatesWithTheParent_AnalyticallyAndAtAnyWarp()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        Vessel vessel = Landed(system, controller);

        AttitudeState atTouchdown = vessel.ParentRelativeAttitude(clock.CurrentSeconds);

        // A quarter of a sidereal day later the pose must have turned by
        // exactly a quarter turn about the spin axis — analytic, so warp is
        // irrelevant.
        double quarterDay = terra.Rotation!.Value.SiderealPeriodSeconds / 4.0;
        AttitudeState later = vessel.ParentRelativeAttitude(clock.CurrentSeconds + quarterDay);

        QuatD expected = QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI / 2.0) * atTouchdown.Orientation;
        Assert.True(Math.Abs(Math.Abs(QuatD.Dot(expected, later.Orientation)) - 1.0) < 1e-12,
            $"expected a quarter turn, got dot {QuatD.Dot(expected, later.Orientation):R}");

        // ω while landed IS the parent's spin, expressed in the body frame.
        AssertVec(terra.Rotation.Value.AngularVelocity,
            later.Orientation.Rotate(later.AngularVelocityBody), 1e-15);
    }

    [Fact]
    public void AcceptanceJ_LandedAttitudeIsBitExactThroughWarpAndSaveLoad()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        Vessel vessel = Landed(system, controller);
        QuatD bodyFixed = vessel.LandedBodyFixedOrientation;

        for (int i = 0; i < 20; i++)
            controller.Advance(1_000_000);
        Assert.Equal(bodyFixed, vessel.LandedBodyFixedOrientation);   // bit-exact under 1e6x

        string first = SaveGame.Save(system, clock, controller);
        SaveGame.LoadResult loaded = SaveGame.Load(first);
        Assert.Equal(first, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller));

        Vessel other = loaded.Controller.Vessels[0];
        Assert.Equal(VesselMode.Landed, other.Mode);
        Assert.Equal(bodyFixed, other.LandedBodyFixedOrientation);
        Assert.Equal(vessel.ParentRelativeAttitude(loaded.Clock.CurrentSeconds).Orientation,
            other.ParentRelativeAttitude(loaded.Clock.CurrentSeconds).Orientation);
    }

    [Fact]
    public void AcceptanceJ_TakeoffInheritsTheParentsAngularVelocity()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        Vessel vessel = Landed(system, controller);

        AttitudeState landed = vessel.ParentRelativeAttitude(clock.CurrentSeconds);
        controller.SwitchToPhysics(vessel);

        Assert.Equal(landed.Orientation, vessel.Orientation);
        Assert.Equal(landed.AngularVelocityBody, vessel.AngularVelocityBody);
        // In world terms that is exactly the planet's spin — the attitude
        // analogue of inheriting ω × r.
        AssertVec(terra.Rotation!.Value.AngularVelocity,
            vessel.Orientation.Rotate(vessel.AngularVelocityBody), 1e-15);
    }

    // ---- (k) aerodynamic torque ------------------------------------------

    [Fact]
    public void AcceptanceK_CenterOfPressureBehindTheCenterOfMass_WeathervanesToRetrograde()
    {
        // "Behind" means downwind, not "opposite the documented nose". This
        // test measures the angle between the body's −Z axis and RETROGRADE,
        // so the equilibrium under test has −Z pointing backwards and +Z into
        // the airflow — making −Z the aft end here, and a stable centre of
        // pressure negative in z.
        //
        // Released well off retrograde, a statically stable body swings THROUGH
        // it and — with no damping term, a stated consequence of decision 3 —
        // keeps swinging rather than settling. So the pins are that it reaches
        // retrograde at all, and that it never gains amplitude doing so.
        (double initial, double min, double max) = AngleOfAttackRange(copZ: -4.0);
        Assert.True(min < 0.2, $"never reached retrograde; closest was {min:F3} rad");
        Assert.True(max <= initial + 0.05,
            $"an undamped stable body must not gain amplitude: released at {initial:F3}, peaked {max:F3} rad");
    }

    [Fact]
    public void AcceptanceK_CenterOfPressureAheadOfTheCenterOfMass_Diverges()
    {
        // Centre of pressure upwind of the centre of mass: the same offset,
        // the opposite sign of torque. Retrograde stops being the stable
        // equilibrium and the body runs away to the OPPOSITE one — nose into
        // the airflow, an angle of π from retrograde — instead of correcting.
        (double initial, double min, double max) = AngleOfAttackRange(copZ: +4.0);
        Assert.True(max > 3.0,
            $"expected it to run away toward π; released at {initial:F3}, peaked {max:F3} rad");
        Assert.True(min > 1.5, $"it should never approach retrograde; got within {min:F3} rad");
    }

    [Fact]
    public void AcceptanceK_NoCenterOfPressure_MeansNoAerodynamicTorque()
    {
        // Phase 7 behaviour, unchanged: drag at the centre of mass torques
        // nothing.
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Reentering(system, controller, centerOfPressure: null);
        for (int i = 0; i < 300; i++)
            controller.Advance(4);

        Assert.True(vessel.PeakDynamicPressure > 0.0, "expected the vessel to be in the air");
        AssertVec(Vec3d.Zero, vessel.AngularVelocityBody, 1e-15);
    }

    // ---- chokepoint refusals ---------------------------------------------

    [Fact]
    public void SingularTensorIsRefusedByName()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        // A rod of two point masses: no inertia about the rod.
        MassProperties rod = MassProperties.Combine(
            MassProperties.PointMass(250.0, new Vec3d(+3.0, 0.0, 0.0)),
            MassProperties.PointMass(250.0, new Vec3d(-3.0, 0.0, 0.0)));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => controller.SetMassProperties(vessel, rod));
        Assert.Contains("singular", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(vessel.Inertia);
    }

    [Fact]
    public void LegacyThrustAndThrustersAreMutuallyExclusive()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());

        vessel.ThrustNewtons = 1000.0;
        Assert.Throws<InvalidOperationException>(() => controller.SetThrusters(vessel, [
            new Thruster(Vec3d.Zero, -Vec3d.UnitZ, 1000.0, 3000.0, 0.0),
        ]));

        vessel.ThrustNewtons = 0.0;
        controller.SetThrusters(vessel, [
            new Thruster(Vec3d.Zero, -Vec3d.UnitZ, 1000.0, 3000.0, 0.0),
        ]);
        Assert.Throws<InvalidOperationException>(() => vessel.ThrustNewtons = 500.0);
        vessel.ThrustNewtons = 0.0;   // zero is always allowed

        // Unmounting restores the legacy path.
        controller.SetThrusters(vessel, []);
        vessel.ThrustNewtons = 500.0;
        Assert.Equal(500.0, vessel.CommandedThrustNewtons);
    }

    [Fact]
    public void AttitudeOperationsRequireAnInertiaTensor()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);

        Assert.Throws<InvalidOperationException>(
            () => controller.SetAttitude(vessel, QuatD.Identity, new Vec3d(0.0, 1.0, 0.0)));
        Assert.Throws<InvalidOperationException>(() => controller.SetThrusters(vessel, [
            new Thruster(Vec3d.Zero, -Vec3d.UnitZ, 1000.0, 3000.0, 0.0),
        ]));
        // And it reports the identity pose in every mode, never a rotating one.
        Assert.Equal(AttitudeState.Identity, vessel.ParentRelativeAttitude(12345.0));
    }

    [Fact]
    public void ClearingTheTensorUnderMountedThrustersIsRefused()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        controller.SetThrusters(vessel, [
            new Thruster(new Vec3d(1.0, 0.0, 0.0), -Vec3d.UnitZ, 1000.0, 3000.0, 0.0),
        ]);

        Assert.Throws<InvalidOperationException>(() => controller.SetMassProperties(
            vessel, MassProperties.PointMass(2000.0, Vec3d.Zero)));

        controller.SetThrusters(vessel, []);
        controller.SetMassProperties(vessel, MassProperties.PointMass(2000.0, Vec3d.Zero));
        Assert.Null(vessel.Inertia);
        Assert.Equal(Vec3d.Zero, vessel.AngularVelocityBody);
    }

    [Fact]
    public void ThrusterValidationRejectsNonUnitDirections()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());

        Assert.Throws<ArgumentOutOfRangeException>(() => controller.SetThrusters(vessel, [
            new Thruster(Vec3d.Zero, new Vec3d(0.0, 0.0, -2.0), 1000.0, 3000.0, 0.0),
        ]));
        Assert.Throws<ArgumentOutOfRangeException>(() => controller.SetThrusters(vessel, [
            new Thruster(Vec3d.Zero, -Vec3d.UnitZ, 1000.0, 0.0, 0.0),
        ]));
    }

    [Fact]
    public void SetThrottle_ValidatesRangeAndIndex()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        controller.SetThrusters(vessel, [
            new Thruster(Vec3d.Zero, -Vec3d.UnitZ, 1000.0, 3000.0, 0.0),
        ]);

        Assert.Throws<ArgumentOutOfRangeException>(() => vessel.SetThrottle(1, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => vessel.SetThrottle(0, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => vessel.SetThrottle(0, -0.1));
        vessel.SetThrottle(0, 1.0);
        Assert.Equal(1000.0, vessel.CommandedThrustNewtons);
    }

    [Fact]
    public void SeparatedDebrisInheritsPoseAndSpin()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        controller.SwitchToPhysics(vessel);
        controller.SetAttitude(vessel, QuatD.FromYawPitchRoll(0.5, 0.25, -0.75), new Vec3d(0.03, -0.04, 0.05));
        controller.Advance(4);

        Vessel debris = controller.Separate(vessel, "Booster", 800.0, new Vec3d(0.0, 0.0, 2.0),
            debrisProperties: new MassProperties(800.0, Vec3d.Zero,
                InertiaTensor.FromPrincipalMoments(3000.0, 3000.0, 500.0)));

        Assert.Equal(vessel.Orientation, debris.Orientation);
        Assert.Equal(vessel.AngularVelocityBody, debris.AngularVelocityBody);
        Assert.Equal(InertiaTensor.FromPrincipalMoments(3000.0, 3000.0, 500.0), debris.Inertia);

        // Default: a point mass with no attitude, exactly as before Phase 10.
        // It must NOT inherit the spinning source's ω — a body with no
        // rotational inertia cannot be rotating, and the invariant is enforced
        // at the entry point so no path can bypass it.
        Vessel plain = controller.Separate(vessel, "Panel", 10.0, Vec3d.Zero);
        Assert.Null(plain.Inertia);
        Assert.Equal(Vec3d.Zero, plain.AngularVelocityBody);
        Assert.Equal(QuatD.Identity, plain.Orientation);
        Assert.Equal(AttitudeState.Identity, plain.ParentRelativeAttitude(0.0));
    }

    [Fact]
    public void ClearingTheTensorZeroesTheSpin()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller);
        controller.SetMassProperties(vessel, Stack());
        controller.SwitchToPhysics(vessel);
        controller.SetAttitude(vessel, QuatD.Identity, new Vec3d(0.0, 0.5, 0.0));

        controller.SetMassProperties(vessel, MassProperties.PointMass(2000.0, Vec3d.Zero));

        Assert.Null(vessel.Inertia);
        Assert.Equal(Vec3d.Zero, vessel.AngularVelocityBody);
    }

    // ---- helpers ---------------------------------------------------------

    private static Vessel Landed(StarSystem system, SimulationModeController controller)
    {
        CelestialBody terra = system["Terra"];
        // Periapsis INSIDE the planet, released at apoapsis: a circular orbit
        // would simply never come down.
        double apoapsis = terra.Radius + 1.0e5;
        const double periapsis = 5.0e6;
        var orbit = new OrbitalElements(
            0.5 * (apoapsis + periapsis),
            (apoapsis - periapsis) / (apoapsis + periapsis),
            0.0, 0.0, 0.0, Math.PI, 0.0, terra.GravitationalParameter);
        var vessel = new Vessel("Lander", terra, orbit);
        controller.Register(vessel);
        controller.SetMassProperties(vessel, Stack());
        controller.SwitchToPhysics(vessel);
        controller.SetAttitude(vessel, QuatD.FromAxisAngle(Vec3d.UnitZ, 0.4), Vec3d.Zero);

        int safety = 0;
        while (vessel.Mode != VesselMode.Landed && safety++ < 200_000)
            controller.Advance(4);
        Assert.Equal(VesselMode.Landed, vessel.Mode);
        return vessel;
    }

    private static Vessel Reentering(
        StarSystem system, SimulationModeController controller, Vec3d? centerOfPressure)
    {
        CelestialBody terra = system["Terra"];
        var orbit = new OrbitalElements(
            terra.Radius + 1.0e5, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
            terra.GravitationalParameter);
        var vessel = new Vessel("Capsule", terra, orbit) { DragArea = 12.0 };
        controller.Register(vessel);
        controller.SetMassProperties(vessel, new MassProperties(
            2000.0, Vec3d.Zero, InertiaTensor.FromPrincipalMoments(3000.0, 3000.0, 1500.0)));
        controller.SwitchToPhysics(vessel);
        vessel.CenterOfPressure = centerOfPressure;
        // Pitched 60 degrees off the airflow so there is a real angle of attack
        // to correct (or to diverge from).
        controller.SetAttitude(vessel, QuatD.FromAxisAngle(Vec3d.UnitX, 1.05), Vec3d.Zero);
        return vessel;
    }

    /// <summary>Initial, smallest and largest angle between the body's −Z axis
    /// and the retrograde direction over a spell of atmospheric flight.</summary>
    private static (double Initial, double Min, double Max) AngleOfAttackRange(double copZ)
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Reentering(system, controller, new Vec3d(0.0, 0.0, copZ));

        double initial = AngleOfAttack(vessel);
        double min = initial;
        double max = initial;
        for (int i = 0; i < 400; i++)
        {
            controller.Advance(4);
            if (vessel.Mode != VesselMode.Physics)
                break;
            double angle = AngleOfAttack(vessel);
            min = Math.Min(min, angle);
            max = Math.Max(max, angle);
        }
        return (initial, min, max);
    }

    private static double AngleOfAttack(Vessel vessel)
    {
        Vec3d retrograde = -vessel.PhysicsVelocity.Normalized();
        Vec3d nose = vessel.Orientation.Rotate(-Vec3d.UnitZ);
        return Math.Acos(Math.Clamp(Vec3d.Dot(nose, retrograde), -1.0, 1.0));
    }

    private static void AssertVec(in Vec3d expected, in Vec3d actual, double tolerance)
    {
        Assert.True(
            Math.Abs(expected.X - actual.X) <= tolerance &&
            Math.Abs(expected.Y - actual.Y) <= tolerance &&
            Math.Abs(expected.Z - actual.Z) <= tolerance,
            $"Expected {expected} but got {actual} (tolerance {tolerance})");
    }
}
