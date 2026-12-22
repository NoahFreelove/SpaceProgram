using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Rendering;

namespace Game.Client.Visuals;

/// <summary>Accumulates procedural geometry in local metres. Surfaces are smooth-shaded
/// except across creases, so round things look round and machined edges stay crisp.</summary>
internal sealed class MeshKit
{
    private readonly List<Vector3> _positions = [], _normals = [];
    private readonly List<Vector2> _uvs = [];
    private readonly List<uint> _indices = [];

    /// <summary>Applied to everything added afterwards. Rotation, translation and positive scale only.</summary>
    internal Matrix4x4 Frame { get; set; } = Matrix4x4.Identity;
    /// <summary>Height over which V runs from 1 to 0 on turned surfaces; 0 maps UVs in metres instead.</summary>
    internal double WrapHeight { get; set; }
    /// <summary>Texture repeats per metre when UVs are metric.</summary>
    internal double UvPerMetre { get; set; } = 1;
    internal int VertexCount => _positions.Count;
    internal int TriangleCount => _indices.Count / 3;

    internal MeshData Build() => new([.. _positions], [.. _normals], [.. _uvs], [.. _indices]);

    private uint Vertex(Vector3 p, Vector3 n, Vector2 uv)
    {
        _positions.Add(Vector3.Transform(p, Frame));
        _normals.Add(Vector3.Normalize(Vector3.TransformNormal(n, Frame))); _uvs.Add(uv);
        return (uint)_positions.Count - 1;
    }
    private void Face(uint a, uint b, uint c)
    {
        Vector3 pa = _positions[(int)a], pb = _positions[(int)b], pc = _positions[(int)c];
        if (Vector3.Cross(pb - pa, pc - pa).LengthSquared() > 1e-16f) _indices.AddRange([a, b, c]);
    }

    /// <summary>A curved sheet seen from both sides, smooth all over. <paramref name="at"/> takes shares of the way across and along;
    /// the outside is where a turn from across to along runs counter-clockwise.</summary>
    internal void Sheet(Func<double, double, Vector3> at, int across, int along)
    {
        for (int side = 0; side < 2; side++)
        {
            uint first = (uint)_positions.Count; const double e = 1e-3;
            for (int j = 0; j <= along; j++) for (int i = 0; i <= across; i++)
            {
                double u = i / (double)across, v = j / (double)along; double u0 = Math.Max(0, u - e), u1 = Math.Min(1, u + e), v0 = Math.Max(0, v - e), v1 = Math.Min(1, v + e);
                var n = Vector3.Normalize(Vector3.Cross(at(u1, v) - at(u0, v), at(u, v1) - at(u, v0))); Vertex(at(u, v), side == 0 ? n : -n, new((float)u, (float)v + side * 2));
            }
            for (uint j = 0; j < along; j++) for (uint i = 0; i < across; i++)
            {
                uint row = (uint)across + 1, a = first + j * row + i, b = a + 1, c = b + row, d = a + row;
                if (side == 0) { Face(a, b, c); Face(a, c, d); } else { Face(a, c, b); Face(a, d, c); }
            }
        }
    }

