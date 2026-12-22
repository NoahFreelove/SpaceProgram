using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;

namespace Game.Core.Campaigns;

/// <summary>Where a measurement was taken, in the coarse terms science cares about.</summary>
public static class Situations
{
    public const string Landed = "landed", LowAir = "lowAir", HighAir = "highAir", LowSpace = "lowSpace", HighSpace = "highSpace";
    public static readonly string[] All = [Landed, LowAir, HighAir, LowSpace, HighSpace];

    public static string Of(FlightTelemetry t, CelestialBody body)
    {
        if (t.Mode == VesselMode.Landed) return Landed;
        double top = body.AtmosphereTopRadius > body.Radius ? body.AtmosphereTopRadius - body.Radius : 0;
        return t.AltitudeDatum < top / 4 ? LowAir : t.AltitudeDatum < top ? HighAir : t.AltitudeDatum < top + body.Radius * .4 ? LowSpace : HighSpace;
    }
    /// <summary>Worth of the place, before the body's own multiplier.</summary>
    public static double Value(string situation) => situation switch { Landed => 1, LowAir => .6, HighAir => .9, LowSpace => 1, _ => 1.4 };
    public static string Phrase(string situation, string body) => situation switch
    { Landed => $"on the ground at {body}", LowAir => $"in the lower air of {body}", HighAir => $"in the upper air of {body}", LowSpace => $"in low space over {body}", _ => $"high above {body}" };

    /// <summary>The kind of ground low down, the broad region from above, nothing in particular from far away.
    /// Both are kept, so that content may ask for either.</summary>
    internal static (string Biome, string Region) Where(ContentDatabase content, CelestialBody body, string situation, double latitude, double longitude)
    {
        if (situation == HighSpace) return (Everywhere, Everywhere);
        var here = Biomes.On(content, body).Count == 0 ? new("", Surface, Surface) : Biomes.At(content, body, latitude, longitude);
        return (situation is Landed or LowAir ? here.Name : here.Region, here.Region);
    }
    internal const string Everywhere = "Everywhere", Surface = "Surface";
}
