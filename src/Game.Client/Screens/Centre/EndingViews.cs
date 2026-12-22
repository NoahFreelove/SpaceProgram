using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client.Visuals;

namespace Game.Client.Screens.Centre;

/// <summary>A camera in space: where it is, which way it looks and which way is up. <paramref name="Up"/> is square to <paramref name="Look"/>.</summary>
internal readonly record struct Framing(Vec3d Eye, Vec3d Look, Vec3d Up, double FieldOfView);

/// <summary>The sky as a career has left it, and good places to look at it from.</summary>
/// <remarks>It goes by what is there and not by what the story remembers, so it also holds for an old save, a mod's system or a moon
/// that somebody else has broken. Every view leaves the left of the picture to the words.</remarks>
internal sealed class EndingViews
{
    /// <summary>How far to the right of the middle a subject stands, as a share of half the picture's width.</summary>
    internal const double Aside = .38;
    /// <summary>The same for a ring, and how much of that half it takes up. The brightest of it reaches a tenth further than <see cref="Ring"/>,
    /// and all of it has to fit between the words and the edge.</summary>
    private const double RingAside = .44, RingWidth = .44;
    private readonly StarSystem _system; private readonly SimClock _clock;
    internal CelestialBody Home { get; }
    /// <summary>The largest moon there was, if it still goes round.</summary>
    internal CelestialBody? Moon { get; }
    /// <summary>The largest piece of it, if it does not.</summary>
    internal CelestialBody? Piece { get; }
    internal CelestialBody? Visitor { get; }
    /// <summary>Where most of the rubble around home goes round, metres, or 0.</summary>
    internal double Ring { get; }
    private readonly Vec3d _ringAxis;

    internal EndingViews(StarSystem system, SimClock clock, IEnumerable<DebrisField> fields, string home, string? moon)
    {
        _system = system; _clock = clock; var bodies = system.Bodies; Home = bodies.FirstOrDefault(b => b.Name == home) ?? system.Root;
        var around = bodies.Where(b => b.Parent == Home && b.Radius < Home.Radius && !WorldEventVisuals.IsDark(b)).OrderByDescending(b => b.Radius).ToArray();
        Moon = around.FirstOrDefault(b => b.Name == moon); Visitor = bodies.FirstOrDefault(WorldEventVisuals.IsDark);
        var rubble = fields.Where(f => f.Parent == Home).SelectMany(f => f.Particles).ToArray();
        // Without rubble a moon that is missing was never there, or left whole.
        if (Moon is null) Piece = around.FirstOrDefault();
        if (rubble.Length < 40) return;
        double[] sizes = rubble.Select(p => p.Orbit.SemiMajorAxis).Where(a => a > 0).Order().ToArray(); if (sizes.Length == 0) return;
        Ring = sizes[(int)(sizes.Length * .85)]; var axis = Vec3d.Zero; double time = clock.CurrentSeconds;
        foreach (var p in rubble.Take(60)) { var s = OrbitalMechanics.ToStateVectors(p.Orbit, time); axis += Vec3d.Cross(s.Position, s.Velocity).Normalized(); }
        _ringAxis = axis.Length > 1 ? axis.Normalized() : Vec3d.UnitY;
    }

    /// <summary>Where each view was taken from when it began. Worlds move while one is looked at, and the best place would jump about.</summary>
    private readonly Dictionary<string, (Vec3d From, Vec3d Up, double Height)> _kept = new(StringComparer.Ordinal);
    /// <summary>Chooses places anew. Call when a view begins.</summary>
    internal void Begin() => _kept.Clear();

    private Vec3d At(CelestialBody body) => body.AbsolutePosition(_clock.CurrentSeconds);
    private Vec3d SunFrom(CelestialBody body) => body.Parent is null ? Vec3d.UnitX : (At(_system.Root) - At(body)).Normalized();

    /// <summary>What became of the moon: herself with home behind her, or the ring that is left.</summary>
    internal Framing Luna(double seconds, double aspect) =>
        Moon is { } moon ? Portrait(moon, Home, seconds, aspect) : Ring > 0 ? OverRing(seconds, aspect)
            : Portrait(Piece ?? Home, Piece is null ? null : Home, seconds, aspect);

