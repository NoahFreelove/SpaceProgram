using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Game.Core.Content;

namespace Game.Client;

/// <summary>Where a mod stands with the player.</summary>
/// <remarks>New: nobody has decided about it yet. Changed: it was switched on, and is not the same any more. Neither is used.</remarks>
internal enum ModState { On, Off, New, Changed }

/// <summary>What the player has decided about one mod.</summary>
internal sealed class ModChoice
{
    /// <summary>Null as long as there is no decision.</summary>
    public bool? On { get; set; }
    /// <summary>What it was when it was switched on.</summary>
    public string? Fingerprint { get; set; }
    /// <summary>The folder in which the player is writing it. It may change there as it likes, but only there.</summary>
    public string? WorkingIn { get; set; }
    /// <summary>What the player has been told already: that it is new, or the fingerprint it had changed to.</summary>
    public string? Told { get; set; }
}

/// <summary>Keeps what the player decides about mods. Nothing that was put into the mods folder is used before somebody said so, and nothing that
/// has become something else since then.</summary>
/// <remarks>Mods from a folder named on the command line were asked for by that, and are only ever switched off by hand.</remarks>
internal sealed class ModCare
{
    private const string New = "new"; private readonly string? _file, _home; private readonly IReadOnlyCollection<string>? _roots;
    private readonly Dictionary<string, ModChoice> _choices = new(StringComparer.Ordinal); private bool _dirty;

    /// <summary>For runs and tools that use whatever they are given.</summary>
    internal ModCare(FoundMods found) { Found = found; }

    /// <param name="found">What was found when the game started, or null when it did not dare to look.</param>
    /// <param name="roots">All folders with mods. The first of them is the player's own.</param>
    /// <param name="file">Where the decisions are kept.</param>
    /// <param name="earlier">Set at the first start of a version that asks, when an earlier one has been played: the mods it did not use. The others stay on.</param>
    internal ModCare(FoundMods? found, IReadOnlyList<string> roots, string file, IReadOnlyCollection<string>? earlier = null)
    {
        Found = found ?? FoundMods.None; _roots = roots; _home = Path.GetFullPath(roots[0]); _file = file; bool first = !File.Exists(file); if (!first) Read(file);
        if (found is null) return;
        if (first && earlier is not null)
        {
            foreach (string id in earlier) _choices[id] = new() { On = false };
            foreach (var mod in found.Packs.Where(p => !IsAsked(p))) if (!earlier.Contains(mod.Manifest.Id)) _choices[mod.Manifest.Id] = new() { On = true };
        }
        _dirty = first; var on = found.Packs.Where(p => !IsAsked(p) && _choices.GetValueOrDefault(p.Manifest.Id)?.On == true).ToArray();
        Compare(on);
        foreach (var mod in on) if (_choices[mod.Manifest.Id] is { Fingerprint: null or "" } choice) { choice.Fingerprint = mod.Fingerprint; _dirty = true; }
        News = found.Packs.Where(p => State(p) switch { ModState.New => Choice(p).Told != New, ModState.Changed => Choice(p).Told != p.Fingerprint, _ => false }).ToArray(); Save();
    }

    /// <summary>What was there when the game started.</summary>
    internal FoundMods Found { get; }
    /// <summary>Mods of this start that the player has not heard about yet.</summary>
    internal IReadOnlyList<LoadedPack> News { get; private set; } = [];
    internal void Heard(bool all = false)
    {
        foreach (var mod in News) if (State(mod) is ModState.New or ModState.Changed) { var choice = Keep(mod); choice.Told = State(mod) == ModState.New ? New : mod.Fingerprint; _dirty = true; }
        if (all) News = []; Save();
    }

    /// <summary>What is there now. Something may have been put into the folder while the game was running.</summary>
    internal FoundMods Look()
    {
        if (_roots is null) return Found;
        var now = FoundMods.In(_roots); Compare(now.Packs.Where(p => !IsAsked(p) && _choices.GetValueOrDefault(p.Manifest.Id)?.On == true)); return now;
    }
    /// <summary>Reads every file of every mod in use. The rest is only looked at when it is switched on.</summary>
    private static void Compare(IEnumerable<LoadedPack> mods) => Parallel.ForEach(mods, new ParallelOptions { MaxDegreeOfParallelism = 4 }, m => _ = m.Fingerprint);

