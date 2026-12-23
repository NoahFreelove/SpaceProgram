using System;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Vehicles;
using Game.Core.World;

namespace Game.Core.Flight;

/// <summary>Turns what somebody chose into a place, a time and a motion. No randomness: the same choice gives the same flight.</summary>
public static class StartPlan
{
    /// <summary>Size of the pad that is put up on another world, and how far the ground is levelled around it.</summary>
    public const double PadRadius = 13, PadBlend = 22;

    /// <summary>Fills in whatever was left open. The spot is only the one that was asked for if a craft can stand there.</summary>
    public static (FlightStart Start, StartSpot? Spot) Settle(ContentDatabase content, WorldDefinition world, StarSystem system, FlightStart asked)
    {
        ArgumentNullException.ThrowIfNull(asked); ArgumentNullException.ThrowIfNull(world); var body = system[asked.Body];
        if (!FlightStart.Allows(body, asked.Way)) throw new InvalidOperationException(body.IsBarycentre ? $"There is nothing at {body.Name} but the middle between two others." : $"{body.Name} has no ground.");
        if (asked.Way == StartWay.Orbit)
            return (asked with { Altitude = Math.Clamp(asked.Altitude ?? FlightStart.LowestAltitude(body), FlightStart.LowestAltitude(body), FlightStart.HighestAltitude(body)), Latitude = null, Longitude = null, FieldPad = null }, null);
        if (asked is { Way: StartWay.Pad, HasSpot: false } && Site(world, body.Name) is { } real) return (asked.At(real.Latitude, real.Longitude) with { FieldPad = null }, new(real.Latitude, real.Longitude, 0, 0, SpotTrouble.None));
        if (asked.Way == StartWay.Pad && asked.HasSpot && world.LaunchSites.Any(s => s.Body == body.Name && s.Latitude == asked.Latitude && s.Longitude == asked.Longitude))
            return (asked with { FieldPad = null }, new(asked.Latitude!.Value, asked.Longitude!.Value, 0, 0, SpotTrouble.None));
        var spot = asked.HasSpot ? StartSpots.Near(body, asked.Latitude!.Value, asked.Longitude!.Value) : StartSpots.Default(content, body);
        var start = asked.At(spot.Latitude, spot.Longitude);
        return (start with { FieldPad = asked.Way == StartWay.Pad ? new(FieldPad, Named(content, body, spot), body.Name, spot.Latitude, spot.Longitude) : null }, spot);
    }
    private const string FieldPad = "field-pad";
    /// <summary>Whether a launch site is the small pad that was put up for one flight, and not a place with buildings.</summary>
    public static bool IsFieldPad(LaunchSite site) => site.Id == FieldPad;
    /// <summary>The system a new game plays in, for whoever has not chosen one.</summary>
    public static WorldDefinition Home(ContentDatabase content) => content.Get<WorldDefinition>("systems", CoreRules.HomeSystem);
    /// <summary>What it takes from the ground into a low orbit, m/s, flying east.</summary>
    public static double WayUp(CelestialBody body) => TransferEstimates.Ascent(body);
    public static LaunchSite? Site(WorldDefinition world, string body) => world.LaunchSites.FirstOrDefault(s => s.Body == body);
    private static string Named(ContentDatabase content, CelestialBody body, StartSpot spot) => Place.At(content, body, spot.Direction)?.Name ?? body.Name;

