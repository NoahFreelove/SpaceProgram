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

/// <summary>A design on the bench together with where it is kept.</summary>
/// <param name="File">File it was last saved to or opened from; null when it has none yet.</param>
/// <param name="Changed">Whether there is anything in it that the file does not have.</param>
internal sealed record CraftWork(CraftDesign Design, string? File = null, bool Changed = false);

/// <summary>The player's own designs, one plain JSON file each, next to the ready-made ones from content packs.</summary>
/// <remarks>A craft file has the same format as <c>content/*/crafts</c>, so a good design can be shared as a mod as it is.</remarks>
internal sealed class CraftLibrary(string directory, ContentDatabase content)
{
    /// <summary>The player's own folder; pictures get one that is thrown away.</summary>
    internal static CraftLibrary For(GameServices services) =>
        new(services.IsCapture ? Path.Combine(Path.GetTempPath(), $"space-program-capture-{Environment.ProcessId}") : UserPaths.Crafts, services.Content);

    // The leading dot keeps work in progress out of the browser.
    private string DraftPath(string slot) => Path.Combine(directory, $".{FileFor(slot)}.json");

    internal IReadOnlyList<CraftEntry> Own()
    {
        try
        {
            return !Directory.Exists(directory) ? [] : Directory.EnumerateFiles(directory, "*.json").Where(p => !Path.GetFileName(p).StartsWith('.')).Select(Read)
                .OrderBy(e => e.Problem is not null).ThenByDescending(e => e.Written).ToArray();
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"{directory}: {ex.Message}"); return []; }
    }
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
        string file = FileFor(design.Name);
        UserPaths.WriteAtomically(PathOf(file), JsonSerializer.Serialize(design with { Id = file, Mods = ModsIn(design) }, GameJson.Indented)); return file;
    }
    /// <summary>The mods behind the parts of a design. Those that were noted before stay for as long as something in it is missing.</summary>
    private UsedMod[]? ModsIn(CraftDesign design)
    {
        string[] parts = design.Parts.Select(p => p.Part).Distinct().ToArray(); var ids = parts.SelectMany(p => content.ModsBehind("parts", p)).Select(m => m.Manifest.Id).ToHashSet(StringComparer.Ordinal);
        var mods = (ids.Count == 0 ? [] : content.UsedMods.Where(m => ids.Contains(m.Id))).ToList();
        if (parts.Any(p => content.Find("parts", p) is null)) mods.AddRange((design.Mods ?? []).Where(m => m is not null && content.Packs.All(p => p.Manifest.Id != m.Id)));
        return mods.Count > 0 ? mods.ToArray() : null;
    }
    /// <returns>Why it is still there, or null.</returns>
    internal string? Delete(CraftEntry entry)
    {
        try { if (entry.File is not null) File.Delete(PathOf(entry.File)); return null; }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { return $"It could not be deleted, because {SafeFile.Say(ex)}."; }
    }

    /// <summary>Keeps the current work so that a crash, a launch or a change of mind loses nothing.</summary>
    internal void SaveDraft(string slot, CraftWork work) => UserPaths.WriteAtomically(DraftPath(slot), JsonSerializer.Serialize(work, GameJson.Options));
    internal void PutDraftAside(string slot) { if (File.Exists(DraftPath(slot))) SafeFile.SetAside(DraftPath(slot), "put-aside"); }
    internal void DropDraft(string slot)
    {
        try { if (File.Exists(DraftPath(slot))) File.Delete(DraftPath(slot)); }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"{DraftPath(slot)}: {ex.Message}"); }
    }
    internal CraftWork? LoadDraft(string slot)
    {
        try
        {
            string path = DraftPath(slot); if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<CraftWork>(File.ReadAllText(path), GameJson.Options) is { } work && IsWhole(work.Design) ? work : null;
        }
        catch (JsonException) { SafeFile.SetAside(DraftPath(slot), "unreadable"); return null; }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { return null; }
    }

    /// <summary>The JSON reader leaves null wherever something was left out.</summary>
    private static bool IsWhole(CraftDesign? design) => design is { Name: not null, Parts: not null } && design.Parts.All(p => p is { Id: not null, Part: not null })
        && (design.Stages?.All(s => s is not null && s.All(id => id is not null)) ?? true);

    private string PathOf(string file) => Path.Combine(directory, file + ".json");
    private static CraftEntry Read(string path)
    {
        string file = Path.GetFileNameWithoutExtension(path); DateTime written = File.GetLastWriteTimeUtc(path);
        try
        {
            var design = JsonSerializer.Deserialize<CraftDesign>(File.ReadAllText(path), GameJson.Options);
            return design?.Parts is null || design.Name is null ? new(file, null, file, written, "Not a craft file")
                : IsWhole(design) ? new(design.Name, design, file, written) : new(file, null, file, written, "This file is damaged");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new(file, null, file, written, "This file is damaged");
        }
    }
}
