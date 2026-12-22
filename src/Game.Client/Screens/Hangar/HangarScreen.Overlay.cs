using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Client.Ui;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens.Hangar;

// Marks drawn over the hall: lit joints, the reason something does not fit, names, balance.
internal sealed partial class HangarScreen
{
    private const int RingPoints = 28;
    private double _time; private (string? Node, double Since) _resting;
    internal bool ShowMass { get; set; }
    internal bool ShowThrust { get; set; }
    internal bool ShowPressure { get; set; }

    private void DrawOverlay()
    {
        _time += _seconds; var canvas = Canvas.Background; var lens = Bench.Lens; if (Overlays.Any) return;
        var screen = _services.Ui.Size; DrawHints(new(Middle(screen), screen.Y - Margin - StripHeight - 20));
        if (_view.Highlight is { } node && Bench.Held is null) DrawOutline(canvas, lens, node); DrawBalance(canvas, lens);
        if (Bench.Held is not null) { DrawPorts(canvas, lens); DrawVerdict(canvas); } else DrawName(canvas);
    }

    /// <summary>A line around every copy of a part.</summary>
    private void DrawOutline(Canvas canvas, in HangarLens lens, string node)
    {
        foreach (var part in Bench.Placed)
        {
            if (part.Node != node) continue;
            var line = PartOutline.Of(part, lens); if (line.Length < 3) continue;
            canvas.Path(line, Theme.Color(Theme.Accent, .25f), 5, true); canvas.Path(line, Theme.Color(Theme.Accent, .95f), 1.6f, true);
        }
    }

    // ---- joints --------------------------------------------------------------

    private void DrawPorts(Canvas canvas, in HangarLens lens)
    {
        var snap = Bench.Snap; float breath = .5f + .5f * MathF.Sin((float)_time * 4);
        foreach (var port in Bench.Ports)
        {
            bool here = snap.Where is { } w && w.Parent == port.Node && w.At == port.Socket && (snap.Instance is null || snap.Instance == port.Instance);
            if (port.Refusal is not null && !here) { Ring(canvas, lens, port, Theme.Faint, .35f, 1.2f); continue; }
            var color = port.Refusal is not null ? Theme.Danger : here ? Theme.Mix(Theme.Good, Vector4.One, .35f) : Theme.Good;
            Ring(canvas, lens, port, color, here ? 1 : .62f + .2f * breath, here ? 3 : 2.2f);
            if (!here && port.Refusal is null) Pointer(canvas, lens, port, breath);
        }
    }

