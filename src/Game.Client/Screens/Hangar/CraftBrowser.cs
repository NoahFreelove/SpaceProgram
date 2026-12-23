using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens.Hangar;

/// <summary>Craft to open: the player's own, and the ready-made ones as templates.</summary>
/// <param name="since">What has become of the mods a design was drawn with.</param>
internal sealed class CraftBrowser(CraftLibrary library, PartPictures pictures, IPartSource parts, HangarRequest request, Func<CraftDesign, IReadOnlyList<ModDifference>> since, Action<CraftEntry> open, bool toFly = false) : Overlay
{
    private const float RowHeight = 78; private static readonly string[] Shelves = ["Yours", "Ready-made"];
    private IReadOnlyList<CraftEntry> _own = library.Own();
    private readonly IReadOnlyList<CraftEntry> _stock = library.Stock();
    private int _shelf = -1;
    private CraftEntry? _chosen;
    private string? _problem;
    private readonly Dictionary<CraftEntry, (CraftStats? Stats, string? Problem)> _known = new(ReferenceEqualityComparer.Instance);

    internal override string Title => toFly ? "Choose a craft" : "Open a craft";
    internal override Vector2 Size => new(960, 620);

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        // Somebody without a craft of their own is here for the ready-made ones.
        if (_shelf < 0) _shelf = _own.Count > 0 ? 0 : 1;
        const float detail = 320;
        float width = size.X - detail - 24; ImGui.SetCursorScreenPos(min); int shelf = Kit.Segmented("shelf", Shelves, _shelf, 300, 30, true);
        if (shelf != _shelf) { _shelf = shelf; _chosen = null; }
        var shown = _shelf == 0 ? _own : _stock;
        if (_chosen is null || !shown.Contains(_chosen)) _chosen = shown.FirstOrDefault(e => e.Problem is null) ?? shown.FirstOrDefault();
        ImGui.SetCursorScreenPos(new(min.X, min.Y + 42)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("craft" + _shelf, new(width + 8, size.Y - 42)); ImGui.PopStyleVar(); Focus.Region();
        var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); bool opened = false;
        for (int i = 0; i < shown.Count; i++) opened |= Row(list, shown[i], origin + new Vector2(0, i * (RowHeight + 6)), new(width - 4, RowHeight));
        if (shown.Count == 0)
            list.Text(Fonts.Body, origin + new Vector2(width / 2, 120), "Nothing here yet. What you save will be.", Theme.Color(Theme.Dim),
                new(.5f, .5f));
        ImGui.EndChild(); if (_chosen is null) return;
        if (Detail(stack, canvas, _chosen, new(min.X + size.X - detail, min.Y), new(detail, size.Y)) || opened && _chosen.Design is not null)
        {
            stack.Pop(); open(_chosen);
        }
    }

    private (CraftStats? Stats, string? Problem) Known(CraftEntry entry)
    {
        if (_known.TryGetValue(entry, out var known)) return known;
        if (entry.Design is not { } design) return _known[entry] = (null, entry.Problem);
        // Naming the first thing in the way is enough for a list; the hangar explains the rest.
        var missing = design.Parts.Select(p => p.Part).Distinct().Where(p => parts.Find(p) is null).ToArray();
        var gone = missing.Length > 0 ? since(design).Where(d => !d.IsInUse).ToArray() : [];
        string? problem = missing.Length == 0 ? null : gone.Length > 0 ? $"Uses parts of {SavedMods.Names(gone.Select(d => d.Title).ToArray())}, which {(gone.Length == 1 ? "is" : "are")} {(gone.All(d => d.Gap == ModGap.NotThere) ? "not installed" : "not in use")}"
            : $"Uses {missing.Length} {(missing.Length == 1 ? "part that is" : "parts that are")} not installed";
        int locked = design.Parts.Select(p => p.Part).Distinct().Count(p => parts.Find(p) is { } part && !request.Allows(part).Available);
        if (problem is null && locked > 0) problem = $"Uses {locked} {(locked == 1 ? "part" : "parts")} you do not have yet";
        return _known[entry] = (new CraftEditor(parts, design).Stats, problem);
    }

    /// <returns>True for a double click.</returns>
    private bool Row(Canvas canvas, CraftEntry entry, Vector2 min, Vector2 size)
    {
        ImGui.PushID(entry.File ?? "stock:" + entry.Design!.Id);
        bool clicked = Kit.Hit("row", min, size, out bool hovered, out float glow), on = ReferenceEquals(entry, _chosen);
        if (clicked || hovered && Focus.On && !on) { _chosen = entry; _problem = null; }
        ImGui.PopID();
        var max = min + size;
        canvas.Fill(min, max, Theme.Color(on ? new(.15f, .205f, .28f, 1) : Theme.Mix(new(.075f, .108f, .158f, .8f), new(.12f, .165f, .23f, 1), glow)),
            5);
        canvas.Outline(min, max, Theme.Color(on ? Theme.Accent : Theme.Line, on ? .8f : 1), 5); var (stats, problem) = Known(entry);
        if (entry.Design is { } design && pictures.Of(design, parts) is var image and not 0)
            canvas.Image(image, min + new Vector2(8, 4), min + new Vector2(8 + size.Y - 8, size.Y - 4));
        float x = min.X + size.Y + 10, right = max.X - 16;
        canvas.Text(Fonts.Strong, new(x, min.Y + 21), Fonts.Strong.Fit(entry.Name, right - x - 90),
            Theme.Color(entry.Design is null ? Theme.Dim : Theme.Text), new(0, .5f));
        if (entry.Written != default)
            canvas.Text(Fonts.Small, new(right, min.Y + 21), SaveStore.When(entry.Written, DateTime.Now), Theme.Color(Theme.Dim), new(1, .5f));
        if (stats is not null)
            canvas.Text(Fonts.Small, new(x, min.Y + 41),
                $"{Format.DeltaV(stats.DeltaVVacuum)}  ·  {Format.Mass(stats.MassKg)}  ·  {stats.PartCount} parts", Theme.Color(Theme.Dim),
                    new(0, .5f));
        string? line = problem ?? entry.Design?.Description;
        if (!string.IsNullOrEmpty(line))
            canvas.Text(Fonts.Small, new(x, min.Y + 59), Fonts.Small.Fit(line, right - x), Theme.Color(problem is null ? Theme.Faint : Theme.Warning),
                new(0, .5f));
        return hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) || clicked && Focus.On;
    }

    /// <returns>True when the craft should be opened.</returns>
    private bool Detail(OverlayStack stack, Canvas canvas, CraftEntry entry, Vector2 min, Vector2 size)
    {
        var (stats, problem) = Known(entry);
        float side = Math.Min(size.X - 40, size.Y - 306), x = min.X, y = min.Y + side + 8;
        canvas.Fill(min, min + new Vector2(size.X, side), Theme.Color(new Vector4(.03f, .045f, .075f, .6f)), 5);
        if (entry.Design is { } design && pictures.Of(design, parts) is var image and not 0)
        {
            var middle = min + new Vector2(size.X, side) / 2;
            canvas.Image(image, middle - new Vector2(side / 2 - 6), middle + new Vector2(side / 2 - 6));
        }
        canvas.Text(Fonts.Number, new(x, y + 14), Fonts.Number.Fit(entry.Name, size.X), Theme.Color(Theme.Text), new(0, .5f)); y += 34;
        foreach (string line in Fonts.Small.Wrap(entry.Design?.Description ?? "", size.X).Take(4))
        {
            canvas.Text(Fonts.Small, new(x, y + 6), line, Theme.Color(Theme.Dim), new(0, .5f)); y += 17;
        }
        y += 8; if (problem is not null) { canvas.Text(Fonts.Small, new(x, y + 6), problem, Theme.Color(Theme.Warning), new(0, .5f)); y += 20; }
        if (stats is not null)
        {
            y = Kit.Row(canvas, new(x, y), size.X, "Δv in vacuum", Format.DeltaV(stats.DeltaVVacuum));
            y = Kit.Row(canvas, new(x, y), size.X, "Height and mass", $"{PartFacts.Metres(stats.HeightMeters)}, {Format.Mass(stats.MassKg)}");
            y = Kit.Row(canvas, new(x, y), size.X, "Seats", stats.Crew == 0 ? "None" : stats.Crew.ToString(CultureInfo.InvariantCulture));
            Kit.Row(canvas, new(x, y), size.X, "Cost", PartFacts.Money(stats.Cost));
        }
        float bottom = min.Y + size.Y - 36;
        if (_problem is not null)
            canvas.Text(Fonts.Small, new(x, bottom - 12), Fonts.Small.Fit(_problem, size.X), Theme.Color(Theme.Danger), new(0, .5f));
        if (!entry.Stock)
        {
            ImGui.SetCursorScreenPos(new(x, bottom));
            if (Kit.Button("Delete", new(96, 36), ButtonKind.Danger))
                stack.Push(new ConfirmOverlay("Delete this craft?", $"\"{entry.Name}\" will be gone for good.", "Delete", () => Delete(entry)));
        }
        ImGui.SetCursorScreenPos(new(min.X + size.X - 190, bottom));
        return Kit.Button(toFly ? "Fly this one" : entry.Stock ? "Use as a template" : "Open", new(190, 36), ButtonKind.Primary, entry.Design is not null);
    }

    private void Delete(CraftEntry entry) { _problem = library.Delete(entry); _own = library.Own(); _chosen = null; }
}
