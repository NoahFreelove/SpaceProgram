using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client.Ui;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens.Hangar;

/// <summary>The parts shelf along the left edge: categories, filters, search and a card for every part.</summary>
internal sealed class ShelfPanel(GameServices services, PartPictures pictures, HangarRequest request)
{
    internal const float Width = 324;
    private const float Rail = 46, CardHeight = 122, Gap = 6;
    private static readonly string[] Sizes = ["All", "XS", "S", "M", "L", "XL"];
    private static readonly PartCategory[] Categories = Enum.GetValues<PartCategory>();

    private readonly IReadOnlyList<PartDefinition> _parts = services.Parts.Parts;
    private CatalogueQuery? _shown;
    private IReadOnlyList<PartDefinition> _found = [], _shelf = [];
    private IReadOnlyList<string> _tags = [];
    private bool _toTop, _focus, _enter, _arrived; private uint _held, _known;
    /// <summary>The sheet about a part is open beside the shelf, over whatever is there.</summary>
    internal bool Reading { get; private set; }
    private Vector2 _min, _size; private readonly Dictionary<string, Vector2> _cards = new(StringComparer.Ordinal);

    internal CatalogueQuery Query { get; set; } = new(PartCategory.Command);
    /// <summary>Part whose card the pointer is on.</summary>
    internal PartDefinition? Hovered { get; private set; }

    internal bool Contains(Vector2 at) => Kit.Inside(at, _min, _min + _size);
    internal void FocusSearch() => _focus = true;
    /// <summary>The next shelf, and the pad's focus on what lies there first.</summary>
    internal void Turn(int by)
    {
        int count = Categories.Length + 1, now = Query.Search.Length > 0 || Query.Category is null ? 0 : Array.IndexOf(Categories, Query.Category.Value) + 1, next = (now + by + count) % count;
        Query = Query with { Category = next == 0 ? null : Categories[next - 1], Search = "", Tag = null }; Enter();
    }
    internal void Enter() => _enter = true;
    /// <summary>Middle of a part's card if it is in view, for scripts that work the shelf like a player.</summary>
    internal Vector2? CardOf(string part) => _cards.TryGetValue(part, out var at) ? at : null;

    /// <summary>Returns the part the player has just taken hold of.</summary>
    internal PartDefinition? Draw(Vector2 min, float height, HeldBranch? held)
    {
        Refresh(); Hovered = null; _cards.Clear(); if (_enter && _found.Count > 0) { _enter = false; Focus.Want("card-" + _found[0].Id); }
        var size = new Vector2(Width, height); (_min, _size) = (min, size);
        var canvas = Kit.BeginPanel("shelf", min, size); DrawRail(canvas, min, height);
        float x = min.X + Rail + 10, y = min.Y + 10, width = Width - Rail - 20;
        y = DrawFilters(canvas, x, y, width); var taken = DrawCards(new(x, y), new(width + 4, min.Y + height - y - (held is null ? 8 : 52)), held is not null);
        if (held is not null) DrawReturn(canvas, min, size, held);
        Kit.EndPanel();
        // On arrival, and coming back from the hall for the next part, the player wants to look round first and not to read about whatever is in focus.
        if (held is not null) _known = Focus.Shown ? _held : 0; else { if (Focus.Current != _known) _known = 0; _held = Focus.Current; if (!_arrived && Focus.On && _held != 0) { _arrived = true; _known = _held; } }
        Reading = Hovered is not null && held is null && _known == 0; if (Reading && Hovered is { } part) DrawDetails(part, min.X + Width + 10, Focus.Where is { } on ? on.Min.Y + 60 : ImGui.GetIO().MousePos.Y);
        return taken;
    }

