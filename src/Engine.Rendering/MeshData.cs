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
/// Historical note: Phase 1 deferred the float-granularity problem of a
/// camera hovering meters above a planet-radius-scaled mesh (~0.5 m
/// vertex quantization at 6.4e6 m radius). Phase 9 resolved it — bodies
/// render through <see cref="LodSphereGeometry"/> patches whose vertices
/// are PATCH-LOCAL float offsets from a double origin, so quantization
/// shrinks with subdivision (PRECISION.md §31). Planet-radius UNIFORM
/// scaling of a UV-sphere remains fine for far-field/untextured uses.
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
