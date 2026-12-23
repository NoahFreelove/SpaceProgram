using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Game.Core.Scripts;
using Game.Craft;

namespace Game.Core.Content;

/// <summary>One merged content object and where its latest definition came from.</summary>
public sealed record ContentEntry(string Category, string Id, string PackId, string SourcePath, JsonObject Json)
{
    /// <summary>What the last pack changed, to go back to if the change turns out not to work.</summary>
    internal ContentEntry? Before { get; init; }
    public bool IsCore => PackId == ContentDatabase.CorePackId;
}

/// <summary>Something was asked for that no pack in use has.</summary>
public sealed class ContentMissingException(string category, string id) : KeyNotFoundException($"No {category} content with id '{id}'.")
{
    public string Category => category;
    public string Id => id;
}

/// <summary>A file that a pack brought along, to be read when it is needed.</summary>
/// <param name="Path">Where it is, for people. In an archive there is no such file on the disk.</param>
/// <param name="Read">Its bytes, but never more of them than an asset may have. Safe on any thread.</param>
public sealed record PackAsset(string PackId, string Path, Func<byte[]> Read);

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
    private const string Off = "is switched off";
    private readonly Dictionary<string, SortedDictionary<string, ContentEntry>> _entries = new(StringComparer.Ordinal);
    private readonly IssueList _issues = new(); private readonly Dictionary<(string Category, string Id), List<ModChange>> _changes = [];
    private readonly ConcurrentDictionary<(Type, string, string), object> _typed = new(); // read by parallel flights (tests, tools)
    private readonly ContentRules _rules;
    /// <summary>Counts what was taken back, for anything worked out from the content before.</summary>
    internal int Revision { get; private set; }

    /// <summary>The packs in use, in load order.</summary>
    public IReadOnlyList<LoadedPack> Packs { get; private set; } = [];
    /// <summary>Mods that were found but are not in use: switched off, or left out for a reason given in <see cref="Issues"/>.</summary>
    public IReadOnlyList<LoadedPack> Idle { get; private set; } = [];
    /// <summary>Whether a mod is not in use because somebody wanted it so, and not because it does not work.</summary>
    public bool IsSwitchedOff(string id) => _off.Contains(id);
    private readonly HashSet<string> _off = new(StringComparer.Ordinal);
    /// <summary>Everything that lies in the mods folders, whether it is in use or not.</summary>
    public FoundMods Found { get; }
    /// <summary>Which of the player's own programs have run here. The game sets it when it starts; without it, what is started from now on counts.</summary>
    public KnownPrograms Programs { get; set; } = new();
    /// <summary>What is wrong with the mods in use, and with whatever could not even be identified.</summary>
    public IReadOnlyList<ContentIssue> Issues => _issues.All;

    private ContentDatabase(ContentRules rules, FoundMods found) { _rules = rules; Found = found; }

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
        IReadOnlyDictionary<(string Category, string Id), string>? restore = null) => Load(shipped, FoundMods.In(modRoots), rules, off, leftOut, restore);

    /// <inheritdoc cref="Load(string, IEnumerable{string}, ContentRules?, IReadOnlyCollection{string}?, IReadOnlyDictionary{string, string}?, IReadOnlyDictionary{ValueTuple{string, string}, string}?)"/>
    public static ContentDatabase Load(string shipped, FoundMods mods, ContentRules? rules = null,
        IReadOnlyCollection<string>? off = null, IReadOnlyDictionary<string, string>? leftOut = null,
        IReadOnlyDictionary<(string Category, string Id), string>? restore = null)
    {
        var database = new ContentDatabase(rules ?? CoreRules.Create(), mods); var found = mods.Packs.ToDictionary(p => p.Manifest.Id, StringComparer.Ordinal);
        found.Add(CorePackId, ReadCore(Path.Combine(shipped, CorePackId)));
        var idle = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, why) in leftOut ?? new Dictionary<string, string>()) if (found.ContainsKey(id))
        {
            idle[id] = "did not work"; database.Report(id, found[id].Directory, why);
        }
        foreach (string id in found.Keys) if (id != CorePackId && off is not null && (off.Contains(id) || off.Contains(EveryMod))) { idle[id] = Off; database._off.Add(id); }
        // What is wrong with a mod that nobody uses is nobody's trouble.
        foreach (var issue in mods.Issues) if (idle.GetValueOrDefault(issue.PackId) != Off) database._issues.Add(issue);
        database.Packs = database.Order(found, idle); database.Idle = found.Values.Except(database.Packs).ToArray();
        foreach (var pack in database.Packs) database.LoadPack(pack);
        foreach (var ((category, id), why) in restore ?? new Dictionary<(string, string), string>())
            while (database.Find(category, id) is { IsCore: false } changed) database.Revert(changed, why);
        database.CheckFits(); foreach (var pack in database.Packs) pack.Files.Rest();
        return database;
    }

    private static LoadedPack ReadCore(string directory)
    {
        var files = PackFiles.Open(directory, (path, message) => throw new InvalidDataException($"{path}: {message}"));
        return new(FoundMods.ReadManifest(files) with { Id = CorePackId }, directory) { Files = files };
    }

    private void Report(string pack, string path, string message)
    {
        if (pack == CorePackId) throw new InvalidDataException($"{path}: {message}");
        _issues.Add(new(pack, path, message));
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
            foreach (var need in pack.Manifest.Dependencies ?? [])
            {
                var here = found.GetValueOrDefault(need.Id); string? why = here is null ? ", which is not installed or cannot be read" : !need.IsMetBy(here) ? $", and the one here is {(here.Manifest.Version.Length > 0 ? here.Manifest.Version : "without a version")}"
                    : Visit(need.Id) ? null : $", which {idle.GetValueOrDefault(need.Id) ?? "needs something else that is missing or, in turn, this mod"}";
                if (why is null) continue; state[id] = 3; Report(id, pack.Directory, $"Not loaded: it needs {need.Said(here)}{why}."); return false;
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
        foreach (string name in pack.Files.Names.Where(PackFiles.IsScript))
            try { _texts[(pack.Manifest.Id, name)] = pack.Files.ReadText(name); } catch (Exception ex) when (!core) { Report(pack.Manifest.Id, pack.Files.Find(name)!, Plainly.Say(ex, place: true)); }
        foreach (string name in pack.Files.Names)
        {
            if (!name.EndsWith(".json", StringComparison.Ordinal) || name.IndexOf('/') is not (> 0 and var slash) || name[..slash] is PackFiles.Assets)
                continue;
            string category = name[..slash], path = pack.Files.Find(name)!; JsonNode?[] objects;
            try
            {
                var node = JsonNode.Parse(pack.Files.ReadText(name), null, GameJson.Document);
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
                    FoundMods.CheckId(id);
                    if (!core && (edits[(category, id)] = edits.GetValueOrDefault((category, id)) + 1) > ModLimits.EditsOfOneEntry)
                        throw new InvalidDataException($"A mod can change one object {ModLimits.EditsOfOneEntry} times at most.");
                    Merge(category, id, pack.Manifest.Id, path, (JsonObject)item.DeepClone());
                }
                catch (Exception ex) when (!core)
                {
                    string which = id is { Length: > 0 } ? FoundMods.Printable(id, 40) + ": " : "";
                    Report(pack.Manifest.Id, path, which + Plainly.Say(ex) + Instead(Find(category, id ?? "")));
                }
            }
        }
    }

    /// <summary>Tells a modder what the game uses in place of something it refused.</summary>
    private string Instead(ContentEntry? kept) => kept is null ? ""
        : kept.IsCore ? " The base game's version is used instead." : $" The version from {Packs.FirstOrDefault(p => p.Manifest.Id == kept.PackId)?.Manifest.Name ?? kept.PackId} is used instead.";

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
            entries.Remove(id); Note(null, false); return;
        }
        // Kept as it was written, but as text that nobody has taken apart yet.
        var written = patch && pack != CorePackId ? JsonObject.Create(JsonSerializer.SerializeToElement(json)) : null;
        if (patch) json = (JsonObject)MergePatch(before!.Json.DeepClone(), json)!;
        var entry = new ContentEntry(category, id, pack, path, json) { Before = before };
        // Storing what was checked, unread, also takes a fraction of the memory.
        if (pack == CorePackId) { entries[id] = entry; return; }
        entries[id] = entry with { Json = _rules.Check(entry) }; Note(written ?? entries[id].Json, patch);
        void Note(JsonObject? said, bool part)
        {
            if (!_changes.TryGetValue((category, id), out var changes)) _changes[(category, id)] = changes = [];
            changes.Add(new(pack, said, part));
        }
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
        if (_changes.TryGetValue((entry.Category, entry.Id), out var changes) && changes.FindLastIndex(c => c.PackId == entry.PackId) is >= 0 and var last) changes.RemoveAt(last);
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

    private readonly Dictionary<(string Pack, string Name), string> _texts = [];
    /// <summary>A script that a pack in use has, or null. All of them are read together with the rest of the pack: what the player has said yes to is what runs, whatever becomes of the file.</summary>
    /// <param name="name">Inside the pack, with <c>/</c> between folders.</param>
    internal string? TextOf(string pack, string name) => _texts.GetValueOrDefault((pack, name));

    internal Scripts.ModScripts? ScriptsOf(string pack) => Packs.FirstOrDefault(p => p.Manifest.Id == pack)?.Files?.Scripts;
    /// <summary>All such texts of a pack.</summary>
    internal IEnumerable<string> TextsOf(string pack, string folder, string extension) =>
        (Packs.FirstOrDefault(p => p.Manifest.Id == pack)?.Files.Names ?? []).Where(n => n.StartsWith(folder, StringComparison.Ordinal) && n.EndsWith(extension, StringComparison.Ordinal)).Select(n => TextOf(pack, n)).OfType<string>();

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
        var entry = Find(category, id) ?? throw new ContentMissingException(category, id);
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
    public PackAsset? ResolveAsset(string relative)
    {
        string name = $"{PackFiles.Assets}/{relative}"; for (int i = Packs.Count - 1; i >= 0; i--) if (Packs[i].Files.Find(name) is not null) return Asset(Packs[i], name);
        return null;
    }
    private static PackAsset Asset(LoadedPack pack, string name) => new(pack.Manifest.Id, pack.Files.Find(name)!, () => pack.Files.Read(name));

    /// <summary>Finds <c>assets/&lt;relative&gt;</c> in the base game, whatever mods have there. For what a mod must not bring.</summary>
    public string? ResolveCoreAsset(string relative) => Packs.FirstOrDefault(p => p.Manifest.Id == CorePackId)?.Files.Find($"{PackFiles.Assets}/{relative}");

    /// <summary>Every asset in a folder, by its path inside that folder, from the pack whose version counts.</summary>
    public IReadOnlyDictionary<string, PackAsset> Assets(string folder)
    {
        string prefix = $"{PackFiles.Assets}/{folder}/"; var result = new SortedDictionary<string, PackAsset>(StringComparer.Ordinal);
        foreach (var pack in Packs) foreach (string name in pack.Files.Names.Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
            result[name[prefix.Length..]] = Asset(pack, name);
        return result;
    }

    // ---- who did what ---------------------------------------------------

    /// <summary>The mods that made something what it is, in the order they came. Empty when it is as the base game has it, or is not there at all.</summary>
    public IReadOnlyList<LoadedPack> ModsBehind(string category, string id) => Find(category, id) is not null && _changes.TryGetValue((category, id), out var changes)
        ? Packs.Where(p => changes.Any(c => c.PackId == p.Manifest.Id)).ToArray() : [];

    /// <summary>Whether a mod can leave traces in a career. One that is only seen and heard cannot; whatever kind of file nobody has thought of counts as if it could.</summary>
    public bool ChangesCareers(LoadedPack mod) => mod.Files.Names.Any(n => n.IndexOf('/') is > 0 and var slash && n[..slash] is not PackFiles.Assets and var category && !_rules.IsDecor(category));

    /// <summary>The mods in use, as a save writes them down.</summary>
    public UsedMod[] UsedMods => Packs.Skip(1).Select(p => new UsedMod(p.Manifest.Id, p.Manifest.Name, p.Manifest.Version, p.Fingerprint) { OnlySeen = !ChangesCareers(p) }).ToArray();

    /// <summary>Where mods in use want different things of the same things.</summary>
    public IReadOnlyList<ModConflict> Conflicts => _conflicts ??= ModConflict.Between(Packs, _changes, (category, id) => Find(category, id)?.Json);
    private IReadOnlyList<ModConflict>? _conflicts;
}