    private void Refresh()
    {
        if (_shown == Query) return;
        _shelf = Catalogue.Find(_parts, Query with { Tag = null, Size = null });
        _tags = Query.Category is null && Query.Search.Length == 0 ? [] : Catalogue.Tags(_shelf);
        if (Query.Tag is not null && !_tags.Contains(Query.Tag)) Query = Query with { Tag = null };
        _found = Catalogue.Find(_parts, Query); _shown = Query; _toTop = true;
    }

    private void DrawRail(Canvas canvas, Vector2 min, float height)
    {
        canvas.Fill(min + Vector2.One, new(min.X + Rail, min.Y + height - 1), Theme.Color(new Vector4(.018f, .028f, .05f, .55f)), Theme.Rounding,
            ImDrawFlags.RoundCornersLeft);
        float step = Math.Min(48, (height - 12) / (Categories.Length + 1)); bool searching = Query.Search.Length > 0;
        for (int i = -1; i < Categories.Length; i++)
        {
            PartCategory? category = i < 0 ? null : Categories[i]; var glyph = category is { } c ? HangarGlyphs.Of(c) : Glyph.All;
            string name = category is { } n ? PartFacts.Name(n) : "Every part";
            var at = new Vector2(min.X + 4, min.Y + 6 + (i + 1) * step); bool on = !searching && Query.Category == category;
            if (Kit.Hit("category" + i, at, new(Rail - 8, step - 4), out _, out float glow, name, minor: true))
                Query = Query with { Category = category, Search = "", Tag = null };
            if (on)
            {
                canvas.Fill(at, at + new Vector2(Rail - 8, step - 4), Theme.Color(new Vector4(.17f, .235f, .315f, 1)), 4);
                canvas.Fill(new(min.X + 1, at.Y + 6), new(min.X + 3.5f, at.Y + step - 10), Theme.Color(Theme.Accent), 1);
            }
            else if (glow > 0) canvas.Fill(at, at + new Vector2(Rail - 8, step - 4), Theme.Color(Theme.Raised, glow * .8f), 4);
            HangarGlyphs.Draw(canvas, glyph, at + new Vector2(Rail - 8, step - 4) / 2, 9, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, on ? 1 : glow)), 1.4f);
        }
    }

    private float DrawFilters(Canvas canvas, float x, float y, float width)
    {
        string search = Query.Search; ImGui.SetCursorScreenPos(new(x, y)); ImGui.SetNextItemWidth(width);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(30, (32 - ImGui.GetFontSize()) / 2)); const string asked = "Search the shelf";
        if (Kit.Field("##search", ref search, 60, width, asked, $"Search {_parts.Count} parts", ready: _focus)) { Query = Query with { Search = search, Category = null, Tag = null }; if (Focus.On) Enter(); }
        if (_focus && Focus.On) { Focus.Want("##search"); Typing.Open(ImGui.GetItemID(), asked, "", 60); }
        _focus = false;
        ImGui.PopStyleVar(); HangarGlyphs.Draw(canvas, Glyph.Search, new(x + 16, y + 16), 6, Theme.Color(Theme.Dim));
        if (search.Length > 0)
        {
            ImGui.SetNextItemAllowOverlap();
            if (Kit.Hit("clear", new(x + width - 28, y + 4), new(24, 24), out _, out float glow, "Clear")) Query = Query with { Search = "" };
            Icons.Draw(canvas, Icon.Close, new(x + width - 16, y + 16), 5, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, glow)));
        }
        y += 42; string title = Query.Search.Length > 0 ? "Found" : Query.Category is { } c ? PartFacts.Name(c) : "Every part";
        float end = canvas.Text(Fonts.Strong, new(x, y + 8), title, Theme.Color(Theme.Text), new(0, .5f));
        canvas.Text(Fonts.Small, new(end + 8, y + 9), _found.Count.ToString(), Theme.Color(Theme.Dim), new(0, .5f));
        string sort = "By " + Query.Sort.ToString().ToLowerInvariant(); float wide = Fonts.Small.Width(sort) + 18;
        if (Kit.Hit("sort", new(x + width - wide, y - 3), new(wide, 22), out _, out float hot, "Change the order"))
            Query = Query with { Sort = (PartSort)(((int)Query.Sort + 1) % 4) };
        var ink = Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, hot)); canvas.Text(Fonts.Small, new(x + width - 14, y + 8), sort, ink, new(1, .5f));
        HangarGlyphs.Draw(canvas, Glyph.Down, new(x + width - 6, y + 8), 5, ink);
        y += 24; ImGui.SetCursorScreenPos(new(x, y)); int chosen = Kit.Segmented("size", Sizes, Query.Size is { } s ? (int)s + 1 : 0, width, 26);
        var size = chosen == 0 ? null : (PartSize?)(chosen - 1);
        if (size != Query.Size) Query = Query with { Size = size };
        y += 33; if (_tags.Count > 1) y = DrawTags(canvas, x, y, width); return y + 2;
    }

    private float DrawTags(Canvas canvas, float x, float y, float width)
    {
        float at = x; int rows = 1;
        foreach (string tag in _tags)
        {
            float w = Fonts.Small.Width(tag) + 18; if (at + w > x + width) { if (++rows > 2) break; at = x; y += 26; }
            var min = new Vector2(at, y);
            bool on = Query.Tag == tag;
            if (Kit.Hit("tag" + tag, min, new(w, 22), out _, out float glow)) Query = Query with { Tag = on ? null : tag };
            canvas.Fill(min, min + new Vector2(w, 22), Theme.Color(on ? new Vector4(.45f, .31f, .14f, 1)
                : Theme.Mix(new(.085f, .122f, .175f, .9f), new(.15f, .21f, .29f, 1), glow)), 11);
            canvas.Outline(min, min + new Vector2(w, 22), Theme.Color(on ? Theme.Accent : Theme.Line), 11);
            canvas.Text(Fonts.Small, min + new Vector2(w / 2, 11), tag, Theme.Color(on ? Theme.Text : Theme.Mix(Theme.Dim, Theme.Text, glow)),
                new(.5f, .5f));
            at += w + 5;
        }
        return y + 28;
    }

    private PartDefinition? DrawCards(Vector2 min, Vector2 size, bool busy)
    {
        ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("cards", size);
        ImGui.PopStyleVar(); Focus.Region();
        if (_toTop) { ImGui.SetScrollY(0); _toTop = false; }
        var canvas = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); float width = (size.X - 10 - Gap) / 2; PartDefinition? taken = null;
        for (int i = 0; i < _found.Count; i++)
        {
            var at = origin + new Vector2(i % 2 * (width + Gap), i / 2 * (CardHeight + Gap)); // A row more than can be seen, so that there is something to step on to.
            if (at.Y > min.Y + size.Y + CardHeight + Gap || at.Y + CardHeight * 2 + Gap < min.Y) continue;
            _cards[_found[i].Id] = at + new Vector2(width, CardHeight) / 2;
            if (Card(canvas, _found[i], at, new(width, CardHeight), busy)) taken = _found[i];
        }
        if (_found.Count == 0)
        {
            canvas.Text(Fonts.Body, min + new Vector2(size.X / 2, 60), "Nothing on the shelf fits that", Theme.Color(Theme.Dim), new(.5f, .5f));
            ImGui.SetCursorScreenPos(min + new Vector2(size.X / 2 - 60, 80));
            if (Kit.Button("Show all", new(120, 30))) Query = new(Sort: Query.Sort);
        }
        ImGui.SetCursorScreenPos(origin + new Vector2(0, (_found.Count + 1) / 2 * (CardHeight + Gap))); ImGui.Dummy(new(1, 1)); ImGui.EndChild(); return taken;
    }

    private bool Card(Canvas canvas, PartDefinition part, Vector2 min, Vector2 size, bool busy)
    {
        var (available, _) = request.Allows(part); ImGui.PushID(part.Id); ImGui.SetCursorScreenPos(min); ImGui.InvisibleButton("part", size);
        bool hovered = ImGui.IsItemHovered(), taken = ImGui.IsItemActivated();
        if (Focus.Item("card-" + part.Id, ImGui.GetItemID(), min, size) is { On: true } focus) { hovered = true; taken |= focus.Pressed; }
        ImGui.PopID();
        float glow = Kit.Hover(hovered && !busy); if (hovered) { Hovered = part; if (available) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); }
        var max = min + size; float strength = available ? 1 : .45f;
        canvas.Gradient(min, max, Theme.Mix(new(.10f, .142f, .205f, .85f), new(.17f, .235f, .32f, 1), glow),
            Theme.Mix(new(.062f, .092f, .14f, .85f), new(.10f, .145f, .205f, 1), glow), 5);
        canvas.Outline(min, max, Theme.Color(Theme.Mix(Theme.Line, Theme.Accent, glow * .8f)), 5);
        var middle = new Vector2(min.X + size.X / 2, min.Y + 41);
        float half = 36 + glow * 2;
        if (pictures[part] is var image and not 0)
            canvas.Image(image, middle - new Vector2(half), middle + new Vector2(half), Theme.Color(new Vector4(1, 1, 1, strength)));
        if (!PartDimensions.IsSurfacePart(part))
            canvas.Text(Fonts.Label, min + new Vector2(7, 11), part.Top == part.Bottom ? part.Top.ToString() : $"{part.Top}/{part.Bottom}",
                Theme.Color(Theme.Dim, strength), new(0, .5f));
        if (!available) HangarGlyphs.Draw(canvas, Glyph.Lock, new(max.X - 13, min.Y + 13), 6, Theme.Color(Theme.Warning, .9f));
        canvas.Text(Fonts.Small, new(min.X + 7, min.Y + 84), Fonts.Small.Fit(part.Name, size.X - 12), Theme.Color(Theme.Text, strength), new(0, .5f));
        canvas.Text(Fonts.Label, new(min.X + 7, min.Y + 98), Fonts.Label.Fit(PartFacts.KeyFigure(part), size.X - 12),
            Theme.Color(Theme.Accent, strength * .9f), new(0, .5f));
        canvas.Text(Fonts.Label, new(min.X + 7, min.Y + 111), Format.Mass(PartFacts.WetMass(part)), Theme.Color(Theme.Dim, strength), new(0, .5f));
        canvas.Text(Fonts.Label, new(max.X - 7, min.Y + 111), PartFacts.Money(part.Cost), Theme.Color(Theme.Dim, strength), new(1, .5f));
        if (taken && !available) { services.Audio.PlayUi(Audio.UiSound.Error); return false; }
        return taken;
    }

    /// <summary>While something is in the hand the whole shelf takes it back.</summary>
    private void DrawReturn(Canvas canvas, Vector2 min, Vector2 size, HeldBranch held)
    {
        bool over = Kit.Inside(ImGui.GetIO().MousePos, min, min + size);
        float glow = Kit.Ease(ImGui.GetID("return"), over); var color = held.Before is null ? Theme.Accent : Theme.Danger; var max = min + size;
        canvas.Outline(min, max, Theme.Color(color, .25f + glow * .5f), Theme.Rounding, 1 + glow); var top = new Vector2(min.X + 1, max.Y - 46);
        canvas.Fill(top, max - Vector2.One, Theme.Color(new Vector4(.02f, .03f, .05f, .93f)), Theme.Rounding, ImDrawFlags.RoundCornersBottom);
        canvas.Fill(top, max - Vector2.One, Theme.Color(color, .10f + glow * .16f), Theme.Rounding, ImDrawFlags.RoundCornersBottom);
        string text = Focus.Shown ? held.Before is null ? $"{PadGlyphs.Of(PadButton.East)} puts it back" : $"{services.Keys.NameOf(GameAction.HangarDelete)} throws it away"
            : held.Before is null ? "Drop here to put it back" : "Drop here to throw it away";
        float width = Fonts.Strong.Width(text) + 24, x = min.X + (size.X - width) / 2, y = max.Y - 23;
        HangarGlyphs.Draw(canvas, Glyph.Bin, new(x + 7, y), 7, Theme.Color(color));
        canvas.Text(Fonts.Strong, new(x + 24, y), text, Theme.Color(Theme.Text), new(0, .5f));
    }

    private void DrawDetails(PartDefinition part, float left, float pointer)
    {
        var canvas = Canvas.Foreground; const float width = 348, pad = 16; var (available, why) = request.Allows(part);
        var about = Fonts.Small.Wrap(part.Description ?? "", width - pad * 2); var rows = PartFacts.Details(part);
        var values = rows.Select(r => Fonts.Small.Wrap(r.Value, width - pad * 2 - 96)).ToArray();
        var reason = available ? [] : Fonts.Small.Wrap(why ?? "Not available yet", width - pad * 2 - 22);
        float height = 118 + about.Count * 17 + 12 + values.Sum(v => v.Count * 16 + 4) + 34 + (reason.Count > 0 ? reason.Count * 17 + 14 : 0), y =
            Math.Clamp(pointer - 70, 60, ImGui.GetIO().DisplaySize.Y - height - 8);
        var min = new Vector2(left, y); var max = min + new Vector2(width, height);
        canvas.Fill(min, max, Theme.Color(new Vector4(.03f, .046f, .075f, .97f)), 6); canvas.Outline(min, max, Theme.Color(Theme.Line with { W = .32f }), 6);
        if (pictures[part] is var image and not 0) canvas.Image(image, min + new Vector2(8, 8), min + new Vector2(108, 108));
        float x = min.X + 116; var name = Fonts.Number.Wrap(part.Name, width - 116 - pad); y = min.Y + 28;
        foreach (string line in name) { canvas.Text(Fonts.Number, new(x, y), line, Theme.Color(Theme.Text), new(0, .5f)); y += 23; }
        canvas.Text(Fonts.Small, new(x, y), part.Manufacturer ?? "", Theme.Color(Theme.Dim), new(0, .5f));
        canvas.Text(Fonts.Strong, new(x, y + 19), PartFacts.KeyFigure(part), Theme.Color(Theme.Accent), new(0, .5f));
        y = min.Y + 116;
        foreach (string line in about)
        {
            canvas.Text(Fonts.Small, new(min.X + pad, y + 7), line, Theme.Color(Theme.Text, .85f), new(0, .5f)); y += 17;
        }
        y += 6; canvas.Rule(new(min.X + pad, y), width - pad * 2, Theme.Color(Theme.Line)); y += 6;
        for (int i = 0; i < rows.Count; i++)
        {
            canvas.Text(Fonts.Small, new(min.X + pad, y + 9), rows[i].Label, Theme.Color(Theme.Dim), new(0, .5f));
            foreach (string line in values[i])
            {
                canvas.Text(Fonts.Small, new(min.X + pad + 96, y + 9), line, Theme.Color(Theme.Text), new(0, .5f)); y += 16;
            }
            y += 4;
        }
        y += 16; canvas.Text(Fonts.Small, new(min.X + pad, y), "Cost", Theme.Color(Theme.Dim), new(0, .5f));
        canvas.Text(Fonts.Strong, new(min.X + pad + 96, y), PartFacts.Money(part.Cost), Theme.Color(Theme.Text), new(0, .5f)); y += 18;
        if (reason.Count == 0) return;
        HangarGlyphs.Draw(canvas, Glyph.Lock, new(min.X + pad + 6, y + 8), 6, Theme.Color(Theme.Warning));
        foreach (string line in reason)
        {
            canvas.Text(Fonts.Small, new(min.X + pad + 22, y + 8), line, Theme.Color(Theme.Warning), new(0, .5f)); y += 17;
        }
    }
}
