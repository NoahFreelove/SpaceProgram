using System;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;
using static Game.Core.Content.ContentRules;

namespace Game.Core.World;

/// <summary>A galaxy, from the <c>galaxies</c> category. Only light: nothing in the simulation knows of it. Lengths are in light years,
/// angles in degrees, and all galaxies share the axes of the systems in them.</summary>
/// <param name="Kind">spiral or elliptical.</param>
/// <param name="Radius">From the middle to where the disc ends.</param>
/// <param name="Position">Where its middle is among the galaxies.</param>
/// <param name="Pole">Direction the disc turns about.</param>
/// <param name="Arms">Spiral arms.</param>
/// <param name="Winding">Angle between an arm and a circle; small means tightly wound.</param>
/// <param name="Bar">Half length of the bar in the middle, as a share of the radius; 0 for none.</param>
/// <param name="Bulge">Radius of the bright middle, as a share of the radius.</param>
/// <param name="Dust">Strength of the dark lanes; 1 is like our own.</param>
/// <param name="Thickness">Of the disc, as a share of the radius.</param>
/// <param name="Flatness">Height of the middle, or of all of an elliptical one, against its width.</param>
/// <param name="Young">Colour of the arms.</param>
/// <param name="Old">Colour of the middle.</param>
public sealed record Galaxy(string Id, string Name, string Kind, double Radius, double[] Position, double[] Pole, string Description = "", int Arms = 4, double Winding = 14,
    double Bar = .12, double Bulge = .16, double Dust = 1, double Thickness = .011, double Flatness = .65, double[]? Young = null, double[]? Old = null, double Brightness = 1)
{
    public const string Home = "milky-way";
    public const int Most = 24;
    private const double Farthest = 1e8;

    public Vec3d Middle => new(Position[0], Position[1], Position[2]);
    public Vec3d Axis => new Vec3d(Pole[0], Pole[1], Pole[2]).Normalized();
    /// <summary>Direction of angle 0 in the plane of the disc.</summary>
    public Vec3d Zero => Vec3d.Cross(Vec3d.UnitY, Axis) is { Length: > 1e-6 } across ? across.Normalized() : Vec3d.UnitX;
    /// <summary>A place in it, in light years among the galaxies.</summary>
    public Vec3d At(SkyPlace place)
    {
        double angle = place.Angle * Math.PI / 180; Vec3d zero = Zero;
        return Middle + (zero * Math.Cos(angle) + Vec3d.Cross(zero, Axis) * Math.Sin(angle)) * place.Radius + Axis * place.Height;
    }

    internal static void Check(Galaxy g)
    {
        if (g.Kind is not ("spiral" or "elliptical")) throw new InvalidDataException($"kind is \"{g.Kind}\"; it can be \"spiral\" or \"elliptical\".");
        Range("radius", g.Radius, 100, 1e6); Three("position", g.Position, -Farthest, Farthest); Three("pole", g.Pole, -1e3, 1e3); if (new Vec3d(g.Pole[0], g.Pole[1], g.Pole[2]).Length < 1e-3) throw new InvalidDataException("pole must point somewhere.");
        Range("arms", g.Arms, 1, 8); Range("winding", g.Winding, 4, 60); Range("bar", g.Bar, 0, .6); Range("bulge", g.Bulge, 0, .6); Range("dust", g.Dust, 0, 4); Range("thickness", g.Thickness, .003, .1);
        Range("flatness", g.Flatness, .15, 1); Range("brightness", g.Brightness, 0, 5); if (g.Young is { } young) Three("young", young, 0, 4); if (g.Old is { } old) Three("old", old, 0, 4);
    }
    internal static void CheckPlace(SkyPlace p) { Range("place.radius", p.Radius, 0, Farthest); Range("place.angle", p.Angle, -360, 360); Range("place.height", p.Height, -Farthest, Farthest); }
    private static void Three(string name, double[] v, double least, double most) { if (v is not { Length: 3 }) throw new InvalidDataException($"{name} needs three numbers."); foreach (double x in v) Range(name, x, least, most); }
}

/// <summary>Where a system is: in which galaxy, how far from its middle and above its disc in light years, and in which direction in degrees.
/// It decides what the night sky looks like and nothing else.</summary>
public sealed record SkyPlace(string Galaxy, double Radius, double Angle = 0, double Height = 0)
{
    /// <summary>Where <c>sol</c> is, and every system that does not say.</summary>
    public static readonly SkyPlace Usual = new(World.Galaxy.Home, 26000, -89.52276, 60);
    /// <summary>Near enough to the usual place to have the same sky, but for the nearest stars.</summary>
    public bool IsUsual => Galaxy == Usual.Galaxy && Math.Abs(Radius - Usual.Radius) < 200 && Math.Abs(Height - Usual.Height) < 200 && Math.Abs(Math.IEEERemainder(Angle - Usual.Angle, 360)) < .4;
}

/// <summary>Another system as a star in the sky.</summary>
/// <param name="Way">Unit direction.</param>
/// <param name="Magnitude">As astronomers count: smaller is brighter, 6 can just be seen.</param>
public readonly record struct Neighbour(string System, Vec3d Way, double LightYears, double Magnitude);

/// <summary>What can be seen from a system beyond its own worlds.</summary>
public static class Heavens
{
    public const double LightYear = 9.4607304725808e15;
    /// <summary>How far away a system can still be a star in the sky, in light years.</summary>
    private const double Sight = 3000;

    public static Vec3d PositionOf(ContentDatabase content, WorldDefinition world) => Of(content, world) is var (galaxy, place) ? galaxy.At(place) : Vec3d.Zero;
    /// <summary>The galaxy a system is in, and where; the usual place when it does not say.</summary>
    public static (Galaxy Galaxy, SkyPlace Place)? Of(ContentDatabase content, WorldDefinition world)
    {
        var place = world.Place ?? SkyPlace.Usual; return content.Find("galaxies", place.Galaxy) is null ? null : (content.Get<Galaxy>("galaxies", place.Galaxy), place);
    }

    /// <summary>The other systems nearby, nearest first.</summary>
    public static Neighbour[] Around(ContentDatabase content, WorldDefinition world)
    {
        Vec3d here = PositionOf(content, world); var found = new System.Collections.Generic.List<Neighbour>();
        foreach (var other in content.All<WorldDefinition>("systems"))
        {
            if (other.Id == world.Id || (other.Place ?? SkyPlace.Usual) == (world.Place ?? SkyPlace.Usual)) continue;
            Vec3d to = PositionOf(content, other) - here; double away = to.Length, light = other.Build().Suns.Sum(s => s.Luminosity); if (away > Sight || away < 1e-3 || !(light > 0)) continue;
            // 4.83 is what the Sun has from 32.6 light years away.
            found.Add(new(other.Id, to / away, away, 4.83 - 2.5 * Math.Log10(light) + 5 * Math.Log10(away / 32.6156)));
        }
        return [.. found.OrderBy(n => n.LightYears).ThenBy(n => n.System, StringComparer.Ordinal).Take(200)];
    }
}
