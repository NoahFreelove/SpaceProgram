using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Audio;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>Research: the great drawing on the wall, from the firework to the last word.</summary>
internal sealed class ResearchRoom : Room
{
    private const float DetailWidth = 304, Across = 172, Down = 104; private static readonly Vector2 Node = new(134, 72);
    private readonly Dictionary<string, PartDefinition[]> _parts = []; private readonly TechDefinition[] _tech; private string? _selected,
        _fresh; private double _freshAge = 10; private Vector2 _pan, _to; private bool _placed, _dragging; private Vector2 _sheet;
    private DrawingAdvice? _advice;
    internal override Place Place => Place.Research;
    internal override string Host => "varga";
    internal override string? First => _selected is { } id ? "node" + id : null;

    internal ResearchRoom(SpaceCentreScreen centre) : base(centre)
    {
        _tech = Campaign.Content.Tech.Values.OrderBy(t => t.Column).ThenBy(t => t.Row).ToArray();
        foreach (var t in _tech) _parts[t.Id] = (t.Unlocks ?? []).SelectMany(Campaign.Content.Parts.Select).DistinctBy(p => p.Id).ToArray();
        _selected = Best()?.Id ?? _tech.FirstOrDefault()?.Id;
    }
    /// <summary>What a sensible person would look at first: what the next job needs, then the dearest thing affordable, or the cheapest that is not.</summary>
    private TechDefinition? Best() => (_advice = Campaign.NextDrawing())?.Tech
        ?? _tech.Where(t => Campaign.StatusOf(t) == TechStatus.Affordable).MaxBy(t => t.Cost)
        ?? _tech.Where(t => Campaign.StatusOf(t) == TechStatus.TooExpensive).MinBy(t => t.Cost);
    internal override void Update(double seconds) { _freshAge += seconds; _pan += (_to - _pan) * (float)Math.Min(1, seconds * 9); }

    private static Vector2 At(TechDefinition t) => new(30 + (float)t.Column * Across, 34 + ((float)t.Row - 1) * Down);

    internal override void Draw(Vector2 min, Vector2 size, double seconds)
    {
        (min, size) = WithHost(min, size); var sheet = new Vector2(size.X - DetailWidth - Gap, size.Y);
        DrawTree(min, sheet);
        if (_selected is { } id && Campaign.Content.Tech.TryGetValue(id, out var tech))
            DrawDetail(min + new Vector2(sheet.X + Gap, 0), new(DetailWidth, size.Y), tech);
    }

