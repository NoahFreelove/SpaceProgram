using System;
using System.Threading.Tasks;

namespace Game.Rendering;

/// <summary>Optical description of one spherical atmosphere in kilometres, built from its artist-facing appearance.</summary>
internal sealed record AtmosphereMedium(double GroundRadius, double TopRadius, double[] Rayleigh, double RayleighHeight, double[] MieScatter, double[] MieExtinct,
    double MieHeight, double Anisotropy, double[] Absorb, double AbsorbCentre, double AbsorbHalfWidth, double GroundAlbedo)
{
    /// <summary>Extra air in front of a sun on the horizon, as a share.</summary>
    internal double SunsetDepth { get; init; }
    /// <summary>Share of the light in haze that is scattered to every side alike.</summary>
    internal double Evenness { get; init; }
    // Haze absorbs a little even when it is white; without this the horizon glows like a lamp.
    private const double MieAbsorption = .1;

    internal static AtmosphereMedium From(AtmosphereAppearance a, double radiusMeters, double groundAlbedo = .25)
    {
        double[] PerKm(float[] v, double scale) => [v[0] * scale, v[1] * scale, v[2] * scale];
        double height = a.HeightMeters / 1000, extinct = a.Mie * 1000 * (1 + MieAbsorption);
        return new(radiusMeters / 1000, radiusMeters / 1000 + height, PerKm(a.Rayleigh, 1000), a.ScaleHeightMeters / 1000, PerKm(a.MieColor, a.Mie * 1000), [extinct, extinct, extinct],
            a.MieScaleHeightMeters / 1000, a.MieAnisotropy, PerKm(a.Absorption, 1000), height * .36, height * .21, groundAlbedo) { SunsetDepth = a.SunsetDepth, Evenness = a.Evenness };
    }

    /// <summary>Factor on the depth of clear air towards a sun at zenith cosine mu, one unless it is low.</summary>
    internal double LowSun(double r, double mu)
    {
        double s = Math.Min(1, GroundRadius / r), horizon = -Math.Sqrt(1 - s * s); return 1 + SunsetDepth * Math.Exp(-Math.Max(0, mu - horizon) / .13);
    }
    internal double RayleighDensity(double altitude) => Math.Exp(-Math.Max(0, altitude) / RayleighHeight);
    internal double MieDensity(double altitude) => Math.Exp(-Math.Max(0, altitude) / MieHeight);
    internal double AbsorbDensity(double altitude) => Math.Max(0, 1 - Math.Abs(altitude - AbsorbCentre) / AbsorbHalfWidth);
    internal double Scatter(int c, double altitude) => Rayleigh[c] * RayleighDensity(altitude) + MieScatter[c] * MieDensity(altitude);
    internal double Extinct(int c, double altitude) => Rayleigh[c] * RayleighDensity(altitude) + MieExtinct[c] * MieDensity(altitude) + Absorb[c] * AbsorbDensity(altitude);
    internal double DistanceToTop(double r, double mu) => Math.Max(0, -r * mu + Math.Sqrt(Math.Max(0, r * r * (mu * mu - 1) + TopRadius * TopRadius)));
    /// <summary>Distance to the ground along a ray, or infinity when it misses.</summary>
    internal double DistanceToGround(double r, double mu)
    {
        double disc = r * r * (mu * mu - 1) + GroundRadius * GroundRadius;
        return mu >= 0 || disc < 0 ? double.PositiveInfinity : Math.Max(0, -r * mu - Math.Sqrt(disc));
    }
}

/// <summary>
/// Lookup tables the atmosphere shaders read: transmittance to space, multiply
/// scattered light, and sky light falling on level ground.
/// </summary>
/// <remarks>Transmittance uses Bruneton's horizon-stretched mapping, multiple scattering the
/// infinite-order approximation of Hillaire 2020. Everything is relative to a sun that lights a
/// facing white matte surface to radiance 1, the unit used throughout the renderer.</remarks>
internal sealed class AtmosphereTables
{
    internal const int TransmittanceWidth = 256, TransmittanceHeight = 64, MultiSize = 32, IrradianceWidth = 64;
    private const int TransmittanceSteps = 48, Directions = 64, ScatterSteps = 20;
    internal AtmosphereMedium Medium { get; }
    /// <summary>RGB, x = view zenith, y = altitude.</summary>
    internal float[] Transmittance { get; } = new float[TransmittanceWidth * TransmittanceHeight * 3];
    /// <summary>RGB, x = sun zenith cosine -1..1, y = altitude.</summary>
    internal float[] MultiScatter { get; } = new float[MultiSize * MultiSize * 3];
    /// <summary>RGB, x = sun zenith cosine -1..1, at the ground.</summary>
    internal float[] Irradiance { get; } = new float[IrradianceWidth * 3];

    private readonly double _horizon;

