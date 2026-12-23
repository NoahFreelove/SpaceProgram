using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Game.Client.Ui;
using Game.Core.Content;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens;

/// <summary>What has become of a mod since something was saved with it.</summary>
/// <remarks>ChangedAndOff: it is not the same any more, and the player has not said yet that this is fine. LeftOut: it is on, and does not work. LeftOutOnce: it is on, and this start of the game goes without mods.</remarks>
internal enum ModGap { NotThere, Off, Changed, ChangedAndOff, LeftOut, LeftOutOnce }

/// <param name="Then">As it was when that was saved.</param>
/// <param name="Now">As it is now, if it is there at all.</param>
internal sealed record ModDifference(UsedMod Then, ModGap Gap, LoadedPack? Now)
{
    internal string Title => Now?.Manifest.Name ?? Then.Title;
    internal string Said => Gap switch
    {
        ModGap.NotThere => "not installed", ModGap.Off => "switched off", ModGap.LeftOut => "left out, because it does not work", ModGap.ChangedAndOff => "changed, and off until you say that it is fine", ModGap.LeftOutOnce => "left out this time",
        _ => Now!.Manifest.Version is var version && version != Then.Version && version.Length > 0 && Then.Version.Length > 0 ? $"changed: it was {Then.Version}, and is {version} now" : "changed since then",
    };
    /// <summary>It is there and works, only not the way it did.</summary>
    internal bool IsInUse => Gap == ModGap.Changed;
}

/// <summary>Compares the mods that a save remembers with those in use.</summary>
internal static class SavedMods
{
    /// <param name="care">What the player has decided, which makes the answer more precise. Whoever is writing a mod knows that it changes.</param>
    internal static IReadOnlyList<ModDifference> Since(IEnumerable<UsedMod>? used, ContentDatabase content, ModCare? care = null)
    {
        var found = new List<ModDifference>();
        foreach (var then in (used ?? []).Where(m => m is { OnlySeen: false, Id.Length: > 0 }).DistinctBy(m => m.Id))
            if (content.Packs.FirstOrDefault(p => p.Manifest.Id == then.Id) is { } now)
            {
                if (then.Fingerprint.Length > 0 && then.Fingerprint != now.Fingerprint && care?.IsWorkedOn(now) != true) found.Add(new(then, ModGap.Changed, now));
            }
            else if (content.Idle.FirstOrDefault(p => p.Manifest.Id == then.Id) is { } idle)
                found.Add(new(then, !content.IsSwitchedOff(then.Id) ? ModGap.LeftOut : care?.State(idle) switch { ModState.On => ModGap.LeftOutOnce, ModState.Changed => ModGap.ChangedAndOff, _ => ModGap.Off }, idle));
            else found.Add(new(then, ModGap.NotThere, null));
        return found;
    }

    /// <summary>The mods an envelope names. Saves from before there were fingerprints hold ids only, and older ones nothing.</summary>
    internal static UsedMod[]? In(JsonObject envelope, string property = "mods")
    {
        try { return envelope[property].Deserialize<UsedMod?[]>(GameJson.Options)?.OfType<UsedMod>().Where(m => m.Id.Length > 0).ToArray(); } catch (JsonException) { return null; }
    }

    /// <summary>Why something does not open, for whoever knows by now which mods are missing.</summary>
    internal static string WhyNot(Exception problem)
    {
        for (var ex = problem; ex is not null; ex = ex.InnerException)
            if (ex is ContentMissingException missing) return $"It cannot go on like this, because it needs the {ContentKinds.One(missing.Category)} \"{missing.Id}\", which nothing in use has.";
        return "It cannot go on like this: " + problem.Message;
    }
    /// <summary>The same in one sentence, where nobody is asked.</summary>
    internal static string? Missing(IReadOnlyList<ModDifference> since)
    {
        var gone = since.Where(d => !d.IsInUse).ToArray(); if (gone.Length == 0) return null;
        return $"was saved with {(gone.Length == 1 ? "a mod that is" : "mods that are")} not in use now: {string.Join(", ", gone.Take(5).Select(d => $"\"{d.Title}\" ({d.Said})"))}{(gone.Length > 5 ? "..." : ".")}";
    }

    /// <summary>"Tea Trolley", "Tea Trolley and Moths", "Tea Trolley and 3 others".</summary>
    internal static string Names(IReadOnlyList<string> names) => names.Count switch { 0 => "", 1 => names[0], 2 => $"{names[0]} and {names[1]}", _ => $"{names[0]} and {names.Count - 1} others" };
}