    private void DrawTree(Vector2 min, Vector2 size)
    {
        var canvas = Kit.BeginArea("tree", min, size); var max = min + size; Blueprint.Sheet(canvas, min, max);
        var extent = new Vector2(_tech.Max(t => At(t).X), _tech.Max(t => At(t).Y)) + Node + new Vector2(30, 34);
        var room = Vector2.Max(Vector2.Zero, extent - size);
        if (!_placed)
        {
            _placed = true;
            if (_selected is { } s) _to = At(Campaign.Content.Tech[s]) + Node / 2 - size / 2;
            _to = Vector2.Clamp(_to, Vector2.Zero, room); _pan = _to;
        }
        _sheet = size; var io = ImGui.GetIO(); var mouse = io.MousePos;
        bool over = Kit.Inside(mouse, min, max) && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows);
        if (over && io.MouseWheel != 0)
        {
            if (io.KeyShift || room.Y <= 1) _to.X -= io.MouseWheel * 110;
            else if (io.KeyCtrl) _to.Y -= io.MouseWheel * 70; else _to.X -= io.MouseWheel * 110;
        }
        if (over && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4)) _dragging = true;
        if (_dragging) { if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _dragging = false; else { _to -= io.MouseDelta; _pan = _to; } }
        _to = Vector2.Clamp(_to, Vector2.Zero, room);
        var centring = Vector2.Max(Vector2.Zero, (size - extent) / 2); var origin = min + centring - _pan;
        canvas.Clip(min + new Vector2(9), max - new Vector2(9));
        foreach (var t in _tech)
            foreach (string from in t.Requires ?? [])
                if (Campaign.Content.Tech.TryGetValue(from, out var before)) Wire(canvas, origin + At(before), origin + At(t), before, t);
        foreach (var t in _tech) DrawNode(canvas, origin + At(t), t); canvas.EndClip();
        // Where the drawing goes on, say so.
        if (_pan.X > 4)
            canvas.Triangle(new(min.X + 16, min.Y + size.Y / 2), new(min.X + 26, min.Y + size.Y / 2 - 9), new(min.X + 26, min.Y + size.Y / 2 + 9),
                Theme.Color(Blueprint.Line));
        if (_pan.X < room.X - 4)
            canvas.Triangle(new(max.X - 16, min.Y + size.Y / 2), new(max.X - 26, min.Y + size.Y / 2 - 9), new(max.X - 26, min.Y + size.Y / 2 + 9),
                Theme.Color(Blueprint.Line));
        Kit.EndPanel();
    }

    private void Wire(Canvas canvas, Vector2 from, Vector2 to, TechDefinition before, TechDefinition after)
    {
        bool done = Campaign.StatusOf(before) == TechStatus.Unlocked, both = done && Campaign.StatusOf(after) == TechStatus.Unlocked;
        Vector2 a = from + new Vector2(Node.X, Node.Y / 2), b = to + new Vector2(0, Node.Y / 2);
        float bend = b.X - 19; bool lit = _selected == after.Id;
        uint ink = Theme.Color(both ? Theme.Good with { W = .7f }
            : lit ? Theme.Accent : done ? Blueprint.Line with { W = .75f } : Blueprint.Dim with { W = .3f });
        float weight = both || lit ? 2 : 1.4f;
        if (a.Y == b.Y) { canvas.Line(a, b, ink, weight); return; } canvas.Path([a, new(bend, a.Y), new(bend, b.Y), b], ink, weight);
    }

    private void DrawNode(Canvas canvas, Vector2 min, TechDefinition t)
    {
        var status = Campaign.StatusOf(t);
        bool on = _selected == t.Id, mine = status == TechStatus.Unlocked, can = status == TechStatus.Affordable,
            locked = status == TechStatus.Locked;
        if (Kit.Pick("node" + t.Id, min, Node, out float glow) && !_dragging) { _selected = t.Id; Career.MarkSeen("tech." + t.Id); if (Focus.On) _to = At(t) + Node / 2 - _sheet / 2; }
        if (_fresh == t.Id && _freshAge < 1.6)
        {
            float f = (float)(_freshAge / 1.6); var grow = new Vector2(8 + 46 * MathF.Sqrt(f));
            canvas.Outline(min - grow, min + Node + grow, Theme.Color(Theme.Accent, (1 - f) * .9f), 6 + grow.X / 2, 2.4f);
            grow *= .5f;
            canvas.Outline(min - grow, min + Node + grow, Theme.Color(Theme.Good, 1 - f), 6 + grow.X / 2, 1.6f);
        }
        var max = min + Node;
        var fill = mine ? new Vector4(.075f, .25f, .25f, 1) : can ? new(.1f, .24f, .42f, 1) : new Vector4(.05f, .12f, .22f, 1);
        if (_fresh == t.Id) fill = Theme.Mix(fill, new(.9f, .95f, .8f, 1), (float)Math.Max(0, 1 - _freshAge / .7));
        canvas.Fill(min, max, Theme.Color(Theme.Mix(fill, new(.16f, .32f, .5f, 1), glow * .5f)), 4);
        canvas.Outline(min, max,
            Theme.Color(on ? Theme.Accent : mine ? Theme.Good with { W = .55f } : can ? Blueprint.Line : Blueprint.Dim with { W = .4f }), 4, on ? 2
            : 1);
        var ink = locked ? Blueprint.Dim with { W = .6f } : Blueprint.Line;
        var title = Fonts.Strong.Wrap(t.Name, Node.X - 20); bool two = title.Count > 1;
        if (two)
            for (int i = 0; i < 2; i++)
                canvas.Text(Fonts.Small, min + new Vector2(10, 14 + i * 14), Fonts.Small.Fit(title[i], Node.X - 16), Theme.Color(ink), new(0, .5f));
        else canvas.Text(Fonts.Strong, min + new Vector2(10, 18), title[0], Theme.Color(ink), new(0, .5f));
        var parts = _parts[t.Id].DistinctBy(p => p.Kind).Take(4).ToArray();
        for (int i = 0; i < parts.Length; i++)
            PartIcons.Draw(canvas, parts[i].Kind, new(min.X + 17 + i * 18, max.Y - 16), 6.5f, Theme.Color(ink with { W = ink.W * .8f }));
        if (_advice?.Tech.Id == t.Id) Marks.Draw(canvas, Mark.Flag, new(max.X - 12, min.Y + 12), 6, Theme.Color(Theme.Accent), 1.4f);
        if (mine) canvas.Path([new(max.X - 23, max.Y - 16), new(max.X - 18, max.Y - 11), new(max.X - 9, max.Y - 23)], Theme.Color(Theme.Good), 2);
        else
        {
            float w = Fonts.Strong.Width(Units.Count(t.Cost));
            canvas.Text(Fonts.Strong, new(max.X - 9, max.Y - 16), Units.Count(t.Cost), Theme.Color(can ? Marks.Science : ink), new(1, .5f));
            Marks.Draw(canvas, Mark.Science, new(max.X - 19 - w, max.Y - 16), 6, Theme.Color(can ? Marks.Science : ink), 1.1f);
        }
    }

    private void DrawDetail(Vector2 min, Vector2 size, TechDefinition t)
    {
        var canvas = Kit.BeginPanel("detail", min, size); var status = Campaign.StatusOf(t);
        float x = min.X + 18, y = min.Y + 20, width = size.X - 36, floor = min.Y + size.Y - 68;
        canvas.Label(new(x, y),
            status switch { TechStatus.Unlocked => "Ours", TechStatus.Affordable => "Ready to start", TechStatus.TooExpensive => "Next",
            _ => "Not yet" }, Theme.Color(status switch { TechStatus.Unlocked => Theme.Good, TechStatus.Affordable => Marks.Science,
            _ => Theme.Dim }));
        y += 18;
        foreach (string l in Fonts.Number.Wrap(t.Name, width)) { canvas.Text(Fonts.Number, new(x, y), l, Theme.Color(Theme.Text)); y += 25; }
        y = Paper.Write(canvas, Fonts.Body, new(x, y + 4), width, t.Description, Theme.Mix(Theme.Dim, Theme.Text, .4f), 20) + 10;
        if (_advice is { } advice && advice.Tech.Id == t.Id && status != TechStatus.Unlocked)
            y = Paper.Write(canvas, Fonts.Strong, new(x, y - 4), width, $"A step to the {advice.Craft}, for {advice.Mission.Title}.", Theme.Accent, 20) + 8;
        canvas.Rule(new(x, y), width, Theme.Color(Theme.Line)); y += 14;
        var parts = _parts[t.Id];
        canvas.Label(new(x, y), parts.Length == 1 ? "One new part" : $"{parts.Length} new parts", Theme.Color(Theme.Dim));
        y += 18; var origin = BeginScroll("parts" + t.Id, new(x - 6, y), new(width + 14, floor - y));
        var list = Canvas.Window;
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i]; var a = origin + new Vector2(0, i * 40);
            Kit.Hit("part" + p.Id, a, new(width + 6, 38), out _, out float glow, p.Description, true);
            ImGui.SetMouseCursor(ImGuiMouseCursor.Arrow);
            if (glow > 0) list.Fill(a, a + new Vector2(width + 6, 38), Theme.Color(Theme.Raised, glow * .8f), 4);
            PartIcons.Draw(list, p.Kind, a + new Vector2(18, 19), 9, Theme.Color(Blueprint.Line));
            list.Text(Fonts.Strong, a + new Vector2(38, 12), Fonts.Strong.Fit(p.Name, width - 40), Theme.Color(Theme.Text), new(0, .5f));
            list.Text(Fonts.Small, a + new Vector2(38, 28), Fonts.Small.Fit(FactOf(p), width - 40), Theme.Color(Theme.Dim), new(0, .5f));
        }
        EndScroll(origin, parts.Length * 40); canvas.Rule(new(x, floor + 6), width, Theme.Color(Theme.Line));
        ImGui.SetCursorScreenPos(new(x, floor + 16));
        switch (status)
        {
            case TechStatus.Unlocked:
                canvas.Text(Fonts.Body, new(x + width / 2, floor + 36), "In the catalogue", Theme.Color(Theme.Good), new(.5f, .5f));
                break;
            case TechStatus.Locked:
                var names = (t.Requires ?? []).Where(r => !Campaign.State.Tech.Contains(r)).Select(r => Campaign.Content.Tech[r].Name).ToArray();
                y = floor + 18;
                foreach (string l in Fonts.Small.Wrap("First: " + string.Join(", ", names), width).Take(2))
                {
                    canvas.Text(Fonts.Small, new(x, y), l, Theme.Color(Theme.Dim)); y += 17;
                }
                break;
            default:
                bool can = status == TechStatus.Affordable;
                if (Kit.Button(can ? $"Start work · {Units.Count(t.Cost)}"
                    : $"{Units.Count(Math.Ceiling(t.Cost - Campaign.State.Science))} science short", new(width, 38), ButtonKind.Primary, can))
                    Unlock(t);
                break;
        }
        Kit.EndPanel();
    }
    private void Unlock(TechDefinition t)
    {
        if (!Centre.Do(t.Name, () => Campaign.Unlock(t.Id))) return; _fresh = t.Id; _freshAge = 0; _advice = Campaign.NextDrawing(); Services.Audio.PlayUi(UiSound.Confirm);
    }

    /// <summary>The one number that matters about a part.</summary>
    internal static string FactOf(PartDefinition p)
    {
        string size = p.Bottom == p.Top ? $"{p.Bottom}" : $"{p.Top} to {p.Bottom}";
        string? fact = p.HasEngine ? $"{Units.Count(Math.Round(p.ThrustNewtons / 1000))} kN"
            : p.Kind == PartKind.Tank ? $"{Units.Mass(p.FuelKg)} of propellant"
            : p.Command is { } c ? c.Crew == 0 ? "remote control" : c.Crew == 1 ? "one seat" : $"{c.Crew} seats"
            : p.Solar is { } s ? $"{Units.Count(s.Watts)} W" : p.ChargeJoules > 0 ? $"{Units.Count(Math.Round(p.ChargeJoules / 1000))} kJ"
            : p.Antenna is { } a ? $"reaches {Units.Distance(a.RangeMeters)}"
            : p.Ablator is { } h ? $"{Units.Mass(h.MassKg)} of ablator"
            : p.Science is not null ? "instrument" : p.Parachute is not null ? "canopy" : null;
        return fact is null ? $"Size {size}" : $"Size {size}, {fact}";
    }
}
