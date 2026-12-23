using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Platform;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    private static IEnumerable<object> PadStray(Thumbs t)
    {
        var f = t.Flight; var career = f.Map.Career!; string wanted = career.Strays.Offers[1].Name; yield return t.Shot("flying", 60); yield return t.Do(GameAction.ToggleMap); yield return t.Shot("map", 60);
        yield return t.Press(PadButton.Back); yield return t.Shot("trip", 200); yield return t.Choose("stray-" + career.Strays.Offers[1].Stray.Id); yield return t.Shot("other", 30); yield return t.Choose("Go by way of " + wanted); yield return t.Shot("burn", 60);
        yield return t.Choose("Never mind"); yield return t.Shot("not", 60); yield return t.Choose("Go by way of"); yield return t.Choose("Warp to the burn"); yield return t.Hand.Seconds(4); yield return t.Shot("warping", 10);
        yield return t.Press(PadButton.East); yield return t.Shot("closed", 40); bool going = career.Visiting is not null && f.Session.Plan.Next is not null; Console.WriteLine($"  on the way to one: {going}, map open: {f.MapOpen}"); if (!going) Environment.ExitCode = 1;
    }

    /// <summary>A crossing in a career, from the burn that starts it to whatever turns up on the way.</summary>
    private static IEnumerable<CaptureScene> StrayScenes()
    {
        FlightScreen Leave(GameServices s, string id, string to)
        {
            var career = Fresh(s); var c = career.Campaign; c.State.Funds = 171_000; c.State.Act = 3; c.State.Active.Clear(); foreach (string t in c.Content.Tech.Keys) c.State.Tech.Add(t);
            foreach (var m in c.Content.Missions.Values.Where(m => m.Act <= 2 || m.Id is "postcards-from-rust" or "questions-from-the-floor" or "the-leak")) c.State.Completed[m.Id] = new(0, m.Title, m.Reward, 0, 1);
            c.AdvanceTime(1); foreach (string mission in new[] { "lost-property", "combed-sand" }) if (c.CanAccept(mission)) c.Accept(mission); career.MarkSeen("act-3"); c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName, o.Site);
            var design = s.Content.Get<CraftDesign>("crafts", id); if (career.Launch(new(c.Content.Parts.Catalog.Build(design), design.Name), design) is { } problem) throw new InvalidOperationException(problem);
            var f = CareerFlow.FlightScreenFor(s, career); StageAll(f.Session, 2); f.Session.ToggleSolarPanels(); f.Session.Target = to; Burn(f, TransferPlanner.Next(f.Session, to, 60000)!);
            while (f.Session.Vessel.Parent.Name != "Sun") { f.Session.RequestedWarp = 1000; f.FixedTick(); } f.Session.RequestedWarp = 1; career.Waiting.Clear(); return f;
        }
        void Burn(FlightScreen f, PlannedBurn? burn)
        {
            var flight = f.Session; if (burn is not null) { flight.Plan.Clear(); flight.Plan.Add(burn.Node); } flight.Controls.Sas = SasMode.Maneuver; f.FixedTick(); if (flight.Maneuver is not { } m) return;
            if (m.TimeToIgnition > 90) { flight.WarpTo(flight.Clock.CurrentSeconds + m.TimeToIgnition - 60); while (flight.WarpTarget is not null) f.FixedTick(); }
            while (flight.Maneuver is { } left) { flight.Controls.Throttle = left.TimeToIgnition > 0 ? 0 : Math.Clamp(left.RemainingDeltaV / 12, .02, 1); f.FixedTick(); }
            flight.Controls.Throttle = 0; do f.FixedTick(); while (flight.Telemetry.ThrustNewtons > 0); for (int i = 0; i < 200; i++) f.FixedTick();
        }
        // Waits as a player does: warp until something stops it.
        void Wait(FlightScreen f, Func<bool> until)
        { var c = f.Map.Career!; for (int n = 0; n < 40 && !until(); n++) { f.Session.RequestedWarp = 100000; do { f.FixedTick(); c.Strays.Finish(); } while (f.Session.RequestedWarp > 1 && !until()); } f.Session.RequestedWarp = 1; f.FixedTick(); c.Strays.Finish(); }
        void Map(FlightScreen f, double pitch = 1.1) { if (!f.MapOpen) f.ToggleMap(); f.Map.TravelTo(f.Session, f.Session.Target!); f.Map.Desk.Finish(f.Session); f.Map.Frame(f.Session); f.Map.Camera.Pitch = pitch; f.Map.Settle(); }
        FlightScreen Found(GameServices s, int offers = 1, string craft = "sandpiper", string to = "Rust") { var f = Leave(s, craft, to); Wait(f, () => f.Map.Career!.Strays.Offers.Count >= offers); return f; }
        StrayOffer? Of(FlightScreen f, string? kind) => f.Map.Career!.Strays.Offers.FirstOrDefault(o => kind is null || o.Stray.Kind.Id == kind);
        FlightScreen Going(GameServices s, string? kind = null) { var f = Leave(s, "sandpiper", "Rust"); Wait(f, () => Of(f, kind) is not null); var c = f.Map.Career!; if (c.Visit(f.Session, Of(f, kind)!.Stray.Id) is { } trouble) throw new InvalidOperationException(trouble); return f; }
        FlightScreen Near(GameServices s, int ticks, string? kind = null) { var f = Going(s, kind); Burn(f, null); Wait(f, () => f.Map.Career!.Beside is not null); for (int i = 0; i < ticks; i++) f.FixedTick(); return f; }

        yield return new("stray-found", s => { var f = Found(s); Map(f); return f; }, Frames: 330);
        yield return new("stray-choice", s => { var f = Found(s, 2); Map(f); return f; }, Frames: 330);
        yield return new("stray-button", s => { var f = Found(s, 2); Map(f); f.Map.ShowTrip(false); return f; }, Frames: 330);
        yield return new("stray-aimless", s =>
        {
            var f = Found(s, 2); f.Session.Target = null; f.FixedTick(); f.Map.Career!.Strays.Finish(); f.ToggleMap(); f.Map.Desk.Go(null); f.Map.ShowStrays(f.Session); f.Map.Frame(f.Session); f.Map.Camera.Pitch = 1.1; f.Map.Settle(); return f;
        }, Frames: 330);
        yield return new("stray-burn", s => { var f = Going(s); Map(f); return f; }, Frames: 330);
        yield return new("stray-course", s => { var f = Going(s); Burn(f, null); Map(f); return f; }, Frames: 330);
        // Closest, and as the camera sees it.
        FlightScreen Closest(GameServices s, string? kind, bool watch)
        {
            var f = Near(s, 0, kind); var c = f.Map.Career!; for (double last = double.MaxValue; c.Beside is { } b && b.Distance < last; ) { last = b.Distance; for (int i = 0; i < 100; i++) f.FixedTick(); }
            if (watch) f.WatchEvent(); return f;
        }
        yield return new("stray-pass", s => Closest(s, null, false)); yield return new("stray-watch-ice", s => Closest(s, "ice", true)); yield return new("stray-watch-stone", s => Closest(s, "stone", true)); yield return new("stray-watch-iron", s => Closest(s, "iron", true));
        // The same with a pad and nothing else, from the notice to the stray itself.
        yield return Played("pad-stray", s => Found(s, 2), h => PadStray(new Thumbs(h)));
        // At home afterwards: the shelf, the room for it, and what it is good for.
        Career Traced(GameServices s)
        {
            var career = Before(s, "one-long-table", 171_000, 716); var c = career.Campaign; int n = 0;
            foreach (var field in c.Strays.Fields) for (int i = 0; i < 5; i++)
            {
                var stray = field[i * 977 + 3]; double at = c.State.TimeSeconds - (5 - i) * 61 * 21600 - 9000; var found = new FoundStray(field.NameFor(i), at);
                c.State.Strays[stray.Id] = i < 3 ? found with { PassedAt = at + 40 * 21600, Distance = 41_000 + 713_000 * n++, By = i == 0 ? "Long Look" : "Sandpiper" } : found;
                if (i < 3) { c.State.Collected[$"imaging/{stray.Kind.Name}/Space/any"] = 5; c.State.Statistics["straysPassed"] = n; }
            }
            c.State.Flags["strays"] = "traced"; c.AdvanceTime(1); career.Waiting.Clear(); return career;
        }
        yield return Visit("stray-shelf", s => AtHome(s, Traced(s)), 260, "click door5", "click tab1", "click bSun", "wait 80");
        yield return Visit("stray-works", s => AtHome(s, Traced(s)), 190, "click door6", "click tab1", "wait 40");
        yield return Visit("stray-table", s => AtHome(s, Traced(s)), 170, "click door1", "wait 40", "click Decide…", "wait 60", "hover choice2");
        yield return new("stray-near", s => { var f = Near(s, 0); Map(f); return f; }, Frames: 330);
    }
}
