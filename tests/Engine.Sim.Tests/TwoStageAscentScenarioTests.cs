using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 8 end-to-end: the Demo.Phase8 walk, headless — pad start
/// (LANDED), two-stage ascent, Separate above the atmosphere, booster
/// coasts on rails to its exact-tick forced entry, the upper stage
/// circularizes and goes rails, and the demo-side burning-up rule Removes
/// the booster mid-reentry off the engine's peak-heat readout — at which
/// point warp visibly un-clamps. The demo must not promise a flight
/// profile the sim cannot fly; this test pins the profile.</summary>
public class TwoStageAscentScenarioTests
{
    private const string SystemJson = """
    {
      "name": "Star", "mu": 1.32712440018e20, "radius": 6.96e8,
      "children": [
        {
          "name": "Terra", "mu": 3.986004418e14, "radius": 6.371e6,
          "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0, "raan": 0.0,
                     "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
          "rotation": { "period": 86164.0905, "epochAngle": 0.0, "epoch": 0.0 },
          "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                          "topAltitude": 1.4e5, "composition": "N2/O2" }
        }
      ]
    }
    """;

    // The Demo.Phase8 stack (mirrored constants — keep in sync):
    private const double StackMassKg = 18_000.0;
    private const double StageOneThrust = 400_000.0;      // N
    private const double StageOneExhaustVelocity = 3_000.0;
    private const double StageOneCutoffKg = 4_500.0;      // booster dry + full upper
    private const double BoosterDryKg = 1_500.0;
    private const double StageTwoThrust = 120_000.0;       // N
    private const double StageTwoExhaustVelocity = 4_500.0;   // vacuum engine swap
    private const double StageTwoFloorKg = 600.0;
    private const double TargetPeriapsisAltitude = 1.6e5;  // m
    private const double PitchStartAltitude = 8.0e3;
    private const double PitchEndAltitude = 8.0e4;
    private const double AscentDragArea = 1.0;
    private const double BoosterDragArea = 8.0;
    private const double BurnUpHeatProxy = 5.0e8;          // demo burning-up rule

    [Fact]
    public void TwoStageAscent_SeparatesCirculizesAndBurnsUpBooster()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(fixedDeltaTime: 0.02);
        var controller = new SimulationModeController(clock);
        CelestialBody terra = system["Terra"];
        Vec3d omega = terra.Rotation!.Value.AngularVelocity;

        // Pad start: gentle drop with the wind onto the equator (the
        // ReentryScenarioTests arrival pattern) — LANDED, riding the spin.
        Vec3d padPoint = new(terra.Radius + 2.0, 0.0, 0.0);
        var stack = new Vessel("Stack", terra,
            OrbitalMechanics.FromStateVectors(
                padPoint, terra.Rotation!.Value.SurfaceVelocityAt(padPoint),
                terra.GravitationalParameter, 0.0),
            StackMassKg, StageOneExhaustVelocity) { DragArea = AscentDragArea };
        controller.Register(stack);
        long safety = 0;
        while (stack.Mode != VesselMode.Landed && safety++ < 10_000)
            controller.Advance(1);
        Assert.Equal(VesselMode.Landed, stack.Mode);

        // ---- Stage 1: launch, pitch program, burn to depletion ------------
        controller.SwitchToPhysics(stack);   // takeoff inherits omega x r
        stack.ThrustNewtons = StageOneThrust;
        safety = 0;
        while (stack.MassKg > StageOneCutoffKg && safety++ < 100_000)
        {
            SteerStageOne(stack, terra, omega);
            controller.Advance(1);
        }
        stack.ThrustNewtons = 0.0;   // MECO

        // ---- Coast up out of the atmosphere, then separate ----------------
        // The demo's marquee beat needs the booster ABOVE the atmosphere so
        // it can coast on rails to a forced entry.
        double separationAltitude = terra.Atmosphere!.Value.TopAltitude + 1.5e4;
        safety = 0;
        while (stack.PhysicsPosition.Length - terra.Radius < separationAltitude
               && safety++ < 100_000)
        {
            Assert.True(Vec3d.Dot(stack.PhysicsVelocity, stack.PhysicsPosition) > 0.0,
                $"apoapsis {(stack.PhysicsPosition.Length - terra.Radius) / 1000.0:N1} km — " +
                "stage 1 cannot loft the stack out of the atmosphere, demo profile broken");
            controller.Advance(1);
        }
        Vessel booster = controller.Separate(
            stack, "Booster", BoosterDryKg,
            stack.PhysicsVelocity.Normalized() * -2.0,   // kicked gently retrograde
            debrisDragArea: BoosterDragArea);
        controller.SetMassProperties(stack, stack.MassKg,
            exhaustVelocity: StageTwoExhaustVelocity);   // vacuum engine swap
        stack.ThrustNewtons = StageTwoThrust;
        controller.SwitchToRails(booster);   // coast to the forced entry
        Assert.Equal(VesselMode.Rails, booster.Mode);
        // The forced atmosphere-entry event for the booster is armed.
        Assert.True(controller.Scheduler.PendingCount >= 1);

