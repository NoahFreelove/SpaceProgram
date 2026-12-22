using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Tests;

/// <summary>There and back again, with the same controls a player has and the map's own prediction for navigation.</summary>
internal sealed partial class Autopilot
{
    private IReadOnlyList<TrajectoryPredictor.Leg> Ahead(in Vec3d kick)
    {
        var at = OrbitalMechanics.FromStateVectors(T.Position, T.Velocity + kick, flight.Vessel.Parent.GravitationalParameter, flight.Clock.CurrentSeconds);
        return TrajectoryPredictor.Predict(flight.Vessel.Parent, at, flight.Clock, new(flight.Clock.TickCount), 3);
    }
    /// <summary>Height of the closest point around a body the path reaches, or null when it never gets there.</summary>
    private double? Closest(string body, Vec3d kick = default)
    {
        var leg = Ahead(kick).FirstOrDefault(l => l.Body.Name == body); if (leg is null) return null;
        return leg.Elements.SemiMajorAxis * (1 - leg.Elements.Eccentricity) - leg.Body.Radius;
    }
    internal bool Coast(Func<bool> until, long warp, int limit = 400000)
    {
        flight.Controls.Throttle = 0; Release(); flight.Controls.Sas = SasMode.Hold; flight.RequestedWarp = 1; for (int i = 0; i < 1500 && T.AngularVelocityBody.Length > .002; i++) Tick();
        flight.Controls.Sas = SasMode.Off;
        for (int i = 0; i < limit && !Dead; i++) { if (until()) { flight.RequestedWarp = 1; return true; } flight.RequestedWarp = warp; Tick(); }
        flight.RequestedWarp = 1; return false;
    }

    /// <summary>Leaves a low orbit for a moon and stops at a low pass over it.</summary>
    internal bool Transfer(string moon, double pass = 30000)
    {
        var target = flight.System[moon]; double mu = flight.Vessel.Parent.GravitationalParameter;
        double Phase()
        {
            double far = target.Orbit!.Value.SemiMajorAxis, near = T.Position.Length, time = Math.PI * Math.Sqrt(Math.Pow((far + near) / 2, 3) / mu);
            Vec3d arrives = OrbitalMechanics.ToStateVectors(target.Orbit!.Value, flight.Clock.CurrentSeconds + time).Position;
            // Leave where the opposite point is where the moon will be, and only when the moon is near our own plane then.
            return Vec3d.Dot(-T.Position.Normalized(), arrives.Normalized());
        }
        if (!Coast(() => Phase() > .9985, 50)) return false;
        double least = double.MaxValue;
        bool Aimed() { if (T.Orbit is not { } o || o.ApoapsisAltitude < 8e6 && o.Elements.Eccentricity < 1) return false; double? c = Closest(moon); if (c is { } height) { bool passing = height > least + 5000; least = Math.Min(least, height); return height < pass || passing; } return o.ApoapsisAltitude > 2e7 || o.Elements.Eccentricity >= 1; }
        if (!Burn(SasMode.Prograde, Aimed, .5)) return false;
        return Closest(moon) is not null && Coast(() => T.BodyName == moon, 1000) && Trim(pass);
    }

    /// <summary>Small burns straight up or down until the closest approach is right.</summary>
    internal bool Trim(double height, double tolerance = 4000)
    {
        double Now() => T.Orbit!.PeriapsisAltitude;
        if (Math.Abs(Now() - height) < tolerance) return true;
        // Whichever sideways push raises the pass.
        Vec3d outward = T.Up; double up = Closest(T.BodyName, outward) ?? 0, down = Closest(T.BodyName, -outward) ?? 0; bool raise = Now() < height;
        return Burn(raise == up > down ? SasMode.RadialOut : SasMode.RadialIn, () => raise ? Now() >= height : Now() <= height, .2, 300);
    }

    internal bool Capture(double apoapsis = 60000)
    {
        double Need() { double r = T.Position.Length, mu = flight.Vessel.Parent.GravitationalParameter; return (T.OrbitalSpeed - Math.Sqrt(mu / r)) / Math.Max(.1, T.MaxThrustNewtons / T.MassKg); }
        if (!Coast(() => T.Orbit!.TimeToPeriapsis < 200, 50)) return false;
        flight.Controls.Sas = SasMode.Retrograde; while (T.Orbit!.TimeToPeriapsis is > 5 and < 1000 && T.Orbit.TimeToPeriapsis > Need() / 2) Tick();
        return Burn(SasMode.Retrograde, () => T.Orbit is { Elements.Eccentricity: < 1 } o && o.ApoapsisAltitude < apoapsis);
    }

