using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Flight;

namespace Game.Tests;

/// <summary>Flies a session through player-equivalent controls while the campaign watches.</summary>
internal sealed class TestPilot(Campaign campaign, FlightSession flight)
{
    internal FlightTelemetry T => flight.Telemetry;
    internal bool Alive => flight.Active.Condition != HullCondition.Destroyed;

    internal void Step() { flight.Tick(); if (campaign.InFlight) campaign.Observe(flight); }

    internal void Steer(Vec3d direction)
    {
        Vec3d local = T.Orientation.Conjugate().Rotate(direction), w = T.AngularVelocityBody;
        flight.Controls.Pitch = Math.Clamp(local.Z * 4 - w.X * 6, -1, 1);
        flight.Controls.Yaw = Math.Clamp(-local.X * 4 - w.Z * 6, -1, 1);
        flight.Controls.Roll = Math.Clamp(-w.Y * 6, -1, 1);
    }
    internal void HandsOff() { flight.Controls.Pitch = flight.Controls.Yaw = flight.Controls.Roll = 0; flight.Controls.Throttle = 0; }

    internal bool Until(Func<bool> done, double seconds, Action? each = null)
    {
        double end = flight.Clock.CurrentSeconds + seconds;
        while (flight.Clock.CurrentSeconds < end) { if (done()) return true; if (!Alive) return false; each?.Invoke(); Step(); }
        return done();
    }

    internal bool Warp(Func<bool> done, double seconds, long rate)
    { flight.Controls.Sas = SasMode.Hold; bool result = Until(done, seconds, () => flight.RequestedWarp = rate); flight.RequestedWarp = 1; return result; }

    internal bool ToOrbit(double periapsis = 72000) => Until(() => T.Orbit is { } o && o.PeriapsisAltitude > periapsis, 3000, () =>
    {
        double altitude = T.AltitudeDatum, pitch = altitude < 800 ? 90 : Math.Max(2, 90 - 88 * Math.Pow((altitude - 800) / 45000, .55));
        bool coasting = T.Orbit is { ApoapsisAltitude: > 90000, PeriapsisAltitude: < 80000 } && altitude < 88000;
        if (altitude > 80) Steer(coasting || altitude > 60000 ? T.East : T.Up * Math.Sin(pitch * Math.PI / 180) + T.East * Math.Cos(pitch * Math.PI / 180));
        flight.Controls.Throttle = coasting ? 0 : 1;
        if (T.StageFuelKg < 1e-6 && flight.Active.Loadout.HasNextStage) flight.Stage();
    });

    /// <summary>Burns along a direction, recomputed each tick, until a condition holds.</summary>
    internal bool Burn(Func<Vec3d> direction, Func<bool> done, double throttle = 1, double seconds = 1200) => Until(done, seconds, () =>
    {
        var d = direction(); Steer(d); bool aligned = Vec3d.Dot(T.Orientation.Rotate(Vec3d.UnitY), d) > .998;
        flight.Controls.Throttle = aligned ? throttle : 0;
    });

    private bool Chutes => flight.Active.Loadout.Parts.Any(p => p.Definition.Id.StartsWith("chute", StringComparison.Ordinal));
    private int StagesLeft => flight.Active.Loadout.Assembly.Blueprint.Stages.Count - flight.Active.Loadout.State.NextStage;

    /// <summary>Straight up, lighting whatever comes next and keeping the parachute for later.</summary>
    internal void Climb() { Steer(T.Up); if (T.MaxThrustNewtons <= 0 && StagesLeft > (Chutes ? 1 : 0)) flight.Stage(); }

    /// <summary>Drops everything but the capsule, holds the shield to the fire and opens the parachutes in time.</summary>
    private bool Descend(double seconds)
    {
        for (int n = 0; n < 9 && StagesLeft > 1; n++) { flight.Stage(); Until(() => false, 1); }
        bool open = false, down = Until(() => T.Mode == VesselMode.Landed, seconds, () =>
        {
            if (!open) Steer(-T.SurfaceVelocity.Normalized()); else HandsOff();
            if (open || T.AltitudeDatum > 8000 || T.SurfaceSpeed > 280) return;
            open = true; while (flight.Active.Loadout.HasNextStage) flight.Stage();
        });
        HandsOff(); return down && Alive;
    }

    /// <summary>Falls tail first and brakes on the engine, touching down slowly. Under parachutes if there are any.</summary>
    internal bool Land(double seconds = 4000)
    {
        if (Chutes) return Descend(seconds);
        double feet = -flight.Active.Loadout.ContactPoints(flight.Active.GearDeployed).Min(p => p.Y);
        bool braking = false, down = Until(() => T.Mode == VesselMode.Landed, seconds, () =>
        {
            double g = flight.Vessel.Parent.GravitationalParameter / T.Position.LengthSquared, spare = Math.Max(.5, T.MaxThrustNewtons / T.MassKg - g);
            double height = Math.Max(.1, T.AltitudeTerrain - feet - .5), speed = T.SurfaceSpeed;
            // Path length, not height: a shallow entry has a long way left for the air to do the braking.
            double stop = speed * speed / (2 * height * Math.Max(1, speed / Math.Max(1, -T.VerticalSpeed)));
            Steer(speed > 3 && T.VerticalSpeed < -2 ? -T.SurfaceVelocity.Normalized() : T.Up);
            // Coast until most of the available braking is needed, then hold exactly that; creep the last metres.
            double wanted = T.VerticalSpeed >= 0 || T.AltitudeDatum > 15000 ? 0 : height < 6 ? g + (-T.VerticalSpeed - 1.2) * 2 : braking || stop > .6 * spare ? g + stop : 0;
            braking = wanted > 0; flight.Controls.Throttle = Math.Clamp(wanted * T.MassKg / Math.Max(1, T.MaxThrustNewtons), 0, 1);
        });
        HandsOff(); return down && Alive;
    }
}
