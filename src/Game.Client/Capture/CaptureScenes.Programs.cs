using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Platform;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Scripts;

namespace Game.Client.Capture;

// The computer of the craft: its page, and what is on the screen while a program flies.
internal static partial class CaptureScenes
{
    [CaptureGroup]
    private static IEnumerable<CaptureScene> ProgramScenes()
    {
        void Hold(IScreen screen, int _) => ((FlightScreen)screen).FixedTick();
        void Start(FlightScreen f, string id) => f.Session.Computer.Start(ScriptLibrary.Programs(f.Session.Content).First(p => p.Id == id));
        void Own(GameServices s, string file, string text) { string folder = OwnPrograms.For(s).Folder; Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, file), text); }
        const string Hover = "-- Stays ten metres above the ground.\nship.hold(\"up\")\nwhile true do\n  local wrong = 10 - flight.hight\n  ship.throttle(craft.weight / craft.max_thrust + 0.1 * wrong)\n  wait(0.1)\nend\n";

        yield return new("programs", s => Cockpit(s, "first-light", LaunchKind.Pad, f => f.Hud.ToggleDrawer(Drawer.Computer)), Hold);
        yield return new("programs-flying", s => Cockpit(s, "first-light", LaunchKind.Pad, f => { Start(f, "ascent"); Until(f, t => t.AltitudeDatum > 14000); f.Hud.ToggleDrawer(Drawer.Computer); }), Hold);
        // Nothing but the sign, which is how most of a flight like this looks.
        yield return new("programs-sign", s => Cockpit(s, "first-light", LaunchKind.Pad, f => { Start(f, "ascent"); Until(f, t => t.AltitudeDatum > 9000); }), Hold);
        yield return new("programs-home", s => Cockpit(s, "first-light", LaunchKind.Orbit, f => { StageAll(f.Session, 3); f.FixedTick(); Start(f, "reentry"); f.Session.RequestedWarp = 4; Until(f, t => t.AltitudeDatum < 34000); f.Session.RequestedWarp = 1; f.Camera.Distance = 9; }), Hold);
        yield return new("programs-hand", s => Cockpit(s, "first-light", LaunchKind.Pad, f => { Start(f, "ascent"); Until(f, t => t.AltitudeDatum > 14000); f.Hud.ToggleDrawer(Drawer.Computer); }), (screen, i) => { if (i == 240) ((FlightScreen)screen).Session.Controls.Throttle *= .9; Hold(screen, i); }, 300);
        // The program has a mistake that shows on the way up.
        yield return new("programs-failed", s => { Own(s, "up.lua", "ship.point(88, 90)\nship.throttle(1)\nship.stage()\nwait(24)\nif flight.altitde > 1000 then ship.throttle(0) end\n"); return Cockpit(s, "first-light", LaunchKind.Pad, f => { f.Hud.OpenProgram(f.Session, "up.lua"); Until(f, t => f.Session.MissionSeconds > 20); }); }, Hold, 300);
        // In a career there is one page more.
        yield return new("programs-career", s => { var f = Hopping(s, false); f.Hud.ToggleDrawer(Drawer.Computer); return f; }, Hold);
        yield return new("programs-speech", s => { Own(s, "talk.lua", "say(\"varga\", \"It is flying itself. I have nothing to do. I do not like it.\")\nwait(60)"); return Cockpit(s, "first-light", LaunchKind.Orbit, f => f.Hud.OpenProgram(f.Session, "talk.lua")); }, Hold, 120);
        yield return new("programs-wrong", s =>
        {
            Own(s, "hover.lua", Hover); Own(s, "burn-later.lua", "-- Burns in ten minutes, when nobody is looking.\n");
            return Cockpit(s, "first-light", LaunchKind.Pad, f => { f.Hud.ToggleDrawer(Drawer.Computer); f.Hud.OpenProgram(f.Session, "hover.lua"); });
        }, Hold);
        // Somebody has sent a save of their flight.
        yield return new("programs-stranger", s =>
        {
            Own(s, "hover.lua", Hover); return Cockpit(s, "first-light", LaunchKind.Orbit, f =>
            {
                var theirs = FlightSession.Load(ContentDatabase.LoadDefault(), f.Session.Save()); theirs.Computer.Start(ScriptProgram.Own("night-watch.lua", _ => "print(\"Good night. I have the watch.\")\nship.hold(\"prograde\")\nwhile true do wait(1) end")); for (int i = 0; i < 100; i++) theirs.Tick();
                f.Resume(FlightSession.Load(s.Content, theirs.Save())); f.Hud.ToggleDrawer(Drawer.Computer);
            });
        }, Hold, 200);
        yield return Played("programs-pad", s => StageFlight(s, LaunchKind.Pad, 0), PadPrograms);
        var knock = new SampleMod("night-shift", "The Night Shift", "1.2.0", "Jo Kettle", "Somebody keeps you company on the dark side.",
            ("scripts/night.json", """[ { "id": "night", "name": "The night shift", "starts": "EachFlight", "may": ["Speak", "Career", "Events"] }, { "id": "drift", "name": "Drift home", "may": ["Fly"] } ]"""), ("missions/night.json", "[]"));
        // One that a mod brought along, and that has come to a stop.
        yield return new("programs-mod", s =>
        {
            string folder = ScratchFolder("programs-mod"); Install(folder, knock); File.WriteAllText(Path.Combine(folder, "night-shift", "scripts", "night.lua"), "storage.heard = 3\nprint('Good evening.')\nwait(5)\nprint(storage.heared + 1)\n");
            File.WriteAllText(Path.Combine(folder, "night-shift", "scripts", "drift.lua"), "wait(1)"); var content = ContentDatabase.LoadDefault(folder);
            var with = new GameServices { App = s.App, Content = content, Settings = s.Settings, Parts = new(content), Mods = s.Mods, Renderer = s.Renderer, Ui = s.Ui, Keys = s.Keys, Audio = s.Audio, Input = s.Input, Pad = s.Pad, IsCapture = s.IsCapture };
            return Cockpit(with, "first-light", LaunchKind.Orbit, f => { f.Hud.ToggleDrawer(Drawer.Computer); f.Hud.ShowProgram("night-shift", "night"); });
        }, Hold, 400);
        yield return ModPage("mods-scripts", [Trolley, Seas], (folder, _) => { Install(folder, knock); File.WriteAllText(Path.Combine(folder, "night-shift", "scripts", "night.lua"), "wait(1)"); File.WriteAllText(Path.Combine(folder, "night-shift", "scripts", "drift.lua"), "wait(1)"); }, pick: "night-shift");
    }

    private static IEnumerable<object> PadPrograms(Hand h)
    {
        var t = new Thumbs(h); yield return h.Seconds(1); yield return t.Do(GameAction.PartList, 20); for (int i = 0; i < 3; i++) yield return t.Tap(PadButton.RightBumper); yield return t.Shot("page", 20);
        yield return t.Choose("Start"); yield return t.Shot("started", 60); yield return h.Seconds(20); yield return t.Shot("flying", 5); yield return t.Choose("Stop"); yield return t.Shot("stopped", 20);
    }
}
