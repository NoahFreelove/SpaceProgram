using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Screens.Centre;

/// <summary>Somewhere to go at the space centre.</summary>
internal enum Place { Missions, Hangar, Research, Crew, Observatory, Office }

/// <summary>Where the camera stands, in local site metres: +X east, +Y up, +Z south of the pad.</summary>
/// <param name="Yaw">Radians; 0 looks north, positive steps east.</param>
internal readonly record struct Viewpoint(Vector3 Focus, double Yaw, double Pitch, double Distance)
{
    internal static Viewpoint Blend(in Viewpoint a, in Viewpoint b, double t) =>
        new(Vector3.Lerp(a.Focus, b.Focus, (float)t), a.Yaw + (b.Yaw - a.Yaw) * t, a.Pitch + (b.Pitch - a.Pitch) * t,
        Math.Exp(Math.Log(a.Distance) + (Math.Log(b.Distance) - Math.Log(a.Distance)) * t));
}

/// <summary>The launch complex outside the window: the career's own universe, scars and all, with one craft on the pad.</summary>
/// <remarks>It is a copy (<see cref="Campaign.Preview"/>). Nothing here takes part in the campaign; the scene is thrown away when a flight begins.</remarks>
internal sealed class CentreScene : IDisposable
{
    /// <summary>Footprints of the buildings that can be entered: centre, half size on the ground, height.</summary>
    internal static readonly IReadOnlyDictionary<Place, (Vector3 Centre, Vector2 Half, float Height)[]> Buildings =
        new Dictionary<Place, (Vector3, Vector2, float)[]>
    {
        [Place.Missions] = [(new(128, 0, -560), new(26, 12), 14)],
        [Place.Hangar] = [(new(0, 0, -716), new(36, 48), 89)],
        [Place.Research] = [(new(-300, 0, -585), new(26, 15), 16)],
        [Place.Crew] = [(new(-352, 0, -520), new(24, 13), 14)],
        [Place.Observatory] = [(new(-392, 0, -330), new(20, 20), 36)],
        [Place.Office] = [(new(-190, 0, -560), new(32, 13), 16), (new(-190, 0, -520), new(12.5f, 12.5f), 15)],
    };
    private static readonly Dictionary<Place, Viewpoint> Visits = new()
    {
        [Place.Missions] = new(new(118, 8, -560), .55, .1, 88), [Place.Hangar] = new(new(0, 40, -700), .5, .06, 190),
        [Place.Research] = new(new(-300, 8, -585), -.5, .13, 92),
        [Place.Crew] = new(new(-352, 7, -520), -.35, .12, 84), [Place.Observatory] = new(new(-392, 20, -330), .75, -.02, 74),
        [Place.Office] = new(new(-190, 8, -545), .35, .14, 96),
    };
    internal static readonly Viewpoint Overview = new(new(-285, 14, -352), -1.35, .125, 425);

    private readonly GameServices _services; private readonly FlightView _view; private readonly FlightCamera _camera =
        new() { FieldOfView = .80 }; private readonly LaunchSite _site; private readonly Vec3d _origin; private readonly QuatD _frame;
    private readonly Career _career; private readonly CraftLoadout _craft; private string? _world;
    private Viewpoint _from, _to; private double _travel = 1, _drift, _spareSeconds, _asked;
    internal FlightSession Session { get; private set; }
    private CelestialBody Home => Session.System[_site.Body];

    internal CentreScene(GameServices services, Career career)
    {
        _services = services; _career = career; _view = new(services); _craft = Standing(services, career.Journal.LastCraft);
        _site = career.Campaign.Content.World.Site(career.Campaign.Content.Rules.HomeSite);
        Session = Open(); Vec3d up = _site.BodyFixedDirection; _origin = up * Home.SurfaceRadiusAt(up);
        _frame = FlightCameraFrame.Upright(up, Vec3d.UnitY); _from = _to = Overview;
        ShowTime(career.State.TimeSeconds);
    }

    /// <summary>The craft launched last if its parts still exist, or the first ready-made one.</summary>
    private static CraftLoadout Standing(GameServices services, CraftDesign? last)
    {
        foreach (var design in PartCatalog.StockCrafts(services.Content).OrderByDescending(d => d.Id == "firefly").Prepend(last)
            .OfType<CraftDesign>())
            try { return services.Parts.Build(design); } catch (InvalidDataException) { }
        return CraftLoadout.FromStack([services.Parts.Parts.First(p => p.IsCommand)]);
    }

