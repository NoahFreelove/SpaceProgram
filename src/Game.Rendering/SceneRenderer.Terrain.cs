using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// The solid surface of every body: which tiles exist, where they live on the GPU, and drawing them.
public sealed partial class SceneRenderer
{
    private const double MorphSeconds = .35, UploadMilliseconds = 2.5;
    private const int MostUploads = 14;

    [StructLayout(LayoutKind.Sequential)]
    private struct TileDraw { internal Vector4 Origin; internal int Slot, Parent, ChildX, ChildY; }
    [StructLayout(LayoutKind.Sequential)]
    private struct IndirectCommand { internal uint Count, Instances, FirstIndex; internal int BaseVertex; internal uint BaseInstance; }

    private readonly Dictionary<string, PlanetSurface> _surfaces = new(StringComparer.Ordinal);
    private readonly List<TileOrder> _orders = []; private readonly TileWishes _wishes = new(); private Func<PlanetSurface, bool>? _inPicture;
    private readonly List<(PlanetSurface Surface, SurfaceTile Tile)> _idle = [];
    private readonly List<TileDraw> _tileDraws = [];
    private readonly List<double> _tileReach = [];
    private readonly List<IndirectCommand> _commands = [];
    private BackgroundBuilder<TileOrder, TileData> _factory = null!; private TilePool _pool = null!; private Func<int> _rent = null!; private Action<int> _giveBack = null!;
    private int _tileSide = 65; private uint _tileIndices, _drawBuffer, _commandBuffer; private int _drawCapacity;
    private double _crowding = 1; private long _terrainFrame, _lastTerrain; private int _tilesBuilt;

    /// <summary>Waits in every frame until the ground is complete, for screenshots that must look the same each time.</summary>
    public bool WaitForTerrain { get; set; }
    /// <summary>Terrain tiles currently held on the GPU, over all bodies.</summary>
    public int ResidentTiles => _pool.Slots - _pool.Free;
    /// <summary>Terrain tiles built since the renderer was made.</summary>
    public int TilesBuilt => _tilesBuilt;
    /// <summary>Terrain tiles the last frame would have liked but had to draw coarser.</summary>
    public int TilesMissing => _orders.Count;

    private unsafe void CreateTerrain()
    {
        var indices = TerrainTile.BuildIndices(); _gl.CreateBuffers(1, out _tileIndices); fixed (ushort* p = indices) _gl.NamedBufferStorage(_tileIndices, (nuint)(indices.Length * sizeof(ushort)), p, BufferStorageMask.None);
        _factory = new("terrain", Math.Clamp(Environment.ProcessorCount - 4, 1, 9), (order, tile) => TerrainTile.Build(tile, order.Shape, order.Id, Volatile.Read(ref _tileSide))); _rent = RentSlot; _giveBack = slot => _pool.Release(slot); ResetTerrain();
    }
    private void ResetTerrain()
    {
        _pool?.Dispose(); _surfaces.Clear(); _awaited.Clear(); _orders.Clear(); _wishes.Clear(); _factory.Publish(_orders); var s = Settings; Volatile.Write(ref _tileSide, s.TileMaps); _pool = new(_gl, _tileIndices, s.TileSlots, s.TileMaps); _patterns.SetAnisotropy(GrainReads(_quality));
    }

    private static SurfaceShape ShapeOf(in PlanetInstance planet)
    {
        var look = planet.Appearance; if (look.Kind is PlanetKind.GasGiant or PlanetKind.Star) return new(planet.Radius, null, null);
        var ground = planet.Ground ?? (planet.HeightAt is { } height && planet.HeightAmplitude > 0 ? new FunctionGround(planet.SolidHeightAt ?? height, planet.HeightAmplitude, planet.SurfaceGeneration) : null);
        return new(planet.Radius, ground, ground is null ? null : look.Ocean?.LevelMeters);
    }

