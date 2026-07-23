using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Engine.Core;
using SharpGLTF.Schema2;

namespace Engine.Rendering;

/// <summary>A loaded glTF model: drawable parts plus an honest record of
/// anything the loader skipped.</summary>
/// <param name="Name">The default scene's name, or the file name (without
/// extension) when the scene is unnamed.</param>
/// <param name="Parts">One entry per triangle primitive, node transform
/// baked, validated (<see cref="MeshData.Validate"/> green).</param>
/// <param name="Skipped">Human-readable notes for skipped content
/// (points/lines primitives, ignored textures, generated normals…). Empty
/// when everything drawable loaded as authored. Never silently truncated.</param>
public sealed record LoadedModel(
    string Name,
    IReadOnlyList<LoadedMeshPart> Parts,
    IReadOnlyList<string> Skipped);

/// <summary>One drawable part: a mesh in model-local space (node transform
/// already baked) and the flat material mapped from the glTF material.</summary>
/// <param name="Name">Node name (falls back to mesh name, then the node's
/// logical index; multi-primitive meshes append <c>#i</c> for i &gt; 0) —
/// the game's future part-lookup key.</param>
/// <param name="Mesh">CPU-side geometry; upload via
/// <see cref="ForwardRenderer.CreateMesh"/>.</param>
/// <param name="Material">baseColorFactor → <see cref="Material.Lambert"/>,
/// or <see cref="Material.Unlit"/> when the glTF material declares
/// KHR_materials_unlit. Its <see cref="Material.Albedo"/> is always null
/// here — the loader is CPU-only; upload <paramref name="BaseColorTexture"/>
/// via <see cref="ForwardRenderer.CreateTexture"/> and attach it yourself.</param>
/// <param name="BaseColorTexture">The decoded baseColorTexture (TEXCOORD_0,
/// Phase 6 round 5), or null when the material has none / it was dropped
/// with a <see cref="LoadedModel.Skipped"/> note. Shading is
/// texel × baseColorFactor, the glTF composition rule.</param>
public sealed record LoadedMeshPart(
    string Name,
    MeshData Mesh,
    Material Material,
    TextureData? BaseColorTexture = null);

/// <summary>
/// Loads glTF 2.0 models (.glb / .gltf) into the engine's mesh abstraction.
/// Pure CPU: produces <see cref="MeshData"/> + <see cref="Material"/> +
/// optional <see cref="TextureData"/>; upload happens through the existing
/// <see cref="ForwardRenderer.CreateMesh"/> /
/// <see cref="ForwardRenderer.CreateTexture"/>. No PBR — baseColorFactor,
/// baseColorTexture (round 5) and KHR_materials_unlit are the only
/// material inputs read (contract: rendering stays simple); every other
/// texture channel is dropped with a note.
/// </summary>
/// <remarks>
/// <para>
/// Conventions line up exactly: glTF is right-handed, +Y up, meters, CCW
/// front faces — all four match the engine's render conventions, so no
/// axis or unit conversion happens here (PRECISION.md §35). Vertices are
/// model-local floats, which is render-facing data (Invariant 1 compliant;
/// same stance as <see cref="MeshGenerators"/>): world placement happens
/// through <see cref="WorldTransform"/> doubles at draw time.
/// </para>
/// <para>
/// Node world transforms are composed and applied in DOUBLE precision
/// (<see cref="Mat4d"/>), rounded once to the float vertex arrays. A
/// negative-determinant (mirrored) bake flips triangle winding so CCW
/// front faces survive mirroring. Normals transform by inverse-transpose
/// and are renormalized; missing normals are generated flat (per face,
/// vertices duplicated); missing UVs zero-fill. Skinning, animations,
/// morph targets, vertex colors, and all texture/PBR channels are ignored
/// with a <see cref="LoadedModel.Skipped"/> note.
/// </para>
/// </remarks>
public static class GltfMeshLoader
{
    /// <summary>
    /// Loads the default scene of a glTF file with every node's world
    /// transform baked into its vertices (static pose; animations and
    /// skinning are ignored). One part per triangle primitive.
    /// </summary>
    /// <exception cref="InvalidDataException">No triangle geometry in the
    /// default scene, or the file is not valid glTF 2.0.</exception>
    public static LoadedModel Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        ModelRoot model;
        try
        {
            model = ModelRoot.Load(path);
        }
        catch (Exception e) when (e is not IOException)
        {
            throw new InvalidDataException(
                $"'{path}' is not readable as glTF 2.0: {e.Message}", e);
        }

