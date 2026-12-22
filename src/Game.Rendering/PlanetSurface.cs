using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>What a surface mesh is built from. The functions take a unit body-fixed direction and
/// return metres above the datum; both must be safe to call from several threads at once.</summary>
internal sealed record SurfaceShape(double Radius, Func<Vec3d, double>? Height, Func<Vec3d, double>? SolidHeight, double Amplitude, double? OceanLevel);

/// <summary>CPU side of one terrain tile. Seven floats a vertex: offset from the origin, normal, solid height.</summary>
internal sealed record SurfaceTile(LodPatchId Id, Vec3d Origin, double BoundRadius, double MaxHeight, double Skirt, float[] Vertices);

/// <summary>
/// Adaptive cubed-sphere terrain of one body. Tiles are chosen so that mesh cells keep a steady size
/// on screen, which real relief needs (the engine's LodSphereGeometry only bounds sphere curvature).
/// </summary>
/// <remarks>A tile is replaced by its four children only once all four exist, so there are never
/// holes or overlaps. Missing tiles are built in parallel while the caller waits, so the height
/// function never runs at the same time as the simulation that owns it.</remarks>
internal sealed class PlanetSurface(GL gl, uint indexBuffer, SurfaceShape shape) : IDisposable
{
    internal const int Grid = 32, FloatsPerVertex = 7, DetailOctaves = 12;
    internal const double DetailBase = 7, DetailRatio = 3.1;
    private const int MaxResident = 2600, KeepFrames = 240, MaxDepth = 17;
    private const double SmallestCell = 2.5, BuildBudgetSeconds = .005;

    private sealed class Tile { internal uint Vao, Vbo; internal Vec3d Origin; internal double BoundRadius, MaxHeight, Skirt; internal long LastUsed, Generation; }
    private readonly Dictionary<LodPatchId, Tile> _tiles = [];
    private readonly HashSet<LodPatchId> _split = [];
    private readonly List<(LodPatchId Id, double Priority)> _wanted = [];
    private readonly List<LodPatchId> _visible = [];
    private readonly Vector4[] _planes = new Vector4[4];
    private SurfaceShape _shape = shape;
    private Vec3d _camera; private double _pixelsPerRadian, _cellPixels, _occluder, _tileSeconds = .001; private long _frame, _generation;

    internal IReadOnlyList<LodPatchId> Visible => _visible;
    internal int Resident => _tiles.Count;
    internal double Radius => _shape.Radius;

    /// <summary>Keeps drawing the old tiles while replacements for the new shape are built.</summary>
    internal void Reshape(SurfaceShape next) { _shape = next; _generation++; }

    /// <summary>Selects tiles for a camera and builds what is missing within the frame's budget.</summary>
    /// <param name="planes">Side planes of the view frustum in body axes, camera at the origin, pointing inwards.</param>
    internal void Update(in Vec3d cameraBodyFixed, ReadOnlySpan<Vector4> planes, double pixelsPerRadian, double cellPixels)
    {
        _camera = cameraBodyFixed; _pixelsPerRadian = pixelsPerRadian; _cellPixels = cellPixels; planes.CopyTo(_planes); _frame++;
        _occluder = OccluderRadius(_shape);
        bool cold = _tiles.Count == 0; long start = Stopwatch.GetTimestamp();
        if (cold) Build([.. RootIds()]);
        // The first view of a body settles before it is shown; later changes stream in.
        for (int pass = 0; pass < (cold ? MaxDepth + 2 : 1); pass++)
        {
            Select(); if (_wanted.Count == 0) break;
            _wanted.Sort((a, b) => b.Priority.CompareTo(a.Priority)); int limit = cold ? 512 : Math.Clamp((int)(BuildBudgetSeconds / Math.Max(1e-6, _tileSeconds)), 2, 32);
            var batch = new LodPatchId[Math.Min(limit, _wanted.Count)]; for (int i = 0; i < batch.Length; i++) batch[i] = _wanted[i].Id;
            Build(batch);
            if (cold && Stopwatch.GetElapsedTime(start).TotalSeconds > 1.5) break;
        }
        if (cold) Select();
        if (_frame % 64 == 0 && _tiles.Count > MaxResident / 2) Evict();
    }