    /// <summary>The same system with the ground levelled under the pad, as the plateaus of a system file do it.</summary>
    internal static WorldDefinition Level(WorldDefinition world, StarSystem system, FlightStart start)
    {
        if (start.FieldPad is not { } pad) return world;
        var body = system[pad.Body]; var root = (JsonObject)world.Root.DeepClone();
        if (Find(root, pad.Body)?["terrain"]?["shape"] is not JsonObject shape) return world;   // plain old ground has no plateaus; the pad stands on what there is
        var direction = pad.BodyFixedDirection; var plateaus = shape["plateaus"] as JsonArray; if (plateaus is null) shape["plateaus"] = plateaus = [];
        if (plateaus.Count >= 64) return world;
        plateaus.Add(new JsonObject { ["direction"] = new JsonArray(direction.X, direction.Y, direction.Z), ["radiusMeters"] = PadRadius, ["blendMeters"] = PadBlend, ["heightMeters"] = body.SurfaceRadiusAt(direction) - body.Radius });
        return world with { Root = root };
    }
    private static JsonObject? Find(JsonObject body, string name) => (string?)body["name"] == name ? body
        : (body["children"] as JsonArray)?.OfType<JsonObject>().Select(c => Find(c, name)).FirstOrDefault(c => c is not null);

    // ---- time of day -----------------------------------------------------

    /// <summary>How high the star stands over a spot, in degrees.</summary>
    public static double SunHeight(CelestialBody body, in Vec3d direction, double time)
    {
        var star = FlightStart.SunOf(body, time); if (star == body) return 90;
        Vec3d up = body.Rotation?.ToParentRelative(direction, time) ?? direction, sun = (star.AbsolutePosition(time) - body.AbsolutePosition(time)).Normalized();
        return Math.Asin(Math.Clamp(Vec3d.Dot(up, sun), -1, 1)) * 180 / Math.PI;
    }

    /// <summary>The first time at or after zero at which the star stands as asked, or as nearly so as it does there within a day.</summary>
    public static double TimeFor(CelestialBody body, in Vec3d direction, StartHour hour)
    {
        if (body.Rotation is not { } spin || FlightStart.IsStar(body)) return 0;
        if (hour == StartHour.Daylight && SunHeight(body, direction, 0) >= 12) return 0;
        var planet = body; while (!planet.Parent!.IsCentre) planet = planet.Parent!;
        // A day as the sun counts it, which goes round once a year more or less often than the stars do.
        double turns = 1 / spin.SiderealPeriodSeconds - (planet.Orbit is { IsHyperbolic: false } o ? 1 / o.Period : 0), day = Math.Min(Math.Abs(1 / turns), 4 * Math.Abs(spin.SiderealPeriodSeconds));
        const int steps = 288; double best = 0, found = double.NegativeInfinity, before = SunHeight(body, direction, -day / steps);
        for (int i = 0; i <= steps; i++)
        {
            double t = day * i / steps, height = SunHeight(body, direction, t); bool rising = height > before; before = height;
            // Daylight does not wait longer than it must: the sun need only be high enough to see by.
            if (hour == StartHour.Daylight && height >= 24) return t;
            double score = hour switch
            {
                StartHour.Daylight => height, StartHour.Dawn => -Math.Abs(height - 5) + (rising ? 0 : -60),
                StartHour.Dusk => -Math.Abs(height - 5) + (rising ? -60 : 0), StartHour.Noon => height, _ => -height,
            };
            if (score > found + 1e-9) (best, found) = (t, score);
        }
        return best;
    }

    // ---- in orbit ----------------------------------------------------------

    /// <summary>A round orbit that starts over the sunny side, an eighth of a turn before noon.</summary>
    internal static OrbitalElements Orbit(CelestialBody body, FlightStart start, double time)
    {
        double radius = body.Radius + start.Altitude!.Value, tilt = start.Inclination * Math.PI / 180;
        OrbitalElements At(double node) => new(radius, 0, tilt, node, 0, 0, time, body.GravitationalParameter);
        if (FlightStart.IsStar(body)) return At(0);
        Vec3d sun = FlightStart.SunOf(body, time).AbsolutePosition(time) - body.AbsolutePosition(time); var first = OrbitalMechanics.ToStateVectors(At(0) with { Inclination = 0 }, time);
        double noon = Math.Atan2(Vec3d.Dot(sun, first.Velocity.Normalized()), Vec3d.Dot(sun, first.Position.Normalized()));
        return At(OrbitalMechanics.Wrap2Pi(noon - Math.PI / 4));
    }

