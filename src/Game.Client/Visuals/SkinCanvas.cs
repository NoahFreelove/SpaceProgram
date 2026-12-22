using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Rendering;

namespace Game.Client.Visuals;

/// <summary>Paints an albedo texture in metres: origin bottom-left, X wraps, Y up. All shapes are anti-aliased.</summary>
internal sealed class SkinCanvas
{
    private readonly float[] _rgb;
    private readonly int _w, _h;
    private readonly double _sx, _sy;
    internal double Width { get; }
    internal double Height { get; }

    internal SkinCanvas(double width, double height, int pixelsWide, int pixelsHigh, Vector3 fill)
    {
        Width = width; Height = height; _w = pixelsWide; _h = pixelsHigh; _sx = _w / width; _sy = _h / height;
        _rgb = new float[_w * _h * 3];
        for (int i = 0; i < _w * _h; i++) { _rgb[i * 3] = fill.X; _rgb[i * 3 + 1] = fill.Y; _rgb[i * 3 + 2] = fill.Z; }
    }

    /// <summary>Encodes the linear canvas for the renderer, which decodes albedo maps with a 2.2 power.</summary>
    internal TextureData Build()
    {
        var pixels = new byte[_w * _h * 4];
        for (int i = 0; i < _w * _h; i++)
        {
            for (int c = 0; c < 3; c++) pixels[i * 4 + c] = (byte)(MathF.Pow(Math.Clamp(_rgb[i * 3 + c], 0, 1), 1 / 2.2f) * 255 + .5f);
            pixels[i * 4 + 3] = 255;
        }
        return new(_w, _h, pixels);
    }

    private void Blend(int x, int y, Vector3 color, float a)
    {
        if (a <= 0 || y < 0 || y >= _h) return;
        x = ((x % _w) + _w) % _w; int i = ((_h - 1 - y) * _w + x) * 3; a = Math.Min(a, 1);
        _rgb[i] += (color.X - _rgb[i]) * a; _rgb[i + 1] += (color.Y - _rgb[i + 1]) * a; _rgb[i + 2] += (color.Z - _rgb[i + 2]) * a;
    }

    internal void Rect(double x0, double y0, double x1, double y1, Vector3 color, double alpha = 1)
    {
        double px0 = x0 * _sx, px1 = x1 * _sx, py0 = y0 * _sy, py1 = y1 * _sy;
        for (int y = Math.Max(0, (int)Math.Floor(py0)); y < Math.Min(_h, Math.Ceiling(py1)); y++)
        {
            double cy = Math.Min(y + 1, py1) - Math.Max(y, py0);
            for (int x = (int)Math.Floor(px0); x < Math.Ceiling(px1); x++)
                Blend(x, y, color, (float)(alpha * cy * (Math.Min(x + 1, px1) - Math.Max(x, px0))));
        }
    }

    private void Field(double x0, double y0, double x1, double y1, Vector3 color, double alpha, Func<double, double, double> coverage)
    {
        for (int y = Math.Max(0, (int)(y0 * _sy) - 1); y <= Math.Min(_h - 1, (int)(y1 * _sy) + 1); y++)
            for (int x = (int)Math.Floor(x0 * _sx) - 1; x <= (int)(x1 * _sx) + 1; x++)
            { double a = coverage((x + .5) / _sx, (y + .5) / _sy); if (a > 0) Blend(x, y, color, (float)(alpha * Math.Min(1, a))); }
    }

    internal void Line(double x0, double y0, double x1, double y1, double width, Vector3 color, double alpha = 1)
    {
        double dx = x1 - x0, dy = y1 - y0, l2 = dx * dx + dy * dy, half = width / 2, pixel = 1 / Math.Min(_sx, _sy);
        Field(Math.Min(x0, x1) - half, Math.Min(y0, y1) - half, Math.Max(x0, x1) + half, Math.Max(y0, y1) + half, color, alpha, (x, y) =>
        {
            double t = l2 > 0 ? Math.Clamp(((x - x0) * dx + (y - y0) * dy) / l2, 0, 1) : 0;
            double ex = x - x0 - dx * t, ey = y - y0 - dy * t;
            return (half - Math.Sqrt(ex * ex + ey * ey)) / pixel + .5;
        });
    }

