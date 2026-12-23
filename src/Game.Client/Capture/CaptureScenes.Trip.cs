using System;
using System.Collections.Generic;
using System.Linq;
using Game.Client.Screens;
using Game.Core.Flight;
using Game.Core.World;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    /// <summary>The trip planner at each of its stops, on the stock craft that suits it.</summary>
    private static IEnumerable<CaptureScene> TripScenes()
    {
        void Ask(FlightScreen f, string to)
        {
            StageAll(f.Session, f.Session.Vessel.Mode == Engine.Sim.VesselMode.Landed ? 99 : 2); f.ToggleMap(); f.Map.TravelTo(f.Session, to); f.Map.Desk.Finish(f.Session); f.Map.Frame(f.Session); f.Map.Camera.Pitch = .95; f.Map.Settle();
        }
        void Set(FlightScreen f) { var plan = f.Map.Desk.Plan!; f.Map.Desk.Accept(f.Session, plan.Options.FirstOrDefault()); f.Map.Desk.Finish(f.Session); }
        // Presses the panel's button and flies whatever it asks for, until it asks for a given kind of step.
        void Go(FlightScreen f, TripStep until, Func<bool>? enough = null)
        {
            var flight = f.Session; var desk = f.Map.Desk;
            for (int i = 0; i < 12 && desk.Plan is { } plan && plan.Step != until && enough?.Invoke() != true; i++)
            {
                if (plan.Step == TripStep.Coast) { string here = flight.Vessel.Parent.Name; flight.WarpTo(plan.NextSeconds!.Value + 1); while (flight.WarpTarget is not null || flight.Vessel.Parent.Name == here && flight.WarpTo(flight.Clock.CurrentSeconds + 60)) flight.Tick(); }
                else
                {
                    Set(f); flight.Controls.Sas = SasMode.Maneuver; flight.WarpTo(flight.Clock.CurrentSeconds + flight.Maneuver!.TimeToIgnition - 60); while (flight.WarpTarget is not null) flight.Tick();
                    while (flight.Maneuver is { } burn) { flight.Controls.Throttle = burn.TimeToIgnition > 0 ? 0 : Math.Clamp(burn.RemainingDeltaV / 15, .03, 1); flight.Tick(); }
                }
                do flight.Tick(); while (flight.Telemetry.ThrustNewtons > 0); desk.Finish(flight);
            }
            f.Map.Frame(flight); f.Map.Settle();
        }
        yield return new("trip-correct", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f => { Ask(f, "Rust"); Go(f, TripStep.Correct); }), Frames: 330);
        yield return new("trip-stop", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f => { Ask(f, "Luna"); Go(f, TripStep.Stop); }), Frames: 330);
        yield return new("trip-there", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f => { Ask(f, "Luna"); Go(f, TripStep.Arrived); }), Frames: 330);
        yield return new("trip-list", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f => { f.PlanTrip(); f.Map.Wanted = [("Rust", "Red weather", null)]; }));
        yield return new("trip-window", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f => Ask(f, "Rust")), Frames: 330);
        yield return new("trip-short", s => StageCraft(s, "firefly", LaunchKind.Orbit, 1, null, f => Ask(f, "Goliath")), Frames: 330);
        yield return new("trip-search", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f => { f.ToggleMap(); f.Map.TravelTo(f.Session, "Rust"); }), Frames: 1);
        yield return new("trip-set", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f => { Ask(f, "Rust"); Set(f); }), Frames: 330);
        yield return new("trip-luna", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f => { Ask(f, "Luna"); Set(f); }), Frames: 330);
        // The Visitor, two hundred days after it was found: two dates, and a job that wants it done before it reaches Terra.
        void Far(FlightScreen f, int day)
        {
            var flight = f.Session; StageAll(flight, 2); GoOnRails(flight); flight.AddEvents("visitor"); for (int i = 0; i < 20; i++) f.FixedTick();
            flight.WarpTo(day * 21600.0); while (flight.WarpTarget is not null) flight.Tick(); double due = 820 * 21600.0; f.Map.Wanted = [("Visitor", "Alongside", due)]; Ask(f, "Visitor");
            f.Map.Desk.Due = due; f.Map.Desk.Finish(flight);
        }
        yield return new("trip-visitor", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f => Far(f, 225)), Frames: 330);
        yield return new("trip-visitor-near", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f =>
        { Far(f, 225); string Here() => f.Session.Vessel.Parent.Name; for (int i = 0; i < 12 && Here() != "Visitor"; i++) Go(f, TripStep.Arrived, () => Here() == "Visitor"); }), Frames: 330);
        yield return new("trip-visitor-late", s => StageCraft(s, "sandpiper", LaunchKind.Orbit, 1, null, f => Far(f, 835)), Frames: 330);
        yield return new("trip-pad", s => StageCraft(s, "sandpiper", LaunchKind.Pad, 1, null, f => Ask(f, "Veil")), Frames: 330);
    }
}
