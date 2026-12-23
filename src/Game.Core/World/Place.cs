using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>A named spot on a body, from the <c>places</c> category: mission targets, map labels and the
/// heart of local biomes.</summary>
/// <param name="Longitude">Geographic, east positive; see <see cref="Geography"/>.</param>
/// <param name="Radius">Metres of ground the name covers.</param>
/// <param name="Kind">site, sea, plain, range, peak, crater, canyon or region; for choosing a map symbol.</param>
public sealed record Place(string Id, string Name, string Body, double Latitude, double Longitude, double Radius, string Kind, string Description = "")
{
    public Vec3d BodyFixedDirection => Geography.Direction(Latitude, Longitude);

    /// <summary>Metres along the ground from the middle of the place.</summary>
    public double DistanceFrom(CelestialBody body, in Vec3d bodyFixedDirection)
    {
        Vec3d here = BodyFixedDirection, there = bodyFixedDirection.Normalized();
        return Math.Atan2(Vec3d.Cross(here, there).Length, Vec3d.Dot(here, there)) * body.Radius;
    }
    public bool Contains(CelestialBody body, in Vec3d bodyFixedDirection) => DistanceFrom(body, bodyFixedDirection) <= Radius;

    /// <summary>The named places of a body. A world that has melted all over has none left.</summary>
    public static IReadOnlyList<Place> On(ContentDatabase content, CelestialBody body) =>
        body.Remade ? [] : content.All<Place>("places").Where(p => p.Body == body.Name).ToArray();

    /// <summary>The smallest named place covering a direction, for "you are here".</summary>
    public static Place? At(ContentDatabase content, CelestialBody body, Vec3d bodyFixedDirection) =>
        On(content, body).Where(p => p.Contains(body, bodyFixedDirection)).OrderBy(p => p.Radius).ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
}
