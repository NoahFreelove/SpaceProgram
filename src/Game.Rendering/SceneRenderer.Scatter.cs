using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>A patch of plants and stones that is ready to draw.</summary>
internal sealed class ScatterPatch(int slot) { internal readonly int Slot = slot; internal Vec3d Origin; internal double Bound; internal readonly int[] Counts = new int[ScatterPatchData.KindCount]; internal long LastUsed; internal bool Stale; internal int Edition; }

internal readonly record struct ScatterOrder(int Layer, LodPatchId Id, SurfaceShape Shape, PlanetAppearance Look, double Priority) : IOrder<ScatterOrder>
{
    public bool Matches(in ScatterOrder other) => Layer == other.Layer && Id == other.Id && Shape.Radius == other.Shape.Radius;
}

// Grass, trees and stones around the camera.
public sealed partial class SceneRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ScatterBatch { internal Vector4 Origin, Body; }

    private BackgroundBuilder<ScatterOrder, ScatterPatchData> _gardener = null!; private ShaderProgram _scatter = null!, _scatterTop = null!;
    private readonly Dictionary<(int Layer, LodPatchId Id), ScatterPatch> _patches = []; private readonly List<ScatterOrder> _scatterOrders = []; private readonly List<LodPatchId> _nearPatches = [];
    private readonly List<ScatterBatch> _batches = []; private readonly List<IndirectCommand> _scatterCommands = []; private readonly Stack<int> _scatterFree = new(); private readonly List<(int, LodPatchId)> _wilted = [];
    private ScatterMeshes.Shape[] _nearShapes = [], _farShapes = [];
    private uint _scatterVao, _scatterVertices, _scatterIndices, _things, _batchBuffer, _scatterCommandBuffer; private int _scatterCapacity, _shadowBatches, _shownBatches; private string? _scatterBody; private SurfaceShape? _scatterShape; private double _treeReach;

    private unsafe void CreateScatter()
    {
        _scatter = ShaderProgram.Graphics(_gl, "scatter.vert", "scatter.frag"); _scatterTop = ShaderProgram.Graphics(_gl, "scattertop.vert", "relief.frag"); _gardener = new("scatter", Math.Clamp(Environment.ProcessorCount / 5, 1, 3), static (order, patch) => patch.Build(ScatterLayer.All[order.Layer], order.Shape, order.Look, order.Id));
        var (vertices, indices, near, far) = ScatterMeshes.Create(); _nearShapes = near; _farShapes = far; _gl.CreateBuffers(1, out _scatterVertices); _gl.CreateBuffers(1, out _scatterIndices); _gl.CreateVertexArrays(1, out _scatterVao);
        fixed (float* p = vertices) _gl.NamedBufferStorage(_scatterVertices, (nuint)(vertices.Length * sizeof(float)), p, BufferStorageMask.None); fixed (ushort* p = indices) _gl.NamedBufferStorage(_scatterIndices, (nuint)(indices.Length * sizeof(ushort)), p, BufferStorageMask.None);
        _gl.VertexArrayVertexBuffer(_scatterVao, 0, _scatterVertices, 0, ScatterMeshes.FloatsPerVertex * sizeof(float)); _gl.VertexArrayElementBuffer(_scatterVao, _scatterIndices);
        for (uint a = 0; a < 3; a++) { _gl.EnableVertexArrayAttrib(_scatterVao, a); _gl.VertexArrayAttribFormat(_scatterVao, a, a == 2 ? 4 : 3, VertexAttribType.Float, false, a * 3 * sizeof(float)); _gl.VertexArrayAttribBinding(_scatterVao, a, 0); }
        CreateStoneShadows(); const int slots = 480; _gl.CreateBuffers(1, out _things); _gl.NamedBufferStorage(_things, (nuint)((long)slots * ScatterPatchData.Capacity * sizeof(Scattered)), null, BufferStorageMask.DynamicStorageBit); for (int i = slots - 1; i >= 0; i--) _scatterFree.Push(i);
        _gl.CreateBuffers(1, out _batchBuffer); _gl.CreateBuffers(1, out _scatterCommandBuffer);
    }

    /// <summary>Chooses what to draw around the camera and collects finished patches.</summary>
    private void PlanScatter()
    {
        _batches.Clear(); _scatterCommands.Clear(); _scatterOrders.Clear(); _shadowBatches = _shownBatches = 0; _treeReach = 0; ForgetStoneShadows(); var host = _host; bool alive = host?.Look.Climate is not null; bool any = Has(LandscapeFeatures.Scatter) && host is { Shape.Ground: not null } && (alive || host.Look.Boulders > 0) && host.Altitude < host.Shape.Amplitude + 4000 && !IsAblaze(host);
        if (!any || _scatterBody != host!.Instance.Name) { foreach (var p in _patches.Values) _scatterFree.Push(p.Slot); _patches.Clear(); _scatterBody = any ? host!.Instance.Name : null; _scatterShape = any ? host!.Shape : null; }
        for (int i = 0; i < 24 && _gardener.TryCollect(out var order, out var made); i++) { if (any && ReferenceEquals(order.Look, host!.Look)) Plant(order, made); _gardener.Return(made); }
        if (!any) { _gardener.Publish(_scatterOrders); return; }
        if (!ReferenceEquals(_scatterShape!.Ground, host!.Shape.Ground)) { Trample(host.Shape.Ground!.ChangesSince(_scatterShape.Ground!), host.Shape.Radius); _scatterShape = host.Shape; }

        var planet = host.Instance; double scale = Settings.Scatter; _treeReach = alive ? ScatterLayer.All[0].Reach * scale : 0; if (WaitForTerrain) { ChoosePatches(host, scale, false); _gardener.Publish(_scatterOrders); while (_scatterOrders.Count > 0 && _gardener.Busy) if (_gardener.TryCollect(out var order, out var made)) { Plant(order, made); _gardener.Return(made); } else System.Threading.Thread.Sleep(1); _scatterOrders.Clear(); }
        ChoosePatches(host, scale, true); _gardener.Publish(_scatterOrders); _shownBatches = _batches.Count - _shadowBatches; PlanStoneShadows(host, scale);
    }

    private void ChoosePatches(BodyFrame host, double scale, bool draw)
    {
        long room = Settings.ScatterTriangles;
        var planet = host.Instance; Vec3d eye = planet.Orientation.Conjugate().Rotate(_view.Camera.WorldPosition - planet.Position); double floor = planet.Radius + host.Shape.Ground!.Sample(eye.Normalized(), 0).Height; Span<Vector4> planes = stackalloc Vector4[4]; FrustumPlanes(planet.Orientation, planes);
        foreach (var layer in ScatterLayer.All)
        {
            double reach = layer.Reach * (layer.Index == 0 ? Math.Sqrt(scale) : scale); if (reach < 30) continue; _nearPatches.Clear(); ScatterPatchData.Near(layer, planet.Radius, floor, eye, reach, _nearPatches);
            foreach (var id in _nearPatches)
            {
                double edge = TerrainTile.EdgeMeters(planet.Radius, id.Depth); if (!_patches.TryGetValue((layer.Index, id), out var patch) || patch.Stale) _scatterOrders.Add(new(layer.Index, id, host.Shape, host.Look, 1e4 / (1 + (eye.Normalized() - LodSphereGeometry.PatchCenterDirection(id)).Length * planet.Radius / edge) + layer.Index));
                if (patch is null) continue; patch.LastUsed = _terrainFrame; if (!draw) continue; int total = 0; foreach (int n in patch.Counts) total += n; if (total == 0) continue;
                var away = CameraRelative.ToRenderPosition(patch.Origin, eye); bool seen = true; foreach (var plane in planes) seen &= plane.X * away.X + plane.Y * away.Y + plane.Z * away.Z > -(patch.Bound + 4); double near = Math.Max(0, away.Length() - patch.Bound); if (near > reach) continue;
                bool shadows = layer.Index == 0 && Settings.TreeShadows && Has(LandscapeFeatures.TreeShadows | LandscapeFeatures.TerrainShadows) && near < FinestRelief * .55; if (!seen && !shadows) continue; int first = patch.Slot * ScatterPatchData.Capacity; double kept = Math.Min(1, 1 / (1 + 9 * near * near / (reach * reach)) + .04);
                for (int kind = 0; kind < patch.Counts.Length; kind++)
                {
                    int count = (int)Math.Ceiling(patch.Counts[kind] * kept); if (count == 0) { first += patch.Counts[kind]; continue; } count = Math.Min(patch.Counts[kind], count + 2);
                    var batch = new ScatterBatch { Origin = new(CameraRelative.ToRenderDirection(planet.Orientation.Rotate(patch.Origin - eye)), (float)reach), Body = new(CameraRelative.ToRenderDirection(patch.Origin / 1000), kind) };
                    if (shadows) { var top = _farShapes[ScatterMeshes.StoneIndex((ScatterKind)kind, host.Look.Stones.Shape)]; _batches.Insert(_shadowBatches, batch); _scatterCommands.Insert(_shadowBatches++, new() { Count = (uint)top.IndexCount, Instances = (uint)count, FirstIndex = (uint)top.FirstIndex, BaseVertex = top.BaseVertex, BaseInstance = (uint)first }); }
                    if (seen && room > 0)
                    {
                        int form = ScatterMeshes.StoneIndex((ScatterKind)kind, host.Look.Stones.Shape); var shape = near < NearShapeReach(kind) * scale ? _nearShapes[form] : _farShapes[form]; count = (int)Math.Min(count, Math.Max(1, room / (shape.IndexCount / 3))); room -= count * (shape.IndexCount / 3);
                        _batches.Add(batch); _scatterCommands.Add(new() { Count = (uint)shape.IndexCount, Instances = (uint)count, FirstIndex = (uint)shape.FirstIndex, BaseVertex = shape.BaseVertex, BaseInstance = (uint)first });
                    }
                    first += patch.Counts[kind];
                }
            }
        }
    }
    private static double NearShapeReach(int kind) => (ScatterKind)kind switch { ScatterKind.Grass => 26, ScatterKind.Shrub => 90, ScatterKind.Stone => 16, ScatterKind.Pebble => 3, ScatterKind.Boulder => 180, _ => 320 };

    private unsafe void Plant(in ScatterOrder order, ScatterPatchData made)
    {
        var key = (order.Layer, order.Id);
        if (!_patches.TryGetValue(key, out var patch))
        {
            if (_scatterFree.Count == 0) { _wilted.Clear(); foreach (var (k, p) in _patches) if (p.LastUsed < _terrainFrame - 2) _wilted.Add(k); foreach (var k in _wilted) { _scatterFree.Push(_patches[k].Slot); _patches.Remove(k); } }
            if (!_scatterFree.TryPop(out int slot)) return; _patches[key] = patch = new(slot) { LastUsed = _terrainFrame };
        }
        patch.Edition++; patch.Origin = made.Origin; patch.Bound = made.Bound; patch.Stale = _scatterShape is not null && !ReferenceEquals(order.Shape.Ground, _scatterShape.Ground) && _scatterShape.Ground!.ChangesSince(order.Shape.Ground!) is not { Count: 0 }; made.Counts.CopyTo(patch.Counts, 0); int total = made.Total;
        if (total > 0) fixed (Scattered* p = made.Things) _gl.NamedBufferSubData(_things, (nint)((long)patch.Slot * ScatterPatchData.Capacity * sizeof(Scattered)), (nuint)(total * sizeof(Scattered)), p);
    }
    /// <summary>Marks what a new crater has swallowed.</summary>
    private void Trample(IReadOnlyList<(Vec3d Direction, double Radius)>? changes, double radius)
    {
        foreach (var patch in _patches.Values)
        {
            if (changes is null) { patch.Stale = true; continue; }
            foreach (var (direction, reach) in changes) patch.Stale |= (patch.Origin.Normalized() - direction).Length * radius < reach + patch.Bound + 500;
        }
    }

    private unsafe void UploadScatter()
    {
        if (_scatterCommands.Count == 0) return;
        if (_scatterCapacity < _scatterCommands.Count) { _scatterCapacity = Math.Max(512, _scatterCommands.Count * 3 / 2); _gl.NamedBufferData(_batchBuffer, (nuint)(_scatterCapacity * sizeof(ScatterBatch)), null, BufferUsageARB.StreamDraw); _gl.NamedBufferData(_scatterCommandBuffer, (nuint)(_scatterCapacity * sizeof(IndirectCommand)), null, BufferUsageARB.StreamDraw); }
        _gl.InvalidateBufferData(_batchBuffer); _gl.InvalidateBufferData(_scatterCommandBuffer);
        fixed (ScatterBatch* p = CollectionsMarshal.AsSpan(_batches)) _gl.NamedBufferSubData(_batchBuffer, 0, (nuint)(_batches.Count * sizeof(ScatterBatch)), p); fixed (IndirectCommand* p = CollectionsMarshal.AsSpan(_scatterCommands)) _gl.NamedBufferSubData(_scatterCommandBuffer, 0, (nuint)(_scatterCommands.Count * sizeof(IndirectCommand)), p);
    }
    private unsafe void DrawScatter(ShaderProgram program, int first, int count)
    {
        if (count <= 0) return; program.Set("uClearing", ClearingNow()); program.Use(); _gl.BindVertexArray(_scatterVao); _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 6, _things); _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 7, _batchBuffer); _gl.BindBuffer(BufferTargetARB.DrawIndirectBuffer, _scatterCommandBuffer);
        for (int done = 0; done < count && Has(LandscapeFeatures.Batches); done += MostDrawsAtOnce)
        {
            program.Set("uFirstBatch", first + done); NextPiece(); _gl.MultiDrawElementsIndirect(PrimitiveType.Triangles, DrawElementsType.UnsignedShort, (void*)((first + done) * sizeof(IndirectCommand)), (uint)Math.Min(MostDrawsAtOnce, count - done), 0); _drawCalls++;
        }
        for (int i = first; i < first + count && !Has(LandscapeFeatures.Batches); i++)
        {
            var c = _scatterCommands[i]; program.Set("uFirstBatch", i); uint most = Math.Max(1, MostTrianglesAtOnce * 3 / c.Count);
            for (uint done = 0; done < c.Instances; done += most)
            {
                NextPiece(i % 16 == 0); _gl.DrawElementsInstancedBaseVertexBaseInstance(PrimitiveType.Triangles, c.Count, DrawElementsType.UnsignedShort, (void*)(c.FirstIndex * sizeof(ushort)), Math.Min(most, c.Instances - done), c.BaseVertex, c.BaseInstance + done); _drawCalls++;
            }
        }
        _gl.BindBuffer(BufferTargetARB.DrawIndirectBuffer, 0); for (int i = first; i < first + count; i++) _triangles += (int)(_scatterCommands[i].Count / 3 * _scatterCommands[i].Instances);
    }

    private void RenderScatter()
    {
        int count = _shownBatches; if (count == 0) return;
        ResetState(); BindBody(_host); BindLighting(); _groundNoise.Bind(2); var look = _host!.Look; var climate = look.Climate ?? Lifeless; var p = For(_scatter, _host); p.Set("uMid", Color(look.MidColor)); p.Set("uHigh", Color(look.HighColor)); p.Set("uCliff", Color(look.CliffColor)); p.Set("uForest", Color(climate.Forest)); p.Set("uGrass", Color(climate.Grass)); p.Set("uSteppe", Color(climate.Steppe)); p.Set("uLiving", look.Climate is null ? 0 : 1); SetStones(p, look);
        SetHeave(p, _host);
        _gl.Disable(EnableCap.CullFace); _gl.Enable(EnableCap.SampleAlphaToCoverage); DrawScatter(p, _shadowBatches, count); _gl.Disable(EnableCap.SampleAlphaToCoverage); ResetState();
    }

    /// <summary>How sharply stones are broken, their colour and the dust on them.</summary>
    private static void SetStones(ShaderProgram p, PlanetAppearance look)
    {
        var s = look.Stones; p.Set("uStone", new Vector4(s.Color is null ? Vector3.Zero : Color(s.Color), s.Color is null ? 0 : 1)); p.Set("uDust", s.Dust); p.Set("uFacets", s.Shape switch { StoneShape.Cobbles => 0f, StoneShape.Clinker => .45f, _ => .85f });
    }
    private Vector4 ClearingNow() => _view.Clearing.Radius > 0 ? new(CameraRelative.ToRenderPosition(_view.Clearing.Position, _view.Camera.WorldPosition), (float)_view.Clearing.Radius) : Vector4.Zero;

    private void DisposeScatter() { _gardener.Dispose(); _scatter.Dispose(); _scatterTop.Dispose(); DisposeStoneShadows(); foreach (uint b in new[] { _scatterVertices, _scatterIndices, _things, _batchBuffer, _scatterCommandBuffer }) _gl.DeleteBuffer(b); _gl.DeleteVertexArray(_scatterVao); }
}
