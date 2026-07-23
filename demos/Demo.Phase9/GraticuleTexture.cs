using System;
using System.IO;
using Demo.Common;
using Engine.Rendering;

namespace Demo.Phase9;

/// <summary>
/// Generates the architecture-test planet texture at first run: an
/// equirectangular graticule (10° grid, 30° emphasized) with three colored
/// reference lines that make the §36 convention VISUALLY checkable on the
/// spinning LOD sphere — equator cyan, prime meridian (+X, u = 0) red, and
/// the 90°-EAST meridian (−Z, u = 0.25) green. If green sits west of red
/// while the body spins prograde, the u convention is wrong. Deterministic,
/// written beside the executable (no binary assets in the repo).
/// </summary>
internal static class GraticuleTexture
{
    private const int Width = 2048, Height = 1024;

    public static string EnsureGenerated()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "graticule.png");
        if (File.Exists(path))
            return path;

        var pixels = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        {
            double latDeg = 90.0 - (y + 0.5) * 180.0 / Height;   // v=0 = north
            for (int x = 0; x < Width; x++)
            {
                double lonDeg = (x + 0.5) * 360.0 / Width;        // east from +X
                (byte r, byte g, byte b) = Shade(latDeg, lonDeg);
                int o = (y * Width + x) * 4;
                pixels[o + 0] = r;
                pixels[o + 1] = g;
                pixels[o + 2] = b;
                pixels[o + 3] = 255;
            }
        }
        File.WriteAllBytes(path, PngWriter.Encode(new TextureData(Width, Height, pixels)));
        return path;
    }

    private static (byte, byte, byte) Shade(double latDeg, double lonDeg)
    {
        // Line half-widths in degrees (≈1–2 texels at this resolution).
        const double thin = 0.20, bold = 0.35;

        static double DistToMultiple(double v, double step)
        {
            double m = Math.Abs(v) % step;
            return Math.Min(m, step - m);
        }

        double lonWrapped = lonDeg % 360.0;
        if (Math.Abs(latDeg) < bold * 1.6)
            return (40, 210, 220);                                 // equator: cyan
        if (lonWrapped < bold * 1.6 || lonWrapped > 360.0 - bold * 1.6)
            return (225, 60, 50);                                  // u=0 (+X): red
        if (Math.Abs(lonWrapped - 90.0) < bold * 1.6)
            return (60, 200, 70);                                  // 90°E (−Z): green

        bool bold30 = DistToMultiple(latDeg, 30.0) < bold
                   || DistToMultiple(lonWrapped, 30.0) < bold;
        bool thin10 = DistToMultiple(latDeg, 10.0) < thin
                   || DistToMultiple(lonWrapped, 10.0) < thin;
        if (bold30)
            return (200, 200, 205);
        if (thin10)
            return (110, 115, 125);

        // Faint checker tint per 10° cell so cells stay countable between
        // lines even at grazing angles.
        int cell = (int)Math.Floor((latDeg + 90.0) / 10.0)
                 + (int)Math.Floor(lonWrapped / 10.0);
        return (cell & 1) == 0 ? ((byte)58, (byte)66, (byte)86)
                               : ((byte)48, (byte)55, (byte)72);
    }
}
