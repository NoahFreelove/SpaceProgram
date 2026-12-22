using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Game.Core.Content;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>One line in the craft browser.</summary>
/// <param name="File">File name without extension; null for ready-made craft, which are templates and cannot be changed.</param>
/// <param name="Problem">Why the file cannot be opened.</param>
internal sealed record CraftEntry(string Name, CraftDesign? Design, string? File = null, DateTime Written = default, string? Problem = null)
{
    internal bool Stock => File is null;
}

/// <summary>The player's own designs, one plain JSON file each, next to the ready-made ones from content packs.</summary>
/// <remarks>A craft file has the same format as <c>content/*/crafts</c>, so a good design can be shared as a mod as it is.</remarks>
internal sealed class CraftLibrary(string directory, ContentDatabase content)
{
    private sealed record Draft(CraftDesign Design, string? File, bool Changed);
    // The leading dot keeps work in progress out of the browser.
    private string DraftPath => Path.Combine(directory, ".in-progress.json");

    internal IReadOnlyList<CraftEntry> Own() => !Directory.Exists(directory) ? [] :
        Directory.EnumerateFiles(directory, "*.json").Where(p => !Path.GetFileName(p).StartsWith('.')).Select(Read).OrderByDescending(e => e.Written).ToArray();
    internal IReadOnlyList<CraftEntry> Stock() => PartCatalog.StockCrafts(content).Select(d => new CraftEntry(d.Name, d)).ToArray();

    /// <summary>The file a craft of this name is kept in.</summary>
    internal static string FileFor(string name)
    {
        var stem = new StringBuilder();
        foreach (char c in name.ToLowerInvariant()) if (char.IsLetterOrDigit(c)) stem.Append(c); else if (stem.Length > 0 && stem[^1] != '-') stem.Append('-');
        string text = stem.ToString().Trim('-'); return text.Length == 0 ? "craft" : text[..Math.Min(text.Length, 60)];
    }
    internal bool Exists(string file) => File.Exists(PathOf(file));

    /// <summary>Writes a craft under its own name, replacing any earlier version, and returns the file's name.</summary>
    internal string Save(CraftDesign design)
    {
        string file = FileFor(design.Name); UserPaths.WriteAtomically(PathOf(file), JsonSerializer.Serialize(design with { Id = file }, GameJson.Indented)); return file;
    }
    internal void Delete(CraftEntry entry) { if (entry.File is not null) File.Delete(PathOf(entry.File)); }

    /// <summary>Keeps the current work so that a crash, a launch or a change of mind loses nothing.</summary>
    internal void SaveDraft(CraftDesign design, string? file, bool changed) => UserPaths.WriteAtomically(DraftPath, JsonSerializer.Serialize(new Draft(design, file, changed), GameJson.Options));
    internal (CraftDesign Design, string? File, bool Changed)? LoadDraft()
    {
        try { return File.Exists(DraftPath) && JsonSerializer.Deserialize<Draft>(File.ReadAllText(DraftPath), GameJson.Options) is { Design.Parts: not null } d ? (d.Design, d.File, d.Changed) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private string PathOf(string file) => Path.Combine(directory, file + ".json");
    private static CraftEntry Read(string path)
    {
        string file = Path.GetFileNameWithoutExtension(path); DateTime written = File.GetLastWriteTimeUtc(path);
        try
        {
            var design = JsonSerializer.Deserialize<CraftDesign>(File.ReadAllText(path), GameJson.Options);
            return design?.Parts is null || design.Name is null ? new(file, null, file, written, "Not a craft file") : new(design.Name, design, file, written);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(file, null, file, written, "This file is damaged"); }
    }
}
