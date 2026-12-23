using System;
using System.IO;
using System.Linq;
using Game.Client;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Tests;

/// <summary>Plays a career without a window and saves without pause, for as long as nobody kills it: <c>dotnet Game.Tests.dll save &lt;folder&gt; [saves]</c>.</summary>
/// <remarks>It says "saved n" once the n-th state is on the disk. Whoever kills it must find that state or a later one.</remarks>
internal static class Saver
{
    /// <summary>A second career, in which two docked craft are flying.</summary>
    private const string Pair = "docked";
    private static readonly CraftDesign Probe = new("hopper", "Hopper",
        [new("pod", "command-XS"), new("tank", "tank-XS", "pod"), new("engine", "starter-XS", "tank")]);
    /// <summary>How many times a career has been saved, which going back to before a launch does not undo.</summary>
    internal static long CountOf(Career career) => career.Journal.LastCrew is [var count, ..] && long.TryParse(count, out long n) ? n : 0;

    /// <summary>Opens everything a saver that was killed has left behind, and throws when any of it is damaged.</summary>
    /// <returns>The count in the present state of the career, and how many files were read.</returns>
    internal static (long Count, int Files) Check(ContentDatabase content, string folder)
    {
        string careers = Path.Combine(folder, "careers"); var store = new CareerStore(careers); int files = 0;
        // Before the first save has its name there is no career, and nobody has been told that there is one.
        if (!File.Exists(store.FileOf("rehearsal"))) return Directory.Exists(careers)
            && Directory.EnumerateFiles(careers, "*.json", SearchOption.AllDirectories).Any()
            ? throw new InvalidDataException("There are backups without a career.") : (0, 0);
        long count = CountOf(store.Read(content, "rehearsal"));
        foreach (string career in new[] { "rehearsal", Pair }.Where(c => Directory.Exists(Path.Combine(careers, c))))
            foreach (string file in Directory.EnumerateFiles(Path.Combine(careers, career), "*.json", SearchOption.AllDirectories))
            {
                if (file.Contains("unreadable")) throw new InvalidDataException($"{file} should not be there.");
                var read = store.Read(content, career, Path.ChangeExtension(Path.GetRelativePath(Path.Combine(careers, career), file), null)); files++;
                bool apart = career == Pair && (read.State.Vessels["Home Two"].DockedTo != "Caller" || read.Flight!.Crafts.Count != 1);
                if (apart) throw new InvalidDataException($"{file}: the pair has come apart.");
            }
        var flights = new SaveStore(Path.Combine(folder, "saves")); foreach (var flight in flights.List()) { flights.Read(content, flight); files++; }
        string settings = Path.Combine(folder, "settings.json");
        if (File.Exists(settings)) { System.Text.Json.JsonDocument.Parse(File.ReadAllText(settings)).Dispose(); files++; }
        return (count, files);
    }

    private static int Main(string[] args)
    {
        if (args is ["listen"]) return SoundDeviceTests.Listen();
        if (args is not ["save" or "check", var folder, ..]) { Console.Error.WriteLine("save <folder> [saves] | check <folder>"); return 2; }
        int most = args.Length > 2 ? int.Parse(args[2]) : int.MaxValue; var content = PlayableContent.Load([], GameRules.Create());
        if (args[0] == "check") { Console.WriteLine($"found {Check(content, folder).Count}"); return 0; }
        var store = new CareerStore(Path.Combine(folder, "careers")); var flights = new SaveStore(Path.Combine(folder, "saves"));
        // A real clock would hardly ever keep a copy for longer while somebody watches.
        var clock = DateTime.UtcNow; store.Now = () => clock;
        var career = store.Find("rehearsal") is null ? Career.Begin(content, store, "Rehearsal", 7) : null;
        if (!store.Take("rehearsal")) { Console.Error.WriteLine(CareerStore.Busy); return 3; }
        career ??= store.Read(content, "rehearsal"); long count = CountOf(career); Console.WriteLine($"ready {count}"); var parts = new PartCatalog(content);
        Career pair;
        if (store.Find(Pair) is { Problem: null }) pair = store.Read(content, Pair);
        else { var (campaign, flight, _) = CampaignDockingTests.Docked(); pair = new(store, Pair, "Docked", campaign, new()) { Flight = flight }; }
        for (int i = 0; i < most; i++)
        {
            clock += TimeSpan.FromMinutes(3); string? refused = null;
            if (career.Flight is null && i % 10 == 1) refused = career.Launch(new(parts.Build(Probe), $"Rehearsal {i}"));
            if (career.Flight is { } flight)
            {
                for (int t = 0; t < 20; t++) { flight.Tick(); career.Campaign.Observe(flight); }
                if (i % 5 == 3 && !career.Save(CareerStore.Quick)) refused = career.SaveProblem;
                if (i % 5 == 4) flights.Write(flight, "Autosave", SaveStore.AutoSave);
                if (i % 10 == 9)
                {
                    // Until the next save, the state before the launch is the present one, as the player asked.
                    Console.WriteLine($"back {CountOf(store.Read(content, career.Folder, CareerStore.Launch))}"); refused = career.Restore(CareerStore.Launch);
                }
            }
            else career.Wait(3600);
            pair.Flight!.Tick(); pair.Campaign.Observe(pair.Flight); if (!pair.Save()) refused = pair.SaveProblem;
            career.Journal.LastCrew = [(++count).ToString()]; if (!career.Save()) refused = career.SaveProblem;
            new GameSettings { UiScale = 1 + i % 10 * .01f }.Save(Path.Combine(folder, "settings.json"));
            if (refused is not null) { Console.Error.WriteLine(refused); return 4; }
            // Whoever reads this may rely on it from now on.
            Console.WriteLine($"saved {count}");
        }
        return 0;
    }
}
