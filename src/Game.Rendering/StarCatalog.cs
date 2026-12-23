using System;
using System.Numerics;
using Engine.Core;

namespace Game.Rendering;

/// <summary>Repeatable night sky: real-sky magnitude counts, blackbody colours, and faint stars gathered towards the galactic plane.</summary>
internal static class StarCatalog
{
    internal const int FloatsPerStar = 7;
    internal const double FaintestMagnitude = 7.2;
    // Must agree with the pole used by galaxy.comp.
    internal static readonly Vec3d GalacticPole = new Vec3d(.42, .62, -.66).Normalized();

    /// <returns>Direction xyz, relative flux, colour rgb for each star.</returns>
    internal static float[] Create(ulong seed, int count)
    {
        var random = new SplitMix64(seed); double Next() => random.NextUnitDouble();
        var stars = new float[count * FloatsPerStar];
        for (int i = 0; i < count; i++)
        {
            // Star counts grow by a factor 10^0.51 for every fainter magnitude.
            double magnitude = Math.Max(-1.4, FaintestMagnitude + Math.Log10(Math.Max(1e-9, Next())) / .51); Vec3d direction;
            do
            {
                double y = 2 * Next() - 1, phi = 2 * Math.PI * Next(), ring = Math.Sqrt(1 - y * y); direction = new(ring * Math.Cos(phi), y, ring * Math.Sin(phi));
            } while (Next() > .35 + .65 * Math.Exp(-Math.Pow(Vec3d.Dot(direction, GalacticPole) * 3.2, 2)));
            double pick = Next(), kelvin = pick < .55 ? 3300 + 2700 * Next() : pick < .85 ? 6000 + 3500 * Next() : 9500 + 14000 * Next();
            Vector3 d = CameraRelative.ToRenderDirection(direction), color = Blackbody(kelvin); int at = i * FloatsPerStar;
            stars[at] = d.X; stars[at + 1] = d.Y; stars[at + 2] = d.Z; stars[at + 3] = (float)Flux(magnitude); stars[at + 4] = color.X; stars[at + 5] = color.Y; stars[at + 6] = color.Z;
        }
        return stars;
    }

    /// <summary>The stars of another place: more of them where stars stand close, gathered where most of them are, and the systems nearby as what they are.</summary>
    /// <param name="glow">How bright the painted sky is in a direction. The light of the stars too faint to be seen says where those stand that can just be seen, and
    /// it is dark where dust hides both.</param>
    internal static float[] Create(ulong seed, int usual, NightSky sky, Func<Vec3d, double>? glow = null)
    {
        float[] stars;
        if (sky.Usual) stars = Create(seed, usual);
        else
        {
            const double Reach = 1500, Fainter = .9; const int Steps = 6; double here = sky.Crowd(sky.Place); int count = (int)Math.Clamp(usual * Math.Pow(here, .6), usual * .04, usual * 3); var random = new SplitMix64(seed); double Next() => random.NextUnitDouble();
            double nearer = Math.Clamp(Math.Log10(Math.Max(1e-3, here)) * 1.0, 0, 1.5);   // where stars stand close, the nearest are nearer
            // How many stars lie in a direction, out to where most of them get too faint.
            double Along(Vec3d way) { double sum = 0; for (int i = 1; i <= Steps; i++) sum += sky.Crowd(sky.Place + way * (Reach * i / Steps)); return .15 * here * Steps + sum; }
            // The sky in patches of equal size, and how many stars there are up to the end of each: all of them, and only those that shine through the dust.
            const int Rows = 96, Columns = 192; double[] all = new double[Rows * Columns], shining = new double[Rows * Columns], light = new double[Rows * Columns]; double brightest = 1e-9;
            Vec3d Within(int patch, double u, double v) { double y = 2 * (patch / Columns + u) / Rows - 1, phi = 2 * Math.PI * (patch % Columns + v) / Columns, ring = Math.Sqrt(Math.Max(0, 1 - y * y)); return new(ring * Math.Cos(phi), y, ring * Math.Sin(phi)); }
            if (glow is not null) for (int i = 0; i < light.Length; i++) brightest = Math.Max(brightest, light[i] = glow(Within(i, .5, .5)));
            double sum1 = 0, sum2 = 0; for (int i = 0; i < all.Length; i++) { double n = Along(Within(i, .5, .5)) + 1e-12; all[i] = sum1 += n; shining[i] = sum2 += n * (.08 + .92 * Math.Pow(Math.Min(1, light[i] / brightest), .55)); }
            Vec3d From(double[] sums, double end) { int at = Array.BinarySearch(sums, Next() * end); return Within(Math.Min(sums.Length - 1, at < 0 ? ~at : at), Next(), Next()); }
            // Outside the disc the light comes from too far away to have stars in it.
            double follows = glow is null ? 0 : Math.Clamp(here * 2 - .2, 0, 1); stars = new float[count * FloatsPerStar];
            for (int i = 0; i < count; i++)
            {
                double magnitude = Math.Max(-1.4, FaintestMagnitude + Fainter - nearer + Math.Log10(Math.Max(1e-9, Next())) / .51), faint = follows * Math.Clamp((magnitude - 2.5) / 2.5, 0, 1), dim = faint * sum2;
                Vec3d way = dim > 0 && Next() * (dim + (1 - faint) * sum1) < dim ? From(shining, sum2) : From(all, sum1);
                double pick = Next(); Write(stars, i, way, Range(magnitude), pick < .55 ? 3300 + 2700 * Next() : pick < .85 ? 6000 + 3500 * Next() : 9500 + 14000 * Next());
            }
        }
        if (sky.Stars.Count == 0) return stars; int before = stars.Length / FloatsPerStar; Array.Resize(ref stars, stars.Length + sky.Stars.Count * FloatsPerStar);
        for (int i = 0; i < sky.Stars.Count; i++) Write(stars, before + i, sky.Stars[i].Way, Flux(Math.Max(-4, sky.Stars[i].Magnitude)), sky.Stars[i].Kelvin); return stars;
    }
    private static void Write(float[] stars, int index, in Vec3d way, double flux, double kelvin)
    {
        Vector3 d = CameraRelative.ToRenderDirection(way), color = Blackbody(kelvin); int at = index * FloatsPerStar;
        stars[at] = d.X; stars[at + 1] = d.Y; stars[at + 2] = d.Z; stars[at + 3] = (float)flux; stars[at + 4] = color.X; stars[at + 5] = color.Y; stars[at + 6] = color.Z;
    }

