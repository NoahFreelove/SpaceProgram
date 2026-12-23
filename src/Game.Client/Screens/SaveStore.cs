using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Craft;

namespace Game.Client.Screens;

/// <summary>One row in the save browser. A file that cannot be read is listed with its <paramref name="Problem"/>.</summary>
internal sealed record SaveEntry(string Path, string Title, DateTime Written, string Craft, string Situation, string Clock, string? Problem = null)
{
    /// <summary>The mods it was saved with, or null when it does not say.</summary>
    internal IReadOnlyList<UsedMod>? Mods { get; init; }
}

/// <summary>Saved flights in a folder. Each file wraps the simulation's own save with the text the browser
/// shows, so listing never has to build a flight.</summary>
internal sealed class SaveStore(string directory)
{
    /// <remarks>The autosave is written by the game itself, every few minutes and when it has to stop.</remarks>
    internal const string QuickSave = "quicksave", AutoSave = "autosave";
    /// <summary>The name of its file, which no other save has.</summary>
    internal static string NameOf(SaveEntry entry) => Path.GetFileNameWithoutExtension(entry.Path);
    private const string Newer = "Made by a newer version of the game";
    /// <summary>Format 2 added the mods in use, by their ids, and format 3 what they were like. Neither changed anything else, so all of them are read.</summary>
    private const int Shape = 3;
    private sealed record Envelope(int Format, string Title, DateTime SavedUtc, string Craft, string Situation, string Clock, string Flight, UsedMod[]? Mods = null);

