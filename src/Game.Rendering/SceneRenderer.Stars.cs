using System;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>Suns: a point of light from afar, a glow in between, a place close by.</summary>
public sealed partial class SceneRenderer
{
    private static readonly StarAppearance OrdinaryStar = new();
    /// <summary>Radiance of the middle of a star's disc as it is seen from the worlds round it. Real ones differ by far more, but a red dwarf ought to look
    /// red and not white, and all of them are far beyond what a display can show.</summary>
    internal static double DiscOf(double kelvin) => Math.Clamp(SunDisc * Math.Pow(kelvin / 5800, 6), 2.2, 1.6 * SunDisc);
    /// <summary>The same for a star that is only a point, where all of its light is in a pixel or two.</summary>
    private static double PointOf(double kelvin) => Math.Clamp(SunDisc * Math.Pow(kelvin / 5800, 2), 24, 1.6 * SunDisc);
    /// <summary>The same where the disc fills much of the view and is looked at as a place: about as bright as sunlit ground.</summary>
    private static double CloseDisc(double kelvin) => Math.Min(DiscOf(kelvin), .008 * SunDisc);
    /// <summary>Colour of a star's surface by temperature where it fills the view. A disc that is only bright is white to the eye, so its own colour is brought out,
    /// far more than an eye would see it.</summary>
    private static readonly (float Kelvin, Vector3 Color)[] Surfaces =
    [
        (2600, new(1, .035f, .004f)), (3100, new(1, .070f, .008f)), (4000, new(1, .26f, .045f)), (4500, new(1, .37f, .07f)), (5200, new(1, .46f, .11f)), (5800, new(1, .54f, .15f)),
        (6100, new(1, .80f, .52f)), (6400, new(.88f, .92f, 1)), (7500, new(.66f, .79f, 1)), (11000, new(.42f, .60f, 1)), (30000, new(.29f, .46f, 1)),
    ];
    internal static Vector3 SurfaceOf(float kelvin)
    {
        for (int i = 1; i < Surfaces.Length; i++) if (kelvin < Surfaces[i].Kelvin) { var (low, from) = Surfaces[i - 1]; var (high, to) = Surfaces[i]; return Vector3.Lerp(from, to, Math.Max(0, (kelvin - low) / (high - low))); }
        return Surfaces[^1].Color;
    }
    /// <summary>A star never gets smaller than this many pixels across the radius. Below that it gets dimmer instead, and more slowly than in nature, or none could be found on the map.</summary>
    private const double SmallestStar = 1.4, Fading = .62;
    /// <summary>Height of the picture in flight, as an angle. What counts as close is how much of the picture a star takes up.</summary>
    private const double UsualField = 50 * Math.PI / 180;

    /// <summary>How far the picture may be brightened in front of a star. A bright red turns orange on a screen, so a red star close by is shown darker, as a glow and not as a glare.</summary>
    /// <param name="size">Its angle, as it would be in the usual picture.</param>
    private static float CeilingAt(double disc, double size, float ruddy)
    {
        double t = Math.Clamp(Math.Log(size / .008) / Math.Log(.30 / .008), 0, 1); t = t * t * (3 - 2 * t); return (float)Math.Exp(Math.Log(8) + (Math.Log(.75 / disc) - Math.Log(8)) * t * ruddy);
    }
    private float _starCeiling = float.MaxValue;

    /// <summary>How large a star is drawn, as an angle, and how bright. Both change smoothly with distance, whatever becomes visible on the way.</summary>
    internal static (double Angle, double Disc, double Close) StarAt(double angle, double pixel, double field, double kelvin)
    {
        double wide = angle / pixel, shown = Math.Max(wide, SmallestStar), whole = DiscOf(kelvin), least = CloseDisc(kelvin), size = angle * UsualField / field;
        // Up close the disc fills the view, so it is shown as bright as a surface can usefully be, and a little brighter when there is nothing else to see.
        double near = Math.Min(whole, Math.Max(least, whole * Math.Pow(.03 / Math.Max(1e-12, size), 2)));
        double t = Math.Clamp(Math.Log(shown / SmallestStar) / Math.Log(12), 0, 1); t = t * t * (3 - 2 * t);
        double filling = Math.Clamp((size - .45) / .75, 0, 1), close = size > .45 ? 1 : Math.Clamp(Math.Log(whole / near) / Math.Log(whole / Math.Min(whole * .999, least)), 0, 1);
        near *= 1 + (Math.Min(whole, 2.6 * least) / least - 1) * filling * filling * (3 - 2 * filling);
        return (shown * pixel, Math.Exp(Math.Log(PointOf(kelvin)) * (1 - t) + Math.Log(near) * t) * Math.Pow(Math.Min(1, wide / shown), Fading), close);
    }

