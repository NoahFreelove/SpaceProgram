using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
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
        flight.Plan.Add(burn.Node); flight.Controls.Throttle = 0; Release(); flight.Controls.Sas = SasMode.Hold; for (int i = 0; i < 1500 && T.AngularVelocityBody.Length > .002; i++) Tick();
        flight.Controls.Sas = SasMode.Off; Tick();
        if (flight.Maneuver is not { } first) return false;
        if (first.TimeToIgnition > 240) { flight.WarpTo(flight.Clock.CurrentSeconds + first.TimeToIgnition - 180); while (flight.WarpTarget is not null && !Dead) Tick(); }
        flight.Controls.Sas = SasMode.Maneuver; while (!Dead && flight.Maneuver is { TimeToIgnition: > 0 }) Tick();
        // Gentle enough at the end of a small correction to stop on the mark.
        double full = T.MaxThrustNewtons / Math.Max(1, T.MassKg);
        for (int i = 0; i < 3000 * 50 && !Dead && flight.Maneuver is { } m; i++) { flight.Controls.Throttle = Math.Clamp(m.RemainingDeltaV / Math.Max(.1, full), .02, 1); StageWhenEmpty(); Tick(); }
        bool done = flight.Maneuver is null; flight.Controls.Throttle = 0; flight.Controls.Sas = SasMode.Off;
        Journal.Add($"day {Day:0.0}: {burn.Purpose}, {burn.DeltaV:0} m/s, {T.TotalDeltaV:0} m/s left{(done ? "" : " (NOT FINISHED)")}"); return done;
    }

    /// <summary>Warps along the present path until another world takes over.</summary>
    internal bool Until(string body, double days = 4000)
    {
        double end = flight.Clock.CurrentSeconds + days * 21600;
        bool there = Coast(() => T.BodyName == body || flight.Clock.CurrentSeconds > end, 1000000) && T.BodyName == body; Journal.Add($"day {Day:0.0}: {(there ? "at" : "NOT at")} {body}"); return there;
    }

    /// <summary>From low orbit to another planet's neighbourhood: leave at the window, trim the aim on the way.</summary>
    internal bool Voyage(string planet, double pass, double? arriveBy = null)
    {
        string home = T.BodyName; if (!Fly(TransferPlanner.Next(flight, planet, pass, arriveBy)) || !Until(flight.System[home].Parent!.Name)) return false;
        var orbit = flight.System[planet];
        for (int n = 0; n < 2; n++)
        {
            // The first correction early, while it is cheap; the second late, when it is exact.
            double left = Remaining(planet); if (n == 1 && !Coast(() => Remaining(planet) < left * .15, 1000000)) return false;
            if (T.BodyName == planet) break;
            if (TransferPlanner.Next(flight, planet, pass) is { DeltaV: > .3 } trim && !Fly(trim)) return false;
        }
        return Until(planet);
    }
    /// <summary>Seconds until the craft is as near the planet as this path brings it.</summary>
    private double Remaining(string planet)
    {
        if (T.BodyName == planet || T.Orbit is not { } o) return 0; var to = flight.System[planet]; double now = flight.Clock.CurrentSeconds;
        return TrajectoryPlan.Closest(flight.Vessel.Parent, o.Elements, t => to.ParentRelativeState(t), now, now + Math.Min(o.Elements.IsHyperbolic ? double.MaxValue : o.Elements.Period, to.Orbit!.Value.Period)).TimeSeconds - now;
    }
}
