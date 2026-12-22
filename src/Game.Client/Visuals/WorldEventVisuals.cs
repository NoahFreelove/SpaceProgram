using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>Draws what universe events put in the sky: falling rocks, impacts, debris rings and a black hole.
/// Everything is read from the simulation; this class only remembers what it has seen, for smoke and flashes.</summary>
internal sealed class WorldEventVisuals(GameServices services)
{
    private sealed record Puff(CelestialBody Body, Vec3d Spot, double Born, float Heat);
    private sealed record Blast(CelestialBody Body, Vec3d Spot, double Born, double Radius);
    private readonly List<Puff> _trail = []; private readonly List<Blast> _blasts = [];
    private readonly Dictionary<string, int> _craters = new(StringComparer.Ordinal);
    private readonly Dictionary<DebrisField, Vec3d[][]> _bands = [];
    private FlightSession? _seen; private double _last;

    /// <summary>A black hole of planetary mass is smaller than a pebble; it has no surface to draw.</summary>
    internal static bool IsDark(CelestialBody body) => body.Radius < 1;

    internal void Draw(FlightSession session, FlightCamera camera)
    {
        double now = session.Clock.CurrentSeconds; var renderer = services.Renderer;
        if (!ReferenceEquals(session, _seen) || now < _last)
        { _seen = session; _trail.Clear(); _blasts.Clear(); _craters.Clear(); _bands.Clear(); foreach (var b in session.System.Bodies) _craters[b.Name] = b.Craters.Count; }
        _last = now;
        foreach (var vessel in session.Controller.Vessels)
            if (vessel.Mode == VesselMode.Physics && !session.Crafts.Any(c => c.VesselName == vessel.Name)) DrawRock(vessel, now);
        foreach (var body in session.System.Bodies)
        {
            if (IsDark(body)) DrawHole(body, now);
            for (int i = _craters.GetValueOrDefault(body.Name); i < body.Craters.Count; i++)
                _blasts.Add(new(body, body.Craters[i].BodyFixedDirection * body.SurfaceRadiusAt(body.Craters[i].BodyFixedDirection), now, body.Craters[i].RadiusMeters));
            _craters[body.Name] = body.Craters.Count;
        }
        _trail.RemoveAll(p => now - p.Born > 90); _blasts.RemoveAll(b => now - b.Born > 600);
        foreach (var p in _trail)
        {
            float age = (float)(now - p.Born), left = 1 - age / 90;
            renderer.DrawSprite(new(World(p.Body, p.Spot, now), 90 + 14 * age, new Vector4(.62f, .57f, .52f, .34f * left * left), 0, p.Heat * 6, SpriteShape.Smoke));
            if (age < 5) renderer.DrawSprite(new(World(p.Body, p.Spot, now), 160, new Vector4(1, .5f, .16f, 1) * (p.Heat * (1 - age / 5)), 1.5f, 0, SpriteShape.Soft), SpriteBlend.Additive);
        }
        foreach (var b in _blasts) DrawBlast(b, now);
        foreach (var field in session.Bodies.DebrisFields) DrawRing(field, now, camera);
    }

    private static Vec3d World(CelestialBody body, in Vec3d fixedSpot, double time) => body.AbsolutePosition(time) + (body.Rotation?.ToParentRelative(fixedSpot, time) ?? fixedSpot);

    private void DrawRock(Vessel rock, double now)
    {
        var body = rock.Parent; var state = rock.ParentRelativeState(now); Vec3d at = body.AbsolutePosition(now) + state.Position;
        double altitude = state.Position.Length - body.Radius; float size = (float)Math.Cbrt(rock.MassKg / 12600);
        float heat = body.Atmosphere is { } air ? (float)Math.Clamp((air.TopAltitude * 1.2 - altitude) / (air.TopAltitude * .7), 0, 1) : 0;
        services.Renderer.DrawSprite(new(at, size, new(.75f, .7f, .62f, 1), 2, 0, SpriteShape.Soft));
        if (heat <= 0) return;
        Vec3d back = -(state.Velocity - (body.Rotation?.SurfaceVelocityAt(state.Position) ?? Vec3d.Zero)).Normalized();
        for (int i = 0; i < 18; i++)
        {
            float fade = heat * MathF.Pow(1 - i / 18f, 2);
            services.Renderer.DrawSprite(new(at + back * (i * i * size * 1.6), size * (5 - i * .16f), new Vector4(1, .62f - i * .02f, .3f - i * .013f, 1) * fade, 3, 0, SpriteShape.Soft), SpriteBlend.Additive);
        }
        services.Renderer.DrawSprite(new(at, size * 16, new Vector4(1, .9f, .72f, 1) * heat, 26 * heat, 0, SpriteShape.Flare), SpriteBlend.Additive);
        Vec3d spot = body.Rotation?.ToBodyFixed(state.Position, now) ?? state.Position;
        if (_trail.Count == 0 || (_trail[^1].Spot - spot).Length > 260) _trail.Add(new(body, spot, now, heat));
    }

