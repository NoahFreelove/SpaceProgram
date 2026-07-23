using System;
using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SharpGLTF.Schema2;

namespace Demo.Phase6;

/// <summary>
/// Authors the demo's sample rocket as a real .glb on disk (SceneBuilder +
/// one low-level mirrored node), so the demo exercises the SAME public
/// file-loading path a user's Blender export would — and the repo carries
/// no binary assets. Parts: body cylinder, nose cone, engine bell, four
/// fins (one of them a MIRRORED node instance — the negative-determinant
/// winding case, live), and an unlit beacon (KHR_materials_unlit).
/// </summary>
internal static class SampleVessel
{
    private const int Segments = 24;

    // Vessel proportions in meters (Y up, origin at body center).
    private const float BodyRadius = 0.5f;
    private const float BodyBottom = -1.5f, BodyTop = 1.5f;
    private const float NoseTip = 2.6f;
    private const float BellBottom = -2.1f, BellRadius = 0.38f;

    public static void WriteTo(string path)
    {
        var scene = new SceneBuilder("sample-vessel");

        // Round 5: the hull carries a generated baseColor texture (panel
        // grid, roll-pattern checker, flag block), embedded in the .glb via
        // PngWriter — so the sample exercises the loader's texture path.
        var white = new MaterialBuilder("hull").WithBaseColor(
            new SharpGLTF.Memory.MemoryImage(BuildHullTexturePng()),
            new Vector4(1f, 1f, 1f, 1f));
        var red = new MaterialBuilder("nose").WithBaseColor(new Vector4(0.80f, 0.15f, 0.12f, 1f));
        var dark = new MaterialBuilder("bell").WithBaseColor(new Vector4(0.20f, 0.20f, 0.22f, 1f));
        var orange = new MaterialBuilder("fin").WithBaseColor(new Vector4(0.95f, 0.55f, 0.10f, 1f));
        var beacon = new MaterialBuilder("beacon").WithUnlitShader()
            .WithBaseColor(new Vector4(0.15f, 1.00f, 0.35f, 1f));

        scene.AddRigidMesh(BuildBody(white), Matrix4x4.Identity);
        scene.AddRigidMesh(BuildCone("nose", red, BodyRadius, BodyTop, NoseTip), Matrix4x4.Identity);
        scene.AddRigidMesh(BuildBell(dark), Matrix4x4.Identity);
        scene.AddRigidMesh(BuildBeacon(beacon), Matrix4x4.Identity);

        // Three fins by rotation; the fourth is added below as a MIRRORED
        // Schema2 node so a real file exercises the loader's winding rule.
        var fin = BuildFin(orange);
        scene.AddRigidMesh(fin, Matrix4x4.Identity);                                  // +X
        scene.AddRigidMesh(fin, Matrix4x4.CreateRotationY(MathF.PI / 2f));            // -Z
        scene.AddRigidMesh(fin, Matrix4x4.CreateRotationY(-MathF.PI / 2f));           // +Z

        ModelRoot model = scene.ToGltf2();
        SharpGLTF.Schema2.Mesh? finMesh = null;
        foreach (SharpGLTF.Schema2.Mesh mesh in model.LogicalMeshes)
            if (mesh.Name == "fin")
                finMesh = mesh;
        if (finMesh is null)
            throw new InvalidOperationException("fin mesh missing from authored model");
        Node mirrored = model.DefaultScene.CreateNode("fin-mirrored");
        mirrored.Mesh = finMesh;
        mirrored.LocalMatrix = Matrix4x4.CreateScale(-1f, 1f, 1f);                    // -X

        model.SaveGLB(path);
    }

    private static MeshBuilder<VertexPositionNormal, VertexTexture1> BuildBody(
        MaterialBuilder material)
    {
        var mesh = new MeshBuilder<VertexPositionNormal, VertexTexture1>("body");
        var primitive = mesh.UsePrimitive(material);
        for (int i = 0; i < Segments; i++)
        {
            (Vector3 n0, Vector3 n1) = RimNormals(i);
            Vector3 b0 = n0 * BodyRadius + Vector3.UnitY * BodyBottom;
            Vector3 b1 = n1 * BodyRadius + Vector3.UnitY * BodyBottom;
            Vector3 t0 = n0 * BodyRadius + Vector3.UnitY * BodyTop;
            Vector3 t1 = n1 * BodyRadius + Vector3.UnitY * BodyTop;
            float u0 = (float)i / Segments, u1 = (float)(i + 1) / Segments;
            // v = 0 = image TOP (engine/glTF convention, §36) = rocket TOP,
            // so the texture reads upright on the hull.
            AddQuad(primitive, (b0, n0, new Vector2(u0, 1f)), (b1, n1, new Vector2(u1, 1f)),
                (t1, n1, new Vector2(u1, 0f)), (t0, n0, new Vector2(u0, 0f)));
        }
        return mesh;
    }

