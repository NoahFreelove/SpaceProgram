using System;
using System.IO;
using System.Numerics;
using Demo.Common;
using Engine.Rendering;

namespace Demo.Phase2;

/// <summary>
/// Generates the demo's per-planet equirect textures at first run (the repo
/// carries no binary assets — the ratified round-4 stance; PNGs land beside
/// system.json where its "texture" paths point, and replacing a file with
/// your own art re-skins that planet). All art is deterministic 3D value
/// noise sampled ON THE SPHERE — never in UV space — so there is no seam
/// at the dateline and the poles stay clean by construction (§36).
/// </summary>
internal static class SampleTextures
{
    private const int Width = 512, Height = 256;

    /// <summary>Writes every missing texture file; existing files are left
    /// alone (user replacements survive).</summary>
    public static void EnsureGenerated(string directory)
    {
        Directory.CreateDirectory(directory);
        Write(directory, "helios.png", HeliosPixel);
        Write(directory, "hermia.png", HermiaPixel);
        Write(directory, "terra.png", TerraPixel);
        Write(directory, "luna.png", LunaPixel);
        Write(directory, "ares.png", AresPixel);
        Write(directory, "zeus.png", ZeusPixel);
    }

    private static void Write(string directory, string file, Func<Vector3, double, Vector3> shade)
    {
        string path = Path.Combine(directory, file);
        if (File.Exists(path))
            return;
        var pixels = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        {
            // v = 0 = image top = +Y north pole (§36).
            double colat = (y + 0.5) * Math.PI / Height;
            double sinColat = Math.Sin(colat);
            double dirY = Math.Cos(colat);
            for (int x = 0; x < Width; x++)
            {
                // u east-positive, +X meridian at u = 0: east runs +X → −Z.
                double lon = (x + 0.5) * (2.0 * Math.PI) / Width;
                var dir = new Vector3(
                    (float)(sinColat * Math.Cos(lon)),
                    (float)dirY,
                    (float)(-sinColat * Math.Sin(lon)));
                Vector3 rgb = shade(dir, dirY);
                int o = (y * Width + x) * 4;
                pixels[o + 0] = ToByte(rgb.X);
                pixels[o + 1] = ToByte(rgb.Y);
                pixels[o + 2] = ToByte(rgb.Z);
                pixels[o + 3] = 255;
            }
        }
        File.WriteAllBytes(path, PngWriter.Encode(new TextureData(Width, Height, pixels)));
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);

    // ---- per-body art ----------------------------------------------------

    private static Vector3 HeliosPixel(Vector3 d, double lat)
    {
        // Subtle granulation on the unlit sun (texel multiplies the warm tint).
        float g = Fbm(d * 9f, seed: 11, octaves: 3);
        return new Vector3(1f) * (0.92f + 0.08f * g);
    }

    private static Vector3 HermiaPixel(Vector3 d, double lat)
    {
        float rough = Fbm(d * 7f, seed: 23, octaves: 5);
        float maria = Fbm(d * 2.2f, seed: 24, octaves: 3);
        float shade = 0.65f + 0.35f * rough - (maria > 0.62f ? 0.18f : 0f);
        return new Vector3(0.62f * shade, 0.58f * shade, 0.53f * shade);
    }

    private static Vector3 TerraPixel(Vector3 d, double lat)
    {
        if (Math.Abs(lat) > 0.93)                       // ice caps (hide the pinch)
            return new Vector3(0.92f, 0.94f, 0.96f);
        float continent = Fbm(d * 2.6f, seed: 42, octaves: 5);
        if (continent > 0.545f)
        {
            float relief = Fbm(d * 8f, seed: 43, octaves: 4);
            var lowland = new Vector3(0.20f, 0.42f, 0.16f);
            var highland = new Vector3(0.52f, 0.44f, 0.28f);
            return Vector3.Lerp(lowland, highland, relief);
        }
        float depth = Math.Clamp((0.545f - continent) * 6f, 0f, 1f);
        return Vector3.Lerp(
            new Vector3(0.22f, 0.44f, 0.62f),           // shelf
            new Vector3(0.10f, 0.22f, 0.45f), depth);   // deep ocean
    }

    private static Vector3 LunaPixel(Vector3 d, double lat)
    {
        float rough = Fbm(d * 6f, seed: 77, octaves: 5);
        float maria = Fbm(d * 1.8f, seed: 78, octaves: 3);
        float shade = 0.62f + 0.38f * rough - (maria > 0.60f ? 0.22f : 0f);
        return new Vector3(0.68f * shade, 0.67f * shade, 0.64f * shade);
    }

