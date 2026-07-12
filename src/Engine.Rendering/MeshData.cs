using System;
using System.Numerics;

namespace Engine.Rendering;

/// <summary>
/// CPU-side mesh: positions/normals/UVs (contract mesh abstraction) plus a
/// triangle index list. Immutable after construction; upload via
/// <see cref="ForwardRenderer.CreateMesh"/>.
/// </summary>
/// <remarks>
/// <para>
/// Float vertex data is deliberate and invariant-compliant: vertices live in
/// LOCAL MODEL SPACE at unit scale (unit sphere, unit cube) and never carry
/// world coordinates — world placement happens exclusively through
/// <see cref="WorldTransform"/> doubles at draw time. Invariant 1 bans float
/// world-space state; local geometry is render-facing data.
/// </para>
/// <para>
/// Known deferred limitation (NOT Phase 1 scope): a camera hovering meters
/// above the surface of a planet-radius-scaled mesh will eventually see
/// float vertex granularity (~0.5 m at 6.4e6 m radius). The Phase 1
/// acceptance test (1 m cube at 1e8/1e11) is unaffected — cube geometry is
/// unit-scale. Revisit only when a phase actually flies near a surface.
/// </para>
/// <para>
/// Conventions: counter-clockwise winding = front face (backface culling is
/// on); indices are triples into the vertex arrays; all three vertex arrays
/// have equal length.
/// </para>
/// </remarks>
public sealed record MeshData(
    Vector3[] Positions,
    Vector3[] Normals,
    Vector2[] Uvs,
    uint[] Indices)
{
    /// <summary>Vertex count (length of each vertex array).</summary>
    public int VertexCount => Positions.Length;

    /// <summary>Triangle count (Indices.Length / 3).</summary>
    public int TriangleCount => Indices.Length / 3;

    /// <summary>Throws if array lengths disagree, indices are out of range,
    /// or the index count is not a multiple of 3. Called by
    /// <see cref="ForwardRenderer.CreateMesh"/>; callable from tests.</summary>
    public void Validate()
    {
        if (Normals.Length != Positions.Length)
            throw new InvalidOperationException(
                $"Normal count ({Normals.Length}) != position count ({Positions.Length}).");
        if (Uvs.Length != Positions.Length)
            throw new InvalidOperationException(
                $"UV count ({Uvs.Length}) != position count ({Positions.Length}).");
        if (Indices.Length % 3 != 0)
            throw new InvalidOperationException(
                $"Index count ({Indices.Length}) is not a multiple of 3.");
        for (int i = 0; i < Indices.Length; i++)
            if (Indices[i] >= (uint)Positions.Length)
                throw new InvalidOperationException(
                    $"Index [{i}] = {Indices[i]} is out of range (vertex count {Positions.Length}).");
    }
}