    internal ModState State(LoadedPack mod)
    {
        var choice = _choices.GetValueOrDefault(mod.Manifest.Id);
        if (IsAsked(mod)) return choice?.On == false ? ModState.Off : ModState.On;
        return choice?.On switch
        {
            null => ModState.New, false => ModState.Off, _ when IsWorkedOn(mod) || string.IsNullOrEmpty(choice.Fingerprint) || choice.Fingerprint == mod.Fingerprint => ModState.On, _ => ModState.Changed,
        };
    }
    /// <summary>The ids of mods that are there and must not be used.</summary>
    internal string[] Idle => Found.Packs.Where(p => State(p) != ModState.On).Select(p => p.Manifest.Id).ToArray();

    /// <summary>Switches a mod on as it is at this moment, or off.</summary>
    internal void Use(LoadedPack mod, bool on) { var choice = Keep(mod); choice.On = on; choice.Fingerprint = on ? mod.Fingerprint : null; choice.Told = null; _dirty = true; }

    /// <summary>Whether the player is writing this mod, and does not want to be asked each time a file in it is different.</summary>
    internal bool IsWorkedOn(LoadedPack mod) => _choices.GetValueOrDefault(mod.Manifest.Id)?.WorkingIn == mod.Directory;
    internal void WorkOn(LoadedPack mod, bool on) { Use(mod, true); Keep(mod).WorkingIn = on ? mod.Directory : null; }
    /// <summary>Whether that is a question at all: it needs a folder in which the game watches for changes.</summary>
    internal bool CanBeWorkedOn(LoadedPack mod) => !mod.IsArchive && !IsAsked(mod);

    /// <summary>Mods that have been looked at and left alone are not new any more.</summary>
    internal void LeftAlone(IEnumerable<LoadedPack> mods) { foreach (var mod in mods.Where(m => State(m) == ModState.New)) Use(mod, false); }

    private bool IsAsked(LoadedPack mod) => _home is null || Path.GetDirectoryName(Path.GetFullPath(mod.Directory)) != _home;
    private ModChoice Choice(LoadedPack mod) => _choices.GetValueOrDefault(mod.Manifest.Id) ?? new();
    private ModChoice Keep(LoadedPack mod) => _choices.TryGetValue(mod.Manifest.Id, out var choice) ? choice : _choices[mod.Manifest.Id] = new();

    // ---- the file -------------------------------------------------------

    private void Read(string file)
    {
        try
        {
            foreach (var (id, choice) in JsonSerializer.Deserialize<Dictionary<string, ModChoice?>>(File.ReadAllText(file), GameSettings.Lenient) ?? []) if (choice is not null) _choices[id] = choice;
        }
        // Then nothing has been decided, and everything is new again.
        catch (JsonException ex) { Console.Error.WriteLine($"Choices about mods ignored: {ex.Message}"); _choices.Clear(); SafeFile.SetAside(file, "unreadable"); _dirty = true; }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"Choices about mods ignored: {ex.Message}"); }
    }
    /// <summary>Whether everything that was decided is in the file.</summary>
    internal bool IsKept => !_dirty || _file is null;
    internal void Save()
    {
        if (!_dirty || _file is null) return;
        try { SafeFile.Write(_file, JsonSerializer.Serialize(new SortedDictionary<string, ModChoice>(_choices, StringComparer.Ordinal), GameJson.Indented)); _dirty = false; }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"Choices about mods not kept, because {SafeFile.Say(ex)}: {ex.Message}"); }
    }

    /// <summary>Whether this game has been started here before. Ask before anything else writes into the folder.</summary>
    internal static bool PlayedBefore(string data, string settings)
    {
        try { return File.Exists(settings) || Directory.EnumerateFileSystemEntries(data).Any(e => Path.GetFileName(e) != "mods"); }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { return false; }
    }
}
