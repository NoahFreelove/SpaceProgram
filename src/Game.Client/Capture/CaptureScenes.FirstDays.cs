using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Ui;
using Game.Core.Flight;
using Silk.NET.Input;

namespace Game.Client.Capture;

/// <summary>The first days of a career as somebody new sees them: from the title screen on, with nothing but the pointer and the keys, and a picture of every step.</summary>
internal static partial class CaptureScenes
{
    /// <summary>Somebody at the desk. A script yields a number of frames to wait, or another script to follow first.</summary>
    private sealed class Hand
    {
        private readonly Stack<IEnumerator<object>> _doing = new(); private int _wait, _shot;
        internal GameServices Services { get; } internal IScreen Screen { get; private set; } = null!;
        internal FlightScreen Flight => (FlightScreen)Screen;
        internal Hand(GameServices services, Func<Hand, IEnumerable<object>> script)
        { Services = services; Kit.Seen = []; services.Ui.ScriptedPointer = new(-50, -50); _doing.Push(script(this).GetEnumerator()); }

        internal void Frame(IScreen screen)
        {
            Screen = screen; if (_wait > 0) { _wait--; return; }
            while (_doing.TryPeek(out var now))
            {
                if (!now.MoveNext()) { _doing.Pop(); continue; }
                if (now.Current is int frames) { _wait = frames - 1; return; }
                _doing.Push(((IEnumerable<object>)now.Current).GetEnumerator());
            }
            Services.App.SceneOver = true;
        }

        internal string? Named(string start) => Kit.Seen!.Keys.FirstOrDefault(k => k.StartsWith(start, StringComparison.Ordinal));
        internal IEnumerable<object> Click(string name)
        {
            yield return 8;
            if (!Kit.Seen!.TryGetValue(name, out var box))
            {
                Console.WriteLine($"  no control called \"{name}\"; there are: {string.Join(", ", Kit.Seen.Keys.Order())}"); Environment.ExitCode = 1; yield break;
            }
            Services.Ui.ScriptedPointer = box.Min + box.Size / 2; yield return 3; Services.Ui.ScriptedPress = true; yield return 2;
            Services.Ui.ScriptedPress = false; Kit.Seen.Clear(); yield return 4;
        }
        /// <summary>A picture without the pointer resting on anything.</summary>
        internal IEnumerable<object> Shot(string name, int settle = 40)
        { Services.Ui.ScriptedPointer = new(-50, -50); yield return settle; Snap(name); yield return 1; }
        internal void Snap(string name) => Services.App.Snap = $"{++_shot:00}-{name}";
        internal IEnumerable<object> Press(Key key, int settle = 4) { Screen.KeyDown(key); yield return settle; }
        /// <summary>Lets the flight go on, <paramref name="pace"/> ticks a frame, until something is so.</summary>
        internal IEnumerable<object> Until(Func<FlightTelemetry, bool> enough, Action<FlightSession>? pilot = null, int pace = 5, int limit = 200000)
        {
            for (int i = 0; i < limit && !enough(Flight.Session.Telemetry); i++)
            {
                if (Flight.Overlays.Any) yield break;
                pilot?.Invoke(Flight.Session); Flight.FixedTick(); if (i % pace == pace - 1) yield return 1;
            }
        }
        internal IEnumerable<object> Seconds(double seconds, int pace = 3) { double end = Flight.Session.MissionSeconds + seconds; return Until(_ => Flight.Session.MissionSeconds >= end, null, pace, (int)(seconds * 50) + 1); }
    }
    private static CaptureScene Played(string name, Func<GameServices, IScreen> create, Func<Hand, IEnumerable<object>> script)
    { Hand? hand = null; return new(name, s => { hand = new(s, script); return create(s); }, (screen, _) => hand!.Frame(screen), 60000); }

    [CaptureGroup] private static IEnumerable<CaptureScene> FirstDayScenes()
    { yield return Played("first-days", s => new MainMenuScreen(s, new SaveStore(ScratchFolder("flights")), ScratchCareers()), FirstDays); }

    private static IEnumerable<object> FirstDays(Hand h)
    {
        yield return h.Shot("menu"); yield return h.Click("New career"); yield return h.Shot("new"); yield return h.Click("Take the job"); yield return h.Shot("title", 120);
        for (int i = 0; i < 12 && Talking(h); i++) { yield return h.Press(Key.Space, 70); yield return h.Shot("opening", 30); yield return h.Press(Key.Space, 6); }
        yield return h.Shot("yard"); yield return h.Click("To the hangar"); yield return h.Shot("hangar", 80); yield return h.Click("Take it to the pad"); yield return h.Shot("poll", 90);
        yield return h.Click("Roll it out"); yield return FirstFlight(h);
    }
    private static bool Talking(Hand h) => h.Screen is SpaceCentreScreen { Opening: true } or SpaceCentreScreen { Speech.Busy: true };

