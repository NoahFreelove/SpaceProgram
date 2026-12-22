using System;
using System.Collections.Generic;
using Engine.Core;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>One installed copy of a design node, in hall axes.</summary>
internal readonly record struct PlacedPart(string Instance, string Node, PartDefinition Part, Vec3d Position, QuatD Orientation)
{
    internal Vec3d ToHall(in Vec3d local) => Position + Orientation.Rotate(local);
    internal Vec3d ToLocal(in Vec3d hall) => Orientation.Conjugate().Rotate(hall - Position);
    internal Vec3d Middle => ToHall(PartBounds.Middle(Part));
}

/// <param name="Local">Where the line enters the part, in the part's own axes.</param>
internal readonly record struct PartHit(PlacedPart Part, double Distance, Vec3d Local);

/// <summary>The simple solid a part is picked by: a cone frustum for stack parts, a box for things on a wall.</summary>
internal static class PartBounds
{
    internal static bool IsBox(PartDefinition p) => PartDimensions.IsSurfacePart(p) || p.Kind == PartKind.RadialDecoupler;

    /// <summary>Corners of the box of a wall part. +X points away from the wall.</summary>
    internal static (Vec3d Min, Vec3d Max) Box(PartDefinition p)
    {
        double height = PartDimensions.Height(p);
        if (p.Kind == PartKind.RadialDecoupler) { double plate = PartRules.Diameter(p.Bottom) * .22; return (new(-.05, 0, -plate), new(.05, height, plate)); }
        double depth = PartDimensions.FoldedDepth(p);
        double half = p.Kind switch
        {
            PartKind.Fins => .05, PartKind.LandingLeg => height * .14, PartKind.Structural or PartKind.Parachute or PartKind.Battery => depth / 2,
            _ => Math.Max(.05, height * .4),
        };
        return (new(0, 0, -half), new(Math.Max(depth, .04), height, half));
    }

    /// <summary>Skin radius at both ends of a stack part, as drawn.</summary>
    internal static (double Bottom, double Top) Radii(PartDefinition p) =>
        (PartDimensions.SkinRadius(p, 0), PartDimensions.SkinRadius(p, PartDimensions.Height(p)));

    internal static Vec3d Middle(PartDefinition p) => new(PartDimensions.IsSurfacePart(p) ? PartDimensions.FoldedDepth(p) / 2 : 0,
        PartDimensions.Height(p) / 2, 0);

    /// <summary>Radius of a sphere about <see cref="Middle"/> that holds the part.</summary>
    internal static double Reach(PartDefinition p)
    {
        if (IsBox(p)) { var (min, max) = Box(p); return (max - min).Length / 2; }
        double h = PartDimensions.Height(p) / 2, r = PartDimensions.Radius(p);
        return Math.Sqrt(h * h + r * r);
    }
}

/// <summary>Rays against part shapes. Nothing here knows about windows, cameras or the mouse.</summary>
internal static class PartPicking
{
    /// <param name="slack">Metres by which wall parts are fattened, because a thermometer is hard to hit.</param>
    internal static PartHit? Nearest(IReadOnlyList<PlacedPart> parts, in Ray ray, Func<Vec3d, double>? slack = null, Func<PlacedPart, bool>? only = null)
    {
        PartHit? best = null;
        foreach (var part in parts)
            if (only?.Invoke(part) != false && Hit(part, ray, slack?.Invoke(part.Position) ?? 0) is { } hit && !(best?.Distance <= hit.Distance)) best = hit;
        return best;
    }

    internal static PartHit? Hit(in PlacedPart part, in Ray ray, double slack = 0)
    {
        var local = new Ray(part.ToLocal(ray.Origin), part.Orientation.Conjugate().Rotate(ray.Direction)); double distance;
        if (PartBounds.IsBox(part.Part))
        {
            var (min, max) = PartBounds.Box(part.Part); var grow = new Vec3d(slack, slack, slack);
            if (!Box(local, min - grow, max + grow, out distance)) return null;
        }
        else
        {
            var (bottom, top) = PartBounds.Radii(part.Part);
            if (!Frustum(local, PartDimensions.Height(part.Part), bottom, top, out distance)) return null;
        }
        return new(part, distance, local.At(distance));
    }

