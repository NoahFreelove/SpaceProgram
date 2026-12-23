using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Core.Content;
using Game.Core.Flight;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    [CaptureGroup]
    private static IEnumerable<CaptureScene> InterfaceScenes()
    {
        void Fly(IScreen screen, int _) { var s = (FlightScreen)screen; Ascend(s.Session); s.FixedTick(); }
        yield return new("hud-ascent", s => StageFlight(s, LaunchKind.Pad, 2600, Ascend, f =>
        {
            f.Camera.Distance = 40; f.Hud.ObjectivesTitle = "First light";
            f.Hud.Objectives = [("Clear the tower", true), ("Reach 10 km", true), ("Put the apoapsis above 70 km and coast out of the atmosphere", false), ("Come home in one piece", false)];
            f.Hud.Say(new("Ines Okafor", "Trajectory is nominal. Keep the nose just above the prograde mark and let the engines do the arguing.", "Flight Director"));
        }), Fly);
        yield return new("hud-pad", s => StageFlight(s, LaunchKind.Pad, 0, null, f => f.Hud.Coach!.Enabled = true));
        yield return new("hud-orbit", s => StageFlight(s, LaunchKind.Orbit, 1, null, f =>
        {
            f.Camera.Distance = 28; f.Camera.Pitch = .35; var flight = f.Session; flight.Target = "Luna"; flight.Plan.Add(new(flight.Clock.TickCount + 9000, new(612, 0, 40)));
            flight.Controls.Sas = SasMode.Prograde; for (int i = 0; i < 1200; i++) f.FixedTick(); flight.Controls.Rcs = true;
        }));
        // The same with less, with all of it, and with one sign opened by the pointer.
        foreach (var (name, much, all, pointer) in new[] { ("hud-bare", HowMuch.Bare, false, new Vector2(-50, -50)), ("hud-everything", HowMuch.Calm, true, new(-50, -50)), ("hud-look", HowMuch.Calm, false, new(26, 874)) })
            yield return new(name, s => StageFlight(s, LaunchKind.Orbit, 1, null, f => { s.Settings.Instruments = much; f.Hud.Panels.Everything = all; s.Ui.ScriptedPointer = pointer; f.Camera.Distance = 28; f.Camera.Pitch = .35; }));
        yield return new("hud-landing", s => StageFlight(s, LaunchKind.Descent, 520, null, f => { f.Camera.Distance = 45; f.Session.Controls.Sas = SasMode.Retrograde; }), (screen, _) => ((FlightScreen)screen).FixedTick());
        // A burn where the instruments stand, with everything open: the handles have to win.
        foreach (var (name, ahead, yaw) in new[] { ("map-under", 30000L, .3f), ("map-under-side", 52000L, 1.5f) })
            yield return new(name, s => StageFlight(s, LaunchKind.Orbit, 1, null, f =>
            {
                var flight = f.Session; flight.Plan.Add(new(flight.Clock.TickCount + ahead, new(180, 60, 0))); f.Hud.Panels.Everything = true; f.ToggleMap(); f.Map.ShowTrip(true); f.Map.SelectedNode = 0; f.Map.Frame(flight); f.Map.Camera.Pitch = 1.1f; f.Map.Camera.Yaw = yaw; f.Map.Settle(1.7e6);
            }));
        yield return new("map-orbit", s => StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.ToggleMap(); }));
        yield return new("map-plan", s => StageFlight(s, LaunchKind.Orbit, 1, null, f =>
        {
            var flight = f.Session; flight.Target = "Luna"; flight.Plan.Add(LunarTransfer(flight)); f.ToggleMap(); f.Map.SelectedNode = 0;
            f.Map.Frame(flight); f.Map.Camera.Pitch = .95; f.Map.Settle(4.2e7);
        }));
        yield return new("map-node", s => StageFlight(s, LaunchKind.Orbit, 1, null, f =>
        {
            var flight = f.Session; flight.Plan.Add(new(flight.Clock.TickCount + 30000, new(180, 60, 0))); f.ToggleMap(); f.Map.SelectedNode = 0; f.Map.Frame(flight); f.Map.Camera.Pitch = .8; f.Map.Settle(5.2e6);
        }));
        foreach (var scene in TripScenes()) yield return scene; foreach (var scene in MeetingScenes()) yield return scene; foreach (var scene in StrayScenes()) yield return scene;
        yield return new("map-card", s => StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.Session.Plan.Add(LunarTransfer(f.Session)); f.ToggleMap(); f.Map.FocusOn(f.Session, "Luna"); f.Map.Frame(f.Session); f.Map.Camera.Pitch = .6; f.Map.Settle(5e6); f.Map.Pick("0:1:Pe"); }));
        yield return new("map-hover", s => { s.Ui.ScriptedPointer = new(604, 470); return StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.ToggleMap(); f.Map.Frame(f.Session); f.Map.Camera.Pitch = .8; f.Map.Settle(2.6e6); }); });
        // Rehearses the real gesture: click the orbit, pull the prograde handle, let go, then scroll it once.
        GameServices? host = null;
        yield return new("map-drag", s => { host = s; s.Ui.ScriptedPointer = new(800, 557); return StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.ToggleMap(); f.Map.Frame(f.Session); f.Map.Camera.Pitch = .8; f.Map.Settle(2.6e6); }); }, (_, frame) =>
        {
            var ui = host!.Ui; ui.ScriptedPress = frame is 5 or 6 or (>= 12 and < 60); if (frame == 10) ui.ScriptedPointer = new(856, 557); if (frame is > 14 and < 60) ui.ScriptedPointer = new(856 + Math.Min(70, (frame - 14) * 4), 557); if (frame == 62) ui.ScriptedPointer = new(856, 557);
        }, 70);
        yield return new("map-system", s => StageFlight(s, LaunchKind.Orbit, 1, null, f =>
        {
            f.ToggleMap(); f.Map.FocusOn(f.Session, f.Session.System.Bodies.First(b => b.Parent is null).Name); f.Map.Frame(f.Session); f.Map.Camera.Pitch = .9; f.Map.Settle(f.Session.System.Bodies.Where(b => b.Orbit is not null && b.Parent!.Parent is null).Max(b => b.Orbit!.Value.SemiMajorAxis) * 2.1);
        }));
        yield return new("menu", s => new MainMenuScreen(s, SampleSaves(s), SampleCareers(s)));
        yield return new("load", s => Over(s, (_, saves) => new SavesOverlay(saves)));
        foreach (var scene in ModScenes()) yield return scene;
        yield return new("mods-left-out", s => Over(s, (_, _) => new LeftOutOverlay(s, true)));
        // What a player sees after something has gone wrong; --drill makes it happen for real.
        yield return new("trouble", s => new TroubleScreen(s,
            new("you were flying", "/home/player/.local/share/SpaceProgram/crash-reports/2026-12-22-173140-InvalidOperationException.txt", default, false, false),
            [new("Go on from the last save", "Today, 17:30 · Kestrel 4 is flying", () => null, "a"),
                new("Back to the space centre, before the launch", "Today, 17:12 · Up Is a Direction", () => null, "b"),
                new("Title screen", "Start from the menu", () => null), new("Quit", "Close the game", () => null)], way => way.Go()));
        yield return new("cut-short", s => Over(s, (_, _) => new CutShortOverlay("")));
        yield return new("cut-short-told", s => Over(s, (_, _) => new CutShortOverlay(string.Join('\n', StartProblem.LostGraphics(
            "/home/player/.local/share/SpaceProgram/crash-reports/2026-12-22-174216-InvalidOperationException.txt", true) is var p ? [p.Title + ".", p.Text]
                : []))));
        yield return new("earlier-saves", s => Over(s, (_, _) => { var store = SampleCareers(s); return new EarlierSavesOverlay(store, store.Latest!); }));
        yield return new("credits", s => Over(s, (_, _) => new CreditsOverlay(s.Content)));
        yield return new("sandbox", s => Over(s, (_, _) => new Screens.Start.SandboxOverlay()));
        foreach (var page in Enum.GetValues<SettingsOverlay.Page>())
            yield return new("settings" + (page == SettingsOverlay.Page.Sound ? "" : "-" + page.ToString().ToLowerInvariant()), s => Over(s, (_, _) =>
            {
                var settings = new SettingsOverlay(s) { Current = page }; if (page == SettingsOverlay.Page.Keys) { settings.Listen(GameAction.ToggleLights); settings.KeyDown(null!, Silk.NET.Input.Key.G); settings.Listen(GameAction.Stage); } return settings;
            }));
        yield return new("pause", s => StageFlight(s, LaunchKind.Pad, 2600, Ascend, f => { f.Camera.Distance = 40; f.KeyDown(Silk.NET.Input.Key.Escape); }));
        yield return new("confirm", s => StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.Overlays.Push(new PauseMenu(f)); f.Overlays.Push(new ConfirmOverlay("Quit to title?", "Anything since your last save is lost.", "Quit", () => { })); }));
        yield return new("save", s => StageFlight(s, LaunchKind.Orbit, 1, null, f => f.Overlays.Push(new SavesOverlay(SampleSaves(s), f))));
        yield return new("help", s => StageFlight(s, LaunchKind.Orbit, 1, null, f => f.KeyDown(s.Keys[GameAction.Help])));
        foreach (var (name, heading, pitch, roll) in new[] { ("level-east", 90, 5, 0), ("banked", 40, 25, 35), ("inverted", 200, -20, 170), ("zenith", 0, 88, 0), ("dive", 300, -62, -60) })
            yield return new("navball-" + name, s => StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.Session.Controls.Sas = SasMode.Off; f.Session.Target = "Luna"; Turn(f.Session, heading, pitch, roll); f.Camera.Distance = 30; f.Camera.Pitch = .4; }), (screen, _) => ((FlightScreen)screen).FixedTick());
    }

    private static MainMenuScreen Over(GameServices services, Func<MainMenuScreen, SaveStore, Overlay> overlay) { var saves = SampleSaves(services); var menu = new MainMenuScreen(services, saves, SampleCareers(services)); menu.Overlays.Push(overlay(menu, saves)); return menu; }

    /// <summary>Invented saves in a scratch folder: pictures never show or touch the player's own.</summary>
    private static SaveStore SampleSaves(GameServices services)
    {
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"spaceprogram-capture-{Environment.ProcessId}"); AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { System.IO.Directory.Delete(folder, true); } catch (System.IO.IOException) { } };
        var store = new SaveStore(folder); System.IO.Directory.CreateDirectory(folder); System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "old-test.json"), "{ half a file");
        store.Write(FlightScreen.StockFlight(services, LaunchKind.Pad), "Before first launch"); var descent = FlightScreen.StockFlight(services, LaunchKind.Descent); for (int i = 0; i < 40; i++) descent.Tick(); store.Write(descent, "Landing practice"); var orbit = FlightScreen.StockFlight(services, LaunchKind.Orbit); for (int i = 0; i < 900; i++) orbit.Tick(); store.Write(orbit, "Quicksave", SaveStore.QuickSave); return store;
    }

    /// <summary>A burn in the next hour that reaches Luna, found by trying departure times with the game's own predictor.</summary>
    private static PlannedManeuver LunarTransfer(FlightSession flight)
    {
        var orbit = flight.Telemetry.Orbit!.Elements; var parent = flight.Vessel.Parent; var moon = flight.System.Bodies.First(b => b.Name == "Luna"); double far = moon.Orbit!.Value.SemiMajorAxis, r = orbit.SemiMajorAxis;
        double boost = Math.Sqrt(orbit.GravitationalParameter * (2 / r - 2 / (r + far))) - Math.Sqrt(orbit.GravitationalParameter / r); PlannedManeuver? best = null; double closest = double.PositiveInfinity;
        for (int i = 1; i <= 120; i++)
        {
            var node = new PlannedManeuver(flight.Clock.TickCount + (long)(orbit.Period * i / 120 / flight.Clock.FixedDeltaTime), new(boost, 0, 0)); var plan = TrajectoryPlan.Predict(flight.System, parent, orbit, flight.Clock, [node]);
            if (plan.Legs.FirstOrDefault(l => l.Body == moon) is { } there && there.Leg.Elements.PeriapsisRadius is var low && low > moon.Radius * 1.2 && low < closest) { closest = low; best = node; }
        }
        return best ?? new(flight.Clock.TickCount + 30000, new(boost, 0, 0));
    }

    /// <summary>Puts the craft at a heading, pitch and roll in degrees.</summary>
    internal static void Turn(FlightSession flight, double heading, double pitch, double roll)
    {
        var t = flight.Telemetry; double h = heading * Math.PI / 180, p = pitch * Math.PI / 180;
        Vec3d nose = (t.North * Math.Cos(h) + t.East * Math.Sin(h)) * Math.Cos(p) + t.Up * Math.Sin(p), right = t.East * Math.Cos(h) - t.North * Math.Sin(h);
        var level = QuatD.FromToRotation(Vec3d.UnitY, nose); Vec3d x = level.Rotate(Vec3d.UnitX); double twist = Math.Atan2(Vec3d.Dot(Vec3d.Cross(x, right), nose), Vec3d.Dot(x, right)) + roll * Math.PI / 180;
        flight.Controller.SetAttitude(flight.Vessel, (QuatD.FromAxisAngle(nose, twist) * level).Normalized(), Vec3d.Zero);
    }
}
