using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    /// <summary>A career flight with the Pantry already up there: two real launches, both starting in orbit.</summary>
    private static FlightScreen Neighbours(GameServices s, double higher, double waitDays, string visitor = "calling-card", Career? career = null)
    {
        career ??= Fresh(s); var c = career.Campaign; c.State.Funds = 2e6; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        foreach (string id in new[] { "opening", "act-1" }) career.MarkSeen(id);
        c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName, o.Site);
        var store = c.BeginFlight(new(c.Content.Parts.Catalog.Build(s.Content.Get<CraftDesign>("crafts", "pantry")), "Pantry")); StageAll(store, 0);
        store.ToggleSolarPanels(); Tick(c, store, 100);
        Place(store, store.Active, higher, 0); Tick(c, store, 5); c.EndFlight(store); c.AdvanceTime(waitDays * career.Calendar.DaySeconds);
        var design = s.Content.Get<CraftDesign>("crafts", visitor);
        if (career.Launch(new(c.Content.Parts.Catalog.Build(design), design.Name, ["rendell"]),
            design) is { } problem) throw new InvalidOperationException(problem);
        career.Waiting.Clear(); var screen = CareerFlow.FlightScreenFor(s, career); StageAll(screen.Session, 2); screen.Session.ToggleSolarPanels();
        Tick(c, screen.Session, 100); return screen;
    }
    /// <summary>The day the door is ready: nothing else on offer.</summary>
    private static Career Errand(GameServices s)
    {
        var career = Fresh(s); var c = career.Campaign; c.State.Act = 2; c.State.Active.Clear();
        foreach (var m in c.Content.Missions.Values.Where(m => m.Act <= 2 && m.Id != "a-cup-of-sugar")) c.State.Completed[m.Id] = new(0, m.Title, m.Reward, 0,
            1);
        career.MarkSeen("act-2"); career.Save(); return career.Store.Read(s.Content, career.Folder);
    }
    /// <summary>Back at the desk with the pair still up there.</summary>
    private static Career Moored(GameServices s)
    {
        var career = Errand(s); foreach (string id in career.Campaign.Content.Tech.Keys) career.State.Tech.Add(id); career.State.Funds = 2e6;
        var f = Neighbours(s, 140000, 1.3, career: career); Beside(f, "Pantry", "door", .5, .02, .02, .01, .05, .2);
        f.Session.Controls.Sas = SasMode.Dock;
        for (int i = 0; i < 3000 && f.Session.DockedHere.Count == 0; i++) Tick(career.Campaign, f.Session, 1);
        career.EndFlight(); career.Waiting.Clear(); return career;
    }
    private static void Tick(Campaign c, FlightSession f, int ticks) { for (int i = 0; i < ticks; i++) { f.Tick(); c.Observe(f); } }

    /// <summary>Puts a craft on a round orbit at a height.</summary>
    private static void Place(FlightSession f, FlightCraft craft, double height, double angle)
    {
        var vessel = f.VesselOf(craft); double now = f.Clock.CurrentSeconds, r = vessel.Parent.Radius + height, mu = vessel.Parent.GravitationalParameter;
        if (vessel.Mode == VesselMode.Physics) f.Controller.SwitchToRails(vessel);
        var at = vessel.ParentRelativeState(now); Vec3d up = at.Position.Normalized(), along = (at.Velocity - up * Vec3d.Dot(at.Velocity, up)).Normalized();
        f.Controller.SetRailsOrbit(vessel, OrbitalMechanics.FromStateVectors((up * Math.Cos(angle) + along * Math.Sin(angle)) * r,
            (along * Math.Cos(angle) - up * Math.Sin(angle)) * Math.Sqrt(mu / r), mu, now));
    }

    /// <summary>Port to port with another craft, a little off in every way there is.</summary>
    private static void Beside(FlightScreen f, string target, string port, double gap, double right, double up, double tilt, double roll, double closing)
    {
        var s = f.Session; var other = s.VesselOf(s.Crafts.First(c => c.VesselName == target)); var craft = s.Crafts.First(c => c.VesselName == target);
        double now = s.Clock.CurrentSeconds; if (other.Mode == VesselMode.Physics) s.Controller.SwitchToRails(other);
        var at = other.ParentRelativeState(now); QuatD turn = other.ParentRelativeAttitude(now).Orientation;
        var face = craft.Loadout.Assembly.FaceOf(craft.Loadout[port].Index)!.Value;
        Vec3d axis = turn.Rotate(face.Axis), top = turn.Rotate(face.Up), side = Vec3d.Cross(axis, top), mouth = turn.Rotate(face.Position - other.CenterOfMass);
        var own = s.Vessel; var mine = s.Active.Loadout.Assembly.FaceOf(s.Active.Loadout["door"].Index)!.Value;
        QuatD facing = QuatD.FromAxisAngle(top, tilt) * QuatD.FromAxisAngle(axis, roll) * QuatD.FromToRotation(mine.Axis, -axis);
        if (own.Mode == VesselMode.Physics) s.Controller.SwitchToRails(own);
        s.Controller.SetRailsOrbit(own, OrbitalMechanics.FromStateVectors(at.Position + mouth + axis * gap + side * right
            + top * up - facing.Rotate(mine.Position - own.CenterOfMass), at.Velocity - axis * closing, own.Parent.GravitationalParameter, now));
        s.Controller.SetAttitude(own, facing.Normalized(), Vec3d.Zero); s.Controls.Sas = SasMode.Hold; s.SelectTarget(target, port);
    }

    private static IEnumerable<CaptureScene> MeetingScenes()
    {
        void Ask(FlightScreen f, string to, double pitch = .95)
        { f.MeetWith(to); f.Map.Desk.Finish(f.Session); f.Map.Frame(f.Session); f.Map.Camera.Pitch = pitch; f.Map.Settle(); }
        void Follow(FlightScreen f, Func<TripPlan, bool> until)
        {
            var flight = f.Session; var desk = f.Map.Desk;
            for (int i = 0; i < 14 && desk.Plan is { Problem: null } plan && !until(plan) && plan.Step != TripStep.Arrived; i++)
            {
                desk.Accept(flight, plan.Options.MinBy(o => o.LeaveDeltaV + o.StopDeltaV)); if (flight.Maneuver is { } m)
                {
                    flight.Controls.Sas = SasMode.Maneuver;
                    if (m.TimeToIgnition > 90) { flight.WarpTo(flight.Clock.CurrentSeconds
                        + m.TimeToIgnition - 60); while (flight.WarpTarget is not null) f.FixedTick(); }
                    while (flight.Maneuver is { } burn) { flight.Controls.Throttle = burn.TimeToIgnition > 0 ? 0
                        : Math.Clamp(burn.RemainingDeltaV / 12, .03, 1); f.FixedTick(); }
                    flight.Controls.Throttle = 0;
                }
                do f.FixedTick(); while (flight.Telemetry.ThrustNewtons > 0); desk.Refresh(); desk.Finish(flight);
            }
            f.Map.Frame(flight); f.Map.Settle();
        }
        void Look(FlightScreen f, double distance, double yaw, double pitch) { f.Camera.Distance = distance; f.Camera.Yaw = yaw; f.Camera.Pitch = pitch; }
        FlightScreen Near(GameServices s, string port, double gap, double right, double up, double tilt, double roll, double closing,
            Action<FlightScreen>? set = null, double where = 1.3)
        {
            var f = Neighbours(s, 140000, where); Beside(f, "Pantry", port, gap, right, up, tilt, roll, closing); f.Session.Controls.Rcs = true;
            for (int i = 0; i < 4; i++) f.FixedTick(); f.Session.Controls.Sas = SasMode.Dock; Look(f, 26, .9, .25); set?.Invoke(f);
            for (int i = 0; i < 40; i++) f.FixedTick(); return f;
        }
        FlightScreen Joined(GameServices s, Action<FlightScreen>? set = null)
        { var f = Near(s, "door", .6, .03, .02, .02, .1, .2, f =>
        { for (int i = 0; i < 3000 && f.Session.DockedHere.Count == 0; i++) f.FixedTick(); }); set?.Invoke(f); return f; }

        yield return new("meet-ways", s => { var f = Neighbours(s, 140000, 1.3); Ask(f, "Pantry"); return f; }, Frames: 330);
        yield return new("meet-set", s => { var f = Neighbours(s, 140000, 1.3); Ask(f, "Pantry"); f.Map.Desk.Accept(f.Session,
            f.Map.Desk.Plan!.Options[^1]); f.Map.Frame(f.Session); f.Map.Settle(); return f; }, Frames: 330);
        yield return new("meet-stop", s => { var f = Neighbours(s, 140000, 1.3); Ask(f, "Pantry"); Follow(f, p => p.Step == TripStep.Stop); return f; },
            Frames: 330);
        yield return new("meet-there", s => { var f = Neighbours(s, 140000, 1.3); Ask(f, "Pantry"); Follow(f, _ => false); return f; }, Frames: 330);
        // The errand that asks for all this, and the room that says where a docked craft is.
        yield return Visit("meet-errand", s => AtHome(s, Errand(s)), 190, "click door1", "wait 60");
        yield return Visit("docked-room", s => AtHome(s, Moored(s)), 160, "click door5", "wait 60");
        // Everything at once: the science page, somebody talking, five messages, a lesson and warnings. Best looked at in a small window.
        yield return new("hud-crowded", s =>
        {
            var f = Neighbours(s, 140000, 1.3); f.Hud.ToggleDrawer(Flight.Drawer.Programme); f.Hud.Coach!.Enabled = true;
            f.Hud.Say(new("Ines Okafor", "Take your time up there. The instruments want a quiet craft, and we would all like to hear what the gravimeter has to say about that basin before you move on.", "Flight Director"));
            foreach (string text in new[] { "The gravimeter can be taken here. Press B", "A piece the size of a hill has come down on the far side of Luna. The observatory is still counting the craters",
                "+14.2 science", "Close to it: 3,000 km or less", "Quicksaved" }) f.Hud.Notify(text, seconds: 30, topic: text.StartsWith("The gravimeter", StringComparison.Ordinal) ? "measure" : null);
            f.Session.RequestedWarp = 1000; return f;
        });
        yield return new("meet-list", s => { var f = Neighbours(s, 140000, 1.3); f.PlanTrip(); return f; });
        yield return new("dock-far", s => Near(s, "door", 38, 9, -6, .5, .6, .4, f => { f.Session.Controls.Sas = SasMode.Hold; Look(f, 60, 1.2, .2); }));
        yield return new("dock-near", s => Near(s, "door", 9, 1.6, .8, .06, .3, .25));
        yield return new("dock-night", s => Near(s, "door", 9, 1.6, .8, .06, .3, .25, where: 4.2));
        yield return new("dock-line", s => Near(s, "door", 3.4, .05, -.04, .01, .02, .22, f => Look(f, 18, 1.1, .15)));
        yield return new("dock-side", s => Near(s, "side-doors#1", 6, -.7, .3, .04, .1, .2, f => Look(f, 22, 2.2, .3)));
        yield return new("dock-caught", s => Near(s, "door", .16, .02, .03, .03, .05, .1, f => Look(f, 14, 1.1, .1)));
        yield return new("docked", s => Joined(s, f =>
        { f.Session.StartTransfer(StoreKind.Propellant, 1, 0); for (int i = 0; i < 250; i++) f.FixedTick(); Look(f, 24, 1.1, .2); }));
        yield return new("docked-part", s => Joined(s, f => { f.Hud.OpenPart("door", new(420, 260)); Look(f, 20, 1.1, .2); }));
    }
}
