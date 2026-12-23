using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;

namespace Game.Rendering;

/// <summary>What a surface is built from. No ground means a smooth sphere.</summary>
internal sealed record SurfaceShape(double Radius, IGround? Ground, double? OceanLevel)
{
    internal double Amplitude => Ground?.Amplitude ?? 0;
    /// <summary>Only what is certainly solid may hide a tile: the sea, or the deepest ground the terrain can have.</summary>
    internal double Occluder => Radius + (OceanLevel ?? -Amplitude);
}

/// <summary>CPU side of one terrain tile. The arrays are reused, so upload before building the next one.</summary>
internal sealed class TileData
{
    /// <summary>Per vertex: offset from the origin, solid height, and how much both heights change to match the parent tile.</summary>
    internal readonly float[] Vertices = new float[TerrainTile.VertexCount * TerrainTile.FloatsPerVertex];
    /// <summary>Slope towards <see cref="East"/> and <see cref="North"/>, in units of <see cref="TerrainTile.SteepestSlope"/>.</summary>
    internal short[] Slopes = [];
    /// <summary>Moisture, warmth, wood, wildness; then sand, plain, cracks, volcano.</summary>
    internal byte[] Cover = [], Rock = [];
    /// <summary>Height above the sea, in units of <see cref="ShoreScale"/>. The mesh is too coarse to draw a shoreline by.</summary>
    internal short[] Shore = []; internal double ShoreScale;
    internal LodPatchId Id; internal SurfaceShape Shape = null!; internal int Side;
    internal Vec3d Origin, East, North, Up; internal double BoundRadius, MaxHeight, Skirt;
}

/// <summary>Geometry of one cubed-sphere tile: a square mesh with skirts, and finer maps of slope and ground cover on top.</summary>
internal static class TerrainTile
{
    internal const int Grid = 32, Row = Grid + 1, VertexCount = Row * Row + 4 * Row, FloatsPerVertex = 6;
    internal const double SteepestSlope = 4;
    internal const int IndexCount = Grid * Grid * 6 + 4 * Grid * 12;

    /// <summary>Highest warmth and coldest temperature the cover map can hold.</summary>
    internal const float Coldest = -30, Warmest = 40;

    internal static ushort[] BuildIndices()
    {
        var list = new List<ushort>(IndexCount); void Add(params ReadOnlySpan<int> values) { foreach (int v in values) list.Add((ushort)v); }
        for (int j = 0; j < Grid; j++) for (int i = 0; i < Grid; i++) { int a = j * Row + i, c = a + Row; Add(a, a + 1, c + 1, a, c + 1, c); }
        for (int edge = 0; edge < 4; edge++)
            for (int i = 0; i < Grid; i++)
            {
                int t0 = EdgeVertex(edge, i), t1 = EdgeVertex(edge, i + 1), b0 = Row * Row + edge * Row + i, b1 = b0 + 1;
                Add(t0, t1, b1, t0, b1, b0, t0, b1, t1, t0, b0, b1);   // both windings: a crack can be seen from either side
            }
        return [.. list];
    }
    internal static int EdgeVertex(int edge, int i) => edge switch { 0 => i, 1 => Grid * Row + i, 2 => i * Row, _ => i * Row + Grid };

    internal static double EdgeMeters(double radius, int depth) => 2 * radius / (1L << depth);
    /// <summary>What a tile of this size may leave out: detail its maps could not hold anyway.</summary>
    internal static double SmallestFeature(double radius, int depth, int side) { double texel = EdgeMeters(radius, depth) / (side - 1); return texel < 20 ? 0 : texel * 1.5; }

    [ThreadStatic] private static Vec3d[]? _points, _parents;
    [ThreadStatic] private static double[]? _solids, _parentSolids;

