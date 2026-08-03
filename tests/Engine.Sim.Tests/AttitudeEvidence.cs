using System;
using System.Globalization;
using System.Text;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 10 EVIDENCE harness. Drives the real
/// <see cref="SimulationModeController"/> headlessly and prints
/// round-trippable doubles, so the round's evidence artifact quotes numbers
/// this machine actually produced rather than describing them (the round 6/7
/// stance). Same shape as
/// <see cref="LegacyIntegratorGoldenTests.Capture"/>: skipped by default,
/// flipped to [Fact] to regenerate.
/// </summary>
public class AttitudeEvidence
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

    [Fact(Skip = "Evidence generator — flip to [Fact] and read the failure text.")]
    public void Generate()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Phase 10 evidence — measured on this machine ===");
        ConservationOverAnHour(sb);
        QuaternionNorm(sb);
        OffsetMountVersusCentered(sb);
        LandedCoRotation(sb);
        Weathervaning(sb);
        Determinism(sb);
        Assert.Fail(sb.ToString());
    }

    private static (StarSystem, SimClock, SimulationModeController) Setup()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(0.02);
        return (system, clock, new SimulationModeController(clock));
    }

    private static Vessel Orbiting(
        StarSystem system, SimulationModeController controller,
        in MassProperties properties, double altitude = 4.0e5)
    {
        CelestialBody terra = system["Terra"];
        var vessel = new Vessel("Evidence", terra, new OrbitalElements(
            terra.Radius + altitude, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
            terra.GravitationalParameter));
        controller.Register(vessel);
        controller.SetMassProperties(vessel, properties);
        controller.SwitchToPhysics(vessel);
        return vessel;
    }

    private static MassProperties Stack(double massKg = 2000.0) =>
        new(massKg, new Vec3d(0.0, 0.0, 0.5),
            InertiaTensor.FromPrincipalMoments(24_000.0, 24_000.0, 2_250.0));

    private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static void ConservationOverAnHour(StringBuilder sb)
    {
        var inertia = InertiaTensor.FromPrincipalMoments(1000.0, 2000.0, 3000.0);
        var omega0 = new Vec3d(0.3, 0.7, 0.1);
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller,
            new MassProperties(2000.0, Vec3d.Zero, inertia));
        controller.SetAttitude(vessel, QuatD.Identity, omega0);

        double l0 = inertia.Multiply(omega0).Length;
        double e0 = 0.5 * Vec3d.Dot(omega0, inertia.Multiply(omega0));
        for (int i = 0; i < 45_000; i++)
            controller.Advance(4);   // 180 000 ticks = 1 h

        Vec3d omega = vessel.AngularVelocityBody;
        double l = inertia.Multiply(omega).Length;
        double e = 0.5 * Vec3d.Dot(omega, inertia.Multiply(omega));
        sb.AppendLine();
        sb.AppendLine("--- (b) torque-free asymmetric body, 1 h at dt = 0.02 through the controller");
        sb.AppendLine($"  I        = diag(1000, 2000, 3000) kg m^2, omega0 = {omega0}");
        sb.AppendLine($"  omega(1h)= {omega}");
        sb.AppendLine($"  |L|      = {R(l)}   (start {R(l0)})   rel drift {(Math.Abs(l - l0) / l0):e3}");
        sb.AppendLine($"  E_rot    = {R(e)}   (start {R(e0)})   rel drift {(Math.Abs(e - e0) / e0):e3}");
        sb.AppendLine("  offline stdlib-Python RK4 over the same hour: 2.561e-10 and 4.840e-10");
    }

    private static void QuaternionNorm(StringBuilder sb)
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        Vessel vessel = Orbiting(system, controller, new MassProperties(
            2000.0, Vec3d.Zero,
            InertiaTensor.FromPrincipalMoments(1000.0, 2000.0, 3000.0)));
        controller.SetAttitude(vessel, QuatD.Identity, new Vec3d(0.3, 0.7, 0.1));

        double worst = 0.0;
        for (int i = 0; i < 45_000; i++)
        {
            controller.Advance(4);
            worst = Math.Max(worst, Math.Abs(vessel.Orientation.Length - 1.0));
        }
        sb.AppendLine();
        sb.AppendLine("--- (g) quaternion norm over 1 h, renormalized once per completed step");
        sb.AppendLine($"  worst ||q|| - 1 = {R(worst)}");
        sb.AppendLine($"  final q         = {vessel.Orientation}");
    }

    private static void OffsetMountVersusCentered(StringBuilder sb)
    {
        sb.AppendLine();
        sb.AppendLine("--- (d) the phase in one number: same engine, two mounts, 10 s burn");
        foreach (double x in new[] { 0.0, 1.2 })
        {
            (StarSystem system, _, SimulationModeController controller) = Setup();
            Vessel vessel = Orbiting(system, controller, Stack());
            controller.SetAttitude(vessel, QuatD.Identity, Vec3d.Zero);
            controller.SetThrusters(vessel, [
                new Thruster(new Vec3d(x, 0.0, 6.0), -Vec3d.UnitZ, 30_000.0, 3000.0, 1.0),
            ]);
            for (int i = 0; i < 125; i++)
                controller.Advance(4);   // 500 ticks = 10 s

            Vec3d nose = vessel.Orientation.Rotate(-Vec3d.UnitZ);
            double turned = Math.Acos(Math.Clamp(Vec3d.Dot(nose, -Vec3d.UnitZ), -1.0, 1.0));
            sb.AppendLine($"  mount x = {x:0.0} m:  omega = {vessel.AngularVelocityBody}");
            sb.AppendLine($"                  turned {R(turned * 180.0 / Math.PI)} deg, " +
                          $"mass {R(vessel.MassKg)} kg");
        }
    }

    private static void LandedCoRotation(StringBuilder sb)
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        double apoapsis = terra.Radius + 1.0e5;
        var vessel = new Vessel("Lander", terra, new OrbitalElements(
            0.5 * (apoapsis + 5.0e6), (apoapsis - 5.0e6) / (apoapsis + 5.0e6),
            0.0, 0.0, 0.0, Math.PI, 0.0, terra.GravitationalParameter));
        controller.Register(vessel);
        controller.SetMassProperties(vessel, Stack());
        controller.SwitchToPhysics(vessel);
        controller.SetAttitude(vessel, QuatD.FromAxisAngle(Vec3d.UnitZ, 0.4), Vec3d.Zero);
        int safety = 0;
        while (vessel.Mode != VesselMode.Landed && safety++ < 200_000)
            controller.Advance(4);

        QuatD frozen = vessel.LandedBodyFixedOrientation;
        double tTouchdown = clock.CurrentSeconds;
        for (int i = 0; i < 20; i++)
            controller.Advance(1_000_000);

        double period = terra.Rotation!.Value.SiderealPeriodSeconds;
        AttitudeState quarter = vessel.ParentRelativeAttitude(tTouchdown + period / 4.0);
        QuatD expected = QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI / 2.0)
            * vessel.ParentRelativeAttitude(tTouchdown).Orientation;
        sb.AppendLine();
        sb.AppendLine("--- (j) LANDED co-rotation, after 20 x Advance(1e6) at 1e6x warp");
        sb.AppendLine($"  touchdown at t = {R(tTouchdown)} s, speed {R(vessel.TouchdownSpeed)} m/s");
        sb.AppendLine($"  body-fixed pose frozen at {frozen}");
        sb.AppendLine($"  unchanged after warp:     {vessel.LandedBodyFixedOrientation} " +
                      $"(bit-identical: {frozen == vessel.LandedBodyFixedOrientation})");
        sb.AppendLine($"  quarter-day pose         = {quarter.Orientation}");
        sb.AppendLine($"  analytic quarter turn    = {expected}");
        sb.AppendLine($"  |dot| - 1                = {R(Math.Abs(QuatD.Dot(expected, quarter.Orientation)) - 1.0)}");

        controller.SwitchToPhysics(vessel);
        sb.AppendLine($"  takeoff inherits omega_world = {vessel.Orientation.Rotate(vessel.AngularVelocityBody)}");
        sb.AppendLine($"  parent spin                  = {terra.Rotation.Value.AngularVelocity}");
    }

    private static void Weathervaning(StringBuilder sb)
    {
        sb.AppendLine();
        sb.AppendLine("--- (k) centre of pressure: same capsule, two offsets, 32 s of air");
        foreach (double copZ in new[] { -4.0, +4.0 })
        {
            (StarSystem system, _, SimulationModeController controller) = Setup();
            CelestialBody terra = system["Terra"];
            var vessel = new Vessel("Capsule", terra, new OrbitalElements(
                terra.Radius + 1.0e5, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
                terra.GravitationalParameter))
            { DragArea = 12.0 };
            controller.Register(vessel);
            controller.SetMassProperties(vessel, new MassProperties(
                2000.0, Vec3d.Zero,
                InertiaTensor.FromPrincipalMoments(3000.0, 3000.0, 1500.0)));
            controller.SwitchToPhysics(vessel);
            vessel.CenterOfPressure = new Vec3d(0.0, 0.0, copZ);
            controller.SetAttitude(vessel, QuatD.FromAxisAngle(Vec3d.UnitX, 1.05), Vec3d.Zero);

            double min = double.MaxValue, max = 0.0, initial = Angle(vessel);
            for (int i = 0; i < 400 && vessel.Mode == VesselMode.Physics; i++)
            {
                controller.Advance(4);
                double a = Angle(vessel);
                min = Math.Min(min, a);
                max = Math.Max(max, a);
            }
            sb.AppendLine($"  cop z = {copZ,5:0.0} m:  released {R(initial * 180.0 / Math.PI)} deg off " +
                          $"retrograde, swung to [{R(min * 180.0 / Math.PI)}, {R(max * 180.0 / Math.PI)}] deg");
        }

        static double Angle(Vessel vessel)
        {
            Vec3d retrograde = -vessel.PhysicsVelocity.Normalized();
            Vec3d nose = vessel.Orientation.Rotate(-Vec3d.UnitZ);
            return Math.Acos(Math.Clamp(Vec3d.Dot(nose, retrograde), -1.0, 1.0));
        }
    }

    private static void Determinism(StringBuilder sb)
    {
        string Run()
        {
            (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
            Vessel vessel = Orbiting(system, controller, Stack());
            controller.SetAttitude(vessel, QuatD.FromYawPitchRoll(0.3, -0.2, 1.1),
                new Vec3d(0.01, -0.02, 0.03));
            controller.SetThrusters(vessel, [
                new Thruster(new Vec3d(0.6, 0.0, -6.0), -Vec3d.UnitZ, 15_000.0, 3000.0, 0.0),
            ]);
            for (int tick = 0; tick < 200; tick++)
            {
                vessel.SetThrottle(0, tick is >= 20 and < 120 ? 1.0 : 0.0);
                vessel.ControlTorque = new Vec3d(0.0, tick % 11 == 0 ? 250.0 : 0.0, 0.0);
                controller.Advance(4);
            }
            var bodyController = new BodyStateController(system, clock, controller, 0UL);
            return $"{vessel.Orientation} {vessel.AngularVelocityBody} {R(vessel.MassKg)}\n" +
                   SaveGame.Save(system, clock, controller, bodyController);
        }

        string a = Run(), b = Run();
        sb.AppendLine();
        sb.AppendLine("--- (f) determinism and save round trip");
        sb.AppendLine($"  two identical runs agree exactly: {a == b}");
        sb.AppendLine($"  final state: {a.Split('\n')[0]}");
        string saved = a[(a.IndexOf('\n') + 1)..];
        string reSaved = SaveGame.Save(
            SaveGame.Load(saved).System, SaveGame.Load(saved).Clock, SaveGame.Load(saved).Controller,
            SaveGame.Load(saved).BodyController);
        sb.AppendLine($"  save -> load -> save byte-identical: {saved == reSaved} " +
                      $"({saved.Length} bytes, schema v7)");
    }
}