    /// <param name="threads">How many to share the work, or -1 for all there are.</param>
    internal AtmosphereTables(AtmosphereMedium medium, int threads = -1)
    {
        var share = new ParallelOptions { MaxDegreeOfParallelism = threads };
        Medium = medium; _horizon = Math.Sqrt(medium.TopRadius * medium.TopRadius - medium.GroundRadius * medium.GroundRadius);
        Parallel.For(0, TransmittanceHeight, share, y =>
        {
            for (int x = 0; x < TransmittanceWidth; x++)
            {
                var (r, mu) = FromTransmittanceUv((double)x / (TransmittanceWidth - 1), (double)y / (TransmittanceHeight - 1));
                var t = IntegrateTransmittance(medium, r, mu, TransmittanceSteps);
                for (int c = 0; c < 3; c++) Transmittance[(y * TransmittanceWidth + x) * 3 + c] = (float)t[c];
            }
        });
        Parallel.For(0, MultiSize, share, y =>
        {
            double r = medium.GroundRadius + Math.Clamp((double)y / (MultiSize - 1), 1e-4, 1 - 1e-4) * (medium.TopRadius - medium.GroundRadius);
            for (int x = 0; x < MultiSize; x++)
            {
                var psi = ScatteredOrders(r, 2.0 * x / (MultiSize - 1) - 1);
                for (int c = 0; c < 3; c++) MultiScatter[(y * MultiSize + x) * 3 + c] = (float)psi[c];
            }
        });
        Parallel.For(0, IrradianceWidth, share, x =>
        {
            var e = SkyIrradiance(2.0 * x / (IrradianceWidth - 1) - 1);
            for (int c = 0; c < 3; c++) Irradiance[x * 3 + c] = (float)e[c];
        });
    }

    internal static double[] IntegrateTransmittance(AtmosphereMedium m, double r, double mu, int steps)
    {
        double length = m.DistanceToTop(r, mu), dt = length / steps, low = m.LowSun(r, mu); var depth = new double[3];
        for (int i = 0; i < steps; i++)
        {
            double t = (i + .5) * dt, altitude = Math.Sqrt(r * r + t * t + 2 * r * mu * t) - m.GroundRadius;
            for (int c = 0; c < 3; c++) depth[c] += (m.Extinct(c, altitude) + (low - 1) * m.Rayleigh[c] * m.RayleighDensity(altitude)) * dt;
        }
        return [Math.Exp(-depth[0]), Math.Exp(-depth[1]), Math.Exp(-depth[2])];
    }

    internal (double U, double V) ToTransmittanceUv(double r, double mu)
    {
        double rho = Math.Sqrt(Math.Max(0, r * r - Medium.GroundRadius * Medium.GroundRadius)), d = Medium.DistanceToTop(r, mu);
        double min = Medium.TopRadius - r, max = rho + _horizon;
        return (Math.Clamp((d - min) / (max - min), 0, 1), rho / _horizon);
    }
    internal (double R, double Mu) FromTransmittanceUv(double u, double v)
    {
        double rho = v * _horizon, r = Math.Sqrt(rho * rho + Medium.GroundRadius * Medium.GroundRadius);
        double min = Medium.TopRadius - r, max = rho + _horizon, d = min + u * (max - min);
        return (r, d <= 0 ? 1 : Math.Clamp((_horizon * _horizon - rho * rho - d * d) / (2 * r * d), -1, 1));
    }

    /// <summary>Fraction of sunlight reaching radius r when the sun's zenith cosine is mu; zero below the horizon.</summary>
    internal void SunTransmittance(double r, double mu, Span<double> result)
    {
        r = Math.Clamp(r, Medium.GroundRadius, Medium.TopRadius);
        if (!double.IsPositiveInfinity(Medium.DistanceToGround(r, mu)) && r > Medium.GroundRadius * (1 + 1e-9) || r <= Medium.GroundRadius * (1 + 1e-9) && mu < 0) { result.Clear(); return; }
        var (u, v) = ToTransmittanceUv(r, mu); Sample(Transmittance, TransmittanceWidth, TransmittanceHeight, u, v, result);
    }
    private static void Sample(float[] table, int width, int height, double u, double v, Span<double> result)
    {
        double x = u * (width - 1), y = v * (height - 1); int x0 = Math.Clamp((int)x, 0, width - 1), y0 = Math.Clamp((int)y, 0, height - 1), x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
        double fx = x - x0, fy = y - y0;
        for (int c = 0; c < 3; c++)
            result[c] = (table[(y0 * width + x0) * 3 + c] * (1 - fx) + table[(y0 * width + x1) * 3 + c] * fx) * (1 - fy) + (table[(y1 * width + x0) * 3 + c] * (1 - fx) + table[(y1 * width + x1) * 3 + c] * fx) * fy;
    }

