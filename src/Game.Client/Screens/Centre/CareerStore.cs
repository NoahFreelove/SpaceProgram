using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Craft;

namespace Game.Client.Screens.Centre;

/// <summary>Movement on the account, with the balance after it.</summary>
internal sealed record LedgerLine(double TimeSeconds, string Text, double Amount, double Balance);

/// <summary>A line somebody said, kept so that it can be read again.</summary>
internal sealed record SpokenRecord(double TimeSeconds, string Speaker, string Text);

/// <summary>What the client remembers about a career beyond the rules: money over time, who said what and what has been looked at.</summary>
internal sealed record CareerJournal
{
    private const int MaxLines = 400, MaxLedger = 2000;
    public List<LedgerLine> Ledger { get; init; } = [];
    public List<SpokenRecord> Spoken { get; init; } = [];
    public SortedSet<string> Seen { get; init; } = new(StringComparer.Ordinal);
    /// <summary>The craft launched last; it stands on the pad outside the window and is offered again.</summary>
    public CraftDesign? LastCraft { get; set; }
    /// <summary>Crew of that launch.</summary>
    public string[] LastCrew { get; set; } = [];

    internal void Enter(LedgerLine line) { Ledger.Add(line); if (Ledger.Count > MaxLedger) Ledger.RemoveRange(0, Ledger.Count - MaxLedger); }
    internal void Say(SpokenRecord line) { Spoken.Add(line); if (Spoken.Count > MaxLines) Spoken.RemoveRange(0, Spoken.Count - MaxLines); }
}

/// <summary>One career in the list. A career that cannot be read is listed with its <paramref name="Problem"/>.</summary>
/// <param name="Folder">Folder name, unique among careers.</param>
/// <param name="HasBackup">The save before the last one is there and can be opened instead.</param>
internal sealed record CareerEntry(string Folder, string Title, DateTime Written, string Date, double Funds, int Act, string Situation,
    string? Problem = null, bool HasBackup = false);

/// <summary>Careers on disk, one folder each: the current state, the one before it, a quicksave and the moment before the last launch.</summary>
/// <remarks>Every file is an envelope with the text a menu shows around the campaign's own save, so listing never builds a campaign.</remarks>
internal sealed class CareerStore(string directory)
{
    internal const string Current = "career", Backup = "career-before", Quick = "quicksave", Launch = "before-launch";
    private const int Format = 1;
    private sealed record Envelope(int Format, string Title, DateTime SavedUtc, string Date, double Funds, int Act, string Situation,
        CareerJournal Journal, string Campaign);

    internal IReadOnlyList<CareerEntry> List() => !Directory.Exists(directory) ? [] :
        Directory.EnumerateDirectories(directory).Where(d => Files.Any(f => File.Exists(Path.Combine(d, f + ".json"))))
        .Select(d => Describe(Path.GetFileName(d))).OrderByDescending(e => e.Written).ToArray();
    private static readonly string[] Files = [Current, Backup];
    /// <summary>Career played most recently that can be opened.</summary>
    internal CareerEntry? Latest => List().FirstOrDefault(e => e.Problem is null);
    internal CareerEntry? Find(string folder) => Directory.Exists(Path.Combine(directory, folder)) ? Describe(folder) : null;
    internal bool Has(string folder, string file) => File.Exists(PathOf(folder, file));
    internal void Delete(CareerEntry entry)
    {
        string path = Path.Combine(directory, entry.Folder); if (Directory.Exists(path)) Directory.Delete(path, true);
    }
    internal void Remove(string folder, string file) { if (Has(folder, file)) File.Delete(PathOf(folder, file)); }

    internal void Write(Career career, string file = Current)
    {
        var state = career.Campaign.State; string path = PathOf(career.Folder, file);
        string text = JsonSerializer.Serialize(new Envelope(Format, career.Title, DateTime.UtcNow, career.Calendar.Date(state.TimeSeconds),
            state.Funds, state.Act, career.Situation, career.Journal, career.Campaign.Save()), GameJson.Options);
        // The previous state stays readable whatever happens to the new one.
        if (file == Current && File.Exists(path)) File.Copy(path, PathOf(career.Folder, Backup), true);
        UserPaths.WriteAtomically(path, text);
    }

    /// <exception cref="InvalidDataException">The file is not a career this game can read; the message is meant for the player.</exception>
    internal Career Read(ContentDatabase content, string folder, string file = Current)
    {
        string path = PathOf(folder, file); if (!File.Exists(path)) throw new InvalidDataException("There is no such save.");
        Envelope envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(path), GameJson.Options)
                ?? throw new InvalidDataException("This file is empty.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { throw new InvalidDataException("This file is damaged.", ex); }
        if (envelope.Format != Format) throw new InvalidDataException("This career was made by a newer version of the game.");
        if (envelope.Campaign is null) throw new InvalidDataException("This file is damaged.");
        try
        {
            var campaign = Campaign.Load(content, envelope.Campaign, out var flight);
            return new(this, folder, envelope.Title, campaign, envelope.Journal ?? new()) { Flight = flight };
        }
        catch (JsonException ex) { throw new InvalidDataException("This file is damaged.", ex); }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("This career could not be opened. It may need a mod that is not installed.", ex);
        }
    }

    private CareerEntry Describe(string folder)
    {
        string path = PathOf(folder, Current); bool backup = Has(folder, Backup);
        DateTime written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.UnixEpoch;
        CareerEntry Broken(string why) => new(folder, folder, written, "", 0, 0, "", why, backup);
        if (!File.Exists(path)) return Broken("The save is missing");
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject json || json["campaign"] is null || (string?)json["title"] is not { } title)
                return Broken("Not a career save");
            if ((int?)json["format"] != Format) return Broken("Made by a newer version of the game") with { Title = title };
            return new(folder, title, (DateTime?)json["savedUtc"] ?? written, (string?)json["date"] ?? "", (double?)json["funds"] ?? 0,
                (int?)json["act"] ?? 1, (string?)json["situation"] ?? "", null, backup);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            return Broken("This save is damaged");
        }
    }

    internal string FileOf(string folder) => PathOf(folder, Current);
    private string PathOf(string folder, string file) => Path.Combine(directory, folder, file + ".json");

    /// <summary>A folder name for a new career that nobody is using.</summary>
    internal string Unused(string title)
    {
        var slug = new StringBuilder();
        foreach (char c in title.ToLowerInvariant()) if (char.IsAsciiLetterOrDigit(c)) slug.Append(c);
        else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        string stem = slug.ToString().Trim('-') is { Length: > 0 } text ? text[..Math.Min(text.Length, 40)].Trim('-') : "career", folder = stem;
        for (int i = 2; Directory.Exists(Path.Combine(directory, folder)); i++) folder = $"{stem}-{i}";
        return folder;
    }
}
