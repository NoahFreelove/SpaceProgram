using System;
using System.Numerics;
using Engine.Rendering;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>Materials of the launch complex. Kept few: every distinct one is a draw call.</summary>
internal static class SiteFinishes
{
    private static Vector4 C(float r, float g, float b) => new(r, g, b, 1);
    private static readonly SurfaceMaterial Painted = new(C(1, 1, 1)) { Roughness = .8f };
    internal static readonly SurfaceMaterial Concrete = Painted with { Finish = SurfaceFinish.Concrete, Roughness = .92f }, Textured = Painted;
    internal static readonly SurfaceMaterial Asphalt = new(C(.060f, .061f, .064f)) { Finish = SurfaceFinish.Concrete, Roughness = .95f };
    internal static readonly SurfaceMaterial Gravel = new(C(.335f, .305f, .255f)) { Roughness = 1 };
    internal static readonly SurfaceMaterial Paint = new(C(.74f, .74f, .72f)) { Roughness = .7f };
    internal static readonly SurfaceMaterial YellowPaint = new(C(.74f, .47f, .035f)) { Roughness = .7f };
    internal static readonly SurfaceMaterial Tower = new(C(.40f, .085f, .035f)) { Roughness = .6f };
    internal static readonly SurfaceMaterial Steel = new(C(.27f, .285f, .30f)) { Finish = SurfaceFinish.BareMetal, Metallic = .5f, Roughness = .6f };
    internal static readonly SurfaceMaterial Dark = new(C(.045f, .047f, .052f)) { Roughness = .8f };
    internal static readonly SurfaceMaterial Wall = new(C(.60f, .605f, .59f)) { Roughness = .8f };
    internal static readonly SurfaceMaterial Roof = new(C(.255f, .265f, .28f)) { Roughness = .9f };
    internal static readonly SurfaceMaterial WhiteTank = new(C(.74f, .75f, .75f)) { Roughness = .35f };
    internal static readonly SurfaceMaterial Navy = new(C(.03f, .085f, .19f)) { Roughness = .5f };
    internal static readonly SurfaceMaterial Orange = new(C(.76f, .235f, .035f)) { Roughness = .55f };
    internal static readonly SurfaceMaterial Glass = new(C(.03f, .045f, .06f)) { Finish = SurfaceFinish.Glass, Roughness = .08f };
    internal static readonly SurfaceMaterial Lamp = new(C(.85f, .85f, .8f)) { Roughness = .3f };
    internal static readonly SurfaceMaterial Leaf = new(C(.060f, .115f, .034f)) { Roughness = 1 }, LeafDry = new(C(.125f, .135f, .045f)) { Roughness = 1 };
    internal static readonly SurfaceMaterial Bark = new(C(.115f, .085f, .055f)) { Roughness = 1 };
    internal static readonly SurfaceMaterial Car = new(C(.42f, .44f, .47f)) { Metallic = .3f, Roughness = .3f };
    internal static readonly SurfaceMaterial Water = new(C(.02f, .075f, .095f)) { Finish = SurfaceFinish.Glass, Roughness = .05f };
}

/// <summary>What is planted about a launch complex: the plants of the world it stands on, where that has any.</summary>
/// <param name="At">Shares from 0 to 1 of the trees and of the scrub that find a living at a place, in metres east and south of the pad.</param>
internal sealed record SiteGarden(SurfaceMaterial Leaf, SurfaceMaterial Dry, Func<double, double, (double Woods, double Scrub)> At)
{
    internal static readonly SiteGarden Home = new(SiteFinishes.Leaf, SiteFinishes.LeafDry, (_, _) => (1, 1)), Bare = Home with { At = (_, _) => (0, 0) };

    /// <param name="climate">Null on a world where nothing grows.</param>
    /// <param name="ground">How wet and how warm it is at a place.</param>
    internal static SiteGarden Of(ClimateAppearance? climate, Func<double, double, GroundSample> ground)
    {
        if (climate is null) return Bare; var home = new ClimateAppearance();
        return new(Like(SiteFinishes.Leaf, climate.Forest, home.Forest), Like(SiteFinishes.LeafDry, climate.Grass, home.Grass), (x, z) =>
        {
            var here = ground(x, z); double wet = here.Moisture, warm = here.Temperature; return (Step(.22, .42, wet) * Step(0, 6, warm), Step(.17, .31, wet) * Step(-4, 2, warm));
        });
    }
    /// <summary>Leaves as much redder or darker than at home as the woods and the grass of that world are.</summary>
    private static SurfaceMaterial Like(SurfaceMaterial leaf, float[] there, float[] home)
    { var c = leaf.BaseColor; float Tinted(float at, int i) => Math.Clamp(at * there[i] / home[i], .004f, .55f); return leaf with { BaseColor = new(Tinted(c.X, 0), Tinted(c.Y, 1), Tinted(c.Z, 2), c.W) }; }
    private static double Step(double from, double to, double x) { double t = Math.Clamp((x - from) / (to - from), 0, 1); return t * t * (3 - 2 * t); }
}

/// <summary>Generated textures for ground surfaces and the big painted facades.</summary>
internal static class SiteSkins
{
    private static readonly Vector3 White = new(.68f, .685f, .67f), Navy = new(.02f, .055f, .135f), Orange = new(.78f, .24f, .035f), Grey = new(.36f, .37f, .38f), Dark = new(.06f, .063f, .07f);

    /// <summary>Metres covered by one repeat of the ground textures.</summary>
    internal const double Tile = 24;

    internal static TextureData Create(string key) => key switch
    {
        "slab" => Slab(.40f, false), "scorched" => Slab(.23f, true), "vab-front" => Assembly(true), "vab-side" => Assembly(false),
        "office" => Office(), "hangar" => Hangar(), "grating" => Grating(), _ => new(1, 1, [255, 255, 255, 255]),
    };