    /// <summary>Collects finished tiles, chooses what to draw and orders what is missing.</summary>
    private void UpdateTerrain()
    {
        long now = Stopwatch.GetTimestamp(); double elapsed = Stopwatch.GetElapsedTime(_lastTerrain, now).TotalSeconds; _lastTerrain = now; float step = WaitForTerrain ? 1 : (float)Math.Clamp(elapsed / MorphSeconds, .01, .2);
        // Ordering the visible bodies near first saves shading.
        _order.Clear(); foreach (var body in _bodies) if (!body.IsStar && !body.AsPoint) _order.Add(body); _order.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        CollectTiles(now); SelectTiles(step);
        if (WaitForTerrain) while ((_orders.Count > 0 || _factory.Busy) && Stopwatch.GetElapsedTime(now).TotalSeconds < 20) { Thread.Sleep(1); CollectTiles(null); SelectTiles(1); Relax(); }
        Relax();
    }
    private void Relax() => _crowding = Crowding(_crowding, _pool.Free, _pool.Slots, _orders.Count);

    /// <summary>How much coarser the ground is drawn than wished, so that what is on screen fits the pool. It holds still between
    /// nearly full and comfortable: without that gap a full pool builds and discards the same tiles for ever.</summary>
    internal static double Crowding(double now, int free, int slots, int missing) =>
        Math.Clamp(now * (free < slots / 20 && missing > 0 ? 1.02 : free > slots / 5 ? .995 : 1), 1, 4);

    private void CollectTiles(long? started)
    {
        for (int i = 0; (started is null || i < MostUploads && Stopwatch.GetElapsedTime(started.Value).TotalMilliseconds < UploadMilliseconds) && _factory.TryCollect(out var order, out var built); i++)
        {
            _wishes.Done(order);
            // Tiles ordered before a change of quality or of world have nowhere to go.
            if (built.Side == _pool.Side && (_surfaces.ContainsValue(order.Surface) || IsAwaited(order.Surface)) && order.Surface.Accept(built, _rent, _giveBack) is { } tile) { _pool.Upload(tile.Slot, built); _tilesBuilt++; }
            _factory.Return(built);
        }
    }

    private void SelectTiles(float step)
    {
        _orders.Clear(); _terrainFrame++; Span<Vector4> planes = stackalloc Vector4[4];
        foreach (var body in _order)
        {
            var planet = body.Instance; if (!_surfaces.TryGetValue(planet.Name, out var surface) || surface.Shape.Radius != planet.Radius || surface.Shape.Ground is null != body.Shape.Ground is null) { if (surface is not null) Forget(surface); _surfaces[planet.Name] = surface = Awaited(planet) ?? new(body.Shape); }
            surface.Reshape(body.Shape); surface.Melt = MeltOf(body); FrustumPlanes(planet.Orientation, planes);
            surface.Update(planet.Orientation.Conjugate().Rotate(_view.Camera.WorldPosition - planet.Position), planes, 1 / _frame.Quality.W, Settings.CellPixels * _crowding, step, _terrainFrame, _orders);
        }
        SelectAwaited(planes, step); _factory.Publish(_wishes.With(_orders, _inPicture ??= InPicture));
    }
    private bool InPicture(PlanetSurface surface) { foreach (var body in _order) if (ReferenceEquals(_surfaces[body.Instance.Name], surface)) return true; return IsAwaited(surface); }
    private void Forget(PlanetSurface surface) { _wishes.Forget(surface); foreach (var tile in surface.Tiles) _pool.Release(tile.Slot); }

    /// <summary>A free slot, taken from the tiles unused for longest when there is none.</summary>
    private int RentSlot()
    {
        if (_pool.TryRent(out int slot)) return slot;
        _idle.Clear(); foreach (var surface in AllSurfaces()) foreach (var tile in surface.Tiles) if (!tile.HasChildren && tile.LastUsed < _terrainFrame - 2) _idle.Add((surface, tile));
        _idle.Sort(static (a, b) => a.Tile.LastUsed != b.Tile.LastUsed ? a.Tile.LastUsed.CompareTo(b.Tile.LastUsed) : b.Tile.Id.Depth.CompareTo(a.Tile.Id.Depth));
        for (int i = 0; i < _idle.Count && i < _pool.Slots / 16; i++) { _idle[i].Surface.Remove(_idle[i].Tile); _pool.Release(_idle[i].Tile.Slot); }
        return _pool.TryRent(out slot) ? slot : -1;
    }

