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
    internal int StainCount => _effects.StainCount;
    internal ReadOnlySpan<Particle> Particles => _effects.Particles;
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
        Update(session); _complex.Draw(session, camera, alpha);
        foreach (var craft in session.Crafts.Each()) { Craft.Draw(session, craft, camera, alpha); EngineLight(session, craft, alpha); }
        _effects.Draw(session, camera, alpha);
    }

    private void EngineLight(FlightSession session, FlightCraft craft, double alpha)
    {
        if (craft.Engines.Count == 0) return;
        var vessel = session.VesselOf(craft); double time = FlightView.TimeAt(session, alpha); QuatD orientation = FlightView.RenderAttitude(session, vessel, alpha); Vec3d origin = FlightView.RenderPosition(session, vessel, alpha) - orientation.Rotate(vessel.CenterOfMass);
        foreach (var engine in craft.Engines.Each())
        {
            float throttle = Craft.ShownThrottle(craft.VesselName, engine.Part.Id); if (throttle < .02f) continue; double d = PartRules.Diameter(engine.Part.Definition.Bottom);
            float flicker = 1 + .10f * (float)(Math.Sin(time * 61 + d) * .6 + Math.Sin(time * 97.3) * .4);
            EffectLight.Add(_services.Renderer, origin + orientation.Rotate(engine.Position - engine.Direction * (d * 1.4)), CraftVisuals.StyleOf(engine.Part.Definition).Core * (throttle * flicker * .55f), (float)(16 + d * 32));
        }
    }

    public void Dispose() { if (_session is not null) _session.EventRaised -= OnEvent; _effects.Dispose(); _complex.Dispose(); Craft.Dispose(); }
}
