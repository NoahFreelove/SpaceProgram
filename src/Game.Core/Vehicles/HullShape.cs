using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Game.Craft;

namespace Game.Core.Vehicles;

/// <summary>A place where one hull reaches into another.</summary>
/// <param name="Point">Middle of the overlap, in the frame both hulls were given in.</param>
/// <param name="Normal">Unit vector from the second hull to the first: the way out for the first.</param>
/// <param name="Part">Part of the first hull.</param>
/// <param name="Other">Part of the second hull.</param>
internal readonly record struct HullContact(Vec3d Point, Vec3d Normal, double Depth, int Part, int Other);

/// <summary>
/// What a craft is made of when something touches it: a cylinder for every part of the stack, a box for every part on
/// its side, and points on their edges. Points of one hull are looked for inside the solids of the other, both ways,
/// and cylinders that cross without a point inside are found from their axes.
/// </summary>
internal sealed class HullShape
{
    private readonly record struct Solid(Vec3d Middle, Vec3d X, Vec3d Y, Vec3d Z, Vec3d Half, bool Round, double Reach, int Part);
    private readonly record struct Spot(Vec3d At, int Part);
    private readonly Solid[] _solids; private readonly Spot[] _spots;
    /// <summary>Sphere around everything, craft axes.</summary>
    internal Vec3d Middle { get; }
    internal double Radius { get; }

    internal HullShape(CraftLoadout craft, bool gearDown)
    {
        var solids = new List<Solid>(); var spots = new List<Spot>(); int sides = craft.Parts.Count > 60 ? 6 : 8;
        foreach (var part in craft.Parts)
        {
            ref readonly var status = ref craft.Status[part.Index]; if (status.Phase == PartPhase.Lost) continue;
            var d = part.Definition; var pose = part.Pose; double h = PartDimensions.Height(d), r = PartDimensions.Radius(d); int index = part.Index;
            Vec3d x = pose.Orientation.Rotate(Vec3d.UnitX), y = pose.Orientation.Rotate(Vec3d.UnitY), z = pose.Orientation.Rotate(Vec3d.UnitZ);
            Vec3d In(double a, double b, double c) => pose.Position + x * a + y * b + z * c;
            if (PartDimensions.IsSurfacePart(d))
            {
                bool open = status.Phase == PartPhase.Deployed || d.Solar is null;
                double depth = Math.Max(.05, open ? PartDimensions.Depth(d) : PartDimensions.FoldedDepth(d));
                double half = Math.Max(.03, d.Kind is PartKind.SolarPanel or PartKind.Fins ? .04 : Math.Min(Math.Min(depth, h) / 2, r));
                solids.Add(new(In(depth / 2, h / 2, 0), x, y, z, new(depth / 2, h / 2, half), false, new Vec3d(depth / 2, h / 2, half).Length, index));
                foreach (double b in new[] { .03 * h, .97 * h }) foreach (double c in new[] { -.94 * half, .94 * half }) spots.Add(new(In(.98 * depth, b, c),
                    index));
                if (d.Leg is { } leg && gearDown && !status.Broken) spots.Add(new(In(leg.ReachMeters, -leg.DropMeters, 0), index));
                continue;
            }
            solids.Add(new(In(0, h / 2, 0), x, y, z, new(r, h / 2, r), true, Math.Sqrt(r * r + h * h / 4), index));
            // Just inside the edges, so that two flat ends meeting squarely push each other back and not sideways.
            foreach (double b in new[] { .02 * h, .98 * h })
            {
                double rim = .9 * PartDimensions.SkinRadius(d, b); spots.Add(new(In(0, b, 0), index));
                for (int k = 0; k < sides; k++) { double a = 2 * Math.PI * k / sides; spots.Add(new(In(rim * Math.Cos(a), b, rim * Math.Sin(a)), index)); }
            }
        }
        _solids = solids.ToArray(); _spots = spots.ToArray();
        Vec3d low = new(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity), high = -low;
        foreach (var s in _solids)
        {
            low = new(Math.Min(low.X, s.Middle.X - s.Reach), Math.Min(low.Y, s.Middle.Y - s.Reach), Math.Min(low.Z, s.Middle.Z - s.Reach));
            high = new(Math.Max(high.X, s.Middle.X + s.Reach), Math.Max(high.Y, s.Middle.Y + s.Reach), Math.Max(high.Z, s.Middle.Z + s.Reach));
        }
        if (_solids.Length == 0) low = high = Vec3d.Zero;
        Middle = (low + high) / 2; double radius = _solids.Select(s => (s.Middle - Middle).Length + s.Reach).DefaultIfEmpty(.1).Max();
        Radius = _spots.Select(p => (p.At - Middle).Length).DefaultIfEmpty(0).Aggregate(radius, Math.Max);
    }

