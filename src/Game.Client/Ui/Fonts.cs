using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Game.Core.Content;
using ImGuiNET;

namespace Game.Client.Ui;

/// <summary>One typeface at one design size, with its glyph metrics copied to managed memory
/// so text can be measured and placed without calling into native code per character.</summary>
internal sealed class UiFont(string file, float size, bool full = true)
{
    internal readonly record struct Glyph(float X0, float Y0, float X1, float Y1, float U0, float V0, float U1, float V1, float Advance, bool Visible);
    private Glyph[] _latin = []; private readonly Dictionary<char, Glyph> _others = []; private Glyph _fallback;

    internal string File => file;
    /// <summary>Nominal size in design units.</summary>
    internal float Size => size;
    internal bool Full => full;
    /// <summary>Height of a capital letter and the offset from the line top to the baseline, design units.</summary>
    internal float CapHeight { get; private set; }
    internal float Baseline { get; private set; }
    internal float LineHeight => MathF.Round(size * 1.35f);
    internal ImFontPtr Native { get; private set; }

    internal ref readonly Glyph this[char c]
    {
        get
        {
            if (c < _latin.Length) return ref _latin[c];
            ref Glyph found = ref CollectionsMarshal.GetValueRefOrNullRef(_others, c);
            if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref found)) return ref _fallback;
            return ref found;
        }
    }

    internal float Width(ReadOnlySpan<char> text, float tracking = 0)
    {
        float width = 0; foreach (char c in text) width += this[c].Advance + tracking;
        return text.Length == 0 ? 0 : width - tracking;
    }

    /// <summary>Longest prefix that fits in the width, ending in an ellipsis when shortened.</summary>
    internal string Fit(string text, float width)
    {
        if (Width(text) <= width) return text;
        float used = this['…'].Advance; int n = 0;
        while (n < text.Length && used + this[text[n]].Advance <= width) used += this[text[n++]].Advance;
        return string.Concat(text.AsSpan(0, n).TrimEnd(), "…");
    }

    /// <summary>Greedy word wrap; explicit newlines are kept. The path of a file may be cut; it is often longer than a line.</summary>
    internal IReadOnlyList<string> Wrap(string text, float width) => Wrap(text, width, line => Width(line));
    internal static IReadOnlyList<string> Wrap(string text, float width, Func<string, float> measure)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(' '))
            {
                string longer = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && measure(longer) > width) { lines.Add(line); line = word; } else line = longer;
                while (line.Length > 24 && !line.Contains(' ') && measure(line) > width)
                {
                    int cut = line.Length - 1; while (cut > 1 && measure(line[..cut]) > width) cut--;
                    if (line.LastIndexOfAny(['/', '\\'], cut - 1, cut) is > 0 and var slash) cut = slash + 1;
                    lines.Add(line[..cut]); line = line[cut..];
                }
            }
            lines.Add(line);
        }
        return lines;
    }

    internal unsafe void Adopt(ImFontPtr font, float scale)
    {
        Native = font; font.Scale = 1 / scale; _others.Clear(); var latin = new Glyph[0x180];
        Glyph Read(char c)
        {
            // ImGui.NET declares the leading bit field (coloured:1, visible:1, codepoint:30) as three separate
            // words, so its ImFontGlyph reads shifted values. Read the native layout directly.
            var g = (float*)font.FindGlyph(c).NativePtr; float s = 1 / scale; bool visible = (*(uint*)g & 2) != 0;
            return new(g[2] * s, g[3] * s, g[4] * s, g[5] * s, g[6], g[7], g[8], g[9], g[1] * s, visible);
        }
        for (int c = 0; c < latin.Length; c++) latin[c] = Read((char)c);
        _latin = latin; _fallback = Read('?');
        for (char c = PadGlyphs.First; c <= PadGlyphs.Last; c++) _others[c] = new(0, 0, 0, 0, 0, 0, 0, 0, PadGlyphs.Width(c) * size, false);
        if (full) for (int c = latin.Length; c < 0x2800; c++) if (font.FindGlyphNoFallback((char)c).NativePtr != null) _others[(char)c] = Read((char)c);
        Baseline = _latin['H'].Y1; CapHeight = _latin['H'].Y1 - _latin['H'].Y0;
    }
}

/// <summary>The type scale. Figures are tabular in every cut, so numbers never jitter sideways.</summary>
internal static class Fonts
{
    /// <summary>Small capitals above values; draw with <see cref="Canvas.Label"/>.</summary>
    internal static readonly UiFont Label = new("Inter-SemiBold", 10.5f);
    internal static readonly UiFont Small = new("Inter-Regular", 12);
    internal static readonly UiFont Body = new("Inter-Regular", 14);
    internal static readonly UiFont Strong = new("Inter-SemiBold", 14);
    internal static readonly UiFont Number = new("InterDisplay-Medium", 19);
    internal static readonly UiFont Big = new("InterDisplay-Medium", 31);
    internal static readonly UiFont Title = new("InterDisplay-Light", 60, false);
    internal static readonly UiFont[] All = [Body, Label, Small, Strong, Number, Big, Title];

    private static readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal);
    private static readonly ushort[] FullRange = [0x20, 0x17F, 0x370, 0x3FF, 0x400, 0x45F, 0x2010, 0x2027, 0x2030, 0x203A, 0x2070, 0x209F, 0x20AC, 0x20AC, 0x2116, 0x2122, 0x2190, 0x22FF, 0x2318, 0x23CE, 0x2460, 0x2473, 0x25A0, 0x2717, 0];
    private static readonly ushort[] BasicRange = [0x20, 0x17F, 0x2010, 0x2027, 0];

    internal static void Load(ContentDatabase content)
    {
        Files.Clear();
        foreach (var font in All)
            if (!Files.ContainsKey(font.File))
                Files[font.File] = Read(content, font.File);
    }
    /// <remarks>Never from a mod. What makes letters of them is a C library that trusts every number in the file.</remarks>
    internal static byte[] Read(ContentDatabase content, string file) =>
        File.ReadAllBytes(content.ResolveCoreAsset($"fonts/{file}.ttf") ?? throw new FileNotFoundException($"The core pack is missing assets/fonts/{file}.ttf."));

    internal static unsafe void AddTo(ImFontAtlasPtr atlas, float scale, List<GCHandle> pinned, bool small = false)
    {
        nint Pin(object data) { var handle = GCHandle.Alloc(data, GCHandleType.Pinned); pinned.Add(handle); return handle.AddrOfPinnedObject(); }
        nint full = Pin(FullRange), basic = Pin(BasicRange); var data = new Dictionary<string, nint>(StringComparer.Ordinal);
        atlas.Flags |= ImFontAtlasFlags.NoPowerOfTwoHeight; atlas.TexDesiredWidth = 2048;
        foreach (var font in All)
        {
            float size = font.Size + (!small ? 0 : font == Label ? 1 : font == Small ? .5f : 0);
            if (!data.TryGetValue(font.File, out nint bytes)) data[font.File] = bytes = Pin(Files[font.File]);
            var config = new ImFontConfigPtr(ImGuiNative.ImFontConfig_ImFontConfig())
            { FontDataOwnedByAtlas = false, OversampleH = scale * size < 32 ? 3 : 1, OversampleV = 1, PixelSnapH = false };
            atlas.AddFontFromMemoryTTF(bytes, Files[font.File].Length, MathF.Round(size * scale), config, font.Full ? full : basic);
            config.Destroy();
        }
    }

    internal static void Measure(float scale) { var atlas = ImGui.GetIO().Fonts; for (int i = 0; i < All.Length; i++) All[i].Adopt(atlas.Fonts[i], scale); }
}
