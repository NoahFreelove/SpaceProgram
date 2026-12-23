using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Game.Core.Content;
using Game.Scripting;

namespace Game.Core.Scripts;

/// <summary>What a script may do besides reading the instruments. A mod says which of these its scripts need, the player reads it before
/// switching the mod on, and a call to anything else is refused.</summary>
public enum ScriptRight
{
    /// <summary>The controls of the craft, as the pilot has them.</summary>
    Fly,
    /// <summary>Lines on the radio.</summary>
    Speak,
    /// <summary>Notes in the career that missions, conversations and events of the mod's data can wait for.</summary>
    Career,
    /// <summary>Setting off what the data has planned for the worlds.</summary>
    Events
}

/// <summary>Who starts a script.</summary>
public enum ScriptStart
{
    /// <summary>The player, on the computer of a craft.</summary>
    ByHand,
    /// <summary>The game, in every flight. A mod has one of these at most.</summary>
    EachFlight
}

/// <summary>An entry of <c>scripts/</c> in a pack; the program itself lies beside it.</summary>
/// <param name="File">Inside <c>scripts/</c>; the id with .lua when left out.</param>
/// <param name="May">What it does besides reading the instruments.</param>
public sealed record ScriptDefinition(string Id, string Name, string Description = "", string? File = null, ScriptStart Starts = ScriptStart.ByHand, ScriptRight[]? May = null)
{
    internal string Source => File ?? Id + ScriptLibrary.Extension;
}

/// <summary>A script that can be started.</summary>
/// <param name="Pack">The mod it came with, "core" for the game's own, or null for the player's own.</param>
/// <param name="File">What messages call it.</param>
/// <param name="Read">Gives the text of this file, and of others that belong to it, or null.</param>
public sealed record ScriptProgram(string Id, string Name, string Description, string? Pack, string File, IReadOnlyCollection<ScriptRight> May, Func<string, string?> Read)
{
    public bool IsOwn => Pack is null;
    /// <summary>The player's own programs fly and talk. What concerns the story belongs in a mod, where it can be read before it happens.</summary>
    public static readonly ScriptRight[] OwnRights = [ScriptRight.Fly, ScriptRight.Speak];
    /// <summary>A program of the player's own. The first comment in it says what it does.</summary>
    /// <param name="file">Its name in the folder, with .lua.</param>
    public static ScriptProgram Own(string file, Func<string, string?> read)
    {
        string name = Path.GetFileNameWithoutExtension(file); string about = "", all;
        // A file that cannot be used is on the list all the same, with the reason. Pressing Start says it too.
        try { all = read(file) ?? ""; } catch (InvalidDataException ex) { all = "--" + ex.Message; }
        foreach (string line in all.Split('\n').Take(12)) if (line.TrimStart() is ['-', '-', .. var said] && said.Trim(' ', '-', '[', ']', '\r', '=') is { Length: > 0 } text) { about = text; break; }
        return new(file, FoundMods.Printable(name, 100) is { Length: > 0 } called ? called : "?", FoundMods.Printable(about, 200), null, file, OwnRights, read);
    }
}

/// <summary>What the scripts of one mod are and may do, read from its own files before any of them has run. Whatever is not in here is refused, whoever else has a say in the entry.</summary>
/// <param name="EachFlight">One runs by itself in every flight.</param>
/// <param name="ByHand">Programs that the player can start.</param>
public sealed record ModScripts(bool EachFlight, int ByHand, IReadOnlySet<ScriptRight> May)
{
    /// <summary>Entries that run by themselves in every flight because the mod they are from says so. Nobody else can have that done.</summary>
    internal IReadOnlySet<string> Always { get; private init; } = new HashSet<string>();
    /// <summary>It has entries for programs that it does not bring along itself.</summary>
    private bool ChangesOthers { get; init; }
    private bool HasPrograms { get; init; }

    private sealed class Entry { internal string? File; internal bool Always; internal readonly HashSet<ScriptRight> May = []; }

