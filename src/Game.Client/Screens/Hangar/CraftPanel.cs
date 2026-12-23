using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client.Pads;
using Game.Client.Ui;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens.Hangar;

/// <summary>Right edge: what the craft can do, the order in which it comes apart, and what is wrong with it.</summary>
internal sealed class CraftPanel(HangarBench bench, PartPictures pictures, IPartSource parts, IReadOnlyList<Ground> grounds)
{
    internal const float Width = 300;
    private const float Pad = 14, Cell = 38;
    internal const string TakeOut = "Take out what is missing";
    private static readonly string[] Airs = ["Vacuum", "Sea level"];

    private (CraftDesign Design, Ground Ground, bool Vacuum, CraftFigures? Figures)? _known; private bool _vacuum = true, _places;
    private (CraftAssembly Craft, Ground Ground, bool Vacuum, CraftFigures Figures)? _foreseen;
    private string? _part; private int? _stage; private Vector2 _grabbed; private bool _dragging; private readonly List<StageCard> _cards = [];

    internal Ground Ground { get; set; } = grounds[0];
    /// <summary>Part whose picture or problem the pointer is on, for lighting it up in the hall.</summary>
    internal string? Hovered { get; private set; }
    internal bool Dragging => _dragging;
    /// <summary>Where the stages lie on the screen, top one first.</summary>
    internal IReadOnlyList<StageCard> Cards => _cards;
    /// <summary>Asked to look at a part.</summary>
    internal Action<string>? Show { get; set; }
    internal HangarRequest Request { get; init; } = new();

    internal CraftFigures? Figures
    {
        get
        {
            var design = bench.Editor.Design;
            if (_known is { } k && ReferenceEquals(k.Design, design) && k.Ground == Ground && k.Vacuum == _vacuum) return k.Figures;
            var figures = bench.Editor.Compiled.Assembly is { } craft ? CraftFigures.Of(craft, Ground, _vacuum) : null;
            _known = (design, Ground, _vacuum, figures);
            return figures;
        }
    }

    /// <summary>The same with the held part put down where it is aimed; null when there is nothing to foresee.</summary>
    internal CraftFigures? Would
    {
        get
        {
            if (bench.ForeseenCraft is not { } craft) return null;
            if (_foreseen is not { } k || k.Craft != craft || k.Ground != Ground || k.Vacuum != _vacuum) _foreseen = k = (craft, Ground, _vacuum, CraftFigures.Of(craft, Ground, _vacuum));
            return k.Figures;
        }
    }

    /// <param name="most">How far down it may reach. It ends where it has nothing more to say, and leaves the rest to the hall.</param>
    internal void Draw(Vector2 min, float most, string? lit)
    {
        float wanted = _dragging ? most : Math.Min(most, _head + 26 + 20 + bench.Editor.Stages.Sum(s => StageHeight(s.Count, Width - Pad * 2) + 8) + (bench.Editor.Stages.Count == 0 ? 20 : 0) + NotesHeight(Width - Pad * 2, most) + 8);
        _tall = _tall == 0 ? wanted : _tall + (wanted - _tall) * (1 - MathF.Exp(-ImGui.GetIO().DeltaTime * 14)); if (Math.Abs(_tall - wanted) < 1) _tall = wanted; float height = MathF.Round(Math.Min(most, _tall)); _area = (min, new(Width, height));
        Hovered = null; var canvas = Kit.BeginPanel("craft", min, new(Width, height)); float x = min.X + Pad, width = Width - Pad * 2, bottom = min.Y + height;
        float y = DrawTotals(canvas, x, min.Y + 12, width); _head = y - min.Y; float notes = NotesHeight(width, most); DrawStages(canvas, x, y, width, bottom - notes - 8, lit);
        if (notes > 0) DrawNotes(canvas, x, bottom - notes, width, notes - 8);
        Kit.EndPanel(); _placesAt = new(min.X + Pad, min.Y + 152); if (_dragging) DrawDragged();
    }

