using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Client.Audio;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client;

/// <summary>Reads the base game together with a folder of mods and says what is wrong with them, for people who write mods.</summary>
internal static class ContentCheck
{
    /// <param name="folder">A folder of mods, or one mod, as a folder or a .zip; its neighbours are then loaded too, since it may need them.</param>
    /// <returns>Exit code: 0 when all is well, 1 when there are problems, 2 when there is nothing to look at.</returns>
    internal static int Run(string folder, TextWriter output)
    {
        folder = Path.GetFullPath(folder);
        string? only = null; bool archive = File.Exists(folder) && Path.GetExtension(folder).Equals(".zip", StringComparison.OrdinalIgnoreCase);
        if (!archive && !Directory.Exists(folder)) { output.WriteLine(File.Exists(folder) ? $"{folder} is neither a folder nor a .zip" : $"There is no folder {folder}"); return 2; }
        if (archive || File.Exists(Path.Combine(folder, "pack.json"))) { only = folder; folder = Path.GetDirectoryName(folder)!; }

        var rules = GameRules.Create(); ContentDatabase content; IEnumerable<ContentIssue> found;
        try { content = PlayableContent.Load([folder], rules); found = Everything(content, rules); }
        catch (Exception ex) { output.WriteLine($"The base game does not load with these mods: {ex.Message}"); return 1; }
        // A problem that several mods could have caused belongs to each of them.
        string? id = only is null ? null : content.Packs.Concat(content.Idle).FirstOrDefault(p => p.Directory == only)?.Manifest.Id;
        var problems = found.Where(p => only is null || p.PackId.Length == 0 || Inside(only, p.Path) || id is not null && p.PackId.Split(", ").Contains(id))
            .Distinct().ToArray();
        foreach (var pack in content.Packs.Where(p => only is null || p.Directory == only))
        {
            output.WriteLine($"{pack.Manifest.Name} {pack.Manifest.Version} ({pack.Manifest.Id})");
            // The base game is not somebody's download.
            if (pack != content.Packs[0]) output.WriteLine($"  fingerprint {pack.Fingerprint}");
        }
        foreach (var file in problems.GroupBy(p => p.Path))
        {
            output.WriteLine(); output.WriteLine(Path.IsPathRooted(file.Key) ? Path.GetRelativePath(folder, file.Key) : file.Key);
            foreach (var p in file) output.WriteLine($"  {p.Message}");
        }
        output.WriteLine();
        output.WriteLine(problems.Length switch { 0 => "No problems found.", 1 => "1 problem found.", int n => $"{n} problems found." });
        return problems.Length == 0 ? 0 : 1;
    }

    /// <summary>What the loader left out, what refers to nothing, and what only shows once it is used.</summary>
    private static List<ContentIssue> Everything(ContentDatabase content, ContentRules rules)
    {
        // Sounds are made and recordings read in the background when the game starts; here somebody waits for the result.
        var sounds = new SoundBank(content); sounds.Start(modsOnly: true); sounds.Wait(); sounds.ReportProblems();
        var found = new List<ContentIssue>(ContentValidation.Run(content)); found.AddRange(ContentValidation.Strays(content, rules.Categories));
        var parts = new PartCatalog(content);
        foreach (var entry in content.Entries("crafts").Where(e => !e.IsCore))
            foreach (var issue in DesignCompiler.Compile(content.Get<CraftDesign>("crafts", entry.Id), parts)
                .Issues.Where(i => i.Severity == IssueSeverity.Error))
                found.Add(new(entry.PackId, entry.SourcePath, $"{entry.Id}: this craft cannot fly. {issue.Message}"));
        return found;
    }

    private static bool Inside(string folder, string path) =>
        !Path.GetRelativePath(folder, Path.GetFullPath(path)).StartsWith("..", StringComparison.Ordinal);
}