    /// <summary>Lowers the orbit, then rides the thrust down to the ground.</summary>
    internal bool Land()
    {
        if (!Burn(SasMode.Retrograde, () => T.Orbit!.PeriapsisAltitude < -30000)) return false;
        flight.Controls.Frame = SpeedFrame.Surface; flight.Controls.Sas = SasMode.Retrograde; if (!flight.Active.GearDeployed) flight.ToggleGear();
        // Take the sideways speed off while there is still height to spare, then come down the last kilometres on the profile.
        flight.Controls.Throttle = 0; while (!Dead && T.AltitudeTerrain > 7000) Tick();
        while (!Dead && T.HorizontalSpeed > 15) { flight.Controls.Throttle = 1; StageWhenEmpty(); Tick(); if (flight.Vessel.Mode == VesselMode.Landed) return false; }
        double g = flight.Vessel.Parent.GravitationalParameter / Math.Pow(flight.Vessel.Parent.Radius, 2);
        for (int i = 0; i < 1500 * 50 && !Dead; i++)
        {
            StageWhenEmpty(); double limit = T.MaxThrustNewtons / T.MassKg, height = Math.Max(0, T.AltitudeTerrain - 2), wanted = Math.Sqrt(2 * Math.Max(.3, limit * .8 - g) * height) + 1.5;
            bool slow = T.SurfaceSpeed < 4;
            if (slow) { flight.Controls.Sas = SasMode.RadialOut; } else flight.Controls.Sas = SasMode.Retrograde;
            double speed = slow ? -T.VerticalSpeed : T.SurfaceSpeed;
            flight.Controls.Throttle = speed < wanted - 1 ? 0 : Math.Clamp((height > 0 ? .8 : g / limit) + (speed - wanted) * 2 / limit, 0, 1);
            Tick(); if (flight.Vessel.Mode == VesselMode.Landed) { flight.Controls.Throttle = 0; flight.Controls.Sas = SasMode.Off; return !Dead; }
        }
        return false;
    }

    internal bool LeaveSurface(double altitude = 25000)
    {
        flight.Controls.Sas = SasMode.Off; bool coasting = false;
        for (int i = 0; i < 1500 * 50 && !Dead; i++)
        {
            var o = T.Orbit; if (o is { } done && done.PeriapsisAltitude > altitude * .6) { flight.Controls.Throttle = 0; Release(); return true; }
            Vec3d level = (T.East - T.Up * Vec3d.Dot(T.East, T.Up)).Normalized(); coasting |= o?.ApoapsisAltitude > altitude;
            double speed = Math.Sqrt(flight.Vessel.Parent.GravitationalParameter / T.Position.Length) - T.HorizontalSpeed, burn = speed / Math.Max(.1, T.MaxThrustNewtons / T.MassKg);
            if (T.AltitudeTerrain > 30) Steer(coasting ? level : level + T.Up * (T.AltitudeTerrain < 500 ? 3 : .5)); else Release();
            flight.Controls.Throttle = !coasting || (o?.TimeToApoapsis ?? 0) < burn / 2 + 1 || T.VerticalSpeed < 0 ? 1 : 0; StageWhenEmpty(); Tick();
        }
        return false;
    }

    /// <summary>From orbit around a moon, back into the air of the planet it circles.</summary>
    internal bool ComeHome(string planet, double periapsis)
    {
        double Leaving(double extra) => Closest(planet, T.Velocity.Normalized() * extra) ?? double.MaxValue;
        // Look once round the orbit for the place where the least extra speed falls home, then wait for it.
        double cheapest = double.MaxValue; double start = T.TimeSeconds, period = 2 * Math.PI * Math.Sqrt(Math.Pow(T.Orbit!.Elements.SemiMajorAxis, 3) / flight.Vessel.Parent.GravitationalParameter);
        double Cost() { for (double extra = 200; extra < 450; extra += 25) if (Leaving(extra) < periapsis) return extra; return double.MaxValue; }
        int look = 0; bool Look() => look++ % 10 == 0;
        Coast(() => { if (Look()) cheapest = Math.Min(cheapest, Cost()); return T.TimeSeconds > start + period; }, 100);
        if (cheapest > 1000 || !Coast(() => Look() && Cost() <= cheapest, 100)) return false;
        double floor = double.MaxValue;
        if (!Burn(SasMode.Prograde, () => { double c = Leaving(0); bool past = c < 2e6 && c > floor + 20000; floor = Math.Min(floor, c); return c < periapsis || past; }, .6, 400)) return false;
        if (!Coast(() => T.BodyName == planet, 1000)) return false;
        return Math.Abs(T.Orbit!.PeriapsisAltitude - periapsis) < 3000 || Burn(T.Orbit!.PeriapsisAltitude > periapsis ? SasMode.Retrograde : SasMode.Prograde, Within(periapsis), .1, 200);
    }
    private Func<bool> Within(double periapsis) { bool high = T.Orbit!.PeriapsisAltitude > periapsis; return () => high ? T.Orbit!.PeriapsisAltitude <= periapsis : T.Orbit!.PeriapsisAltitude >= periapsis; }
}