    // ---- coming down -------------------------------------------------------

    /// <summary>Seconds of falling before the ground arrives if nobody does anything.</summary>
    private const double Fall = 60, FallInAir = 45;
    /// <summary>Hardest push of the air at the start: about what an ordinary climb goes through, a parachute's worth of slack below what breaks.</summary>
    private const double GentleAir = 3000;

    /// <summary>Height above the ground and speed at which a landing begins to be interesting.</summary>
    /// <param name="Down">Metres per second towards the ground.</param>
    /// <param name="Along">Metres per second over the ground.</param>
    /// <param name="Drift">Metres over the ground that a craft covers before it arrives, if nobody does anything.</param>
    public readonly record struct Approach(double Height, double Down, double Along, double Drift);

    public static Approach ApproachTo(CelestialBody body, double groundHeight, double massKg, double dragArea)
    {
        double radius = body.Radius + groundHeight, gravity = body.GravitationalParameter / (radius * radius); var air = body.Atmosphere;
        double Density(double height) => air is { } a && groundHeight + height < a.TopAltitude ? a.DensityAt(Math.Max(0, groundHeight + height)) : 0;
        (double Down, double Along) Speed(double height)
        {
            // Eight seconds of falling already done, and as much speed to be rid of sideways; in air, a steady fall instead.
            double thickness = Density(height); if (thickness <= 1e-6) return (gravity * 8, gravity * 8);
            double steady = Math.Sqrt(2 * massKg * gravity / (thickness * Math.Max(.1, dragArea))), down = Math.Min(Math.Min(.8 * steady, gravity * 12), Math.Sqrt(2 * GentleAir / thickness)); return (down, down * .3);
        }
        Approach found = default; double enough = air is null ? Fall : FallInAir, most = air is { } top ? Math.Max(2000, top.TopAltitude * .7) : body.SoiRadius * .1;
        for (double height = 400; ; height *= 1.06)
        {
            var (down, along) = Speed(height); double z = height, v = down, u = along, t = 0, x = 0; const double dt = .1;
            while (z > 0 && t < enough * 2) { double drag = Density(z) * dragArea * Math.Sqrt(v * v + u * u) / (2 * massKg); v += (gravity - drag * v) * dt; u -= drag * u * dt; z -= v * dt; x += u * dt; t += dt; }
            found = new(height, down, along, x); if (t >= enough || height > most) return found;
        }
    }

    /// <summary>Position and velocity around the world for a craft that would come down near the spot.</summary>
    internal static OrbitalState Descent(CelestialBody body, FlightStart start, CraftLoadout loadout, double time)
    {
        Vec3d spot = Geography.Direction(start.Latitude!.Value, start.Longitude!.Value); double ground = body.SurfaceRadiusAt(spot);
        var way = ApproachTo(body, ground - body.Radius, loadout.MassKg, loadout.DragArea);
        // Flying east, and starting so far west that braking on the way leaves the craft about over the spot.
        Vec3d east = Vec3d.Cross(Vec3d.UnitY, spot); east = east.LengthSquared > 1e-9 ? east.Normalized() : Vec3d.UnitX; double lead = way.Drift * .7 / body.Radius;
        Vec3d here = (spot * Math.Cos(lead) - east * Math.Sin(lead)).Normalized(), along = (east * Math.Cos(lead) + spot * Math.Sin(lead)).Normalized();
        Vec3d Turned(in Vec3d fixedToBody) => body.Rotation?.ToParentRelative(fixedToBody, time) ?? fixedToBody;
        double height = Math.Max(ground, body.SurfaceRadiusAt(here)) + way.Height; Vec3d position = Turned(here) * height;
        return new(position, (body.Rotation?.SurfaceVelocityAt(position) ?? Vec3d.Zero) + Turned(along) * way.Along - Turned(here) * way.Down);
    }
}
