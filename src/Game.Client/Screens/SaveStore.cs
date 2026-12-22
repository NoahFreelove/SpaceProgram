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

namespace Game.Client.Screens;

/// <summary>One row in the save browser. A file that cannot be read is listed with its <paramref name="Problem"/>.</summary>
internal sealed record SaveEntry(string Path, string Title, DateTime Written, string Craft, string Situation, string Clock, string? Problem = null);

/// <summary>Saved flights in a folder. Each file wraps the simulation's own save with the text the browser
/// shows, so listing never has to build a flight.</summary>
internal sealed class SaveStore(string directory)
{
    internal const string QuickSave = "quicksave";
    private sealed record Envelope(int Format, string Title, DateTime SavedUtc, string Craft, string Situation, string Clock, string Flight);

    internal IReadOnlyList<SaveEntry> List() => !Directory.Exists(directory) ? [] : Directory.EnumerateFiles(directory, "*.json").Select(Describe).OrderByDescending(e => e.Written).ToArray();
    /// <summary>Most recent save that can be opened.</summary>
    internal SaveEntry? Latest => List().FirstOrDefault(e => e.Problem is null);
    internal SaveEntry? Find(string file) { string path = PathOf(file); return File.Exists(path) ? Describe(path) : null; }

    /// <summary>Stores a flight. Without a file name a new one is derived from the title.</summary>
    internal SaveEntry Write(FlightSession session, string title, string? file = null)
    {
        title = title.Trim() is { Length: > 0 } given ? given : session.Active.VesselName; file ??= Unused(title); string path = PathOf(file);
        UserPaths.WriteAtomically(path, JsonSerializer.Serialize(new Envelope(1, title, DateTime.UtcNow, session.Active.VesselName, SituationOf(session), Calendar.For(session.System, session.World).Elapsed(session.MissionSeconds), session.Save()), GameJson.Indented)); return Describe(path);
    }

    internal FlightSession Read(ContentDatabase content, SaveEntry entry)
    {
        string text = File.ReadAllText(entry.Path); return FlightSession.Load(content, JsonNode.Parse(text) is JsonObject json && json["flight"] is JsonValue flight ? flight.GetValue<string>() : text);
    }
    internal void Delete(SaveEntry entry) => File.Delete(entry.Path);

    private static SaveEntry Describe(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path); DateTime written = File.GetLastWriteTimeUtc(path);
        try
        {
            string text = File.ReadAllText(path); if (JsonNode.Parse(text) is not JsonObject json) return new(path, name, written, "", "", "", "Not a save file");
            // Saves from before the browser existed are the bare simulation state.
            if (json["flight"] is null) return json["simulation"] is null ? new(path, name, written, "", "", "", "Not a save file") : new(path, name, written, "", "Older save", "");
            var e = json.Deserialize<Envelope>(GameJson.Options)!; return e.Format == 1 ? new(path, e.Title, e.SavedUtc, e.Craft, e.Situation, e.Clock) : new(path, e.Title, e.SavedUtc, "", "", "", "Made by a newer version of the game");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { return new(path, name, written, "", "", "", "This file is damaged"); }
    }

    private string PathOf(string file) => Path.Combine(directory, file + ".json");
    private string Unused(string title)
    {
        var slug = new StringBuilder(); foreach (char c in title.ToLowerInvariant()) if (char.IsAsciiLetterOrDigit(c)) slug.Append(c); else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        string stem = slug.ToString().Trim('-') is { Length: > 0 } text ? text[..Math.Min(text.Length, 48)] : "flight"; if (stem == QuickSave) stem += "-1"; string file = stem; for (int i = 2; File.Exists(PathOf(file)); i++) file = $"{stem}-{i}"; return file;
    }

    /// <summary>One line on where a craft is and what it is doing.</summary>
    internal static string SituationOf(FlightSession session)
    {
        var t = session.Telemetry; var body = session.Vessel.Parent; if (t.Condition == HullCondition.Destroyed) return $"Lost at {body.Name}";
        if (t.Mode == VesselMode.Landed) return session.MissionSeconds < 1 ? "On the launch pad" : $"Landed on {body.Name}";
        if (t.Orbit is { } o) { if (!double.IsFinite(o.ApoapsisAltitude)) return $"Leaving {body.Name}"; if (o.PeriapsisAltitude > Math.Max(0, body.AtmosphereTopRadius - body.Radius)) return $"Orbiting {body.Name}, {Format.Distance(o.ApoapsisAltitude)} by {Format.Distance(o.PeriapsisAltitude)}"; }
        return $"Flying over {body.Name}, {Format.Distance(t.AltitudeDatum)} up";
    }

    internal static string When(DateTime utc, DateTime now)
    {
        var local = utc.ToLocalTime(); int days = (now.Date - local.Date).Days; string time = local.ToString("HH:mm"); return days switch { 0 => $"Today, {time}", 1 => $"Yesterday, {time}", _ => $"{local.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}, {time}" };
    }
}
