using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Platform;
using Engine.Sim;
using Game.Client.Pads;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Screens.Hangar;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Craft;

namespace Game.Client.Capture;

/// <summary>From the title to the third report with a pad and nothing else, by way of a rocket of one's own. In flight the lessons are read, and the button
/// they name is pressed. Any control that cannot be walked to, and any mission that is not done in the end, makes the run fail.</summary>
internal static partial class CaptureScenes
{
    [CaptureGroup] private static IEnumerable<CaptureScene> PadDayScenes()
    { yield return Played("pad-first-days", s => new MainMenuScreen(s, new SaveStore(ScratchFolder("flights")), ScratchCareers()), PadDays); }

    private static IEnumerable<object> PadDays(Hand h)
    {
        var t = new Thumbs(h); yield return t.Shot("title", 40); yield return t.Choose("New career"); yield return t.Choose("##name"); yield return Write(t, "Meridian"); yield return t.Shot("new"); yield return t.Choose("Take the job");
        yield return 90; yield return Listen(t); yield return t.Shot("yard", 60);
        // The first flight, with what is in the drawer.
        yield return t.Choose("To the hangar"); yield return t.Shot("drawings", 60); yield return t.Choose("Take it to the pad"); yield return t.Shot("poll", 60); yield return t.Choose("Roll it out"); yield return PadFly(t); yield return Home(t, "first-hop");
        // The second, with a rocket built for it.
        yield return t.Choose("Read the briefing"); yield return t.Shot("briefing", 90); yield return t.Choose("Accept"); yield return t.Shot("accepted", 60); yield return t.Tap(PadButton.LeftBumper); yield return t.Choose("cardseventy-kilometres"); yield return t.Choose("Accept");
        yield return t.Press(PadButton.RightTrigger); yield return 30; yield return t.Choose("Build something new"); yield return 40; yield return BuildKite(t); yield return PadFly(t); yield return Home(t, "sound-barrier");
        // The third goes to the edge of space.
        yield return t.Choose("door2"); yield return 40; yield return Drawing(t, "Firefly"); yield return t.Shot("firefly", 40); yield return t.Choose("Take it to the pad"); yield return 40; yield return t.Choose("Roll it out"); yield return PadFly(t); yield return Home(t, "seventy-kilometres");
        yield return t.Choose("door3"); yield return t.Shot("research", 60); yield return t.Press(PadButton.East); yield return t.Shot("outside", 60);
    }

    /// <summary>Looks through the drawings from the top.</summary>
    private static IEnumerable<object> Drawing(Thumbs t, string name)
    { var office = (DrawingOffice)((SpaceCentreScreen)t.Screen).Here!; for (int i = 0; i < 12 && office.Chosen != name; i++) yield return t.Choose("sketch" + i); }

    /// <summary>Lets people finish, one press at a time.</summary>
    private static IEnumerable<object> Listen(Thumbs t) { for (int i = 0; i < 60 && Talking(t.Hand); i++) yield return t.Press(((SpaceCentreScreen)t.Screen).Opening ? PadButton.South : PadButton.West, settle: 40); }

    private static IEnumerable<object> Write(Thumbs t, string text)
    {
        yield return 6; if (!Typing.On) { Console.WriteLine("  no keyboard came up"); Environment.ExitCode = 1; yield break; }
        for (int i = 0; i < 60 && Typing.Now.Length > 0; i++) yield return t.Press(PadButton.West, settle: 1);
        foreach (char c in text)
        {
            if (Typing.CapOf(c) is not { } key) { yield return t.Press(PadButton.North); continue; }
            if (Typing.Shifted != key.Shift) yield return t.Press(PadButton.LeftBumper); yield return t.Choose(key.Cap);
        }
        yield return t.Shot("typed-" + text, 4); yield return t.Press(PadButton.Start, settle: 10);
    }