    /// <summary>Samples one tile. Pure apart from the ground's own function.</summary>
    /// <param name="side">Texels along one edge of the slope and cover maps: a whole number of texels per mesh cell, plus one.</param>
    internal static void Build(TileData tile, SurfaceShape shape, in LodPatchId id, int side)
    {
        int fine = (side - 1) / Grid, wide = side + 2, half = Grid / 2 + 1, texels = side * side; double cells = 1L << id.Depth, step = 2 / cells / (side - 1), u0 = -1 + id.X * 2 / cells, v0 = -1 + id.Y * 2 / cells, radius = shape.Radius, floor = shape.OceanLevel ?? double.NegativeInfinity;
        if (tile.Slopes.Length != texels * 2) { tile.Slopes = new short[texels * 2]; tile.Cover = new byte[texels * 4]; tile.Rock = new byte[texels * 4]; tile.Shore = new short[texels]; }
        tile.ShoreScale = Math.Clamp(EdgeMeters(radius, id.Depth) / (side - 1) * 1.5, 8, 4000);
        if (_points is null || _points.Length < wide * wide) { _points = new Vec3d[wide * wide]; _solids = new double[wide * wide]; }
        _parents ??= new Vec3d[half * half]; _parentSolids ??= new double[half * half]; var points = _points; var solids = _solids!; var ground = shape.Ground;
        tile.Id = id; tile.Shape = shape; tile.Side = side; double top = double.NegativeInfinity;

        // One ring beyond the edge gives neighbouring tiles identical slopes along their seam.
        double smallest = SmallestFeature(radius, id.Depth, side);
        for (int j = 0; j < wide; j++)
            for (int i = 0; i < wide; i++)
            {
                var direction = LodSphereGeometry.FaceDirection(id.Face, u0 + (i - 1) * step, v0 + (j - 1) * step); int k = j * wide + i;
                if (ground is null) { solids[k] = 0; points[k] = direction * (radius + Math.Max(0, floor)); continue; }
                bool inside = i > 0 && j > 0 && i <= side && j <= side; var sample = ground.Sample(direction, smallest); solids[k] = sample.Height; points[k] = direction * (radius + Math.Max(sample.Height, floor));
                if (!inside) continue; int texel = (j - 1) * side + i - 1; Pack(tile, texel, sample); if (shape.OceanLevel is { } sea) tile.Shore[texel] = (short)Math.Round(Math.Clamp((sample.Height - sea) / tile.ShoreScale, -1, 1) * 32767);
            }

        var middle = points[(side / 2 + 1) * wide + side / 2 + 1]; Vec3d up = middle.Normalized(), east = Vec3d.Cross(Math.Abs(up.Y) < .99 ? Vec3d.UnitY : Vec3d.UnitX, up).Normalized(), north = Vec3d.Cross(up, east);
        tile.Origin = middle; tile.Up = up; tile.East = east; tile.North = north;
        if (ground is not null)
            for (int j = 0; j < side; j++)
                for (int i = 0; i < side; i++)
                {
                    int k = (j + 1) * wide + i + 1, at = (j * side + i) * 2; var normal = Vec3d.Cross(points[k + 1] - points[k - 1], points[k + wide] - points[k - wide]); double rise = Math.Max(1e-9, Vec3d.Dot(normal, up));
                    tile.Slopes[at] = Snorm(Vec3d.Dot(normal, east) / rise); tile.Slopes[at + 1] = Snorm(Vec3d.Dot(normal, north) / rise);
                }

        // The parent's own vertices under this tile, so that it can start out in exactly the parent's shape.
        bool rooted = id.Depth == 0 || ground is null;
        if (!rooted)
        {
            double coarse = SmallestFeature(radius, id.Depth - 1, side), stride = step * fine * 2;
            for (int j = 0; j < half; j++) for (int i = 0; i < half; i++) { var d = LodSphereGeometry.FaceDirection(id.Face, u0 + i * stride, v0 + j * stride); double h = ground!.Sample(d, coarse).Height; _parentSolids[j * half + i] = h; _parents[j * half + i] = d * (radius + Math.Max(h, floor)); }
        }
        double bound = 0, most = 0;
        for (int j = 0; j < Row; j++)
            for (int i = 0; i < Row; i++)
            {
                int k = (j * fine + 1) * wide + i * fine + 1; var point = points[k]; double length = point.Length, morph = 0, solidMorph = 0; top = Math.Max(top, length - radius); bound = Math.Max(bound, (point - middle).LengthSquared);
                if (!rooted)
                {
                    // Halfway between two of the parent's vertices, along the diagonal its triangles use.
                    int a = j / 2 * half + i / 2, b = (j + 1) / 2 * half + (i + 1) / 2; morph = ((_parents[a] + _parents[b]) * .5).Length - length; solidMorph = (_parentSolids[a] + _parentSolids[b]) * .5 - solids[k]; most = Math.Max(most, Math.Abs(morph));
                }
                Write(tile.Vertices, j * Row + i, CameraRelative.ToRenderDirection(point - middle), solids[k], morph, solidMorph);
            }
        // Skirts hide the hairline gaps between neighbours of different detail.
        double edge = EdgeMeters(radius, id.Depth), drop = Math.Min(edge * .12, edge * edge / (8 * radius) + shape.Amplitude * 2 + 5);
        for (int side4 = 0; side4 < 4; side4++)
            for (int i = 0; i < Row; i++)
            {
                int source = EdgeVertex(side4, i), target = Row * Row + side4 * Row + i; Array.Copy(tile.Vertices, source * FloatsPerVertex, tile.Vertices, target * FloatsPerVertex, FloatsPerVertex);
                var down = CameraRelative.ToRenderDirection(points[(source / Row * fine + 1) * wide + source % Row * fine + 1].Normalized() * -drop); int at = target * FloatsPerVertex;
                tile.Vertices[at] += down.X; tile.Vertices[at + 1] += down.Y; tile.Vertices[at + 2] += down.Z;
            }
        tile.BoundRadius = Math.Sqrt(bound) + Math.Max(drop, most); tile.MaxHeight = top + most; tile.Skirt = drop;
    }

