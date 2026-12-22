using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Client.Visuals;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>The line drawn around a part when something points at it.</summary>
internal static class PartOutline
{
    private const int Directions = 220;
    private static readonly ConcurrentDictionary<PartDefinition, Vec3d[]> Known = new();

    /// <summary>Works a part out ahead of time; going through its model takes longer than a frame should.</summary>
    internal static void Prepare(PartDefinition part) => Known.GetOrAdd(part, Corners);

    /// <summary>Outline on the screen, in order; empty when part of it is behind the viewer.</summary>
    internal static Vector2[] Of(PlacedPart part, in HangarLens lens)
    {
        var corners = Known.GetOrAdd(part.Part, Corners); var points = new Vector2[corners.Length];
        for (int i = 0; i < corners.Length; i++) if (!lens.TryProject(part.ToHall(corners[i]), out points[i])) return [];
        return Hull(points);
    }

    /// <summary>The vertices of the model that stick out furthest, which is all an outline can touch.</summary>
    private static Vec3d[] Corners(PartDefinition part)
    {
        var vertices = PartModels.Create(part).Flatten(0).Sections.SelectMany(s => s.Mesh.Positions).ToArray(); var chosen = new HashSet<Vector3>();
        for (int i = 0; i < Directions; i++)
        {
            float y = 1 - 2 * (i + .5f) / Directions, r = MathF.Sqrt(1 - y * y), a = i * 2.39996323f;
            var direction = new Vector3(MathF.Cos(a) * r, y, MathF.Sin(a) * r);
            float best = float.MinValue; Vector3 furthest = default;
            foreach (var v in vertices) { float d = Vector3.Dot(v, direction); if (d > best) { best = d; furthest = v; } }
            chosen.Add(furthest);
        }
        return chosen.Select(v => new Vec3d(v.X, v.Y, v.Z)).ToArray();
    }

    /// <summary>Convex hull in order around the edge (monotone chain).</summary>
    internal static Vector2[] Hull(IReadOnlyList<Vector2> points)
    {
        var sorted = points.OrderBy(p => p.X).ThenBy(p => p.Y).ToArray(); if (sorted.Length < 3) return sorted;
        var hull = new List<Vector2>(); Half(sorted); Array.Reverse(sorted); Half(sorted); return hull.ToArray();

        void Half(Vector2[] way)
        {
            int start = hull.Count;
            foreach (var p in way)
            {
                while (hull.Count >= start + 2 && Cross(hull[^1] - hull[^2], p - hull[^2]) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
    }
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}