    /// <summary>Flat quad, counter-clockwise seen from outside.</summary>
    internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u0 = 0, float v0 = 0, float u1 = -1, float v1 = -1)
    {
        Vector3 cross = Vector3.Cross(b - a, c - a); if (cross.LengthSquared() < 1e-16f) cross = Vector3.Cross(c - a, d - a);
        if (cross.LengthSquared() < 1e-16f) return;
        Vector3 n = Vector3.Normalize(cross);
        if (u1 == -1) { u1 = Vector3.Distance(a, b) * (float)UvPerMetre; v1 = Vector3.Distance(b, c) * (float)UvPerMetre; }
        uint i = Vertex(a, n, new(u0, v1)); Vertex(b, n, new(u1, v1)); Vertex(c, n, new(u1, v0)); Vertex(d, n, new(u0, v0));
        Face(i, i + 1, i + 2); Face(i, i + 2, i + 3);
    }
    internal void Triangle(Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 cross = Vector3.Cross(b - a, c - a); if (cross.LengthSquared() < 1e-16f) return;
        Vector3 n = Vector3.Normalize(cross); float k = (float)UvPerMetre;
        uint i = Vertex(a, n, new(a.X * k, a.Z * k)); Vertex(b, n, new(b.X * k, b.Z * k)); Vertex(c, n, new(c.X * k, c.Z * k)); Face(i, i + 1, i + 2);
    }

    /// <summary>Turned solid about +Y from an outline listed bottom to top on the outside.</summary>
    internal void Lathe(ReadOnlySpan<(double Y, double R)> outline, int segments = 48, double start = 0, double sweep = Math.PI * 2, double creaseDegrees = 32)
    {
        int rows = outline.Length; double crease = Math.Cos(creaseDegrees * Math.PI / 180);
        Span<Vector2> facing = stackalloc Vector2[Math.Max(1, rows - 1)];
        for (int i = 0; i < rows - 1; i++)
        {
            double dy = outline[i + 1].Y - outline[i].Y, dr = outline[i + 1].R - outline[i].R, l = Math.Sqrt(dy * dy + dr * dr);
            facing[i] = l < 1e-9 ? Vector2.Zero : new((float)(dy / l), (float)(-dr / l)); // (radial, axial)
        }
        double length = 0;
        for (int row = 0; row < rows - 1; row++)
        {
            var (y0, r0) = outline[row]; var (y1, r1) = outline[row + 1];
            double step = Math.Sqrt((y1 - y0) * (y1 - y0) + (r1 - r0) * (r1 - r0)); if (step < 1e-9) continue;
            Vector2 Shared(Vector2 own, Vector2 other) => Vector2.Dot(own, other) > crease ? Vector2.Normalize(own + other) : own;
            Vector2 n0 = row > 0 ? Shared(facing[row], facing[row - 1]) : facing[row], n1 = row < rows - 2 ? Shared(facing[row], facing[row + 1]) : facing[row];
            uint first = (uint)_positions.Count;
            for (int j = 0; j <= segments; j++)
            {
                double a = start + sweep * j / segments; float c = (float)Math.Cos(a), s = (float)Math.Sin(a);
                float u = WrapHeight > 0 ? (float)(1 - a / (Math.PI * 2)) : (float)(-a * Math.Max(r0, r1) * UvPerMetre);
                float v0 = WrapHeight > 0 ? (float)(1 - y0 / WrapHeight) : (float)(-length * UvPerMetre), v1 = WrapHeight > 0 ? (float)(1 - y1 / WrapHeight) : (float)(-(length + step) * UvPerMetre);
                Vertex(new((float)r0 * c, (float)y0, (float)r0 * s), new(n0.X * c, n0.Y, n0.X * s), new(u, v0));
                Vertex(new((float)r1 * c, (float)y1, (float)r1 * s), new(n1.X * c, n1.Y, n1.X * s), new(u, v1));
            }
            for (uint j = 0; j < segments; j++) { uint k = first + j * 2; Face(k, k + 1, k + 3); Face(k, k + 3, k + 2); }
            length += step;
        }
    }

    internal void Cylinder(double y0, double y1, double radius, int segments = 24, double topRadius = -1)
    { double t = topRadius < 0 ? radius : topRadius; Lathe([(y0, 0), (y0, radius), (y1, t), (y1, 0)], segments); }

    /// <summary>Axis-aligned box from its extents.</summary>
    internal void Box(double x0, double x1, double y0, double y1, double z0, double z1)
    {
        Vector3 P(double x, double y, double z) => new((float)x, (float)y, (float)z);
        Quad(P(x0, y0, z1), P(x1, y0, z1), P(x1, y1, z1), P(x0, y1, z1)); Quad(P(x1, y0, z0), P(x0, y0, z0), P(x0, y1, z0), P(x1, y1, z0));
        Quad(P(x1, y0, z1), P(x1, y0, z0), P(x1, y1, z0), P(x1, y1, z1)); Quad(P(x0, y0, z0), P(x0, y0, z1), P(x0, y1, z1), P(x0, y1, z0));
        Quad(P(x0, y1, z1), P(x1, y1, z1), P(x1, y1, z0), P(x0, y1, z0)); Quad(P(x0, y0, z0), P(x1, y0, z0), P(x1, y0, z1), P(x0, y0, z1));
    }

    /// <summary>Rectangular bar between two points. <paramref name="up"/> orients its height.</summary>
    internal void Beam(Vector3 a, Vector3 b, double width, double height, Vector3? up = null)
    {
        Vector3 axis = b - a; float length = axis.Length(); if (length < 1e-6f) return;
        var saved = Frame; Frame = Aim(a, axis / length, up ?? (Math.Abs(axis.Y) > length * .95f ? Vector3.UnitX : Vector3.UnitY)) * saved;
        Box(-width / 2, width / 2, 0, length, -height / 2, height / 2); Frame = saved;
    }

    /// <summary>Round bar between two points, with closed ends.</summary>
    internal void Rod(Vector3 a, Vector3 b, double radius, int segments = 10, double endRadius = -1)
    {
        Vector3 axis = b - a; float length = axis.Length(); if (length < 1e-6f) return;
        var saved = Frame; Frame = Aim(a, axis / length, Math.Abs(axis.Y) > length * .95f ? Vector3.UnitX : Vector3.UnitY) * saved;
        double wrap = WrapHeight; WrapHeight = 0; Cylinder(0, length, radius, segments, endRadius); WrapHeight = wrap; Frame = saved;
    }

    /// <summary>Local frame at <paramref name="origin"/> whose +Y runs along <paramref name="axis"/> and +Z lies towards <paramref name="up"/>.</summary>
    internal static Matrix4x4 Aim(Vector3 origin, Vector3 axis, Vector3 up)
    {
        Vector3 x = Vector3.Cross(axis, up); x = x.LengthSquared() < 1e-8f ? Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitZ)) : Vector3.Normalize(x);
        Vector3 z = Vector3.Cross(x, axis);
        return new(x.X, x.Y, x.Z, 0, axis.X, axis.Y, axis.Z, 0, z.X, z.Y, z.Z, 0, origin.X, origin.Y, origin.Z, 1);
    }

    /// <summary>Smooth pipe through waypoints; corners are rounded by subdivision.</summary>
    internal void Pipe(ReadOnlySpan<Vector3> way, double radius, int sides = 10, int smooth = 2)
    {
        var path = new List<Vector3>(way.ToArray());
        for (int pass = 0; pass < smooth; pass++)
        {
            var next = new List<Vector3> { path[0] };
            for (int i = 0; i < path.Count - 1; i++)
            {
                if (i > 0) next.Add(Vector3.Lerp(path[i], path[i + 1], .22f));
                if (i < path.Count - 2) next.Add(Vector3.Lerp(path[i], path[i + 1], .78f));
            }
            next.Add(path[^1]); path = next;
        }
        Vector3 side = Vector3.Zero; uint previous = 0; float length = 0;
        for (int i = 0; i < path.Count; i++)
        {
            Vector3 along = Vector3.Normalize(path[Math.Min(i + 1, path.Count - 1)] - path[Math.Max(i - 1, 0)]);
            side = i == 0 ? Vector3.Normalize(Vector3.Cross(along, Math.Abs(along.Y) < .9f ? Vector3.UnitY : Vector3.UnitX)) : Vector3.Normalize(side - along * Vector3.Dot(side, along));
            Vector3 other = Vector3.Cross(along, side); uint first = (uint)_positions.Count; if (i > 0) length += Vector3.Distance(path[i], path[i - 1]);
            for (int j = 0; j <= sides; j++)
            {
                double a = Math.PI * 2 * j / sides; Vector3 n = side * (float)Math.Cos(a) + other * (float)Math.Sin(a);
                Vertex(path[i] + n * (float)radius, n, new((float)j / sides, length));
            }
            if (i > 0) for (uint j = 0; j < sides; j++) { Face(previous + j, previous + j + 1, first + j + 1); Face(previous + j, first + j + 1, first + j); }
            previous = first;
        }
    }

    internal void Ring(double y, double radius, double thickness, int segments = 48, int sides = 8)
    {
        Span<(double, double)> outline = stackalloc (double, double)[sides + 1];
        for (int i = 0; i <= sides; i++) { double a = -Math.PI * 2 * i / sides + Math.PI; outline[i] = (y + Math.Sin(a) * thickness * -1, radius + Math.Cos(a) * thickness); }
        // Outline runs up the outside, so the ring's surface faces outwards.
        Lathe(outline, segments, creaseDegrees: 80);
    }

    internal void Sphere(Vector3 centre, double radius, int segments = 20, double squash = 1)
    {
        int rows = Math.Max(4, segments / 2); Span<(double, double)> outline = stackalloc (double, double)[rows + 1];
        for (int i = 0; i <= rows; i++) { double a = -Math.PI / 2 + Math.PI * i / rows; outline[i] = (Math.Sin(a) * radius * squash, Math.Max(0, Math.Cos(a) * radius)); }
        var saved = Frame; Frame = Matrix4x4.CreateTranslation(centre) * saved; Lathe(outline, segments, creaseDegrees: 80); Frame = saved;
    }

    /// <summary>Raised patch that follows a turned surface: hatches, windows, raceways, ribs.</summary>
    internal void Patch(Func<double, double> radius, double y0, double y1, double angle0, double angle1, double lift, int across = 6, int up = 1, double inset = 0)
    {
        Vector3 At(double y, double a, double r) => new((float)(r * Math.Cos(a)), (float)y, (float)(r * Math.Sin(a)));
        double mid = (angle0 + angle1) / 2;
        for (int j = 0; j < up; j++)
            for (int i = 0; i < across; i++)
            {
                double ya = y0 + (y1 - y0) * j / up, yb = y0 + (y1 - y0) * (j + 1) / up;
                double Shrink(double a, double y) => mid + (a - mid) * (1 - inset * (y - y0) / (y1 - y0));
                double a0 = angle0 + (angle1 - angle0) * i / across, a1 = angle0 + (angle1 - angle0) * (i + 1) / across;
                Vector3 p00 = At(ya, Shrink(a0, ya), radius(ya) + lift), p01 = At(ya, Shrink(a1, ya), radius(ya) + lift), p10 = At(yb, Shrink(a0, yb), radius(yb) + lift), p11 = At(yb, Shrink(a1, yb), radius(yb) + lift);
                double slope = (radius(yb) - radius(ya)) / (yb - ya); float ny = (float)-slope;
                Vector3 N(double a) => Vector3.Normalize(new((float)Math.Cos(a), ny, (float)Math.Sin(a)));
                Vector2 Uv(double y, double a) => WrapHeight > 0 ? new((float)(1 - a / (Math.PI * 2)), (float)(1 - y / WrapHeight)) : new((float)(-(a - angle0) * radius(y) * UvPerMetre), (float)(-(y - y0) * UvPerMetre));
                uint k = Vertex(p00, N(a0), Uv(ya, Shrink(a0, ya))); Vertex(p10, N(a0), Uv(yb, Shrink(a0, yb))); Vertex(p11, N(a1), Uv(yb, Shrink(a1, yb))); Vertex(p01, N(a1), Uv(ya, Shrink(a1, ya)));
                Face(k, k + 1, k + 2); Face(k, k + 2, k + 3);
                if (lift <= 0) continue;
                Vector3 Base(double y, double a) => At(y, Shrink(a, y), radius(y) - lift * .2);
                if (j == 0) Quad(Base(ya, a0), p00, p01, Base(ya, a1));
                if (j == up - 1) Quad(p10, Base(yb, a0), Base(yb, a1), p11);
                if (i == 0) Quad(Base(ya, a0), Base(yb, a0), p10, p00);
                if (i == across - 1) Quad(p01, p11, Base(yb, a1), Base(ya, a1));
            }
    }

    /// <summary>Evenly spaced round heads around a flange, facing out along the radius or up the axis.</summary>
    internal void Bolts(int count, double y, double radius, double size, bool axial = false, double phase = 0)
    {
        var saved = Frame;
        for (int i = 0; i < count; i++)
        {
            double a = phase + Math.PI * 2 * i / count; var radial = new Vector3((float)Math.Cos(a), 0, (float)Math.Sin(a));
            Vector3 at = radial * (float)radius + Vector3.UnitY * (float)y;
            Frame = Aim(at, axial ? Vector3.UnitY : radial, axial ? radial : Vector3.UnitY) * saved;
            Lathe([(0, size), (size * .7, size * .86), (size * .7, 0)], 6);
        }
        Frame = saved;
    }

    /// <summary>Straight-sided extrusion of a convex outline in the XZ plane, listed counter-clockwise seen from above (north, -Z, up).</summary>
    internal void Prism(ReadOnlySpan<Vector2> outline, double y0, double y1, double topScale = 1)
    {
        Vector3 centre = Vector3.Zero; foreach (var p in outline) centre += new Vector3(p.X, 0, p.Y) / outline.Length;
        for (int i = 0; i < outline.Length; i++)
        {
            Vector2 p = outline[i], q = outline[(i + 1) % outline.Length];
            Vector3 a = new(p.X, (float)y0, p.Y), b = new(q.X, (float)y0, q.Y);
            Vector3 Top(Vector3 v) => new(centre.X + (v.X - centre.X) * (float)topScale, (float)y1, centre.Z + (v.Z - centre.Z) * (float)topScale);
            Quad(a, b, Top(b), Top(a)); Triangle(Top(a), Top(b), new(centre.X, (float)y1, centre.Z)); Triangle(b, a, new(centre.X, (float)y0, centre.Z));
        }
    }

    /// <summary>Copies raw geometry through the current frame.</summary>
    internal void Append(MeshData mesh)
    {
        uint first = (uint)_positions.Count;
        for (int i = 0; i < mesh.VertexCount; i++) Vertex(mesh.Positions[i], mesh.Normals[i], mesh.Uvs[i]);
        foreach (uint i in mesh.Indices) _indices.Add(first + i);
    }
}
