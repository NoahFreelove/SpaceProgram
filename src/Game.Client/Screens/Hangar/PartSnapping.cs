using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>A place something could be stacked or hung: a free stack end, or the empty face of a side separator.</summary>
/// <param name="Refusal">Why what the player holds does not fit there; null when it does.</param>
internal sealed record SnapPort(string Node, string Instance, DesignSocket Socket, double Radius, Vec3d Position, Vec3d Outward, string? Refusal);

/// <summary>What the pointer currently means.</summary>
/// <param name="Where">Null when nothing is near enough.</param>
/// <param name="Refusal">Why it cannot go there; null when it can.</param>
/// <param name="Instance">Which copy of the parent the pointer is on.</param>
internal sealed record SnapResult(Placement? Where, string? Refusal, string? Instance)
{
    internal static readonly SnapResult Nothing = new(null, null, null);
    internal bool Fits => Where is not null && Refusal is null;
}

/// <summary>Turns a pointer position into a placement. Pure: everything it needs comes in as arguments.</summary>
internal static class PartSnapping
{
    internal const double AngleStep = 15, HeightStep = .1;

    /// <summary>Distance from a point to a segment.</summary>
    internal static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a; float square = ab.LengthSquared(); if (square < 1e-6f) return Vector2.Distance(p, a);
        return Vector2.Distance(p, a + ab * Math.Clamp(Vector2.Dot(p - a, ab) / square, 0, 1));
    }

    /// <summary>Nearest port to the pointer. The whole space the held stack would fill counts as the target, so aiming
    /// at the joint and aiming at where the part should end up both work.</summary>
    /// <param name="reach">Distance from a port to the middle of the held stack once it is joined there.</param>
    internal static (SnapPort? Port, float Distance) NearestPort(IReadOnlyList<SnapPort> ports, bool fitting, Func<SnapPort, double> reach,
        in HangarLens lens, Vector2 pointer)
    {
        SnapPort? best = null; float closest = float.PositiveInfinity;
        foreach (var port in ports)
        {
            if (port.Refusal is null != fitting || !lens.TryProject(port.Position, out var a)) continue;
            if (!lens.TryProject(port.Position + port.Outward * reach(port), out var b)) b = a;
            float distance = DistanceToSegment(pointer, a, b);
            if (distance < closest) (best, closest) = (port, distance);
        }
        return (best, closest);
    }

    /// <summary>Degrees around the parent, snapped to steps when asked.</summary>
    internal static double Angle(double degrees, bool snap)
    {
        double a = snap ? Math.Round(degrees / AngleStep) * AngleStep : Math.Round(degrees * 2) / 2;
        return ((a % 360) + 360) % 360;
    }

    /// <summary>Height of a side part's middle above its parent's bottom. Clicks into place flush with either end and
    /// at the middle, and otherwise moves in even steps.</summary>
    /// <param name="pull">How close, in metres, it must be to one of those to be drawn in.</param>
    internal static double Height(double wanted, double child, double parent, bool snap, double pull)
    {
        wanted = Math.Clamp(wanted, 0, parent); if (!snap) return Math.Round(wanted, 3);
        double best = Math.Round(wanted / HeightStep) * HeightStep, nearest = pull;
        foreach (double notch in stackalloc[] { child / 2, parent / 2, parent - child / 2 })
            if (notch >= 0 && notch <= parent && Math.Abs(notch - wanted) < nearest) (best, nearest) = (notch, Math.Abs(notch - wanted));
        return Math.Round(Math.Clamp(best, 0, parent), 4);
    }

    /// <summary>Placement on the wall of a body for a point near its skin.</summary>
    internal static Placement OnWall(in PlacedPart body, in Vec3d point, PartDefinition held, int symmetry, bool snap, double pull)
    {
        Vec3d local = body.ToLocal(point); double angle = Math.Atan2(local.Z, local.X) * 180 / Math.PI;
        return new(body.Node, DesignSocket.Side, Angle(angle, snap),
            Height(local.Y, PartDimensions.Height(held), PartDimensions.Height(body.Part), snap, pull), symmetry);
    }

    /// <summary>Placement on the outer face of a side separator. It may sit anywhere along the load, so the pointer
    /// slides the load up and down.</summary>
    internal static Placement OnSeparator(in PlacedPart separator, in Vec3d pointer, PartDefinition held, double floor, bool snap, double pull)
    {
        double own = PartDimensions.Height(separator.Part), load = PartDimensions.Height(held), reach = Math.Max(0, load / 2 - own * .6);
        double wanted = Math.Clamp(separator.ToLocal(pointer).Y, own / 2 - reach, own / 2 + reach);
        if (!snap) return new(separator.Node, DesignSocket.Side, 0, Math.Round(wanted, 3));
        // Notches: centred on the separator, and standing level with the bottom of the craft.
        double level = floor - separator.Position.Y + load / 2, best = Math.Round(wanted / HeightStep) * HeightStep, nearest = pull;
        foreach (double notch in stackalloc[] { own / 2, level })
            if (Math.Abs(notch - own / 2) <= reach && Math.Abs(notch - wanted) < nearest) (best, nearest) = (notch, Math.Abs(notch - wanted));
        return new(separator.Node, DesignSocket.Side, 0, Math.Round(best, 4));
    }

    /// <summary>The body whose wall the pointer is on, or just beside: what hangs on a wall has its middle outside the
    /// silhouette, so a pointer dragging it is usually off the edge.</summary>
    /// <param name="reach">How far outside the skin still counts, metres.</param>
    internal static (PlacedPart Body, Vec3d Point)? Wall(IReadOnlyList<PlacedPart> parts, in Ray ray, double reach)
    {
        static bool HasWall(PlacedPart p) => p.Part.Kind != PartKind.RadialDecoupler && PartRules.AcceptsSideParts(p.Part);
        if (PartPicking.Nearest(parts, ray) is { } hit)
        {
            if (HasWall(hit.Part)) return (hit.Part, ray.At(hit.Distance));
            // Something small is in the way, or an engine: look through it, but not through to the far booster.
            if (PartPicking.Nearest(parts, ray, only: HasWall) is { } behind
                && (behind.Distance - hit.Distance) < 2 * PartDimensions.Radius(behind.Part.Part))
                return (behind.Part, ray.At(behind.Distance));
        }
        (PlacedPart, Vec3d)? best = null; double nearest = reach;
        foreach (var part in parts)
        {
            if (!HasWall(part)) continue;
            Vec3d point = PartPicking.ClosestToAxis(ray, part.Position), local = part.ToLocal(point); double height = PartDimensions.Height(part.Part);
            if (local.Y < 0 || local.Y > height) continue;
            double gap = Math.Sqrt(local.X * local.X + local.Z * local.Z) - PartDimensions.SkinRadius(part.Part, local.Y);
            if (gap < nearest) { nearest = gap; best = (part, point); }
        }
        return best;
    }
}
