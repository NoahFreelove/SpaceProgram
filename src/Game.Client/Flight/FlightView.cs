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

    /// <summary>Metres from which on the map does not go away any more: its suns shrink instead, and the eye moves among the galaxies in light years. Squares of
    /// larger lengths would not fit the numbers of a graphics card.</summary>
    private const double Edge = 1e15;

    /// <summary>How far the exposure may open on the map: little while there are lines to see, more once there is only the sky.</summary>
    private static float Brighter(double away) { double t = Math.Clamp((Math.Log10(Math.Max(1, away)) - Math.Log10(MapView.Beyond)) / 3, 0, 1); return (float)(1.6 + 5.4 * t * t * (3 - 2 * t)); }

    /// <summary>A stray the craft is going by.</summary>
    internal StrayBeside? Passing { get; set; }

    internal void Draw(FlightSession session, FlightCamera camera, double alpha, bool map)
    {
        double time = TimeAt(session, alpha); var renderer = services.Renderer;
        _events.Watch(session); camera.Shake = map ? Vec3d.Zero : _events.Shake(session, camera.Position) * services.Settings.CameraShake;
        var state = camera.State; double away = map && camera.Distance > MapView.Beyond ? state.WorldPosition.Length : 0, shrunk = away > Edge ? Edge / away : 1; if (shrunk < 1) state = state with { WorldPosition = state.WorldPosition * shrunk };
        var ride = SeaRide.Of(session); ride.Update(session, camera.Position, alpha, renderer.SeaRises, AppearanceOf, _events.StruckNow(session, session.Vessel.Parent, camera.Position, time));
        renderer.BeginFrame(SceneSuns.View(state, session.System, time, AppearanceOf, map ? Brighter(away) : _events.Adapted(session, camera.Position, time)) with { Waves = ride.Waves, Pace = ride.Pace, Clearing = map ? default : ClearingOf(session, alpha), Sky = Skies.Of(services.Content, session.World), Pulled = away > 0 ? camera.State.WorldPosition / Game.Core.World.Heavens.LightYear : default });
        foreach (var body in session.System.Bodies) if (!body.IsBarycentre && !WorldEventVisuals.IsDark(body) && (away == 0 || body.IsCentre) && !(away == 0 && _events.DrawMet(session, body, camera.Position, time))) DrawBody(session, body, time, shrunk);
        if (away > 0) return;
        _events.Passing = Passing; _events.Draw(session, camera, map, alpha);
        if (!map) { ride.Report(session, renderer, alpha); _visuals.Draw(session, camera, alpha); }
    }
    /// <summary>The ground between the feet of the craft. A stone that is only scenery must not stick through them.</summary>
    private static (Vec3d, double) ClearingOf(FlightSession session, double alpha)
    {
        var vessel = session.Vessel; var feet = vessel.GroundContactPoints; if (feet.Count == 0 || session.Telemetry.AltitudeTerrain > 200) return default; QuatD turn = RenderAttitude(session, vessel, alpha); Vec3d middle = Vec3d.Zero; double widest = 0;
        foreach (var foot in feet) middle += foot / feet.Count; foreach (var foot in feet) widest = Math.Max(widest, (foot - middle).Length);
        return (RenderPosition(session, vessel, alpha) + turn.Rotate(middle - vessel.CenterOfMass), Math.Min(12, widest + .5));
    }
    /// <summary>How far from the middle of a world an eye has to be to stay out of its ground, and out of the waves of its sea.</summary>
    internal double FloorAt(FlightSession session, CelestialBody body, in Vec3d eye, double time)
    {
        Vec3d local = eye - body.AbsolutePosition(time), direction = (body.Rotation?.ToBodyFixed(local, time) ?? local).Normalized(); double Waves() => SeaRide.Of(session).HeightAt(body, direction);
        if (local.Length < body.Radius + 4000 && _events.StruckNow(session, body, eye, time) is { Old: true } struck && struck.Here(direction) is var here && struck.HasWater(here)) return struck.SurfaceAt(here) + .8 + Waves();
        double floor = body.SurfaceRadiusAt(direction) + 1; return body.SeaLevelAltitude is { } sea && local.Length < body.Radius + sea + 30 ? Math.Max(floor, body.Radius + sea + .8 + Waves()) : floor;
    }
    /// <summary>Call after each simulation tick so effects keep pace.</summary>
    internal void Tick(FlightSession session) { _visuals.Update(session); _events.Watch(session); _events.Listen(session); }
    internal void Finish() => services.Renderer.EndFrame();

    // ---- between two ticks ----------------------------------------------
    // The world is worked out fifty times a second and drawn as often as the screen likes, so a picture shows a moment between the
    // last two ticks. Everything in it has to be of that same moment: in orbit a craft covers forty-five metres from one to the next.

    /// <summary>Seconds from the last tick back to the moment that is drawn; zero or less.</summary>
    /// <param name="alpha">Fraction of a tick elapsed since the last one.</param>
    /// <remarks>Nothing while the game is paused. Nothing either at high warp, where a step is too long to be a straight line, nor while
    /// worlds pull each other about, whose places between ticks would have to be integrated anew for every picture.</remarks>
    internal static double Lead(FlightSession session, double alpha) =>
        session.Paused || session.AppliedWarp > 4 || session.Bodies.NBodyWindows.Count > 0 ? 0 : (alpha - 1) * session.AppliedWarp * session.Clock.FixedDeltaTime;
    /// <summary>The moment that is drawn, in seconds on the clock of the simulation.</summary>
    internal static double TimeAt(FlightSession session, double alpha) => session.Clock.CurrentSeconds + Lead(session, alpha);

    /// <summary>Craft centre of mass at the moment that is drawn. One in the water moves with the waves, see <see cref="SeaRide"/>.</summary>
    internal static Vec3d RenderPosition(FlightSession session, Vessel vessel, double alpha) => SteadyPosition(session, vessel, alpha) + SeaRide.Of(session).Moved(vessel).Shift;
    /// <summary>Which way a craft points at the moment that is drawn.</summary>
    internal static QuatD RenderAttitude(FlightSession session, Vessel vessel, double alpha) => SeaRide.Of(session).Moved(vessel).Turn * SteadyAttitude(session, vessel, alpha);
    /// <summary>What the camera looks at. It does not go all the way with every wave, or the hull would lie still and the sea go up and down.</summary>
    internal static Vec3d FocusPosition(FlightSession session, Vessel vessel, double alpha) => SteadyPosition(session, vessel, alpha) + SeaRide.Of(session).Moved(vessel).Shift * .4;

    /// <summary>The same without the waves: where the craft is.</summary>
    internal static Vec3d SteadyPosition(FlightSession session, Vessel vessel, double alpha)
    {
        double lead = Lead(session, alpha), time = session.Clock.CurrentSeconds + lead;
        return vessel.Mode == VesselMode.Physics ? vessel.Parent.AbsolutePosition(time) + vessel.PhysicsPosition + vessel.PhysicsVelocity * lead : vessel.AbsolutePosition(time);
    }
    internal static QuatD SteadyAttitude(FlightSession session, Vessel vessel, double alpha)
    {
        double lead = Lead(session, alpha); var attitude = vessel.ParentRelativeAttitude(session.Clock.CurrentSeconds + lead); double rate = attitude.AngularVelocityBody.Length;
        return vessel.Mode != VesselMode.Physics || lead == 0 || rate < 1e-9 ? attitude.Orientation : attitude.Orientation * QuatD.FromAxisAngle(attitude.AngularVelocityBody / rate, rate * lead);
    }

    internal PlanetAppearance AppearanceOf(CelestialBody body)
    {
        if (_events.LookOf(body) is { } changed) return changed; if (_appearance.TryGetValue(body.Name, out var known)) return known;
        return _appearance[body.Name] = AppearanceOf(services.Content, body, _events.OriginOf(body.Name));
    }
    /// <summary>How a body looks, whether or not anybody has described it.</summary>
    /// <param name="origin">Name of the body this one was a piece of, whose looks it keeps.</param>
    internal static PlanetAppearance AppearanceOf(Game.Core.Content.ContentDatabase content, CelestialBody body, string? origin = null)
    {
        string id = Game.Core.World.BodyInfo.IdOf(origin ?? body.Name);
        return content.Find("planets", id) is not null ? content.Get<PlanetAppearance>("planets", id)
            : body.IsCentre ? new() { Id = id, Kind = PlanetKind.Star }
            : body.Atmosphere is not null ? new() { Id = id, Ocean = new([.1f, .35f, .45f], [.03f, .12f, .28f]) } : new() { Id = id, MidColor = [.42f, .41f, .4f] };
    }

    private readonly Dictionary<string, BodyGround?> _grounds = new(StringComparer.Ordinal);
    private void DrawBody(FlightSession session, CelestialBody body, double time, double shrunk = 1)
    {
        var look = AppearanceOf(body); _grounds.TryGetValue(body.Name, out var known); var ground = _grounds[body.Name] = BodyGround.Of(body, look, body.Remade ? null : session.World, known);
        services.Renderer.DrawPlanet(new(body.Name, body.AbsolutePosition(time), body.Rotation?.OrientationAt(time) ?? QuatD.Identity, body.Radius * shrunk, look) { Ground = ground, Gravity = SeaRide.GravityOf(body) });
    }
    public void Dispose() => _visuals.Dispose();
}