        // ---- Stage 2: prograde to a Pe above the atmosphere, then rails --
        bool circularized = false;
        safety = 0;
        while (!circularized && safety++ < 100_000)
        {
            Assert.True(stack.MassKg > StageTwoFloorKg,
                $"stage 2 ran dry at Pe {CurrentPeriapsisAltitude(stack, terra, clock) / 1000.0:N1} km | " +
                $"alt {(stack.PhysicsPosition.Length - terra.Radius) / 1000.0:N1} km | " +
                $"|v| {stack.PhysicsVelocity.Length:N0} m/s | " +
                $"vr {Vec3d.Dot(stack.PhysicsVelocity, stack.PhysicsPosition.Normalized()):N0} m/s | " +
                $"t {clock.CurrentSeconds:N0} s");
            SteerStageTwoHorizontal(stack);
            controller.Advance(1);
            if (CurrentPeriapsisAltitude(stack, terra, clock) > TargetPeriapsisAltitude)
            {
                stack.ThrustNewtons = 0.0;
                controller.SwitchToRails(stack);
                circularized = true;
            }
        }
        Assert.True(circularized, "stage 2 never reached the target periapsis");
        Assert.Equal(VesselMode.Rails, stack.Mode);
        Assert.True(stack.Orbit.PeriapsisRadius > terra.AtmosphereTopRadius);

        // ---- Coast: both on rails, warp is free until the entry event ----
        safety = 0;
        while (booster.Mode == VesselMode.Rails && safety++ < 10_000)
            controller.Advance(1_000_000);
        Assert.Equal(VesselMode.Physics, booster.Mode);   // exact-tick forced entry
        Assert.Equal(SimulationModeController.MaxPhysicsWarpFactor,
            controller.ClampWarp(1_000_000));             // reentry clamps the world

        // ---- Burning-up rule (game-side): threshold on the ENGINE's peak
        // heat readout — physics warp cannot skip the between-frame maximum
        double removalAltitude = double.NaN;
        safety = 0;
        while (safety++ < 400_000)
        {
            controller.Advance(1_000_000);   // clamped while the booster flies
            if (booster.Mode != VesselMode.Physics)
                break;                        // survived to touchdown: profile broken
            if (booster.PeakHeatFluxProxy >= BurnUpHeatProxy)
            {
                removalAltitude = booster.PhysicsPosition.Length - terra.Radius;
                controller.Remove(booster);
                break;
            }
        }
        Assert.False(double.IsNaN(removalAltitude),
            $"booster never crossed the burn-up threshold (peak {booster.PeakHeatFluxProxy:0.##e0}, " +
            $"mode {booster.Mode})");
        Assert.InRange(removalAltitude, 0.0, terra.Atmosphere!.Value.TopAltitude);
        // Frozen peaks stay readable on the removed handle (post-mortem).
        Assert.True(booster.PeakHeatFluxProxy >= BurnUpHeatProxy);

        // ---- The moment the booster is gone, warp un-clamps --------------
        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));
        Assert.Equal(1_000_000, controller.Advance(1_000_000));
        Assert.Equal(VesselMode.Rails, stack.Mode);   // upper stage cruises on
    }

    private static void SteerStageOne(Vessel stack, CelestialBody terra, in Vec3d omega)
    {
        Vec3d up = stack.PhysicsPosition.Normalized();
        Vec3d east = Vec3d.Cross(omega, stack.PhysicsPosition).Normalized();
        double altitude = stack.PhysicsPosition.Length - terra.Radius;
        double f = Math.Clamp(
            (altitude - PitchStartAltitude) / (PitchEndAltitude - PitchStartAltitude), 0.0, 1.0);
        stack.ThrustDirection = (up * (1.0 - f) + east * f).Normalized();
    }

    /// <summary>Insertion guidance: thrust along the HORIZONTAL component
    /// of velocity — a steep lofted ascent must build tangential speed, not
    /// reinforce its own climb (prograde thrust on a steep arc rockets the
    /// apoapsis up while the periapsis stays buried).</summary>
    private static void SteerStageTwoHorizontal(Vessel stack)
    {
        Vec3d up = stack.PhysicsPosition.Normalized();
        Vec3d horizontal = stack.PhysicsVelocity - up * Vec3d.Dot(stack.PhysicsVelocity, up);
        if (horizontal.LengthSquared > 1.0)
            stack.ThrustDirection = horizontal.Normalized();
    }

    private static double CurrentPeriapsisAltitude(
        Vessel vessel, CelestialBody terra, SimClock clock)
    {
        try
        {
            OrbitalElements conic = OrbitalMechanics.FromStateVectors(
                vessel.PhysicsPosition, vessel.PhysicsVelocity,
                terra.GravitationalParameter, clock.CurrentSeconds);
            return conic.PeriapsisRadius - terra.Radius;
        }
        catch (ArgumentException) { return double.NegativeInfinity; }
    }
}
