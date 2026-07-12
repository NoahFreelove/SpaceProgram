using System;
using System.Numerics;
using Engine.Rendering;
using Xunit;

namespace Engine.Rendering.Tests;

public class MeshDataTests
{
    private static MeshData Valid() => new(
        [new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f)],
        [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
        [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
        [0u, 1u, 2u]);

    [Fact]
    public void Validate_AcceptsWellFormedMesh()
    {
        MeshData mesh = Valid();
        mesh.Validate();
        Assert.Equal(3, mesh.VertexCount);
        Assert.Equal(1, mesh.TriangleCount);
    }

    [Fact]
    public void Validate_RejectsNormalCountMismatch()
    {
        MeshData mesh = Valid() with { Normals = [Vector3.UnitZ] };
        Assert.Throws<InvalidOperationException>(mesh.Validate);
    }

    [Fact]
    public void Validate_RejectsUvCountMismatch()
    {
        MeshData mesh = Valid() with { Uvs = [Vector2.Zero] };
        Assert.Throws<InvalidOperationException>(mesh.Validate);
    }

    [Fact]
    public void Validate_RejectsPartialTriangle()
    {
        MeshData mesh = Valid() with { Indices = [0u, 1u] };
        Assert.Throws<InvalidOperationException>(mesh.Validate);
    }

    [Fact]
    public void Validate_RejectsOutOfRangeIndex()
    {
        MeshData mesh = Valid() with { Indices = [0u, 1u, 3u] };
        Assert.Throws<InvalidOperationException>(mesh.Validate);
    }
}
