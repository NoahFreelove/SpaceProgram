using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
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

/// <summary>One career in the list, or one earlier state of it. One that cannot be read is listed with its <paramref name="Problem"/>.</summary>
/// <param name="Folder">Folder name, unique among careers.</param>
/// <param name="Earlier">For a career with a problem: the newest state before it that can be opened instead.</param>
internal sealed record CareerEntry(string Folder, string Title, DateTime Written, string Date, double Funds, int Act, string Situation,
    string? Problem = null, CareerEntry? Earlier = null)
{
    /// <summary>Which of the career's files this is.</summary>
    internal string File { get; init; } = CareerStore.Current;
    internal bool HasBackup => Earlier is not null;
    /// <summary>The mods it was saved with, or null when it does not say; and those that were there before that.</summary>
    internal IReadOnlyList<UsedMod>? Mods { get; init; }
    internal IReadOnlyList<UsedMod>? Past { get; init; }
    /// <summary>Tells states apart, also when a file has been written again since.</summary>
    internal string Key => $"{Folder}/{Written.Ticks}";
}

/// <summary>Careers on disk, one folder each: the current state, the one before it, a quicksave, the moment before the last launch and
/// copies from longer ago.</summary>
/// <remarks>Every file is an envelope with the text a menu shows around the campaign's own save, so listing never builds a campaign.
/// A file that cannot be read is never written over: <see cref="Write"/> moves it aside first.</remarks>
internal sealed class CareerStore(string directory)
{
    internal const string Current = "career", Backup = "career-before", Quick = "quicksave", Launch = "before-launch";
    internal const string Busy = "This career is open in another window of the game. Close it there first.";
    private const string Older = "backups", Stamp = "yyyyMMdd-HHmmss", Newer = "Made by a newer version of the game";
    /// <summary>Format 2 added the mods in use, by their ids; format 3 what they were like, those there were before, and in the campaign itself the shelf.
    /// Format 4 says that the career has reached another system; one that has not is still written as format 3, which older games read. Everything older is read.</summary>
    private const int Format = 4;
    /// <summary>Real time between copies that are kept for longer.</summary>
    internal static readonly TimeSpan Spacing = TimeSpan.FromMinutes(10);
    private sealed record Envelope(int Format, string Title, DateTime SavedUtc, string Date, double Funds, int Act, string Situation,
        CareerJournal Journal, string Campaign, UsedMod[]? Mods = null, UsedMod[]? Past = null);

