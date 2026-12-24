using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Scripts;
using Game.Core.Vehicles;
using Game.Core.World;

namespace Game.Tests;

/// <summary>Between worlds, by the numbers the transfer planner hands to the map: accept the burn it suggests, warp to it, hold the marker.</summary>
internal sealed partial class Autopilot
{
    internal readonly System.Collections.Generic.List<string> Journal = [];
    private double Day => flight.Clock.CurrentSeconds / 21600;

    /// <summary>One planned burn, start to finish.</summary>
    internal bool Fly(PlannedBurn? burn)
    {
        if (burn is null || Dead) { Journal.Add($"day {Day:0.0}: no burn to fly at {T.BodyName}"); return false; }
        flight.Plan.Clear();
        if (Computer is { } program) { flight.Plan.Add(burn.Node); flight.Controls.Throttle = 0; Release(); return Compute(program) && flight.Maneuver is null; }
        flight.Plan.Add(burn.Node); flight.Controls.Throttle = 0; Release(); flight.Controls.Sas = SasMode.Hold; for (int i = 0; i < 1500 && T.AngularVelocityBody.Length > .002; i++) Tick();
        flight.Controls.Sas = SasMode.Off; Tick();
        if (flight.Maneuver is not { } first) return false;
        if (first.TimeToIgnition > 240) { flight.WarpTo(flight.Clock.CurrentSeconds + first.TimeToIgnition - 180); while (flight.WarpTarget is not null && !Dead) Tick(); }
        flight.Controls.Sas = SasMode.Maneuver; while (!Dead && flight.Maneuver is { TimeToIgnition: > 0 }) Tick();
        // Gentle enough at the end of a small correction to stop on the mark.
        double full = T.MaxThrustNewtons / Math.Max(1, T.MassKg);
        for (int i = 0; i < 3000 * 50 && !Dead && flight.Maneuver is { } m; i++) { flight.Controls.Throttle = Math.Clamp(m.RemainingDeltaV / Math.Max(.1, full), .02, 1); StageWhenEmpty(); Tick(); }
        bool done = flight.Maneuver is null; flight.Controls.Throttle = 0; flight.Controls.Sas = SasMode.Off;
        Journal.Add($"day {Day:0.0}: {burn.Purpose}, {burn.DeltaV:0} m/s, {T.TotalDeltaV:0} m/s left{(done ? "" : $" (NOT FINISHED: {flight.Maneuver?.RemainingDeltaV:0.0} m/s to go, thrust {T.ThrustNewtons:0} N, {T.Condition}, charge {T.ChargeJoules:0} J, turning {T.AngularVelocityBody.Length:0.000})")}"); return done;
    }

    /// <summary>Set to have burns carried out by a program of the craft's own computer, with nobody at the controls.</summary>
    internal ScriptProgram? Computer { get; set; }
    private bool Compute(ScriptProgram program)
    {
        var script = flight.Computer.Start(program); for (int i = 0; i < 3_000_000 && script.Machine is not null && !Dead; i++) Tick();
        Journal.Add($"day {Day:0.0}: program {program.Id}: {script.State} {script.Problem} {T.TotalDeltaV:0} m/s left"); return script.State == ScriptState.Finished;
    }

    /// <summary>Warps along the present path to the moment another world takes over, as the map shows it.</summary>
    internal bool Until(string body, double days = 4000)
    {
        double end = flight.Clock.CurrentSeconds + days * 21600;
        while (!Dead && T.BodyName != body && flight.Clock.CurrentSeconds < end)
        {
            var next = Ahead(Vec3d.Zero).FirstOrDefault(l => l.Body.Name != T.BodyName);
            if (next is null || !flight.WarpTo(flight.Clock.ToSeconds(next.StartTick) + .1)) break;
            string here = T.BodyName; while (flight.WarpTarget is not null && !Dead) Tick(); for (int i = 0; i < 100 && T.BodyName == here; i++) Tick();
        }
        Journal.Add($"day {Day:0.0}: {(T.BodyName == body ? "at" : "NOT at")} {body}"); return T.BodyName == body;
    }

