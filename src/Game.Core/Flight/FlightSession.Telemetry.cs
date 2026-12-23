using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

public sealed partial class FlightSession
{
    private const double StandardGravity = 9.80665;
    private const long Stale = long.MaxValue;
    private long _planTick = Stale; private bool _burning; private int _packedChutes;
    private IReadOnlyList<StageStats> _stagePlan = [];

    /// <summary>The craft no longer matches the stage plan; it is worked out again before anybody reads it.</summary>
    private void PlanChanged() { _planTick = Stale; _stages = _restarted = null; }
    private void Replan(double pressure)
    {
        _stagePlan = Active.Loadout.PlanStages(pressure, StandardGravity); _planTick = Clock.TickCount; _stages = _restarted = null;
        _burning = Active.Loadout.ActiveFuelKg > 1e-6;
    }

    /// <summary>Sine of the lean up to which a craft counts as standing upright, just under three degrees.</summary>
    private const double UprightLean = .05;

    private void UpdateTelemetry(bool force = false)
    {
        var vessel = Vessel; var body = vessel.Parent; var loadout = Active.Loadout; double time = Clock.CurrentSeconds;
        var state = vessel.ParentRelativeState(time); var attitude = vessel.ParentRelativeAttitude(time);
        double radius = state.Position.Length; Vec3d up = state.Position / radius;
        Vec3d axis = body.Rotation?.SpinAxis ?? Vec3d.UnitY;
        Vec3d east = Vec3d.Cross(axis, up); east = east.LengthSquared > 1e-12 ? east.Normalized() : Vec3d.UnitX;
        Vec3d north = Vec3d.Cross(up, east);
        Vec3d surfaceVelocity = state.Velocity - Vec3d.Cross(body.Rotation?.AngularVelocity ?? Vec3d.Zero, state.Position);
        double vertical = Vec3d.Dot(surfaceVelocity, up), horizontal = (surfaceVelocity - up * vertical).Length, speed = surfaceVelocity.Length;
        Vec3d bodyFixed = (body.Rotation?.ToBodyFixed(state.Position, time) ?? state.Position).Normalized();
        double density = body.Atmosphere?.DensityAt(radius - body.Radius) ?? 0, pressure = Math.Max(0, density / 1.225);
        double q = AtmospherePhysics.DynamicPressure(density, speed);
        double maxThrust = loadout.ThrustAt(1, pressure), thrust = 0; Vec3d push = Vec3d.Zero;
        foreach (var e in Active.Engines) { thrust += e.ThrustNewtons; push += e.Direction * e.ThrustNewtons; }
        double gravity = body.GravitationalParameter / (radius * radius);
        Vec3d nose = attitude.Orientation.Rotate(Vec3d.UnitY);
        double felt = vessel.Mode switch { VesselMode.Landed => gravity, VesselMode.Rails => 0, _ => (push + (density > 0 ? _airForce : Vec3d.Zero)).Length / vessel.MassKg };
        // The moment the tanks run dry matters more than the refresh rate: everything about staging hangs on it.
        bool dry = _burning && loadout.ActiveFuelKg <= 1e-6;
        if (force || dry || Clock.TickCount < _planTick || Clock.TickCount - _planTick >= 25) Replan(pressure);
        _packedChutes = loadout.PackedParachutes;
        var burning = _stagePlan.FirstOrDefault(s => s.Index < loadout.State.NextStage); double burningDeltaV = burning is null ? 0 : pressure > 0 ? burning.DeltaVSeaLevel : burning.DeltaVVacuum;
        var (latitude, longitude) = Geography.FromDirection(bodyFixed);
        // A nose that points straight up has no direction of its own, only noise. There the compass says where a push to the right will lean it.
        Vec3d across = attitude.Orientation.Rotate(Vec3d.UnitX), way = nose - up * Vec3d.Dot(nose, up); way += (across - up * Vec3d.Dot(across, up)) * Math.Max(0, 4 * (UprightLean - way.Length));
        double heading = Math.Atan2(Vec3d.Dot(way, east), Vec3d.Dot(way, north)) * 180 / Math.PI;
        // Roll: angle of the craft's +Z ("belly") away from the vertical plane through the nose.
        Vec3d side = Vec3d.Cross(nose, up);
        double roll = side.LengthSquared < 1e-9 ? 0 : Math.Atan2(Vec3d.Dot(attitude.Orientation.Rotate(Vec3d.UnitZ), Vec3d.Cross(side.Normalized(), nose)),
            Vec3d.Dot(attitude.Orientation.Rotate(Vec3d.UnitZ), side.Normalized())) * 180 / Math.PI;
        var orbit = Summarize(vessel, state, time); double heat = loadout.WorstHeat(out int hot);
        Telemetry = new()
        {
            TimeSeconds = time, VesselName = Active.VesselName, BodyName = body.Name, Mode = vessel.Mode, Condition = Active.Condition,
            AltitudeDatum = radius - body.Radius, AltitudeTerrain = Math.Max(0, radius - body.SurfaceRadiusAt(bodyFixed) - LowestPoint(vessel, up)),
            VerticalSpeed = vertical, HorizontalSpeed = horizontal, SurfaceSpeed = speed, OrbitalSpeed = state.Velocity.Length,
            MassKg = vessel.MassKg, Throttle = Controls.Throttle, ThrustNewtons = thrust, MaxThrustNewtons = maxThrust,
            ThrustToWeight = maxThrust / (vessel.MassKg * gravity), GForce = felt / StandardGravity,
            PressureAtm = pressure, AirDensity = density, Mach = density > 1e-7 ? speed / SpeedOfSound : 0, DynamicPressure = q,
            HeatFlux = AtmospherePhysics.HeatFluxProxy(density, speed),
            PitchDegrees = Math.Asin(Math.Clamp(Vec3d.Dot(nose, up), -1, 1)) * 180 / Math.PI, HeadingDegrees = (heading + 360) % 360, RollDegrees = roll,
            StageFuelKg = loadout.ActiveFuelKg, StageFuelCapacityKg = loadout.ActiveFuelCapacityKg, FuelKg = loadout.FuelKg, FuelCapacityKg = loadout.FuelCapacityKg,
            StageDeltaV = burningDeltaV, TotalDeltaV = burningDeltaV + _stagePlan.Where(s => s != burning).Sum(s => s.DeltaVVacuum), StageBurnSeconds = burning?.BurnSeconds ?? 0, Stages = _stagePlan,
            Orbit = orbit, Orientation = attitude.Orientation, AngularVelocityBody = attitude.AngularVelocityBody, Position = state.Position, Velocity = state.Velocity,
            SurfaceVelocity = surfaceVelocity, Up = up, North = north, East = east, LatitudeDegrees = latitude, LongitudeDegrees = longitude,
            Situation = Situate(vessel, orbit), HasControl = Active.HasControl,
            AngleOfAttackDegrees = density > 1e-7 && speed > 1 ? Math.Acos(Math.Clamp(Vec3d.Dot(nose, surfaceVelocity) / speed, -1, 1)) * 180 / Math.PI : 0,
            StabilityMargin = loadout.Aero.StabilityMargin(vessel.CenterOfMass.Y), Stress = vessel.Mode == VesselMode.Physics ? _stress : 0, SpinLoad = vessel.Mode == VesselMode.Physics ? _spinLoad : 0,
            HottestTemperatureK = loadout.Status[hot].TemperatureK, HeatLoad = heat, HottestPart = loadout.Parts[hot].Definition.Name,
            AblatorKg = loadout.AblatorKg, AblatorCapacityKg = loadout.AblatorCapacityKg, ChargeJoules = loadout.ChargeJoules, ChargeCapacityJoules = loadout.ChargeCapacityJoules,
            PowerWatts = _watts, Sunlight = Active.Sunlight + Active.MoreSuns.Sum(m => m.Light), LightsOn = Controls.Lights && loadout.LightWatts > 0 && loadout.ChargeJoules > 0, Connected = _connected,
            MonopropellantKg = loadout.MonopropellantKg, MonopropellantCapacityKg = loadout.MonopropellantCapacityKg,
            Chutes = vessel.Mode == VesselMode.Landed ? ChuteSafety.None : ChutesNow(loadout, q, pressure), Target = Aim(state, attitude.Orientation), Docking = Dockings(),
        };
    }

