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
public sealed record LoadedPack(PackManifest Manifest, string Directory);

/// <summary>One merged content object and where its latest definition came from.</summary>
public sealed record ContentEntry(string Category, string Id, string PackId, string SourcePath, JsonObject Json);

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
/// <para>Errors in the core pack throw. Errors in any other pack are recorded in
/// <see cref="Issues"/> and only that file is skipped.</para>
/// </remarks>
public sealed class ContentDatabase
{
    public const string CorePackId = "core";
    private readonly Dictionary<string, SortedDictionary<string, ContentEntry>> _entries = new(StringComparer.Ordinal);
    private readonly List<ContentIssue> _issues = [];
    private readonly ConcurrentDictionary<(Type, string, string), object> _typed = new(); // read by parallel flights (tests, tools)

    public IReadOnlyList<LoadedPack> Packs { get; private set; } = [];
    public IReadOnlyList<ContentIssue> Issues => _issues;

    private ContentDatabase() { }

    /// <summary>Loads the shipped content plus every pack under the given mod roots.</summary>
    public static ContentDatabase LoadDefault(params string[] modRoots) =>
        Load(new[] { FindShippedContent() }.Concat(modRoots));

    /// <summary>The <c>content</c> directory: beside the binary in a published build,
    /// or the repository's own copy during development.</summary>
    public static string FindShippedContent()
    {
        for (var p = new DirectoryInfo(AppContext.BaseDirectory); p is not null; p = p.Parent)
        {
            string candidate = Path.Combine(p.FullName, "content");
            if (File.Exists(Path.Combine(candidate, CorePackId, "pack.json"))) return candidate;
        }
        throw new DirectoryNotFoundException("Could not find content/core/pack.json next to the game.");
    }

    /// <param name="roots">Directories whose immediate children are packs. Missing roots are ignored.</param>
    public static ContentDatabase Load(IEnumerable<string> roots)
    {
        var database = new ContentDatabase();
        var found = new Dictionary<string, LoadedPack>(StringComparer.Ordinal);
        foreach (string root in roots.Where(Directory.Exists))
            foreach (string directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
            {
                string manifestPath = Path.Combine(directory, "pack.json");
                if (!File.Exists(manifestPath)) continue;
                string fallbackId = Path.GetFileName(directory);
                try
                {
                    var manifest = JsonSerializer.Deserialize<PackManifest>(File.ReadAllText(manifestPath), GameJson.Options);
                    if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id) || manifest.Format != 1)
                        throw new InvalidDataException("Expected a pack id and format 1.");
                    if (!found.TryAdd(manifest.Id, new(manifest, directory)))
                        throw new InvalidDataException($"Another pack already uses the id '{manifest.Id}'.");
                }
                catch (Exception ex) when (IsContentError(ex)) { database.Report(fallbackId, manifestPath, ex); }
            }
        database.Packs = database.Order(found);
        foreach (var pack in database.Packs) database.LoadPack(pack);
        return database;
    }

    private static bool IsContentError(Exception ex) =>
        ex is JsonException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException;

    private void Report(string pack, string path, Exception ex)
    {
        if (pack == CorePackId) throw new InvalidDataException($"{path}: {ex.Message}", ex);
        _issues.Add(new(pack, path, ex.Message));
    }

    /// <summary>Records a problem discovered by a later, typed stage (for example a mod
    /// part whose numbers are out of range).</summary>
    public void ReportIssue(ContentEntry entry, string message)
    {
        if (entry.PackId == CorePackId) throw new InvalidDataException($"{entry.SourcePath} ({entry.Id}): {message}");
        _issues.Add(new(entry.PackId, entry.SourcePath, $"{entry.Id}: {message}"));
    }

    /// <summary>Core first, then dependency order, ties broken by id so load order never
    /// depends on the file system.</summary>
    private List<LoadedPack> Order(Dictionary<string, LoadedPack> found)
    {
        var ordered = new List<LoadedPack>(); var state = new Dictionary<string, int>(StringComparer.Ordinal);
        bool Visit(string id)
        {
            if (state.TryGetValue(id, out int s)) return s == 2;
            state[id] = 1;
            var pack = found[id];
            foreach (string dependency in pack.Manifest.Dependencies ?? [])
                if (!found.ContainsKey(dependency) || !Visit(dependency))
                {
                    state[id] = 3;
                    _issues.Add(new(id, pack.Directory, $"Disabled: dependency '{dependency}' is missing, broken or circular."));
                    return false;
                }
            foreach (string after in (pack.Manifest.LoadAfter ?? []).Where(found.ContainsKey)) if (!state.ContainsKey(after)) Visit(after);
            state[id] = 2; ordered.Add(pack); return true;
        }
        if (found.ContainsKey(CorePackId)) Visit(CorePackId);
        foreach (string id in found.Keys.Order(StringComparer.Ordinal)) Visit(id);
        return ordered;
    }

    private void LoadPack(LoadedPack pack)
    {
        foreach (string directory in Directory.EnumerateDirectories(pack.Directory).Order(StringComparer.Ordinal))
        {
            string category = Path.GetFileName(directory);
            if (category == "assets") continue;
            foreach (string path in Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                try
                {
                    var node = JsonNode.Parse(File.ReadAllText(path), null, GameJson.Document);
                    var objects = node is JsonArray array ? array.Select(n => n as JsonObject) : [node as JsonObject];
                    foreach (var item in objects.ToArray())
                    {
                        if (item?["id"]?.GetValue<string>() is not { Length: > 0 } id)
                            throw new InvalidDataException("Every content object needs a non-empty \"id\".");
                        Merge(category, id, pack.Manifest.Id, path, (JsonObject)item.DeepClone());
                    }
                }
                catch (Exception ex) when (IsContentError(ex)) { Report(pack.Manifest.Id, path, ex); }
        }
    }

    private void Merge(string category, string id, string pack, string path, JsonObject json)
    {
        if (!_entries.TryGetValue(category, out var entries)) _entries[category] = entries = new(StringComparer.Ordinal);
        bool Flag(string name)
        {
            bool set = json[name]?.GetValue<bool>() ?? false; json.Remove(name); return set;
        }
        bool patch = Flag("$patch"), remove = Flag("$remove");
        if ((patch || remove) && !entries.ContainsKey(id)) throw new InvalidDataException($"Nothing to {(patch ? "patch" : "remove")}: {category}/{id}.");
        if (remove) { entries.Remove(id); return; }
        if (patch) json = (JsonObject)MergePatch(entries[id].Json.DeepClone(), json)!;
        entries[id] = new(category, id, pack, path, json);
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
        catch (JsonException ex) { throw new InvalidDataException($"{entry.SourcePath} ({id}): {ex.Message}", ex); }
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
            catch (InvalidDataException ex) when (entry.PackId != CorePackId)
            { if (!_issues.Any(i => i.Path == entry.SourcePath && i.Message.Contains(entry.Id, StringComparison.Ordinal))) ReportIssue(entry, ex.Message); }
        return result;
    }

    /// <summary>Finds <c>assets/&lt;relative&gt;</c> in the last pack that has it, so mods can
    /// replace individual sounds and textures. Null when absent.</summary>
    public string? ResolveAsset(string relative)
    {
        foreach (var pack in Packs.Reverse())
        {
            string root = Path.GetFullPath(Path.Combine(pack.Directory, "assets")) + Path.DirectorySeparatorChar;
            string path = Path.GetFullPath(Path.Combine(root, relative));
            if (path.StartsWith(root, StringComparison.Ordinal) && File.Exists(path)) return path;
        }
        return null;
    }
}
