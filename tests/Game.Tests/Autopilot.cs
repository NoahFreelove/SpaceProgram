using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Tests;

/// <summary>Flies through what a player has: throttle, stick, SAS and the stage key. Nothing here touches the simulation directly.</summary>
internal sealed partial class Autopilot(FlightSession flight)
{
    internal double MaxStress, MaxHeat, MaxG, MaxQ, MaxAltitude;
    internal Action<FlightTelemetry>? Watch;
    private FlightTelemetry T => flight.Telemetry;
    private bool Dead => flight.Active.Condition == HullCondition.Destroyed;

    internal void Tick()
    {
        flight.Tick(); MaxStress = Math.Max(MaxStress, T.Stress); MaxHeat = Math.Max(MaxHeat, T.HeatLoad); MaxG = Math.Max(MaxG, T.GForce); MaxQ = Math.Max(MaxQ, T.DynamicPressure);
        MaxAltitude = Math.Max(MaxAltitude, T.AltitudeDatum); Watch?.Invoke(T);
    }

    /// <summary>Stick inputs that carry the nose to a direction and stop the roll.</summary>
    internal void Steer(in Vec3d direction)
    {
        Vec3d local = T.Orientation.Conjugate().Rotate(direction.Normalized()), w = T.AngularVelocityBody;
        double behind = local.Y < 0 ? 4 : 1; // past 90 degrees the sideways component shrinks again
        flight.Controls.Pitch = Math.Clamp(local.Z * 3 * behind - w.X * 5, -1, 1);
        flight.Controls.Yaw = Math.Clamp(-local.X * 3 * behind - w.Z * 5, -1, 1);
        flight.Controls.Roll = Math.Clamp(-w.Y * 5, -1, 1);
    }
    internal void Release() => flight.Controls.Pitch = flight.Controls.Yaw = flight.Controls.Roll = 0;

    private StageDefinition? Next => flight.Active.Loadout.RemainingStages.FirstOrDefault();
    private bool NextDrives => flight.Active.Loadout.RemainingStages.Any(s => s.ArmEngineGroupIds.Count > 0);

    /// <summary>Stages when whatever the next stage would drop has burned out.</summary>
    private void StageWhenEmpty()
    {
        if (T.StageBurnSeconds > 0 || Next is not { } next) return;
        bool strapOn = next.ArmEngineGroupIds.Count == 0 && next.SeparatorInstanceIds.Count > 0 && T.StageFuelKg > 0;
        if (NextDrives || strapOn) flight.Stage();
    }

    /// <summary>Gravity turn to an apoapsis, coast, and circularise.</summary>
    internal bool Ascend(double altitude = 85000, double turn = .5, double thrustToWeight = 1.9)
    {
        if (flight.Active.Loadout.ActiveFuelKg <= 0) flight.Stage();
        double top = Math.Max(1000, T.AltitudeDatum); bool coasting = false;
        for (int i = 0; i < 40 * 60 * 50 && !Dead; i++)
        {
            var orbit = T.Orbit; double alt = T.AltitudeDatum, apoapsis = orbit?.ApoapsisAltitude ?? 0;
            if (orbit is { } done && done.PeriapsisAltitude > Math.Max(71000, altitude - 14000)) { flight.Controls.Throttle = 0; Release(); return true; }
            if (!coasting && apoapsis > altitude) coasting = true;
            if (!coasting)
            {
                double pitch = alt < 500 ? 90 : Math.Max(3, 90 - 87 * Math.Pow(Math.Min(1, (alt - 500) / 45000), turn));
                Vec3d wanted = T.Up * Math.Sin(pitch * Math.PI / 180) + T.East * Math.Cos(pitch * Math.PI / 180);
                // Keep close to the airflow while the air is thick.
                if (T.DynamicPressure > 3000 && T.SurfaceSpeed > 60)
                {
                    Vec3d along = T.SurfaceVelocity.Normalized(); double limit = Math.Min(.35, 1500 / T.DynamicPressure), off = Math.Acos(Math.Clamp(Vec3d.Dot(along, wanted), -1, 1));
                    if (off > limit) wanted = (along + (wanted - along) * (limit / off)).Normalized();
                }
                if (alt > 60) Steer(wanted);
                double weight = T.ThrustToWeight > 0 ? thrustToWeight / T.ThrustToWeight : 1;
                flight.Controls.Throttle = Math.Clamp(Math.Min(weight, .05 + (altitude * 1.01 - apoapsis) / 4000), .05, 1);
            }
            else
            {
                Vec3d level = (T.Velocity - T.Up * Vec3d.Dot(T.Velocity, T.Up)).Normalized();
                double needed = Math.Sqrt(flight.Vessel.Parent.GravitationalParameter / T.Position.Length) - T.HorizontalSpeed, burn = needed / Math.Max(.5, T.MaxThrustNewtons / T.MassKg);
                bool climbing = T.VerticalSpeed > 0; double eta = climbing ? orbit?.TimeToApoapsis ?? 0 : 0;
                // Hold the climb rate near zero with a little pitch while circularising.
                double bias = Math.Clamp(-T.VerticalSpeed / 150, -.5, .5);
                bool burning = alt > 60000 && (eta < burn * .55 + 2 || !climbing);
                Steer(burning && !climbing ? level + T.Up * bias : level); flight.Controls.Throttle = burning ? 1 : 0;
                if (apoapsis < 72000 && alt < 68000) coasting = false;
            }
            StageWhenEmpty(); Tick();
            if (flight.Vessel.Mode == VesselMode.Landed && T.TimeSeconds > 60) return false;
        }
        return false;
    }

