using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Client.Visuals;
using Game.Rendering;

namespace Game.Client.Flight;

/// <summary>Translates a flight session into renderer submissions: bodies, vehicles and effects.</summary>
internal sealed class FlightView(GameServices services) : IDisposable
{
    private readonly FlightVisuals _visuals = new(services);
    private readonly WorldEventVisuals _events = new(services);
    private readonly Dictionary<string, PlanetAppearance> _appearance = new(StringComparer.Ordinal);

    /// <summary>A stray the craft is going by.</summary>
    internal StrayBeside? Passing { get; set; }

    internal void Draw(FlightSession session, FlightCamera camera, double alpha, bool map)
    {
        double time = session.Clock.CurrentSeconds; var renderer = services.Renderer;
        var sun = session.System.Root; _events.Watch(session); camera.Shake = map ? Vec3d.Zero : _events.Shake(session, camera.Position) * services.Settings.CameraShake;
        renderer.BeginFrame(new SceneView(camera.State, sun.AbsolutePosition(time), sun.Radius, time, ExposureCeiling: map ? 1.6f : 12));
        foreach (var body in session.System.Bodies) if (!WorldEventVisuals.IsDark(body)) DrawBody(session, body, time);
        _events.Passing = Passing; _events.Draw(session, camera, map);
        if (!map) _visuals.Draw(session, camera, alpha);
    }
    /// <summary>Call after each simulation tick so effects keep pace.</summary>
    internal void Tick(FlightSession session) { _visuals.Update(session); _events.Watch(session); _events.Listen(session); }
    internal void Finish() => services.Renderer.EndFrame();

    /// <summary>Craft centre of mass for rendering: interpolated between ticks while integrating.</summary>
    internal static Vec3d RenderPosition(FlightSession session, Vessel vessel, double alpha)
    {
        double time = session.Clock.CurrentSeconds;
        return vessel.Mode == VesselMode.Physics ? vessel.Parent.AbsolutePosition(time) + vessel.PhysicsPosition : vessel.AbsolutePosition(time);
    }

    internal PlanetAppearance AppearanceOf(CelestialBody body)
    {
        if (_appearance.TryGetValue(body.Name, out var known)) return known;
        return _appearance[body.Name] = AppearanceOf(services.Content, body, _events.OriginOf(body.Name));
    }
    /// <summary>How a body looks, whether or not anybody has described it.</summary>
    /// <param name="origin">Name of the body this one was a piece of, whose looks it keeps.</param>
    internal static PlanetAppearance AppearanceOf(Game.Core.Content.ContentDatabase content, CelestialBody body, string? origin = null)
    {
        string id = (origin ?? body.Name).ToLowerInvariant();
        return content.Find("planets", id) is not null ? content.Get<PlanetAppearance>("planets", id)
            : body.Parent is null ? new() { Id = id, Kind = PlanetKind.Star }
            : body.Atmosphere is not null ? new() { Id = id, Ocean = new([.1f, .35f, .45f], [.03f, .12f, .28f]) } : new() { Id = id, MidColor = [.42f, .41f, .4f] };
    }

    private readonly Dictionary<string, BodyGround?> _grounds = new(StringComparer.Ordinal);
    private void DrawBody(FlightSession session, CelestialBody body, double time)
    {
        var look = AppearanceOf(body); _grounds.TryGetValue(body.Name, out var known); var ground = _grounds[body.Name] = BodyGround.Of(body, look, session.World, known);
        services.Renderer.DrawPlanet(new(body.Name, body.AbsolutePosition(time), body.Rotation?.OrientationAt(time) ?? QuatD.Identity, body.Radius, look) { Ground = ground });
    }
    public void Dispose() => _visuals.Dispose();
}
