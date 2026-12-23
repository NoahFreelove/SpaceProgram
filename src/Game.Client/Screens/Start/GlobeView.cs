using System;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Visuals;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Screens.Start;

/// <summary>One world in front of the stars, as the game draws it everywhere else, to turn round and to point at. The light always
/// comes over the viewer's shoulder, so that there is no dark side to choose from.</summary>
/// <remarks>The world stands still at the origin and the camera goes round it, so a place on the ground is where its coordinates say.</remarks>
internal sealed class GlobeView(GameServices services)
{
    private const double FieldOfView = 26 * Math.PI / 180, Farthest = 1, Nearest = 5;
    private WorldDefinition? _world; private PlanetAppearance? _look, _bare; private BodyGround? _ground; private double _seconds, _zoom = 1, _wantedZoom = 1; private (double Latitude, double Longitude)? _wanted; private double _idle;

    internal CelestialBody? Body { get; private set; }
    /// <summary>What the camera is over, in degrees.</summary>
    internal double Latitude { get; private set; } = 14;
    internal double Longitude { get; private set; }
    /// <summary>Middle of the globe and its radius, as shares of the picture's width and height.</summary>
    internal Vector2 Middle { get; set; } = new(.5f, .5f);
    internal double Share { get; set; }
    /// <summary>How bright a star is shown.</summary>
    internal float Starlight { get; init; } = .8f;
    /// <summary>Whether the night behind it is the one of its own system.</summary>
    internal bool Heaven { get; init; } = true;
    private double _wantedShare;
    /// <summary>Sets the size it grows or shrinks to.</summary>
    internal void Come(double share) { _wantedShare = share; if (Share == 0) Share = share; }
    /// <summary>Whether it turns by itself while nobody touches it.</summary>
    internal bool Turning { get; set; } = true;
    private Vector2 Screen => services.Ui.Size;

    internal void Show(WorldDefinition world, CelestialBody body, double longitude = 0)
    {
        if (ReferenceEquals(body, Body)) return;
        Body = body; _world = world; _look = FlightView.AppearanceOf(services.Content, body); _bare = null; _ground = null; Latitude = 14; Longitude = longitude; _zoom = _wantedZoom = 1; _wanted = null; _idle = 10;
    }
    internal void GoTo(double latitude, double longitude) { _wanted = (latitude, longitude); _idle = 0; }
    /// <summary>Turns it under the pointer: <paramref name="by"/> in design units.</summary>
    internal void Drag(Vector2 by)
    {
        double degrees = 180 / Math.PI / (Share * Screen.Y) / _zoom; _wanted = null; _idle = 0;
        Longitude = Wrapped(Longitude - by.X * degrees / Math.Max(.25, Math.Cos(Latitude * Math.PI / 180))); Latitude = Math.Clamp(Latitude + by.Y * degrees, -86, 86);
    }
    internal void Zoom(float notches) { _wantedZoom = Math.Clamp(_wantedZoom * Math.Pow(1.25, notches), Farthest, Nearest); _idle = 0; }
    private static double Wrapped(double degrees) => degrees - 360 * Math.Round(degrees / 360);

    internal void Update(double seconds)
    {
        _seconds += seconds; _idle += seconds; double near = 1 - Math.Exp(-seconds * 6); _zoom += (_wantedZoom - _zoom) * near; if (_wantedShare > 0) Share += (_wantedShare - Share) * near;
        if (_wanted is { } to) { Longitude = Wrapped(Longitude + Wrapped(to.Longitude - Longitude) * near); Latitude += (Math.Clamp(to.Latitude, -86, 86) - Latitude) * near; }
        else if (Turning && _idle > 4) Longitude = Wrapped(Longitude + seconds * 2.5);
    }
    /// <summary>For pictures that must not catch it on the way.</summary>
    internal void Arrive() { if (_wanted is { } to) (Latitude, Longitude) = (Math.Clamp(to.Latitude, -86, 86), to.Longitude); _zoom = _wantedZoom; if (_wantedShare > 0) Share = _wantedShare; }

    // ---- where things are ---------------------------------------------------