    /// <summary>Capsule, parachute, one solid motor and three fins.</summary>
    private static IEnumerable<object> BuildKite(Thumbs t)
    {
        var hangar = (HangarScreen)t.Screen; yield return t.Shot("hall"); yield return t.Put("command-XS"); yield return t.Put("chute-XS"); yield return t.Put("solid-XS"); yield return t.Shot("motor");
        while (hangar.Bench.Symmetry != 3) yield return t.Do(GameAction.HangarSymmetry); yield return t.Take("fin-XS"); yield return t.Shot("fins"); yield return t.Press(PadButton.South, settle: 24); yield return t.Shot("kite", 60);
        yield return t.Do(GameAction.HangarSave, 20); yield return t.Choose("##name"); yield return Write(t, "Kite"); yield return t.Shot("named", 20); yield return t.Choose("Save");
        Console.WriteLine($"  {hangar.Design.Name}: {hangar.Design.Parts.Count} parts in {hangar.Bench.Editor.Stats.Stages.Count} stages"); yield return t.Press(PadButton.Start, PadLayer.Right, settle: 40);
        if (hangar.Overlays.Top is PreflightOverlay) { yield return t.Shot("preflight"); yield return t.Choose("Launch"); } yield return t.Shot("poll", 60); yield return t.Choose("Roll it out");
    }

    /// <summary>Does what the lesson says, with the button it names; and afterwards what it said last time.</summary>
    private static IEnumerable<object> PadFly(Thumbs t)
    {
        yield return 60; if (t.Screen is not FlightScreen flight) { Console.WriteLine($"  not in flight but in {t.Screen.GetType().Name}"); Environment.ExitCode = 1; yield break; }
        var h = t.Hand; var coach = flight.Hud.Coach!; coach.Enabled = true; string last = ""; var session = flight.Session;
        for (int i = 0; i < 4000 && (session.RecoveryProblem(session.Active) is not null || session.MissionSeconds < 30); i++)
        {
            yield return h.Seconds(1, 10); if (flight.Overlays.Any) break;
            if (flight.Hud.Wanted is not null) { yield return Measure(t, "wanted"); continue; }
            var now = session.Telemetry;
            if (coach.Current is { } lesson)
            {
                if (lesson.Id != last) { last = lesson.Id; yield return t.Shot(last, 1); }
                if (last == "measure") { yield return Measure(t, last); continue; }
                // Straight up is where these go.
                if (last is not ("throttle" or "ignition" or "stage" or "parachute")) continue;
                yield return t.Do(Enum.Parse<GameAction>(Regex.Match(lesson.Text, @"\{(\w+)\}").Groups[1].Value)); continue;
            }
            last = ""; if (now.Situation == FlightSituation.Prelaunch || session.StageSpent && now.VerticalSpeed > 0) yield return t.Do(GameAction.Stage);
            else if (now.Chutes == ChuteSafety.Safe && now.VerticalSpeed < -20 && now.AltitudeTerrain < 3000) yield return t.Do(GameAction.DeployParachutes);
        }
        yield return h.Seconds(3); if (!flight.Overlays.Any) yield return t.Do(GameAction.FlightLog); yield return t.Shot("report", 90);
    }
    private static IEnumerable<object> Measure(Thumbs t, string what)
    {
        yield return t.Do(GameAction.Programme, 20); yield return t.Shot(what, 10); yield return t.Choose("Measure"); yield return t.Shot("measured", 10); yield return t.Press(PadButton.East); yield return t.Hand.Seconds(1);
    }

    private static IEnumerable<object> Home(Thumbs t, string mission)
    {
        yield return t.Choose("Recover craft"); yield return 120;
        if (t.Screen is not SpaceCentreScreen centre) { Console.WriteLine($"  not home but in {t.Screen.GetType().Name}"); Environment.ExitCode = 1; yield break; }
        yield return Listen(t); bool done = centre.Career.Campaign.State.Completed.ContainsKey(mission); Console.WriteLine($"  {mission}: {(done ? "done" : "NOT DONE")}"); if (!done) Environment.ExitCode = 1; yield return t.Shot("home", 60);
    }
}