    private void DrawBlast(Blast blast, double now)
    {
        double age = now - blast.Born; Vec3d at = World(blast.Body, blast.Spot, now), up = (at - blast.Body.AbsolutePosition(now)).Normalized(); float r = (float)blast.Radius;
        float flash = (float)Math.Exp(-age / 2.5), glow = (float)Math.Exp(-age / 14);
        if (flash > .01f) services.Renderer.DrawSprite(new(at + up * r, r * 14, new Vector4(1, .95f, .85f, 1) * flash, 60 * flash, 0, SpriteShape.Flare), SpriteBlend.Additive);
        if (glow > .02f) services.Renderer.DrawSprite(new(at + up * (r * .5), r * (1.5f + (float)Math.Min(age, 12) * .2f), new Vector4(1, .45f, .13f, 1) * glow, 3, 0, SpriteShape.Soft), SpriteBlend.Additive);
        float settle = (float)Math.Clamp(1 - age / (blast.Body.Atmosphere is null ? 90 : 600), 0, 1), grown = (float)(1 - Math.Exp(-age / 25));
        for (int i = 0; i < 12 && settle > 0; i++)
        {
            double angle = i * 2.4, reach = r * grown * (1 + i % 3 * .7); Vec3d side = Vec3d.Cross(up, Math.Abs(up.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized(), other = Vec3d.Cross(up, side);
            services.Renderer.DrawSprite(new(at + (side * Math.Cos(angle) + other * Math.Sin(angle)) * reach + up * (r * grown * (.4 + i * .28)), r * (.5f + grown * 1.4f), new Vector4(.42f, .36f, .31f, .5f * settle * grown), 0, i, SpriteShape.Smoke));
        }
    }

    private void DrawHole(CelestialBody hole, double now)
    {
        Vec3d at = hole.AbsolutePosition(now); const float shown = 40000;   // far larger than the truth, which could not be seen from anywhere
        services.Renderer.DrawSprite(new(at, shown * 5, new(.55f, .62f, .9f, .12f), 34, 0, SpriteShape.Soft), SpriteBlend.Additive);
        services.Renderer.DrawSprite(new(at, shown * 1.9f, new(1, .78f, .5f, .9f), 13, (float)(now * .02 % Math.Tau), SpriteShape.Ring), SpriteBlend.Additive);
        services.Renderer.DrawSprite(new(at, shown, new(0, 0, 0, 1), 6, 0, SpriteShape.Soft));
    }

    private void DrawRing(DebrisField field, double now, FlightCamera camera)
    {
        Vec3d centre = field.Parent.AbsolutePosition(now); double distance = (camera.Position - centre).Length;
        var outermost = field.Particles.Count == 0 ? 0 : field.Particles.Max(p => p.Mode == DebrisMode.Rails ? p.Orbit.ApoapsisRadius : 0);
        if (distance > outermost * 400 || outermost == 0) return;
        if (!_bands.TryGetValue(field, out var bands))
            _bands[field] = bands = field.Particles.Where((p, i) => i % 6 == 0 && p.Mode == DebrisMode.Rails).Select(p =>
                Enumerable.Range(0, 128).Select(k => OrbitalMechanics.ToStateVectors(p.Orbit, p.Orbit.EpochSeconds + p.Orbit.Period * k / 128).Position).ToArray()).ToArray();
        var points = new Vec3d[128];
        foreach (var band in bands)
        {
            for (int k = 0; k < 128; k++) points[k] = centre + band[k];
            services.Renderer.DrawLine(points, new(.78f, .72f, .64f, .16f), closed: true);
        }
        foreach (var piece in field.Particles)
        {
            Vec3d at = centre + (piece.Mode == DebrisMode.Rails ? OrbitalMechanics.ToStateVectors(piece.Orbit, now).Position : piece.PhysicsPosition);
            services.Renderer.DrawSprite(new(at, (float)piece.RadiusMeters, new(.85f, .8f, .72f, 1), 1.3f, 0, SpriteShape.Soft));
        }
    }
}
