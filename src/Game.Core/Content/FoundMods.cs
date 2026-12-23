using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Game.Core.Scripts;

namespace Game.Core.Content;

/// <summary>pack.json: identity and load ordering of one content pack. The base
/// game is itself a pack ("core"), so mods use exactly the same mechanism.</summary>
public sealed record PackManifest(
    string Id, string Name, string Version, string Author = "", string Description = "",
    int Format = 1, ModNeed[]? Dependencies = null, string[]? LoadAfter = null);

/// <summary>What a mod is made of, so that somebody can decide about it. Worked out from its files; what its author says does not come into it.</summary>
/// <remarks>Anything that lets a mod run something gets a label of its own here, and its files their place in <see cref="LoadedPack.Labels"/>.</remarks>
public enum ModLabel
{
    Content,
    /// <summary>Something that runs. What it may do is in <see cref="LoadedPack.Scripts"/>.</summary>
    Scripts
}

/// <summary>A pack that was found on disk.</summary>
/// <param name="Directory">Its folder, or the archive it is still in.</param>
public sealed record LoadedPack(PackManifest Manifest, string Directory)
{
    internal PackFiles Files { get; init; } = null!;
    public bool IsArchive => Files is ArchiveFiles;
    /// <summary>See <see cref="PackFiles.Fingerprint"/>. Takes as long as reading the whole pack, once.</summary>
    public string Fingerprint => Files.Fingerprint;
    /// <summary>The fingerprint of what lies there at this moment, which may be something else than what was found.</summary>
    /// <exception cref="InvalidDataException">It is no longer a mod that can be used.</exception>
    public string FingerprintNow()
    {
        var files = PackFiles.Open(Directory, (_, _) => { }); if (files.Find(PackFiles.Manifest) is null) throw new InvalidDataException("There is no pack.json in this folder any more.");
        return files.Fingerprint;
    }

    public IReadOnlyList<ModLabel> Labels => [.. Kinds.Any(k => k != ScriptLibrary.Folder) ? new[] { ModLabel.Content } : [], .. Scripts is null ? Array.Empty<ModLabel>() : [ModLabel.Scripts]];
    /// <inheritdoc cref="PackFiles.Kinds"/>
    public IReadOnlyList<string> Kinds => Files.Kinds;
    /// <summary>What its scripts are and may do, as its files declare it. Null without any.</summary>
    public ModScripts? Scripts => Files.Scripts;
}

/// <summary>A non-fatal problem in a mod. The game keeps running; the UI lists these.</summary>
public sealed record ContentIssue(string PackId, string Path, string Message);

/// <summary>The mods that lie in some folders: listed and identified, and nothing in them used yet.</summary>
public sealed class FoundMods
{
    private static readonly string[] OtherArchives = [".rar", ".7z", ".tar", ".gz", ".tgz", ".xz", ".bz2", ".zst"];
    private readonly Dictionary<string, LoadedPack> _packs = new(StringComparer.Ordinal); private readonly IssueList _issues = new();
    private FoundMods() { }

    public static FoundMods None { get; } = new();
    /// <param name="roots">Directories whose immediate children are mods, as folders or as .zip files. Missing ones are ignored.</param>
    public static FoundMods In(IEnumerable<string> roots)
    {
        var found = new FoundMods(); foreach (string root in roots.Where(System.IO.Directory.Exists)) found.Look(root); return found;
    }

    public IReadOnlyCollection<LoadedPack> Packs => _packs.Values;
    /// <summary>What is wrong with them as files, also with those that turned out not to be mods.</summary>
    public IReadOnlyList<ContentIssue> Issues => _issues.All;

