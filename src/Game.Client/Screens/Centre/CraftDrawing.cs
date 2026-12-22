using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Engine.Core;
using Game.Client.Ui;
using Game.Client.Visuals;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Screens.Centre;

/// <summary>A craft as the drawing office sees it: the true outline of every part from the side.</summary>
internal sealed class CraftDrawing
{
    private const int Slices = 26;
    private static readonly ConcurrentDictionary<PartDefinition, Vec3d[]> Vertices = new();
    private static readonly ConditionalWeakTable<CraftLoadout, CraftDrawing> Known = [];
    private readonly record struct Piece(Vector2[] Outline, PartKind Kind, double Depth);
    private readonly Piece[] _pieces;
    /// <summary>Extent in metres: x across, y up.</summary>
    internal Vector2 Low { get; }
    internal Vector2 High { get; }

    internal static CraftDrawing Of(CraftLoadout craft) => Known.GetValue(craft, c => new(c));

    private CraftDrawing(CraftLoadout craft)
    {
        _pieces = craft.Parts.Select(Trace).Where(p => p.Outline.Length > 2).OrderBy(p => p.Depth).ToArray();
        Vector2 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (var piece in _pieces) foreach (var p in piece.Outline) { low = Vector2.Min(low, p); high = Vector2.Max(high, p); }
        (Low, High) = _pieces.Length > 0 ? (low, high) : (new(-1), new(1));
    }

    /// <summary>Cuts a part into slices from bottom to top and joins their edges, which keeps waists and bells that a convex outline would lose.</summary>
    private static Piece Trace(InstalledPart part)
    {
        var model = Vertices.GetOrAdd(part.Definition,
            d => PartModels.Create(d).Flatten(0).Sections.SelectMany(s => s.Mesh.Positions).Select(v => new Vec3d(v.X, v.Y, v.Z)).ToArray());
        if (model.Length == 0) return new([], part.Definition.Kind, 0);
        var points = new Vector2[model.Length];
        for (int i = 0; i < model.Length; i++)
        {
            Vec3d p = part.Pose.Position + part.Pose.Orientation.Rotate(model[i]); points[i] = new((float)p.X, (float)p.Y);
        }
        float bottom = points.Min(p => p.Y), top = points.Max(p => p.Y), step = Math.Max(1e-4f, (top - bottom) / Slices);
        Span<float> left = stackalloc float[Slices + 1], right = stackalloc float[Slices + 1];
        left.Fill(float.MaxValue); right.Fill(float.MinValue);
        foreach (var p in points)
        {
            int s = Math.Clamp((int)MathF.Round((p.Y - bottom) / step), 0, Slices); left[s] = Math.Min(left[s], p.X);
            right[s] = Math.Max(right[s], p.X);
        }
        var outline = new List<Vector2>();
        for (int s = 0; s <= Slices; s++) if (right[s] >= left[s]) outline.Add(new(right[s], bottom + s * step));
        for (int s = Slices; s >= 0; s--) if (right[s] >= left[s]) outline.Add(new(left[s], bottom + s * step));
        return new(Simplify(outline), part.Definition.Kind, part.Pose.Position.Z);
    }
    private static Vector2[] Simplify(List<Vector2> way)
    {
        for (int i = way.Count - 1; i >= 0 && way.Count > 3; i--)
        {
            Vector2 a = way[(i + way.Count - 1) % way.Count], p = way[i], b = way[(i + 1) % way.Count];
            var span = b - a; float length = span.Length();
            float off = length < 1e-5f ? 0 : Math.Abs((p.X - a.X) * span.Y - (p.Y - a.Y) * span.X) / length;
            if (off < .004f || (p - a).LengthSquared() < 1e-8f) way.RemoveAt(i);
        }
        return [.. way];
    }

    /// <summary>Draws the craft standing in a box, as large as it fits; returns pixels per metre and where the ground is.</summary>
    internal (float Scale, Vector2 Foot) Draw(Canvas canvas, Vector2 min, Vector2 max, Vector4 line, float weight = 1, float fill = .1f,
        float most = float.MaxValue)
    {
        var size = max - min; var extent = Vector2.Max(High - Low, new(.1f));
        float scale = Math.Min(most, Math.Min(size.X / extent.X, size.Y / extent.Y));
        var foot = new Vector2((min.X + max.X) / 2 - (Low.X + High.X) / 2 * scale, max.Y + Low.Y * scale);
        uint ink = Theme.Color(line);
        Span<Vector2> room = stackalloc Vector2[2 * Slices + 2];
        foreach (var piece in _pieces)
        {
            var p = room[..piece.Outline.Length];
            for (int i = 0; i < p.Length; i++) p[i] = foot + new Vector2(piece.Outline[i].X, -piece.Outline[i].Y) * scale;
            bool hot = piece.Kind is PartKind.Engine or PartKind.SolidBooster;
            if (fill > 0) canvas.FillShape(p, Theme.Color(new Vector4(line.X, line.Y, line.Z, hot ? fill * 2.4f : fill)));
            canvas.Path(p, ink, weight, true);
        }
        return (scale, foot with { Y = max.Y });
    }
}

/// <summary>Blueprint paper: what the engineers draw on.</summary>
internal static class Blueprint
{
    internal static readonly Vector4 Line = new(.72f, .87f, 1, 1), Faint = new(.45f, .66f, .9f, .16f), Dim = new(.55f, .74f, .93f, .85f);

    internal static void Sheet(Canvas canvas, Vector2 min, Vector2 max, float grid = 22)
    {
        canvas.Fill(min + new Vector2(3, 5), max + new Vector2(3, 5), Theme.Color(new Vector4(0, 0, 0, .25f)), 3);
        canvas.Gradient(min, max, new(.052f, .135f, .25f, 1), new(.038f, .1f, .195f, 1), 2);
        for (int i = 1; min.X + i * grid < max.X; i++)
            canvas.Fill(new(min.X + i * grid, min.Y), new(min.X + i * grid + 1, max.Y), Theme.Color(Faint, i % 5 == 0 ? 1 : .5f));
        for (int i = 1; min.Y + i * grid < max.Y; i++)
            canvas.Fill(new(min.X, min.Y + i * grid), new(max.X, min.Y + i * grid + 1), Theme.Color(Faint, i % 5 == 0 ? 1 : .5f));
        canvas.Outline(min + new Vector2(8), max - new Vector2(8), Theme.Color(Line, .28f), 0);
    }
    /// <summary>A measure with end ticks, the way heights are written on drawings.</summary>
    internal static void Measure(Canvas canvas, Vector2 from, Vector2 to, string text)
    {
        uint ink = Theme.Color(Dim, .8f); canvas.Line(from, to, ink, 1); var along = Vector2.Normalize(to - from);
        var across = new Vector2(-along.Y, along.X) * 5; canvas.Line(from - across, from + across, ink, 1);
        canvas.Line(to - across, to + across, ink, 1);
        var c = (from + to) / 2; float w = Fonts.Small.Width(text) / 2 + 5;
        canvas.Fill(c - new Vector2(w, 9), c + new Vector2(w, 9), Theme.Color(new Vector4(.045f, .118f, .222f, 1)));
        canvas.Text(Fonts.Small, c, text, Theme.Color(Line), new(.5f, .5f));
    }
}