    /// <summary>Where a hull is: its craft origin and axes in some common frame.</summary>
    internal readonly record struct Placed(HullShape Hull, Vec3d Origin, QuatD Turn) { internal Vec3d Middle => Origin + Turn.Rotate(Hull.Middle); }

    /// <summary>Adds every place where two hulls overlap, or come within <paramref name="margin"/> of it.</summary>
    internal static void Meet(in Placed a, in Placed b, double margin, List<HullContact> found)
    {
        double reach = a.Hull.Radius + b.Hull.Radius + margin; Vec3d apart = a.Middle - b.Middle; if (apart.LengthSquared > reach * reach) return;
        // Everything happens in the second craft's axes.
        QuatD back = b.Turn.Conjugate(), turn = (back * a.Turn).Normalized(); Vec3d origin = back.Rotate(a.Origin - b.Origin); var frame = b;
        void Add(in Vec3d point, in Vec3d normal, double depth, int part, int other) =>
            found.Add(new(frame.Origin + frame.Turn.Rotate(point), frame.Turn.Rotate(normal), depth, part, other));
        QuatD forth = turn.Conjugate();
        Probe(a.Hull, b.Hull, turn, origin, margin, false, Add);
        Probe(b.Hull, a.Hull, forth, -forth.Rotate(origin), margin, true, (in Vec3d point, in Vec3d normal, double depth, int part, int other) =>
            Add(origin + turn.Rotate(point), turn.Rotate(normal), depth, part, other));
        foreach (ref readonly var s in a.Hull._solids.AsSpan())
        {
            if (!s.Round) continue; Vec3d middle = origin + turn.Rotate(s.Middle), axis = turn.Rotate(s.Y);
            foreach (ref readonly var t in b.Hull._solids.AsSpan())
            {
                double near = s.Reach + t.Reach + margin; if (!t.Round || (middle - t.Middle).LengthSquared > near * near) continue;
                // Closest points of the two axes; only a crossing in the middle of both is news, the ends have their own points.
                Vec3d gap = middle - t.Middle; double along = Vec3d.Dot(axis, t.Y), slope = 1 - along * along; if (slope < .03) continue;
                double p = Vec3d.Dot(gap, axis), q = Vec3d.Dot(gap, t.Y), u = (along * q - p) / slope, v = (q - along * p) / slope;
                if (Math.Abs(u) > s.Half.Y || Math.Abs(v) > t.Half.Y) continue;
                Vec3d mine = middle + axis * u, theirs = t.Middle + t.Y * v, between = mine - theirs;
                double distance = between.Length, depth = s.Half.X + t.Half.X - distance;
                if (depth < -margin) continue; Vec3d normal = distance > 1e-6 ? between / distance : Vec3d.Cross(axis, t.Y).Normalized();
                Add(theirs + normal * (t.Half.X - depth / 2), normal, depth, s.Part, t.Part);
            }
        }
    }

    private delegate void Report(in Vec3d point, in Vec3d normal, double depth, int part, int other);

    /// <summary>Looks for points of one hull inside the solids of another, in the latter's axes.</summary>
    private static void Probe(HullShape points, HullShape solids, in QuatD turn, in Vec3d origin, double margin, bool swapped, Report report)
    {
        double around = solids.Radius + margin;
        foreach (ref readonly var spot in points._spots.AsSpan())
        {
            Vec3d at = origin + turn.Rotate(spot.At); if ((at - solids.Middle).LengthSquared > around * around) continue;
            foreach (ref readonly var s in solids._solids.AsSpan())
            {
                Vec3d gap = at - s.Middle; double near = s.Reach + margin; if (gap.LengthSquared > near * near) continue;
                double x = Vec3d.Dot(gap, s.X), y = Vec3d.Dot(gap, s.Y), z = Vec3d.Dot(gap, s.Z), ends = s.Half.Y - Math.Abs(y); if (ends < -margin) continue;
                double depth; Vec3d normal;
                if (s.Round)
                {
                    double r = Math.Sqrt(x * x + z * z), wall = s.Half.X - r; if (wall < -margin) continue;
                    (depth, normal) = ends <= wall ? (ends, s.Y * Math.Sign(y)) : (wall, r > 1e-9 ? (s.X * x + s.Z * z) / r : s.X);
                }
                else
                {
                    double wide = s.Half.X - Math.Abs(x), thick = s.Half.Z - Math.Abs(z); if (wide < -margin || thick < -margin) continue;
                    (depth, normal) = thick <= wide && thick <= ends ? (thick, s.Z * (z < 0 ? -1 : 1)) : ends <= wide ? (ends, s.Y * (y < 0 ? -1 : 1))
                        : (wide, s.X * (x < 0 ? -1 : 1));
                }
                if (normal == Vec3d.Zero) normal = s.Y;
                if (swapped) report(at, -normal, depth, s.Part, spot.Part); else report(at, normal, depth, spot.Part, s.Part);
            }
        }
    }
}