    private static IEnumerable<object> FirstFlight(Hand h)
    {
        yield return 60; h.Flight.Hud.Coach!.Enabled = true; yield return h.Seconds(2); yield return h.Shot("pad", 20);
        yield return h.Press(Key.Z); yield return h.Seconds(1); yield return h.Shot("throttle", 20); yield return h.Press(Key.Space); yield return h.Seconds(3); yield return h.Shot("liftoff", 1);
        yield return h.Until(t => t.AltitudeTerrain > 600); yield return h.Shot("five-hundred", 1);
        yield return h.Until(t => t.AltitudeTerrain > 2500 || t.VerticalSpeed < 0); yield return h.Shot("climb", 1);
        yield return h.Until(t => t.VerticalSpeed < 0 || h.Flight.Session.StageSpent, null, 10); yield return h.Shot("spent", 1);
        yield return h.Until(t => t.VerticalSpeed < 0, null, 20); yield return h.Shot("top", 1); yield return h.Until(t => t.AltitudeTerrain < 4000 || t.Mode == VesselMode.Landed, null, 25); yield return h.Shot("falling", 1);
        h.Flight.Session.DeployParachutes(); yield return h.Until(t => t.AltitudeTerrain < 300 || t.Mode == VesselMode.Landed, null, 10); yield return h.Shot("cloth", 1);
        yield return h.Until(t => t.Mode == VesselMode.Landed || t.Condition == HullCondition.Destroyed, null, 5); yield return h.Seconds(2); yield return h.Shot("down", 20);
        h.Flight.ShowSummary(); yield return h.Shot("report", 90); yield return h.Click("Recover craft"); yield return h.Shot("home", 120);
        for (int i = 0; i < 6 && Talking(h); i++) { yield return h.Press(Key.Space, 70); yield return h.Press(Key.Space, 6); }
        yield return h.Shot("second-morning", 60); yield return SecondFlight(h);
    }

    private static IEnumerable<object> SecondFlight(Hand h)
    {
        yield return h.Click("Read the briefing"); yield return h.Shot("briefing", 120); yield return h.Click("Accept"); yield return h.Shot("accepted", 90);
        yield return h.Click("tab0"); yield return h.Click("cardseventy-kilometres"); yield return h.Click("Accept"); yield return h.Click("To the hangar"); yield return h.Click("sketch1"); yield return h.Shot("firefly", 60);
        yield return h.Click("Take it to the pad"); yield return h.Shot("poll", 60); yield return h.Click("Roll it out"); yield return DoAsTold(h); yield return h.Shot("report", 90);
        yield return h.Click("Recover craft"); yield return h.Shot("home", 120); for (int i = 0; i < 6 && Talking(h); i++) { yield return h.Press(Key.Space, 70); yield return h.Press(Key.Space, 6); }
        yield return h.Shot("yard", 60); yield return h.Click("door3"); yield return h.Shot("research", 90);
        for (int i = 0; i < 6 && h.Named("Start work") is { } start; i++)
        { yield return h.Click(start); yield return h.Shot("new-drawings", 90); yield return h.Click("door1"); yield return h.Click("door3"); yield return 30; }
        yield return h.Click("door1"); yield return h.Click("Accept"); yield return h.Shot("third-job", 60); yield return h.Click("To the hangar"); yield return h.Shot("hangar", 60);
        yield return h.Click("Take it to the pad"); yield return h.Click("Roll it out"); yield return DoAsTold(h); yield return h.Shot("third-report", 90);
        yield return h.Click("Recover craft"); yield return h.Shot("third-home", 120);
    }

    /// <summary>A flight by somebody who has flown once: does again what worked, reads each new lesson as it comes up and presses the key it names.</summary>
    private static IEnumerable<object> DoAsTold(Hand h)
    {
        yield return 60; var flight = h.Flight; var coach = flight.Hud.Coach!; coach.Enabled = true; string last = "";
        while (flight.Session.RecoveryProblem(flight.Session.Active) is not null || flight.Session.MissionSeconds < 60)
        {
            yield return h.Seconds(1, 10);
            if (flight.Hud.Wanted is not null)
            {
                yield return h.Shot("wanted", 1); yield return h.Press(Key.B, 20); yield return h.Shot("wanted-panel", 20); yield return h.Click("Measure"); yield return h.Press(Key.B);
                yield return h.Seconds(1); continue;
            }
            if (coach.Current?.Id is not { } now)
            {
                last = ""; var f = flight.Session; var t = f.Telemetry;
                if (t.Situation == FlightSituation.Prelaunch || f.StageSpent && t.VerticalSpeed > 0) yield return h.Press(Key.Space);
                else if (t.Chutes == ChuteSafety.Safe && t.VerticalSpeed < -20 && t.AltitudeTerrain < 3000) yield return h.Press(Key.C);
                continue;
            }
            if (now != last) { last = now; yield return h.Shot(now, 1); }
            if (now is "throttle" or "ignition" or "stage" or "parachute") yield return h.Press(now switch { "throttle" => Key.Z, "parachute" => Key.C, _ => Key.Space });
            if (now != "measure") continue;
            yield return h.Press(Key.B, 20); yield return h.Shot("science", 20); yield return h.Click("Measure"); yield return h.Shot("measured", 20); yield return h.Press(Key.B);
        }
        yield return h.Seconds(3); flight.ShowSummary(); yield return 1;
    }
}