    private static IEnumerable<LodPatchId> RootIds() { for (int face = 0; face < 6; face++) yield return new(face, 0, 0, 0); }

    private void Select() { _visible.Clear(); _wanted.Clear(); foreach (var id in RootIds()) Visit(id, true); }

    private void Visit(in LodPatchId id, bool inView)
    {
        var tile = _tiles[id]; tile.LastUsed = _frame;
        double edge = 2 * _shape.Radius / (1 << id.Depth), distance = (_camera - tile.Origin).Length;
        // A coarse tile can step over a peak that its children will find.
        double unseen = _shape.Height is null ? 0 : Math.Min(_shape.Amplitude, edge / Grid * .7);
        if (BeyondHorizon(_camera, _occluder, tile.Origin, tile.BoundRadius, _shape.Radius + tile.MaxHeight + unseen)) return;
        inView = inView && InView(tile, unseen);
        double near = Math.Max(1, distance - tile.BoundRadius), cell = edge / Grid, pixels;
        if (_shape.Height is null) pixels = cell * cell / (8 * _shape.Radius) / near * _pixelsPerRadian / .4 * _cellPixels; else pixels = cell / near * _pixelsPerRadian;
        // Ground outside the view stays one step coarser: cheap to keep, and a turning camera finds something there.
        bool split = id.Depth < MaxDepth && cell > SmallestCell * 2 && pixels > _cellPixels * (inView ? 1 : 2.4) * (_split.Contains(id) ? .85 : 1);
        if (split)
        {
            bool ready = true;
            for (int i = 0; i < 4; i++) { var child = id.Child(i); if (!_tiles.TryGetValue(child, out var known)) { ready = false; _wanted.Add((child, pixels * (inView ? 100 : 1))); } else known.LastUsed = _frame; }
            if (ready) { _split.Add(id); for (int i = 0; i < 4; i++) Visit(id.Child(i), inView); return; }
        }
        else _split.Remove(id);
        if (tile.Generation != _generation) _wanted.Add((id, pixels * (inView ? 50 : .5)));
        if (inView) _visible.Add(id);
    }

    /// <summary>Only what is certainly solid may hide a tile: the sea, or the deepest ground the terrain can have.</summary>
    internal static double OccluderRadius(SurfaceShape shape) => shape.Radius + (shape.OceanLevel ?? (shape.Height is null ? 0 : -shape.Amplitude));

    /// <summary>True when a solid sphere hides everything within <paramref name="bound"/> of a tile's origin
    /// that stays below <paramref name="topRadius"/>.</summary>
    internal static bool BeyondHorizon(in Vec3d camera, double occluder, in Vec3d origin, double bound, double topRadius)
    {
        double eye = camera.Length; if (eye <= occluder) return false;
        double angle = Math.Acos(Math.Clamp(Vec3d.Dot(camera.Normalized(), origin.Normalized()), -1, 1)), span = Math.Asin(Math.Min(1, bound / origin.Length));
        return angle - span > Math.Acos(occluder / eye) + Math.Acos(Math.Min(1, occluder / topRadius));
    }

    private bool InView(Tile tile, double margin)
    {
        var center = CameraRelative.ToRenderPosition(tile.Origin, _camera);
        foreach (var plane in _planes) if (plane.X * center.X + plane.Y * center.Y + plane.Z * center.Z < -(tile.BoundRadius + margin)) return false;
        return true;
    }

    private void Build(LodPatchId[] ids)
    {
        long start = Stopwatch.GetTimestamp(); var built = new SurfaceTile[ids.Length]; var source = _shape;
        if (ids.Length < 2) for (int i = 0; i < ids.Length; i++) built[i] = BuildTile(source, ids[i]); else Parallel.For(0, ids.Length, i => built[i] = BuildTile(source, ids[i]));
        foreach (var data in built) Upload(data);
        _tileSeconds += (Stopwatch.GetElapsedTime(start).TotalSeconds / ids.Length - _tileSeconds) * .2;
    }

