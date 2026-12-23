using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;

namespace Game.Client.Ui;

/// <summary>Vector drawing on an ImGui draw list, in design units. All HUD, map and widget
/// artwork goes through here so line weight, text placement and antialiasing agree.</summary>
/// <remarks>Text anchors: X 0/.5/1 is left/centre/right; Y 0 is the top of a capital letter,
/// .5 its optical middle and 1 the baseline, which keeps labels level with shapes.</remarks>
internal readonly unsafe struct Canvas
{
    private static float _scale = 1;
    private readonly ImDrawListPtr _list;
    private Canvas(ImDrawListPtr list) { _list = list; list._FringeScale = Pixel; }

    /// <summary>One framebuffer pixel in design units.</summary>
    internal static float Pixel => 1 / _scale;
    /// <summary>Behind every window: world markers and orbit lines.</summary>
    internal static Canvas Background => new(ImGui.GetBackgroundDrawList());
    /// <summary>Above every window: tooltips and toasts.</summary>
    internal static Canvas Foreground => new(ImGui.GetForegroundDrawList());
    /// <summary>The current ImGui window.</summary>
    internal static Canvas Window => new(ImGui.GetWindowDrawList());
    internal static void FrameStarted(float scale)
    {
        _scale = scale; var style = ImGui.GetStyle(); style.CircleTessellationMaxError = .2f / scale; style.CurveTessellationTol = .6f / scale;
        Theme.Strength = Kit.Faded = 1; GiveWay.FrameStarted();
    }

    internal static Vector2 Snap(Vector2 p) => new(MathF.Round(p.X * _scale) / _scale, MathF.Round(p.Y * _scale) / _scale);

    // ---- shapes ---------------------------------------------------------

    internal void Fill(Vector2 min, Vector2 max, uint color, float rounding = 0) => _list.AddRectFilled(Snap(min), Snap(max), color, rounding);
    internal void Fill(Vector2 min, Vector2 max, uint color, float rounding, ImDrawFlags corners) => _list.AddRectFilled(Snap(min), Snap(max), color, rounding, corners);
    internal void Outline(Vector2 min, Vector2 max, uint color, float rounding = 0, float thickness = 1) => _list.AddRect(Snap(min), Snap(max), color, rounding, ImDrawFlags.None, Weight(thickness));
    /// <summary>Vertical blend; keeps rounded corners.</summary>
    internal void Gradient(Vector2 min, Vector2 max, Vector4 top, Vector4 bottom, float rounding = 0)
    {
        int first = _list.VtxBuffer.Size; _list.AddRectFilled(Snap(min), Snap(max), 0xFFFFFFFF, rounding);
        var vertices = (ImDrawVert*)_list.VtxBuffer.Data; float height = Math.Max(1e-3f, max.Y - min.Y);
        for (int i = first; i < _list.VtxBuffer.Size; i++)
        {
            float coverage = (vertices[i].col >> 24) / 255f; var c = Vector4.Lerp(top, bottom, Math.Clamp((vertices[i].pos.Y - min.Y) / height, 0, 1));
            vertices[i].col = Theme.Color(c with { W = c.W * coverage });
        }
    }
    /// <summary>Blend from left to right; neighbours that share an edge show no seam.</summary>
    internal void Across(Vector2 min, Vector2 max, Vector4 left, Vector4 right)
    { uint a = Theme.Color(left), b = Theme.Color(right); _list.AddRectFilledMultiColor(min, max, a, b, b, a); }
    internal void Line(Vector2 a, Vector2 b, uint color, float thickness = 1) => _list.AddLine(a, b, color, Weight(thickness));
    /// <summary>Pixel-exact horizontal rule.</summary>
    internal void Rule(Vector2 from, float length, uint color) { var p = Snap(from); _list.AddRectFilled(p, p + new Vector2(length, Math.Max(1, MathF.Round(_scale * .75f)) * Pixel), color); }
    internal void Disc(Vector2 center, float radius, uint color) => _list.AddCircleFilled(center, radius, color);
    internal void Ring(Vector2 center, float radius, uint color, float thickness = 1) => _list.AddCircle(center, radius, color, 0, Weight(thickness));
    /// <summary>Angles in radians, clockwise from the right as seen on screen.</summary>
    internal void Arc(Vector2 center, float radius, float from, float to, uint color, float thickness = 1)
    {
        if (Math.Abs(to - from) < 1e-4f) return;
        _list.PathArcTo(center, radius, from, to, Math.Max(4, (int)(Math.Abs(to - from) * MathF.Sqrt(radius * _scale) * 2.2f))); _list.PathStroke(color, ImDrawFlags.None, Weight(thickness));
    }
    internal void Triangle(Vector2 a, Vector2 b, Vector2 c, uint color) => _list.AddTriangleFilled(a, b, c, color);
    internal void TriangleOutline(Vector2 a, Vector2 b, Vector2 c, uint color, float thickness = 1) => _list.AddTriangle(a, b, c, color, Weight(thickness));
    internal void Diamond(Vector2 center, float radius, uint color) => _list.AddQuadFilled(center - new Vector2(0, radius), center + new Vector2(radius, 0), center + new Vector2(0, radius), center - new Vector2(radius, 0), color);
    internal void DiamondOutline(Vector2 center, float radius, uint color, float thickness = 1) => _list.AddQuad(center - new Vector2(0, radius), center + new Vector2(radius, 0), center + new Vector2(0, radius), center - new Vector2(radius, 0), color, Weight(thickness));
    internal void Path(ReadOnlySpan<Vector2> points, uint color, float thickness = 1, bool closed = false)
    { foreach (var p in points) _list.PathLineTo(p); _list.PathStroke(color, closed ? ImDrawFlags.Closed : ImDrawFlags.None, Weight(thickness)); }
    internal void FillConvex(ReadOnlySpan<Vector2> points, uint color) { foreach (var p in points) _list.PathLineTo(p); _list.PathFillConvex(color); }
    /// <summary>Any simple outline, concave ones included. The rim is stroked so that it is as smooth as every other shape.</summary>
    internal void FillShape(ReadOnlySpan<Vector2> points, uint color)
    {
        int n = points.Length; if (n < 3 || n > 512) return;
        float area = 0; for (int i = 0; i < n; i++) { var p = points[i]; var q = points[(i + 1) % n]; area += p.X * q.Y - q.X * p.Y; }
        Span<ushort> ring = stackalloc ushort[n]; for (int i = 0; i < n; i++) ring[i] = (ushort)(area > 0 ? i : n - 1 - i);
        Span<ushort> triangles = stackalloc ushort[(n - 2) * 3]; int count = 0, left = n, at = 0, stuck = 0;
        while (left > 2 && stuck <= left)
        {
            int before = (at + left - 1) % left, after = (at + 1) % left; Vector2 a = points[ring[before]], b = points[ring[at]], c = points[ring[after]]; bool ear = Cross(b - a, c - b) > 0;
            for (int i = 0; ear && i < left; i++) if (i != before && i != at && i != after) { var p = points[ring[i]]; ear = !(Cross(b - a, p - a) >= 0 && Cross(c - b, p - b) >= 0 && Cross(a - c, p - c) >= 0); }
            if (!ear) { at = after; stuck++; continue; }
            triangles[count++] = ring[before]; triangles[count++] = ring[at]; triangles[count++] = ring[after];
            ring[(at + 1)..left].CopyTo(ring[at..]); left--; if (at >= left) at = 0; stuck = 0;
        }
        if (count == 0) return;
        _list.PrimReserve(count, n); var list = _list.NativePtr; var v = list->_VtxWritePtr; var index = list->_IdxWritePtr; uint next = list->_VtxCurrentIdx; var white = ImGui.GetFontTexUvWhitePixel();
        for (int i = 0; i < n; i++) v[i] = new() { pos = points[i], uv = white, col = color };
        for (int i = 0; i < count; i++) index[i] = (ushort)(next + triangles[i]);
        list->_VtxWritePtr = v + n; list->_IdxWritePtr = index + count; list->_VtxCurrentIdx = next + (uint)n;
        Path(points, color, Pixel, true);
    }
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    internal void Clip(Vector2 min, Vector2 max) => _list.PushClipRect(min, max, true);
    internal void EndClip() => _list.PopClipRect();
    /// <summary>A rectangle painted by a shader registered with <see cref="UiHost.Register"/>; UV runs 0..1.</summary>
    internal void Material(nint material, Vector2 min, Vector2 max) => _list.AddImage(material, min, max, Vector2.Zero, Vector2.One, Theme.Color(Vector4.One));
    /// <summary>Draws a picture made with <see cref="UiHost.CreateImage"/>.</summary>
    internal void Image(nint image, Vector2 min, Vector2 max, uint? tint = null) => _list.AddImage(image, min, max, Vector2.Zero, Vector2.One, tint ?? Theme.Color(Vector4.One));
    private static float Weight(float thickness) => Math.Max(Pixel, thickness);

    // ---- text -----------------------------------------------------------

    /// <summary>Every line of text in the order it is drawn. Null unless a test wants to read the screen.</summary>
    internal static List<string>? Said { get; set; }

    /// <summary>Draws one line and returns the x just past it.</summary>
    internal float Text(UiFont font, Vector2 anchor, ReadOnlySpan<char> text, uint color, Vector2 align = default, float tracking = 0)
    {
        if (text.Length == 0) return anchor.X;
        Said?.Add(text.ToString());
        float width = font.Width(text, tracking);
        var origin = Snap(new Vector2(anchor.X - width * align.X, anchor.Y - (font.Baseline - font.CapHeight) - font.CapHeight * align.Y));
        int visible = 0, signs = 0; foreach (char c in text) if (PadGlyphs.Is(c)) signs++; else if (font[c].Visible) visible++;
        if (visible > 0 && color >> 24 != 0)
        {
            _list.PrimReserve(visible * 6, visible * 4);
            var n = _list.NativePtr; var v = n->_VtxWritePtr; var index = n->_IdxWritePtr; uint next = n->_VtxCurrentIdx; float x = origin.X, y = origin.Y;
            foreach (char c in text)
            {
                ref readonly var g = ref font[c];
                if (g.Visible)
                {
                    v[0] = new() { pos = new(x + g.X0, y + g.Y0), uv = new(g.U0, g.V0), col = color }; v[1] = new() { pos = new(x + g.X1, y + g.Y0), uv = new(g.U1, g.V0), col = color };
                    v[2] = new() { pos = new(x + g.X1, y + g.Y1), uv = new(g.U1, g.V1), col = color }; v[3] = new() { pos = new(x + g.X0, y + g.Y1), uv = new(g.U0, g.V1), col = color };
                    index[0] = (ushort)next; index[1] = (ushort)(next + 1); index[2] = (ushort)(next + 2); index[3] = (ushort)next; index[4] = (ushort)(next + 2); index[5] = (ushort)(next + 3);
                    v += 4; index += 6; next += 4;
                }
                x += g.Advance + tracking;
            }
            n->_VtxWritePtr = v; n->_IdxWritePtr = index; n->_VtxCurrentIdx = next;
        }
        if (signs > 0 && color >> 24 != 0)
        {
            float x = origin.X, middle = origin.Y + font.Baseline - font.CapHeight / 2;
            foreach (char c in text) { float advance = font[c].Advance; if (PadGlyphs.Is(c)) PadGlyphs.Draw(this, c, new(x + advance / 2, middle), font.Size, color); x += advance + tracking; }
        }
        return origin.X + width;
    }

    /// <summary>Text over the open scene: a dark halo keeps it readable against sky, cloud and space alike.</summary>
    internal float TextOver(UiFont font, Vector2 anchor, ReadOnlySpan<char> text, uint color, Vector2 align = default, float tracking = 0)
    {
        uint halo = 0x000A0503 | (color >> 24) / 2 << 24; float d = Math.Max(Pixel, .9f);
        Text(font, anchor + new Vector2(-d, 0), text, halo, align, tracking); Text(font, anchor + new Vector2(d, 0), text, halo, align, tracking);
        Text(font, anchor + new Vector2(0, -d), text, halo, align, tracking); Text(font, anchor + new Vector2(0, d), text, halo, align, tracking);
        return Text(font, anchor, text, color, align, tracking);
    }

    internal const float LabelTracking = .75f;
    /// <summary>Spaced small capitals, the caption style of every panel.</summary>
    internal float Label(Vector2 anchor, string text, uint color, Vector2 align = default)
    {
        Span<char> upper = stackalloc char[Math.Min(text.Length, 128)]; text.AsSpan(0, upper.Length).ToUpperInvariant(upper);
        return Text(Fonts.Label, anchor, upper, color, align, LabelTracking);
    }
    internal static float LabelWidth(string text)
    {
        Span<char> upper = stackalloc char[Math.Min(text.Length, 128)]; text.AsSpan(0, upper.Length).ToUpperInvariant(upper);
        return Fonts.Label.Width(upper, LabelTracking);
    }

    /// <summary>One glyph mapped onto an arbitrary quad (top-left, top-right, bottom-right, bottom-left).</summary>
    internal void Glyph(in UiFont.Glyph g, Vector2 a, Vector2 b, Vector2 c, Vector2 d, uint color)
    { _list.PrimReserve(6, 4); _list.PrimQuadUV(a, b, c, d, new(g.U0, g.V0), new(g.U1, g.V0), new(g.U1, g.V1), new(g.U0, g.V1), color); }

    // ---- blended lines --------------------------------------------------

    /// <summary>Antialiased joined line whose colour varies along its length.</summary>
    internal void Strip(ReadOnlySpan<Vector2> points, ReadOnlySpan<uint> colors, float thickness)
    {
        const int limit = 8000; int start = 0;
        while (points.Length - start >= 2)
        {
            int count = Math.Min(limit, points.Length - start);
            // Break at reversals: a mitre there would shoot off to infinity.
            for (int i = start + 1; i < start + count - 1; i++)
                if (Vector2.Dot(Vector2.Normalize(points[i] - points[i - 1] + new Vector2(1e-9f)), Vector2.Normalize(points[i + 1] - points[i] + new Vector2(1e-9f))) < .2f) { count = i - start + 1; break; }
            StripRun(points.Slice(start, count), colors.Slice(start, count), thickness); start += count - 1;
        }
    }

    private void StripRun(ReadOnlySpan<Vector2> points, ReadOnlySpan<uint> colors, float thickness)
    {
        int count = points.Length; if (count < 2) return;
        float width = Weight(thickness), inner = Math.Max(0, (width - Pixel) / 2), outer = inner + Pixel;
        _list.PrimReserve((count - 1) * 18, count * 4);
        var n = _list.NativePtr; var v = n->_VtxWritePtr; var index = n->_IdxWritePtr; uint next = n->_VtxCurrentIdx; var white = ImGui.GetFontTexUvWhitePixel(); Vector2 previous = default;
        for (int i = 0; i < count; i++)
        {
            Vector2 after = i + 1 < count ? points[i + 1] - points[i] : default; float length = after.Length();
            Vector2 normal = length > 1e-6f ? new Vector2(-after.Y, after.X) / length : previous, side = i == 0 ? normal : previous + normal;
            float square = side.LengthSquared(); side = i == 0 ? normal : square < 1e-6f ? normal : side * Math.Min(1.6f, 2 / square); previous = normal;
            uint solid = colors[i], clear = solid & 0x00FFFFFF; var p = points[i];
            v[0] = new() { pos = p + side * outer, uv = white, col = clear }; v[1] = new() { pos = p + side * inner, uv = white, col = solid };
            v[2] = new() { pos = p - side * inner, uv = white, col = solid }; v[3] = new() { pos = p - side * outer, uv = white, col = clear }; v += 4;
            if (i + 1 == count) break;
            for (uint k = 0; k < 3; k++)
            {
                uint a = next + (uint)i * 4 + k; index[0] = (ushort)a; index[1] = (ushort)(a + 1); index[2] = (ushort)(a + 5); index[3] = (ushort)a; index[4] = (ushort)(a + 5); index[5] = (ushort)(a + 4); index += 6;
            }
        }
        n->_VtxWritePtr = v; n->_IdxWritePtr = index; n->_VtxCurrentIdx = next + (uint)count * 4;
    }

    /// <summary>Like <see cref="Strip"/> with a screen-space dash pattern.</summary>
    internal void Dashes(ReadOnlySpan<Vector2> points, ReadOnlySpan<uint> colors, float thickness, float dash, float gap, float phase = 0)
    {
        Span<Vector2> run = stackalloc Vector2[64]; Span<uint> tint = stackalloc uint[64]; int n = 0; float period = dash + gap, at = ((phase % period) + period) % period;
        for (int i = 0; i + 1 < points.Length; i++)
        {
            Vector2 a = points[i], d = points[i + 1] - a; float length = d.Length(), done = 0;
            if (length < 1e-6f) continue;
            if (length > 4000) continue; // a segment through the camera; never worth thousands of dashes
            while (done < length)
            {
                bool on = at < dash; float step = Math.Min(length - done, (on ? dash : period) - at);
                if (on)
                {
                    if (n == 0) { run[0] = a + d * (done / length); tint[0] = colors[i]; n = 1; }
                    run[n] = a + d * ((done + step) / length); tint[n++] = colors[i + 1];
                    if (n == run.Length) { StripRun(run, tint, thickness); run[0] = run[^1]; tint[0] = tint[^1]; n = 1; }
                }
                done += step; at += step;
                if (at >= dash - 1e-4f && n > 1) { StripRun(run[..n], tint[..n], thickness); n = 0; }
                if (at >= period - 1e-4f) at = 0;
            }
        }
        if (n > 1) StripRun(run[..n], tint[..n], thickness);
    }
}
