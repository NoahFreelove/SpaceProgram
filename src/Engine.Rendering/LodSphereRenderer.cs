using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Rendering;

/// <summary>
/// GL-side companion to <see cref="LodSphereGeometry"/> (Phase 9): owns one
/// <see cref="Mesh"/> per selected patch, uploads new patches on demand,
/// disposes patches the selection dropped, and issues one draw per patch
/// through the existing <see cref="ForwardRenderer"/> pipeline. The patch
/// origin composes with the body's spin and world position in DOUBLES and
/// enters the Invariant-2 conversion inside the renderer; float offsets
/// rotate on the GPU via the model matrix (PRECISION.md §31).
/// </summary>
public sealed class LodSphereRenderer : IDisposable
{
    private readonly ForwardRenderer _renderer;
    private readonly LodSphereGeometry _geometry;
    private readonly Dictionary<LodPatchId, (Mesh Mesh, Vec3d Origin)> _patches = [];
    private readonly HashSet<LodPatchId> _selectedScratch = [];
    private readonly List<LodPatchId> _evictScratch = [];

    public LodSphereRenderer(ForwardRenderer renderer, LodSphereGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(geometry);
        _renderer = renderer;
        _geometry = geometry;
    }

    /// <summary>The selection/build math (exposed for readouts).</summary>
    public LodSphereGeometry Geometry => _geometry;

    /// <summary>Patch meshes currently resident on the GPU.</summary>
    public int LivePatchCount => _patches.Count;

    /// <summary>
    /// Reselects LOD for this frame's camera and draws the body. Call
    /// between <see cref="ForwardRenderer.BeginFrame"/> and
    /// <see cref="ForwardRenderer.EndFrame"/>.
    /// <paramref name="bodyOrientation"/> is the body's spin quaternion at
    /// the render time (identity for non-rotating bodies) —
    /// <c>BodyRotation.OrientationAt</c> provides it sim-side; this layer
    /// stays Sim-free by taking the quaternion, not the body.
    /// </summary>
    public void Draw(
        in Vec3d bodyWorldPosition, in QuatD bodyOrientation,
        in Vec3d cameraWorldPosition, double pixelsPerRadian, in Material material)
    {
        // Camera into the body-fixed frame, doubles throughout.
        Vec3d cameraBodyFixed = bodyOrientation.Conjugate()
            .Rotate(cameraWorldPosition - bodyWorldPosition);
        _geometry.Update(cameraBodyFixed, pixelsPerRadian);

        _selectedScratch.Clear();
        foreach (LodPatchId id in _geometry.Selected)
            _selectedScratch.Add(id);
        _evictScratch.Clear();
        foreach (LodPatchId id in _patches.Keys)
            if (!_selectedScratch.Contains(id))
                _evictScratch.Add(id);
        foreach (LodPatchId id in _evictScratch)
        {
            _patches[id].Mesh.Dispose();
            _patches.Remove(id);
        }

        foreach (LodPatchId id in _geometry.Selected)
        {
            if (!_patches.TryGetValue(id, out (Mesh Mesh, Vec3d Origin) entry))
            {
                LodPatch patch = _geometry.BuildPatch(id);
                entry = (_renderer.CreateMesh(patch.Mesh), patch.OriginBodyFixed);
                _patches[id] = entry;
            }
            Vec3d originWorld = bodyWorldPosition + bodyOrientation.Rotate(entry.Origin);
            _renderer.Draw(entry.Mesh, material,
                new WorldTransform(originWorld, bodyOrientation, 1.0));
        }
    }

    public void Dispose()
    {
        foreach ((Mesh mesh, _) in _patches.Values)
            mesh.Dispose();
        _patches.Clear();
    }
}