    internal static ModScripts? In(PackFiles files)
    {
        var entries = new SortedDictionary<string, Entry>(StringComparer.Ordinal); bool any = false, programs = false;
        foreach (string name in files.Names.Where(n => n.StartsWith(ScriptLibrary.Folder + "/", StringComparison.Ordinal)))
        {
            any = true; if (PackFiles.IsScript(name)) { programs = true; continue; }
            try
            {
                var root = JsonNode.Parse(files.ReadText(name), null, GameJson.Document);
                foreach (var entry in (root as JsonArray)?.OfType<JsonObject>() ?? (root is JsonObject one ? [one] : []))
                {
                    // As the game itself reads it later, which does not mind capitals. What it cannot read it refuses then, and says so.
                    IEnumerable<JsonNode> Of(string key) => entry.Where(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase)).Select(e => e.Value).OfType<JsonNode>();
                    if ((entry["id"] as JsonValue)?.TryGetValue(out string? id) != true || id is null) continue;
                    if (!entries.TryGetValue(id, out var known)) entries[id] = known = new();
                    foreach (var file in Of("file")) known.File = file.ToString();
                    foreach (var starts in Of("starts")) known.Always = Read<ScriptStart>(starts) == ScriptStart.EachFlight;
                    foreach (var right in Of("may").OfType<JsonArray>().SelectMany(m => m)) if (Read<ScriptRight>(right) is { } may) known.May.Add(may);
                }
            }
            // What is wrong with it is said when it is used.
            catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or ArgumentException || PackFiles.IsFileError(ex)) { }
        }
        if (!any) return null; var own = entries.Where(e => files.Find($"{ScriptLibrary.Folder}/{e.Value.File ?? e.Key + ScriptLibrary.Extension}") is not null).ToArray(); var always = own.Where(e => e.Value.Always).Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        return new(always.Count > 0, own.Length - always.Count, new SortedSet<ScriptRight>(own.SelectMany(e => e.Value.May))) { Always = always, ChangesOthers = own.Length < entries.Count, HasPrograms = programs };
    }
    private static T? Read<T>(JsonNode? value) where T : struct, Enum { try { return value?.Deserialize<T>(GameJson.Options) is { } read && Enum.IsDefined(read) ? read : null; } catch (JsonException) { return null; } }

    /// <summary>For somebody who is about to decide about the mod.</summary>
    public string InWords()
    {
        if (!HasPrograms) return "Changes to scripts that came with the game or with another mod. It has none of its own.";
        string what = (EachFlight, ByHand) switch { (true, 0) => "One that runs by itself in every flight", (true, 1) => "One that runs by itself in every flight, and a program for your craft", (true, _) => $"One that runs by itself in every flight, and {ByHand} programs for your craft", (_, 1) => "A program that you can start on your craft", (_, 0) => "Something that other scripts use", _ => $"{ByHand} programs that you can start on your craft" };
        var may = May.Select(r => r switch { ScriptRight.Fly => "fly your craft", ScriptRight.Speak => "speak on the radio", ScriptRight.Career => "change your career", _ => "set off events in the world, such as an asteroid strike" }).ToArray();
        string can = may.Length switch { 0 => "They read the instruments and do nothing else.", 1 => $"They can {may[0]}, and nothing else.", _ => $"They can {string.Join(", ", may[..^1])} and {may[^1]}, and nothing else." };
        return $"{what}. {(EachFlight && ByHand == 0 || ByHand == 1 && !EachFlight ? "It" + can[4..].Replace(" read ", " reads ", StringComparison.Ordinal).Replace(" do ", " does ", StringComparison.Ordinal) : can)}{(May.Contains(ScriptRight.Fly) ? " A hand on the stick always wins." : "")}{(ChangesOthers ? " There are changes to scripts of others too." : "")}";
    }
}

/// <summary>The scripts that packs bring along.</summary>
public static class ScriptLibrary
{
    public const string Folder = "scripts", Extension = ".lua";

