using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;

namespace Game.Client.Capture;

/// <summary>The chapter after the epilogue. Its scenes are saves of careers that got there, such as the test player leaves behind when it flies it
/// (<c>SPACE_PLAY_CAREER</c> with PostscriptTests): name a folder of them in <c>SPACE_LAST_SAVES</c>.</summary>
internal static partial class CaptureScenes
{
    [CaptureGroup]
    private static IEnumerable<CaptureScene> LastScenes()
    {
        // What the Plumb Line lets go of, had it come down where there is no land.
        yield return new("last-bell-afloat", s =>
        {
            var world = WorldWith(s, "Elevenses").Build()["Elevenses"]; var ship = s.Content.Get<CraftDesign>("crafts", "plumb-line"); double lon = Enumerable.Range(0, 360).First(l => Enumerable.Range(-4, 9).All(d => StartSpots.IsWater(world, Geography.Direction(8, l + d))));
            var screen = new FlightScreen(s, Visiting(s, ship with { Id = "bell", Name = "Bell", Parts = [.. ship.Parts.Where(p => p.Id.StartsWith("bell", StringComparison.Ordinal) || p.Id == "skirt")] }, "Elevenses", 8, lon, 30)); FromSun(screen, 130, 7, 8); return screen;
        }, (screen, _) => ((FlightScreen)screen).FixedTick(), 12);
        if (Environment.GetEnvironmentVariable("SPACE_LAST_SAVES") is not { Length: > 0 } saves) yield break;
        foreach (string file in Directory.EnumerateFiles(saves, "*.json").Order(StringComparer.Ordinal))
        {
            string name = "last-" + Path.GetFileNameWithoutExtension(file);
            yield return new(name + "-flight", s => Flying(s, file), Frames: 90);
            // Somebody warps on beside the bell, and the ship is on its way past.
            yield return new(name + "-waits", s => { var f = Flying(s, file); for (int i = 0; i < 3000 && (i == 0 || f.Session.RequestedWarp > 1); i++) { f.Session.RequestedWarp = 100; f.FixedTick(); } return f; }, Frames: 90);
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
