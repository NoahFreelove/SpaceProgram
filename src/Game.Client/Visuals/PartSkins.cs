using System;
using System.Globalization;
using System.Numerics;
using Engine.Rendering;
using Game.Craft;

namespace Game.Client.Visuals;

/// <summary>Painted liveries, generated on first use. Keys look like <c>tank:M:0:4</c>: finish, size class, variant and length in metres. Colours are linear.</summary>
/// <remarks>U = 0.75 faces the default camera, so markings are centred there and repeated on the far side.</remarks>
internal static class PartSkins
{
    private static readonly Vector3 White = new(.80f, .80f, .785f), Black = new(.032f, .034f, .038f), Orange = new(.80f, .25f, .035f), Foam = new(.56f, .215f, .055f),
        Grey = new(.42f, .43f, .44f), Dark = new(.12f, .125f, .135f), Metal = new(.55f, .56f, .575f), Yellow = new(.80f, .52f, .04f), Red = new(.55f, .05f, .035f), Navy = new(.02f, .05f, .12f);
    private const double Near = .75, Far = .25;
    private static readonly double[] Quarters = [Near, .52, .02, .295], Thirds = [Near, .42, .08];

    internal static TextureData Create(string key)
    {
        string[] part = key.Split(':'); var size = part.Length > 1 && Enum.TryParse(part[1], out PartSize parsed) ? parsed : PartSize.M;
        int variant = part.Length > 2 ? int.Parse(part[2], CultureInfo.InvariantCulture) : 0;
        double h = part.Length > 3 ? double.Parse(part[3], CultureInfo.InvariantCulture) : PartRules.Diameter(size);
        return part[0] switch
        {
            "tank" => Tank(size, variant, h), "pod" => Pod(size, h), "adapter" => Adapter(size, h), "gear" => Gear(size, h), "skirt" => Skirt(size, h),
            "bell" => part[1] == "vacuum" ? VacuumBell() : RegenBell(), "ring" => part[1] == "hazard" ? HazardRing() : ServiceRing(),
            "nose" => Nose(size, h), "fairing" => Fairing(part.Length > 4 ? double.Parse(part[4], CultureInfo.InvariantCulture) : PartRules.Diameter(size), h), "srb" => Booster(size, h), "chute" => Canister(), _ => new(1, 1, [255, 255, 255, 255]),
        };
    }

    private static SkinCanvas Hull(PartSize size, double height, Vector3 fill, out double around)
    {
        around = Math.PI * PartRules.Diameter(size); int wide = size < PartSize.M ? 1024 : 2048;
        int high = Math.Clamp((int)(wide * height / around / 64 + 1) * 64, 128, 2048);
        return new(around, height, wide, high, fill);
    }

    /// <summary>Sheet joints at a real-world pitch, so wide parts show many small panels.</summary>
    private static void Panels(SkinCanvas c, double y0, double y1, double wide, double tall, double strength = 1, bool riveted = true, double phase = 0)
    {
        int rows = Math.Max(1, (int)Math.Round((y1 - y0) / tall)), columns = Math.Max(3, (int)Math.Round(c.Width / wide)); double seam = Math.Min(.010, c.Width / 500);
        for (int j = 0; j <= rows; j++)
        {
            double y = y0 + (y1 - y0) * j / rows;
            if (j > 0 && j < rows) { c.Seam(0, y, c.Width, y, seam, strength); if (riveted) { c.Rivets(0, y + seam * 2.6, c.Width, y + seam * 2.6, .055, seam * .75, .34 * strength); c.Rivets(0, y - seam * 3, c.Width, y - seam * 3, .055, seam * .75, .34 * strength); } }
            if (j == rows) break;
            for (int i = 0; i < columns; i++)
            {
                double x = c.Width * (i + (j % 2) * .5 + phase) / columns, top = y0 + (y1 - y0) * (j + 1) / rows; c.Seam(x, y, x, top, seam, strength);
                if (riveted) c.Rivets(x + seam * 2.6, y, x + seam * 2.6, top, .055, seam * .75, .3 * strength);
                // No two sheets come out of the paint shop quite the same.
                double tone = SkinCanvas.Noise(i * 3.7 + 11, j * 5.3 + phase * 7, 997, 5) - .5; c.Rect(x, y, x + c.Width / columns, top, tone > 0 ? Vector3.One : Vector3.Zero, Math.Abs(tone) * .10 * strength);
            }
        }
    }
    private static void Occlusion(SkinCanvas c, double y, double reach, double alpha)
    { const int n = 10; for (int i = 0; i < n; i++) { double t = reach * (i + 1) / n; c.Rect(0, Math.Min(y, y + t), c.Width, Math.Max(y, y + t), Vector3.Zero, alpha / n * 1.6); } }
    private static void Placard(SkinCanvas c, double x, double y, double size, Vector3 ink)
    { for (int i = 0; i < 4; i++) c.Rect(x, y - i * size * .32, x + size * (i == 3 ? .55 : 1.1 + .25 * (i % 2)), y - i * size * .32 + size * .13, ink, .75); }
    private static void Checker(SkinCanvas c, double y0, double y1, int columns, Vector3 a, Vector3 b)
    { for (int j = 0; j < 2; j++) for (int i = 0; i < columns; i++) c.Rect(c.Width * i / columns, y0 + (y1 - y0) * j / 2, c.Width * (i + 1) / columns, y0 + (y1 - y0) * (j + 1) / 2, (i + j) % 2 == 0 ? a : b); }

