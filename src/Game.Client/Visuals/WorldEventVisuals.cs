using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>Draws what universe events put in the sky: falling rocks and their craters, moons torn into rings, a black hole.</summary>
/// <remarks>Pictures are functions of the simulation's state and clock, never of what was drawn before, so they survive
/// saving, loading and time warp. What is behind each part: <see cref="EventChronicle"/> for when and where,
/// <see cref="EventPhysics"/> for how large, SceneRenderer.Events for how it is drawn.</remarks>
internal sealed partial class WorldEventVisuals(GameServices services)
{
    private EventChronicle _chronicle = new();
    private Vec3d _eye, _sun; private double _lead, _gasClock, _last = double.NaN;

    /// <summary>A black hole of planetary mass is smaller than a pebble; it has no surface to draw.</summary>
    internal static bool IsDark(CelestialBody body) => body.Radius < 1;

    /// <summary>Catches up with the events. Call before anything else here each frame.</summary>
    internal void Watch(FlightSession session)
    {
        _met = session;
        var chronicle = EventChronicle.Of(session); chronicle.Update(session); if (ReferenceEquals(chronicle, _chronicle)) return;
        if (session.Bodies.Events is not null) services.Renderer.PrepareEvents();
        _chronicle = chronicle; _cloudGeneration = -1; _heardUntil = double.NaN; _boomOf = null;   // another flight was loaded
    }

    /// <summary>Name of the moon a fragment came from, whose ground it still shows, or null.</summary>
    internal string? OriginOf(string fragment) { foreach (var b in _chronicle.Breakups) if (Array.IndexOf(b.Fragments, fragment) >= 0) return b.Moon; return null; }

    internal void Draw(FlightSession session, FlightCamera camera, bool map = false, double alpha = 1)
    {
        double now = FlightView.TimeAt(session, alpha); _eye = camera.Position; _ahead = camera.Orientation.Rotate(-Vec3d.UnitZ); _lead = FlightView.Lead(session, alpha); _sun = session.System.SunOver(_eye, now).AbsolutePosition(now);
        // The gas turns at its own pace but never faster than an eye can follow, whatever the warp.
        if (now > _last) _gasClock += Math.Min(now - _last, .12); _last = now;
        foreach (var body in _chronicle.Bodies) if (IsDark(body)) DrawHole(body, now, map);
        foreach (var strike in _chronicle.Strikes) DrawStrike(strike, now, map);
        if (!map) foreach (var strike in _chronicle.Strikes) DrawFront(session, strike, now);
        if (!map && Passing is { } p) DrawStray(session, p, now); DrawMeetings(session, now, map); DrawTides(session, now); DrawDebris(session, now, map); if (!map) DrawMeteors(now);
    }

    private void DrawHole(CelestialBody hole, double now, bool map)
    {
        Vec3d at = hole.AbsolutePosition(now);
        double distance = (at - _eye).Length, horizon = Lensing.HorizonRadius(hole.GravitationalParameter), nearest = double.MaxValue;
        // On the map it is a symbol first: its shadow never shrinks below a few pixels.
        if (map) horizon = Math.Max(horizon, distance * .0011 * 4.5 / Lensing.CriticalImpact);
        foreach (var body in _chronicle.Bodies) if (!IsDark(body) && !body.IsCentre) nearest = Math.Min(nearest,
            (body.AbsolutePosition(now) - at).Length - body.Radius);
        double fed = Smooth((4.5e6 - nearest) / 3.6e6);
        services.Renderer.DrawDarkMass(new(at, horizon, new Vec3d(.35, .90, .25).Normalized(), (float)(.055 + .32 * fed), (float)(.55 * fed), _gasClock / 420));
    }
}