/// <summary>Something was saved with mods that are not there now, or not the same. The player goes on all the same, or leaves it be.</summary>
/// <param name="what">What was going to be opened, as in "This career".</param>
/// <param name="goOn">Opens it. It gives a reason when that fails after all. Null when it cannot be done.</param>
/// <param name="note">What going on means, or why it cannot be done.</param>
/// <param name="to">How to find it again after the game has started anew with other mods.</param>
/// <param name="back">Called when the player leaves it be.</param>
internal sealed class ModQuestionOverlay(GameServices services, string what, IReadOnlyList<ModDifference> since, string note, Func<string?>? goOn, Resume? to = null, Action? back = null) : Overlay
{
    private const int MostShown = 8; private const float Wide = 580, Inside = Wide - 48; private string? _problem; private bool _done;
    private bool Gone => since.Any(d => !d.IsInUse);
    private string Text => $"{what} was saved with {(since.Count, Gone) switch { (1, true) => "a mod that is not in use now", (_, true) => "mods that are not in use now, or not the same", (1, false) => "a mod that has changed since", _ => "mods that have changed since" }}.";
    private string Note => _problem ?? note;
    internal override string Title => Gone ? since.Count == 1 ? "A mod is missing" : "Some mods are missing" : since.Count == 1 ? "A mod has changed" : "Some mods have changed";
    internal override Vector2 Size => new(Wide, 100 + Fonts.Body.Wrap(Text, Inside).Count * 20 + 16 + Math.Min(since.Count, MostShown + 1) * 46 + 20 + Fonts.Body.Wrap(Note, Inside).Count * 20 + 60);
    internal override bool CloseButton => false;
    internal override void Closed() { if (!_done) back?.Invoke(); }

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        float y = min.Y + 4; void Say(string text, Vector4 color) { foreach (string line in Fonts.Body.Wrap(text, size.X)) { canvas.Text(Fonts.Body, new(min.X, y), line, Theme.Color(color)); y += 20; } }
        Say(Text, Theme.Text); y += 12;
        foreach (var d in since.Take(MostShown))
        {
            canvas.Fill(new(min.X, y), new(min.X + size.X, y + 40), Theme.Color(new Vector4(.075f, .108f, .158f, .8f)), 5); canvas.Outline(new(min.X, y), new(min.X + size.X, y + 40), Theme.Color(Theme.Line), 5);
            string said = char.ToUpperInvariant(d.Said[0]) + d.Said[1..]; canvas.Text(Fonts.Small, new(min.X + size.X - 14, y + 20), said, Theme.Color(Theme.Accent), new(1, .5f));
            canvas.Text(Fonts.Strong, new(min.X + 14, y + 20), Fonts.Strong.Fit(d.Title, Math.Max(80, size.X - Fonts.Small.Width(said) - 44)), Theme.Color(Theme.Text), new(0, .5f)); y += 46;
        }
        if (since.Count > MostShown) { canvas.Text(Fonts.Small, new(min.X + 14, y + 20), $"and {since.Count - MostShown:N0} more", Theme.Color(Theme.Dim), new(0, .5f)); y += 46; }
        y += 14; Say(Note, _problem is not null || goOn is null ? Theme.Warning : Theme.Dim);
        float foot = min.Y + size.Y - 36, x = min.X + size.X; string go = !Gone ? "Go on" : since.Count(d => !d.IsInUse) == 1 ? "Go on without it" : "Go on without them";
        ImGui.SetCursorScreenPos(new(min.X, foot)); if (Kit.Button("Choose mods", new(140, 36))) stack.Push(new ModsOverlay(services) { Then = to, Wanted = since[0].Then.Id });
        if (goOn is not null)
        {
            x -= 190; ImGui.SetCursorScreenPos(new(x, foot));
            if (Kit.Button(go, new(190, 36), ButtonKind.Primary, _problem is null))
            {
                _done = true; stack.Pop(); if (goOn() is not { } problem) return; _problem = problem; _done = false; stack.Push(this);
            }
            x -= 10;
        }
        ImGui.SetCursorScreenPos(new(x - 120, foot)); if (Kit.Button("Go back", new(120, 36), goOn is null ? ButtonKind.Primary : ButtonKind.Normal)) stack.Pop();
    }
}
