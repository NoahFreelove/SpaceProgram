using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Game.Client.Visuals;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>Draws small pictures of parts and craft on the CPU, so that a shelf of a hundred parts can be painted in the
/// background without touching the renderer. Uses the same models and liveries as the hall.</summary>
internal static class PartPainter
{
    private const int Samples = 2, SkinSize = 192;
    private static readonly Vector3 Key = Vector3.Normalize(new(-.55f, .75f, .85f)), Fill = Vector3.Normalize(new(.9f, .15f, .5f));
    private static readonly Vector3 Rim = Vector3.Normalize(new(.5f, .35f, -.9f)), Half = Vector3.Normalize(Key + Vector3.UnitZ);
    private static readonly ConcurrentDictionary<string, Lazy<Skin>> Skins = new(StringComparer.Ordinal);

    /// <summary>A livery reduced to what a small picture can show, in linear light.</summary>
    private sealed record Skin(int Width, int Height, Vector3[] Texels)
    {
        internal Vector3 At(Vector2 uv)
        {
            int x = Math.Min(Width - 1, (int)((uv.X - MathF.Floor(uv.X)) * Width)), y = Math.Min(Height - 1, (int)((uv.Y - MathF.Floor(uv.Y)) * Height));
            return Texels[y * Width + x];
        }
    }

    private readonly record struct Piece(PartModelSection Section, Skin? Skin, Matrix4x4 Place);

    /// <summary>Square picture with a transparent background: display colours, straight alpha, top row first.</summary>
    internal static byte[] Paint(PartDefinition part, int size)
    {
        // Things that hang on a wall are shown from outside, the rest a little from above, and a heat shield from below.
        bool hangs = PartDimensions.IsSurfacePart(part) || part.Kind == PartKind.RadialDecoupler;
        float nod = part.Kind == PartKind.HeatShield ? -.45f : hangs ? .30f : .22f;
        var pieces = new List<Piece>(); Add(pieces, part, Matrix4x4.Identity, ShownOpen(part) ? 1 : 0, 0);
        return Paint(pieces, Matrix4x4.CreateRotationY(hangs ? -.95f : -.5f) * Matrix4x4.CreateRotationX(nod), Prominence(part), size);
    }

    /// <summary>A whole craft, standing up.</summary>
    internal static byte[] Paint(IReadOnlyList<PlacedPart> craft, int size)
    {
        var pieces = new List<Piece>();
        foreach (var p in craft)
        {
            var turn = new Quaternion((float)p.Orientation.X, (float)p.Orientation.Y, (float)p.Orientation.Z, (float)p.Orientation.W);
            var place = Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation((float)p.Position.X, (float)p.Position.Y, (float)p.Position.Z);
            Add(pieces, p.Part, place, 0, 0);
        }
        return Paint(pieces, Matrix4x4.CreateRotationY(-.5f) * Matrix4x4.CreateRotationX(.06f), 1.06f, size);
    }

    private static void Add(List<Piece> pieces, PartDefinition part, in Matrix4x4 place, double deploy, int variant)
    {
        foreach (var section in PartModels.Create(part).Flatten(deploy).Sections)
            pieces.Add(new(section, section.Skin is { } skin ? SkinOf(skin.Replace("{v}", variant.ToString(), StringComparison.Ordinal)) : null, place));
    }

    /// <summary>Folded panels and legs all look like boxes.</summary>
    private static bool ShownOpen(PartDefinition p) => p.Kind is PartKind.LandingGear or PartKind.LandingLeg or PartKind.Antenna or PartKind.SolarPanel;

    /// <summary>Big parts fill their picture and small ones stay smaller, without losing them.</summary>
    private static float Prominence(PartDefinition p) => PartFacts.Size(p) switch
    { PartSize.XS => .74f, PartSize.S => .82f, PartSize.M => .90f, PartSize.L => .96f, _ => 1 };