    private static short Snorm(double slope) => (short)Math.Round(Math.Clamp(slope / SteepestSlope, -1, 1) * 32767);
    private static byte Unorm(float share) => (byte)(Math.Clamp(share, 0, 1) * 255 + .5f);
    private static void Pack(TileData tile, int texel, in GroundSample s)
    {
        int at = texel * 4; var cover = tile.Cover; var rock = tile.Rock;
        cover[at] = Unorm(s.Moisture); cover[at + 1] = Unorm((s.Temperature - Coldest) / (Warmest - Coldest)); cover[at + 2] = Unorm(s.Wood); cover[at + 3] = Unorm(s.Wild);
        rock[at] = Unorm(s.Sand); rock[at + 1] = Unorm(s.Plain); rock[at + 2] = Unorm(s.Cracks); rock[at + 3] = Unorm(s.Volcano);
    }
    private static void Write(float[] target, int vertex, Vector3 offset, double solid, double morph, double solidMorph)
    { int at = vertex * FloatsPerVertex; target[at] = offset.X; target[at + 1] = offset.Y; target[at + 2] = offset.Z; target[at + 3] = (float)solid; target[at + 4] = (float)morph; target[at + 5] = (float)solidMorph; }

    // ---- repeating detail textures --------------------------------------

    /// <summary>Metres after which <see cref="PatternOrigin"/> starts over. Mirrored in ground.glsl.</summary>
    internal const double PatternNear = 4096, PatternFar = 4096 * 1024;
    /// <summary>Position of a tile's origin within a cube of this many metres, so that it stays exact to a fraction of a
    /// millimetre on the GPU. Every ground pattern fits into the cube a whole number of times.</summary>
    internal static Vector3 PatternOrigin(in Vec3d origin, double metres) => CameraRelative.ToRenderDirection(new(origin.X - Math.Floor(origin.X / metres) * metres, origin.Y - Math.Floor(origin.Y / metres) * metres, origin.Z - Math.Floor(origin.Z / metres) * metres));

    internal const int DetailOctaves = 5;
    internal const double DetailBase = 7, DetailRatio = 3.1;
    internal static readonly Vec3d[][] Turns =
    [
        [new(.36, .48, -.8), new(-.8, .6, 0), new(.48, .64, .6)],
        [new(.6, 0, .8), new(.64, .6, -.48), new(-.48, .8, .36)],
        [new(.8, -.36, .48), new(.6, .48, -.64), new(0, .8, .6)],
    ];
    /// <summary>The same for the octaves of the sea's waves, which are cut from a volume of noise. Mirrors planet.frag.</summary>
    internal static void DetailOrigins(in Vec3d origin, Span<Vector4> result)
    {
        for (int k = 0; k < DetailOctaves; k++)
        {
            var c = Turns[k % 3]; double period = DetailBase * Math.Pow(DetailRatio, k); var turned = (c[0] * origin.X + c[1] * origin.Y + c[2] * origin.Z) / period;
            result[k] = new(CameraRelative.ToRenderDirection(new(turned.X - Math.Floor(turned.X), turned.Y - Math.Floor(turned.Y), turned.Z - Math.Floor(turned.Z))), 0);
        }
    }
}
