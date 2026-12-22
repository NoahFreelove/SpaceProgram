using System;
using System.Linq;
using Engine.Core;
using Game.Core.Flight;
using Game.Core.World;

namespace Game.Tests;

/// <summary>Meeting and docking the way a player does: the trip panel's burns down to a stone's throw, then the docking instrument, the dock hold and the thruster keys.</summary>
internal sealed partial class Autopilot
{
    /// <summary>Takes the desk's suggestions until it says that the other craft is alongside.</summary>
    internal bool Meet(TripDesk desk, string craft)
    {
        flight.SelectTarget(craft); desk.Go(craft);
        for (int steps = 0; steps < 24 && !Dead; steps++)
        {
            do Tick(); while (T.ThrustNewtons > 0); desk.Refresh(); desk.Finish(flight);
            if (desk.Plan is not { } plan) { Journal.Add($"no plan: {desk.Problem}"); return false; }
            var m = plan.Meeting;
            Journal.Add($"day {Day:0.00}: [{plan.Step}] {m?.Distance:0} m from {craft}, {m?.RelativeSpeed:0.0} m/s{(m?.Pass is { } p ? $", passing at {p.Distance:0} m" : "")} {plan.Problem ?? desk.Problem}");
            if (plan.Step == TripStep.Arrived) return true; if (plan.Problem is not null || plan.Step == TripStep.Launch) return false;
            desk.Accept(flight, plan.Options.MinBy(o => o.LeaveDeltaV + o.StopDeltaV));
            if (flight.Plan.Next is null || desk.Placed is not { } burn) { Journal.Add($"no burn: {desk.Problem}"); continue; }
            if (!Fly(burn)) return false;
        }
        return false;
    }

    /// <summary>In front of the port first, then onto its axis, then slowly in. Reads nothing but the docking instrument.</summary>
    internal bool Dock(string craft, int seconds = 1500)
    {
        flight.SelectTarget(craft); flight.Controls.Rcs = true; flight.Controls.Sas = SasMode.Dock; flight.Controls.Throttle = 0; Release();
        double start = flight.Clock.CurrentSeconds, full = T.MonopropellantKg, gas = full;
        for (int i = 0; i < seconds * 50 && !Dead; i++)
        {
            if (flight.DockedHere.Count > 0) { Journal.Add($"docked after {flight.Clock.CurrentSeconds - start:0} s with {full - gas:0.0} kg of gas"); return true; }
            gas = T.MonopropellantKg; if (T.Docking is not { } d) { flight.Controls.Translate = Vec3d.Zero; Tick(); continue; }
            double Pace(double off, double most) => Math.Clamp(off * .1, -most, most); bool near = d.Offset < 1.2, clear = d.Ahead > 9;
            double closing = !d.Square ? 0 : near ? Math.Clamp(d.Ahead * .08, .12, .5) : Pace(d.Ahead - 14, 1), right = clear || near ? Pace(d.Right, 1.2)
                : 0, up = clear || near ? Pace(d.Up, 1.2) : 0;
            if (d.Ahead < 3 && d.Offset > .6 * d.Reach) closing = Math.Min(closing, 0); // not on the line yet: wait for it
            double Push(double want, double have) => Math.Abs(want - have) < .012 ? 0 : Math.Clamp((want - have) * 6, -1, 1);
            flight.Controls.Translate = d.Held ? Vec3d.Zero : flight.FromPort(new(Push(right, d.DriftRight), Push(closing, d.Closing), Push(up, d.DriftUp)));
            Tick();
            if (i % 1500 == 0) Journal.Add($"   {i / 50} s: ahead {d.Ahead:0.0}, right {d.Right:0.0}, up {d.Up:0.0}, closing {d.Closing:0.00}, tilt {d.Tilt * 57.3:0.0}°");
        }
        Journal.Add("never docked"); flight.Controls.Translate = Vec3d.Zero; return false;
    }

    /// <summary>Lets go and backs off until there is room to turn.</summary>
    internal bool Leave(string port)
    {
        if (!flight.Undock(port)) return false; flight.Controls.Rcs = true; string other = flight.Crafts.First(c => c != flight.Active).VesselName;
        flight.SelectTarget(other); flight.Controls.Sas = SasMode.Hold;
        for (int i = 0; i < 120 * 50 && !Dead; i++)
        { double speed = flight.TargetInfo!.RelativeVelocity.Length, far = flight.TargetInfo.Distance; flight.Controls.Translate = new(0, speed < 1 ? -1
            : 0, 0); Tick(); if (far > 60) break; }
        flight.Controls.Translate = Vec3d.Zero; Tick(); return flight.TargetInfo!.Distance > 60;
    }
}
