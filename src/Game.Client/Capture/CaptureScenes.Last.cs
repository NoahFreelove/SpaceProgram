using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Core.Campaigns;
using Game.Core.World;

namespace Game.Client.Capture;

/// <summary>The chapter after the epilogue. Its scenes are saves of careers that got there, such as the test player leaves behind when it flies it
/// (<c>SPACE_PLAY_CAREER</c> with PostscriptTests): name a folder of them in <c>SPACE_LAST_SAVES</c>.</summary>
internal static partial class CaptureScenes
{
    [CaptureGroup]
    private static IEnumerable<CaptureScene> LastScenes()
    {
        if (Environment.GetEnvironmentVariable("SPACE_LAST_SAVES") is not { Length: > 0 } saves) yield break;
        foreach (string file in Directory.EnumerateFiles(saves, "*.json").Order(StringComparer.Ordinal))
        {
            string name = "last-" + Path.GetFileNameWithoutExtension(file);
            yield return new(name + "-flight", s => Flying(s, file), Frames: 90);
            yield return new(name + "-map", s => Asked(Flying(s, file), false), Frames: 330);
            yield return new(name + "-pass", s => Asked(Flying(s, file), true), Frames: 330);
            yield return new(name + "-list", s => { var f = Flying(s, file); f.PlanTrip(); return f; }, Frames: 200);
            for (int line = -1; line < 3; line++) { int at = line; yield return new($"{name}-page{at + 1}", s => Gone(s, file, at), Frames: at < 0 ? 200 : 40); }
            yield return new(name + "-turning", s => Gone(s, file, -1), (screen, frame) => { if (frame == 120) ((SpaceCentreScreen)screen).Chapter!.Next(); }, 148);
            yield return Visit(name + "-craft", s => { var c = Kept(s, file); if (c.Campaign.DepartureProblem(c.Flight!) is null) c.Depart(); return AtHome(s, c); }, 190, "click door5", "wait 40", "click tab0", "wait 20", "click vPostscript", "wait 40");
        }
    }

    private static Career Kept(GameServices s, string file)
    {
        var campaign = Campaign.Load(s.Content, File.ReadAllText(file), out var flight); var career = new Career(ScratchCareers(), "last", "Meridian", campaign, new()) { Flight = flight };
        foreach (string what in new[] { "opening", "epilogue", "act-1", "act-2", "act-3", "act-4" }) career.MarkSeen(what); career.Waiting.Clear(); return career;
    }
    private static FlightScreen Flying(GameServices s, string file) { var f = CareerFlow.FlightScreenFor(s, Kept(s, file)); f.FixedTick(); f.Companion!.Update(1); return f; }
    private static FlightScreen Asked(FlightScreen f, bool near)
    {
        var flight = f.Session; string to = f.Map.Career!.Beyond?.Name ?? "Elevenses"; if (!f.MapOpen) f.ToggleMap(); f.Map.TravelTo(flight, to); f.Map.Desk.Finish(flight);
        if (near && f.Map.Desk.Plan?.Swing is { } swing) f.Map.ShowPass(flight, swing); f.Map.Frame(flight); f.Map.Settle(); return f;
    }
    private static SpaceCentreScreen Gone(GameServices s, string file, int line)
    {
        var career = Kept(s, file); if (career.Campaign.DepartureProblem(career.Flight!) is { } why) throw new InvalidOperationException(why);
        var centre = new SpaceCentreScreen(s, career, career.Depart()); if (line >= 0) ((FarewellPage)centre.Chapter!).OpenAt(line); return centre;
    }
}
