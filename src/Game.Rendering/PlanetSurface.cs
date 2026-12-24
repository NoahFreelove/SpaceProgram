using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;

namespace Game.Rendering;

internal readonly record struct TileOrder(PlanetSurface Surface, LodPatchId Id, SurfaceShape Shape, double Priority) : IOrder<TileOrder>
{
    public bool Matches(in TileOrder other) => Id == other.Id && ReferenceEquals(Surface, other.Surface);
}

/// <summary>What the background is asked for when two pictures are painted in turn, as on the start screen: a globe, and small pictures of the other worlds.</summary>
/// <remarks>Every picture replaces the wish list. What the picture before it still lacks, on bodies that are not in this one, stays on the list; otherwise
/// nobody would ever build it.</remarks>
internal sealed class TileWishes
{
    private readonly List<TileOrder> _before = [], _all = [];

    /// <param name="orders">What this picture lacks.</param>
    /// <param name="here">Whether a surface is in this picture.</param>
    internal List<TileOrder> With(List<TileOrder> orders, Func<PlanetSurface, bool> here)
    {
        _all.Clear(); _all.AddRange(orders); foreach (var order in _before) if (!here(order.Surface)) _all.Add(order);
        _before.Clear(); _before.AddRange(orders); return _all;
    }
    /// <summary>Has been built.</summary>
    internal void Done(in TileOrder order) { for (int i = _before.Count - 1; i >= 0; i--) if (_before[i].Matches(order)) _before.RemoveAt(i); }
    internal void Forget(PlanetSurface surface) { for (int i = _before.Count - 1; i >= 0; i--) if (ReferenceEquals(_before[i].Surface, surface)) _before.RemoveAt(i); }
    internal void Clear() => _before.Clear();
}

/// <summary>A tile that is ready to draw.</summary>
internal sealed class SurfaceTile(LodPatchId id, SurfaceTile? parent, int slot)
{
    internal readonly LodPatchId Id = id; internal readonly SurfaceTile? Parent = parent; internal readonly int Slot = slot;
    internal readonly SurfaceTile?[] Children = new SurfaceTile?[4];
    internal Vec3d Origin, Direction; internal double BoundRadius, MaxHeight, Lowest, Skirt, Distance; internal long LastUsed;
    /// <summary>0 has the parent's shape and shading, 1 its own.</summary>
    internal float Morph = 1;
    /// <summary>Its children are drawn instead of it.</summary>
    internal bool Split;
    /// <summary>The ground has changed since this was built.</summary>
    internal bool Stale;
    internal bool HasChildren => Children[0] is not null || Children[1] is not null || Children[2] is not null || Children[3] is not null;
}

/// <summary>
/// Adaptive cubed-sphere terrain of one body. Tiles are chosen so that mesh cells keep a steady size
/// on screen, which real relief needs (the engine's LodSphereGeometry only bounds sphere curvature).
/// </summary>
/// <remarks>A tile is replaced by its four children only once all four exist, so there are never holes or
/// overlaps. The children start in their parent's shape and grow into their own, and shrink back before the
/// parent returns, so detail never pops.</remarks>
internal sealed class PlanetSurface(SurfaceShape shape)
{
    internal const int MaxDepth = 17;
    private const double SmallestCell = 2.5;
    /// <summary>Depth of the tiles right at the camera's feet.</summary>
    internal static int FinestDepth(double radius) { int depth = 0; while (depth < MaxDepth && TerrainTile.EdgeMeters(radius, depth) / TerrainTile.Grid > SmallestCell * 2) depth++; return depth; }

    private readonly SurfaceTile?[] _roots = new SurfaceTile?[6];
    private readonly Dictionary<LodPatchId, SurfaceTile> _tiles = [];
    private readonly Vector4[] _planes = new Vector4[4];
    private Vec3d _camera, _cameraDirection; private double _pixelsPerRadian, _cellPixels, _eyeAngle, _eye, _occluder; private float _step; private long _frame;
    private List<TileOrder> _orders = null!;

    internal SurfaceShape Shape { get; private set; } = shape;
    /// <summary>Tiles to draw, near first.</summary>
    internal List<SurfaceTile> Visible { get; } = [];
    /// <summary>Tiles beside and behind the camera. They still cast shadows.</summary>
    internal List<SurfaceTile> Hidden { get; } = [];
    internal int Resident => _tiles.Count;
    internal int Missing { get; private set; }
    /// <summary>Mean height, and how far from it the ground usually lies. Single peaks far exceed this.</summary>
    internal (double Mean, double Spread) Typical { get; private set; } = (0, Math.Max(1, shape.Amplitude * .25));
    private readonly (double Sum, double Squares)[] _heights = new (double, double)[6];
    /// <summary>False until the six root tiles exist.</summary>
    internal bool Ready => Array.TrueForAll(_roots, static r => r is not null);
    internal IEnumerable<SurfaceTile> Tiles => _tiles.Values;