    private readonly ConcurrentDictionary<string, (DateTime Written, bool Good)> _known = new(StringComparer.Ordinal);
    private (string Folder, FileStream Claim)? _held;
    /// <summary>The career whose present state should have been kept for longer and could not be.</summary>
    private string? _owed;
    /// <summary>The clock by which copies are spaced; tests turn it.</summary>
    internal Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    internal IReadOnlyList<CareerEntry> List()
    {
        try
        {
            return !Directory.Exists(directory) ? [] : Directory.EnumerateDirectories(directory).Select(d => Path.GetFileName(d))
                .Where(d => Has(d, Current) || FilesOf(d).Any(f => Has(d, f))).Select(Describe).OrderByDescending(e => e.Written).ToArray();
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"{directory}: {ex.Message}"); return []; }
    }
    /// <summary>Career played most recently that can be opened.</summary>
    internal CareerEntry? Latest => List().FirstOrDefault(e => e.Problem is null);
    internal CareerEntry? Find(string folder) => Directory.Exists(Path.Combine(directory, folder)) ? Describe(folder) : null;
    internal CareerEntry? Find(string folder, string file) => Has(folder, file) ? Describe(folder, file) : null;
    internal bool Has(string folder, string file) => File.Exists(PathOf(folder, file));

    // ---- whose it is ----------------------------------------------------

    /// <summary>Claims a career for this copy of the game and lets go of the last one. False while another copy has it.</summary>
    internal bool Take(string folder)
    {
        if (_held?.Folder == folder) return true; if (!Claim(folder, out var claim)) return false;
        LetGo(); if (claim is null) return true; _held = (folder, claim);
        // Nobody else writes here now, so whatever is unfinished stays so.
        SafeFile.Sweep(Path.Combine(directory, folder), TimeSpan.Zero); SafeFile.Sweep(Path.Combine(directory, folder, Older), TimeSpan.Zero); return true;
    }
    /// <summary>The career this copy of the game has.</summary>
    internal string? Holding => _held?.Folder;
    internal void LetGo() { _held?.Claim.Dispose(); _held = null; }

    /// <returns>False only when another copy of the game has the career. Where nothing can be written there is nothing to claim either.</returns>
    private bool Claim(string folder, out FileStream? claim)
    {
        claim = null;
        try { claim = new(Path.Combine(directory, folder, "in-use"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return true; }
        catch (IOException ex) when (ex.HResult is 11 or 35 or unchecked((int)0x80070020)) { return false; }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { return true; }
    }

    /// <returns>Why it is still there, or null.</returns>
    internal string? Delete(CareerEntry entry)
    {
        string path = Path.Combine(directory, entry.Folder); if (_held?.Folder == entry.Folder) LetGo();
        if (!Directory.Exists(path)) return null; if (!Claim(entry.Folder, out var claim)) return Busy; claim?.Dispose();
        try { Directory.Delete(path, true); return null; }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { return $"It could not be deleted, because {SafeFile.Say(ex)}."; }
    }
    internal void Remove(string folder, string file)
    {
        try { if (Has(folder, file)) File.Delete(PathOf(folder, file)); }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"{folder}/{file}: {ex.Message}"); }
    }

    // ---- writing --------------------------------------------------------

    /// <param name="proven">Reads the text back before anything is replaced, for when the game has reason to doubt itself.</param>
    internal void Write(Career career, string file = Current, bool proven = false) => Put(career.Folder, file, Compose(career, proven));

    internal string Compose(Career career, bool proven = false)
    {
        var state = career.Campaign.State; var content = career.Campaign.Content.Database;
        var mods = content.UsedMods; var past = career.Mods.Where(m => mods.All(now => now.Id != m.Id)).ToArray();
        string text = JsonSerializer.Serialize(new Envelope(state.Places.Count > 0 ? Format : 3, career.Title, DateTime.UtcNow, career.Day(state.TimeSeconds),
            state.Funds, state.Act, career.Situation, career.Journal, career.Campaign.Save(), mods, past), GameJson.Options);
        if (proven) Parse(content, career.Folder, text); return text;
    }
    internal void Put(string folder, string file, string text)
    {
        string path = PathOf(folder, file); SafeFile.Write(path, text, () => { if (File.Exists(path)) MakeRoom(folder, file); }); Mark(path, true);
    }

    /// <summary>The state about to be replaced becomes the one before. One that nobody can read is moved instead.</summary>
    private void MakeRoom(string folder, string file)
    {
        bool fine = _known.TryGetValue(PathOf(folder, file), out var known) && known == (File.GetLastWriteTimeUtc(PathOf(folder, file)), true);
        if (!fine && Describe(folder, file).Problem is { } problem) { SafeFile.SetAside(PathOf(folder, file), problem == Newer ? "newer" : "unreadable"); return; }
        if (file != Current) return;
        try { SafeFile.Keep(PathOf(folder, Current), PathOf(folder, Backup)); KeepForLong(folder, _owed == folder); if (_owed == folder) _owed = null; }
        // The state itself still has a chance.
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"{folder}: no backup: {ex.Message}"); }
    }

    /// <summary>Copies from longer ago, so that a mistake noticed late can be undone as well.</summary>
    /// <param name="now">Whatever the time since the last one.</param>
    internal void KeepForLong(string folder, bool now = true)
    {
        var there = Stamps(folder); var time = Now(); if (!Has(folder, Current)) return;
        if (!now && there.Count > 0 && time >= there[0] && time - there[0] < Spacing) return;
        SafeFile.Keep(PathOf(folder, Current), PathOf(folder, OlderFile(time)));
        foreach (var gone in Surplus([time, .. there])) Remove(folder, OlderFile(gone));
    }
    /// <summary>What can go: the last five stay, and from before those the last of each day, for seven days of playing.</summary>
    internal static IEnumerable<DateTime> Surplus(IEnumerable<DateTime> newestFirst) =>
        newestFirst.Skip(5).GroupBy(t => t.Date).SelectMany((day, i) => day.Skip(i < 7 ? 1 : 0));
    private static string OlderFile(DateTime time) => $"{Older}/{time.ToString(Stamp, CultureInfo.InvariantCulture)}";
    private List<DateTime> Stamps(string folder)
    {
        string path = Path.Combine(directory, folder, Older); if (!Directory.Exists(path)) return [];
        try
        {
            return Directory.EnumerateFiles(path, "*.json").Select(f => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), Stamp,
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : (DateTime?)null)
                .OfType<DateTime>().OrderDescending().ToList();
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { return []; }
    }

    // ---- before mods ----------------------------------------------------

    /// <summary>Keeps a state as it is before mods come into the career, or before it goes on without them. These copies are never cleared away by
    /// themselves, but for the oldest of those that were made when a mod was gone or had changed.</summary>
    /// <param name="why">What happens next: one of <see cref="With"/>, <see cref="Without"/> and <see cref="Changed"/>.</param>
    /// <param name="mods">Their ids.</param>
    internal void KeepBefore(string folder, string file, string why, IReadOnlyList<string> mods)
    {
        string path = PathOf(folder, file), name = $" {why} {string.Join('+', mods.Take(Shown))}{(mods.Count > Shown ? $"+{mods.Count - Shown}" : "")}"; var made = File.GetLastWriteTimeUtc(path);
        // Somebody may look in, and leave again before anything was saved.
        if (Marked(folder).Any(m => m.EndsWith(name, StringComparison.Ordinal) && File.GetLastWriteTimeUtc(PathOf(folder, m)) == made)) return;
        var time = Now(); string to; while (Has(folder, to = $"{Mods}/{time.ToString(Stamp, CultureInfo.InvariantCulture)}{name}")) time = time.AddSeconds(1);
        SafeFile.Keep(path, PathOf(folder, to)); foreach (string gone in Marked(folder).Where(m => BeforeMods(m)!.Value.Why != With).Skip(MostOthers).ToArray()) Remove(folder, gone);
    }
    internal const string With = "with", Without = "without", Changed = "changed"; private const string Mods = "before-mods"; private const int Shown = 2, MostOthers = 10;
    /// <summary>What such a copy was made for, by its name: the reason, the ids of the mods, and how many more there were.</summary>
    internal static (string Why, string[] Mods, int More)? BeforeMods(string file)
    {
        if (!file.StartsWith(Mods + "/", StringComparison.Ordinal) || file.Split(' ') is not [_, With or Without or Changed, { Length: > 0 } ids] parts) return null;
        var all = ids.Split('+'); bool more = int.TryParse(all[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int count) && all.Length > Shown; return (parts[1], more ? all[..^1] : all, more ? count : 0);
    }
    private string[] Marked(string folder) => In(folder, Mods, f => BeforeMods(f) is not null);
    private string[] In(string folder, string below, Func<string, bool> which)
    {
        string path = Path.Combine(directory, folder, below); if (!Directory.Exists(path)) return [];
        try { return Directory.EnumerateFiles(path, "*.json").Select(f => $"{below}/{Path.GetFileNameWithoutExtension(f)}").Where(which).OrderDescending(StringComparer.Ordinal).ToArray(); }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { return []; }
    }
    private static UsedMod[] Known(params IEnumerable<UsedMod?>?[] lists) => lists.SelectMany(l => l ?? []).OfType<UsedMod>().Where(m => m.Id.Length > 0).DistinctBy(m => m.Id).ToArray();

    // ---- before something that cannot be taken back ------------------------

    /// <summary>Keeps a state under a name of its own, for good: nothing the game does ever writes over it or clears it away.</summary>
    /// <param name="name">What the list of earlier saves calls it.</param>
    internal void KeepAs(string folder, string file, string name)
    {
        string path = PathOf(folder, file), plain = string.Concat(name.Take(60).Select(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '\'' ? c : '_')).Trim(); var made = File.GetLastWriteTimeUtc(path);
        if (Kept(folder).Any(k => NameOf(k) == plain && File.GetLastWriteTimeUtc(PathOf(folder, k)) == made)) return;
        var time = Now(); string to; while (Has(folder, to = $"{Named}/{time.ToString(Stamp, CultureInfo.InvariantCulture)} {plain}")) time = time.AddSeconds(1);
        SafeFile.Keep(path, PathOf(folder, to));
    }
    private const string Named = "kept";
    /// <summary>The name such a copy was given, or null for any other file.</summary>
    internal static string? NameOf(string file) => file.StartsWith(Named + "/", StringComparison.Ordinal) && file.IndexOf(' ') is > 0 and int gap && gap + 1 < file.Length ? file[(gap + 1)..] : null;
    private string[] Kept(string folder) => In(folder, Named, f => NameOf(f) is not null);

    // ---- reading --------------------------------------------------------

    /// <exception cref="InvalidDataException">The file is not a career this game can read; the message is meant for the player.</exception>
    internal Career Read(ContentDatabase content, string folder, string file = Current)
    {
        string path = PathOf(folder, file); if (!File.Exists(path)) throw new InvalidDataException("There is no such save.");
        try { var career = Parse(content, folder, File.ReadAllText(path)); Mark(path, true); return career; }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { throw new InvalidDataException("This file cannot be read.", ex); }
        // One that only waits for its mod is not broken.
        catch (InvalidDataException) { if (SavedMods.Missing(SavedMods.Since(Describe(folder, file).Mods, content)) is null) Mark(path, false); throw; }
    }

    /// <summary>Opens an earlier state to go on from. That is a step as well, and one that can be taken back.</summary>
    /// <exception cref="InvalidDataException">See <see cref="Read"/>.</exception>
    internal Career GoBack(ContentDatabase content, string folder, string file) { var career = Read(content, folder, file); GoOnFrom(career, file); return career; }
    /// <summary>Makes room for an earlier state that has just been read.</summary>
    internal void GoOnFrom(Career career, string file)
    {
        string folder = career.Folder; if (file == Current) return;
        try { KeepForLong(folder); }
        // As long as nothing can be written, nothing is written over either. When it can be, this state is kept before another takes its place.
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { _owed = folder; Console.Error.WriteLine($"{folder}: not kept yet: {ex.Message}"); }
        // What belongs to another flight would lead into that one.
        if (career.State.Flight is { } flight) foreach (string other in new[] { Quick, Launch }) if (other != file && Has(folder, other) && !IsOf(flight, folder, other)) FileAway(folder, other);
    }
    /// <summary>Whether a quicksave was made in this flight, or a state from before a launch directly before it.</summary>
    private bool IsOf(FlightRecord flight, string folder, string file)
    {
        try
        {
            var state = JsonNode.Parse((string)JsonNode.Parse(File.ReadAllText(PathOf(folder, file)))!["campaign"]!)!;
            return file == Launch ? (double?)state["timeSeconds"] == flight.LaunchedAt
                : (string?)state["flight"]?["vessel"] == flight.Vessel && (double?)state["flight"]?["launchedAt"] == flight.LaunchedAt;
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex) || ex is JsonException or InvalidOperationException or FormatException or ArgumentException or NullReferenceException) { return false; }
    }
    /// <summary>Puts a state among the copies from longer ago, under the time it was made.</summary>
    private void FileAway(string folder, string file)
    {
        try
        {
            var made = File.GetLastWriteTimeUtc(PathOf(folder, file)); while (Has(folder, OlderFile(made))) made = made.AddSeconds(1);
            File.Move(PathOf(folder, file), PathOf(folder, OlderFile(made)));
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"{folder}/{file}: {ex.Message}"); }
    }

    private Career Parse(ContentDatabase content, string folder, string text)
    {
        Envelope envelope;
        try { envelope = JsonSerializer.Deserialize<Envelope>(text, GameJson.Options) ?? throw new InvalidDataException("This file is empty."); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new InvalidDataException(FormatOf(text) > Format ? Newer + "." : "This file is damaged.", ex);
        }
        if (envelope.Format > Format) throw new InvalidDataException(Newer + ".");
        if (envelope.Campaign is null || envelope.Title is null) throw new InvalidDataException("This file is damaged.");
        try
        {
            var campaign = Campaign.Load(content, envelope.Campaign, out var flight);
            return new(this, folder, envelope.Title, campaign, envelope.Journal ?? new()) { Flight = flight, Mods = Known(envelope.Mods, envelope.Past) };
        }
        // Whatever the text holds, it must not stop the game that reads it.
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"{folder}: {ex}");
            if (SavedMods.Missing(SavedMods.Since(envelope.Mods, content)) is { } missing) throw new InvalidDataException($"This career {missing}", ex);
            throw new InvalidDataException(ex is InvalidDataException ? ex.Message : ex is JsonException ? "This file is damaged."
                : "This career could not be opened. It may need a mod that is not installed.", ex);
        }
    }
    private static int FormatOf(string text) { try { return (int?)JsonNode.Parse(text)?["format"] ?? 0; } catch (Exception) { return 0; } }

    /// <summary>Every earlier state of a career that can be opened, newest first.</summary>
    internal IReadOnlyList<CareerEntry> Earlier(string folder) => FilesOf(folder).Where(f => Has(folder, f)).Select(f => Describe(folder, f))
        .Where(e => e.Problem is null).DistinctBy(e => e.Written).OrderByDescending(e => e.Written).ToArray();
    /// <summary>The state that was saved at a certain moment, wherever it has been put since.</summary>
    internal CareerEntry? Written(string folder, DateTime when) => new[] { Find(folder, Current) }.Concat(Earlier(folder)).FirstOrDefault(e => e?.Written.Ticks == when.Ticks);
    private IEnumerable<string> FilesOf(string folder) => Kept(folder).Concat(Marked(folder)).Concat(Stamps(folder).Select(OlderFile).Prepend(Launch).Prepend(Quick).Prepend(Backup));

    private CareerEntry Describe(string folder)
    {
        var entry = Describe(folder, Current); return entry.Problem is null ? entry : entry with { Earlier = Earlier(folder).FirstOrDefault() };
    }
    private CareerEntry Describe(string folder, string file)
    {
        string path = PathOf(folder, file); DateTime written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.UnixEpoch;
        CareerEntry Broken(string why, string? title = null) => new(folder, title ?? folder, written, "", 0, 0, "", why) { File = file };
        if (!File.Exists(path)) return Broken("The save is missing");
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject json) return Broken("This save is damaged");
            string? title = (string?)json["title"]; if ((int?)json["format"] > Format) return Broken(Newer, title);
            if (title is null || json["campaign"] is null) return Broken("This is not a career save");
            if (_known.TryGetValue(path, out var known) && known == (written, false)) return Broken("This save could not be opened", title);
            return new(folder, title, (DateTime?)json["savedUtc"] ?? written, (string?)json["date"] ?? "", (double?)json["funds"] ?? 0,
                (int?)json["act"] ?? 1, (string?)json["situation"] ?? "") { File = file, Mods = SavedMods.In(json), Past = SavedMods.In(json, "past") };
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { return Broken("This save cannot be read"); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException) { return Broken("This save is damaged"); }
    }
    /// <summary>Remembers how reading a file went, which its outside does not show.</summary>
    private void Mark(string path, bool good) { if (File.Exists(path)) _known[path] = (File.GetLastWriteTimeUtc(path), good); }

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
