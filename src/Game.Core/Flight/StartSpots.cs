using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.World;

namespace Game.Core.Flight;

/// <summary>What was wrong with the spot that was asked for.</summary>
public enum SpotTrouble { None, Water, Steep }

/// <summary>Ground that a craft can stand on.</summary>
/// <param name="SlopeDegrees">Of the ground under the craft.</param>
/// <param name="MovedMeters">Along the ground from the spot that was asked for; 0 when that one was good.</param>
/// <param name="Trouble">Why it had to move.</param>
/// <param name="Level">False when no good ground was found, and this is only the best of what there is.</param>
public sealed record StartSpot(double Latitude, double Longitude, double SlopeDegrees, double MovedMeters, SpotTrouble Trouble, bool Level = true)
{
    public Vec3d Direction => Geography.Direction(Latitude, Longitude);
}

/// <summary>Finds ground to start from. The same question always has the same answer.</summary>
public static class StartSpots
{
    /// <summary>Steepest ground under a craft, and across the piece of land it stands on. Craft cope with more, but they would
    /// stand askew, and one with narrow feet would fall over.</summary>
    internal const double Steepest = 4.5, SteepestAround = 7;
    /// <summary>Feet stand from three to eight metres apart, and ripples between them count as much as the lie of the land.</summary>
    private static readonly double[] Footprints = [3, 5, 8]; private const double Land = 40;

    public static bool IsWater(CelestialBody body, in Vec3d direction) => body.SeaLevelAltitude is { } sea && body.SurfaceRadiusAt(direction) <= body.Radius + sea;
    public static double Slope(CelestialBody body, Vec3d at) => Footprints.Max(f => World.Ground.SlopeDegrees(body, at, f));

    private static SpotTrouble Problem(CelestialBody body, in Vec3d at, out double slope)
    {
        slope = 0; if (IsWater(body, at)) return SpotTrouble.Water;
        slope = Slope(body, at); return slope > Steepest || World.Ground.SlopeDegrees(body, at, Land) > SteepestAround ? SpotTrouble.Steep : SpotTrouble.None;
    }

    /// <summary>The spot itself if a craft can stand there, or else the nearest ground where it can.</summary>
    public static StartSpot Near(CelestialBody body, double latitude, double longitude)
    {
        ArgumentNullException.ThrowIfNull(body); Vec3d asked = Geography.Direction(latitude, longitude);
        var trouble = Problem(body, asked, out double slope); if (trouble == SpotTrouble.None) return new(latitude, longitude, slope, 0, SpotTrouble.None);
        Vec3d east = Vec3d.Cross(Math.Abs(asked.Y) < .999 ? Vec3d.UnitY : Vec3d.UnitX, asked).Normalized(), north = Vec3d.Cross(asked, east);
        (Vec3d At, double Slope, double Angle)? best = null, good = null;
        // Rings that widen by a quarter each time, so that a far shore is found as surely as the flat ground beside a boulder.
        for (double reach = 15 / body.Radius, turn = 0; reach < Math.PI && good is null; reach *= 1.25, turn += .4)
        {
            int around = reach * body.Radius < 100 ? 8 : 20;
            for (int i = 0; i < around; i++)
            {
                double a = turn + i * 2 * Math.PI / around; Vec3d at = (asked * Math.Cos(reach) + (east * Math.Cos(a) + north * Math.Sin(a)) * Math.Sin(reach)).Normalized();
                var problem = Problem(body, at, out slope); if (problem == SpotTrouble.Water) continue;
                if (problem == SpotTrouble.None && (good is null || slope < good.Value.Slope)) good = (at, slope, reach);
                if (best is null || slope < best.Value.Slope) best = (at, slope, reach);
            }
        }
        if ((good ?? best) is not { } found) return new(latitude, longitude, slope, 0, trouble, false);   // nothing but sea
        var (lat, lon) = Geography.FromDirection(found.At); return new(lat, lon, found.Slope, found.Angle * body.Radius, trouble, good is not null);
    }

    private static readonly string[] Kindest = ["plain", "region", "site", "crater", "canyon", "peak", "range"];

    /// <summary>Where a flight begins when nobody has said: a known plain if there is one, away from the poles.</summary>
    public static StartSpot Default(ContentDatabase content, CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(content); ArgumentNullException.ThrowIfNull(body);
        foreach (var place in Known(content, body).Where(p => Math.Abs(p.Latitude) < 60)) if (Near(body, place.Latitude, place.Longitude) is { Level: true } spot && spot.MovedMeters < place.Radius) return spot;
        return Near(body, 4, 20);
    }

    /// <summary>Known places with ground to stand on, the kindest first.</summary>
    public static IEnumerable<Place> Known(ContentDatabase content, CelestialBody body) => Place.On(content, body).Where(p => p.Kind != "sea")
        .OrderBy(p => Array.IndexOf(Kindest, p.Kind) is >= 0 and var i ? i : Kindest.Length).ThenBy(p => Math.Abs(p.Latitude)).ThenBy(p => p.Id, StringComparer.Ordinal);
}