    /// <summary>Switches to a new ground. Tiles it does not touch stay; the others are drawn as they were until replaced.</summary>
    internal void Reshape(SurfaceShape next)
    {
        var old = Shape; Shape = next; if (ReferenceEquals(old.Ground, next.Ground) && old.OceanLevel == next.OceanLevel) return;
        var changes = old.OceanLevel == next.OceanLevel && old.Ground is { } before && next.Ground is { } now ? now.ChangesSince(before) : null;
        foreach (var tile in _tiles.Values) tile.Stale |= changes is null || Touches(tile, changes);
    }
    private bool Touches(SurfaceTile tile, IReadOnlyList<(Vec3d Direction, double Radius)> circles)
    {
        foreach (var (direction, radius) in circles) if (Math.Acos(Math.Clamp(Vec3d.Dot(tile.Direction, direction), -1, 1)) * Shape.Radius < tile.BoundRadius * 1.1 + radius) return true;
        return false;
    }

    /// <summary>Selects tiles for a camera and orders what is missing.</summary>
    /// <param name="planes">Side planes of the view frustum in body axes, camera at the origin, pointing inwards.</param>
    /// <param name="morphStep">Share of the way from parent to child covered this frame; 1 switches at once.</param>
    /// <summary>What moves this ground up and down as it is drawn, so that nothing is left out that can be seen.</summary>
    internal MoltenWorld? Melt { get; set; }

    internal void Update(in Vec3d cameraBodyFixed, ReadOnlySpan<Vector4> planes, double pixelsPerRadian, double cellPixels, float morphStep, long frame, List<TileOrder> orders)
    {
        _camera = cameraBodyFixed; _pixelsPerRadian = pixelsPerRadian; _cellPixels = cellPixels; planes.CopyTo(_planes); _step = morphStep; _frame = frame; _orders = orders;
        _occluder = Shape.Occluder; _eye = _camera.Length; _cameraDirection = _camera / Math.Max(1, _eye); _eyeAngle = Math.Acos(Math.Min(1, _occluder / Math.Max(_occluder, _eye))); int before = orders.Count;
        Visible.Clear(); Hidden.Clear();
        for (int face = 0; face < 6; face++) if (_roots[face] is { } root) Visit(root, true); else orders.Add(new(this, new(face, 0, 0, 0), Shape, 1e12));
        Missing = orders.Count - before; Visible.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
    }

    private void Visit(SurfaceTile tile, bool inView)
    {
        tile.LastUsed = _frame; double radius = Shape.Radius, edge = TerrainTile.EdgeMeters(radius, tile.Id.Depth), cell = edge / TerrainTile.Grid; bool flat = Shape.Ground is null;
        // A coarse tile can step over a peak that its children will find.
        double unseen = flat ? 0 : Math.Min(Shape.Amplitude, cell * .7); if (Melt is { } melt) unseen += melt.Moved(tile.Direction, Math.Min(1, tile.BoundRadius / radius));
        if (_eye > _occluder && BeyondHorizon(_cameraDirection, _eyeAngle, _occluder, tile.Direction, tile.BoundRadius / tile.Origin.Length, radius + tile.MaxHeight + unseen)) { tile.Morph = 1; return; }
        inView = inView && InView(tile, unseen); double distance = (_camera - tile.Origin).Length, near = Math.Max(1, distance - tile.BoundRadius); tile.Distance = near;
        double pixels = flat ? cell * cell / (8 * radius) / near * _pixelsPerRadian / .4 * _cellPixels : cell / near * _pixelsPerRadian;
        // Ground outside the view stays one step coarser: cheap to keep, and a turning camera finds something there.
        double wish = _cellPixels * (inView ? 1 : 2.4); bool want = tile.Id.Depth < MaxDepth && cell > SmallestCell * 2 && pixels > wish * (tile.Split ? .85 : 1);
        if (tile.Stale) _orders.Add(new(this, tile.Id, Shape, pixels * (inView ? 80 : .5)));
        if (want)
        {
            bool ready = true;
            for (int i = 0; i < 4; i++) if (tile.Children[i] is { } child) child.LastUsed = _frame; else { ready = false; _orders.Add(new(this, tile.Id.Child(i), Shape, pixels * (inView ? 100 : 1))); }
            if (ready && !tile.Split && (tile.Morph > .6f || !inView || pixels > wish * 3)) { tile.Split = true; float start = inView && pixels < wish * 5 ? 0 : 1; foreach (var child in tile.Children) child!.Morph = start; }
        }
        if (tile.Split)
        {
            bool leaves = true; foreach (var child in tile.Children) leaves &= !child!.Split;
            if (!want && leaves)
            {
                bool merged = true; foreach (var child in tile.Children) { child!.Morph = inView ? Math.Max(0, child.Morph - _step) : 0; merged &= child.Morph == 0; }
                if (merged) { tile.Split = false; foreach (var child in tile.Children) child!.Morph = 1; }
            }
            else foreach (var child in tile.Children) child!.Morph = Math.Min(1, child.Morph + _step);
        }
        if (tile.Split) foreach (var child in tile.Children) Visit(child!, inView); else (inView ? Visible : Hidden).Add(tile);
    }

