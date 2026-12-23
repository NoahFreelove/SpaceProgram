using System;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;

namespace Game.Core.World;

/// <summary>How warm it is somewhere on a world with a climate: what is painted green, and which seas carry a craft.</summary>
public static class Climate
{
    /// <summary>The slow noise that makes one place a little warmer than another on the same latitude.</summary>
    /// <param name="scale">Size of dry and wet regions, metres.</param>
    public static TerrainModel Weather(int seed, double scale, double radius) => new(seed + 71, 1, Math.Min(3, scale / radius * .3), 3);

    /// <param name="noon">Where the sun always stands, on a world that never turns away from it.</param>
    /// <param name="above">Metres above the sea.</param>
    /// <param name="ice">Share of a polar cap, 0 to 1.</param>
    /// <returns>Degrees Celsius.</returns>
    public static double Warmth(double equator, double fromEquatorToPole, double lapsePerKilometre, Vec3d? noon, double weather, in Vec3d direction, double above, double ice)
    {
        double polar = direction.Y * direction.Y; polar *= .55 + .45 * polar; if (noon is { } middle) polar = .5 - .5 * Vec3d.Dot(direction, middle);
        return equator + fromEquatorToPole * polar - lapsePerKilometre * Math.Max(0, above) / 1000 + 5 * weather - 40 * ice;
    }

    /// <summary>Whether the sea is frozen over at this place. What is ice in the picture has to bear a craft.</summary>
    public static bool IsFrozen(ContentDatabase content, CelestialBody body, in Vec3d direction)
    {
        if (body.SeaLevelAltitude is null || content.Find("planets", BodyInfo.IdOf(body.Name))?.Json is not JsonObject look || look["ocean"]?["freezesBelow"] is not { } cold || look["climate"] is not JsonObject climate) return false;
        double Number(string name, double usual) => climate[name] is { } n ? (double)n : usual; double equator = Number("equatorCelsius", 29);
        double weather = Weather((int)Number("seed", 1), Number("moistureScale", 300000), body.Radius).HeightAt(direction);
        return Warmth(equator, Number("poleCelsius", -34) - equator, 0, BodyInfo.Noon(body), weather, direction, 0, body.Terrain?.TraitsAt(direction).Ice ?? 0) < (double)cold;
    }
}
