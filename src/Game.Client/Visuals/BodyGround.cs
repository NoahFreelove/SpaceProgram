using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>The simulated ground of one body, frozen for the renderer's background threads, with the plant cover its climate allows.</summary>
internal sealed class BodyGround : IGround
{
    private readonly TerrainModel? _terrain; private readonly Crater[] _craters; private readonly double _radius, _sea; private readonly bool _hasSea;
    private readonly ClimateAppearance? _climate; private readonly WorldDefinition? _world; private readonly string _body;
    private readonly TerrainModel _wet, _weather, _woods; private readonly Vec3d? _noon;

    private BodyGround(CelestialBody body, PlanetAppearance look, WorldDefinition? world, IReadOnlyList<Crater>? craters = null)
    {
        _terrain = body.Terrain; _craters = [.. craters ?? body.Craters]; _radius = body.Radius; _sea = body.SeaLevelAltitude ?? double.NegativeInfinity; _hasSea = body.SeaLevelAltitude is not null; _body = body.Name;
        _world = world is not null && LaunchComplexVisuals.HasSite(world, body.Name) ? world : null; _climate = look.Climate; _noon = _climate is null ? null : Game.Core.World.BodyInfo.Noon(body); int seed = _climate?.Seed ?? 0; double region = (_climate?.MoistureScale ?? 1e5) / _radius;
        _wet = new(seed, 1, Math.Min(3, region), 4); _weather = new(seed + 71, 1, Math.Min(3, region * .3), 3); _woods = new(seed + 311, 1, Math.Min(3, 2900 / _radius), 5);
        Amplitude = (_terrain?.AmplitudeMeters ?? 0) + _craters.Sum(c => c.DepthMeters + c.RimHeightMeters) + (_world is null ? 0 : LaunchComplexVisuals.TerrainOffsetBound);
    }

    public double Amplitude { get; }

    /// <summary>The current ground of a body; <paramref name="known"/> again while nothing has changed. Null for bodies without relief.</summary>
    internal static BodyGround? Of(CelestialBody body, PlanetAppearance look, WorldDefinition? world, BodyGround? known)
    {
        if (body.Terrain is null && body.Craters.Count == 0) return null;
        return known is not null && known.Describes(body) ? known : new(body, look, world);
    }
    /// <summary>The ground as it was before the last hole in it was made.</summary>
    /// <param name="craters">What there is now, or null if the body itself knows.</param>
    internal static BodyGround? Before(CelestialBody body, PlanetAppearance look, WorldDefinition? world, IReadOnlyList<Crater>? craters) => body.Terrain is null ? null : new(body, look, world, craters is null ? null : [.. craters.Take(Math.Max(0, craters.Count - 1))]);
    private bool Describes(CelestialBody body)
    {
        if (_terrain != body.Terrain || _craters.Length != body.Craters.Count || _hasSea != body.SeaLevelAltitude is not null || _hasSea && _sea != body.SeaLevelAltitude || _radius != body.Radius) return false;
        for (int i = 0; i < _craters.Length; i++) if (_craters[i] != body.Craters[i]) return false;
        return true;
    }

    public IReadOnlyList<(Vec3d Direction, double RadiusMeters)>? ChangesSince(IGround earlier)
    {
        if (earlier is not BodyGround old || old._terrain != _terrain || old._radius != _radius || old._sea != _sea) return null;
        return [.. _craters.Except(old._craters).Concat(old._craters.Except(_craters)).Select(c => (c.BodyFixedDirection, c.RadiusMeters))];
    }

    public GroundSample Sample(in Vec3d direction, double smallestMeters)
    {
        var land = _terrain?.TraitsAt(direction, smallestMeters) ?? default; double height = land.Height, scar = 0;
        foreach (ref readonly var crater in _craters.AsSpan()) { double change = CraterProfile.Evaluate(crater, direction, _radius); height += change; scar = Math.Max(scar, Math.Abs(change) / (crater.DepthMeters * .3 + 1)); }
        double wild = 1, planted = 1;
        if (_world is not null) { height += LaunchComplexVisuals.TerrainOffset(_world, _body, direction, _radius); (wild, planted) = LaunchSiteClearing.At(_world, _body, direction, _radius); }
        var ground = new GroundSample(height) { Sand = (float)Math.Max(land.Dunes, Math.Min(1, land.Canyon * 1.6) * .8), Plain = (float)land.Flooded, Cracks = (float)land.Cracks, Volcano = (float)land.Volcano, Wild = (float)wild };
        if (_climate is null) return ground with { Temperature = (float)(20 - 45 * land.Ice) };
        // Where it rains enough, dunes have long been overgrown.
        double warmth = Warmth(direction, Math.Max(height, _sea), land.Ice), rain = Wetness(direction, height), sand = land.Dunes * Step(.56, .40, rain), wet = rain * (1 - Math.Min(1, scar)) * (1 - .8 * sand) * (1 - .35 * Math.Min(1, land.Canyon * 2));
        return ground with { Sand = (float)Math.Max(sand, Math.Min(1, land.Canyon * 1.6) * .8 * Step(.6, .4, rain)), Temperature = (float)warmth, Moisture = (float)wet, Wood = (float)(planted * Woodland(direction, height, warmth, wet, land.Mountains, smallestMeters)) };
    }

