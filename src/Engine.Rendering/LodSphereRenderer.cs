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
        DisposeScratchedPatches();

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

    /// <summary>
    /// Drops cached patch buffers whose id's angular bounds intersect the
    /// spherical cap of angular radius <paramref name="capAngularRadius"/>
    /// centered on <paramref name="capCenterBodyFixed"/> (BODY-FIXED
    /// frame) — addendum §3.7/A12: the demo calls this right after adding
    /// a crater, so patches under it are rebuilt against the new composed
    /// height field the next time <see cref="Draw"/> selects them.
    /// </summary>
    /// <remarks>
    /// Uses <see cref="LodSphereGeometry.PatchIntersectsCap"/>, which is
    /// CONSERVATIVE (may flag a near-miss neighbor — its unnecessary
    /// rebuild is cheap; a real hit silently kept stale is not, so it is
    /// never missed). Disposal reuses the same GL-buffer eviction path
    /// <see cref="Draw"/> already uses for patches the LOD selection
    /// dropped, so no cache entry can leak here that would not already
    /// leak there.
    /// </remarks>
    /// <returns>The number of patches dropped — pins acceptance (e); a
    /// dropped, still-selected patch rebuilds on the next
    /// <see cref="Draw"/> via <see cref="LodSphereGeometry.BuildPatch"/>.</returns>
    public int InvalidatePatchesWithin(in Vec3d capCenterBodyFixed, double capAngularRadius)
    {
        _evictScratch.Clear();
        foreach (LodPatchId id in _patches.Keys)
            if (LodSphereGeometry.PatchIntersectsCap(id, capCenterBodyFixed, capAngularRadius))
                _evictScratch.Add(id);
        int dropped = _evictScratch.Count;
        DisposeScratchedPatches();
        return dropped;
    }

    /// <summary>Disposes and removes every patch in <see cref="_evictScratch"/> —
    /// the one GL-buffer eviction path shared by <see cref="Draw"/>'s
    /// per-frame selection drop and <see cref="InvalidatePatchesWithin"/>.</summary>
    private void DisposeScratchedPatches()
    {
        foreach (LodPatchId id in _evictScratch)
        {
            _patches[id].Mesh.Dispose();
            _patches.Remove(id);
        }
    }

    public void Dispose()
    {
        foreach ((Mesh mesh, _) in _patches.Values)
            mesh.Dispose();
        _patches.Clear();
    }
}
