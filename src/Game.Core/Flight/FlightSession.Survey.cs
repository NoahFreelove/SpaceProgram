using System;
using Engine.Core;
using Game.Core.World;

namespace Game.Core.Flight;

/// <summary>Better ground than the craft is heading for.</summary>
/// <param name="Direction">Unit body-fixed direction of the spot.</param>
/// <param name="AwayMeters">From where the craft would come down now.</param>
public sealed record FlatSpot(Vec3d Direction, double Radius, double SlopeDegrees, double AwayMeters);

// The lie of the land below: what a pilot sees out of the window and reads off the landing panel.
public sealed partial class FlightSession
{
    /// <summary>Ground further from the craft than this cannot be judged, metres.</summary>
    public const double GroundSight = 5000;
    /// <summary>Slopes that a lander stands on without a thought, and those from which on it may not, degrees.</summary>
    public const double GentleSlope = 8, SteepSlope = 15;
    private const int SurveyRefresh = 100; private static readonly double[] SurveyRings = [20, 35, 55, 80, 120, 180, 260, 400];
    private FlatSpot? _flat; private long _flatTick = long.MinValue; private FlightCraft? _flatOf;

    /// <summary>The nearest gentle ground round the place where the craft would come down, when that place is too steep. Looked for every two seconds.</summary>
    public FlatSpot? Flatter
    {
        get
        {
            if (Landing is not { Water: false, SlopeDegrees: >= GentleSlope } landing) return null;
            if (_flatOf != Active || Clock.TickCount - _flatTick is < 0 or >= SurveyRefresh) { _flatTick = Clock.TickCount; _flatOf = Active; _flat = FindFlat(landing); }
            return _flat;
        }
    }

    private FlatSpot? FindFlat(LandingReadout landing)
    {
        var body = Vessel.Parent; Vec3d here = Telemetry.Position, site = landing.SiteDirection; double time = Clock.CurrentSeconds; Vec3d eye = body.Rotation?.ToBodyFixed(here, time) ?? here;
        if ((site * landing.SiteRadius - eye).Length > GroundSight) return null;
        foreach (double ring in SurveyRings)
        {
            FlatSpot? best = null;
            for (int i = 0; i < 10; i++)
            {
                double a = (i + ring % 7) * Math.PI / 5; Vec3d at = Beside(site, Math.Cos(a) * ring / landing.SiteRadius, Math.Sin(a) * ring / landing.SiteRadius); if (StartSpots.IsWater(body, at)) continue;
                double most = Math.Min(StartSpots.Steepest, best?.SlopeDegrees ?? 90), slope = StartSpots.Slope(body, at);
                // Nobody comes down to the metre: it has to be level round about as well.
                for (int k = 0; k < 3 && slope < most; k++) slope = Math.Max(slope, StartSpots.Slope(body, Beside(at, Math.Cos(k * Math.PI * 2 / 3) * 6 / landing.SiteRadius, Math.Sin(k * Math.PI * 2 / 3) * 6 / landing.SiteRadius)));
                if (slope < most) best = new(at, body.SurfaceRadiusAt(at), slope, ring);
            }
            if (best is not null) return best;
        }
        return null;
    }

    /// <summary>So many radians east and north of a direction.</summary>
    private static Vec3d Beside(in Vec3d direction, double east, double north)
    {
        Vec3d e = Vec3d.Cross(Math.Abs(direction.Y) < .999999 ? Vec3d.UnitY : Vec3d.UnitX, direction).Normalized(), n = Vec3d.Cross(direction, e);
        return (direction + e * east + n * north).Normalized();
    }

    /// <summary>Slope of the ground beside the place right below the craft, how much higher it is there, and where that is on the map. Null over water and where it is too far away to tell.</summary>
    /// <param name="east">Metres, counted at sea level as on a map.</param>
    internal (double SlopeDegrees, double Rise, double Latitude, double Longitude)? LookAt(double east, double north)
    {
        var body = Vessel.Parent; Vec3d eye = body.Rotation?.ToBodyFixed(Telemetry.Position, Clock.CurrentSeconds) ?? Telemetry.Position, below = eye.Normalized(); if (!(Math.Abs(east) + Math.Abs(north) < 3 * GroundSight)) return null;
        Vec3d at = Beside(below, east / body.Radius, north / body.Radius); double radius = body.SurfaceRadiusAt(at);
        if ((at * radius - eye).Length > GroundSight || StartSpots.IsWater(body, at)) return null;
        var (latitude, longitude) = Geography.FromDirection(at); return (StartSpots.Slope(body, at), radius - body.SurfaceRadiusAt(below), latitude, longitude);
    }
}