    private double Warmth(in Vec3d direction, double height, double ice)
    {
        double polar = direction.Y * direction.Y; polar *= .55 + .45 * polar; if (_noon is { } noon) polar = .5 - .5 * Vec3d.Dot(direction, noon); double above = _hasSea ? height - _sea : height;
        return _climate!.EquatorCelsius + (_climate.PoleCelsius - _climate.EquatorCelsius) * polar - _climate.LapsePerKilometre * Math.Max(0, above) / 1000 + 5 * _weather.HeightAt(direction) - 40 * ice;
    }

    /// <summary>Wet at the equator and in the middle latitudes, dry in the belts between them and towards the poles, and wetter by the sea.</summary>
    private double Wetness(in Vec3d direction, double height)
    {
        double latitude = Math.Asin(Math.Clamp(direction.Y, -1, 1)), above = _hasSea ? height - _sea : height, belts = .17 * Math.Cos(latitude * 6.2);
        // Where the sun never moves, the rain falls along the edge of the light, and the middle of the day is a desert.
        if (_noon is { } noon) { double light = Vec3d.Dot(direction, noon); belts = .30 * Math.Exp(-Math.Pow((light - .04) / .22, 2)) - .50 * Step(.22, .55, light); }
        double coast = _hasSea ? .10 * Math.Exp(-Math.Max(0, above) / 180) : 0;
        return Math.Clamp(.47 + _climate!.MoistureBias + belts + .85 * _wet.HeightAt(direction) + .25 * _weather.HeightAt(-direction) + coast - .035 * Math.Max(0, above - 1500) / 1000, 0, 1);
    }

    /// <summary>Forests with clearings, thinning towards dry ground, the snow line and the beach.</summary>
    private double Woodland(in Vec3d direction, double height, double warmth, double wet, double mountains, double smallest)
    {
        double allowed = Step(.35, .68, wet) * Step(1, 6, warmth) * (_hasSea ? Step(5, 16, height - _sea) : 1) * (1 - .35 * mountains); if (allowed <= 0) return 0;
        // Groves too small for this map average out to the share they cover.
        double clump = _woods.HeightAt(direction), seen = Math.Clamp(2400 / Math.Max(1, smallest) - .5, 0, 1), here = Step(-.10, .10, clump + (allowed - .5) * .6);
        return allowed * (here * seen + Step(-.4, .4, (allowed - .5) * .6) * (1 - seen));
    }
    private static double Step(double from, double to, double x) { double t = Math.Clamp((x - from) / (to - from), 0, 1); return t * t * (3 - 2 * t); }
}

/// <summary>Where the launch site has cleared the land. Local metres: +X east, +Z south, the pad at the origin.</summary>
internal static class LaunchSiteClearing
{
    /// <summary>Paved or built on, with a margin: pad, crawlerway, assembly building, runway, aprons, roads, offices, tanks, dishes.</summary>
    private static readonly (double X0, double Z0, double X1, double Z1)[] Built =
    [
        (-240, -160, 240, 130), (-30, -660, 30, -40), (-125, -875, 125, -625), (-1165, -1125, 965, -1035), (-335, -1040, -105, -885), (60, -900, 80, -100), (-90, -900, -70, -100), (-410, -760, -390, -400),
        (-410, -610, 80, -590), (-410, -465, 80, -445), (-395, -605, -115, -435), (-225, -120, 225, 70), (190, -480, 650, -370), (-480, -455, -365, -305),
    ];
    private const double Margin = 14, Reach = 5000;

    /// <summary>Both 0..1: how wild the ground is, and how much of its natural forest still stands.</summary>
    internal static (double Wild, double Planted) At(WorldDefinition world, string body, in Vec3d direction, double radius)
    {
        double wild = 1, planted = 1;
        foreach (var site in world.LaunchSites.Each())
        {
            if (site.Body != body) continue; Vec3d up = site.BodyFixedDirection, offset = (direction - up) * radius; if (offset.LengthSquared > Reach * Reach) continue;
            if (StartPlan.IsFieldPad(site)) { double away = offset.Length - SitePlan.DeckReach - 9; wild = Math.Min(wild, Math.Clamp(away / 14, 0, 1)); planted = Math.Min(planted, Math.Clamp((away - 20) / 160, 0, 1)); continue; }
            var (east, south) = LaunchComplexVisuals.Horizon(up); var (w, p) = At(Vec3d.Dot(offset, east), Vec3d.Dot(offset, south)); wild = Math.Min(wild, w); planted = Math.Min(planted, p);
        }
        return (wild, planted);
    }
    internal static (double Wild, double Planted) At(double x, double z)
    {
        double nearest = double.PositiveInfinity;
        foreach (var (x0, z0, x1, z1) in Built) { double dx = Math.Max(0, Math.Max(x0 - x, x - x1)), dz = Math.Max(0, Math.Max(z0 - z, z - z1)); nearest = Math.Min(nearest, Math.Sqrt(dx * dx + dz * dz)); }
        return (Math.Clamp(nearest / Margin, 0, 1), Math.Clamp((nearest - 40) / 900, 0, 1));
    }
}