    internal void Disc(double cx, double cy, double radius, Vector3 color, double alpha = 1, double inner = 0)
    {
        double pixel = 1 / Math.Min(_sx, _sy);
        Field(cx - radius, cy - radius, cx + radius, cy + radius, color, alpha, (x, y) =>
        { double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)); return Math.Min((radius - r) / pixel + .5, inner > 0 ? (r - inner) / pixel + .5 : 1); });
    }

    /// <summary>Soft-edged stain or shadow.</summary>
    internal void Glow(double cx, double cy, double rx, double ry, Vector3 color, double alpha) =>
        Field(cx - rx, cy - ry, cx + rx, cy + ry, color, alpha, (x, y) => { double u = (x - cx) / rx, v = (y - cy) / ry, d = 1 - u * u - v * v; return d > 0 ? d * d : 0; });

    /// <summary>Recessed joint: a dark groove with a lit lower lip, which reads as relief even under flat light.</summary>
    internal void Seam(double x0, double y0, double x1, double y1, double width, double strength = 1)
    {
        bool horizontal = Math.Abs(y1 - y0) < Math.Abs(x1 - x0);
        if (horizontal)
        {
            Rect(Math.Min(x0, x1), y0 - width * 1.6, Math.Max(x0, x1), y0 - width * .5, Vector3.One, .22 * strength);
            Rect(Math.Min(x0, x1), y0 - width / 2, Math.Max(x0, x1), y0 + width / 2, new(.07f), .62 * strength);
        }
        else
        {
            Rect(x0 + width / 2, Math.Min(y0, y1), x0 + width * 1.5, Math.Max(y0, y1), Vector3.One, .16 * strength);
            Rect(x0 - width / 2, Math.Min(y0, y1), x0 + width / 2, Math.Max(y0, y1), new(.07f), .58 * strength);
        }
    }

    internal void Rivets(double x0, double y0, double x1, double y1, double spacing, double size, double alpha = .4)
    {
        double length = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)); int n = Math.Max(1, (int)(length / spacing));
        for (int i = 0; i < n; i++)
        {
            double t = (i + .5) / n, x = x0 + (x1 - x0) * t, y = y0 + (y1 - y0) * t;
            Disc(x, y - size * .35, size * .9, new(.05f), alpha * .55); Disc(x, y, size * .7, new(.95f), alpha * .55);
        }
    }

    internal void Hazard(double x0, double y0, double x1, double y1, double pitch, Vector3 a, Vector3 b) =>
        Field(x0, y0, x1, y1, a, 1, (x, y) =>
        {
            if (x < x0 || x > x1 || y < y0 || y > y1) return 0;
            double s = (x + y) / pitch; s -= Math.Floor(s);
            // The second colour is painted by the caller's background, so only half the stripes are filled.
            Blend((int)Math.Floor(x * _sx), (int)(y * _sy), b, 1);
            return Math.Clamp((.25 - Math.Abs(s - .5)) * pitch * _sx * .7 + .5, 0, 1);
        });

    /// <summary>Broad tonal drift plus vertical run-off streaks; <paramref name="amount"/> about 0.1 for a clean vehicle.</summary>
    internal void Weather(double amount, int seed, double streaks = .5)
    {
        for (int y = 0; y < _h; y++)
            for (int x = 0; x < _w; x++)
            {
                double u = (double)x / _w, v = (y + .5) / _sy;
                double broad = Noise(u * 6, v / Width * 6, 6, seed) * .6 + Noise(u * 24, v / Width * 24, 24, seed + 1) * .4;
                double run = Noise(u * 96, v / Width * 3, 96, seed + 2);
                float k = (float)(1 - amount * (broad * .9 + streaks * Math.Max(0, run - .45) * 1.6));
                int i = ((_h - 1 - y) * _w + x) * 3; _rgb[i] *= k; _rgb[i + 1] *= k * .998f; _rgb[i + 2] *= k * .99f;
            }
    }

    internal static double Noise(double x, double y, int periodX, int seed)
    {
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y); double fx = x - ix, fy = y - iy; fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        double H(int i, int j)
        { i = ((i % periodX) + periodX) % periodX; uint h = (uint)(i * 374761393 + j * 668265263 + seed * 1274126177); h = (h ^ h >> 13) * 1274126177; return ((h ^ h >> 16) & 0xffff) / 65535.0; }
        double a = H(ix, iy) + (H(ix + 1, iy) - H(ix, iy)) * fx, b = H(ix, iy + 1) + (H(ix + 1, iy + 1) - H(ix, iy + 1)) * fx;
        return a + (b - a) * fy;
    }

    // ---- lettering -------------------------------------------------------

    // Strokes on a 4 x 6 grid, "xy" per point; original single-line stencil face.
    private static readonly Dictionary<char, string> Glyphs = new()
    {
        ['A'] = "0004264440,0242", ['B'] = "0006364534330333,3342413000", ['C'] = "461605011040", ['D'] = "00062644422000", ['E'] = "46060040,0333", ['F'] = "460600,0333",
        ['G'] = "46160501104043,4323", ['H'] = "0006,4046,0343", ['I'] = "2026", ['J'] = "4641301001", ['K'] = "0006,4603,1340", ['L'] = "060040", ['M'] = "0006234640", ['N'] = "00064046",
        ['O'] = "1030414536160501 10", ['P'] = "0006364543320202", ['Q'] = "1030414536160501 10,2240", ['R'] = "0006364543330303,2340", ['S'] = "46160504334241300 0", ['T'] = "0646,2620", ['U'] = "0601103041 46",
        ['V'] = "062046", ['W'] = "0610243046", ['X'] = "0046,0640", ['Y'] = "062346,2320", ['Z'] = "06460040", ['0'] = "1030414536160501 10,1135", ['1'] = "152620,1030", ['2'] = "05163645440040", ['3'] = "06462343413010 01",
        ['4'] = "3036023242", ['5'] = "46060333424130 00", ['6'] = "36160501103041423303", ['7'] = "064610", ['8'] = "1333444536160504131201103041423 3", ['9'] = "10304145361605041343", ['-'] = "1333", ['.'] = "2021", ['/'] = "0046", [' '] = "",
    };

    internal static double TextWidth(string text, double height) => text.Length * height * .88 - height * .2;

    /// <summary>Left-aligned by default; pass <paramref name="centre"/> to centre on x. Reads left to right from outside the hull.</summary>
    internal void Text(string text, double x, double y, double height, Vector3 color, double weight = .15, double alpha = 1, bool centre = true, bool vertical = false)
    {
        double unit = height / 6, advance = height * .88;
        if (centre) { if (vertical) y += (text.Length - 1) * height * 1.3 / 2 - height / 2; else x -= TextWidth(text, height) / 2; }
        for (int i = 0; i < text.Length; i++)
        {
            if (Glyphs.TryGetValue(text[i], out var glyph))
                foreach (string stroke in glyph.Replace(" ", "", StringComparison.Ordinal).Split(','))
                    for (int k = 0; k + 3 < stroke.Length; k += 2)
                        Line(x + (stroke[k] - '0') * unit, y + (stroke[k + 1] - '0') * unit, x + (stroke[k + 2] - '0') * unit, y + (stroke[k + 3] - '0') * unit, height * weight, color, alpha);
            if (vertical) y -= height * 1.3; else x += advance;
        }
    }

    /// <summary>The Meridian Space Program emblem: a globe limb crossed by a rising meridian arc.</summary>
    internal void Emblem(double cx, double cy, double radius, Vector3 field, Vector3 line, Vector3 accent)
    {
        Disc(cx, cy, radius, line); Disc(cx, cy, radius * .92, field);
        for (int i = -1; i <= 1; i++)
        {
            // Meridians of a tilted globe, drawn as half ellipses.
            double k = i * .45; (double X, double Y)? last = null;
            for (int s = 0; s <= 24; s++)
            {
                double a = -Math.PI / 2 + Math.PI * s / 24, x = cx + k * Math.Cos(a) * radius * .8, y = cy + Math.Sin(a) * radius * .8;
                if (last is { } l) Line(l.X, l.Y, x, y, radius * .05, line, .8); last = (x, y);
            }
        }
        Line(cx - radius * .8, cy, cx + radius * .8, cy, radius * .05, line, .8);
        (double X, double Y)? previous = null;
        for (int s = 0; s <= 30; s++)
        {
            double t = s / 30.0, x = cx - radius * .78 + t * radius * 1.62, y = cy - radius * .55 + Math.Pow(t, 1.9) * radius * 1.35;
            if (previous is { } l) Line(l.X, l.Y, x, y, radius * .17 * (1 - t * .75), accent); previous = (x, y);
        }
        Disc(cx + radius * .84, cy + radius * .80, radius * .10, accent);
    }
}