    private static Vector3 AresPixel(Vector3 d, double lat)
    {
        if (Math.Abs(lat) > 0.90)
            return new Vector3(0.90f, 0.88f, 0.84f);    // CO2 caps
        float rough = Fbm(d * 5f, seed: 55, octaves: 5);
        float dark = Fbm(d * 2.0f, seed: 56, octaves: 3);
        var rust = new Vector3(0.72f, 0.42f, 0.24f);
        var basalt = new Vector3(0.45f, 0.28f, 0.18f);
        return Vector3.Lerp(rust, basalt, dark > 0.58f ? 0.8f : 0.25f * rough);
    }

    private static Vector3 ZeusPixel(Vector3 d, double lat)
    {
        // Latitudinal bands, wobbled by noise so edges look fluid.
        float wobble = 0.10f * Fbm(d * 3.5f, seed: 91, octaves: 4);
        double band = Math.Sin((lat + wobble) * 14.0);
        float t = (float)(0.5 + 0.5 * band);
        float streak = 0.06f * Fbm(d * 8f, seed: 92, octaves: 3);
        var cream = new Vector3(0.86f, 0.80f, 0.66f);
        var tan = new Vector3(0.66f, 0.52f, 0.38f);
        Vector3 rgb = Vector3.Lerp(tan, cream, t) + new Vector3(streak);
        return rgb;
    }

    // ---- deterministic 3D value noise -----------------------------------

    /// <summary>Fractal value noise in [0,1], deterministic (Invariant-6
    /// style hashing; System.Random is banned for reproducibility). The
    /// contrast stretch counteracts fbm's regression to 0.5 (octave
    /// averaging + trilinear interpolation) so land/maria thresholds have
    /// real dynamic range to bite into — measured, not guessed: raw fbm
    /// σ ≈ 0.1 left the first-draft continents nonexistent.</summary>
    private static float Fbm(Vector3 p, int seed, int octaves)
    {
        float sum = 0f, amp = 0.5f, total = 0f;
        for (int o = 0; o < octaves; o++)
        {
            sum += amp * ValueNoise(p, seed + o * 131);
            total += amp;
            p *= 2.03f;
            amp *= 0.5f;
        }
        return Math.Clamp(0.5f + (sum / total - 0.5f) * 3f, 0f, 1f);
    }

    private static float ValueNoise(Vector3 p, int seed)
    {
        int x0 = (int)MathF.Floor(p.X), y0 = (int)MathF.Floor(p.Y), z0 = (int)MathF.Floor(p.Z);
        float fx = Smooth(p.X - x0), fy = Smooth(p.Y - y0), fz = Smooth(p.Z - z0);
        float c000 = Lattice(x0, y0, z0, seed), c100 = Lattice(x0 + 1, y0, z0, seed);
        float c010 = Lattice(x0, y0 + 1, z0, seed), c110 = Lattice(x0 + 1, y0 + 1, z0, seed);
        float c001 = Lattice(x0, y0, z0 + 1, seed), c101 = Lattice(x0 + 1, y0, z0 + 1, seed);
        float c011 = Lattice(x0, y0 + 1, z0 + 1, seed), c111 = Lattice(x0 + 1, y0 + 1, z0 + 1, seed);
        float x00 = float.Lerp(c000, c100, fx), x10 = float.Lerp(c010, c110, fx);
        float x01 = float.Lerp(c001, c101, fx), x11 = float.Lerp(c011, c111, fx);
        return float.Lerp(float.Lerp(x00, x10, fy), float.Lerp(x01, x11, fy), fz);
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    private static float Lattice(int x, int y, int z, int seed)
    {
        // SplitMix64 finalizer over coordinates spread across distinct bit
        // ranges — one xorshift round over 32 low bits (the first draft)
        // left neighbors correlated and the art washed out.
        ulong h = (uint)(x * 374761393)
                ^ ((ulong)(uint)(y * 668265263) << 16)
                ^ ((ulong)(uint)(z * 1440662683) << 32)
                ^ ((ulong)(uint)seed << 24);
        h ^= h >> 30; h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 27; h *= 0x94D049BB133111EBUL;
        h ^= h >> 31;
        return (h >> 40) * (1f / 16777216f);
    }
}