    private static TextureData Tank(PartSize size, int variant, double h)
    {
        double d = PartRules.Diameter(size); var c = Hull(size, h, size == PartSize.L ? Foam : White, out double w); double fit = Math.Min(1, h / (d * 1.6)), text = Math.Min(.42, d * .17) * fit;
        switch (size)
        {
            case PartSize.XS: c.Rect(0, h * .80, w, h * .93, Orange); c.Rect(0, h * .78, w, h * .795, Black); c.Rect(0, 0, w, h * .14, Grey); Panels(c, 0, h, .36, .34); break;
            case PartSize.S:
                if (variant % 3 == 0) { Checker(c, h * .76, h * .90, 12, Black, White); c.Rect(0, h * .735, w, h * .755, Orange); }
                else { c.Rect(0, h * .84, w, h * .90, Orange); c.Rect(0, h * .805, w, h * .825, Black); }
                c.Rect(0, 0, w, h * .10, Dark); Panels(c, 0, h, .62, .5); break;
            case PartSize.M:
                c.Rect(0, h * .88, w, h, Grey); c.Rect(0, h * .855, w, h * .88, Orange); c.Rect(0, 0, w, h * .13, Black);
                // Roll-pattern panels sit between the lettered faces.
                foreach (double u in new[] { .325, .795 }) c.Rect(w * u, h * (variant % 2 == 0 ? .13 : .50), w * (u + .145), h * (variant % 2 == 0 ? .50 : .855), Black);
                Panels(c, 0, h, 1.0, .72); break;
            case PartSize.L:
                c.Rect(0, h * .40, w, h * .60, White); c.Rect(0, h * .885, w, h, White); c.Rect(0, 0, w, h * .09, White);
                c.Rect(0, h * .875, w, h * .885, Black); c.Rect(0, h * .09, w, h * .10, Black); Panels(c, h * .885, h, 1.2, .6, .8); Panels(c, 0, h * .09, 1.2, .6, .8);
                // Sprayed foam: trimmed bands and patch repairs instead of sheet metal.
                for (double y = h * .12; y < h * .87; y += .34) if (y < h * .40 || y > h * .60) c.Rect(0, y, w, y + .008, Vector3.Zero, .10);
                for (int i = 0; i < 26; i++) { double x = SkinCanvas.Noise(i * 1.7, 3, 9999, 9) * w, y = (.12 + .72 * SkinCanvas.Noise(i * 2.3, 8, 9999, 4)) * h; if (y > h * .36 && y < h * .62) continue; c.Glow(x, y, .10 + .16 * SkinCanvas.Noise(i, 1, 999, 2), .08 + .1 * SkinCanvas.Noise(i, 5, 999, 2), new(.72f, .36f, .12f), .5); }
                break;
            default:
                c.Rect(0, h * .84, w, h, Black); c.Rect(0, h * .815, w, h * .84, Orange); c.Rect(0, 0, w, h * .10, Black);
                for (int i = 0; i < 4; i += 2) c.Rect(w * (i + .5) / 4, h * (variant % 2 == 0 ? .10 : .62), w * (i + 1.5) / 4, h * (variant % 2 == 0 ? .38 : .815), Black);
                Panels(c, 0, h, 1.55, 1.0, .9, false); break;
        }
        // Lettering repeats around the hull, clear of the cable tunnel at the back, so one copy reads from any side.
        // Slim hulls stack the letters: a word along the curve would run out of sight.
        Vector3 ink = size == PartSize.L ? White : Navy;
        foreach (double u in size >= PartSize.L || variant % 3 == 1 ? Thirds : Quarters)
        {
            double x = w * u; bool front = u == Near;
            if (variant % 3 == 0)
            {
                if (size == PartSize.XS) c.Text("MSP", x, h * .50, text, ink, .17);
                else if (size == PartSize.L) c.Text("MERIDIAN", x, h * .735, .38 * fit, ink, .17);
                else if (size == PartSize.XL) c.Text("MERIDIAN", x, h * .632, .50 * fit, ink, .17);
                else c.Text("MERIDIAN", x, h * (size == PartSize.S ? .42 : .49), size == PartSize.S ? Math.Min(.15, h * .056) : Math.Min(.36, h * .0655), ink, .18, vertical: true);
                if (size >= PartSize.L) c.Emblem(x, h * (size == PartSize.L ? .245 : .757), d * .085 * fit, Navy, White, Orange);
            }
            else if (variant % 3 == 1)
            {
                double y = h * (size == PartSize.L ? .22 : .30); c.Text($"MSP-{4 + (int)size:00}", x, y, text * .8, ink, .16);
                if (size >= PartSize.S) c.Rect(x - text * 1.5, y - text * .55, x + text * 1.5, y - text * .43, Orange);
                if (size == PartSize.M) c.Emblem(x, h * .66, d * .10 * fit, Navy, White, Orange);
            }
            else c.Text("LOX", x, h * .28, text * .7, ink, .15);
            // Handling marks around the fill valves.
            if (front) { double vx = w * (1 - (Math.PI / 2 - .92) / (Math.PI * 2)); c.Disc(vx, h * .80, Math.Min(.09, d * .07), Red, .9, Math.Min(.07, d * .055)); Placard(c, vx + .08 * d, h * .81, Math.Min(.10, d * .08), ink); }
        }
        double soot = size == PartSize.L ? .22 : .14; c.Weather(soot, 40 + (int)size * 7 + variant * 3, .7);
        Occlusion(c, 0, h * .05, .5); Occlusion(c, h, -h * .04, .45); return c.Build();
    }