    /// <summary>Low over the ground where people have lived, or beside the largest piece of it.</summary>
    internal Framing Ground(double seconds, double aspect) =>
        Moon is { } moon ? LowOver(moon, Home, seconds, aspect) : Piece is { } piece ? Portrait(piece, Home, seconds, aspect) : Luna(seconds + 200, aspect);

    /// <summary>Home, small, and past it the way the visitor went.</summary>
    internal Framing Away(double seconds, double aspect)
    {
        const double field = .62; Vec3d at = At(Home), sun = SunFrom(Home);
        Vec3d way = _kept.TryGetValue("away", out var kept) ? kept.From : Visitor is { } v ? (At(v) - at).Normalized() : sun;
        _kept.TryAdd("away", (way, default, 0));
        // Never straight into the sun: beside it the night side of home is edged with light.
        double close = Vec3d.Dot(way, sun); if (close > .97) way = Turned(sun, Square(sun), .25 + seconds * .0004);
        if (close < -.97) way = Turned(-sun, Square(sun), .25);
        if (Ring > 0)
        {
            // From outside and above, or the picture is taken from within the rubble.
            Vec3d axis = Vec3d.Dot(_ringAxis, SunFrom(Home)) < 0 ? -_ringAxis : _ringAxis; way = (Upright(axis, way) - axis * .3).Normalized();
            return Beside(at - way * (Ring * (4.05 + seconds * .004)), way, Upright(way, axis), field, aspect, RingAside);
        }
        Vec3d up = Upright(way, Home.Rotation?.SpinAxis ?? Vec3d.UnitY);
        return Beside(at - way * (Home.Radius * (15 + seconds * .035)), way, up, field, aspect);
    }

    // ---- composing -------------------------------------------------------

    private const double PortraitField = .56;
    /// <summary>A world three quarters lit, with another behind its shoulder if that can be had.</summary>
    private Framing Portrait(CelestialBody body, CelestialBody? behind, double seconds, double aspect)
    {
        if (!_kept.TryGetValue(body.Name, out var kept)) _kept[body.Name] = kept = Pose(body, behind);
        Vec3d from = Turned(kept.From, kept.Up, seconds * .0011); double size = Math.Atan(.55 * Math.Tan(PortraitField / 2));
        double distance = body.Radius / Math.Sin(size) * (1.05 - .05 * Math.Min(1, seconds / 60));
        return Beside(At(body) + from * distance, -from, Upright(-from, kept.Up), PortraitField, aspect);
    }
    private (Vec3d From, Vec3d Up, double) Pose(CelestialBody body, CelestialBody? behind)
    {
        const double apart = .235; double time = _clock.CurrentSeconds, most = double.MinValue;
        Vec3d at = At(body), sun = SunFrom(body), side = Square(sun), other = Vec3d.Cross(sun, side), best = sun;
        Vec3d beyond = behind is null ? Vec3d.Zero : (At(behind) - at).Normalized(); Vec3d? scar = null;
        if (body.Craters.Count > 0) { var d = body.Craters[^1].BodyFixedDirection; scar = (body.Rotation?.ToParentRelative(d, time) ?? d).Normalized(); }
        for (int i = 0; i < 90; i++)
        {
            double turn = i * Math.PI / 45; Vec3d from = sun * Math.Cos(.95) + (side * Math.Cos(turn) + other * Math.Sin(turn)) * Math.Sin(.95);
            double worth = behind is null ? 0 : -Math.Abs(Angle(-from, beyond) - apart); if (scar is { } mark) worth += 3 * Math.Min(.7, Vec3d.Dot(from, mark));
            if (worth > most) { most = worth; best = from; }
        }
        if (behind is null || Angle(-best, beyond) is < .05 or > .5) return (best, Upright(-best, body.Rotation?.SpinAxis ?? Vec3d.UnitY), 0);
        // Turned so that the other world stands above this one, to the left.
        const double x = -.7, y = .714; Vec3d b = (beyond - best * Vec3d.Dot(beyond, best)).Normalized();
        return (best, (b * y - Vec3d.Cross(-best, b) * x).Normalized(), 0);
    }