    private float _head = 166, _tall; private (Vector2 Min, Vector2 Size) _area;
    internal bool Contains(Vector2 at) => Kit.Inside(at, _area.Min, _area.Min + _area.Size);

    // ---- with a pad ----------------------------------------------------------

    private int? _carry; private Vector2 _carryAt, _placesAt;
    /// <summary>A part or a stage is on its way through the list, one place at a time.</summary>
    internal bool Carrying => _carry is not null;
    internal bool Choosing => _places;

    /// <summary>Where the thing that is carried could go, from the top of the list down. A place of its own lies between two stages.</summary>
    private List<StageDrop> Stops()
    {
        var stops = new List<StageDrop>(); void Between(int before) { if (_stage is not { } own || before != own && before != own + 1) stops.Add(new(before, true)); }
        foreach (var card in _cards) { Between(card.Index + 1); if (_part is not null || card.Index == _stage) stops.Add(new(card.Index, false)); }
        Between(0); return stops;
    }
    private void Carry(string? part, int? stage)
    {
        if (bench.Held is not null) return;
        (_part, _stage, _dragging) = (part, stage, true); int from = stage ?? bench.Editor.Stages.ToList().FindIndex(s => s.Contains(part!)); _carry = Math.Max(0, Stops().IndexOf(new(from, false)));
    }
    /// <summary>Takes every button while something is being carried.</summary>
    internal bool PadDown(PadPress press)
    {
        if (_places && press is { Button: PadButton.East, Repeat: false }) { _places = false; return true; }
        if (_places && press.Layer == PadLayer.None) { Focus.Take(press); return true; }
        if (_carry is not { } at) return _places;
        var stops = Stops();
        switch (press.Button)
        {
            case PadButton.Up: _carry = Math.Max(0, at - 1); break;
            case PadButton.Down: _carry = Math.Min(stops.Count - 1, at + 1); break;
            case PadButton.South when !press.Repeat && at < stops.Count:
                var drop = stops[at]; string? part = _part; int? stage = _stage; Dismiss(); if (part is not null) { Focus.Want("item-" + part); bench.Edit(e => drop.Apply(e, part)); }
                else if (stage is { } moved && drop.Between) { Focus.Want("stage" + (drop.Index > moved ? drop.Index - 1 : drop.Index)); bench.Edit(e => drop.Apply(e, moved) ?? new(true)); }
                break;
            case PadButton.East when !press.Repeat: Dismiss(); break;
        }
        return true;
    }

    // ---- totals ------------------------------------------------------------