    private static TextureData Pod(PartSize size, double h)
    {
        double d = PartRules.Diameter(size); var c = Hull(size, h, size == PartSize.XS ? Dark : White, out double w);
        c.Rect(0, h * .62, w, h, size >= PartSize.M ? Dark : Black); c.Rect(0, h * .605, w, h * .62, Orange); c.Rect(0, 0, w, h * .125, Dark);
        if (size == PartSize.XS) { for (double y = h * .16; y < h * .6; y += .022) c.Rect(0, y, w, y + .009, Vector3.Zero, .35); c.Rect(0, h * .125, w, h * .15, Orange); }
        Panels(c, h * .125, h * .73, size < PartSize.M ? .42 : .8, size < PartSize.M ? .26 : .55, .9);
        foreach (double u in new[] { Near, Far })
        {
            double x = w * u, text = Math.Min(.24, d * .085);
            if (size >= PartSize.S) { c.Text("MERIDIAN", x + (u == Near ? .02 * w : 0), h * .20, text, Navy, .17); c.Emblem(x - w * .135, h * .32, Math.Min(.22, d * .09), Navy, White, Orange); }
            else c.Text("MSP", x, h * .24, .07, White, .18);
            // Dark anti-glare panel around the windows.
            double half = Math.Min(w * .11, d * .32); c.Rect(x - half, h * .41, x + half, h * .605, Black, u == Near && size >= PartSize.S ? 1 : 0);
        }
        for (int i = 0; i < 4; i++) { double x = w * (.125 + i * .25); c.Glow(x, h * .205, d * .13, h * .10, Black, .5); Placard(c, x + d * .10, h * .27, Math.Min(.07, d * .05), size == PartSize.XS ? White : Navy); }
        c.Weather(.15, 90 + (int)size, .8);
        // Soot scorched up from the heat shield.
        for (int i = 0; i < 40; i++) { double x = w * (i + SkinCanvas.Noise(i, 2, 40, 3)) / 40; c.Glow(x, h * .10, w * .03, h * (.05 + .09 * SkinCanvas.Noise(i * 2, 6, 80, 8)), Black, .35); }
        Occlusion(c, h * .085, h * .05, .4); return c.Build();
    }