    private Framing OverRing(double seconds, double aspect)
    {
        const double field = .6;
        Vec3d at = At(Home), sun = SunFrom(Home), axis = Vec3d.Dot(_ringAxis, sun) < 0 ? -_ringAxis : _ringAxis, flat = Upright(axis, sun);
        Vec3d from = Turned(flat, axis, .95 + seconds * .0011); double high = .24; from = from * Math.Cos(high) + axis * Math.Sin(high);
        return Beside(at + from * (Ring / (RingWidth * Math.Tan(field / 2) * Math.Min(aspect, 1.9))), -from, Upright(-from, axis), field, aspect, RingAside);
    }

    private Framing LowOver(CelestialBody body, CelestialBody behind, double seconds, double aspect)
    {
        const double field = .75; if (!_kept.TryGetValue("low", out var kept)) _kept["low"] = kept = Landing(body, behind);
        Vec3d over = Turned(kept.From, Vec3d.Cross(kept.From, kept.Up), Math.Min(seconds * Glide, .39)).Normalized(), ahead = Upright(over, kept.Up);
        Vec3d look = (ahead - over * .06).Normalized(); return Beside(At(body) + over * kept.Height, look, Upright(look, over), field, aspect);
    }
    private const double Glide = .0009;   // radians a second over the ground
    /// <summary>A place where home stands above the horizon and the ground lies in the sun; if there is none today, just the ground.</summary>
    /// <returns>Its direction, the way to look and a height that clears everything on the way.</returns>
    private (Vec3d Over, Vec3d Ahead, double Height) Landing(CelestialBody body, CelestialBody behind)
    {
        const double rise = .2; Vec3d at = At(body), sun = SunFrom(body), to = (At(behind) - at).Normalized(), best = sun; double most = double.MinValue;
        void Try(Vec3d axis, double angle)
        {
            Vec3d side = Square(axis), other = Vec3d.Cross(axis, side);
            for (int i = 0; i < 90; i++)
            {
                double turn = i * Math.PI / 45; Vec3d up = axis * Math.Cos(angle) + (side * Math.Cos(turn) + other * Math.Sin(turn)) * Math.Sin(angle);
                double worth = Math.Min(.4, Vec3d.Dot(up, sun)); if (worth > most) { most = worth; best = up; }
            }
        }
        Try(to, Math.PI / 2 - rise); if (most < .08) { most = double.MinValue; Try(sun, 1.2); to = Vec3d.Cross(sun, best).Normalized(); }
        Vec3d ahead = Upright(best, to), across = Vec3d.Cross(best, ahead); double time = _clock.CurrentSeconds, high = body.Radius;
        for (int i = 0; i < 80; i++)
        {
            Vec3d below = Turned(best, across, i * .005); below = (body.Rotation?.ToBodyFixed(below, time) ?? below).Normalized();
            high = Math.Max(high, body.SurfaceRadiusAt(below));
        }
        return (best, ahead, high + body.Radius * .012);
    }

    private static Framing Beside(in Vec3d eye, in Vec3d look, in Vec3d up, double field, double aspect, double aside = Aside)
    {
        Vec3d turned = Turned(look, up, Math.Atan(aside * Math.Tan(field / 2) * Math.Min(aspect, 2.1))); return new(eye, turned, Upright(turned, up), field);
    }

    /// <summary>The part of <paramref name="wanted"/> that is square to <paramref name="to"/>.</summary>
    private static Vec3d Upright(in Vec3d to, in Vec3d wanted)
    { Vec3d flat = wanted - to * Vec3d.Dot(to, wanted); return flat.Length > 1e-6 ? flat.Normalized() : Square(to); }
    private static Vec3d Square(in Vec3d to) => Vec3d.Cross(to, Math.Abs(to.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized();
    private static double Angle(in Vec3d a, in Vec3d b) => Math.Acos(Math.Clamp(Vec3d.Dot(a, b), -1, 1));
    /// <summary>Turned about an axis, anticlockwise seen from its tip.</summary>
    private static Vec3d Turned(in Vec3d v, in Vec3d axis, double angle) =>
        v * Math.Cos(angle) + Vec3d.Cross(axis, v) * Math.Sin(angle) + axis * (Vec3d.Dot(axis, v) * (1 - Math.Cos(angle)));
}