    private FlightSession Open()
    {
        _world = _career.State.World;
        try
        {
            var now = _career.Campaign.Preview(_craft, site: _site.Id);
            _spareSeconds = now.Clock.CurrentSeconds - _career.State.TimeSeconds; return now;
        }
        // A universe that does not open, perhaps for want of a mod, is a problem for the next launch and not for the view.
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            var untouched = new FlightSession(_services.Content, _career.Campaign.Content.World, _craft, LaunchKind.Pad, "On display", _site.Id);
            _spareSeconds = untouched.Clock.CurrentSeconds; return untouched;
        }
    }

    /// <summary>Moves the scene's clock on to a career time. It never goes back.</summary>
    /// <param name="settled">Time has stopped passing quickly: the view has to be there now, and to know what the campaign knows.</param>
    internal void ShowTime(double seconds, bool settled = false)
    {
        _asked = seconds; Follow();
        if (settled && (Behind * FlightSession.TickSeconds > 60 || !ReferenceEquals(_world, _career.State.World))) { Session = Open(); Follow(); }
    }
    /// <summary>True while the scene is still on its way to the time that was asked for.</summary>
    internal bool Catching => Behind * FlightSession.TickSeconds > 5;
    /// <summary>Goes back to the career's own time after somebody has borrowed the scene for another.</summary>
    internal void Return() { Session = Open(); ShowTime(_career.State.TimeSeconds); }
    private long Behind => (long)((_asked + _spareSeconds) / FlightSession.TickSeconds) - Session.Clock.TickCount;

    /// <summary>In short steps: one that runs into two worlds passing close goes on tick by tick, and that is slow.</summary>
    private void Follow()
    {
        long ticks = Behind, since = Stopwatch.GetTimestamp(); var worlds = Session.Bodies;
        while (ticks > 0 && Stopwatch.GetElapsedTime(since).TotalMilliseconds < 8)
        {
            long done = Session.Controller.Advance(Math.Min(ticks, worlds.NBodyWindows.Count > 0 ? 50 : worlds.Events is null ? 1_000_000 : 2500));
            if (done <= 0) break; ticks -= done;
        }
    }

    /// <summary>Sine of the sun's height above the horizon at a career time.</summary>
    internal double SunAt(double seconds)
    {
        double t = seconds + _spareSeconds; var home = Home;
        Vec3d up = home.Rotation?.ToParentRelative(_site.BodyFixedDirection, t) ?? _site.BodyFixedDirection;
        // By its orbit alone: while worlds pull at each other their positions cannot be asked for in advance.
        var at = Vec3d.Zero; for (var b = home; b is { Orbit: { } orbit }; b = b.Parent!) at += OrbitalMechanics.ToStateVectors(orbit, t).Position;
        return -Vec3d.Dot(up.Normalized(), at.Normalized());
    }
    /// <summary>The part of the day in a word. Clock time drifts against the sun over the year; people go by the window.</summary>
    internal string HourAt(double seconds)
    {
        double sun = SunAt(seconds); bool rising = SunAt(seconds + 120) > sun;
        return sun < -.12 ? "night"
            : sun < .1 ? rising ? "dawn" : "dusk" : sun > .93 ? "midday" : rising ? "morning" : sun > .35 ? "afternoon" : "evening";
    }
    /// <summary>Next time after <paramref name="now"/> at which the sun has just cleared the horizon. When the calendar is about to turn its page, after that: a night slept through is another day.</summary>
    internal double NextMorning(double now, double daySeconds)
    {
        double sunrise = NextSun(now, daySeconds, .12, rising: true), page = Math.Ceiling(sunrise / daySeconds) * daySeconds;
        return Math.Floor(now / daySeconds) == Math.Floor(sunrise / daySeconds) && page - sunrise < daySeconds / 8 ? page + 1 : sunrise;
    }
    /// <summary>Next time at which the sun passes a height, given as its sine, on the way up or down.</summary>
    internal double NextSun(double now, double daySeconds, double height, bool rising)
    {
        double step = daySeconds / 180, before = SunAt(now + step);
        for (int i = 2; i < 400; i++)
        {
            double t = now + step * i, sun = SunAt(t); if (rising ? before < height && sun >= height : before > height && sun <= height) return t;
            before = sun;
        }
        return now + daySeconds;
    }

    // ---- the camera -----------------------------------------------------

    internal void Visit(Place? place) => GoTo(place is { } p ? Visits[p] : Overview);
    internal void GoTo(in Viewpoint to) { _from = Now; _to = to; _travel = 0; }
    internal void Settle() => _travel = 1;
    private Viewpoint Now => Viewpoint.Blend(_from, _to, Smooth(_travel));
    private static double Smooth(double t) => t * t * t * (t * (6 * t - 15) + 10);

    internal void Update(double seconds) { _travel = Math.Min(1, _travel + seconds / 1.5); _drift += seconds; Follow(); _view.Tick(Session); }

    internal void Draw()
    {
        // The slow breathing of somebody standing at a window, not of a drone.
        var v = Now; DrawFrom(v with { Yaw = v.Yaw + Math.Sin(_drift * .043) * .07, Pitch = v.Pitch + Math.Sin(_drift * .031 + 1) * .012,
            Distance = v.Distance * (1 + Math.Sin(_drift * .037) * .02) });
    }

    /// <summary>Shows the cape from a place somebody has chosen.</summary>
    /// <param name="aside">Moves the subject to the right by this share of half the window's width.</param>
    internal void DrawFrom(in Viewpoint v, double aside = 0)
    {
        double time = Session.Clock.CurrentSeconds; var home = Home;
        var spin = home.Rotation?.OrientationAt(time) ?? QuatD.Identity; Vec3d centre = home.AbsolutePosition(time);
        _camera.Yaw = v.Yaw; _camera.Pitch = v.Pitch; _camera.Distance = v.Distance; _camera.Focus = World(v.Focus);
        _camera.Up = spin.Rotate(_site.BodyFixedDirection); _camera.Axis = home.Rotation?.SpinAxis ?? Vec3d.UnitY;
        _camera.Focus -= _camera.Orientation.Rotate(Vec3d.UnitX) * (aside * Aspect * Math.Tan(_camera.FieldOfView / 2) * v.Distance);
        Vec3d eye = _camera.Position - centre, fixedEye = (home.Rotation?.ToBodyFixed(eye, time) ?? eye).Normalized();
        double floor = home.SurfaceRadiusAt(fixedEye) + 2.5;
        if (eye.Length < floor) _camera.Focus += eye.Normalized() * (floor - eye.Length);
        _view.Draw(Session, _camera, 1, false); _view.Finish();
    }

    private double Aspect => _services.Renderer.Width / (double)Math.Max(1, _services.Renderer.Height);
    private readonly FlightCamera _free = new();
    /// <summary>Shows whatever can be seen from a point in space.</summary>
    internal void DrawFrom(in Framing f)
    {
        _free.FieldOfView = f.FieldOfView; _free.Up = f.Up; _free.Axis = f.Look; _free.Yaw = _free.Pitch = 0; _free.Distance = 1; _free.Focus = f.Eye + f.Look;
        _view.Draw(Session, _free, 1, true); _view.Finish();
    }

    private readonly FlightCamera _globe = new() { FieldOfView = .5 }; private (CelestialBody? Body, double Reach) _shown; private double _sunny;

    /// <summary>Shows a world in place of the cape, lit as it is at this moment, seen from its sunny side
    /// or over its latest crater if that is in daylight.</summary>
    /// <param name="turn">How far the viewer has walked round it, radians.</param>
    /// <param name="centre">Where its middle goes across the window, 0 to 1.</param>
    /// <param name="size">Share of the window's height it fills.</param>
    /// <param name="round">Fits this far around it into that size instead, metres, and looks down on it: for a ring.</param>
    internal void DrawGlobe(CelestialBody body, double turn, double centre, double size, double round = 0)
    {
        double time = Session.Clock.CurrentSeconds, reach = Math.Tan(_globe.FieldOfView / 2);
        Vec3d at = body.AbsolutePosition(time), light = (Session.System.Root.AbsolutePosition(time) - at).Normalized();
        _globe.Up = _globe.Axis = body.Rotation?.SpinAxis ?? Vec3d.UnitY; _globe.Pitch = round > 0 ? .42 : .16;
        if (_shown != (body, round))
        {
            _shown = (body, round); double best = -2, aside = .85;
            if (round <= 0 && body.Craters.Count > 0)
            {
                Vec3d scar = body.Craters[^1].BodyFixedDirection; scar = (body.Rotation?.ToParentRelative(scar, time) ?? scar).Normalized();
                if (Vec3d.Dot(scar, light) > .1) { light = scar; aside = .25; }
            }
            for (double yaw = 0; yaw < 2 * Math.PI; yaw += .04)
            {
                _globe.Yaw = yaw; double facing = Vec3d.Dot(_globe.Orientation.Rotate(Vec3d.UnitZ), light);
                if (facing > best) { best = facing; _sunny = yaw + aside; }
            }
        }
        _globe.Yaw = _sunny + turn; _globe.Distance = Math.Max(round, body.Radius) / Math.Sin(Math.Atan(size * reach));
        _globe.Focus = at; _globe.Focus -= _globe.Orientation.Rotate(Vec3d.UnitX) * ((centre * 2 - 1) * Aspect * reach * _globe.Distance);
        _view.Draw(Session, _globe, 1, true); _view.Finish();
    }

    private Vec3d World(in Vector3 local)
    {
        double time = Session.Clock.CurrentSeconds; var home = Home; var spin = home.Rotation?.OrientationAt(time) ?? QuatD.Identity;
        return home.AbsolutePosition(time) + spin.Rotate(_origin + _frame.Rotate(new Vec3d(local.X, local.Y, local.Z)));
    }
    /// <summary>Where a point of the site appears, in design units.</summary>
    internal bool TryProject(in Vector3 local, out Vector2 at)
    { bool ahead = _services.Renderer.TryProject(World(local), out var pixel); at = _services.Ui.FramebufferToOverlay(pixel); return ahead; }

    public void Dispose() => _view.Dispose();
}
