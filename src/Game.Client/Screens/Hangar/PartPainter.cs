using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Rendering;
using Game.Client.Visuals;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>Draws a small picture of a part on the CPU, so that a shelf of a hundred parts can be painted in the
/// background without touching the renderer. Uses the same models and liveries as the hall.</summary>
internal static class PartPainter
{
    private const int Samples = 2;
    private static readonly Vector3 Key = Vector3.Normalize(new(-.55f, .75f, .85f)), Fill = Vector3.Normalize(new(.9f, .15f, .5f)), Rim = Vector3.Normalize(new(.5f, .35f, -.9f));

    /// <summary>Square picture with a transparent background: display colours, straight alpha, top row first.</summary>
    internal static byte[] Paint(PartDefinition part, int size)
    {
        var sections = PartModels.Create(part).Flatten(ShownOpen(part) ? 1 : 0).Sections;
        // Things that hang on a wall are shown from outside, the rest a little from above.
        bool hangs = PartDimensions.IsSurfacePart(part) || part.Kind == PartKind.RadialDecoupler;
        var turn = Matrix4x4.CreateRotationY(hangs ? -.95f : -.5f) * Matrix4x4.CreateRotationX(part.Kind == PartKind.HeatShield ? -.45f : hangs ? .30f : .22f);
        int wide = size * Samples; var color = new Vector4[wide * wide]; var depth = new float[wide * wide]; Array.Fill(depth, float.NegativeInfinity);

        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var section in sections)
            foreach (var p in section.Mesh.Positions) { var q = Vector3.Transform(p, turn); min = Vector3.Min(min, q); max = Vector3.Max(max, q); }
        var middle = (min + max) / 2; float scale = wide * .90f * Prominence(part) / Math.Max(max.X - min.X, max.Y - min.Y);

        foreach (var section in sections)
        {
            var skin = section.Skin is null ? null : PartSkins.Create(section.Skin.Replace("{v}", "0", StringComparison.Ordinal));
            Draw(section, skin, turn, middle, scale, wide, color, depth);
        }
        return Reduce(color, size);
    }

    /// <summary>Folded panels and legs all look like boxes.</summary>
    private static bool ShownOpen(PartDefinition p) => p.Kind is PartKind.LandingGear or PartKind.LandingLeg or PartKind.Antenna or PartKind.SolarPanel;
    /// <summary>Big parts fill their picture and small ones stay smaller, without losing them.</summary>
    private static float Prominence(PartDefinition p) => (p.Bottom > p.Top ? p.Bottom : p.Top) switch { PartSize.XS => .74f, PartSize.S => .82f, PartSize.M => .90f, PartSize.L => .96f, _ => 1 };

    private static void Draw(PartModelSection section, TextureData? skin, in Matrix4x4 turn, Vector3 middle, float scale, int wide, Vector4[] color, float[] depth)
    {
        var mesh = section.Mesh; var at = new Vector3[mesh.Positions.Length]; var normals = new Vector3[at.Length];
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
                    float u = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area, v = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area, w = 1 - u - v;
                    if (u < 0 || v < 0 || w < 0) continue;
                    float z = a.Z * u + b.Z * v + c.Z * w; int cell = y * wide + x; if (z <= depth[cell]) continue;
                    depth[cell] = z;
                    var uv = mesh.Uvs[ia] * u + mesh.Uvs[ib] * v + mesh.Uvs[ic] * w; var normal = Vector3.Normalize(normals[ia] * u + normals[ib] * v + normals[ic] * w);
                    color[cell] = new(Shade(section, skin, uv, normal), 1);
                }
        }
    }

    private static Vector3 Shade(PartModelSection section, TextureData? skin, Vector2 uv, Vector3 n)
    {
        var m = section.Material; var albedo = new Vector3(m.BaseColor.X, m.BaseColor.Y, m.BaseColor.Z);
        if (skin is not null) albedo *= Sample(skin, uv);
        float key = Math.Max(0, Vector3.Dot(n, Key)), fill = Math.Max(0, Vector3.Dot(n, Fill)), rim = Math.Max(0, Vector3.Dot(n, Rim)), sky = .5f + .5f * n.Y;
        var light = new Vector3(1.25f, 1.17f, 1.05f) * key + new Vector3(.22f, .28f, .38f) * fill + new Vector3(.30f, .34f, .40f) * rim + Vector3.Lerp(new(.12f, .115f, .11f), new(.34f, .37f, .42f), sky);
        // Half vector towards a viewer straight in front.
        float tight = 8 + 90 * (1 - m.Roughness) * (1 - m.Roughness), glint = MathF.Pow(Math.Max(0, Vector3.Dot(n, Vector3.Normalize(Key + Vector3.UnitZ))), tight) * (1 - m.Roughness);
        // Metal mostly shows its surroundings: a bright band above, a dark one at the horizon.
        var mirror = Vector3.Lerp(new(.10f, .11f, .13f), new(1.0f, 1.0f, .98f), Smooth(-.25f, .75f, n.Y * .55f + n.X * -.45f + n.Z * .2f));
        return albedo * Vector3.Lerp(light, light * .35f + mirror * 1.15f, m.Metallic) + new Vector3(glint * .8f) + m.Emissive * .25f;
    }
    private static float Smooth(float a, float b, float v) { float t = Math.Clamp((v - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }

    private static Vector3 Sample(TextureData t, Vector2 uv)
    {
        int x = Math.Min(t.Width - 1, (int)((uv.X - MathF.Floor(uv.X)) * t.Width)), y = Math.Min(t.Height - 1, (int)((uv.Y - MathF.Floor(uv.Y)) * t.Height)), i = (y * t.Width + x) * 4;
        static float Linear(byte b) => MathF.Pow(b / 255f, 2.2f);
        return new(Linear(t.Pixels[i]), Linear(t.Pixels[i + 1]), Linear(t.Pixels[i + 2]));
    }

    private static byte[] Reduce(Vector4[] color, int size)
    {
        var result = new byte[size * size * 4]; int wide = size * Samples;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                var sum = Vector4.Zero; for (int j = 0; j < Samples; j++) for (int i = 0; i < Samples; i++) sum += Encode(color[(y * Samples + j) * wide + x * Samples + i]);
                int at = (y * size + x) * 4; if (sum.W <= 0) continue;
                for (int c = 0; c < 3; c++) result[at + c] = (byte)(Math.Clamp(sum[c] / sum.W, 0, 1) * 255 + .5f);
                result[at + 3] = (byte)(sum.W / (Samples * Samples) * 255 + .5f);
            }
        return result;
    }
    private static Vector4 Encode(Vector4 c)
    {
        static float Curve(float v) { v *= .74f; v = v * (2.51f * v + .03f) / (v * (2.43f * v + .59f) + .14f); return MathF.Pow(Math.Clamp(v, 0, 1), 1 / 2.2f); }
        return c.W == 0 ? default : new(Curve(c.X), Curve(c.Y), Curve(c.Z), 1);
    }
}
