using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core.Campaigns;
using Game.Core.Content;

namespace Game.Client;

/// <summary>Reads the base game together with a folder of mods and says what is wrong with them, for people who write mods.</summary>
internal static class ContentCheck
{
    /// <param name="folder">A folder of mods, or one mod; its neighbours are then loaded too, since it may need them.</param>
    /// <returns>Exit code: 0 when all is well, 1 when there are problems, 2 when there is nothing to look at.</returns>
    internal static int Run(string folder, TextWriter output)
    {
        folder = Path.GetFullPath(folder);
        if (!Directory.Exists(folder)) { output.WriteLine($"There is no folder {folder}"); return 2; }
        string? only = null;
        if (File.Exists(Path.Combine(folder, "pack.json"))) { only = folder; folder = Path.GetDirectoryName(folder)!; }

        ContentDatabase content; try { content = ContentDatabase.LoadDefault(folder); }
        catch (InvalidDataException ex) { output.WriteLine($"The base game does not load with these mods: {ex.Message}"); return 1; }
        var problems = ContentValidation.Run(content).Where(p => only is null || p.PackId.Length == 0 || Inside(only, p.Path)).ToArray();
        foreach (var pack in content.Packs.Where(p => only is null || p.Directory == only))
            output.WriteLine($"{pack.Manifest.Name} {pack.Manifest.Version} ({pack.Manifest.Id})");
        foreach (var file in problems.GroupBy(p => p.Path))
        {
            output.WriteLine(); output.WriteLine(Path.IsPathRooted(file.Key) ? Path.GetRelativePath(folder, file.Key) : file.Key);
            foreach (var p in file) output.WriteLine($"  {Plain(p.Message)}");
        }
        output.WriteLine();
        output.WriteLine(problems.Length switch { 0 => "No problems found.", 1 => "1 problem found.", int n => $"{n} problems found." });
        return problems.Length == 0 ? 0 : 1;
    }

    /// <summary>The JSON reader names our classes, which means nothing to somebody editing a file.</summary>
    private static string Plain(string message) =>
        Regex.Replace(message, @"The JSON property '([^']*)' could not be mapped to any \.NET member contained in type '[^']*'\.", "unknown property \"$1\".");

    private static bool Inside(string folder, string path) =>
        !Path.GetRelativePath(folder, Path.GetFullPath(path)).StartsWith("..", StringComparison.Ordinal);
}