    /// <summary>Brightness relative to magnitude 0. Flatter than reality: a display has far less range than an eye, and the faint stars make the sky.</summary>
    internal static double Flux(double magnitude) => Math.Pow(10, -.4 * magnitude * .60);

    /// <summary>The same with more between bright and faint, for skies with so many stars that they would look like sand.</summary>
    private static double Range(double magnitude) => magnitude < 2 ? Flux(magnitude) : Flux(2) * Math.Pow(10, -.4 * (magnitude - 2) * .72);

    /// <summary>Colour of the daylight that a star of this temperature makes, for eyes that call the light of the Sun white. Eyes get used to
    /// a good part of the difference, so not all of it is shown. Under a red dwarf the evening never ends, and there more of it is.</summary>
    internal static Vector3 LightOf(double kelvin)
    {
        Vector3 star = Blackbody(kelvin), sun = Blackbody(5800); float kept = .75f + .85f * (float)Math.Clamp((4200 - kelvin) / 1100, 0, 1); float Eased(float ratio) => MathF.Pow(Math.Max(.02f, ratio), kept);
        var c = new Vector3(Eased(star.X / sun.X), Eased(star.Y / sun.Y), Eased(star.Z / sun.Z)); return c / Vector3.Dot(c, new(.2126f, .7152f, .0722f));
    }

    /// <summary>Linear RGB hue of a thermal source with unit luminance, from the CIE daylight/Planck locus fit by Kim et al.</summary>
    internal static Vector3 Blackbody(double kelvin)
    {
        double t = Math.Clamp(kelvin, 1667, 25000), t2 = t * t, t3 = t2 * t;
        double x = t < 4000 ? -.2661239e9 / t3 - .2343589e6 / t2 + .8776956e3 / t + .179910 : -3.0258469e9 / t3 + 2.1070379e6 / t2 + .2226347e3 / t + .240390;
        double y = t < 2222 ? -1.1063814 * x * x * x - 1.34811020 * x * x + 2.18555832 * x - .20219683 : t < 4000 ? -.9549476 * x * x * x - 1.37418593 * x * x + 2.09137015 * x - .16748867 : 3.0817580 * x * x * x - 5.87338670 * x * x + 3.75112997 * x - .37001483;
        double bigX = x / y, bigZ = (1 - x - y) / y;
        double r = 3.2406 * bigX - 1.5372 - .4986 * bigZ, g = -.9689 * bigX + 1.8758 + .0415 * bigZ, b = .0557 * bigX - .2040 + 1.0570 * bigZ;
        return new((float)Math.Max(0, r), (float)Math.Max(0, g), (float)Math.Max(0, b));
    }
}
