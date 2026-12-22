using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Flight;

/// <summary>Finds the part under the pointer from the envelopes the flight model uses, so it works for any model.</summary>
internal static class CraftPicker
{
    /// <summary>Box around a part in its own axes. Tiny parts get a little padding to be clickable at all.</summary>
    internal static (Vec3d Min, Vec3d Max) Envelope(PartDefinition part, bool opened)
    {
        double height = PartDimensions.Height(part), r = PartDimensions.Radius(part); const double pad = .06;
        if (PartRules.MountOf(part) == PartMount.Stack || part.Kind is PartKind.Tank or PartKind.Engine or PartKind.SolidBooster)
            return (new(-r, 0, -r), new(r, height, r));
        if (part.Kind == PartKind.RadialDecoupler) return (new(-.05, 0, -r * .5), new(.3, height, r * .5));
        double depth = opened ? PartDimensions.Depth(part) : PartDimensions.FoldedDepth(part), side = part.Fin is null ? Math.Max(r * .6, .12) : .08;
        return (new(-pad, -pad, -side - pad), new(depth + pad, height + pad, side + pad));
    }
    private static bool Opened(CraftLoadout craft, InstalledPart part) => craft.Status[part.Index].Phase == PartPhase.Deployed;

    /// <summary>Nearest part hit by a ray given in craft axes, or null.</summary>
    internal static InstalledPart? Pick(CraftLoadout craft, in Vec3d origin, in Vec3d direction)
    {
        InstalledPart? best = null; double nearest = double.PositiveInfinity;
        foreach (var part in craft.Parts)
        {
            var turn = part.Pose.Orientation.Conjugate();
            Vec3d o = turn.Rotate(origin - part.Pose.Position), d = turn.Rotate(direction);
            var (min, max) = Envelope(part.Definition, Opened(craft, part));
            bool round = min.X < -.2 && max.X > .2; double hit = round ? Cylinder(o, d, max.X, max.Y) : Box(o, d, min, max);
            // Something stuck to a tank should win over the tank behind it even when both envelopes start at the skin.
            if (!round) hit -= .02; if (hit < nearest) { nearest = hit; best = part; }
        }
        return best;
    }

    private static double Box(in Vec3d o, in Vec3d d, in Vec3d min, in Vec3d max)
    {
        double near = 0, far = double.PositiveInfinity;
        void Slab(double from, double along, double low, double high)
        {
            if (Math.Abs(along) < 1e-12) { if (from < low || from > high) far = -1; return; }
            double a = (low - from) / along, b = (high - from) / along; near = Math.Max(near, Math.Min(a, b)); far = Math.Min(far, Math.Max(a, b));
        }
        Slab(o.X, d.X, min.X, max.X); Slab(o.Y, d.Y, min.Y, max.Y); Slab(o.Z, d.Z, min.Z, max.Z); return near <= far ? near : double.PositiveInfinity;
    }

    /// <summary>Distance to a closed cylinder standing on y = 0.</summary>
    private static double Cylinder(in Vec3d o, in Vec3d d, double radius, double height)
    {
        double a = d.X * d.X + d.Z * d.Z, b = o.X * d.X + o.Z * d.Z, c = o.X * o.X + o.Z * o.Z - radius * radius, near = 0, far = double.PositiveInfinity;
        if (a < 1e-12) { if (c > 0) return double.PositiveInfinity; }
        else
        {
            double square = b * b - a * c; if (square < 0) return double.PositiveInfinity; double root = Math.Sqrt(square);
            near = Math.Max(0, (-b - root) / a); far = (-b + root) / a;
        }
        if (Math.Abs(d.Y) < 1e-12) { if (o.Y < 0 || o.Y > height) return double.PositiveInfinity; }
        else { double low = -o.Y / d.Y, high = (height - o.Y) / d.Y; near = Math.Max(near, Math.Min(low, high)); far = Math.Min(far, Math.Max(low, high)); }
        return near <= far ? near : double.PositiveInfinity;
    }

    /// <summary>Middle of a part in craft axes.</summary>
    internal static Vec3d Middle(CraftLoadout craft, InstalledPart part)
    { var (min, max) = Envelope(part.Definition, Opened(craft, part)); return part.Pose.Position + part.Pose.Orientation.Rotate((min + max) * .5); }

    /// <summary>Points on the edge of a part's envelope in craft axes; their convex hull on screen is its outline.</summary>
    internal static void Rim(CraftLoadout craft, InstalledPart part, List<Vec3d> into)
    {
        into.Clear(); var (min, max) = Envelope(part.Definition, Opened(craft, part)); var pose = part.Pose;
        bool round = min.X < -.2 && max.X > .2; int n = round ? 20 : 4;
        for (int i = 0; i < n; i++)
        {
            double angle = i * 2 * Math.PI / n, x = round ? Math.Cos(angle) * max.X : i is 0 or 3 ? min.X : max.X, z = round ? Math.Sin(angle) * max.X
                : i < 2 ? min.Z : max.Z;
            foreach (double y in (ReadOnlySpan<double>)[min.Y, max.Y])
            {
                double shrink = round ? PartDimensions.SkinRadius(part.Definition, y) / max.X : 1;
                into.Add(pose.Position + pose.Orientation.Rotate(new Vec3d(x * shrink, y, z * shrink)));
            }
        }
    }

    /// <summary>Convex hull, counter-clockwise on a y-up plane (monotone chain).</summary>
    internal static Vector2[] Hull(List<Vector2> points)
    {
        points.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y)); if (points.Count < 3) return points.ToArray();
        static float Turn(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        var hull = new Vector2[points.Count * 2]; int k = 0;
        for (int i = 0; i < points.Count; i++) { while (k >= 2 && Turn(hull[k - 2], hull[k - 1], points[i]) <= 0) k--; hull[k++] = points[i]; }
        for (int i = points.Count - 2, floor = k + 1; i >= 0; i--)
        {
            while (k >= floor && Turn(hull[k - 2], hull[k - 1], points[i]) <= 0) k--; hull[k++] = points[i];
        }
        return hull[..Math.Max(1, k - 1)];
    }
}