    /// <summary>Least radiance of a disc that is looked at through air.</summary>
    private const double ThroughAir = 15;

    /// <summary>How much darker than in space the picture stays with a large red sun low in the air.</summary>
    private const double LowSun = .15;

    private void DrawStar(in Vec3d position, double radius, PlanetAppearance? look)
    {
        Vec3d to = position - _view.Camera.WorldPosition; double distance = to.Length; if (distance <= radius * 1.0001) return;
        var kind = look?.Star ?? OrdinaryStar; var glow = look?.Star is { } star ? star.Light : Color(look?.Glow ?? [1, .96f, .90f]); float peak = Math.Max(glow.X, Math.Max(glow.Y, glow.Z)); if (peak > 0) glow /= peak; else glow = Vector3.One;
        var (shown, disc, close) = StarAt(Math.Asin(radius / distance), _frame.Quality.W, _view.Camera.VerticalFovRadians, kind.Temperature); float angle = (float)shown, extent = Math.Min(9, 1.35f / angle), near = _frame.Forward.W; double ceiling = CeilingAt(disc, radius / distance * UsualField / _view.Camera.VerticalFovRadians, kind.Ruddy);
        // Seen from the ground a large red sun has a bright sky to stand out against.
        if (_host is { } host && host.Look.Atmosphere is { } air)
        {
            double thick = Math.Exp(-Math.Max(0, host.Altitude) / air.ScaleHeightMeters), size = radius / distance; disc = Math.Max(disc, disc + (ThroughAir - disc) * thick);
            // And the eye gets used to the bright sky round it, as long as the sun is up and in the picture. Without that it would be bleached to a pale yellow.
            Vec3d up = (_view.Camera.WorldPosition - host.Instance.Position).Normalized(), sun = to / distance; double risen = Math.Clamp(Vec3d.Dot(up, sun) / size * .5 + .5, 0, 1);
            double seen = Math.Clamp((_view.Camera.VerticalFovRadians * 1.1 - Math.Acos(Math.Clamp(Vec3d.Dot(sun, _view.Camera.WorldOrientation.Rotate(-Vec3d.UnitZ)), -1, 1))) / (_view.Camera.VerticalFovRadians * .4), 0, 1);
            ceiling *= Math.Pow(LowSun, thick * risen * seen * kind.Ruddy);
        }
        _sun.Set("uStar", new Vector4(CameraRelative.ToRenderDirection(to / distance), angle)); _sun.Set("uExtent", extent); _sun.Set("uTint", glow); _sun.Set("uPlaceTint", SurfaceOf(kind.Temperature)); _sun.Set("uDisc", (float)disc); _sun.Set("uStarDepth", (float)(near / distance)); _sun.Set("uSpin", (float)(_view.TimeSeconds * 2.6e-6 % (2 * Math.PI)));
        _sun.Set("uKind", new Vector4(kind.Spots, kind.Grain, kind.Prominences, kind.Corona)); _sun.Set("uClose", (float)close); _sun.Set("uRuddy", kind.Ruddy); _sun.Set("uHeat", kind.Temperature / 5800); _sun.Set("uSimmer", (float)(_view.TimeSeconds * 4e-7 % 1)); _cloudNoise.Bind(3);
        _starCeiling = Math.Min(_starCeiling, (float)ceiling);
        _sun.Use(); _gl.BindVertexArray(_emptyVao); _gl.DrawArrays(PrimitiveType.TriangleStrip, 0, 4); _drawCalls++;
    }
}