    private float DrawTotals(Canvas canvas, float x, float y, float width)
    {
        var stats = bench.Editor.Stats; var next = bench.Foreseen; var figures = Figures;
        canvas.Label(new(x, y + 2), "Delta-v", Theme.Color(Theme.Dim)); ImGui.SetCursorScreenPos(new(x + width - 150, y - 2));
        _vacuum = Kit.Segmented("air", Airs, _vacuum ? 0 : 1, 150, 24) == 0;
        string total = figures is null ? "0" : figures.DeltaV.ToString("N0", CultureInfo.InvariantCulture);
        float end = canvas.Text(Fonts.Big, new(x, y + 39), total, Theme.Color(Theme.Text), new(0, .5f));
        canvas.Text(Fonts.Small, new(end + 6, y + 44), "m/s", Theme.Color(Theme.Dim), new(0, .5f));
        if (stats is not null && Would is { } would)
            Change(canvas, new(x + width, y + 41), would.DeltaV - (figures?.DeltaV ?? 0));
        y += 64; float cell = width / 4;
        void Figure(int i, string label, string value, double change, Func<double, string> say)
        {
            var at = new Vector2(x + cell * i, y); canvas.Label(at, label, Theme.Color(Theme.Faint));
            canvas.Text(Fonts.Strong, at + new Vector2(0, 20), value, Theme.Color(Theme.Text), new(0, .5f));
            if (next is not null && Math.Abs(change) >= .05)
                canvas.Text(Fonts.Label, at + new Vector2(0, 36), (change > 0 ? "+" : "−") + say(Math.Abs(change)), Theme.Color(Theme.Accent),
                    new(0, .5f));
        }
        Figure(0, "Mass", stats is null ? "0" : Format.Mass(stats.MassKg), (next?.MassKg ?? 0) - (stats?.MassKg ?? 0), Format.Mass);
        Figure(1, "Height", stats is null ? "0" : PartFacts.Metres(stats.HeightMeters), (next?.HeightMeters ?? 0) - (stats?.HeightMeters ?? 0),
            PartFacts.Metres);
        Figure(2, "Parts", bench.Placed.Count.ToString(CultureInfo.InvariantCulture), (next?.PartCount ?? 0) - (stats?.PartCount ?? 0),
            PartFacts.Money);
        Figure(3, "Cost", stats is null ? "0" : PartFacts.Money(Request.CostOf(stats)), Request.CostOf(next) - Request.CostOf(stats),
            PartFacts.Money);
        y += 48; canvas.Rule(new(x, y), width, Theme.Color(Theme.Line)); y += 9;
        // Thrust against weight wherever it is meant to stand.
        string place = Ground.Name;
        float wide = Fonts.Strong.Width(place) + 24;
        bool open = Kit.Hit("place", new(x - 4, y), new(wide + 6, 26), out _, out float glow, "Choose where it lifts off");
        if (open) _places = !_places;
        canvas.Text(Fonts.Strong, new(x, y + 13), place, Theme.Color(Theme.Mix(Theme.Accent, Theme.Text, glow)), new(0, .5f));
        HangarGlyphs.Draw(canvas, Glyph.Down, new(x + wide - 12, y + 13), 5, Theme.Color(Theme.Accent));
        double twr = figures?.LaunchTwr ?? 0;
        float right = x + width;
        canvas.Text(Fonts.Number, new(right, y + 13), twr.ToString("0.00", CultureInfo.InvariantCulture), Theme.Color(TwrColor(twr)), new(1, .5f));
        canvas.Text(Fonts.Small, new(right - 46, y + 13), "Thrust to weight", Theme.Color(Theme.Dim), new(1, .5f)); y += 28;
        var flown = figures?.Manner; var wouldFly = next is null ? flown : Would?.Manner;
        if (Ground.HasAir && (flown ?? wouldFly) is { } manner)
        {
            canvas.Text(Fonts.Small, new(x, y + 7), "In the air", Theme.Color(Theme.Dim), new(0, .5f));
            static Vector4 Tone(AscentManner m) => m switch { AscentManner.Steady => Theme.Good, AscentManner.Steered => Theme.Text, _ => Theme.Warning };
            float now = right;
            if (flown is not null && wouldFly is { } then && then != manner)
            {
                // What the part in the hand would make of it.
                canvas.Text(Fonts.Strong, new(right, y + 7), CraftFigures.Words(then), Theme.Color(Tone(then)), new(1, .5f));
                now -= Fonts.Strong.Width(CraftFigures.Words(then)) + 20; var tip = new Vector2(now + 14, y + 7); uint ink = Theme.Color(Theme.Dim);
                canvas.Line(tip - new Vector2(9, 0), tip, ink, 1.4f);
                canvas.Path([tip - new Vector2(4, 3.5f), tip, tip - new Vector2(4, -3.5f)], ink, 1.4f);
            }
            canvas.Text(Fonts.Strong, new(now, y + 7), CraftFigures.Words(manner), Theme.Color(now < right ? Theme.Dim : Tone(manner)), new(1, .5f));
            y += 20;
        }
        return y + 8;
    }