    // Marches one ray, accumulating light scattered towards the start.
    private void March(double r, double mu, double sunMu, double sunCosAngle, int steps, bool phased, double[] light, double[] unit, double[] through)
    {
        var m = Medium; double ground = m.DistanceToGround(r, mu), length = Math.Min(ground, m.DistanceToTop(r, mu)), previous = 0; Span<double> sun = stackalloc double[3], psi = stackalloc double[3];
        double cos = sunCosAngle, g = m.Anisotropy;
        double rayleigh = phased ? 3.0 / 16 * (1 + cos * cos) : .25, mie = phased ? .25 * (m.Evenness + (1 - m.Evenness) * (1 - g * g) / Math.Pow(Math.Max(1e-4, 1 + g * g - 2 * g * cos), 1.5)) : .25;
        for (int c = 0; c < 3; c++) { light[c] = unit[c] = 0; through[c] = 1; }
        for (int i = 0; i < steps; i++)
        {
            double end = length * Math.Pow((i + 1.0) / steps, 1.5), dt = end - previous, t = (previous + end) / 2; previous = end;
            double radius = Math.Sqrt(r * r + t * t + 2 * r * mu * t), altitude = radius - m.GroundRadius, localSun = Math.Clamp((r * sunMu + t * cos) / radius, -1, 1);
            SunTransmittance(radius, localSun, sun); psi.Clear();
            if (phased) Sample(MultiScatter, MultiSize, MultiSize, localSun * .5 + .5, altitude / (m.TopRadius - m.GroundRadius), psi);
            for (int c = 0; c < 3; c++)
            {
                double sr = m.Rayleigh[c] * m.RayleighDensity(altitude), sm = m.MieScatter[c] * m.MieDensity(altitude), extinct = Math.Max(1e-9, m.Extinct(c, altitude)), step = Math.Exp(-extinct * dt);
                double weight = through[c] * (1 - step) / extinct;
                light[c] += weight * ((sr * rayleigh + sm * mie) * sun[c] + (sr + sm) * psi[c]); unit[c] += weight * (sr + sm); through[c] *= step;
            }
        }
        if (phased || double.IsPositiveInfinity(ground)) return;
        double groundSun = (r * sunMu + length * cos) / m.GroundRadius; SunTransmittance(m.GroundRadius, groundSun, sun);
        for (int c = 0; c < 3; c++) light[c] += through[c] * sun[c] * Math.Max(0, groundSun) * m.GroundAlbedo;
    }

    // Second-order light from every direction, summed over all further orders as a geometric series.
    private double[] ScatteredOrders(double r, double sunMu)
    {
        double[] light = new double[3], unit = new double[3], through = new double[3], second = new double[3], transfer = new double[3];
        double sunSin = Math.Sqrt(Math.Max(0, 1 - sunMu * sunMu));
        for (int i = 0; i < Directions; i++)
        {
            double mu = 1 - 2 * (i + .5) / Directions, phi = i * 2.399963229728653, sin = Math.Sqrt(1 - mu * mu);
            March(r, mu, sunMu, mu * sunMu + sin * Math.Cos(phi) * sunSin, ScatterSteps, false, light, unit, through);
            for (int c = 0; c < 3; c++) { second[c] += light[c] / Directions; transfer[c] += unit[c] / Directions; }
        }
        for (int c = 0; c < 3; c++) second[c] /= 1 - Math.Min(.98, transfer[c]);
        return second;
    }

    private double[] SkyIrradiance(double sunMu)
    {
        double[] light = new double[3], unit = new double[3], through = new double[3], sum = new double[3]; const int count = 48;
        double sunSin = Math.Sqrt(Math.Max(0, 1 - sunMu * sunMu)), r = Medium.GroundRadius * (1 + 1e-7);
        for (int i = 0; i < count; i++)
        {
            double mu = Math.Sqrt((i + .5) / count), phi = i * 2.399963229728653, sin = Math.Sqrt(1 - mu * mu);   // cosine weighted
            March(r, mu, sunMu, mu * sunMu + sin * Math.Cos(phi) * sunSin, ScatterSteps, true, light, unit, through);
            for (int c = 0; c < 3; c++) sum[c] += light[c] / count;
        }
        return sum;
    }

    /// <summary>Radiance of the sky straight up from the ground, for fading stars and choosing exposure on the CPU.</summary>
    internal double ZenithLuminance(double altitudeKm, double sunMu)
    {
        double[] light = new double[3], unit = new double[3], through = new double[3];
        March(Medium.GroundRadius + Math.Clamp(altitudeKm, .001, Medium.TopRadius - Medium.GroundRadius), 1, sunMu, sunMu, ScatterSteps, true, light, unit, through);
        return light[0] * .2126 + light[1] * .7152 + light[2] * .0722;
    }
}
