using System;
using System.Numerics;
using Engine.Rendering;
using Xunit;

namespace Engine.Rendering.Tests;

public class MeshGeneratorsTests
{
    private static void AssertOutwardWinding(MeshData mesh)
    {
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            Vector3 a = mesh.Positions[mesh.Indices[t * 3 + 0]];
            Vector3 b = mesh.Positions[mesh.Indices[t * 3 + 1]];
            Vector3 c = mesh.Positions[mesh.Indices[t * 3 + 2]];
            Vector3 cross = Vector3.Cross(b - a, c - a);
            if (cross.Length() < 1e-9f)
                continue;   // degenerate pole triangle (UV sphere)
            Vector3 centroid = (a + b + c) / 3f;
            Assert.True(Vector3.Dot(cross, centroid) > 0f,
                $"Triangle {t} winds inward (CCW-from-outside violated).");
        }
    }

    [Fact]
    public void UvSphere_PositionsOnUnitSphere_AndNormalsEqualPositions()
    {
        MeshData sphere = MeshGenerators.UvSphere(32, 16);
        sphere.Validate();

        foreach (Vector3 p in sphere.Positions)
            Assert.True(Math.Abs(p.Length() - 1f) < 1e-6f, $"|{p}| = {p.Length()}");
        for (int i = 0; i < sphere.VertexCount; i++)
            Assert.Equal(sphere.Positions[i], sphere.Normals[i]);
    }

    [Fact]
    public void UvSphere_CountsMatchSegmentation()
    {
        const int lon = 24, lat = 12;
        MeshData sphere = MeshGenerators.UvSphere(lon, lat);
        Assert.Equal((lon + 1) * (lat + 1), sphere.VertexCount);
        Assert.Equal(lon * lat * 2, sphere.TriangleCount);
    }

    [Fact]
    public void UvSphere_WindsOutward()
    {
        AssertOutwardWinding(MeshGenerators.UvSphere(20, 10));
    }

    [Fact]
    public void UvSphere_UvsInUnitSquare_PolesAtVZeroAndOne()
    {
        MeshData sphere = MeshGenerators.UvSphere(16, 8);
        foreach (Vector2 uv in sphere.Uvs)
        {
            Assert.InRange(uv.X, 0f, 1f);
            Assert.InRange(uv.Y, 0f, 1f);
        }
        // Row 0 is the −Y pole (V = 0).
        Assert.Equal(0f, sphere.Uvs[0].Y);
        Assert.Equal(-1f, sphere.Positions[0].Y);
    }

    [Theory]
    [InlineData(2, 8)]
    [InlineData(8, 1)]
    public void UvSphere_RejectsDegenerateSegmentCounts(int lon, int lat)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshGenerators.UvSphere(lon, lat));
    }

    [Fact]
    public void Cube_24Vertices36Indices_UnitEdgeExtents()
    {
        MeshData cube = MeshGenerators.Cube();
        cube.Validate();

        Assert.Equal(24, cube.VertexCount);
        Assert.Equal(36, cube.Indices.Length);
        foreach (Vector3 p in cube.Positions)
        {
            Assert.Equal(0.5f, Math.Abs(p.X) + Math.Abs(p.Y) + Math.Abs(p.Z) - 1.0f, 6);
            Assert.InRange(Math.Abs(p.X), 0.5f, 0.5f);   // every corner coordinate is ±0.5
            Assert.InRange(Math.Abs(p.Y), 0.5f, 0.5f);
            Assert.InRange(Math.Abs(p.Z), 0.5f, 0.5f);
        }
    }

    [Fact]
    public void Cube_NormalsAreUnitAxisAligned_AndMatchFacePlane()
    {
        MeshData cube = MeshGenerators.Cube();
        for (int i = 0; i < cube.VertexCount; i++)
        {
            Vector3 n = cube.Normals[i];
            Assert.Equal(1f, n.Length(), 6);
            Assert.Equal(1f, Math.Abs(n.X) + Math.Abs(n.Y) + Math.Abs(n.Z), 6);
            // The vertex lies on the face plane its normal names.
            Assert.Equal(0.5f, Vector3.Dot(cube.Positions[i], n), 6);
        }
    }

    [Fact]
    public void Cube_WindsOutward()
    {
        AssertOutwardWinding(MeshGenerators.Cube());
    }
}