    private unsafe void Upload(SurfaceTile data)
    {
        if (!_tiles.TryGetValue(data.Id, out var tile))
        {
            _tiles[data.Id] = tile = new(); gl.CreateVertexArrays(1, out tile.Vao); gl.CreateBuffers(1, out tile.Vbo);
            gl.VertexArrayVertexBuffer(tile.Vao, 0, tile.Vbo, 0, FloatsPerVertex * sizeof(float)); gl.VertexArrayElementBuffer(tile.Vao, indexBuffer);
            for (uint a = 0; a < 3; a++) { gl.EnableVertexArrayAttrib(tile.Vao, a); gl.VertexArrayAttribFormat(tile.Vao, a, a == 2 ? 1 : 3, VertexAttribType.Float, false, a * 3 * sizeof(float)); gl.VertexArrayAttribBinding(tile.Vao, a, 0); }
        }
        fixed (float* p = data.Vertices) gl.NamedBufferData(tile.Vbo, (nuint)(data.Vertices.Length * sizeof(float)), p, GLEnum.StaticDraw);
        tile.Origin = data.Origin; tile.BoundRadius = data.BoundRadius; tile.MaxHeight = data.MaxHeight; tile.Skirt = data.Skirt; tile.Generation = _generation; tile.LastUsed = _frame;
    }

    private void Evict()
    {
        var old = new List<LodPatchId>(); foreach (var (id, tile) in _tiles) if (id.Depth > 0 && _frame - tile.LastUsed > KeepFrames) old.Add(id);
        foreach (var id in old) { Free(_tiles[id]); _tiles.Remove(id); _split.Remove(id); }
    }

    /// <summary>Pose of a tile for drawing.</summary>
    internal (uint Vao, Vec3d Origin, double Skirt) this[LodPatchId id] { get { var tile = _tiles[id]; return (tile.Vao, tile.Origin, tile.Skirt); } }

    internal static int IndexCount { get; } = Grid * Grid * 6 + 4 * Grid * 12;
    /// <summary>The one index buffer every tile shares.</summary>
    internal static unsafe uint CreateIndices(GL gl)
    {
        var indices = BuildIndices(); gl.CreateBuffers(1, out uint buffer);
        fixed (ushort* p = indices) gl.NamedBufferStorage(buffer, (nuint)(indices.Length * sizeof(ushort)), p, BufferStorageMask.None);
        return buffer;
    }

    internal static ushort[] BuildIndices()
    {
        const int row = Grid + 1; var list = new List<ushort>(IndexCount); void Add(params int[] values) { foreach (int v in values) list.Add((ushort)v); }
        for (int j = 0; j < Grid; j++) for (int i = 0; i < Grid; i++) { int a = j * row + i, c = a + row; Add(a, a + 1, c + 1, a, c + 1, c); }
        for (int edge = 0; edge < 4; edge++)
            for (int i = 0; i < Grid; i++)
            {
                int t0 = EdgeVertex(edge, i), t1 = EdgeVertex(edge, i + 1), b0 = row * row + edge * row + i, b1 = b0 + 1;
                Add(t0, t1, b1, t0, b1, b0, t0, b1, t1, t0, b0, b1);   // both windings: a crack can be seen from either side
            }
        return [.. list];
    }
    private static int EdgeVertex(int edge, int i) => edge switch { 0 => i, 1 => Grid * (Grid + 1) + i, 2 => i * (Grid + 1), _ => i * (Grid + 1) + Grid };

