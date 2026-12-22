using System;
using System.Globalization;
using System.Numerics;

namespace Game.Client.Ui;

/// <summary>A pen for small illustrations: a square sheet of 100 by 100 units placed anywhere on a canvas, flat colours only.</summary>
/// <param name="tone">Applied to every colour, for example to make a photograph old.</param>
internal readonly struct Ink(Canvas canvas, Vector2 min, float size, float opacity = 1, Func<Vector4, Vector4>? tone = null)
{
    private readonly float _unit = size / 100;
    private Vector2 At(float x, float y) => min + new Vector2(x, y) * _unit;
    private uint Paint(Vector4 c) => Theme.Color(tone is null ? c : tone(c), opacity);

    /// <summary>Colour from <c>#RRGGBB</c>, as content files write it.</summary>
    internal static Vector4 Hex(string text, float alpha = 1) =>
        text.Length == 7 && int.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int c)
        ? new((c >> 16 & 255) / 255f, (c >> 8 & 255) / 255f, (c & 255) / 255f, alpha) : new(.78f, .82f, .85f, alpha);
    internal static Vector4 Dark(Vector4 c, float by) => new(c.X * (1 - by), c.Y * (1 - by), c.Z * (1 - by), c.W);
    internal static Vector4 Light(Vector4 c, float by) => Vector4.Lerp(c, new(1, 1, 1, c.W), by);

    internal void Box(Vector4 color, float x0, float y0, float x1, float y1, float rounding = 0) =>
        canvas.Fill(At(x0, y0), At(x1, y1), Paint(color), rounding * _unit);
    internal void Dot(Vector4 color, float x, float y, float r) => canvas.Disc(At(x, y), r * _unit, Paint(color));
    internal void Hoop(Vector4 color, float x, float y, float r, float width) => canvas.Ring(At(x, y), r * _unit, Paint(color), width * _unit);
    internal void Bow(Vector4 color, float x, float y, float r, float fromDegrees, float toDegrees, float width) =>
        canvas.Arc(At(x, y), r * _unit, fromDegrees * MathF.PI / 180, toDegrees * MathF.PI / 180, Paint(color), width * _unit);

    internal void Oval(Vector4 color, float x, float y, float rx, float ry, float degrees = 0)
    {
        Span<Vector2> p = stackalloc Vector2[36]; var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180);
        for (int i = 0; i < p.Length; i++)
        {
            var (s, c) = MathF.SinCos(i * 2 * MathF.PI / p.Length); p[i] = At(x + c * rx * cos - s * ry * sin, y + c * rx * sin + s * ry * cos);
        }
        canvas.FillConvex(p, Paint(color));
    }

    /// <summary>Straight-edged outline.</summary>
    internal void Cut(Vector4 color, ReadOnlySpan<float> xy)
    {
        Span<Vector2> p = stackalloc Vector2[xy.Length / 2];
        for (int i = 0; i < p.Length; i++) p[i] = At(xy[i * 2], xy[i * 2 + 1]);
        canvas.FillShape(p, Paint(color));
    }

    /// <summary>Smooth closed outline through the given points.</summary>
    internal void Shape(Vector4 color, ReadOnlySpan<float> xy)
    {
        const int steps = 6; int n = xy.Length / 2; Span<Vector2> p = stackalloc Vector2[n * steps];
        for (int i = 0; i < n; i++)
        {
            Vector2 a = Point(xy, i + n - 1), b = Point(xy, i), c = Point(xy, i + 1), d = Point(xy, i + 2);
            for (int k = 0; k < steps; k++) { var q = Vector2Curve(a, b, c, d, k / (float)steps); p[i * steps + k] = At(q.X, q.Y); }
        }
        canvas.FillShape(p, Paint(color));
    }
    private static Vector2 Point(ReadOnlySpan<float> xy, int i) { i %= xy.Length / 2; return new(xy[i * 2], xy[i * 2 + 1]); }
    private static Vector2 Vector2Curve(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t) =>
        .5f * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * (t * t) + (3 * b - a - 3 * c + d) * (t * t * t));

    /// <summary>A stroke from one point to another, pulled towards a third.</summary>
    internal void Curve(Vector4 color, float width, float x0, float y0, float cx, float cy, float x1, float y1)
    {
        Span<Vector2> p = stackalloc Vector2[17];
        for (int i = 0; i < p.Length; i++)
        {
            float t = i / 16f, u = 1 - t; p[i] = At(u * u * x0 + 2 * u * t * cx + t * t * x1, u * u * y0 + 2 * u * t * cy + t * t * y1);
        }
        uint c = Paint(color); canvas.Path(p, c, width * _unit); canvas.Disc(p[0], width * _unit / 2, c); canvas.Disc(p[^1], width * _unit / 2, c);
    }
    internal void Stroke(Vector4 color, float width, float x0, float y0, float x1, float y1) =>
        Curve(color, width, x0, y0, (x0 + x1) / 2, (y0 + y1) / 2, x1, y1);
}