    private static MeshBuilder<VertexPositionNormal, VertexTexture1> BuildCone(
        string name, MaterialBuilder material, float rimRadius, float rimY, float tipY)
    {
        var mesh = new MeshBuilder<VertexPositionNormal, VertexTexture1>(name);
        var primitive = mesh.UsePrimitive(material);
        float slope = rimRadius / (tipY - rimY);
        var tip = new Vector3(0f, tipY, 0f);
        for (int i = 0; i < Segments; i++)
        {
            (Vector3 r0, Vector3 r1) = RimNormals(i);
            Vector3 p0 = r0 * rimRadius + Vector3.UnitY * rimY;
            Vector3 p1 = r1 * rimRadius + Vector3.UnitY * rimY;
            Vector3 n0 = Vector3.Normalize(r0 + Vector3.UnitY * slope);
            Vector3 n1 = Vector3.Normalize(r1 + Vector3.UnitY * slope);
            Vector3 nTip = Vector3.Normalize(n0 + n1);
            primitive.AddTriangle(
                Vx(p0, n0, new Vector2((float)i / Segments, 0f)),
                Vx(tip, nTip, new Vector2(((float)i + 0.5f) / Segments, 1f)),
                Vx(p1, n1, new Vector2((float)(i + 1) / Segments, 0f)));
        }
        return mesh;
    }

    /// <summary>Engine bell: an outward-flaring truncated cone, normals
    /// flipped outward-down; open at both ends (it reads fine from outside).</summary>
    private static MeshBuilder<VertexPositionNormal, VertexTexture1> BuildBell(
        MaterialBuilder material)
    {
        var mesh = new MeshBuilder<VertexPositionNormal, VertexTexture1>("bell");
        var primitive = mesh.UsePrimitive(material);
        float slope = (BellRadius - 0.2f) / (BodyBottom - BellBottom);
        for (int i = 0; i < Segments; i++)
        {
            (Vector3 r0, Vector3 r1) = RimNormals(i);
            Vector3 top0 = r0 * 0.2f + Vector3.UnitY * BodyBottom;
            Vector3 top1 = r1 * 0.2f + Vector3.UnitY * BodyBottom;
            Vector3 bot0 = r0 * BellRadius + Vector3.UnitY * BellBottom;
            Vector3 bot1 = r1 * BellRadius + Vector3.UnitY * BellBottom;
            Vector3 n0 = Vector3.Normalize(r0 - Vector3.UnitY * slope);
            Vector3 n1 = Vector3.Normalize(r1 - Vector3.UnitY * slope);
            float u0 = (float)i / Segments, u1 = (float)(i + 1) / Segments;
            AddQuad(primitive, (bot0, n0, new Vector2(u0, 0f)), (bot1, n1, new Vector2(u1, 0f)),
                (top1, n1, new Vector2(u1, 1f)), (top0, n0, new Vector2(u0, 1f)));
        }
        return mesh;
    }

    /// <summary>A fin extending +X, spanning the lower hull — a CLOSED thin
    /// triangular prism, deliberately not a double-sided plate: every face
    /// is single-sided outward, so the mirrored node instance genuinely
    /// exercises the loader's winding rule (review wf_74e407e9: a
    /// double-sided plate renders correctly from every angle even with the
    /// winding flip broken, making the demo's "live" check unfailable —
    /// with a closed prism, a broken flip shows the -X fin inside-out).</summary>
    private static MeshBuilder<VertexPositionNormal, VertexTexture1> BuildFin(
        MaterialBuilder material)
    {
        var mesh = new MeshBuilder<VertexPositionNormal, VertexTexture1>("fin");
        var primitive = mesh.UsePrimitive(material);
        const float half = 0.03f;
        // CCW profile in the XY plane (right triangle: root, out, up).
        Vector2[] profile =
        [
            new(BodyRadius - 0.05f, BodyBottom),
            new(1.25f, BodyBottom),
            new(BodyRadius - 0.05f, -0.2f),
        ];
        Vector3 At(int i, float z) => new(profile[i].X, profile[i].Y, z);

        // Caps: +Z keeps the CCW profile order, -Z reverses it.
        primitive.AddTriangle(Vx(At(0, half), Vector3.UnitZ, Vector2.Zero),
            Vx(At(1, half), Vector3.UnitZ, Vector2.UnitX),
            Vx(At(2, half), Vector3.UnitZ, Vector2.UnitY));
        primitive.AddTriangle(Vx(At(0, -half), -Vector3.UnitZ, Vector2.Zero),
            Vx(At(2, -half), -Vector3.UnitZ, Vector2.UnitY),
            Vx(At(1, -half), -Vector3.UnitZ, Vector2.UnitX));

        // Walls: for a CCW profile edge a->b the outward normal is
        // (dy, -dx); winding (a+, b-, b+) / (a+, a-, b-) faces it.
        for (int i = 0; i < 3; i++)
        {
            int j = (i + 1) % 3;
            Vector2 d = profile[j] - profile[i];
            var n = Vector3.Normalize(new Vector3(d.Y, -d.X, 0f));
            primitive.AddTriangle(Vx(At(i, half), n, Vector2.Zero),
                Vx(At(j, -half), n, Vector2.One), Vx(At(j, half), n, Vector2.UnitX));
            primitive.AddTriangle(Vx(At(i, half), n, Vector2.Zero),
                Vx(At(i, -half), n, Vector2.UnitY), Vx(At(j, -half), n, Vector2.One));
        }
        return mesh;
    }