    /// <summary>Samples one tile. Pure apart from the shape's functions.</summary>
    internal static SurfaceTile BuildTile(SurfaceShape shape, in LodPatchId id)
    {
        const int row = Grid + 1, wide = Grid + 3; double cells = 1 << id.Depth, step = 2 / cells / Grid, u0 = -1 + id.X * 2 / cells, v0 = -1 + id.Y * 2 / cells; int face = id.Face;
        double floor = shape.OceanLevel ?? double.NegativeInfinity;
        // One ring beyond the edge gives neighbouring tiles identical normals along their seam.
        bool flat = shape.Height is null; var points = new Vec3d[wide * wide]; var solid = new double[wide * wide]; double top = 0;
        for (int j = 0; j < wide; j++)
            for (int i = 0; i < wide; i++)
            {
                var direction = LodSphereGeometry.FaceDirection(face, u0 + (i - 1) * step, v0 + (j - 1) * step); // Terrain is the costly part, so the sea floor is only asked for where there is sea.
                double height = flat ? 0 : shape.Height!(direction); solid[j * wide + i] = height <= floor && shape.SolidHeight is { } deep && !flat ? deep(direction) : height; height = Math.Max(height, floor); top = Math.Max(top, height);
                points[j * wide + i] = direction * (shape.Radius + (flat && floor > double.NegativeInfinity ? floor : height));
            }
        var middle = points[(Grid / 2 + 1) * wide + Grid / 2 + 1]; double bound = 0; var vertices = new float[(row * row + 4 * row) * FloatsPerVertex];
        for (int j = 0; j < row; j++)
            for (int i = 0; i < row; i++)
            {
                int k = (j + 1) * wide + i + 1; var point = points[k]; var normal = flat ? point.Normalized() : Vec3d.Cross(points[k + 1] - points[k - 1], points[k + wide] - points[k - wide]).Normalized();
                bound = Math.Max(bound, (point - middle).LengthSquared); Write(vertices, j * row + i, point - middle, normal, solid[k]);
            }
        // Skirts hide the hairline gaps between neighbours of different detail.
        double edge = 2 * shape.Radius / cells, drop = Math.Min(edge * .12, edge * edge / (8 * shape.Radius) + shape.Amplitude * 2 + 5);
        for (int side = 0; side < 4; side++)
            for (int i = 0; i < row; i++)
            {
                int source = EdgeVertex(side, i), target = row * row + side * row + i; Array.Copy(vertices, source * FloatsPerVertex, vertices, target * FloatsPerVertex, FloatsPerVertex);
                var down = CameraRelative.ToRenderDirection(points[(source / row + 1) * wide + source % row + 1].Normalized() * -drop);
                vertices[target * FloatsPerVertex] += down.X; vertices[target * FloatsPerVertex + 1] += down.Y; vertices[target * FloatsPerVertex + 2] += down.Z;
            }
        return new(id, middle, Math.Sqrt(bound) + drop, top, drop, vertices);
    }
    private static void Write(float[] target, int vertex, in Vec3d offset, in Vec3d normal, double height)
    {
        Vector3 o = CameraRelative.ToRenderDirection(offset), n = CameraRelative.ToRenderDirection(normal); int at = vertex * FloatsPerVertex;
        target[at] = o.X; target[at + 1] = o.Y; target[at + 2] = o.Z; target[at + 3] = n.X; target[at + 4] = n.Y; target[at + 5] = n.Z; target[at + 6] = (float)height;
    }

    internal static readonly Vec3d[][] Turns =
    [
        [new(.36, .48, -.8), new(-.8, .6, 0), new(.48, .64, .6)],
        [new(.6, 0, .8), new(.64, .6, -.48), new(-.48, .8, .36)],
        [new(.8, -.36, .48), new(.6, .48, -.64), new(0, .8, .6)],
    ];
    /// <summary>Position of a tile's origin inside each repeating detail texture, reduced in double precision so
    /// that centimetre detail stays put on a planet hundreds of kilometres across. Mirrors planet.frag.</summary>
    internal static void DetailOrigins(in Vec3d origin, Span<Vector3> result)
    {
        for (int k = 0; k < DetailOctaves; k++)
        {
            var c = Turns[k % 3]; double period = DetailBase * Math.Pow(DetailRatio, k); var turned = (c[0] * origin.X + c[1] * origin.Y + c[2] * origin.Z) / period;
            result[k] = CameraRelative.ToRenderDirection(new(turned.X - Math.Floor(turned.X), turned.Y - Math.Floor(turned.Y), turned.Z - Math.Floor(turned.Z)));
        }
    }

    private void Free(Tile tile) { gl.DeleteVertexArray(tile.Vao); gl.DeleteBuffer(tile.Vbo); }
    public void Dispose() { foreach (var tile in _tiles.Values) Free(tile); _tiles.Clear(); }
}