    /// <summary>Lists every tile that some pass will draw this frame and hands the lists to the GPU.</summary>
    private void PrepareTiles()
    {
        _tileDraws.Clear(); _tileReach.Clear(); _commands.Clear(); foreach (var body in _order) foreach (var tile in _surfaces[body.Instance.Name].Visible) AddTile(body, tile);
        PlanRelief(); PlanPortrait(); if (_commands.Count > 0) UploadDraws();
    }
    private void AddTile(BodyFrame body, SurfaceTile tile)
    {
        var planet = body.Instance; _commands.Add(new() { Count = TerrainTile.IndexCount, Instances = 1, BaseVertex = tile.Slot * TerrainTile.VertexCount, BaseInstance = (uint)_tileDraws.Count });
        _tileDraws.Add(new() { Origin = new(CameraRelative.ToRenderPosition(planet.Position + planet.Orientation.Rotate(tile.Origin), _view.Camera.WorldPosition), tile.Parent is null ? 1 : tile.Morph), Slot = tile.Slot, Parent = tile.Parent?.Slot ?? -1, ChildX = tile.Id.X & 1, ChildY = tile.Id.Y & 1 });
        _tileReach.Add(tile.BoundRadius * 1.1 + tile.Skirt);
    }
    private void BindTiles() { _pool.Bind(); _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 5, _drawBuffer); _gl.BindBuffer(BufferTargetARB.DrawIndirectBuffer, _commandBuffer); }
    /// <summary>Commands per multi-draw call. Mesa's Intel driver rewrites long lists on the GPU, a path suspected of
    /// locking up integrated graphics; short lists do not take it.</summary>
    private const int MostDrawsAtOnce = 64;
    private unsafe void DrawTiles(int first, int count)
    {
        for (int done = 0; done < count && Has(LandscapeFeatures.Batches); done += MostDrawsAtOnce) { NextPiece(); _gl.MultiDrawElementsIndirect(PrimitiveType.Triangles, DrawElementsType.UnsignedShort, (void*)((first + done) * sizeof(IndirectCommand)), (uint)Math.Min(MostDrawsAtOnce, count - done), 0); _drawCalls++; }
        for (int i = first; i < first + count && !Has(LandscapeFeatures.Batches); i++) DrawTile(i);
        _triangles += count * TerrainTile.IndexCount / 3;
    }
    private unsafe void DrawTile(int i)
    {
        var c = _commands[i]; NextPiece(i % 16 == 0); _gl.DrawElementsInstancedBaseVertexBaseInstance(PrimitiveType.Triangles, c.Count, DrawElementsType.UnsignedShort, null, c.Instances, c.BaseVertex, c.BaseInstance); _drawCalls++;
    }
    /// <summary>Draws the ground in bands across the screen, so that even a tile that fills it is never one long piece of work.</summary>
    private void DrawTilesInBands(int first, int count)
    {
        double tan = Math.Tan(_view.Camera.VerticalFovRadians / 2); int height = _scene.Height; _gl.Enable(EnableCap.ScissorTest);
        for (int band = 0; band < GroundBands; band++)
        {
            int low = height * band / GroundBands, high = height * (band + 1) / GroundBands; _gl.Scissor(0, low, (uint)_scene.Width, (uint)(high - low));
            for (int i = first; i < first + count; i++)
            {
                var at = Vector3.TransformNormal(_tileDraws[i].Origin.AsVector3(), _viewMatrix); var rows = ScreenRows(-at.Z, at.Y, _tileReach[i], tan);
                if (rows.High * height + 1 >= low && rows.Low * height - 1 <= high) DrawTile(i);
            }
        }
        _gl.Disable(EnableCap.ScissorTest); _triangles += count * TerrainTile.IndexCount / 3;
    }

    private void RenderSurfaces()
    {
        BeginSurfaces(); int first = 0;
        foreach (var body in _order)
        {
            int count = _surfaces[body.Instance.Name].Visible.Count; if (count == 0) continue;
            DrawSurface(body, first, count, Careful && !Has(LandscapeFeatures.Batches)); first += count;
        }
        _gl.BindBuffer(BufferTargetARB.DrawIndirectBuffer, 0);
    }
    /// <summary>Most places along a pixel's strip of ground that are read for the ground patterns.</summary>
    private static float GrainReads(RenderQuality quality) => quality switch { RenderQuality.High => 12, RenderQuality.Medium => 6, _ => 2 };
    private void BeginSurfaces() { _groundNoise.Bind(2); _patterns.Bind(3); BindLighting(); ResetState(); BindTiles(); }
    private void DrawSurface(BodyFrame body, int first, int count, bool inBands)
    {
        var program = body.Look.Kind == PlanetKind.GasGiant ? _giant : !Has(LandscapeFeatures.GroundDetail) ? _planetPlain ??= ShaderProgram.Graphics(_gl, "planet.vert", "planet.frag", "GROUND", "LOW", "PLAIN")
            : _quality == RenderQuality.Low ? _planetLow : _planet; var melt = MeltOf(body); if (melt is not null) program = _planetMolten!; program = For(program, body); BindBody(body); SetLook(program, body.Look, body.Resources, body.Shape); SetSea(program, body); program.Set("uStretch", StretchOf(body.Instance.Name)); if (melt is { } molten) SetMelt(program, molten, Below(body)); program.Set("uGrain", GrainReads(_quality)); program.Set("uSheltered", ReferenceEquals(body, _host) ? 1 : 0); SetStoneShadows(program, ReferenceEquals(body, _host)); var (mean, spread) = _surfaces[body.Instance.Name].Typical; program.Set("uTypical", new Vector2((float)mean, (float)spread)); program.Use();
        if (inBands) DrawTilesInBands(first, count); else DrawTiles(first, count);
    }

    private unsafe void UploadDraws()
    {
        if (_drawCapacity < _tileDraws.Count)
        {
            _drawCapacity = Math.Max(1024, _tileDraws.Count * 3 / 2); if (_drawBuffer == 0) { _gl.CreateBuffers(1, out _drawBuffer); _gl.CreateBuffers(1, out _commandBuffer); }
            _gl.NamedBufferData(_drawBuffer, (nuint)(_drawCapacity * sizeof(TileDraw)), null, BufferUsageARB.StreamDraw); _gl.NamedBufferData(_commandBuffer, (nuint)(_drawCapacity * sizeof(IndirectCommand)), null, BufferUsageARB.StreamDraw);
        }
        _gl.InvalidateBufferData(_drawBuffer); _gl.InvalidateBufferData(_commandBuffer);
        fixed (TileDraw* p = CollectionsMarshal.AsSpan(_tileDraws)) _gl.NamedBufferSubData(_drawBuffer, 0, (nuint)(_tileDraws.Count * sizeof(TileDraw)), p);
        fixed (IndirectCommand* p = CollectionsMarshal.AsSpan(_commands)) _gl.NamedBufferSubData(_commandBuffer, 0, (nuint)(_commands.Count * sizeof(IndirectCommand)), p);
    }

    private void FrustumPlanes(in QuatD bodyOrientation, Span<Vector4> planes)
    {
        var camera = _view.Camera; double t = Math.Tan(camera.VerticalFovRadians / 2), s = t * Width / Height; var toBody = bodyOrientation.Conjugate(); int n = 0;
        foreach (var normal in (ReadOnlySpan<Vec3d>)[new(1, 0, -s), new(-1, 0, -s), new(0, 1, -t), new(0, -1, -t)]) planes[n++] = new(CameraRelative.ToRenderDirection(toBody.Rotate(camera.WorldOrientation.Rotate(normal.Normalized()))), 0);
    }

    private void DisposeTerrain() { _factory.Dispose(); _pool.Dispose(); _gl.DeleteBuffer(_tileIndices); if (_drawBuffer != 0) { _gl.DeleteBuffer(_drawBuffer); _gl.DeleteBuffer(_commandBuffer); } }
}
