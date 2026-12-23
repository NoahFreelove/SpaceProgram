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

    /// <summary>Brightness relative to magnitude 0. Flatter than reality: a display has far less range than an eye, and the faint stars make the sky.</summary>
    internal static double Flux(double magnitude) => Math.Pow(10, -.4 * magnitude * .60);

    /// <summary>Colour of the daylight that a star of this temperature makes, for eyes that call the light of the Sun white. Eyes get used to
    /// a good part of the difference, so not all of it is shown.</summary>
    internal static Vector3 LightOf(double kelvin)
    {
        Vector3 star = Blackbody(kelvin), sun = Blackbody(5800); static float Eased(float ratio) => MathF.Pow(Math.Max(.02f, ratio), .75f);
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
