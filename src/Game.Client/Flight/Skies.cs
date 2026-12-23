using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Game.Rendering;

namespace Game.Client.Flight;

/// <summary>What the galaxies and the neighbouring systems look like from each system.</summary>
internal static class Skies
{
    private static readonly List<(ContentDatabase Content, WorldDefinition World, NightSky? Sky)> Known = [];

    /// <summary>The same object each time one comes back to a system, so that its sky is painted once.</summary>
    internal static NightSky? Of(ContentDatabase content, WorldDefinition world)
    {
        foreach (var known in Known) if (ReferenceEquals(known.Content, content) && ReferenceEquals(known.World, world)) return known.Sky;
        var sky = Heavens.Of(content, world) is var (galaxy, place) ? Make(content, galaxy.At(place), place.IsUsual, Heavens.Around(content, world).Select(n => new SkyStar(n.Way, n.Magnitude, Heat(content, n.System))).ToArray()) : null;
        if (Known.Count >= 16) Known.RemoveAt(0); Known.Add((content, world, sky)); return sky;
    }
    internal static NightSky Make(ContentDatabase content, Vec3d place, bool usual, SkyStar[] stars) =>
        new(content.All<Galaxy>("galaxies").OrderBy(g => g.Id, StringComparer.Ordinal).Take(Galaxy.Most).Select(Look).ToArray(), place, usual, stars);

    private static GalaxyLook Look(Galaxy g)
    {
        Vector3 Color(double[]? c, Vector3 otherwise) => (c is { Length: 3 } ? new((float)c[0], (float)c[1], (float)c[2]) : otherwise) * (float)g.Brightness;
        return new(g.Id, g.Kind == "elliptical", g.Middle, g.Axis, g.Zero, g.Radius, g.Arms, g.Winding * Math.PI / 180, g.Bar, g.Bulge, g.Dust, g.Thickness, g.Flatness, Color(g.Young, new(.44f, .62f, 1)), Color(g.Old, new(1, .87f, .68f)));
    }
    /// <summary>Temperature of the brightest sun of a system.</summary>
    private static double Heat(ContentDatabase content, string system) =>
        FlightView.AppearanceOf(content, content.Get<WorldDefinition>("systems", system).Build().Suns.MaxBy(s => s.Luminosity)!).Star?.Temperature ?? 5800;
}