    private static TextureData Slab(float tone, bool burnt)
    {
        var c = new SkinCanvas(Tile, Tile, 1024, 1024, new(tone, tone * .985f, tone * .945f));
        for (int j = 0; j < 4; j++) for (int i = 0; i < 4; i++)
        { double n = SkinCanvas.Noise(i * 3.1, j * 4.7, 99, 3) - .5; c.Rect(i * 6, j * 6, i * 6 + 6, j * 6 + 6, n > 0 ? Vector3.One : Vector3.Zero, Math.Abs(n) * .16); }
        for (int i = 0; i < 60; i++)
        { double x = SkinCanvas.Noise(i * 1.9, 1, 999, 5) * Tile, y = SkinCanvas.Noise(i * 2.7, 9, 999, 6) * Tile, r = .4 + 2.2 * SkinCanvas.Noise(i * 1.3, 4, 999, 7); c.Glow(x, y, r, r * .7, burnt ? new(.03f) : new(.16f, .15f, .13f), burnt ? .42 : .22); }
        for (int i = 0; i < 4; i++) { c.Rect(i * 6 - .04, 0, i * 6 + .04, Tile, new(.09f), .75); c.Rect(0, i * 6 - .04, Tile, i * 6 + .04, new(.09f), .75); c.Rect(i * 6 + .04, 0, i * 6 + .09, Tile, Vector3.One, .12); }
        for (int i = 0; i < 9; i++)
        {
            double x = SkinCanvas.Noise(i * 5.1, 2, 999, 8) * Tile, y = SkinCanvas.Noise(i * 4.3, 7, 999, 9) * Tile, a = i * 1.7;
            for (int k = 0; k < 9; k++) { double nx = x + Math.Cos(a) * .5, ny = y + Math.Sin(a) * .5; c.Line(x, y, nx, ny, .035, new(.07f), .5); x = nx; y = ny; a += SkinCanvas.Noise(i * 3 + k * .9, 5, 999, 10) * 1.6 - .8; }
        }
        c.Weather(burnt ? .35 : .20, burnt ? 71 : 61, 0); return c.Build();
    }

    private static TextureData Grating()
    { var c = new SkinCanvas(2, 2, 256, 256, new(.028f, .029f, .031f)); for (int i = 0; i < 20; i++) c.Rect(i * .1, 0, i * .1 + .035, 2, new(.22f, .225f, .23f)); for (int i = 0; i < 4; i++) c.Rect(0, i * .5, 2, i * .5 + .04, new(.25f, .25f, .25f)); return c.Build(); }

    private static TextureData Assembly(bool front)
    {
        const double w = 72, h = 88; var c = new SkinCanvas(w, h, 1024, 1252, White);
        // Corrugated cladding in broad vertical fields.
        c.Rect(0, 0, w, 9, Grey); c.Rect(0, h - 5, w, h, Navy); c.Rect(0, h - 6.1, w, h - 5, Orange);
        for (double x = 0; x < w; x += .8) c.Rect(x, 0, x + .22, h, Vector3.Zero, .085);
        for (double y = 9; y < h; y += 7.9) c.Rect(0, y, w, y + .22, new(.1f), .45);
        if (front)
        {
            // Full-height door in telescoping leaves.
            c.Rect(22.5, 0, 49.5, 73, new(.17f, .18f, .195f)); c.Rect(21.6, 0, 22.5, 74, Navy); c.Rect(49.5, 0, 50.4, 74, Navy); c.Rect(21.6, 73, 50.4, 74, Navy);
            for (int i = 0; i < 9; i++) { c.Rect(22.5, i * 8.1, 49.5, i * 8.1 + .5, Dark); for (int k = 0; k < 9; k++) c.Rect(24 + k * 2.85, i * 8.1 + 2.2, 26 + k * 2.85, i * 8.1 + 6.6, new(.22f, .235f, .255f)); }
            c.Emblem(10.8, 57, 8.4, Navy, new(.8f), Orange); c.Text("MERIDIAN", 61.5, 40, 5.4, Navy, .17, vertical: true);
        }
        else { c.Text("MERIDIAN", w * .5, 50, 7.6, Navy, .17); c.Rect(6, 45.4, 66, 46.5, Orange); c.Text("SPACE PROGRAM", w * .5, 39.5, 3.4, Navy, .16); }
        c.Weather(.16, 81, 1); return c.Build();
    }
    private static TextureData Office()
    {
        var c = new SkinCanvas(24, 4, 512, 128, White); c.Rect(0, 0, 24, .5, Grey); c.Rect(0, 1.15, 24, 2.95, Dark);
        for (int i = 0; i < 12; i++) { c.Rect(i * 2, 1.15, i * 2 + .14, 2.95, White); c.Rect(i * 2 + .2, 1.2, i * 2 + 1.9, 2.9, new(.045f, .075f, .10f), .9); c.Rect(i * 2 + .2, 2.1, i * 2 + 1.9, 2.9, new(.13f, .18f, .22f), .5); }
        c.Rect(0, 3.72, 24, 4, new(.45f), .8); c.Weather(.12, 83, .6); return c.Build();
    }
    private static TextureData Hangar()
    { var c = new SkinCanvas(12, 12, 512, 512, White); for (double x = 0; x < 12; x += .5) c.Rect(x, 0, x + .16, 12, Vector3.Zero, .14); for (int i = 0; i < 2; i++) c.Rect(0, i * 6, 12, i * 6 + .2, new(.1f), .4); c.Rect(4.4, 0, 6.2, 12, new(.45f, .55f, .60f), .55); c.Weather(.2, 85, .9); return c.Build(); }
}