    internal IReadOnlyList<SaveEntry> List()
    {
        try { return !Directory.Exists(directory) ? [] : Directory.EnumerateFiles(directory, "*.json").Select(Describe).OrderByDescending(e => e.Written).ToArray(); }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"{directory}: {ex.Message}"); return []; }
    }
    /// <summary>Most recent save that can be opened.</summary>
    internal SaveEntry? Latest => List().FirstOrDefault(e => e.Problem is null);
    internal SaveEntry? Find(string file) { string path = PathOf(file); return File.Exists(path) ? Describe(path) : null; }

    /// <summary>Stores a flight. Without a file name a new one is derived from the title.</summary>
    /// <param name="proven">Reads the flight back before anything is replaced, for when the game has reason to doubt itself.</param>
    internal SaveEntry Write(FlightSession session, string title, string? file = null, bool proven = false)
    {
        var (path, text) = Compose(session, title, file, proven); Put(path, text); return Describe(path);
    }
    internal (string Path, string Text) Compose(FlightSession session, string title, string? file = null, bool proven = false)
    {
        title = title.Trim() is { Length: > 0 } given ? given : session.Active.VesselName; file ??= Unused(title); string path = PathOf(file), flight = session.Save();
        if (proven) FlightSession.Load(session.Content, flight);
        string text = JsonSerializer.Serialize(new Envelope(Shape, title, DateTime.UtcNow, session.Active.VesselName, SituationOf(session),
            Calendar.For(session.System, session.World).Elapsed(session.MissionSeconds), flight, session.Content.UsedMods), GameJson.Indented);
        return (path, text);
    }
    /// <summary>A file nobody can read is moved, not replaced: a newer version of the game may still want it.</summary>
    internal static void Put(string path, string text) =>
        UserPaths.WriteAtomically(path, text, () => { if (File.Exists(path) && Describe(path).Problem is { } bad) SafeFile.SetAside(path, bad == Newer ? "newer" : "unreadable"); });

    /// <exception cref="InvalidDataException">The file is not a flight this game can read; the message is meant for the player.</exception>
    internal FlightSession Read(ContentDatabase content, SaveEntry entry)
    {
        try
        {
            string text = File.ReadAllText(entry.Path); if (JsonNode.Parse(text) is JsonObject json && json["flight"] is JsonValue flight) text = flight.GetValue<string>();
            return FlightSession.Load(content, text);
        }
        // Whatever the file holds, it must not stop the game that reads it.
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"{entry.Path}: {ex}"); if (SavedMods.Missing(SavedMods.Since(entry.Mods, content)) is { } missing) throw new InvalidDataException($"This flight {missing}", ex);
            throw new InvalidDataException(ex is InvalidDataException ? ex.Message : SafeFile.IsFileError(ex) ? "This file cannot be read." : ex is JsonException
                ? "This file is damaged." : "This save could not be opened. It may need a mod that is not installed.", ex);
        }
    }
    /// <returns>Why it is still there, or null.</returns>
    internal string? Delete(SaveEntry entry)
    {
        try { File.Delete(entry.Path); return null; }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { return $"It could not be deleted, because {SafeFile.Say(ex)}."; }
    }

    private static SaveEntry Describe(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path); DateTime written = File.GetLastWriteTimeUtc(path);
        try
        {
            string text = File.ReadAllText(path); if (JsonNode.Parse(text) is not JsonObject json) return new(path, name, written, "", "", "", "Not a save file");
            if ((int?)json["format"] > Shape) return new(path, (string?)json["title"] ?? name, written, "", "", "", Newer);
            // Saves from before the browser existed are the bare simulation state.
            if (json["flight"] is null) return json["simulation"] is null ? new(path, name, written, "", "", "", "Not a save file") : new(path, name, written, "", "Older save", "");
            var e = json.Deserialize<Envelope>(GameJson.Options)!; return new(path, e.Title ?? name, e.SavedUtc, e.Craft ?? "", e.Situation ?? "", e.Clock ?? "") { Mods = SavedMods.In(json) };
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { return new(path, name, written, "", "", "", "This file cannot be read"); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException) { return new(path, name, written, "", "", "", "This file is damaged"); }
    }

    private string PathOf(string file) => Path.Combine(directory, file + ".json");
    private string Unused(string title)
    {
        var slug = new StringBuilder(); foreach (char c in title.ToLowerInvariant()) if (char.IsAsciiLetterOrDigit(c)) slug.Append(c); else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        string stem = slug.ToString().Trim('-') is { Length: > 0 } text ? text[..Math.Min(text.Length, 48)] : "flight"; if (stem is QuickSave or AutoSave) stem += "-1"; string file = stem; for (int i = 2; File.Exists(PathOf(file)); i++) file = $"{stem}-{i}"; return file;
    }

    /// <summary>One line on where a craft is and what it is doing.</summary>
    internal static string SituationOf(FlightSession session)
    {
        var t = session.Telemetry; var body = session.Vessel.Parent; if (t.Condition == HullCondition.Destroyed) return $"Lost at {body.Name}";
        if (t.Mode == VesselMode.Landed) return session.MissionSeconds < 1 ? session.Start?.Way == StartWay.Ground ? $"On the ground, {body.Name}" : session.Start?.FieldPad is not null ? $"On a launch pad, {body.Name}" : "On the launch pad" : $"Landed on {body.Name}";
        if (t.Orbit is { } o) { if (!double.IsFinite(o.ApoapsisAltitude)) return t.VerticalSpeed < 0 ? $"Approaching {body.Name}" : $"Leaving {body.Name}"; if (o.PeriapsisAltitude > Math.Max(0, body.AtmosphereTopRadius - body.Radius)) return $"Orbiting {body.Name}, {Format.Distance(o.ApoapsisAltitude)} by {Format.Distance(o.PeriapsisAltitude)}"; }
        return $"Flying over {body.Name}, {Format.Distance(t.AltitudeDatum)} up";
    }

    internal static string When(DateTime utc, DateTime now)
    {
        var local = utc.ToLocalTime(); int days = (now.Date - local.Date).Days; string time = local.ToString("HH:mm"); return days switch { 0 => $"Today, {time}", 1 => $"Yesterday, {time}", _ => $"{local.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}, {time}" };
    }
}