    /// <summary>True when a solid sphere hides everything within <paramref name="bound"/> of a tile's origin
    /// that stays below <paramref name="topRadius"/>.</summary>
    internal static bool BeyondHorizon(in Vec3d camera, double occluder, in Vec3d origin, double bound, double topRadius)
    {
        double eye = camera.Length; if (eye <= occluder) return false;
        return BeyondHorizon(camera / eye, Math.Acos(occluder / eye), occluder, origin.Normalized(), bound / origin.Length, topRadius);
    }
    private static bool BeyondHorizon(in Vec3d eye, double eyeAngle, double occluder, in Vec3d direction, double span, double topRadius) =>
        Math.Acos(Math.Clamp(Vec3d.Dot(eye, direction), -1, 1)) - Math.Asin(Math.Min(1, span)) > eyeAngle + Math.Acos(Math.Min(1, occluder / topRadius));

    private bool InView(SurfaceTile tile, double margin)
    {
        var center = CameraRelative.ToRenderPosition(tile.Origin, _camera);
        foreach (var plane in _planes) if (plane.X * center.X + plane.Y * center.Y + plane.Z * center.Z < -(tile.BoundRadius + margin)) return false;
        return true;
    }

    /// <summary>Takes in a finished tile. Null when it is no longer wanted; otherwise the tile whose slot should receive the data.</summary>
    /// <param name="rent">Finds a free slot, or returns -1.</param>
    /// <param name="giveBack">Takes a rented slot that turned out not to be needed.</param>
    internal SurfaceTile? Accept(TileData data, Func<int> rent, Action<int> giveBack)
    {
        if (!_tiles.TryGetValue(data.Id, out var tile))
        {
            SurfaceTile? parent = null; if (data.Id.Depth > 0 && !_tiles.TryGetValue(data.Id.Parent(), out parent)) return null;
            int slot = rent(); if (slot < 0) return null;
            // Making room may have taken the parent.
            if (parent is not null && !_tiles.ContainsKey(parent.Id)) { giveBack(slot); return null; }
            tile = new(data.Id, parent, slot) { LastUsed = _frame }; _tiles[data.Id] = tile;
            if (parent is null) _roots[data.Id.Face] = tile; else parent.Children[data.Id.X & 1 | (data.Id.Y & 1) << 1] = tile;
        }
        if (data.Id.Depth == 0) Measure(data);
        tile.Origin = data.Origin; tile.Direction = data.Up; tile.BoundRadius = data.BoundRadius; tile.MaxHeight = data.MaxHeight; tile.Lowest = data.Lowest; tile.Skirt = data.Skirt;
        tile.Stale = !ReferenceEquals(data.Shape.Ground, Shape.Ground) && (data.Shape.OceanLevel != Shape.OceanLevel || data.Shape.Ground is null || Shape.Ground?.ChangesSince(data.Shape.Ground) is not { } changes || Touches(tile, changes));
        return tile;
    }

    private void Measure(TileData root)
    {
        const int count = TerrainTile.Row * TerrainTile.Row; double sum = 0, squares = 0; for (int i = 0; i < count; i++) { double h = root.Vertices[i * TerrainTile.FloatsPerVertex + 3]; sum += h; squares += h * h; }
        _heights[root.Id.Face] = (sum / count, squares / count); sum = squares = 0; foreach (var (s, q) in _heights) { sum += s / 6; squares += q / 6; }
        Typical = (sum, Math.Max(1, Math.Sqrt(Math.Max(0, squares - sum * sum))));
    }

    /// <summary>Forgets a leaf of the tree. The caller owns its slot afterwards.</summary>
    internal void Remove(SurfaceTile tile)
    {
        _tiles.Remove(tile.Id);
        if (tile.Parent is not { } parent) { _roots[tile.Id.Face] = null; return; }
        parent.Children[tile.Id.X & 1 | (tile.Id.Y & 1) << 1] = null; parent.Split = false;
    }
}
