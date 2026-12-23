using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        string name = Path.GetFileNameWithoutExtension(file); string about = "";
        foreach (string line in (read(file) ?? "").Split('\n').Take(12)) if (line.TrimStart() is ['-', '-', .. var said] && said.Trim(' ', '-', '[', ']', '\r', '=') is { Length: > 0 } text) { about = text; break; }
        return new(file, name, about.Length > 200 ? about[..200] : about, null, file, OwnRights, read);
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
    private static ScriptProgram[] Of(ContentDatabase content, ScriptStart starts) => content.Entries(Folder).Select(e => (Entry: e, Script: content.Get<ScriptDefinition>(Folder, e.Id))).Where(s => s.Script.Starts == starts)
        .Select(s => Program(content, s.Entry, s.Script)).OrderBy(p => p.Pack != ContentDatabase.CorePackId).ThenBy(p => p.Pack, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();

    internal static ScriptProgram? Find(ContentDatabase content, string pack, string id) =>
        content.Find(Folder, id) is { } entry && Program(content, entry, content.Get<ScriptDefinition>(Folder, id)) is var found && found.Pack == pack ? found : null;

    /// <summary>The mod that has the file is the one whose script it is, whoever else has changed the entry.</summary>
    private static ScriptProgram Program(ContentDatabase content, ContentEntry entry, ScriptDefinition script)
    {
        var from = entry; while (from.Before is { } before && content.TextOf(from.PackId, Place(script.Source)) is null) from = before; string pack = from.PackId;
        return new(script.Id, script.Name, script.Description, pack, script.Source, script.May ?? [], file => content.TextOf(pack, Place(file)));
    }
    private static string Place(string file) => $"{Folder}/{file}";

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

    internal static void Check(ScriptDefinition script)
    {
        ContentRules.Require(script.Name.Trim().Length > 0, "A script needs a name."); ContentRules.Require(script.Name.Length <= 60, "\"name\" is longer than 60 characters.");
        ContentRules.Require(script.Source.EndsWith(Extension, StringComparison.Ordinal), $"\"file\" has to end in {Extension}.");
    }
    internal static void Fit(ContentDatabase content, ScriptDefinition script)
    {
        var program = Program(content, content.Find(Folder, script.Id)!, script);
        string text = program.Read(program.File) ?? throw new InvalidDataException($"There is no {Place(script.Source)} in this mod.");
        try { new ScriptMachine(GameInterface.Host, FlightComputer.Limits).Load(program.File, text); } catch (ScriptException ex) { throw new InvalidDataException(ex.Message); }
        if (script.Starts == ScriptStart.EachFlight && Always(content).FirstOrDefault(p => p.Pack == program.Pack && p.Id != script.Id) is { } other)
            throw new InvalidDataException($"\"{other.Id}\" already runs in every flight, and a mod has one such script at most. It can bring in other files with require.");
    }
}