    /// <summary>What the player can start by hand, the game's own first.</summary>
    public static IReadOnlyList<ScriptProgram> Programs(ContentDatabase content) => Of(content, ScriptStart.ByHand);
    /// <summary>What runs by itself in every flight.</summary>
    internal static IReadOnlyList<ScriptProgram> Always(ContentDatabase content) => Of(content, ScriptStart.EachFlight);
    private static ScriptProgram[] Of(ContentDatabase content, ScriptStart starts) => content.Entries(Folder).Select(e => (Script: content.Get<ScriptDefinition>(Folder, e.Id), Program: Program(content, e, content.Get<ScriptDefinition>(Folder, e.Id))))
        .Where(s => (s.Script.Starts == ScriptStart.EachFlight && IsMeantForEachFlight(content, s.Program) ? ScriptStart.EachFlight : ScriptStart.ByHand) == starts).Select(s => s.Program).OrderBy(p => p.Pack != ContentDatabase.CorePackId).ThenBy(p => p.Pack, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();

    internal static ScriptProgram? Find(ContentDatabase content, string pack, string id) =>
        content.Find(Folder, id) is { } entry && Program(content, entry, content.Get<ScriptDefinition>(Folder, id)) is var found && found.Pack == pack ? found : null;

    /// <summary>The mod that has the file is the one whose script it is, whoever else has changed the entry.</summary>
    private static ScriptProgram Program(ContentDatabase content, ContentEntry entry, ScriptDefinition script)
    {
        var from = entry; while (from.Before is { } before && content.TextOf(from.PackId, Place(script.Source)) is null) from = before; string pack = from.PackId;
        // Another mod may change the words of an entry. It cannot give a script more than its own mod asked for, where the player has read it.
        ScriptRight[] May(ModScripts? declared) => (script.May ?? []).Where(r => declared?.May.Contains(r) == true).Distinct().ToArray();
        return new(script.Id, FoundMods.Printable(script.Name, 60), FoundMods.Printable(script.Description, 2000), pack, script.Source, May(content.ScriptsOf(pack)), file => content.TextOf(pack, Place(file)));
    }
    private static string Place(string file) => $"{Folder}/{file}";
    /// <summary>Whether its own mod says so. That is what the player has read; nobody else can have a program fly by itself.</summary>
    internal static bool IsMeantForEachFlight(ContentDatabase content, ScriptProgram program) => program.Pack is not null && content.ScriptsOf(program.Pack)?.Always.Contains(program.Id) == true;

    /// <summary>Whether a text that came with a save is known here: the game or a mod in use has it, or the player.</summary>
    internal static bool IsKnown(ContentDatabase content, string file, string text) => content.Programs.Knows(file, text) || content.Packs.Any(p => content.TextsOf(p.Manifest.Id, Folder + "/", Extension).Contains(text));

    /// <summary>Flags that scripts may write down, for the check of missions and conversations that wait for them. One whose name is put together
    /// while the script runs cannot be known, so that everything under the name of its mod counts.</summary>
    internal static (HashSet<string> Names, HashSet<string> Beginnings) Notes(ContentDatabase content)
    {
        HashSet<string> names = new(StringComparer.Ordinal), beginnings = new(StringComparer.Ordinal);
        foreach (var program in Programs(content).Concat(Always(content)).Where(p => p.May.Contains(ScriptRight.Career)))
            foreach (string text in content.TextsOf(program.Pack!, Folder + "/", Extension)) foreach (Match note in Regex.Matches(text, @"\bcareer\s*\.\s*note\s*\(\s*(?:([""'])(?<name>[\w.-]+)\1\s*,)?", RegexOptions.CultureInvariant))
                if (note.Groups["name"] is { Success: true } name) names.Add($"{program.Pack}.{name.Value}"); else beginnings.Add($"{program.Pack}.");
        return (names, beginnings);
    }

    // ---- what a script has to be to be let in

    /// <summary>The first word of notes that the universe writes itself: <c>lost.Luna</c>.</summary>
    private static readonly string[] GamesOwn = ["lost", "found", "seen"];

    internal static void Check(ScriptDefinition script)
    {
        ContentRules.Require(FoundMods.Printable(script.Name, 60).Length > 0, "A script needs a name."); ContentRules.Require(script.Name.Length <= 60, "\"name\" is longer than 60 characters.");
        ContentRules.Require(script.Source.EndsWith(Extension, StringComparison.Ordinal), $"\"file\" has to end in {Extension}.");
    }
    internal static void Fit(ContentDatabase content, ScriptDefinition script)
    {
        var program = Program(content, content.Find(Folder, script.Id)!, script);
        string text = program.Read(program.File) ?? throw new InvalidDataException($"There is no {Place(script.Source)} in this mod.");
        try { new ScriptMachine(GameInterface.Host, FlightComputer.Limits).Load(program.File, text); } catch (ScriptException ex) { throw new InvalidDataException(ex.Message); }
        ContentRules.Require(!program.May.Contains(ScriptRight.Career) || !GamesOwn.Contains(program.Pack!.Split('.')[0]), $"The game's own notes begin with \"{program.Pack!.Split('.')[0]}\". A mod that writes some needs another id.");
        ContentRules.Require(script.Starts != ScriptStart.EachFlight || IsMeantForEachFlight(content, program), "Only the mod that a script comes from can have it run in every flight.");
        if (script.Starts == ScriptStart.EachFlight && Always(content).FirstOrDefault(p => p.Pack == program.Pack && p.Id != script.Id) is { } other)
            throw new InvalidDataException($"\"{other.Id}\" already runs in every flight, and a mod has one such script at most. It can bring in other files with require.");
    }
}
