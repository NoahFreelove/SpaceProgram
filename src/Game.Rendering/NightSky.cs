using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;

namespace Game.Rendering;

/// <summary>How a galaxy looks, and where it is. Lengths in light years, angles in radians, the rest in shares of its radius; world axes.</summary>
/// <param name="Zero">Direction in the disc from which angles are counted; stands at a right angle to <paramref name="Axis"/>.</param>
public sealed record GalaxyLook(string Id, bool Elliptical, Vec3d Middle, Vec3d Axis, Vec3d Zero, double Radius, int Arms, double Winding, double Bar, double Bulge, double Dust, double Thickness, double Flatness, Vector3 Young, Vector3 Old)
{
    /// <summary>A place or a direction in its own axes: angle 0, the pole, and what is left.</summary>
    internal Vec3d Turned(in Vec3d v) => new(Vec3d.Dot(v, Zero), Vec3d.Dot(v, Axis), Vec3d.Dot(v, Vec3d.Cross(Zero, Axis)));
    /// <summary>Stars in a volume, next to those in the neighbourhood of the Sun. The smooth part of what galaxy.glsl draws.</summary>
    internal double Crowd(in Vec3d place)
    {
        Vec3d p = Turned(place - Middle) / Radius; double r = Math.Sqrt(p.X * p.X + p.Z * p.Z), core = Math.Sqrt(r * r + p.Y * p.Y / (Flatness * Flatness));
        double ball = 1 / Math.Pow(1 + Math.Pow(core / (Elliptical ? .12 : Math.Max(.01, Bulge * .42)), 2), 1.6) * 40, thick = Thickness * (.75 + .9 * r);
        return ball + (Elliptical || r > 1.1 ? 0 : 5.2 * Math.Exp(-r * 3.3) * Math.Exp(-Math.Abs(p.Y) / thick));
    }
}

/// <summary>Another system near enough to be a star of its own.</summary>
public readonly record struct SkyStar(Vec3d Way, double Magnitude, double Kelvin);

/// <summary>What there is to see from a system beyond its own worlds. Make one and keep it: a new one makes the renderer paint the sky again.</summary>
/// <param name="Place">Of the system, in light years among the galaxies.</param>
/// <param name="Usual">The system has the sky the game was made with, painted by hand; the galaxies show when the view is pulled far out.</param>
public sealed class NightSky(IReadOnlyList<GalaxyLook> galaxies, Vec3d place, bool usual, IReadOnlyList<SkyStar>? stars = null)
{
    public const double LightYear = 9.4607304725808e15;
    public IReadOnlyList<GalaxyLook> Galaxies => galaxies;
    public Vec3d Place => place;
    public bool Usual => usual;
    public IReadOnlyList<SkyStar> Stars => stars ?? [];
    /// <summary>Stars round about, next to the neighbourhood of the Sun.</summary>
    internal double Crowd(in Vec3d at) { double sum = 0; foreach (var g in galaxies) if ((at - g.Middle).Length < g.Radius * 3) sum += g.Crowd(at); return sum; }
}