        var parts = new List<LoadedMeshPart>();
        var skipped = new List<string>();

        Scene? scene = model.DefaultScene
            ?? (model.LogicalScenes.Count > 0 ? model.LogicalScenes[0] : null);
        if (scene is null)
            throw new InvalidDataException($"'{path}' declares no scene.");
        if (model.LogicalScenes.Count > 1)
            skipped.Add($"{model.LogicalScenes.Count - 1} non-default scene(s) ignored");
        if (model.LogicalAnimations.Count > 0)
            skipped.Add($"{model.LogicalAnimations.Count} animation(s) ignored (static pose)");

        foreach (Node root in scene.VisualChildren)
            WalkNode(root, Mat4d.Identity, parts, skipped);

        if (parts.Count == 0)
            throw new InvalidDataException(
                $"'{path}' contains no triangle geometry in its default scene.");

        string name = scene.Name ?? Path.GetFileNameWithoutExtension(path);
        return new LoadedModel(name, parts, skipped);
    }

    private static void WalkNode(
        Node node, in Mat4d parentWorld,
        List<LoadedMeshPart> parts, List<string> skipped)
    {
        // Row-vector convention: the node's local transform applies first.
        Mat4d world = ToMat4d(node.LocalMatrix) * parentWorld;

        if (node.Mesh is not null)
        {
            string baseName = node.Name ?? node.Mesh.Name ?? $"node[{node.LogicalIndex}]";
            if (node.Skin is not null)
                skipped.Add($"part '{baseName}': skinning ignored (static pose)");
            for (int i = 0; i < node.Mesh.Primitives.Count; i++)
            {
                string partName = i == 0 ? baseName : $"{baseName}#{i}";
                LoadPrimitive(node.Mesh.Primitives[i], partName, world, parts, skipped);
            }
        }

        foreach (Node child in node.VisualChildren)
            WalkNode(child, world, parts, skipped);
    }

    private static void LoadPrimitive(
        MeshPrimitive primitive, string partName, in Mat4d world,
        List<LoadedMeshPart> parts, List<string> skipped)
    {
        if (primitive.DrawPrimitiveType is not (PrimitiveType.TRIANGLES
            or PrimitiveType.TRIANGLE_STRIP or PrimitiveType.TRIANGLE_FAN))
        {
            skipped.Add($"part '{partName}': {primitive.DrawPrimitiveType} " +
                        "primitive skipped (triangles only)");
            return;
        }

        var positionAccessor = primitive.GetVertexAccessor("POSITION");
        if (positionAccessor is null)
        {
            skipped.Add($"part '{partName}': primitive without POSITION skipped");
            return;
        }

        var triangles = new List<(int A, int B, int C)>();
        foreach (var triangle in primitive.GetTriangleIndices())
            triangles.Add(triangle);
        if (triangles.Count == 0)
        {
            skipped.Add($"part '{partName}': primitive with no triangles skipped");
            return;
        }

        double determinant = world.Determinant();
        if (determinant == 0.0)
        {
            skipped.Add($"part '{partName}': singular (zero-scale) node " +
                        "transform — part skipped");
            return;
        }

        var sourcePositions = positionAccessor.AsVector3Array();
        var sourceNormals = primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();
        var sourceUvs = primitive.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
        if (primitive.GetVertexAccessor("COLOR_0") is not null)
            skipped.Add($"part '{partName}': vertex colors ignored");
        if (primitive.MorphTargetsCount > 0)
            skipped.Add($"part '{partName}': morph targets ignored");
        if (sourceUvs is null)
            skipped.Add($"part '{partName}': UVs missing — zero-filled");

        MeshData mesh = sourceNormals is null
            ? BakeWithFlatNormals(sourcePositions, sourceUvs, triangles, world, determinant)
            : BakeWithSourceNormals(sourcePositions, sourceNormals, sourceUvs,
                triangles, world, determinant);
        if (sourceNormals is null)
            skipped.Add($"part '{partName}': normals missing — flat normals generated");

        mesh.Validate();
        Material material = MapMaterial(primitive.Material, partName, skipped,
            out TextureData? baseColorTexture);
        parts.Add(new LoadedMeshPart(partName, mesh, material, baseColorTexture));
    }

    /// <summary>Bake keeping the authored (shared) vertices: positions by
    /// the world matrix, normals by its inverse-transpose, renormalized.
    /// A mirrored (negative-determinant) bake flips triangle winding. At
    /// identity, attributes pass through VERBATIM — no renormalization —
    /// so the §35 bit-exactness claim holds for normals too (a
    /// renormalizing pass shifts unit-in-float normals by ~1 ULP).</summary>
    private static MeshData BakeWithSourceNormals(
        IReadOnlyList<Vector3> sourcePositions,
        IReadOnlyList<Vector3> sourceNormals,
        IReadOnlyList<Vector2>? sourceUvs,
        List<(int A, int B, int C)> triangles,
        in Mat4d world, double determinant)
    {
        if (world == Mat4d.Identity)
        {
            int count = sourcePositions.Count;
            var rawPositions = new Vector3[count];
            var rawNormals = new Vector3[count];
            var rawUvs = new Vector2[count];
            for (int i = 0; i < count; i++)
            {
                rawPositions[i] = sourcePositions[i];
                rawNormals[i] = sourceNormals[i];
                if (sourceUvs is not null)
                    rawUvs[i] = sourceUvs[i];
            }
            var rawIndices = new uint[triangles.Count * 3];
            for (int t = 0; t < triangles.Count; t++)
            {
                (int a, int b, int c) = triangles[t];
                rawIndices[t * 3 + 0] = (uint)a;
                rawIndices[t * 3 + 1] = (uint)b;
                rawIndices[t * 3 + 2] = (uint)c;
            }
            return new MeshData(rawPositions, rawNormals, rawUvs, rawIndices);
        }

        if (!Mat4d.TryInvert(world, out Mat4d inverse))
            throw new InvalidDataException(
                "Non-singular determinant but inversion failed — degenerate node matrix.");
        Mat4d normalMatrix = inverse.Transposed();

        int vertexCount = sourcePositions.Count;
        var positions = new Vector3[vertexCount];
        var normals = new Vector3[vertexCount];
        var uvs = new Vector2[vertexCount];
        for (int i = 0; i < vertexCount; i++)
        {
            positions[i] = ToVector3(world.TransformPoint(ToVec3d(sourcePositions[i])));
            Vec3d n = normalMatrix.TransformDirection(ToVec3d(sourceNormals[i]));
            double length = n.Length;
            normals[i] = length > 0.0 ? ToVector3(n / length) : Vector3.UnitY;
            if (sourceUvs is not null)
                uvs[i] = sourceUvs[i];
        }

        var indices = new uint[triangles.Count * 3];
        bool flipWinding = determinant < 0.0;
        for (int t = 0; t < triangles.Count; t++)
        {
            (int a, int b, int c) = triangles[t];
            indices[t * 3 + 0] = (uint)a;
            indices[t * 3 + 1] = (uint)(flipWinding ? c : b);
            indices[t * 3 + 2] = (uint)(flipWinding ? b : c);
        }

        return new MeshData(positions, normals, uvs, indices);
    }

    /// <summary>Bake for primitives authored without normals: vertices are
    /// duplicated per triangle and given the geometric face normal, computed
    /// from the TRANSFORMED (post-bake, post-winding-flip) positions so
    /// mirroring and non-uniform scale are automatically consistent.</summary>
    private static MeshData BakeWithFlatNormals(
        IReadOnlyList<Vector3> sourcePositions,
        IReadOnlyList<Vector2>? sourceUvs,
        List<(int A, int B, int C)> triangles,
        in Mat4d world, double determinant)
    {
        int vertexCount = triangles.Count * 3;
        var positions = new Vector3[vertexCount];
        var normals = new Vector3[vertexCount];
        var uvs = new Vector2[vertexCount];
        var indices = new uint[vertexCount];

        bool flipWinding = determinant < 0.0;
        for (int t = 0; t < triangles.Count; t++)
        {
            (int a, int b, int c) = triangles[t];
            if (flipWinding)
                (b, c) = (c, b);

            Vec3d p0 = world.TransformPoint(ToVec3d(sourcePositions[a]));
            Vec3d p1 = world.TransformPoint(ToVec3d(sourcePositions[b]));
            Vec3d p2 = world.TransformPoint(ToVec3d(sourcePositions[c]));
            Vec3d cross = Vec3d.Cross(p1 - p0, p2 - p0);
            double length = cross.Length;
            Vector3 normal = length > 0.0 ? ToVector3(cross / length) : Vector3.UnitY;

            int o = t * 3;
            positions[o + 0] = ToVector3(p0);
            positions[o + 1] = ToVector3(p1);
            positions[o + 2] = ToVector3(p2);
            normals[o + 0] = normals[o + 1] = normals[o + 2] = normal;
            if (sourceUvs is not null)
            {
                uvs[o + 0] = sourceUvs[a];
                uvs[o + 1] = sourceUvs[b];
                uvs[o + 2] = sourceUvs[c];
            }
            indices[o + 0] = (uint)(o + 0);
            indices[o + 1] = (uint)(o + 1);
            indices[o + 2] = (uint)(o + 2);
        }

        return new MeshData(positions, normals, uvs, indices);
    }

    /// <summary>baseColorFactor → Lambert (or Unlit under
    /// KHR_materials_unlit). The baseColor TEXTURE is decoded (round 5);
    /// every other texture channel is noted and dropped (no PBR).</summary>
    private static Material MapMaterial(
        SharpGLTF.Schema2.Material? material, string partName, List<string> skipped,
        out TextureData? baseColorTexture)
    {
        baseColorTexture = null;
        if (material is null)
            return Material.Lambert(Vector4.One);

        Vector4 color = Vector4.One;
        int droppedTextureChannels = 0;
        foreach (MaterialChannel channel in material.Channels)
        {
            if (channel.Key == "BaseColor")
            {
                color = channel.Color;
                if (channel.Texture is not null)
                    baseColorTexture = ExtractBaseColorTexture(channel, partName, skipped);
            }
            else if (channel.Texture is not null)
            {
                droppedTextureChannels++;
            }
        }
        if (droppedTextureChannels > 0)
            skipped.Add($"part '{partName}': {droppedTextureChannels} non-baseColor " +
                        "texture channel(s) ignored (no PBR — flat contract renderer)");

        return material.Unlit ? Material.Unlit(color) : Material.Lambert(color);
    }

    /// <summary>Decodes the baseColorTexture, or returns null with an honest
    /// note (the ratified Skipped mechanism): non-zero TEXCOORD set,
    /// image-less texture, or undecodable bytes drop the texture and keep
    /// the factor. Unsupported sampler wrap modes and KHR_texture_transform
    /// are noted but the texture still loads (sampled REPEAT,
    /// untransformed).</summary>
    private static TextureData? ExtractBaseColorTexture(
        in MaterialChannel channel, string partName, List<string> skipped)
    {
        if (channel.TextureCoordinate != 0)
        {
            skipped.Add($"part '{partName}': baseColorTexture uses " +
                        $"TEXCOORD_{channel.TextureCoordinate} (only set 0 is " +
                        "loaded) — texture dropped, factor kept");
            return null;
        }
        if (channel.TextureTransform is not null)
            skipped.Add($"part '{partName}': KHR_texture_transform ignored " +
                        "(texture sampled untransformed)");
        TextureSampler? sampler = channel.Texture!.Sampler;
        if (sampler is not null &&
            (sampler.WrapS != TextureWrapMode.REPEAT || sampler.WrapT != TextureWrapMode.REPEAT))
            skipped.Add($"part '{partName}': sampler wrap {sampler.WrapS}/{sampler.WrapT} " +
                        "unsupported — sampled as REPEAT");

        Image? image = channel.Texture.PrimaryImage;
        if (image is null)
        {
            skipped.Add($"part '{partName}': baseColorTexture has no image — dropped");
            return null;
        }
        try
        {
            return TextureLoader.Decode(image.Content.Content.Span);
        }
        catch (InvalidDataException e)
        {
            skipped.Add($"part '{partName}': baseColorTexture decode failed " +
                        $"({e.Message}) — dropped, factor kept");
            return null;
        }
    }

    /// <summary>Elementwise float→double widening; both types are the same
    /// row-vector convention, so no reordering.</summary>
    private static Mat4d ToMat4d(in Matrix4x4 m) => new(
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44);

    private static Vec3d ToVec3d(in Vector3 v) => new(v.X, v.Y, v.Z);

    private static Vector3 ToVector3(in Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);
}