    /// <summary>From low orbit to another planet's neighbourhood: leave at the window, trim the aim on the way.</summary>
    internal bool Voyage(string planet, double pass, double? arriveBy = null)
    {
        string home = T.BodyName; if (!Fly(TransferPlanner.Next(flight, planet, pass, arriveBy)) || !Until(flight.System[home].Parent!.Name)) return false;
        return Steer(planet, pass);
    }
    /// <summary>Whether something has turned up that wants an answer, and the answer: true when the craft has been somewhere else in the meantime.</summary>
    internal Func<bool>? Called, Detour;
    /// <summary>The rest of the way, once the craft is on its own round the Sun.</summary>
    internal bool Steer(string planet, double pass)
    {
        flight.Target = planet; double late = 0;
        for (int n = 0; n < 2; n++)
        {
            // Whoever goes by way of something sets the course for the planet again afterwards.
            if (Detour?.Invoke() == true) n = 0;
            // The first correction early, while it is cheap; the second late, when it is exact.
            if (n == 1) { bool called = false; if (!Coast(() => (called = Called?.Invoke() == true) || Remaining(planet) < late, 1000000)) return false; if (called) { n--; continue; } }
            if (T.BodyName == planet) break;
            if (TransferPlanner.Next(flight, planet, pass) is { DeltaV: > .3 } trim && !Fly(trim)) return false;
            if (n == 0) late = Remaining(planet) * .15;
        }
        return Until(planet);
    }
    /// <summary>Seconds until the craft is as near the planet as this path brings it.</summary>
    private double Remaining(string planet)
    {
        if (T.BodyName == planet || T.Orbit is not { } o) return 0; var to = flight.System[planet]; double now = flight.Clock.CurrentSeconds;
        return TrajectoryPlan.Closest(flight.Vessel.Parent, o.Elements, t => to.ParentRelativeState(t), now, now + Math.Min(o.Elements.IsHyperbolic ? double.MaxValue : o.Elements.Period, to.Orbit!.Value.Period)).TimeSeconds - now;
    }

    /// <summary>From the edge of a planet's neighbourhood into a low orbit of it.</summary>
    internal bool Settle(string planet, double pass)
    {
        for (int n = 0; n < 3 && T.Orbit is not { Eccentricity: < .1 }; n++) if (!Fly(TransferPlanner.Next(flight, planet, pass))) return false;
        return T.Orbit is { Eccentricity: < .1 };
    }

    /// <summary>From low orbit to a low orbit of the moon, burn by suggested burn.</summary>
    internal bool ToMoon(string moon, double pass = 30000)
    {
        // One correction on the way: a second's error in the first burn is a hundred kilometres at the moon.
        if (!Fly(TransferPlanner.Next(flight, moon, pass)) || TransferPlanner.Next(flight, moon, pass) is { DeltaV: > .3 } trim && !Fly(trim) || !Until(moon, 40)) return false;
        if (Math.Abs(T.Orbit!.PeriapsisAltitude - pass) > 4000 && !Fly(TransferPlanner.SetPeriapsis(flight.Vessel.Parent, T.Orbit.Elements, flight.Clock, flight.Clock.CurrentSeconds + 400, pass))) return false;
        return Fly(TransferPlanner.Capture(flight.Vessel.Parent, T.Orbit!.Elements, flight.Clock));
    }