    private void Look(string root)
    {
        FileSystemInfo[] items;
        try
        {
            items = new DirectoryInfo(root).EnumerateFileSystemInfos().Where(i => i.Name[0] != '.' && (i is DirectoryInfo || PackFiles.IsArchive(i.Name) || IsAstray(i.Name)))
                .Take(ModLimits.Mods + 1).OrderBy(i => i.Name, StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (PackFiles.IsFileError(ex))
        {
            _issues.Add(new("mods", root, "This folder cannot be read, so none of the mods in it were loaded.")); return;
        }
        if (items.Length > ModLimits.Mods) _issues.Add(new("mods", root, $"There are more than {ModLimits.Mods:N0} mods here; the rest were not loaded."));
        foreach (var item in items.Take(ModLimits.Mods)) Identify(item);
    }
    /// <summary>Files that somebody put here in good faith and that would otherwise be passed over without a word.</summary>
    private static bool IsAstray(string name) => name == PackFiles.Manifest || OtherArchives.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private void Identify(FileSystemInfo item)
    {
        // Until the manifest has been read, a mod goes by the name of its folder, which must not look like the base game either.
        string name = Printable(item.Name, ModLimits.IdLength), place = item.FullName; bool archive = item is FileInfo;
        if (IsReserved(name)) name += " (folder)";
        void Say(string path, string message) => _issues.Add(new(name, path, message));
        if (PackFiles.IsLink(item)) { Say(place, "This is a link, and links are not followed. Put the mod itself here, or name its folder with --mods."); return; }
        if (archive && !PackFiles.IsArchive(item.Name))
        {
            Say(place, item.Name == PackFiles.Manifest ? "This belongs to a mod, but lies here by itself. Give the mod a folder of its own."
                : "This kind of archive cannot be read. Get the mod as a .zip, or unpack it here."); return;
        }
        string manifest = Path.Combine(place, PackFiles.Manifest); var problems = new List<(string Path, string Message)>();
        try
        {
            if (archive && ((FileInfo)item).Length == 0) throw new InvalidDataException("This file is empty, or is not an ordinary file.");
            var files = PackFiles.Open(place, (path, message) => problems.Add((path, message)));
            if (files.Find(PackFiles.Manifest) is null)
            {
                // One reason why there is no manifest is enough.
                var why = problems.Find(p => p.Path == place || p.Path == manifest);
                if (why.Path is null) Say(place, "There is no pack.json in this folder, so it is not a mod."); else Say(why.Path, why.Message);
                files.Rest(); return;
            }
            var pack = new LoadedPack(ReadManifest(files), place) { Files = files }; files.Rest(); string id = pack.Manifest.Id;
            if (IsReserved(id)) throw new InvalidDataException($"The id \"{id}\" is reserved for the base game.");
            if (!_packs.TryAdd(id, pack)) throw new InvalidDataException($"This has the same id as {_packs[id].Manifest.Name}, which is in {_packs[id].Directory}: \"{id}\". Only that one is used.");
            name = id; foreach (var (path, message) in problems) Say(path, message);
        }
        catch (Exception ex) { Say(archive ? place : manifest, Plainly.Say(ex, place: true)); }
    }

    internal static PackManifest ReadManifest(PackFiles files)
    {
        if (files.Find(PackFiles.Manifest) is null) throw new InvalidDataException("There is no pack.json.");
        var read = JsonSerializer.Deserialize<PackManifest>(files.ReadText(PackFiles.Manifest), GameJson.Options) ?? throw new InvalidDataException("This is empty.");
        if (string.IsNullOrEmpty(read.Id)) throw new InvalidDataException("\"id\" is missing."); CheckId(read.Id);
        if (read.Format != 1) throw new InvalidDataException("This mod was made for another version of the game: \"format\" must be 1.");
        static string[] Ids(string[]? ids) => ids?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().Take(ModLimits.Mods).ToArray() ?? [];
        // Said twice, the stricter one counts.
        static ModNeed[] Needs(ModNeed[]? needs) => needs?.Where(n => n is not null && !(n.Id is "" && n.From is "" && n.Name is "")).Take(ModLimits.Mods).Select(n => n.Checked()).GroupBy(n => n.Id)
            .Select(g => g.Aggregate((a, b) => ModVersion.Compare(a.From, b.From) >= 0 ? a : b)).ToArray() ?? [];
        // Shown on screen, so whatever is missing is filled in and nothing is endless.
        return read with
        {
            Name = Printable(read.Name, 100) is { Length: > 0 } name ? name : read.Id,
            Version = Printable(read.Version, 40), Author = Printable(read.Author, 200),
            Description = Printable(read.Description, 2000), Dependencies = Needs(read.Dependencies), LoadAfter = Ids(read.LoadAfter),
        };
    }

    private static bool IsReserved(string id) => id.Equals(ContentDatabase.CorePackId, StringComparison.OrdinalIgnoreCase);
    /// <summary>Ids end up in file names, saves and messages.</summary>
    internal static void CheckId(string id)
    {
        if (id.Length > ModLimits.IdLength || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') || !id.Any(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException($"\"{Printable(id, 40)}\" cannot be an id: use up to {ModLimits.IdLength} letters, digits, '.', '-' and '_'.");
    }
    internal static string Printable(string? text, int most)
    {
        text ??= ""; text = text.Length > most ? text[..most] : text;
        return string.Concat(text.Select(c => IsPrintable(c) ? c : ' ')).Trim();
    }
    /// <summary>Neither something that ends the line, turns the direction of writing round or cannot be seen, nor half a letter.</summary>
    internal static bool IsPrintable(char c) => !char.IsControl(c) && !char.IsSurrogate(c) && char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator);
}

/// <summary>Problems, each said once. A mod with thousands of them has one problem. Sounds are read, and complained about, on other threads.</summary>
internal sealed class IssueList
{
    private readonly List<ContentIssue> _issues = [];
    internal IReadOnlyList<ContentIssue> All { get { lock (_issues) return _issues.ToArray(); } }
    internal void Add(ContentIssue issue)
    {
        lock (_issues)
        {
            int count = _issues.Count(i => i.PackId == issue.PackId); if (count > ModLimits.Problems || _issues.Contains(issue)) return;
            _issues.Add(count < ModLimits.Problems ? issue : issue with { Message = "There are more problems than can be listed." });
        }
    }
}