    private static byte[] Paint(List<Piece> pieces, in Matrix4x4 view, float prominence, int size)
    {
        int wide = size * Samples; var color = new Vector4[wide * wide]; var depth = new float[wide * wide]; Array.Fill(depth, float.NegativeInfinity);
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var piece in pieces)
        {
            var turn = piece.Place * view;
            foreach (var p in piece.Section.Mesh.Positions) { var q = Vector3.Transform(p, turn); min = Vector3.Min(min, q); max = Vector3.Max(max, q); }
        }
        var middle = (min + max) / 2; float scale = wide * .90f * prominence / Math.Max(max.X - min.X, max.Y - min.Y);
        foreach (var piece in pieces) Draw(piece, piece.Place * view, middle, scale, wide, color, depth);
        return Reduce(color, size);
    }

    private static void Draw(in Piece piece, in Matrix4x4 turn, Vector3 middle, float scale, int wide, Vector4[] color, float[] depth)
    {
        var mesh = piece.Section.Mesh; var at = new Vector3[mesh.Positions.Length]; var normals = new Vector3[at.Length];
        for (int i = 0; i < at.Length; i++)
        {
            var p = (Vector3.Transform(mesh.Positions[i], turn) - middle) * scale;
            at[i] = new(p.X + wide / 2f, wide / 2f - p.Y, p.Z); normals[i] = Vector3.TransformNormal(mesh.Normals[i], turn);
        }
        for (int t = 0; t + 2 < mesh.Indices.Length; t += 3)
        {
            int ia = (int)mesh.Indices[t], ib = (int)mesh.Indices[t + 1], ic = (int)mesh.Indices[t + 2]; Vector3 a = at[ia], b = at[ib], c = at[ic];
            // Counter-clockwise from outside turns clockwise once y points down.
            float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X); if (area >= -1e-6f) continue;
            int x0 = Math.Max(0, (int)Math.Min(a.X, Math.Min(b.X, c.X))), x1 = Math.Min(wide - 1, (int)Math.Max(a.X, Math.Max(b.X, c.X)) + 1);
            int y0 = Math.Max(0, (int)Math.Min(a.Y, Math.Min(b.Y, c.Y))), y1 = Math.Min(wide - 1, (int)Math.Max(a.Y, Math.Max(b.Y, c.Y)) + 1);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + .5f, py = y + .5f;
                    float u = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area, v = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area;
                    float w = 1 - u - v; if (u < 0 || v < 0 || w < 0) continue;
                    float z = a.Z * u + b.Z * v + c.Z * w; int cell = y * wide + x; if (z <= depth[cell]) continue;
                    var uv = mesh.Uvs[ia] * u + mesh.Uvs[ib] * v + mesh.Uvs[ic] * w;
                    depth[cell] = z; color[cell] = new(Shade(piece, uv, Vector3.Normalize(normals[ia] * u + normals[ib] * v + normals[ic] * w)), 1);
                }
        }
    }

    private static Vector3 Shade(in Piece piece, Vector2 uv, Vector3 n)
    {
        var m = piece.Section.Material; var albedo = new Vector3(m.BaseColor.X, m.BaseColor.Y, m.BaseColor.Z);
        if (piece.Skin is { } skin) albedo *= skin.At(uv);
        float key = Math.Max(0, Vector3.Dot(n, Key)), fill = Math.Max(0, Vector3.Dot(n, Fill)), rim = Math.Max(0, Vector3.Dot(n, Rim)), sky = .5f + .5f * n.Y;
        var light = new Vector3(1.25f, 1.17f, 1.05f) * key + new Vector3(.22f, .28f, .38f) * fill + new Vector3(.30f, .34f, .40f) * rim;
        light += Vector3.Lerp(new(.12f, .115f, .11f), new(.34f, .37f, .42f), sky);
        float polish = 1 - m.Roughness, glint = MathF.Pow(Math.Max(0, Vector3.Dot(n, Half)), 8 + 90 * polish * polish) * polish;
        // Metal mostly shows its surroundings: a bright band above, a dark one at the horizon.
        var mirror = Vector3.Lerp(new(.10f, .11f, .13f), new(1.0f, 1.0f, .98f), Smooth(-.25f, .75f, n.Y * .55f + n.X * -.45f + n.Z * .2f));
        return albedo * Vector3.Lerp(light, light * .35f + mirror * 1.15f, m.Metallic) + new Vector3(glint * .8f) + m.Emissive * .25f;
    }
    private static float Smooth(float a, float b, float v) { float t = Math.Clamp((v - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }

    private static Skin SkinOf(string key) => Skins.GetOrAdd(key, k => new(() => Shrink(PartSkins.Create(k)))).Value;
    private static Skin Shrink(TextureData full)
    {
        int step = Math.Max(1, Math.Max(full.Width, full.Height) / SkinSize), width = full.Width / step, height = full.Height / step;
        var texels = new Vector3[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var sum = Vector3.Zero;
                for (int j = 0; j < step; j++)
                    for (int i = 0; i < step; i++)
                    {
                        int at = ((y * step + j) * full.Width + x * step + i) * 4;
                        sum += new Vector3(Linear[full.Pixels[at]], Linear[full.Pixels[at + 1]], Linear[full.Pixels[at + 2]]);
                    }
                texels[y * width + x] = sum / (step * step);
            }
        return new(width, height, texels);
    }
    private static readonly float[] Linear = MakeLinear();
    private static float[] MakeLinear() { var t = new float[256]; for (int i = 0; i < 256; i++) t[i] = MathF.Pow(i / 255f, 2.2f); return t; }

    private static byte[] Reduce(Vector4[] color, int size)
    {
        var result = new byte[size * size * 4]; int wide = size * Samples;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                var sum = Vector4.Zero;
                for (int j = 0; j < Samples; j++) for (int i = 0; i < Samples; i++) sum += Encode(color[(y * Samples + j) * wide + x * Samples + i]);
                int at = (y * size + x) * 4; if (sum.W <= 0) continue;
                for (int c = 0; c < 3; c++) result[at + c] = (byte)(Math.Clamp(sum[c] / sum.W, 0, 1) * 255 + .5f);
                result[at + 3] = (byte)(sum.W / (Samples * Samples) * 255 + .5f);
            }
        return result;
    }
    private static Vector4 Encode(Vector4 c)
    {
        static float Curve(float v)
        {
            v *= .74f; v = v * (2.51f * v + .03f) / (v * (2.43f * v + .59f) + .14f); return MathF.Pow(Math.Clamp(v, 0, 1), 1 / 2.2f);
        }
        return c.W == 0 ? default : new(Curve(c.X), Curve(c.Y), Curve(c.Z), 1);
    }
}