    /// <summary>Waits until a place is the right distance ahead, then lands. How far the descent carries depends on the orbit, so that is a parameter.</summary>
    internal bool LandNear(double longitude, double leadDegrees)
    {
        double Ahead() { double d = Math.IEEERemainder(longitude - T.LongitudeDegrees, 360); return d < 0 ? d + 360 : d; }
        return Coast(() => Math.Abs(Ahead() - leadDegrees) < 2, 10) && Down();
    }
    private bool Down()
    {
        // A transfer stage with a cupful left in it is no undercarriage.
        while (NextIsNoParachute && (T.StageDeltaV < 700 && T.TotalDeltaV - T.StageDeltaV > 900 || StageAnalysis.CommandOf(StageAnalysis.NextSteps(flight.Active.Loadout)) == StageCommand.Jettison)) { flight.Stage(); for (int i = 0; i < 100; i++) Tick(); }
        bool down = Land(); Journal.Add($"day {Day:0.0}: {(down ? "landed" : "CRASHED")} at {T.LatitudeDegrees:0.0}, {T.LongitudeDegrees:0.0} on {T.BodyName}, {T.MassKg:0} kg, {T.TotalDeltaV:0} m/s left"); return down;
    }

    internal double Apoapsis => T.Orbit?.ApoapsisAltitude ?? 0;

    /// <summary>Swings a low circular orbit round to a steeper one.</summary>
    internal bool Tilt(double degrees)
    {
        double angle = degrees * Math.PI / 180, speed = T.OrbitalSpeed;
        return Fly(new(new(flight.Clock.TickCount + 900 * 50, new(speed * (Math.Cos(angle) - 1), speed * Math.Sin(angle), 0)), "Tilt the orbit", 2 * speed * Math.Sin(angle / 2), flight.Clock.CurrentSeconds + 900));
    }

    /// <summary>Lands from an orbit of any slope once the ground some way ahead is near enough to a place.</summary>
    internal bool LandWithin(double latitude, double longitude, double metres, double leadDegrees = 69)
    {
        const double Rad = Math.PI / 180; double lead = leadDegrees * Rad;
        double Miss()
        {
            Vec3d north = Vec3d.Cross(T.Up, T.East); double azimuth = Math.Atan2(Vec3d.Dot(T.Velocity, T.East), Vec3d.Dot(T.Velocity, north)), lat = T.LatitudeDegrees * Rad;
            double there = Math.Asin(Math.Sin(lat) * Math.Cos(lead) + Math.Cos(lat) * Math.Sin(lead) * Math.Cos(azimuth));
            double lon = T.LongitudeDegrees * Rad + Math.Atan2(Math.Sin(azimuth) * Math.Sin(lead) * Math.Cos(lat), Math.Cos(lead) - Math.Sin(lat) * Math.Sin(there));
            double to = latitude * Rad; return flight.Vessel.Parent.Radius * Math.Acos(Math.Clamp(Math.Sin(there) * Math.Sin(to) + Math.Cos(there) * Math.Cos(to) * Math.Cos(lon - longitude * Rad), -1, 1));
        }
        return Coast(() => Miss() < metres, 50) && Down();
    }

    private bool NextIsNoParachute => flight.Active.Loadout.HasNextStage && StageAnalysis.NextSteps(flight.Active.Loadout).All(s => s.Act != StageAct.OpenParachute);

    /// <summary>From orbit round a moon into the air of its planet, and down.</summary>
    internal bool HomeFrom(string moon, double periapsis = 28000)
    {
        string planet = flight.System[moon].Parent!.Name; if (!Fly(TransferPlanner.FromMoon(flight.Vessel.Parent, T.Orbit!.Elements, flight.Clock, periapsis)) || !Until(planet, 40)) return false;
        if (Math.Abs(T.Orbit!.PeriapsisAltitude - periapsis) > 2000 && !Fly(TransferPlanner.SetPeriapsis(flight.Vessel.Parent, T.Orbit.Elements, flight.Clock, flight.Clock.CurrentSeconds + 400, periapsis))) return false;
        while (NextIsNoParachute) { flight.Stage(); for (int i = 0; i < 100; i++) Tick(); }
        bool down = Descend(60000); Journal.Add($"day {Day:0.0}: {(down ? "home" : "LOST")}, {flight.Active.Condition}"); return down;
    }
}