    private FlightSituation Situate(Vessel vessel, OrbitSummary? orbit)
    {
        if (vessel.Mode == VesselMode.Landed) return Active.Clamped ? FlightSituation.Prelaunch : Active.Afloat ? FlightSituation.Splashed : FlightSituation.Landed;
        double top = vessel.Parent.Atmosphere?.TopAltitude ?? 0, altitude = vessel.ParentRelativeState(Clock.CurrentSeconds).Position.Length - vessel.Parent.Radius;
        if (altitude < top) return FlightSituation.Flying;
        if (orbit is null) return FlightSituation.SubOrbital;
        double clear = top > 0 ? top : Math.Max(0, (vessel.Parent.Terrain?.AmplitudeMeters ?? 0));
        return orbit.PeriapsisAltitude < clear ? FlightSituation.SubOrbital : orbit.Elements.IsHyperbolic || orbit.Elements.ApoapsisRadius > vessel.Parent.SoiRadius ? FlightSituation.Escaping : FlightSituation.Orbiting;
    }

    private ApproachReadout? Aim(in OrbitalState own, in QuatD orientation)
    {
        if (TargetState() is not { } target) return null;
        Vec3d offset = target.Position - own.Position, drift = own.Velocity - target.Velocity; double distance = offset.Length, speed2 = drift.LengthSquared;
        QuatD toBody = orientation.Conjugate(); double wait = speed2 > 1e-9 ? Math.Max(0, Vec3d.Dot(offset, drift) / speed2) : 0;
        var craft = _crafts.FirstOrDefault(c => c.VesselName == Target);
        return new(Target!, craft is not null, offset, drift, toBody.Rotate(offset), toBody.Rotate(drift), distance, distance > 0 ? Vec3d.Dot(offset, drift) / distance : 0,
            wait, (offset - drift * wait).Length, craft?.Vessel.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation);
    }