    private static TextureData Adapter(PartSize size, double h)
    {
        double d = PartRules.Diameter(size); var c = Hull(size, h, White, out double w);
        for (int i = 0; i < 4; i += 2) c.Rect(w * (i + .5) / 4, h * .10, w * (i + 1.5) / 4, h * .88, Black);
        c.Rect(0, h * .84, w, h, Dark); c.Rect(0, h * .80, w, h * .84, Orange); c.Rect(0, 0, w, h * .12, Grey); Panels(c, 0, h, .9, .5, .9); c.Weather(.15, 130 + (int)size, .6); Occlusion(c, 0, h * .08, .4); Occlusion(c, h, -h * .06, .4); return c.Build();
    }
    private static TextureData Gear(PartSize size, double h)
    {
        double d = PartRules.Diameter(size); var c = Hull(size, h, White, out double w); c.Rect(0, h * .84, w, h, Orange); c.Rect(0, h * .815, w, h * .84, Black); c.Rect(0, 0, w, h * .12, Dark);
        for (int i = 0; i < 4; i++) { double x = w * i / 4; c.Rect(x - w * .062, h * .08, x + w * .062, h * .90, Dark); }
        foreach (double u in new[] { .625, .125 }) { c.Text("NO STEP", w * u, h * .42, Math.Min(.10, d * .055), Red, .16); Placard(c, w * u - d * .08, h * .32, Math.Min(.09, d * .06), Navy); }
        Panels(c, 0, h, .7, .4, .9); c.Weather(.15, 170 + (int)size, .6); Occlusion(c, 0, h * .09, .45); Occlusion(c, h, -h * .08, .45); return c.Build();
    }
    private static TextureData Skirt(PartSize size, double h)
    {
        double d = PartRules.Diameter(size); var c = Hull(size, h, size >= PartSize.M ? White : Grey, out double w); c.Rect(0, h * .85, w, h, Dark); Panels(c, h * .28, h, .8, .3, .9);
        // Lettering sits on bare hull between the engine bay doors.
        double gap = size switch { PartSize.XL => .6875, PartSize.L => .6667, _ => .875 };
        foreach (double u in new[] { gap, gap - .5 }) c.Text("ATLAS", w * u, h * .60, Math.Min(.20, d * .08), size >= PartSize.M ? Navy : White, .17);
        c.Weather(.2, 210 + (int)size, .8); for (int i = 0; i < 12; i++) c.Rect(0, h * .28, w, h * (.32 + i * .02), new(.02f), .085); Occlusion(c, h, -h * .06, .4); return c.Build();
    }

