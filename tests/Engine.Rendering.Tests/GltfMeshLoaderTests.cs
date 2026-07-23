using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Demo.Common;
using Engine.Rendering;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SharpGLTF.Schema2;
using Xunit;

namespace Engine.Rendering.Tests;

/// <summary>
/// Phase 6 round 4 acceptance pins (a)–(i) for <see cref="GltfMeshLoader"/>.
/// Every fixture is authored in-test through SharpGLTF's own writer (either
/// the SceneBuilder toolkit or the low-level Schema2 API for exact matrix /
/// exotic-primitive control), written to a temp directory, and loaded back
/// through the ONE public path — the repo carries no binary assets.
/// </summary>
public class GltfMeshLoaderTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("gltf-tests-");

    public void Dispose() => _dir.Delete(recursive: true);

    private string PathFor(string fileName) => Path.Combine(_dir.FullName, fileName);

    // ---- authoring helpers -------------------------------------------------

    private static readonly Vector3[] TrianglePositions =
    [
        new(0f, 0f, 0f), new(1f, 0f, 0f), new(0f, 1f, 0f),
    ];

    /// <summary>One CCW +Z-facing triangle with full attributes via the
    /// SceneBuilder toolkit; returns the saved path.</summary>
    private string SaveBuilderTriangle(string fileName, MaterialBuilder material)
    {
        var mesh = new MeshBuilder<VertexPositionNormal, VertexTexture1>("tri");
        var primitive = mesh.UsePrimitive(material);
        primitive.AddTriangle(
            (new VertexPositionNormal(0f, 0f, 0f, 0f, 0f, 1f), new VertexTexture1(new Vector2(0f, 0f))),
            (new VertexPositionNormal(1f, 0f, 0f, 0f, 0f, 1f), new VertexTexture1(new Vector2(1f, 0f))),
            (new VertexPositionNormal(0f, 1f, 0f, 0f, 0f, 1f), new VertexTexture1(new Vector2(0f, 1f))));
        var scene = new SceneBuilder();
        scene.AddRigidMesh(mesh, Matrix4x4.Identity);
        string path = PathFor(fileName);
        if (fileName.EndsWith(".glb", StringComparison.Ordinal))
            scene.ToGltf2().SaveGLB(path);
        else
            scene.ToGltf2().SaveGLTF(path);
        return path;
    }

    /// <summary>Low-level Schema2 model: one node with the EXACT local
    /// matrix given (no TRS decomposition on the way), one primitive.</summary>
    private string SaveSchema2Primitive(
        string fileName,
        Vector3[] positions, Vector3[]? normals, int[]? indices,
        PrimitiveType primitiveType, Matrix4x4 localMatrix)
    {
        var model = ModelRoot.CreateModel();
        var scene = model.UseScene(0);
        var mesh = model.CreateMesh("m");
        var primitive = mesh.CreatePrimitive().WithVertexAccessor("POSITION", positions);
        if (normals is not null)
            primitive = primitive.WithVertexAccessor("NORMAL", normals);
        primitive = indices is not null
            ? primitive.WithIndicesAccessor(primitiveType, indices)
            : primitive.WithIndicesAutomatic(primitiveType);
        Node node = scene.CreateNode("n");
        node.Mesh = mesh;
        node.LocalMatrix = localMatrix;
        string path = PathFor(fileName);
        model.SaveGLB(path);
        return path;
    }

    private static Vector3[] Triangle(MeshData mesh, int t) =>
    [
        mesh.Positions[mesh.Indices[t * 3 + 0]],
        mesh.Positions[mesh.Indices[t * 3 + 1]],
        mesh.Positions[mesh.Indices[t * 3 + 2]],
    ];

    /// <summary>Geometric normal from the INDEXED winding order — the thing
    /// backface culling actually sees.</summary>
    private static Vector3 WindingNormal(MeshData mesh, int t)
    {
        Vector3[] p = Triangle(mesh, t);
        return Vector3.Normalize(Vector3.Cross(p[1] - p[0], p[2] - p[0]));
    }

    private static void AssertDeepEqual(LoadedModel a, LoadedModel b)
    {
        Assert.Equal(a.Skipped, b.Skipped);
        Assert.Equal(a.Parts.Count, b.Parts.Count);
        for (int i = 0; i < a.Parts.Count; i++)
        {
            Assert.Equal(a.Parts[i].Name, b.Parts[i].Name);
            Assert.Equal(a.Parts[i].Material, b.Parts[i].Material);
            Assert.Equal(a.Parts[i].Mesh.Positions, b.Parts[i].Mesh.Positions);
            Assert.Equal(a.Parts[i].Mesh.Normals, b.Parts[i].Mesh.Normals);
            Assert.Equal(a.Parts[i].Mesh.Uvs, b.Parts[i].Mesh.Uvs);
            Assert.Equal(a.Parts[i].Mesh.Indices, b.Parts[i].Mesh.Indices);
        }
    }

    // ---- (a) authored round-trip is float-exact ----------------------------

    [Fact]
    public void Acceptance_A_AuthoredTriangle_RoundTripsExactly()
    {
        var color = new Vector4(0.8f, 0.2f, 0.1f, 1f);
        string path = SaveBuilderTriangle("a.glb",
            new MaterialBuilder("red").WithBaseColor(color));

        LoadedModel loaded = GltfMeshLoader.Load(path);

        LoadedMeshPart part = Assert.Single(loaded.Parts);
        Assert.Equal(MaterialKind.Lambert, part.Material.Kind);
        Assert.Equal(color, part.Material.BaseColor);
        Assert.Equal(1, part.Mesh.TriangleCount);
        Assert.Equal(3, part.Mesh.VertexCount);
        // Vertex ORDER within the arrays is the writer's choice; values and
        // winding are the contract. Find each authored vertex exactly.
        foreach (Vector3 expected in TrianglePositions)
        {
            int i = Array.IndexOf(part.Mesh.Positions, expected);
            Assert.True(i >= 0, $"authored position {expected} missing");
            Assert.Equal(new Vector3(0f, 0f, 1f), part.Mesh.Normals[i]);
            Assert.Equal(new Vector2(expected.X, expected.Y), part.Mesh.Uvs[i]);
        }
        Assert.Equal(new Vector3(0f, 0f, 1f), WindingNormal(part.Mesh, 0));
    }

    // ---- (b) node transform bakes into vertices ----------------------------

    [Fact]
    public void Acceptance_B_NodeTransform_BakesIntoVertices()
    {
        // Non-uniform scale + rotation + translation, authored as the node's
        // exact matrix (row-vector compose: scale first).
        Matrix4x4 m = Matrix4x4.CreateScale(1f, 2f, 3f)
            * Matrix4x4.CreateRotationY(0.6108652381980153f)   // 35°
            * Matrix4x4.CreateTranslation(5f, -3f, 2f);
        var normals = new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ };
        string path = SaveSchema2Primitive("b.glb", TrianglePositions, normals,
            [0, 1, 2], PrimitiveType.TRIANGLES, m);

        MeshData mesh = Assert.Single(GltfMeshLoader.Load(path).Parts).Mesh;

        Assert.Equal(3, mesh.VertexCount);
        for (int i = 0; i < 3; i++)
        {
            Vector3 expected = Vector3.Transform(TrianglePositions[i], m);
            Vector3 actual = mesh.Positions[i];
            Assert.True((actual - expected).Length() <= 1e-6f * (1f + expected.Length()),
                $"vertex {i}: {actual} vs {expected}");
        }
        // Normals: unit length, perpendicular to the transformed plane, and
        // on the authored side (inverse-transpose, not the world matrix).
        Vector3[] p = Triangle(mesh, 0);
        Vector3 e1 = p[1] - p[0], e2 = p[2] - p[0];
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(1f, mesh.Normals[i].Length(), 1e-4f);
            Assert.Equal(0f, Vector3.Dot(mesh.Normals[i], Vector3.Normalize(e1)), 1e-4f);
            Assert.Equal(0f, Vector3.Dot(mesh.Normals[i], Vector3.Normalize(e2)), 1e-4f);
            Assert.True(Vector3.Dot(mesh.Normals[i], WindingNormal(mesh, 0)) > 0.9f,
                "normal flipped to the back side of the face");
        }
    }

    // ---- (c) mirrored node keeps front faces front -------------------------

    [Fact]
    public void Acceptance_C_MirroredNode_FlipsWindingToPreserveFrontFaces()
    {
        var normals = new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ };
        string path = SaveSchema2Primitive("c.glb", TrianglePositions, normals,
            [0, 1, 2], PrimitiveType.TRIANGLES, Matrix4x4.CreateScale(-1f, 1f, 1f));

        MeshData mesh = Assert.Single(GltfMeshLoader.Load(path).Parts).Mesh;

        // The authored face pointed +Z; a mirror across X keeps it +Z
        // (inverse-transpose flips the mirror back out of the normal). The
        // INDEXED winding must agree, or culling eats the mirrored part.
        Assert.True(Vector3.Dot(mesh.Normals[0], Vector3.UnitZ) > 0.99f);
        Assert.True(Vector3.Dot(WindingNormal(mesh, 0), mesh.Normals[0]) > 0.99f,
            "mirrored bake left the winding inside-out");
    }

    // ---- (d) missing attributes are repaired and reported ------------------

    [Fact]
    public void Acceptance_D_MissingNormals_GetFlatNormals_AndAreReported()
    {
        string path = SaveSchema2Primitive("d.glb", TrianglePositions, normals: null,
            [0, 1, 2], PrimitiveType.TRIANGLES, Matrix4x4.Identity);

        LoadedModel loaded = GltfMeshLoader.Load(path);

        MeshData mesh = Assert.Single(loaded.Parts).Mesh;
        // Flat path duplicates vertices per triangle; every normal is the
        // geometric face normal (+Z for the CCW authored triangle).
        Assert.Equal(3, mesh.VertexCount);
        foreach (Vector3 n in mesh.Normals)
            Assert.Equal(Vector3.UnitZ, n);
        foreach (Vector2 uv in mesh.Uvs)
            Assert.Equal(Vector2.Zero, uv);
        Assert.Contains(loaded.Skipped, s => s.Contains("normals missing"));
        Assert.Contains(loaded.Skipped, s => s.Contains("UVs missing"));
    }

    // ---- (e) materials map to the flat Material ----------------------------

    [Fact]
    public void Acceptance_E_TwoMaterials_MapToTwoParts_WithTheirColors()
    {
        var red = new Vector4(0.9f, 0.1f, 0.1f, 1f);
        var blue = new Vector4(0.1f, 0.2f, 0.9f, 1f);
        var mesh = new MeshBuilder<VertexPositionNormal, VertexTexture1>("two");
        AddUnitTriangle(mesh.UsePrimitive(new MaterialBuilder("red").WithBaseColor(red)));
        AddUnitTriangle(mesh.UsePrimitive(new MaterialBuilder("blue").WithBaseColor(blue)),
            offsetX: 2f);
        var scene = new SceneBuilder();
        scene.AddRigidMesh(mesh, Matrix4x4.Identity);
        string path = PathFor("e.glb");
        scene.ToGltf2().SaveGLB(path);

        LoadedModel loaded = GltfMeshLoader.Load(path);

        Assert.Equal(2, loaded.Parts.Count);
        var colors = loaded.Parts.Select(p => p.Material.BaseColor).ToHashSet();
        Assert.Contains(red, colors);
        Assert.Contains(blue, colors);
        Assert.All(loaded.Parts, p => Assert.Equal(MaterialKind.Lambert, p.Material.Kind));
    }

    [Fact]
    public void Acceptance_E_UnlitExtension_MapsToUnlitMaterial()
    {
        var color = new Vector4(1f, 0.8f, 0.2f, 1f);
        string path = SaveBuilderTriangle("unlit.glb",
            new MaterialBuilder("glow").WithUnlitShader().WithBaseColor(color));

        LoadedMeshPart part = Assert.Single(GltfMeshLoader.Load(path).Parts);

        Assert.Equal(MaterialKind.Unlit, part.Material.Kind);
        Assert.Equal(color, part.Material.BaseColor);
    }

    // ---- (f) non-triangles skip with a note; no triangles at all throws ----

    [Fact]
    public void Acceptance_F_PointsPrimitive_SkippedAndReported_TrianglesStillLoad()
    {
        var model = ModelRoot.CreateModel();
        var scene = model.UseScene(0);
        var mesh = model.CreateMesh("m");
        mesh.CreatePrimitive()
            .WithVertexAccessor("POSITION", TrianglePositions)
            .WithIndicesAccessor(PrimitiveType.POINTS, [0, 1, 2]);
        mesh.CreatePrimitive()
            .WithVertexAccessor("POSITION", TrianglePositions)
            .WithIndicesAccessor(PrimitiveType.TRIANGLES, [0, 1, 2]);
        scene.CreateNode("n").Mesh = mesh;
        string path = PathFor("f.glb");
        model.SaveGLB(path);

        LoadedModel loaded = GltfMeshLoader.Load(path);

        Assert.Single(loaded.Parts);
        Assert.Contains(loaded.Skipped, s => s.Contains("POINTS"));
    }

    [Fact]
    public void Acceptance_F_FileWithoutTriangles_Throws()
    {
        string path = SaveSchema2Primitive("f-empty.glb", TrianglePositions,
            normals: null, [0, 1, 2], PrimitiveType.POINTS, Matrix4x4.Identity);

        Assert.Throws<InvalidDataException>(() => GltfMeshLoader.Load(path));
    }

    // ---- (g) both containers load identically ------------------------------

    [Fact]
    public void Acceptance_G_GlbAndGltf_LoadIdentically()
    {
        var material = new MaterialBuilder("m").WithBaseColor(new Vector4(0.5f, 0.6f, 0.7f, 1f));
        string glb = SaveBuilderTriangle("g.glb", material);
        string gltf = SaveBuilderTriangle("g.gltf", material);

        AssertDeepEqual(GltfMeshLoader.Load(glb), GltfMeshLoader.Load(gltf));
    }

    // ---- (h) determinism ---------------------------------------------------

    [Fact]
    public void Acceptance_H_LoadingTwice_IsBitIdentical()
    {
        string path = SaveBuilderTriangle("h.glb",
            new MaterialBuilder("m").WithBaseColor(new Vector4(0.3f, 0.3f, 0.3f, 1f)));

        AssertDeepEqual(GltfMeshLoader.Load(path), GltfMeshLoader.Load(path));
    }

    // ---- decode coverage: strips and unindexed lists -----------------------

    [Fact]
    public void TriangleStrip_DecodesWithAlternatingWindingCorrected()
    {
        Vector3[] quad =
        [
            new(0f, 0f, 0f), new(1f, 0f, 0f), new(0f, 1f, 0f), new(1f, 1f, 0f),
        ];
        string path = SaveSchema2Primitive("strip.glb", quad, normals: null,
            [0, 1, 2, 3], PrimitiveType.TRIANGLE_STRIP, Matrix4x4.Identity);

        MeshData mesh = Assert.Single(GltfMeshLoader.Load(path).Parts).Mesh;

        Assert.Equal(2, mesh.TriangleCount);
        // A strip alternates raw winding per triangle; a correct decode
        // un-alternates it, so BOTH faces of this flat CCW quad point +Z.
        Assert.Equal(Vector3.UnitZ, WindingNormal(mesh, 0));
        Assert.Equal(Vector3.UnitZ, WindingNormal(mesh, 1));
    }

    [Fact]
    public void UnindexedTriangleList_GetsSequentialIndices()
    {
        string path = SaveSchema2Primitive("unindexed.glb", TrianglePositions,
            normals: null, indices: null, PrimitiveType.TRIANGLES, Matrix4x4.Identity);

        MeshData mesh = Assert.Single(GltfMeshLoader.Load(path).Parts).Mesh;

        Assert.Equal(1, mesh.TriangleCount);
        Assert.Equal(new uint[] { 0, 1, 2 }, mesh.Indices);
    }

    // ---- (i) is implicit: Load validates every part before returning; the
    // pins above would throw on any Validate failure. One explicit guard: ---

    [Fact]
    public void LoadedParts_PassMeshDataValidate()
    {
        string path = SaveBuilderTriangle("i.glb",
            new MaterialBuilder("m").WithBaseColor(Vector4.One));
        foreach (LoadedMeshPart part in GltfMeshLoader.Load(path).Parts)
            part.Mesh.Validate();
    }

    // ---- review wf_74e407e9 pins -------------------------------------------

    [Fact]
    public void IdentityTransform_PreservesNormalsBitExact()
    {
        // A unit-in-float normal whose double renormalization provably
        // rounds to a DIFFERENT float (X shifts 1 ULP; found by exhaustive
        // search with Python stdlib struct/math, bits embedded exactly) —
        // the §35 "bit-exact under identity" claim requires attributes to
        // pass through VERBATIM at identity, not renormalized.
        var normal = new Vector3(
            BitConverter.Int32BitsToSingle(0x3DFE852B),
            BitConverter.Int32BitsToSingle(0x3F025A9A),
            BitConverter.Int32BitsToSingle(unchecked((int)0xBF5A047F)));
        var normals = new[] { normal, normal, normal };
        string path = SaveSchema2Primitive("identity-normals.glb", TrianglePositions,
            normals, [0, 1, 2], PrimitiveType.TRIANGLES, Matrix4x4.Identity);

        MeshData mesh = Assert.Single(GltfMeshLoader.Load(path).Parts).Mesh;

        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(TrianglePositions[i], mesh.Positions[i]);
            Assert.Equal(normal, mesh.Normals[i]);
        }
    }

    [Fact]
    public void InverseTranspose_DistinguishedFromPlainMatrix_OnTiltedPlane()
    {
        // Plane ⊥ (1,1,1) under non-uniform scale diag(1,2,4): the correct
        // normal is ∝ (4,2,1) (inverse-transpose); the plain world matrix
        // gives ∝ (1,2,4), which is NOT perpendicular to the transformed
        // plane — this fixture makes the two observably different (the
        // review found the earlier axis-aligned fixture was vacuous here).
        Vector3[] positions = [new(0f, 0f, 0f), new(1f, -1f, 0f), new(1f, 1f, -2f)];
        Vector3 authored = Vector3.Normalize(new Vector3(1f, 1f, 1f));
        var normals = new[] { authored, authored, authored };
        Matrix4x4 m = Matrix4x4.CreateScale(1f, 2f, 4f);
        string path = SaveSchema2Primitive("tilted.glb", positions, normals,
            [0, 1, 2], PrimitiveType.TRIANGLES, m);

        MeshData mesh = Assert.Single(GltfMeshLoader.Load(path).Parts).Mesh;

        Vector3[] p = Triangle(mesh, 0);
        Vector3 e1 = Vector3.Normalize(p[1] - p[0]);
        Vector3 e2 = Vector3.Normalize(p[2] - p[0]);
        foreach (Vector3 n in mesh.Normals)
        {
            Assert.Equal(1f, n.Length(), 1e-4f);
            Assert.Equal(0f, Vector3.Dot(n, e1), 1e-4f);
            Assert.Equal(0f, Vector3.Dot(n, e2), 1e-4f);
        }
        // Fixture-power guard: the WRONG (plain-matrix) transform must fail
        // the perpendicularity assertion above, or this test pins nothing.
        Vector3 plain = Vector3.Normalize(Vector3.TransformNormal(authored, m));
        Assert.True(MathF.Abs(Vector3.Dot(plain, e1)) > 0.1f,
            "fixture no longer distinguishes inverse-transpose from the world matrix");
    }

    [Fact]
    public void NestedNodes_ComposeChildFirst()
    {
        // Rotation and translation do not commute, so this fixture pins the
        // child-first (row-vector local * parentWorld) composition order.
        Matrix4x4 parentLocal = Matrix4x4.CreateRotationY(0.5f)
            * Matrix4x4.CreateTranslation(2f, 1f, 0f);
        Matrix4x4 childLocal = Matrix4x4.CreateScale(1f, 2f, 1f)
            * Matrix4x4.CreateTranslation(0f, 0f, 3f);

        var model = ModelRoot.CreateModel();
        var scene = model.UseScene(0);
        var mesh = model.CreateMesh("m");
        mesh.CreatePrimitive()
            .WithVertexAccessor("POSITION", TrianglePositions)
            .WithIndicesAccessor(PrimitiveType.TRIANGLES, [0, 1, 2]);
        Node parent = scene.CreateNode("parent");
        parent.LocalMatrix = parentLocal;
        Node child = parent.CreateNode("child");
        child.LocalMatrix = childLocal;
        child.Mesh = mesh;
        string path = PathFor("nested.glb");
        model.SaveGLB(path);

        MeshData loaded = Assert.Single(GltfMeshLoader.Load(path).Parts).Mesh;

        Matrix4x4 world = childLocal * parentLocal;
        Matrix4x4 wrongOrder = parentLocal * childLocal;
        for (int i = 0; i < 3; i++)
        {
            Vector3 expected = Vector3.Transform(TrianglePositions[i], world);
            Vector3 wrong = Vector3.Transform(TrianglePositions[i], wrongOrder);
            Assert.True((loaded.Positions[i] - expected).Length() <= 1e-6f * (1f + expected.Length()),
                $"vertex {i}: {loaded.Positions[i]} vs {expected}");
            // Fixture-power guard: the two orders must actually differ here.
            Assert.True((expected - wrong).Length() > 1e-3f,
                "fixture transforms commute — order is not being pinned");
        }
    }

    [Fact]
    public void TriangleFan_DecodesToTriangles()
    {
        Vector3[] quad =
        [
            new(0f, 0f, 0f), new(1f, 0f, 0f), new(1f, 1f, 0f), new(0f, 1f, 0f),
        ];
        string path = SaveSchema2Primitive("fan.glb", quad, normals: null,
            [0, 1, 2, 3], PrimitiveType.TRIANGLE_FAN, Matrix4x4.Identity);

        MeshData mesh = Assert.Single(GltfMeshLoader.Load(path).Parts).Mesh;

        Assert.Equal(2, mesh.TriangleCount);
        Assert.Equal(Vector3.UnitZ, WindingNormal(mesh, 0));
        Assert.Equal(Vector3.UnitZ, WindingNormal(mesh, 1));
    }

    [Fact]
    public void MirroredNode_WithoutNormals_FlatNormalsMatchFlippedWinding()
    {
        // The flat-normal bake path has its own winding-flip application;
        // a mirror must yield front faces whose generated normals agree
        // with the (flipped) indexed winding.
        string path = SaveSchema2Primitive("mirror-flat.glb", TrianglePositions,
            normals: null, [0, 1, 2], PrimitiveType.TRIANGLES,
            Matrix4x4.CreateScale(-1f, 1f, 1f));

        MeshData mesh = Assert.Single(GltfMeshLoader.Load(path).Parts).Mesh;

        Assert.Equal(Vector3.UnitZ, WindingNormal(mesh, 0));
        foreach (Vector3 n in mesh.Normals)
            Assert.Equal(Vector3.UnitZ, n);
    }

    // 1×1 RGB PNG whose pixel is (255, 0, 0), generated offline
    // (zlib/struct, Python stdlib) — the smallest valid image SharpGLTF
    // will embed.
    private static readonly byte[] OnePixelRedPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D,
        0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x02, 0x00, 0x00, 0x00, 0x90, 0x77, 0x53, 0xDE, 0x00, 0x00, 0x00,
        0x0C, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0xF8, 0xCF, 0xC0, 0x00,
        0x00, 0x03, 0x01, 0x01, 0x00, 0xC9, 0xFE, 0x92, 0xEF, 0x00, 0x00, 0x00,
        0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    [Fact]
    public void BaseColorTexture_Decodes_FactorKept_NoNote()
    {
        // Round 5 supersedes the round-4 drop-with-note pin for THIS channel:
        // baseColorTexture now decodes into LoadedMeshPart.BaseColorTexture
        // (RGB source → alpha 255), the factor stays on the Material, and
        // nothing is noted because nothing was dropped. Queue: round-5
        // decision log records the pin evolution.
        var factor = new Vector4(0.7f, 0.6f, 0.5f, 1f);
        var material = new MaterialBuilder("textured")
            .WithBaseColor(new SharpGLTF.Memory.MemoryImage(OnePixelRedPng), factor);
        string path = SaveBuilderTriangle("textured.glb", material);

        LoadedModel loaded = GltfMeshLoader.Load(path);

        LoadedMeshPart part = Assert.Single(loaded.Parts);
        Assert.Equal(MaterialKind.Lambert, part.Material.Kind);
        Assert.Equal(factor, part.Material.BaseColor);
        Assert.Null(part.Material.Albedo);   // loader is CPU-only (headless)
        Assert.NotNull(part.BaseColorTexture);
        Assert.Equal(1, part.BaseColorTexture.Width);
        Assert.Equal(1, part.BaseColorTexture.Height);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, part.BaseColorTexture.Pixels);
        Assert.Empty(loaded.Skipped);
    }

    [Fact]
    public void BaseColorTexture_PngWriterAuthored_RoundTripsBitwise()
    {
        // The demo authoring path end to end: PngWriter → SharpGLTF embed
        // → .glb → GltfMeshLoader → stb decode. Distinct channel values
        // pin pixel order and prove the writer's output is a PNG other
        // codecs accept.
        var pixels = new byte[2 * 2 * 4];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = (byte)(13 + i * 11);
        byte[] png = PngWriter.Encode(new TextureData(2, 2, pixels));
        var material = new MaterialBuilder("writer-textured")
            .WithBaseColor(new SharpGLTF.Memory.MemoryImage(png), Vector4.One);
        string path = SaveBuilderTriangle("writer-textured.glb", material);

        LoadedMeshPart part = Assert.Single(GltfMeshLoader.Load(path).Parts);
        Assert.NotNull(part.BaseColorTexture);
        Assert.Equal(2, part.BaseColorTexture.Width);
        Assert.Equal(pixels, part.BaseColorTexture.Pixels);
    }

    // Review wf_6e7139d4 findings 1+4: the three round-5 honesty-note
    // branches in ExtractBaseColorTexture shipped untested — the exact
    // defect class round-4's finding #7 already flagged once. Each branch
    // now has a pin; the TEXCOORD one is mutation-verified (the finder's
    // own `!= 0` → `== 999` probe survived the old suite and dies here).

    [Fact]
    public void BaseColorTexture_NonZeroTexCoordSet_DroppedWithNote_FactorKept()
    {
        var factor = new Vector4(0.7f, 0.6f, 0.5f, 1f);
        var material = new MaterialBuilder("texcoord1");
        material.WithBaseColor(factor);
        material.UseChannel(KnownChannel.BaseColor).UseTexture()
            .WithPrimaryImage(new SharpGLTF.Memory.MemoryImage(OnePixelRedPng))
            .WithCoordinateSet(1);
        string path = SaveBuilderTriangle("texcoord1.glb", material);

        LoadedModel loaded = GltfMeshLoader.Load(path);

        LoadedMeshPart part = Assert.Single(loaded.Parts);
        Assert.Null(part.BaseColorTexture);
        Assert.Equal(factor, part.Material.BaseColor);
        Assert.Contains(loaded.Skipped, s => s.Contains("TEXCOORD_1"));
    }

    [Fact]
    public void BaseColorTexture_NonRepeatWrap_NotedButStillLoaded()
    {
        var material = new MaterialBuilder("clamped");
        material.WithBaseColor(Vector4.One);
        material.UseChannel(KnownChannel.BaseColor).UseTexture()
            .WithPrimaryImage(new SharpGLTF.Memory.MemoryImage(OnePixelRedPng))
            .WithSampler(TextureWrapMode.CLAMP_TO_EDGE, TextureWrapMode.REPEAT);
        string path = SaveBuilderTriangle("clamped.glb", material);

        LoadedModel loaded = GltfMeshLoader.Load(path);

        LoadedMeshPart part = Assert.Single(loaded.Parts);
        Assert.NotNull(part.BaseColorTexture);   // loads anyway, sampled REPEAT
        Assert.Contains(loaded.Skipped, s => s.Contains("sampler wrap"));
    }

    [Fact]
    public void BaseColorTexture_TextureTransform_NotedButStillLoaded()
    {
        var material = new MaterialBuilder("transformed");
        material.WithBaseColor(Vector4.One);
        material.UseChannel(KnownChannel.BaseColor).UseTexture()
            .WithPrimaryImage(new SharpGLTF.Memory.MemoryImage(OnePixelRedPng))
            .WithTransform(new Vector2(0.25f, 0f), Vector2.One);
        string path = SaveBuilderTriangle("transformed.glb", material);

        LoadedModel loaded = GltfMeshLoader.Load(path);

        LoadedMeshPart part = Assert.Single(loaded.Parts);
        Assert.NotNull(part.BaseColorTexture);   // loads, sampled untransformed
        Assert.Contains(loaded.Skipped, s => s.Contains("KHR_texture_transform"));
    }

    [Fact]
    public void BaseColorTexture_UndecodableImage_DroppedWithNote_FactorKept()
    {
        // Valid PNG signature (so SharpGLTF's MIME sniff embeds it) but an
        // absurd IHDR width stb hard-rejects (a flipped deflate byte proved
        // insufficient — stb ignores checksums and decoded it anyway).
        // Decode fails inside the loader, which must degrade to
        // note + factor, never throw.
        byte[] corrupt = (byte[])OnePixelRedPng.Clone();
        corrupt[16] = 0x7F;   // IHDR width high byte → ~2.1 gigapixel row
        var factor = new Vector4(0.7f, 0.6f, 0.5f, 1f);
        var material = new MaterialBuilder("corrupt")
            .WithBaseColor(new SharpGLTF.Memory.MemoryImage(corrupt), factor);
        string path = SaveBuilderTriangle("corrupt.glb", material);

        LoadedModel loaded = GltfMeshLoader.Load(path);

        LoadedMeshPart part = Assert.Single(loaded.Parts);
        Assert.Null(part.BaseColorTexture);
        Assert.Equal(factor, part.Material.BaseColor);
        Assert.Contains(loaded.Skipped, s => s.Contains("decode failed"));
    }

    [Fact]
    public void NonBaseColorTextureChannel_StillDroppedWithNote()
    {
        // The round-4 honesty mechanism survives for every OTHER channel
        // (no PBR): an emissive texture is counted and dropped.
        var material = new MaterialBuilder("emissive-textured")
            .WithBaseColor(new Vector4(0.7f, 0.6f, 0.5f, 1f));
        material.WithChannelImage(
            KnownChannel.Emissive, new SharpGLTF.Memory.MemoryImage(OnePixelRedPng));
        string path = SaveBuilderTriangle("emissive-textured.glb", material);

        LoadedModel loaded = GltfMeshLoader.Load(path);

        LoadedMeshPart part = Assert.Single(loaded.Parts);
        Assert.Null(part.BaseColorTexture);
        Assert.Contains(loaded.Skipped,
            s => s.Contains("non-baseColor texture channel"));
    }

    private static void AddUnitTriangle(
        PrimitiveBuilder<MaterialBuilder, VertexPositionNormal, VertexTexture1, VertexEmpty> primitive,
        float offsetX = 0f)
    {
        primitive.AddTriangle(
            (new VertexPositionNormal(offsetX + 0f, 0f, 0f, 0f, 0f, 1f), new VertexTexture1(Vector2.Zero)),
            (new VertexPositionNormal(offsetX + 1f, 0f, 0f, 0f, 0f, 1f), new VertexTexture1(Vector2.UnitX)),
            (new VertexPositionNormal(offsetX + 0f, 1f, 0f, 0f, 0f, 1f), new VertexTexture1(Vector2.UnitY)));
    }
}