    /// <summary>Up through any air into the lowest orbit: leans over as the profile says, throttles back where the air presses, coasts, and circularises.</summary>
    internal bool Climb(ClimbProfile way)
    {
        if (flight.Active.Loadout.ActiveFuelKg <= 0) flight.Stage(); double top = flight.Vessel.Parent.Atmosphere!.Value.TopAltitude; bool coasting = false, circling = false;
        for (int i = 0; i < 60 * 60 * 50 && !Dead; i++)
        {
            var orbit = T.Orbit; double alt = T.AltitudeDatum, apoapsis = orbit?.ApoapsisAltitude ?? 0, eta = T.VerticalSpeed > 0 ? orbit?.TimeToApoapsis ?? 0 : 0; Vec3d level = (T.Velocity - T.Up * Vec3d.Dot(T.Velocity, T.Up)).Normalized();
            if (orbit is { } done && done.PeriapsisAltitude > top + 1500) { flight.Controls.Throttle = 0; Release(); return true; }
            double needed = Math.Sqrt(flight.Vessel.Parent.GravitationalParameter / T.Position.Length) - T.HorizontalSpeed, burn = needed / Math.Max(.5, T.MaxThrustNewtons / T.MassKg);
            circling |= alt > top * .85 && apoapsis > top && eta < burn * .55 + 2; coasting = !circling && (apoapsis > top * 1.12 || coasting && apoapsis > top * 1.03);
            if (circling) { Steer(level + T.Up * (T.VerticalSpeed > 0 ? -Math.Clamp((apoapsis / top - 1.2) * 1.5, 0, .35) : Math.Clamp(-T.VerticalSpeed / 150, 0, .5))); flight.Controls.Throttle = 1; }
            else if (coasting) { Steer(level); flight.Controls.Throttle = 0; }
            else
            {
                double pitch = way.Pitch(alt); if (alt > top * .35 && eta < 45) pitch = Math.Min(60, pitch + (45 - eta) * .7);
                Vec3d wanted = T.Up * Math.Sin(pitch * Math.PI / 180) + T.East * Math.Cos(pitch * Math.PI / 180);
                if (T.DynamicPressure > 3000 && T.SurfaceSpeed > 60)
                {
                    Vec3d along = T.SurfaceVelocity.Normalized(); double limit = Math.Min(.35, 1500 / T.DynamicPressure), off = Math.Acos(Math.Clamp(Vec3d.Dot(along, wanted), -1, 1));
                    if (off > limit) wanted = (along + (wanted - along) * (limit / off)).Normalized();
                }
                if (T.AltitudeTerrain > 40) Steer(wanted); flight.Controls.Throttle = way.Throttle(T.DynamicPressure);
            }
            StageWhenEmpty(); Tick(); if (flight.Vessel.Mode == VesselMode.Landed && i > 3000) return false; if (T.TotalDeltaV <= 0 && T.VerticalSpeed < -50 && alt < top * .7) return false;
        }
        return false;
    }

    /// <summary>Straight up until it stops rising.</summary>
    internal void Loft()
    {
        flight.Controls.Throttle = 1; if (flight.Active.Loadout.ActiveFuelKg <= 0) flight.Stage();
        do { StageWhenEmpty(); Tick(); } while (!Dead && T.VerticalSpeed >= 0);
        flight.Controls.Throttle = 0;
    }

    /// <summary>Burns along or against the motion until a condition holds.</summary>
    internal bool Burn(SasMode mode, Func<bool> until, double throttle = 1, int seconds = 1500)
    {
        flight.Controls.Frame = SpeedFrame.Orbit; flight.Controls.Sas = mode; Release(); flight.Controls.Throttle = 0;
        for (int i = 0; i < 400 * 50 && !Pointed(mode); i++) Tick();
        for (int i = 0; i < seconds * 50 && !Dead; i++)
        {
            if (until()) { flight.Controls.Throttle = 0; Tick(); return true; }
            flight.Controls.Throttle = throttle; StageWhenEmpty(); Tick();
        }
        flight.Controls.Throttle = 0; return false;
    }
    private bool Pointed(SasMode mode)
    {
        Vec3d nose = T.Orientation.Rotate(Vec3d.UnitY), v = T.Velocity.Normalized();
        return T.AngularVelocityBody.Length < .02 && (mode == SasMode.Retrograde ? -Vec3d.Dot(nose, v) : Vec3d.Dot(nose, v)) > .999;
    }

    /// <summary>From orbit to the ground: drops everything down to the capsule and lets the parachutes work.</summary>
    internal bool Return(double periapsis = 28000)
    {
        if (!Burn(SasMode.Retrograde, () => T.Orbit is { } o && o.PeriapsisAltitude < periapsis)) return false;
        while (flight.Active.Loadout.RemainingStages.FirstOrDefault() is { DeployInstanceIds: null }) { flight.Stage(); for (int i = 0; i < 100; i++) Tick(); }
        return Descend();
    }
    internal bool Descend(int seconds = 4000)
    {
        flight.Controls.Sas = SasMode.Retrograde; flight.Controls.Frame = SpeedFrame.Surface; Release(); bool opened = false;
        for (int i = 0; i < seconds * 50 && !Dead; i++)
        {
            // No atmosphere yet: let time pass quickly.
            flight.RequestedWarp = T.AltitudeDatum > 75000 ? 50 : 1;
            if (!opened && T.VerticalSpeed < 0 && T.Chutes == ChuteSafety.Safe && T.AltitudeDatum < 9000) { opened = true; while (flight.Active.Loadout.HasNextStage) flight.Stage(); flight.Controls.Sas = SasMode.Off; }
            Tick(); if (flight.Vessel.Mode == VesselMode.Landed) return !Dead;
        }
        return false;
    }
}