    private OrbitSummary? Summarize(Vessel vessel, in OrbitalState state, double time)
    {
        if (vessel.Mode == VesselMode.Landed || Bodies.NBodyWindows.Count > 0) return null;
        try
        {
            var e = vessel.Mode == VesselMode.Rails ? vessel.Orbit
                : OrbitalMechanics.FromStateVectors(state.Position, state.Velocity, vessel.Parent.GravitationalParameter, time);
            double radius = vessel.Parent.Radius, mean = e.MeanAnomalyAt(time), motion = e.MeanMotion;
            if (e.IsHyperbolic) return new(e, e.PeriapsisRadius - radius, double.PositiveInfinity, e.Eccentricity, e.Inclination, double.PositiveInfinity, -mean / motion, double.PositiveInfinity);
            mean = OrbitalMechanics.Wrap2Pi(mean);
            return new(e, e.PeriapsisRadius - radius, e.ApoapsisRadius - radius, e.Eccentricity, e.Inclination, e.Period,
                (2 * Math.PI - mean) / motion, OrbitalMechanics.Wrap2Pi(Math.PI - mean) / motion);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return null; } // near-parabolic instant
    }

    /// <summary>Ideal delta-v of the current stage and of the whole remaining stack, at the given pressure
    /// for the first stage and in vacuum afterwards.</summary>
    internal static (double Stage, double Total) ComputeDeltaV(CraftLoadout loadout, double pressure)
    {
        double first = 0, total = 0;
        foreach (var s in loadout.PlanStages(pressure))
        {
            double deltaV = s.Index < loadout.State.NextStage && pressure > 0 ? s.DeltaVSeaLevel : s.DeltaVVacuum;
            if (s.Index < loadout.State.NextStage) first = deltaV; total += deltaV;
        }
        return (first, total);
    }
}
