using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Game.Core.Content;

/// <summary>pack.json: identity and load ordering of one content pack. The base
/// game is itself a pack ("core"), so mods use exactly the same mechanism.</summary>
public sealed record PackManifest(
    string Id, string Name, string Version, string Author = "", string Description = "",
    int Format = 1, string[]? Dependencies = null, string[]? LoadAfter = null);

/// <summary>A pack that was found on disk.</summary>
public sealed record LoadedPack(PackManifest Manifest, string Directory)
{
    internal PackFiles Files { get; init; } = new();
}

/// <summary>One merged content object and where its latest definition came from.</summary>
public sealed record ContentEntry(string Category, string Id, string PackId, string SourcePath, JsonObject Json)
{
    /// <summary>What the last pack changed, to go back to if the change turns out not to work.</summary>
    internal ContentEntry? Before { get; init; }
    public bool IsCore => PackId == ContentDatabase.CorePackId;
}

/// <summary>A non-fatal problem in a mod. The game keeps running; the UI lists these.</summary>
public sealed record ContentIssue(string PackId, string Path, string Message);

/// <summary>
/// Every data-driven thing in the game, merged from content packs.
/// </summary>
/// <remarks>
/// Layout: <c>&lt;pack&gt;/pack.json</c>, <c>&lt;pack&gt;/&lt;category&gt;/**/*.json</c> and
/// <c>&lt;pack&gt;/assets/**</c>. A JSON file holds one object with an <c>id</c>, or an
/// array of them. A category is just a directory name: adding a new kind of
/// content needs no change here.
/// <para>Later packs win. An object with an existing id replaces it; with
/// <c>"$patch": true</c> it is applied as an RFC 7396 merge patch instead, in which
/// <c>{ "$append": [ ... ] }</c> adds to a list rather than replacing it; with
/// <c>"$remove": true</c> it deletes the entry.</para>
/// <para>Errors in the core pack throw. In any other pack they are recorded in <see cref="Issues"/>, and what was there
/// before stays: <see cref="ContentRules"/> decides what is let in, and <see cref="ModLimits"/> how much of it.
/// The core pack is known by where it lies, never by what a pack says of itself.</para>
/// </remarks>
public sealed class ContentDatabase
{
    public const string CorePackId = "core";
    /// <summary>Among the mods not to use, this stands for all of them.</summary>
    public const string EveryMod = "*";
    private readonly Dictionary<string, SortedDictionary<string, ContentEntry>> _entries = new(StringComparer.Ordinal);
    private readonly List<ContentIssue> _issues = []; // sounds are read, and complained about, on other threads
    private readonly ConcurrentDictionary<(Type, string, string), object> _typed = new(); // read by parallel flights (tests, tools)
    private readonly ContentRules _rules;
    /// <summary>Counts what was taken back, for anything worked out from the content before.</summary>
    internal int Revision { get; private set; }

    /// <summary>The packs in use, in load order.</summary>
    public IReadOnlyList<LoadedPack> Packs { get; private set; } = [];
    /// <summary>Mods that were found but are not in use: switched off, or left out for a reason given in <see cref="Issues"/>.</summary>
    public IReadOnlyList<LoadedPack> Idle { get; private set; } = [];
    public IReadOnlyList<ContentIssue> Issues { get { lock (_issues) return _issues.ToArray(); } }

    private ContentDatabase(ContentRules rules) => _rules = rules;

    /// <summary>Loads the shipped content plus every pack under the given mod roots.</summary>
    public static ContentDatabase LoadDefault(params string[] modRoots) => Load(FindShippedContent(), modRoots);

    /// <summary>The <c>content</c> directory: beside the binary in a published build,
    /// or the repository's own copy during development.</summary>
    public static string FindShippedContent()
    {
        for (var p = new DirectoryInfo(AppContext.BaseDirectory); p is not null; p = p.Parent)
        {
            string candidate = Path.Combine(p.FullName, "content");
            if (File.Exists(Path.Combine(candidate, CorePackId, PackFiles.Manifest))) return candidate;
        }
        throw new DirectoryNotFoundException("Could not find content/core/pack.json next to the game.");
    }