    /// <summary>What placing the held part would do to the delta-v.</summary>
    private static void Change(Canvas canvas, Vector2 at, double by)
    {
        if (Math.Abs(by) < .5) return;
        canvas.Text(Fonts.Number, at, (by > 0 ? "+" : "−") + Math.Abs(by).ToString("N0", CultureInfo.InvariantCulture),
            Theme.Color(by > 0 ? Theme.Good : Theme.Danger), new(1, .5f));
    }
    private static Vector4 TwrColor(double twr) => twr <= 0 ? Theme.Faint : twr < 1 ? Theme.Danger : twr < 1.15 ? Theme.Warning : Theme.Text;

    /// <summary>Drawn after all else, because it lies in front.</summary>
    internal void DrawPlaces()
    {
        if (!_places) return; var min = _placesAt; const float width = Width - Pad * 2; Focus.Scope("places", true);
        float height = Math.Min(grounds.Count * 28 + 12, 300); ImGui.SetNextWindowFocus();
        var canvas = Kit.BeginPanel("places", min, new(width, height), front: true, scroll: grounds.Count * 28 + 12 > 300);
        canvas.Fill(min, min + new Vector2(width, height), Theme.Color(new Vector4(.035f, .055f, .09f, .97f)), Theme.Rounding);
        canvas.Outline(min, min + new Vector2(width, height), Theme.Color(Theme.Line with { W = .35f }), Theme.Rounding);
        ImGui.SetCursorPos(new(6, 6)); var origin = ImGui.GetCursorScreenPos();
        for (int i = 0; i < grounds.Count; i++)
        {
            var at = origin + new Vector2(0, i * 28); var g = grounds[i];
            if (Kit.Hit(g.Name, at, new(width - 12, 27), out _, out float glow)) { Ground = g; _places = false; }
            if (glow > 0) canvas.Fill(at, at + new Vector2(width - 12, 27), Theme.Color(Theme.Raised, glow), 4);
            canvas.Text(Fonts.Strong, at + new Vector2(10, 13), g.Name, Theme.Color(g == Ground ? Theme.Accent : Theme.Text), new(0, .5f));
            canvas.Text(Fonts.Small, at + new Vector2(width - 24, 13), $"{g.Gravity:0.00} m/s²{(g.HasAir ? ", air" : "")}", Theme.Color(Theme.Dim),
                new(1, .5f));
        }
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !Kit.Inside(ImGui.GetIO().MousePos, min - new Vector2(0, 32), min
            + new Vector2(width, height)))
            _places = false;
        Kit.EndPanel();
    }
    /// <summary>Closes the list of places; true when it was open.</summary>
    internal bool Dismiss() { bool was = _places || _dragging; _places = _dragging = false; _carry = null; _part = null; _stage = null; return was; }
    internal bool Covers(Vector2 at, Vector2 min) => _places && Kit.Inside(at, new(min.X, min.Y + 150), new(min.X + Width, min.Y + 460));

    // ---- stages --------------------------------------------------------------

    private void DrawStages(Canvas canvas, float x, float y, float width, float bottom, string? lit)
    {
        var editor = bench.Editor; var stages = editor.Stages; Kit.Caption(canvas, new(x, y + 6), width - 92, "Stages");
        bool own = editor.Design.Stages is not null;
        if (own && HangarGlyphs.Button("auto", Glyph.Undo, new(x + width - 54, y - 2), 24, "Back to automatic staging"))
            bench.Edit(e => e.AutoStage());
        else if (!own && stages.Count > 0) canvas.Text(Fonts.Small, new(x + width - 30, y + 10), "Automatic", Theme.Color(Theme.Faint), new(1, .5f));
        if (HangarGlyphs.Button("add", Glyph.Plus, new(x + width - 24, y - 2), 24, "Add a stage at the end", enabled: stages.Count > 0))
            bench.Edit(e => e.SetStages([.. e.Stages, []]));
        // Either button may have changed how many there are.
        stages = editor.Stages; y += 26; if (bottom - y < 40) return;
        ImGui.SetCursorScreenPos(new(x - 4, y)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("stages", new(width + 12, bottom - y)); ImGui.PopStyleVar(); Focus.Region();
        var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos() + new Vector2(4, 4); float at = origin.Y; _cards.Clear();
        if (stages.Count == 0)
        {
            list.Text(Fonts.Small, origin + new Vector2(0, 10), "Engines, separators and parachutes line up here", Theme.Color(Theme.Faint),
                new(0, .5f));
        }
        var drop = _dragging && (Carrying || ImGui.GetIO().MousePos.X > x - 60) ? _drop : null;
        for (int i = stages.Count - 1; i >= 0; i--)
        {
            float card = StageHeight(stages[i].Count, width); _cards.Add(new(i, at, at + card));
            DrawStage(list, i, stages[i], new(origin.X, at), new(width, card), lit, drop); at += card + 8;
        }
        if (drop is { Between: true } gap)
        {
            float line = _cards.FirstOrDefault(c => c.Index == gap.Index) is { Bottom: > 0 } above ? above.Bottom + 4 : _cards.Count > 0
                ? _cards[0].Top - 4 : at;
            list.Fill(new(origin.X, line - 1.5f), new(origin.X + width, line + 1.5f), Theme.Color(Theme.Accent), 1.5f); _carryAt = new(origin.X + width - 40, line);
        }
        else if (drop is { } join && _cards.FirstOrDefault(c => c.Index == join.Index) is { Bottom: > 0 } into) _carryAt = new(origin.X + width - 40, (into.Top + into.Bottom) / 2);
        // Scroll while something is held near either end.
        if (_dragging)
        {
            float pointer = Carrying ? _carryAt.Y : ImGui.GetIO().MousePos.Y;
            if (pointer < y + 24) ImGui.SetScrollY(ImGui.GetScrollY() - 6);
            else if (pointer > bottom - 24) ImGui.SetScrollY(ImGui.GetScrollY() + 6);
        }
        ImGui.SetCursorScreenPos(new(origin.X, at)); ImGui.Dummy(new(1, 1)); ImGui.EndChild(); FollowDrag(x);
    }
    private static int Columns(float width) => (int)((width - 14) / (Cell + 4));
    private static float StageHeight(int count, float width) => 30 + Math.Max(1, (count + Columns(width) - 1) / Columns(width)) * (Cell + 4) + 4;

    private void DrawStage(Canvas canvas, int index, IReadOnlyList<string> items, Vector2 min, Vector2 size, string? lit, StageDrop? drop)
    {
        ImGui.PushID(index); var max = min + size;
        bool target = drop is { Between: false } into && into.Index == index, moving = _dragging && _stage == index;
        float strength = moving ? .4f : 1;
        ImGui.SetCursorScreenPos(min); ImGui.InvisibleButton("head", new(size.X - 30, 28));
        bool over = ImGui.IsItemHovered();
        if (over) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNS);
        if (ImGui.IsItemActivated()) { _stage = index; _part = null; _grabbed = ImGui.GetIO().MousePos; }
        if (Focus.Item("stage" + index, ImGui.GetItemID(), min, new(size.X - 30, 28), tip: "Move this stage") is { On: true } focus) { over = true; if (focus.Pressed) Carry(null, index); }
        float glow = Kit.Hover(over && !_dragging);
        canvas.Fill(min, max, Theme.Color(Theme.Mix(new(.075f, .108f, .158f, .8f), new(.11f, .155f, .22f, .95f), glow), strength), 5);
        canvas.Outline(min, max, Theme.Color(target ? Theme.Accent : Theme.Line, strength), 5, target ? 2 : 1);
        if (bench.Editor.StageNumber(index) is { } number)
            canvas.Text(Fonts.Strong, min + new Vector2(14, 15), number.ToString(CultureInfo.InvariantCulture),
                Theme.Color(index == 0 ? Theme.Accent : Theme.Text, strength), new(.5f, .5f));
        // The button takes the place of the burn time while the pointer is there, so the row stays readable.
        bool near = !_dragging && (Kit.Inside(ImGui.GetIO().MousePos, min, max) || Focus.Where is { } w && Kit.Inside(w.Min + w.Size / 2, min, max)), removes = near || items.Count == 0;
        float right = max.X - 10, marks = min.X + 26;
        if (Figures?.Stages.FirstOrDefault(s => s.Index == index) is { DeltaV: > .5 } f)
        {
            string burn = f.BurnSeconds >= 99.5 ? $"{(int)f.BurnSeconds / 60}:{(int)f.BurnSeconds % 60:00}" : $"{f.BurnSeconds:0} s";
            if (!removes) canvas.Text(Fonts.Small, new(right, min.Y + 15), burn, Theme.Color(Theme.Dim, strength), new(1, .5f));
            canvas.Text(Fonts.Strong, new(right - 44, min.Y + 15), f.Twr.ToString("0.00", CultureInfo.InvariantCulture),
                Theme.Color(index == 0 ? TwrColor(f.Twr) : Theme.Text, strength), new(1, .5f));
            canvas.Label(new(right - 44 - 32, min.Y + 11), "TWR", Theme.Color(Theme.Faint, strength), new(1, 0));
            string speed = Format.DeltaV(f.DeltaV); float start = right - 44 - 62 - Fonts.Strong.Width(speed);
            canvas.Text(Fonts.Strong, new(start, min.Y + 15), speed, Theme.Color(Theme.Text, strength), new(0, .5f)); right = start - 4;
        }
        var acts = Acts(items);
        float end = StageMarks.Draw(canvas, acts, new(marks, min.Y + 15), right, Theme.Color(Theme.Text, strength), Theme.Color(Theme.Dim, strength));
        if (Figures?.Stages.Any(s => s.Index == index && s.DeltaV > .5) != true)
            canvas.Text(Fonts.Small, new(acts.Count == 0 ? marks : end + 6, min.Y + 15), StageMarks.Name(acts), Theme.Color(Theme.Dim, strength), new(0, .5f));
        if (removes && bench.Editor.Stages.Count > 1)
        {
            string tip = items.Count == 0 ? "Remove this stage" : index == 0 ? "Fire together with the stage above" : "Fire together with the stage below";
            if (Kit.Hit("merge", new(max.X - 26, min.Y + 4), new(22, 22), out _, out float hot, tip)) Merge(index);
            HangarGlyphs.Draw(canvas, items.Count == 0 ? Glyph.Bin : Glyph.Merge, new(max.X - 15, min.Y + 15), 5.5f,
                Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, hot), strength), 1.3f);
        }
        if (items.Count == 0)
            canvas.Text(Fonts.Small, new((min.X + max.X) / 2, min.Y + 30 + Cell / 2), Focus.Shown ? "Nothing yet" : "Drag something here", Theme.Color(Theme.Faint), new(.5f, .5f));
        for (int i = 0; i < items.Count; i++)
            DrawItem(canvas, items[i], min + new Vector2(8 + i % Columns(size.X) * (Cell + 4), 30 + i / Columns(size.X) * (Cell + 4)), lit, strength);
        ImGui.PopID();
    }

    private void DrawItem(Canvas canvas, string id, Vector2 min, string? lit, float strength)
    {
        var node = bench.Editor.Design.Find(id); var part = node is null ? null : parts.Find(node.Part);
        if (part is null) return;
        var max = min + new Vector2(Cell);
        if (_dragging && _part == id) strength = .3f;
        ImGui.SetCursorScreenPos(min); ImGui.PushID(id); ImGui.InvisibleButton("item", new(Cell)); uint item = ImGui.GetItemID(); ImGui.PopID();
        bool over = ImGui.IsItemHovered();
        if (ImGui.IsItemActivated()) { _part = id; _stage = null; _grabbed = ImGui.GetIO().MousePos; }
        if (Focus.Item("item-" + id, item, min, new(Cell), tip: _dragging ? null : part.Name) is { On: true } focus) { over = true; if (focus.Pressed) Carry(id, null); }
        if (over)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); Hovered = id;
            if (!_dragging && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) Kit.Tooltip(PartFacts.KeyFigure(part), part.Name);
        }
        float glow = Kit.Hover(over || lit == id);
        canvas.Fill(min, max, Theme.Color(Theme.Mix(new(.03f, .045f, .075f, .75f), new(.16f, .22f, .3f, 1), glow), strength), 4);
        canvas.Outline(min, max, Theme.Color(Theme.Mix(Theme.Line, Theme.Accent, glow), strength), 4);
        if (pictures[part] is var image and not 0) canvas.Image(image, min + Vector2.One, max - Vector2.One, Theme.Color(new Vector4(1, 1, 1, strength)));
        int copies = Copies(id);
        if (copies < 2) return;
        string count = "×" + copies.ToString(CultureInfo.InvariantCulture);
        float wide = Fonts.Label.Width(count) + 6;
        canvas.Fill(max - new Vector2(wide, 13), max, Theme.Color(new Vector4(.02f, .03f, .05f, .9f), strength), 3);
        canvas.Text(Fonts.Label, max - new Vector2(3, 6), count, Theme.Color(Theme.Accent, strength), new(1, .5f));
    }
    private int Copies(string node) { int n = 0; foreach (var p in bench.Placed) if (p.Node == node) n++; return n; }

    private IReadOnlyList<StageMark> Acts(IReadOnlyList<string> items) => StageMarks.Of(items
        .Select(id => (Part: bench.Editor.Design.Find(id) is { } node ? parts.Find(node.Part) : null, Copies: Copies(id)))
        .Where(i => i.Part is not null).Select(i => (i.Part!, i.Copies)));

    private void Merge(int index) => bench.Edit(e =>
    {
        var stages = e.Stages.Select(s => s.ToList()).ToList(); int into = index == 0 ? 1 : index - 1; stages[into].AddRange(stages[index]);
        stages.RemoveAt(index);
        return e.SetStages(stages);
    });

    private StageDrop? _drop;
    private void FollowDrag(float left)
    {
        if (_part is null && _stage is null) { _drop = null; return; }
        if (_carry is { } at) { var stops = Stops(); _drop = at < stops.Count ? stops[at] : null; return; }
        var io = ImGui.GetIO();
        if (!_dragging && Vector2.Distance(io.MousePos, _grabbed) > 4) _dragging = true;
        bool here = io.MousePos.X > left - 60; _drop = _dragging && here ? StageDrop.Find(_cards, io.MousePos.Y, _part is not null) : null;
        if (io.MouseDown[0]) return;
        if (_dragging && _drop is { } drop)
        {
            if (_part is { } part) bench.Edit(e => drop.Apply(e, part));
            else if (_stage is { } stage && !(drop.Index == stage || drop.Index == stage + 1)) bench.Edit(e => drop.Apply(e, stage) ?? new(true));
        }
        else if (!_dragging && _part is { } clicked) Show?.Invoke(clicked);
        _dragging = false; _part = null; _stage = null; _drop = null;
    }

    private void DrawDragged()
    {
        var canvas = Canvas.Foreground; var at = Carrying ? _carryAt : ImGui.GetIO().MousePos; var half = new Vector2(Cell / 2 + 2);
        if (_part is { } id && bench.Editor.Design.Find(id) is { } node && parts.Find(node.Part) is { } part)
        {
            canvas.Fill(at - half, at + half, Theme.Color(new Vector4(.16f, .22f, .3f, .95f)), 5);
            canvas.Outline(at - half, at + half, Theme.Color(Theme.Accent), 5, 1.5f);
            if (pictures[part] is var image and not 0) canvas.Image(image, at - half, at + half);
        }
        else if (_stage is { } stage)
        {
            canvas.Fill(at - new Vector2(44, 13), at + new Vector2(44, 13), Theme.Color(new Vector4(.16f, .22f, .3f, .95f)), 5);
            canvas.Outline(at - new Vector2(44, 13), at + new Vector2(44, 13), Theme.Color(Theme.Accent), 5, 1.5f);
            canvas.Text(Fonts.Strong, at, bench.Editor.StageNumber(stage) is { } number ? $"Stage {number}" : "Empty stage", Theme.Color(Theme.Text),
                new(.5f, .5f));
        }
    }

    // ---- problems --------------------------------------------------------------

    /// <summary>An empty floor is a beginning rather than a mistake.</summary>
    private IReadOnlyList<DesignIssue> Notes => bench.Editor.Design.Parts.Count == 0 ? [] : bench.Editor.Issues.OrderByDescending(i => i.Severity).ToArray();
    private static IReadOnlyList<string> Lines(DesignIssue issue, float width) => Fonts.Small.Wrap(issue.Message, width - 24);
    private float NotesHeight(float width, float height)
    {
        var notes = Notes;
        if (notes.Count == 0) return 0;
        float sum = bench.Editor.Missing.Count > 0 ? 74 : 36;
        foreach (var n in notes) sum += Lines(n, width).Count * 16 + 9;
        return Math.Min(sum, height * .30f);
    }

    private void DrawNotes(Canvas canvas, float x, float y, float width, float height)
    {
        var notes = Notes;
        bool grave = notes.Any(n => n.Severity == IssueSeverity.Error);
        Kit.Caption(canvas, new(x, y + 4), width, grave ? "Cannot fly yet" : notes.Any(n => n.Severity == IssueSeverity.Warning) ? "Worth a look"
            : "Good to know", grave ? Theme.Danger : null);
        ImGui.SetCursorScreenPos(new(x - 4, y + 20)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("notes", new(width + 12, height - 20)); ImGui.PopStyleVar(); Focus.Region(); var list = Canvas.Window;
        var at = ImGui.GetCursorScreenPos() + new Vector2(4, 0);
        if (bench.Editor.Missing.Count > 0)
        {
            ImGui.SetCursorScreenPos(at); if (Kit.Button(TakeOut, new(width, 30), tip: "What is not installed comes off the craft, and the rest closes up where the ends fit")) bench.TakeOutMissing();
            at.Y += 38;
        }
        for (int i = 0; i < notes.Count; i++)
        {
            var note = notes[i]; var lines = Lines(note, width);
            float tall = lines.Count * 16 + 6;
            var color = note.Severity switch { IssueSeverity.Error => Theme.Danger, IssueSeverity.Warning => Theme.Warning, _ => Theme.Radial };
            bool clicked = Kit.Hit("note" + i, at - new Vector2(4, 0), new(width + 4, tall), out bool over, out float glow, minor: true);
            if (over && note.PartId is not null) { Hovered = note.PartId; if (clicked) Show?.Invoke(note.PartId); }
            if (glow > 0 && note.PartId is not null) list.Fill(at - new Vector2(4, 0), at + new Vector2(width, tall), Theme.Color(Theme.Raised, glow * .7f), 4);
            if (note.Severity == IssueSeverity.Info)
            {
                list.Ring(at + new Vector2(7, 11), 5, Theme.Color(color), 1.3f); list.Disc(at + new Vector2(7, 11), 1.6f, Theme.Color(color));
            }
            else Icons.Draw(list, Icon.Warning, at + new Vector2(7, 11), 6.5f, Theme.Color(color), 1.3f);
            for (int l = 0; l < lines.Count; l++)
                list.Text(Fonts.Small, at + new Vector2(20, 11 + l * 16), lines[l], Theme.Color(Theme.Mix(Theme.Text, Vector4.One, glow), .92f),
                    new(0, .5f));
            at.Y += tall + 3;
        }
        ImGui.SetCursorScreenPos(at); ImGui.Dummy(new(1, 1)); ImGui.EndChild();
    }
}