    /// <summary>First entry into a cone frustum standing on y = 0.</summary>
    internal static bool Frustum(in Ray ray, double height, double bottom, double top, out double distance)
    {
        distance = double.PositiveInfinity; Vec3d o = ray.Origin, d = ray.Direction; double slope = (top - bottom) / height, r0 = bottom + slope * o.Y;
        // x² + z² = (bottom + slope·y)² along the ray.
        double a = d.X * d.X + d.Z * d.Z - slope * slope * d.Y * d.Y, b = o.X * d.X + o.Z * d.Z - r0 * slope * d.Y, c = o.X * o.X + o.Z * o.Z - r0 * r0;
        Span<double> roots = stackalloc double[2]; int count = 0;
        if (Math.Abs(a) < 1e-12) { if (Math.Abs(b) > 1e-12) roots[count++] = -c / (2 * b); }
        else if (b * b - a * c is var q and >= 0) { double s = Math.Sqrt(q); roots[count++] = (-b - s) / a; roots[count++] = (-b + s) / a; }
        for (int i = 0; i < count; i++)
        {
            double y = o.Y + d.Y * roots[i];
            // A cone has a mirror image beyond its tip, where the radius would be negative.
            if (roots[i] >= 0 && y >= 0 && y <= height && bottom + slope * y >= 0) distance = Math.Min(distance, roots[i]);
        }
        if (Math.Abs(d.Y) > 1e-12)
            for (int end = 0; end < 2; end++)
            {
                double t = ((end == 0 ? 0 : height) - o.Y) / d.Y, x = o.X + d.X * t, z = o.Z + d.Z * t, r = end == 0 ? bottom : top;
                if (t >= 0 && x * x + z * z <= r * r) distance = Math.Min(distance, t);
            }
        return double.IsFinite(distance);
    }

    /// <summary>First entry into an axis-aligned box; zero from inside.</summary>
    internal static bool Box(in Ray ray, in Vec3d min, in Vec3d max, out double distance)
    {
        double near = 0, far = double.PositiveInfinity; distance = 0;
        if (!Slab(ray.Origin.X, ray.Direction.X, min.X, max.X, ref near, ref far) || !Slab(ray.Origin.Y, ray.Direction.Y, min.Y, max.Y, ref near, ref far) ||
            !Slab(ray.Origin.Z, ray.Direction.Z, min.Z, max.Z, ref near, ref far)) return false;
        distance = near; return true;
    }
    private static bool Slab(double origin, double direction, double min, double max, ref double near, ref double far)
    {
        if (Math.Abs(direction) < 1e-12) return origin >= min && origin <= max;
        double a = (min - origin) / direction, b = (max - origin) / direction; if (a > b) (a, b) = (b, a);
        near = Math.Max(near, a); far = Math.Min(far, b); return near <= far;
    }

    /// <summary>Point on the ray that passes closest to a vertical axis through <paramref name="foot"/>.</summary>
    internal static Vec3d ClosestToAxis(in Ray ray, in Vec3d foot)
    {
        Vec3d o = ray.Origin - foot, d = ray.Direction; double flat = d.X * d.X + d.Z * d.Z;
        return flat < 1e-9 ? ray.Origin : ray.At(Math.Max(0, -(o.X * d.X + o.Z * d.Z) / flat));
    }

    /// <summary>Where the ray meets the upright plane through a point that faces the viewer.</summary>
    internal static Vec3d OnFacingPlane(in Ray ray, in Vec3d through, in Vec3d forward)
    {
        double along = Vec3d.Dot(ray.Direction, forward);
        return Math.Abs(along) < 1e-6 ? through : ray.At(Math.Max(0, Vec3d.Dot(through - ray.Origin, forward) / along));
    }
}
