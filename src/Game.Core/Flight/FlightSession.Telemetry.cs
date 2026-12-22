using System;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;

namespace Game.Core.Flight;

public sealed partial class FlightSession
{
    private const double StandardGravity = 9.80665;
    private long _deltaVTick = long.MinValue;
    private (double Stage, double Total) _deltaV;

    private void UpdateTelemetry(bool force = false)
    {
        var vessel = Vessel; var body = vessel.Parent; var loadout = Active.Loadout; double time = Clock.CurrentSeconds;
        var state = vessel.ParentRelativeState(time); var attitude = vessel.ParentRelativeAttitude(time);
        double radius = state.Position.Length; Vec3d up = state.Position / radius;
        Vec3d axis = body.Rotation?.SpinAxis ?? Vec3d.UnitY;
        Vec3d east = Vec3d.Cross(axis, up); east = east.LengthSquared > 1e-12 ? east.Normalized() : Vec3d.UnitX;
        Vec3d north = Vec3d.Cross(up, east);
        Vec3d surfaceVelocity = state.Velocity - Vec3d.Cross(body.Rotation?.AngularVelocity ?? Vec3d.Zero, state.Position);
        double vertical = Vec3d.Dot(surfaceVelocity, up), horizontal = (surfaceVelocity - up * vertical).Length;
        Vec3d bodyFixed = (body.Rotation?.ToBodyFixed(state.Position, time) ?? state.Position).Normalized();
        double pressure = PressureAtm(vessel), density = body.Atmosphere?.DensityAt(radius - body.Radius) ?? 0;
        double q = AtmospherePhysics.DynamicPressure(density, surfaceVelocity.Length);
        double maxThrust = MaxThrust(loadout, pressure), thrust = Active.Engines.Sum(e => e.ThrustNewtons);
        double gravity = body.GravitationalParameter / (radius * radius);
        Vec3d nose = attitude.Orientation.Rotate(Vec3d.UnitY);
        Vec3d felt = vessel.Mode == VesselMode.Landed ? up * gravity
            : nose * (thrust / vessel.MassKg) - (surfaceVelocity.LengthSquared > 1e-9 ? surfaceVelocity.Normalized() * (q * vessel.DragArea / vessel.MassKg) : Vec3d.Zero);
        if (force || Clock.TickCount - _deltaVTick >= 25 || Clock.TickCount < _deltaVTick) { _deltaV = ComputeDeltaV(loadout, pressure); _deltaVTick = Clock.TickCount; }
        var (latitude, longitude) = Geography.FromDirection(bodyFixed);
        double heading = Math.Atan2(Vec3d.Dot(nose, east), Vec3d.Dot(nose, north)) * 180 / Math.PI;
        // Roll: angle of the craft's +Z ("belly") away from the vertical plane through the nose.
        Vec3d side = Vec3d.Cross(nose, up);
        double roll = side.LengthSquared < 1e-9 ? 0 : Math.Atan2(Vec3d.Dot(attitude.Orientation.Rotate(Vec3d.UnitZ), Vec3d.Cross(side.Normalized(), nose)),
            Vec3d.Dot(attitude.Orientation.Rotate(Vec3d.UnitZ), side.Normalized())) * 180 / Math.PI;
        Telemetry = new()
        {
            TimeSeconds = time, VesselName = Active.VesselName, BodyName = body.Name, Mode = vessel.Mode, Condition = Active.Condition,
            AltitudeDatum = radius - body.Radius, AltitudeTerrain = radius - body.SurfaceRadiusAt(bodyFixed),
            VerticalSpeed = vertical, HorizontalSpeed = horizontal, SurfaceSpeed = surfaceVelocity.Length, OrbitalSpeed = state.Velocity.Length,
            MassKg = vessel.MassKg, Throttle = Controls.Throttle, ThrustNewtons = thrust, MaxThrustNewtons = maxThrust,
            ThrustToWeight = maxThrust / (vessel.MassKg * gravity), GForce = felt.Length / StandardGravity,
            PressureAtm = pressure, AirDensity = density, Mach = density > 1e-7 ? surfaceVelocity.Length / 340 : 0, DynamicPressure = q,
            HeatFlux = AtmospherePhysics.HeatFluxProxy(density, surfaceVelocity.Length),
            PitchDegrees = Math.Asin(Math.Clamp(Vec3d.Dot(nose, up), -1, 1)) * 180 / Math.PI, HeadingDegrees = (heading + 360) % 360, RollDegrees = roll,
            StageFuelKg = loadout.ActiveFuelKg, StageFuelCapacityKg = loadout.ActiveFuelCapacityKg, FuelKg = loadout.FuelKg, FuelCapacityKg = loadout.FuelCapacityKg,
            StageDeltaV = _deltaV.Stage, TotalDeltaV = _deltaV.Total, Orbit = Summarize(vessel, state, time),
            Orientation = attitude.Orientation, AngularVelocityBody = attitude.AngularVelocityBody, Position = state.Position, Velocity = state.Velocity,
            SurfaceVelocity = surfaceVelocity, Up = up, North = north, East = east, LatitudeDegrees = latitude, LongitudeDegrees = longitude,
        };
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
        double first = 0, total = 0; var assembly = loadout.Assembly; var state = loadout.State;
        for (int stage = 0; stage < 9; stage++)
        {
            var current = new CraftLoadout(assembly.Blueprint, state);
            double mass = assembly.ComputeMass(state).MassKg, fuel = current.ActiveFuelKg, thrust = 0, flow = 0;
            foreach (var engine in current.ActiveEngines.Select(e => e.Definition))
            {
                double p = stage == 0 ? Math.Min(1, pressure) : 0, t = engine.ThrustNewtons * (1 + p * (engine.SeaLevelThrustFactor - 1));
                thrust += t; flow += t / (engine.ExhaustVelocity * (1 + p * (engine.SeaLevelExhaustFactor - 1)));
            }
            double dv = flow > 0 && fuel > 0 ? thrust / flow * Math.Log(mass / (mass - fuel)) : 0;
            total += dv; if (stage == 0) first = dv;
            if (!current.HasNextStage) break;
            var active = current.ActiveTankIds;
            state = state with { Tanks = state.Tanks.Select(t => active.Contains(t.InstanceId) ? t with { MassKg = 0 } : t).ToArray() };
            var next = assembly.PlanSeparation(state).Components[0];
            assembly = Game.Craft.CraftAssembly.Compile(next.Blueprint); state = next.State;
        }
        return (first, total);
    }
}