    private double Aspect => Screen.X / Screen.Y;
    private static double Reach => Math.Tan(FieldOfView / 2);
    /// <summary>Radii from the middle of the world at which it fills its share of the picture. Zooming in brings the ground nearer.</summary>
    private double Distance => 1 + (1 / Math.Sin(Math.Atan(2 * Share * Reach)) - 1) / _zoom;
    private QuatD Orientation => QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI / 2 + Longitude * Math.PI / 180) * QuatD.FromAxisAngle(Vec3d.UnitX, -Latitude * Math.PI / 180);
    /// <summary>In radii.</summary>
    private Vec3d Eye { get { var turned = Orientation; double off = Distance * Reach * 2; return turned.Rotate(new Vec3d(-(Middle.X - .5) * Aspect * off, (Middle.Y - .5) * off, Distance)); } }

    /// <summary>Where a place appears, in design units; false while it is on the far side.</summary>
    internal bool TryPlace(double latitude, double longitude, out Vector2 at)
    {
        Vec3d place = Geography.Direction(latitude, longitude), eye = Eye, seen = Orientation.Conjugate().Rotate(place - eye); at = default; if (seen.Z >= 0 || Vec3d.Dot(place, (eye - place).Normalized()) < .06) return false;
        at = new((float)((seen.X / (-seen.Z * Reach * Aspect) + 1) / 2 * Screen.X), (float)((1 - seen.Y / (-seen.Z * Reach)) / 2 * Screen.Y)); return true;
    }
    /// <summary>What is under a point of the picture; null beside the globe.</summary>
    internal (double Latitude, double Longitude)? Under(Vector2 at)
    {
        Vec3d eye = Eye, ray = Orientation.Rotate(new Vec3d((at.X / Screen.X * 2 - 1) * Reach * Aspect, (1 - at.Y / Screen.Y * 2) * Reach, -1)).Normalized(); double along = -Vec3d.Dot(eye, ray), miss = eye.LengthSquared - along * along; if (miss > 1 || along < 0) return null;
        return Geography.FromDirection((eye + ray * (along - Math.Sqrt(1 - miss))).Normalized());
    }
    /// <summary>Where a point near the world appears, given in its radii; null behind the camera.</summary>
    internal Vector2? Project(Vec3d point, out bool behind)
    {
        Vec3d eye = Eye, way = point - eye, seen = Orientation.Conjugate().Rotate(way); double along = -Vec3d.Dot(eye, way.Normalized()); behind = along > 0 && along < way.Length && eye.LengthSquared - along * along < 1; if (seen.Z > -.05) return null;
        return new((float)((seen.X / (-seen.Z * Reach * Aspect) + 1) / 2 * Screen.X), (float)((1 - seen.Y / (-seen.Z * Reach)) / 2 * Screen.Y));
    }
    internal Vector2 Centre => Middle * Screen;

    // ---- drawing --------------------------------------------------------------

    internal void Render()
    {
        if (Body is not { } body || _look is not { } look) return; var renderer = services.Renderer; var turned = Orientation; bool star = FlightStart.IsStar(body); double radius = body.Radius;
        Vec3d sun = star ? Vec3d.Zero : turned.Rotate(new Vec3d(-.62, .42, .66)).Normalized() * SunDistance; _ground = BodyGround.Of(body, look, _world!, _ground);
        // Without its air for the moment that is needed to work out how light goes through it.
        var seen = renderer.Prepare(look, radius) ? look : _bare ??= look with { Atmosphere = null, Clouds = null };
        renderer.BeginFrame(new SceneView(new CameraState(Eye * radius, turned, FieldOfView, .05), sun, star ? radius : SunRadius, _seconds, star ? Starlight + (1 - Starlight) * MathF.Pow(look.Star?.Ruddy ?? 0, 4) * .75f : 1, 1.6f) { Sky = Heaven ? Skies.Of(services.Content, _world!) : null, SkyMayWait = true });
        renderer.DrawPlanet(new(body.Name, Vec3d.Zero, QuatD.Identity, radius, seen) { Ground = _ground }); renderer.EndFrame();
    }
    private const double SunDistance = 1.496e11, SunRadius = 6.96e8;
}
