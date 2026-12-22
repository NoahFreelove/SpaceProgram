using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Core.Flight;
using Game.Craft;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>Everything drawn around a flight apart from the celestial bodies: vehicles, effects and the launch site.</summary>
internal sealed class FlightVisuals : IDisposable
{
    private readonly GameServices _services;
    private readonly LaunchComplexVisuals _complex;
    private readonly FlightEffects _effects;
    private FlightSession? _session;
    internal CraftVisuals Craft { get; }
    internal int ParticleCount => _effects.ParticleCount;
    internal int DebrisCount => _effects.DebrisCount;

    internal FlightVisuals(GameServices services) { _services = services; Craft = new(services); _effects = new(services, Craft); _complex = new(services); }

    /// <summary>Feeds one flight event to the effects. <see cref="Update"/> subscribes to the session by itself.</summary>
    internal void On(FlightEvent e, FlightSession session) => _effects.On(e, session);
    private void OnEvent(FlightEvent e) => On(e, _session!);

    /// <summary>Advances effects to the session clock. Call after every simulation tick; extra calls cost nothing.</summary>
    internal void Update(FlightSession session) { Adopt(session); _effects.Update(session); }

    private void Adopt(FlightSession session)
    {
        if (ReferenceEquals(_session, session)) return;
        if (_session is not null) _session.EventRaised -= OnEvent;
        _session = session; session.EventRaised += OnEvent; _effects.Clear(); Craft.Reset();
    }

    /// <param name="alpha">Fraction of a tick elapsed since the last one.</param>
    internal void Draw(FlightSession session, FlightCamera camera, double alpha)
    {
        Update(session); _complex.Draw(session, camera);
        foreach (var craft in session.Crafts.Each()) { Craft.Draw(session, craft, camera, alpha); EngineLight(session, craft, alpha); }
        _effects.Draw(session, camera, alpha, session.Paused ? 0 : (alpha - 1) * session.Clock.FixedDeltaTime);
    }

    /// <summary>Terrain height to draw, which differs from the simulated surface only under a launch pad.</summary>
    internal static (Func<Vec3d, double>? HeightAt, double Amplitude) Terrain(FlightSession session, CelestialBody body, double amplitude)
    {
        if (!LaunchComplexVisuals.HasSite(session.World, body.Name)) return (amplitude == 0 ? null : d => body.SurfaceRadiusAt(d) - body.Radius, amplitude);
        var world = session.World; string name = body.Name;
        return (d => body.SurfaceRadiusAt(d) - body.Radius + LaunchComplexVisuals.TerrainOffset(world, name, d, body.Radius), amplitude + LaunchComplexVisuals.TerrainOffsetBound);
    }

    private void EngineLight(FlightSession session, FlightCraft craft, double alpha)
    {
        if (craft.Engines.Count == 0) return;
        var vessel = session.VesselOf(craft); double time = session.Clock.CurrentSeconds; QuatD orientation = vessel.ParentRelativeAttitude(time).Orientation; Vec3d origin = FlightView.RenderPosition(session, vessel, alpha) - orientation.Rotate(vessel.CenterOfMass);
        foreach (var engine in craft.Engines.Each())
        {
            float throttle = Craft.ShownThrottle(craft.VesselName, engine.Part.Id); if (throttle < .02f) continue; double d = PartRules.Diameter(engine.Part.Definition.Bottom);
            float flicker = 1 + .10f * (float)(Math.Sin(time * 61 + d) * .6 + Math.Sin(time * 97.3) * .4);
            EffectLight.Add(_services.Renderer, origin + orientation.Rotate(engine.Position - engine.Direction * (d * 1.4)), CraftVisuals.StyleOf(engine.Part.Definition).Core * (throttle * flicker * .55f), (float)(16 + d * 32));
        }
    }

    public void Dispose() { if (_session is not null) _session.EventRaised -= OnEvent; _effects.Dispose(); _complex.Dispose(); Craft.Dispose(); }
}
