using System;
using System.Linq;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.Sim;
using Game.Core.World;

namespace Game.Core.Flight;

/// <summary>The ways a flight in the sandbox can begin.</summary>
public enum StartWay
{
    /// <summary>Circling the world, with nothing left to do but fly.</summary>
    Orbit,
    /// <summary>On the way down, about a minute above the ground.</summary>
    Descent,
    /// <summary>Standing on the ground on its own feet.</summary>
    Ground,
    /// <summary>Held on a launch pad: the real one where there is one, a small one put up for the day elsewhere.</summary>
    Pad,
}

/// <summary>When in the local day a flight begins. Daylight leaves the clock alone if the sun is up already.</summary>
public enum StartHour { Daylight, Dawn, Noon, Dusk, Night }

/// <summary>Where and how a flight in the sandbox begins: any world of any system, any way that world allows.</summary>
/// <param name="System">Id of the star system.</param>
/// <param name="Body">Name of the world in it.</param>
/// <remarks>Everything left out is chosen by <see cref="StartPlan"/>. Saved with the flight, so a new property needs a default that means "as before".</remarks>
public sealed record FlightStart(string System, string Body, StartWay Way)
{
    /// <summary>Metres above the datum; null for a low orbit that suits the world.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Altitude { get; init; }
    /// <summary>Tilt of the orbit in degrees, as the instruments show it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Inclination { get; init; }
    /// <summary>The spot on the ground; null for the one that <see cref="StartSpots.Default"/> picks.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Latitude { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Longitude { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public StartHour Hour { get; init; }
    /// <summary>Name and place of the pad that was put up for this flight; null at a real launch site and for the other ways.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public LaunchSite? FieldPad { get; init; }

    [JsonIgnore] public bool HasSpot => Latitude is not null && Longitude is not null;
    [JsonIgnore] public bool OnTheGround => Way is StartWay.Ground or StartWay.Pad;
    public FlightStart At(double latitude, double longitude) => this with { Latitude = latitude, Longitude = longitude };

    /// <summary>Whether there is ground to stand on. Gas giants and stars have none.</summary>
    public static bool HasGround(CelestialBody body) => body.Terrain is not null;
    public static bool Allows(CelestialBody body, StartWay way) => !body.IsBarycentre && (way == StartWay.Orbit || HasGround(body));

    /// <summary>Whether this is a star. The empty point that two of them go round is none.</summary>
    public static bool IsStar(CelestialBody body) => body.IsCentre && !body.IsBarycentre;
    /// <summary>The star that makes a world's days: the brightest one there, where there are several. The star itself for a star.</summary>
    public static CelestialBody SunOf(CelestialBody body, double time)
    {
        if (IsStar(body)) return body; var root = body; while (root.Parent is { } up) root = up; if (!root.IsBarycentre && !root.Children.Any(c => c.IsCentre)) return root;
        Vec3d here = body.AbsolutePosition(time); CelestialBody best = root; double most = -1; Look(root); return best;
        void Look(CelestialBody at)
        {
            if (IsStar(at) && at.Luminosity / Math.Max(1, (at.AbsolutePosition(time) - here).LengthSquared) is var light && light > most) (best, most) = (at, light);
            foreach (var child in at.Children) if (child.IsCentre) Look(child);
        }
    }

    // ---- in orbit --------------------------------------------------------

    /// <summary>A star is best looked at from further off than a planet.</summary>
    public static double LowestAltitude(CelestialBody body) => IsStar(body) ? body.Radius : TransferEstimates.LowOrbitRadius(body) - body.Radius;
    /// <summary>High enough to see the whole world, and still well inside its pull.</summary>
    public static double HighestAltitude(CelestialBody body)
    {
        double low = LowestAltitude(body), reach = double.IsFinite(body.SoiRadius) ? body.SoiRadius * .5 - body.Radius : body.Radius * 60;
        foreach (var moon in body.Children) if (moon.Orbit is { IsHyperbolic: false } orbit) reach = Math.Min(reach, (orbit.PeriapsisRadius - moon.SoiRadius) * .8 - body.Radius);
        return Math.Max(low * 1.5, Math.Min(reach, body.Radius * 12));
    }
}