    private static void Ring(Canvas canvas, in HangarLens lens, SnapPort port, Vector4 color, float strength, float weight)
    {
        Span<Vector2> points = stackalloc Vector2[RingPoints];
        Vec3d n = port.Outward, u = Vec3d.Cross(n, Math.Abs(n.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized(), v = Vec3d.Cross(n, u);
        for (int i = 0; i < RingPoints; i++)
        {
            double a = i * Math.Tau / RingPoints;
            if (!lens.TryProject(port.Position + (u * Math.Cos(a) + v * Math.Sin(a)) * port.Radius, out points[i])) return;
        }
        canvas.FillConvex(points, Theme.Color(color, strength * .16f)); canvas.Path(points, Theme.Color(color, strength * .22f), weight * 3.5f, true);
        canvas.Path(points, Theme.Color(color, strength), weight, true);
    }

    /// <summary>A chevron just outside a joint, because a ring seen edge-on is only a line.</summary>
    private static void Pointer(Canvas canvas, in HangarLens lens, SnapPort port, float breath)
    {
        if (!lens.TryProject(port.Position, out var at) || !lens.TryProject(port.Position + port.Outward * .2, out var out1)) return;
        var way = out1 - at; if (way.LengthSquared() < .5f) return;
        way = Vector2.Normalize(way); var side = new Vector2(-way.Y, way.X); var tip = at + way * (13 + breath * 4);
        canvas.Path([tip + (side - way) * 6, tip, tip - (side + way) * 6], Theme.Color(Theme.Good, .9f), 2.2f);
    }

    // ---- words at the pointer --------------------------------------------------

    /// <summary>Why it does not go there, or exactly where it will sit.</summary>
    private void DrawVerdict(Canvas canvas)
    {
        var at = _services.Ui.Pointer; if (Covered(at)) return;
        if (Bench.Snap.Refusal is { } why) { Tag(canvas, at, Fonts.Small.Wrap(why, 280), Theme.Danger, Icon.Warning); return; }
        if (Bench.Snap.Where is not { At: DesignSocket.Side, Parent: not null } where) return;
        if (Bench.Editor.Design.Find(where.Parent) is { } on && _services.Parts.Find(on.Part)?.Kind == PartKind.RadialDecoupler) return;
        string text = string.Create(CultureInfo.InvariantCulture,
            $"{where.Angle:0}°, {where.Height:0.0#} m up{(where.Symmetry > 1 ? $", ×{where.Symmetry}" : "")}");
        Tag(canvas, at, [text], Theme.Good, null);
    }

    private static void Tag(Canvas canvas, Vector2 pointer, IReadOnlyList<string> lines, Vector4 color, Icon? icon)
    {
        float left = icon is null ? 10 : 30, width = lines.Max(l => Fonts.Small.Width(l)) + left + 10, height = lines.Count * 17 + 11;
        var min = pointer + new Vector2(20, 22); var screen = ImGui.GetIO().DisplaySize;
        if (min.X + width > screen.X - CraftPanel.Width - 20) min.X = pointer.X - width - 16;
        if (min.Y + height > screen.Y - 112) min.Y = pointer.Y - height - 16;
        var max = min + new Vector2(width, height); canvas.Fill(min, max, Theme.Color(new Vector4(.03f, .046f, .075f, .94f)), 4);
        canvas.Outline(min, max, Theme.Color(color, .7f), 4);
        if (icon is { } symbol) Icons.Draw(canvas, symbol, min + new Vector2(16, height / 2), 7, Theme.Color(color), 1.4f);
        for (int i = 0; i < lines.Count; i++) canvas.Text(Fonts.Small, min + new Vector2(left, 14 + i * 17), lines[i], Theme.Color(Theme.Text), new(0, .5f));
    }

    /// <summary>Name of the part under a resting pointer, and how much would come with it.</summary>
    private void DrawName(Canvas canvas)
    {
        string? node = Bench.Hovered; if (_resting.Node != node) _resting = (node, _time);
        if (node is null || _menu is not null || _time - _resting.Since < .25 || Bench.Editor.Design.Find(node) is not { } placed
            || _services.Parts.Find(placed.Part) is not { } part)
            return;
        int more = Bench.Editor.Design.Branch(node).Count - 1;
        float opacity = (float)Math.Min(1, (_time - _resting.Since - .25) * 8); var at = _services.Ui.Pointer + new Vector2(20, 22);
        string detail = PartFacts.KeyFigure(part) + (more > 0 ? $", carries {more} more" : "");
        var size = new Vector2(Math.Max(Fonts.Strong.Width(part.Name), Fonts.Small.Width(detail)) + 22, 46);
        if (at.X + size.X > _services.Ui.Size.X - CraftPanel.Width - 20) at.X -= size.X + 34;
        canvas.Fill(at, at + size, Theme.Color(new Vector4(.03f, .046f, .075f, .9f), opacity), 4);
        canvas.Outline(at, at + size, Theme.Color(Theme.Line, opacity), 4);
        canvas.Text(Fonts.Strong, at + new Vector2(11, 15), part.Name, Theme.Color(Theme.Text, opacity), new(0, .5f));
        canvas.Text(Fonts.Small, at + new Vector2(11, 32), detail, Theme.Color(Theme.Dim, opacity), new(0, .5f));
    }

    // ---- balance -----------------------------------------------------------------

    private void DrawBalance(Canvas canvas, in HangarLens lens)
    {
        if (!(ShowMass || ShowThrust || ShowPressure) || Bench.Editor.Stats is not { } stats) return;
        Vec3d lift = Vec3d.UnitY * Bench.Lift; float edge = float.MaxValue;
        // Labels stand clear of the craft on its right-hand side.
        if (lens.TryProject(stats.CenterOfMass + lift, out var centre))
            edge = centre.X + (float)((Bench.RadiusOfCraft + .35) * lens.UnitsPerMetre(stats.CenterOfMass + lift));
        void Label(Vector2 at, string text, Vector4 color, float aside = 0)
        {
            float x = Math.Max(edge, at.X + 26); canvas.Line(at + new Vector2(13, 0), new(x - 6, at.Y + aside), Theme.Color(color, .55f), 1.2f);
            canvas.TextOver(Fonts.Strong, new(x, at.Y + aside), text, Theme.Color(color), new(0, .5f));
        }
        if (ShowThrust && CraftFigures.LiftOff(Bench.Editor.Compiled) is { } thrust && lens.TryProject(thrust.At + lift, out var from))
        {
            // Backwards along the push, the way the exhaust goes.
            if (lens.TryProject(thrust.At + lift - thrust.Push * Math.Max(.7, stats.HeightMeters * .07), out var to))
            {
                canvas.Line(from, to, Theme.Color(new Vector4(.03f, .04f, .06f, .8f)), 5);
                canvas.Line(from, to, Theme.Color(new Vector4(.93f, .42f, .95f, 1)), 2.5f);
                var way = Vector2.Normalize(to - from); var side = new Vector2(-way.Y, way.X);
                canvas.Triangle(to + way * 9, to + side * 6, to - side * 6, Theme.Color(new Vector4(.93f, .42f, .95f, 1)));
            }
            canvas.Disc(from, 6, Theme.Color(new Vector4(.93f, .42f, .95f, 1))); Label(from, "Thrust", new(.95f, .62f, .97f, 1));
        }
        if (ShowPressure && stats.CenterOfPressure is { } pressure && lens.TryProject(pressure + lift, out var drag))
        {
            canvas.Disc(drag, 9, Theme.Color(new Vector4(.03f, .04f, .06f, .8f))); canvas.Ring(drag, 8, Theme.Color(Theme.Radial), 2.5f);
            // On a well-balanced craft the two centres nearly coincide, and their names would too.
            float gap = ShowMass && lens.TryProject(stats.CenterOfMass + lift, out var beside) ? drag.Y - beside.Y : 99;
            canvas.Disc(drag, 2.5f, Theme.Color(Theme.Radial));
            Label(drag, "Pressure", Theme.Radial, Math.Abs(gap) >= 18 ? 0 : (gap < 0 ? -18 : 18) - gap);
        }
        if (ShowMass && lens.TryProject(stats.CenterOfMass + lift, out var mass))
        {
            HangarGlyphs.MassMark(canvas, mass, 10); Label(mass, "Mass", new(1, .84f, .4f, 1));
        }
    }
}