    /// <summary>Unlit beacon: a small octahedron just below the nose tip.</summary>
    private static MeshBuilder<VertexPositionNormal, VertexTexture1> BuildBeacon(
        MaterialBuilder material)
    {
        var mesh = new MeshBuilder<VertexPositionNormal, VertexTexture1>("beacon");
        var primitive = mesh.UsePrimitive(material);
        var center = new Vector3(0f, NoseTip + 0.12f, 0f);
        const float r = 0.09f;
        Vector3 top = center + Vector3.UnitY * r, bottom = center - Vector3.UnitY * r;
        Vector3[] ring =
        [
            center + Vector3.UnitX * r, center + Vector3.UnitZ * r,
            center - Vector3.UnitX * r, center - Vector3.UnitZ * r,
        ];
        for (int i = 0; i < 4; i++)
        {
            Vector3 a = ring[i], b = ring[(i + 1) % 4];
            Vector3 nUp = Vector3.Normalize(Vector3.Cross(b - top, a - top));
            Vector3 nDown = Vector3.Normalize(Vector3.Cross(a - bottom, b - bottom));
            primitive.AddTriangle(Vx(top, nUp, Vector2.Zero), Vx(b, nUp, Vector2.UnitY),
                Vx(a, nUp, Vector2.UnitX));
            primitive.AddTriangle(Vx(bottom, nDown, Vector2.Zero), Vx(a, nDown, Vector2.UnitX),
                Vx(b, nDown, Vector2.UnitY));
        }
        return mesh;
    }

    /// <summary>256×256 hull art: near-white panels with grid seams, a
    /// black/white roll-pattern checker, a small three-stripe flag block,
    /// and a dark band at the engine end. Encoded through the engine's
    /// PngWriter so the .glb embeds a real PNG.</summary>
    private static byte[] BuildHullTexturePng()
    {
        const int size = 256;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            float v = (y + 0.5f) / size;   // 0 = image top = rocket top
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size;
                (byte r, byte g, byte b) = HullPixel(u, v, x, y);
                int o = (y * size + x) * 4;
                pixels[o + 0] = r; pixels[o + 1] = g; pixels[o + 2] = b;
                pixels[o + 3] = 255;
            }
        }
        return Engine.Rendering.PngWriter.Encode(
            new Engine.Rendering.TextureData(size, size, pixels));
    }

    private static (byte, byte, byte) HullPixel(float u, float v, int x, int y)
    {
        if (v > 0.88f)
            return (58, 60, 66);                       // dark engine-end band
        if (v is > 0.42f and < 0.58f && u < 0.25f)     // roll-pattern checker
        {
            bool black = ((x / 16) + (y / 16)) % 2 == 0;
            return black ? ((byte)30, (byte)32, (byte)36) : ((byte)235, (byte)236, (byte)240);
        }
        if (u is > 0.55f and < 0.74f && v is > 0.12f and < 0.30f)   // flag block
        {
            float band = (u - 0.55f) / 0.19f;
            if (band < 1f / 3f) return (0, 140, 150);
            if (band < 2f / 3f) return (240, 240, 244);
            return (220, 120, 30);
        }
        bool seam = x % 32 < 2 || y % 32 < 2;          // panel grid
        return seam ? ((byte)178, (byte)181, (byte)189) : ((byte)218, (byte)221, (byte)227);
    }

    private static (Vector3, Vector3) RimNormals(int segment)
    {
        float a0 = 2f * MathF.PI * segment / Segments;
        float a1 = 2f * MathF.PI * (segment + 1) / Segments;
        return (new Vector3(MathF.Cos(a0), 0f, MathF.Sin(a0)),
                new Vector3(MathF.Cos(a1), 0f, MathF.Sin(a1)));
    }

    private static void AddQuad(
        PrimitiveBuilder<MaterialBuilder, VertexPositionNormal, VertexTexture1, VertexEmpty> primitive,
        (Vector3 P, Vector3 N, Vector2 Uv) a, (Vector3 P, Vector3 N, Vector2 Uv) b,
        (Vector3 P, Vector3 N, Vector2 Uv) c, (Vector3 P, Vector3 N, Vector2 Uv) d)
    {
        primitive.AddTriangle(Vx(a.P, a.N, a.Uv), Vx(c.P, c.N, c.Uv), Vx(b.P, b.N, b.Uv));
        primitive.AddTriangle(Vx(a.P, a.N, a.Uv), Vx(d.P, d.N, d.Uv), Vx(c.P, c.N, c.Uv));
    }

    private static VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty> Vx(
        Vector3 position, Vector3 normal, Vector2 uv) =>
        (new VertexPositionNormal(position, normal), new VertexTexture1(uv));
}