    private static TextureData RegenBell()
    {
        var c = new SkinCanvas(1, .6, 1024, 256, new(.46f, .43f, .40f));
        // Coolant tubes brazed side by side.
        for (int i = 0; i < 128; i++) { double x = (i + .5) / 128; c.Rect(x - .0014, 0, x + .0014, .6, Vector3.Zero, .55); c.Rect(x + .0018, 0, x + .0036, .6, Vector3.One, .16); }
        for (int i = 0; i < 24; i++) { c.Rect(0, 0, 1, .16 * (1 - i / 24.0), new(.05f, .045f, .042f), .055); c.Rect(0, .42 + i * .006, 1, .6, new(.50f, .27f, .15f), .05); }
        c.Weather(.28, 7, .9); return c.Build();
    }
    private static TextureData VacuumBell()
    {
        var c = new SkinCanvas(1, .8, 512, 256, new(.235f, .215f, .205f));
        // Heat tint: straw, violet, then blue towards the cool lip of the niobium extension.
        (double Y, Vector3 Color)[] tint = [(0, new(.18f, .18f, .20f)), (.18, new(.15f, .17f, .26f)), (.34, new(.24f, .16f, .24f)), (.46, new(.42f, .27f, .13f)), (.58, new(.34f, .25f, .18f)), (.8, new(.50f, .30f, .18f))];
        for (int i = 0; i < 160; i++) { double y = .8 * i / 160; int k = 0; while (k < tint.Length - 2 && tint[k + 1].Y < y) k++; float t = (float)((y - tint[k].Y) / (tint[k + 1].Y - tint[k].Y)); c.Rect(0, y, 1, y + .005, Vector3.Lerp(tint[k].Color, tint[k + 1].Color, Math.Clamp(t, 0, 1))); }
        for (int i = 0; i < 96; i++) c.Rect((i + .5) / 96 - .001, .464, (i + .5) / 96 + .001, .8, Vector3.Zero, .4);
        for (int i = 0; i < 6; i++) c.Seam(i / 6.0, 0, i / 6.0, .46, .004, .7);
        c.Weather(.2, 13, .6); return c.Build();
    }
    private static TextureData HazardRing()
    { var c = new SkinCanvas(8, .45, 2048, 128, Black); c.Hazard(0, .10, 8, .22, .25, Yellow, Black); c.Hazard(0, .235, 8, .35, .25, Yellow, Black); c.Weather(.25, 3, .5); return c.Build(); }
    private static TextureData ServiceRing()
    {
        var c = new SkinCanvas(8, .8, 2048, 256, White); c.Rect(0, .62, 8, .8, Dark); c.Rect(0, .59, 8, .62, Orange); Panels(c, 0, .8, .8, .4);
        for (int i = 0; i < 8; i++) { c.Rect(i + .3, .18, i + .7, .46, Grey); c.Rect(i + .31, .19, i + .69, .45, White); Placard(c, i + .36, .38, .10, Navy); c.Disc(i + .12, .32, .035, Red, .9, .025); }
        c.Weather(.15, 5, .5); return c.Build();
    }
    private static TextureData Nose(PartSize size, double h)
    { double d = PartRules.Diameter(size); var c = Hull(size, h, White, out double w); c.Rect(0, h * .62, w, h, Orange); c.Rect(0, h * .59, w, h * .62, Black); Panels(c, 0, h * .6, .8, .55); c.Weather(.12, 250, .5); Occlusion(c, 0, h * .06, .4); return c.Build(); }
    private static TextureData Fairing(double d, double h)
    {
        double w = Math.PI * d; var c = new SkinCanvas(w, h, 1024, Math.Clamp((int)(1024 * h / w / 64 + 1) * 64, 128, 2048), White);
        foreach (double u in new[] { Near, Far }) { c.Emblem(w * u, h * .36, d * .16, Navy, White, Orange); c.Text("MERIDIAN", w * u, h * .20, Math.Min(.4, d * .10), Navy, .17); }
        Panels(c, 0, h, 1.4, 1.1, .6, false); c.Rect(-.01, 0, .01, h, Black); c.Rect(w / 2 - .01, 0, w / 2 + .01, h, Black); c.Weather(.10, 270, .4); Occlusion(c, 0, h * .04, .4); return c.Build();
    }
    private static TextureData Booster(PartSize size, double h)
    {
        double d = PartRules.Diameter(size); var c = Hull(size, h, White, out double w); c.Rect(0, h * .90, w, h, Orange); c.Rect(0, h * .885, w, h * .90, Black); c.Rect(0, 0, w, h * .10, Dark); Checker(c, h * .46, h * .52, 12, Black, White);
        foreach (double u in new[] { Near, .5, Far }) c.Text("MERIDIAN", w * u, h * .70, Math.Min(.42, h * .033), Navy, .17, vertical: true); Panels(c, 0, h, 1.6, 1.5, .5, false); c.Weather(.16, 290, .8); return c.Build();
    }
    private static TextureData Canister()
    { var c = new SkinCanvas(2, .8, 1024, 256, White); c.Rect(0, .10, 2, .16, Orange); Panels(c, 0, .8, .5, .4); for (int i = 0; i < 3; i++) c.Text("CHUTE", (i + .25) * 2 / 3.0, .30, .11, Red, .16); c.Weather(.12, 310, .5); return c.Build(); }
}