    /// <param name="shipped">The directory that holds the base game's own pack.</param>
    /// <param name="modRoots">Directories whose immediate children are mods. Missing ones are ignored.</param>
    /// <param name="off">Ids of mods not to use.</param>
    /// <param name="leftOut">Ids of mods that are known not to work, and why.</param>
    /// <param name="restore">Essential entries to take from the base game whatever mods do to them, and why.</param>
    public static ContentDatabase Load(string shipped, IEnumerable<string> modRoots, ContentRules? rules = null,
        IReadOnlyCollection<string>? off = null, IReadOnlyDictionary<string, string>? leftOut = null,
        IReadOnlyDictionary<(string Category, string Id), string>? restore = null)
    {
        var database = new ContentDatabase(rules ?? CoreRules.Create()); var found = new Dictionary<string, LoadedPack>(StringComparer.Ordinal);
        found.Add(CorePackId, database.ReadCore(Path.Combine(shipped, CorePackId)));
        foreach (string root in modRoots.Where(Directory.Exists)) database.FindMods(root, found);
        var idle = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, why) in leftOut ?? new Dictionary<string, string>()) if (found.ContainsKey(id))
        {
            idle[id] = "did not work"; database.Report(id, found[id].Directory, why);
        }
        foreach (string id in found.Keys) if (id != CorePackId && off is not null && (off.Contains(id) || off.Contains(EveryMod))) idle[id] = "is switched off";
        database.Packs = database.Order(found, idle); database.Idle = found.Values.Except(database.Packs).ToArray();
        foreach (var pack in database.Packs) database.LoadPack(pack);
        foreach (var ((category, id), why) in restore ?? new Dictionary<(string, string), string>())
            while (database.Find(category, id) is { IsCore: false } changed) database.Revert(changed, why);
        database.CheckFits();
        return database;
    }

    private LoadedPack ReadCore(string directory)
    {
        var files = PackFiles.List(directory, (path, message) => throw new InvalidDataException($"{path}: {message}"));
        return new(ReadManifest(files) with { Id = CorePackId }, directory) { Files = files };
    }

    private void FindMods(string root, Dictionary<string, LoadedPack> found)
    {
        DirectoryInfo[] folders;
        try
        {
            folders = new DirectoryInfo(root).EnumerateDirectories().Where(d => d.Name[0] != '.').Take(ModLimits.Mods + 1)
                .OrderBy(d => d.Name, StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (PackFiles.IsFileError(ex))
        {
            Report("mods", root, "This folder cannot be read, so none of the mods in it were loaded."); return;
        }
        if (folders.Length > ModLimits.Mods) Report("mods", root, $"There are more than {ModLimits.Mods:N0} folders here; the rest were not loaded.");
        foreach (var folder in folders.Take(ModLimits.Mods))
        {
            // Until the manifest has been read, a mod goes by the name of its folder, which must not look like the base game either.
            string name = Printable(folder.Name, ModLimits.IdLength), manifest = Path.Combine(folder.FullName, PackFiles.Manifest);
            if (IsReserved(name)) name += " (folder)";
            if (PackFiles.IsLink(folder))
            {
                Report(name, folder.FullName, "This is a link, and links are not followed. Put the mod itself here, or name its folder with --mods."); continue;
            }
            var problems = new List<(string Path, string Message)>();
            try
            {
                var files = PackFiles.List(folder.FullName, (path, message) => problems.Add((path, message)));
                if (files.Find(PackFiles.Manifest) is null)
                {
                    // One reason why there is no manifest is enough.
                    var why = problems.Find(p => p.Path == folder.FullName || p.Path == manifest);
                    problems = [why.Path is null ? (folder.FullName, "There is no pack.json in this folder, so it is not a mod.") : why];
                    foreach (var (path, message) in problems) Report(name, path, message); continue;
                }
                var pack = new LoadedPack(ReadManifest(files), folder.FullName) { Files = files }; string id = pack.Manifest.Id;
                if (IsReserved(id)) throw new InvalidDataException($"The id \"{id}\" is reserved for the base game.");
                if (!found.TryAdd(id, pack)) throw new InvalidDataException($"Another mod already uses the id \"{id}\": {found[id].Directory}.");
                name = id; foreach (var (path, message) in problems) Report(name, path, message);
            }
            catch (Exception ex) { Report(name, manifest, Plainly.Say(ex, place: true)); }
        }
    }

    private static PackManifest ReadManifest(PackFiles files)
    {
        var read = JsonSerializer.Deserialize<PackManifest>(PackFiles.ReadText(files.Find(PackFiles.Manifest)
            ?? throw new InvalidDataException("There is no pack.json."), ModLimits.JsonFileBytes), GameJson.Options)
            ?? throw new InvalidDataException("This is empty.");
        if (string.IsNullOrEmpty(read.Id)) throw new InvalidDataException("\"id\" is missing."); CheckId(read.Id);
        if (read.Format != 1) throw new InvalidDataException("This mod was made for another version of the game: \"format\" must be 1.");
        static string[] Ids(string[]? ids) => ids?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().Take(ModLimits.Mods).ToArray() ?? [];
        // Shown on screen, so whatever is missing is filled in and nothing is endless.
        return read with
        {
            Name = Printable(read.Name, 100) is { Length: > 0 } name ? name : read.Id,
            Version = Printable(read.Version, 40), Author = Printable(read.Author, 200),
            Description = Printable(read.Description, 2000), Dependencies = Ids(read.Dependencies), LoadAfter = Ids(read.LoadAfter),
        };
    }

    private static bool IsReserved(string id) => id.Equals(CorePackId, StringComparison.OrdinalIgnoreCase);
    /// <summary>Ids end up in file names, saves and messages.</summary>
    private static void CheckId(string id)
    {
        if (id.Length > ModLimits.IdLength || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') || !id.Any(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException($"\"{Printable(id, 40)}\" cannot be an id: use up to {ModLimits.IdLength} letters, digits, '.', '-' and '_'.");
    }
    private static string Printable(string? text, int most)
    {
        text ??= ""; text = text.Length > most ? text[..most] : text;
        return string.Concat(text.Select(c => char.IsControl(c) || char.IsSurrogate(c) ? ' ' : c)).Trim();
    }

    /// <summary>Records a problem once. A mod with thousands of them has one problem.</summary>
    private void Report(string pack, string path, string message)
    {
        if (pack == CorePackId) throw new InvalidDataException($"{path}: {message}");
        var issue = new ContentIssue(pack, path, message);
        lock (_issues)
        {
            int count = _issues.Count(i => i.PackId == pack); if (count > ModLimits.Problems || _issues.Contains(issue)) return;
            _issues.Add(count < ModLimits.Problems ? issue : new(pack, path, "There are more problems than can be listed."));
        }
    }

    /// <summary>Records a problem discovered by a later, typed stage (for example a sound that cannot be made).</summary>
    /// <exception cref="InvalidDataException">The entry is the base game's own, and no mod is there to have caused it.</exception>
    public void ReportIssue(ContentEntry entry, string message)
    {
        string pack = entry.PackId;
        if (entry.IsCore) pack = Packs.Count > 1 ? string.Join(", ", Packs.Skip(1).Select(p => p.Manifest.Id))
            : throw new InvalidDataException($"{entry.SourcePath} ({entry.Id}): {message}");
        Report(pack, entry.SourcePath, $"{entry.Id}: {message}");
    }

    /// <summary>Core first, then dependency order, ties broken by id so load order never
    /// depends on the file system.</summary>
    private List<LoadedPack> Order(Dictionary<string, LoadedPack> found, Dictionary<string, string> idle)
    {
        var ordered = new List<LoadedPack>(); var state = new Dictionary<string, int>(StringComparer.Ordinal);
        bool Visit(string id)
        {
            if (state.TryGetValue(id, out int s)) return s == 2;
            if (idle.ContainsKey(id)) return false;
            state[id] = 1;
            var pack = found[id];
            foreach (string dependency in pack.Manifest.Dependencies ?? [])
                if (!found.ContainsKey(dependency) || !Visit(dependency))
                {
                    state[id] = 3;
                    string why = idle.GetValueOrDefault(dependency) ?? (found.ContainsKey(dependency)
                        ? "needs something else that is missing or, in turn, this mod" : "is not installed or is broken");
                    Report(id, pack.Directory, $"Not loaded: it needs \"{Printable(dependency, ModLimits.IdLength)}\", which {why}.");
                    return false;
                }
            foreach (string after in (pack.Manifest.LoadAfter ?? []).Where(found.ContainsKey)) if (!state.ContainsKey(after)) Visit(after);
            state[id] = 2; ordered.Add(pack); return true;
        }
        Visit(CorePackId);
        foreach (string id in found.Keys.Order(StringComparer.Ordinal)) Visit(id);
        return ordered;
    }

    private void LoadPack(LoadedPack pack)
    {
        bool core = pack.Manifest.Id == CorePackId; int count = 0; var edits = new Dictionary<(string, string), int>();
        foreach (string name in pack.Files.Names)
        {
            if (!name.EndsWith(".json", StringComparison.Ordinal) || name.IndexOf('/') is not (> 0 and var slash) || name[..slash] is PackFiles.Assets)
                continue;
            string category = name[..slash], path = pack.Files.Find(name)!; JsonNode?[] objects;
            try
            {
                var node = JsonNode.Parse(PackFiles.ReadText(path, ModLimits.JsonFileBytes), null, GameJson.Document);
                objects = node is JsonArray array ? array.ToArray() : [node];
            }
            catch (Exception ex) when (!core) { Report(pack.Manifest.Id, path, Plainly.Say(ex, place: true)); continue; }
            for (int i = 0; i < objects.Length; i++)
            {
                var node = objects[i]; string? id = null;
                try
                {
                    if (node is not JsonObject item || item["id"] is not JsonValue given || !given.TryGetValue(out id) || id.Length == 0)
                        throw new InvalidDataException($"{(objects.Length > 1 ? $"object {i + 1}: " : "")}Every content object needs a non-empty \"id\".");
                    if (!core && ++count > ModLimits.Entries)
                    {
                        Report(pack.Manifest.Id, path, $"There are more than {ModLimits.Entries:N0} content objects in this mod; the rest were not loaded.");
                        return;
                    }
                    CheckId(id);
                    if (!core && (edits[(category, id)] = edits.GetValueOrDefault((category, id)) + 1) > ModLimits.EditsOfOneEntry)
                        throw new InvalidDataException($"A mod can change one object {ModLimits.EditsOfOneEntry} times at most.");
                    Merge(category, id, pack.Manifest.Id, path, (JsonObject)item.DeepClone());
                }
                catch (Exception ex) when (!core)
                {
                    string which = id is { Length: > 0 } ? Printable(id, 40) + ": " : "";
                    Report(pack.Manifest.Id, path, which + Plainly.Say(ex) + Instead(Find(category, id ?? "")));
                }
            }
        }
    }

    /// <summary>Tells a modder what the game uses in place of something it refused.</summary>
    private string Instead(ContentEntry? kept) => kept is null ? ""
        : kept.IsCore ? " The base game's version is used instead." : $" The version from \"{kept.PackId}\" is used instead.";

    private void Merge(string category, string id, string pack, string path, JsonObject json)
    {
        if (!_entries.TryGetValue(category, out var entries)) _entries[category] = entries = new(StringComparer.Ordinal);
        bool Flag(string name)
        {
            bool set = false;
            if (json[name] is { } flag && (flag is not JsonValue v || !v.TryGetValue(out set)))
                throw new InvalidDataException($"\"{name}\" must be true or false.");
            json.Remove(name); return set;
        }
        bool patch = Flag("$patch"), remove = Flag("$remove"); var before = entries.GetValueOrDefault(id);
        if ((patch || remove) && before is null) throw new InvalidDataException($"Nothing to {(patch ? "patch" : "remove")}: {category}/{id}.");
        if (remove)
        {
            if (_rules.IsEssential(category, id)) throw new InvalidDataException("The game cannot start without this, so it can be changed but not removed.");
            entries.Remove(id); return;
        }
        if (patch) json = (JsonObject)MergePatch(before!.Json.DeepClone(), json)!;
        var entry = new ContentEntry(category, id, pack, path, json) { Before = before };
        // Storing what was checked, unread, also takes a fraction of the memory.
        entries[id] = pack == CorePackId ? entry : entry with { Json = _rules.Check(entry) };
    }

    /// <summary>Checks what can only be judged once everything is there, and takes back what does not fit. Taking one
    /// thing back can spoil another, so it starts over until all is well: at the latest, with nothing of any mod left.</summary>
    private void CheckFits()
    {
        while (Packs.Count > 1 && _rules.Linked.Any(TookBack)) { }
        bool TookBack(string category)
        {
            bool any = false;
            foreach (var entry in Entries(category).Where(e => !e.IsCore).ToArray())
                try { _rules.CheckFit(this, entry); }
                catch (Exception ex) { Revert(entry, Plainly.Say(ex)); any = true; }
            return any;
        }
    }

    /// <summary>What mods have changed of the things the game cannot start without.</summary>
    internal IEnumerable<ContentEntry> ChangedEssentials =>
        _entries.Values.SelectMany(e => e.Values).Where(e => !e.IsCore && _rules.IsEssential(e.Category, e.Id));

    /// <summary>Goes back to what an entry was before the last mod changed it.</summary>
    internal void Revert(ContentEntry entry, string why)
    {
        if (entry.Before is { } before) _entries[entry.Category][entry.Id] = before; else _entries[entry.Category].Remove(entry.Id);
        Revision++; foreach (var key in _typed.Keys.Where(k => k.Item2 == entry.Category && k.Item3 == entry.Id)) _typed.TryRemove(key, out _);
        Report(entry.PackId, entry.SourcePath, $"{entry.Id}: {why}{Instead(entry.Before)}");
    }

    /// <summary>RFC 7396 (objects merge recursively, null deletes, everything else replaces) plus one
    /// extension: an object whose keys start with <c>$</c> edits a list instead of replacing it.</summary>
    internal static JsonNode? MergePatch(JsonNode? target, JsonNode? patch)
    {
        if (patch is not JsonObject changes) return patch?.DeepClone();
        if (changes.Any(c => c.Key.StartsWith('$'))) return EditList(target, changes);
        var result = target as JsonObject ?? [];
        foreach (var (name, value) in changes.ToArray())
        {
            if (value is null) { result.Remove(name); continue; }
            var existing = result[name]; result.Remove(name);
            result[name] = MergePatch(existing, value);
        }
        return result;
    }

    /// <summary>Removes, patches, then adds, so that several mods can work on one list without repeating it.</summary>
    private static JsonArray EditList(JsonNode? target, JsonObject edits)
    {
        if (target is not (null or JsonArray)) throw new InvalidDataException($"{string.Join(", ", edits.Select(e => e.Key))} needs a list to work on.");
        var list = target as JsonArray ?? [];
        static string? Key(JsonNode? item) => item switch
        {
            JsonObject o => (o["id"] ?? o["name"] ?? o["label"])?.ToString(),
            JsonValue v => v.ToString(),
            _ => null
        };
        if (edits.Sum(e => e.Value switch { JsonArray a => a.Count, JsonObject o => o.Count, _ => 0 }) > ModLimits.ListEdits)
            throw new InvalidDataException($"One edit of a list can name {ModLimits.ListEdits:N0} items at most.");
        int Find(string key) => list.Select(Key).ToList().IndexOf(key) is >= 0 and var at ? at : throw new InvalidDataException($"The list has no item \"{key}\".");
        JsonArray Items(string edit) => edits[edit] switch { null => [], JsonArray a => a, _ => throw new InvalidDataException($"{edit} needs a list.") };
        if (edits.FirstOrDefault(e => e.Key is not ("$remove" or "$items" or "$prepend" or "$append")).Key is { } odd)
            throw new InvalidDataException($"A list is edited with $append, $prepend, $items and $remove; \"{odd}\" is not one of them.");
        foreach (var item in Items("$remove")) list.RemoveAt(Find(item?.ToString() ?? ""));
        if (edits["$items"] is { } items)
            foreach (var (key, change) in items as JsonObject ?? throw new InvalidDataException("$items needs an object of changes by id or name."))
            { int at = Find(key); var item = list[at]; list[at] = null; list[at] = MergePatch(item, change); }
        int first = 0; foreach (var item in Items("$prepend")) list.Insert(first++, item?.DeepClone());
        foreach (var item in Items("$append")) list.Add(item?.DeepClone());
        return list;
    }

    /// <summary>Entries of a category in id order; empty when no pack defines any.</summary>
    public IReadOnlyCollection<ContentEntry> Entries(string category) =>
        _entries.TryGetValue(category, out var entries) ? entries.Values : [];

    public ContentEntry? Find(string category, string id) =>
        _entries.TryGetValue(category, out var entries) && entries.TryGetValue(id, out var entry) ? entry : null;

    /// <summary>Deserializes (once) and returns one object; throws when missing or malformed.</summary>
    public T Get<T>(string category, string id) where T : class
    {
        var key = (typeof(T), category, id);
        if (_typed.TryGetValue(key, out var cached)) return (T)cached;
        var entry = Find(category, id) ?? throw new KeyNotFoundException($"No {category} content with id '{id}'.");
        T value;
        try { value = entry.Json.Deserialize<T>(GameJson.Options) ?? throw new InvalidDataException("Empty object."); }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new InvalidDataException($"{entry.SourcePath} ({id}): {Plainly.Say(ex)}", ex);
        }
        _typed[key] = value;
        return value;
    }

    /// <summary>All valid objects of a category in id order. A malformed mod object is
    /// reported and skipped; a malformed core object throws.</summary>
    public IReadOnlyList<T> All<T>(string category) where T : class
    {
        var result = new List<T>();
        foreach (var entry in Entries(category))
            try { result.Add(Get<T>(category, entry.Id)); }
            catch (InvalidDataException ex) when (!entry.IsCore) { ReportIssue(entry, ex.Message); }
        return result;
    }

    /// <summary>Finds <c>assets/&lt;relative&gt;</c> in the last pack that has it, so mods can
    /// replace individual sounds and textures. Null when absent.</summary>
    public string? ResolveAsset(string relative)
    {
        for (int i = Packs.Count - 1; i >= 0; i--) if (Packs[i].Files.Find($"{PackFiles.Assets}/{relative}") is { } path) return path;
        return null;
    }

    /// <summary>Finds <c>assets/&lt;relative&gt;</c> in the base game, whatever mods have there. For what a mod must not bring.</summary>
    public string? ResolveCoreAsset(string relative) => Packs.FirstOrDefault(p => p.Manifest.Id == CorePackId)?.Files.Find($"{PackFiles.Assets}/{relative}");

    /// <summary>Reads an asset, but never more of it than an asset may have.</summary>
    public static byte[] ReadAsset(string path) => PackFiles.Read(path, ModLimits.AssetFileBytes);

    /// <summary>Every asset in a folder, by its path inside that folder, with the pack whose version counts.</summary>
    public IReadOnlyDictionary<string, (string PackId, string Path)> Assets(string folder)
    {
        string prefix = $"{PackFiles.Assets}/{folder}/"; var result = new SortedDictionary<string, (string, string)>(StringComparer.Ordinal);
        foreach (var pack in Packs) foreach (string name in pack.Files.Names.Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
            result[name[prefix.Length..]] = (pack.Manifest.Id, pack.Files.Find(name)!);
        return result;
    }
}
