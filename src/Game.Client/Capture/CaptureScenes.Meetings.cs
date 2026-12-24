using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Client.Visuals;
using Game.Core.Flight;

namespace Game.Client.Capture;

/// <summary>Two worlds that meet, in a real flight of a set that is on the start screen, at any second one likes.</summary>
internal static partial class CaptureScenes
{
    /// <summary>A flight seen from a place that hangs over a world, not turning with it.</summary>
    private sealed class HighSeat(GameServices services, FlightSession session, Func<FlightSession, (Vec3d Focus, Vec3d Toward, double Distance, Vec3d Up)> seat, bool ticking) : IScreen
    {
        private readonly FlightView _view = new(services);
        public void Tick() { if (!ticking) return; session.Tick(); _view.Tick(session); }
        public void Render(double alpha)
        {
            var (focus, toward, distance, up) = seat(session); Vec3d axis = Math.Abs(Vec3d.Dot(up, Vec3d.UnitY)) < .95 ? Vec3d.UnitY : Vec3d.UnitX, local = FlightCameraFrame.Upright(up, axis).Conjugate().Rotate(toward);
            var camera = new FlightCamera { MinDistance = 3, Focus = focus, Up = up, Axis = axis, Distance = distance, Yaw = Math.Atan2(local.X, local.Z), Pitch = Math.Asin(Math.Clamp(local.Y, -1, 1)) };
            _view.Draw(session, camera, 1, map: false); _view.Finish();
        }
        public void Dispose() => _view.Dispose();
    }

    /// <summary>For the benchmark: Luna a few seconds from Terra. She is sent an hour before and not half a day, for whoever waits.</summary>
    internal static IScreen Worlds(GameServices services)
    {
        var flight = FlightScreen.StockFlight(services, LaunchKind.Orbit); double now = flight.Clock.CurrentSeconds;
        flight.Bodies.AddEvents(EventScenario.LoadFromJson("{\"events\":[{\"id\":\"soon\",\"trigger\":{\"type\":\"atTime\",\"seconds\":" + (now + 1).ToString("R") + "},\"effects\":[{\"type\":\"promoteNBody\",\"bodies\":[\"Terra\",\"Luna\"],\"aim\":{\"body\":\"Luna\",\"at\":\"Terra\",\"afterSeconds\":3600,\"impactParameter\":0.65}}]}]}", flight.System));
        for (int guard = 0; guard < 400000 && !(flight.ComingCollision is { } c && c.TimeSeconds - flight.Clock.CurrentSeconds < 7); guard++) { flight.RequestedWarp = flight.ComingCollision is { } near && near.TimeSeconds - flight.Clock.CurrentSeconds < 100 ? 1 : 100; flight.Tick(); }
        return new FlightScreen(services, flight);
    }
    /// <summary>A second and a half with the craft, a quarter of a minute as it is, then the fire round the globe until the ground is another one, then three hours in which the air fills with dust.</summary>
    internal static void Worlds(IScreen screen, int frame)
    {
        var flight = (FlightScreen)screen; if (frame == 90) flight.WatchEvent(); flight.Session.RequestedWarp = frame < 900 ? 1 : frame < 1500 ? 50 : 1000; flight.FixedTick();
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> MeetingFilmScenes()
    {
        static double Number(string name, double usual) => double.TryParse(Environment.GetEnvironmentVariable(name), out double v) ? v : usual;
        double age = Number("MEET_AGE", 60); int frames = (int)Number("MEET_FRAMES", 24);
        // MEET_ON is a world to stand on instead of the pad at home, MEET_LAT and MEET_LON the place. With MEET_SEA it is the nearest open water, and a capsule floats in it.
        static bool Afloat() => Number("MEET_SEA", 0) > 0;
        static string Elsewhere() => Afloat() ? "Sea" : Environment.GetEnvironmentVariable("MEET_ON") ?? "";
        static FlightSession Swimmer(GameServices s) { var (lat, lon) = OpenWater(s, "Terra", Number("MEET_LAT", 0), Number("MEET_LON", 139.2)); return Visiting(s, new("swimmer", "Swimmer", Capsule), "Terra", lat, lon, 30); }
        // Until shortly before they touch; a flight that is there already is remembered, see SPACE_EVENT_CACHE.
        static FlightSession Eve(GameServices services, LaunchKind launch, string set)
        {
            double eve = Number("MEET_EVE", 95); string? memory = Environment.GetEnvironmentVariable("SPACE_EVENT_CACHE") is { Length: > 0 } folder ? Path.Combine(folder, $"meet-{set}-{launch}{Elsewhere()}{(eve == 95 ? "" : $"-{eve:0}")}.json") : null; if (memory is not null && File.Exists(memory)) return FlightSession.Load(services.Content, File.ReadAllText(memory));
            var flight = launch == LaunchKind.Pad && Afloat() ? Swimmer(services) : launch == LaunchKind.Pad && Elsewhere().Length > 0 ? FlightSession.Begin(services.Content, StartPlan.Home(services.Content), services.Parts.Build(Ferry(services)), new FlightStart(StartPlan.Home(services.Content).Id, Elsewhere(), StartWay.Ground).At(Number("MEET_LAT", 0), Number("MEET_LON", 0)), "Pathfinder").Session : FlightScreen.StockFlight(services, launch); flight.AddEvents(set);
            for (int guard = 0; guard < 4000000 && !(flight.ComingCollision is { } c && c.TimeSeconds - flight.Clock.CurrentSeconds < eve); guard++) { flight.RequestedWarp = flight.Bodies.NBodyWindows.Count > 0 ? 1000 : 100000; flight.Tick(); }
            flight.RequestedWarp = 1; if (memory is not null) File.WriteAllText(memory, flight.Save()); return flight;
        }
        static FlightSession At(GameServices services, LaunchKind launch, string set, double age)
        {
            var flight = Eve(services, launch, set); double until = flight.ComingCollision is { } c ? c.TimeSeconds : 0; for (int guard = 0; guard < 20000 && until == 0; guard++) { flight.Tick(); until = flight.ComingCollision?.TimeSeconds ?? 0; }
            double Goal() => (flight.Bodies.Collisions.Count > 0 ? flight.Clock.EpochSeconds + flight.Bodies.Collisions[^1].Tick * flight.Clock.FixedDeltaTime : until) + age;
            for (int guard = 0; guard < 4000000 && Goal() - flight.Clock.CurrentSeconds is > .01 and var left; guard++) { flight.RequestedWarp = flight.Bodies.Collisions.Count == 0 && age > 0 ? 1 : (long)Math.Pow(10, Math.Clamp(Math.Floor(Math.Log10(Math.Max(1, left / .06))), 0, 6)); flight.Tick(); }
            Compass(flight); flight.RequestedWarp = 1; Console.WriteLine($"  {flight.Clock.CurrentSeconds - (Goal() - age):N2} s after contact, warp {flight.AppliedWarp}; {string.Join(", ", flight.Bodies.DebrisFields.Select(f => $"{f.Particles.Count} pieces round {f.Parent.Name}"))}"); return flight;
        }
        // Where to look from the craft: heading, height over the horizon and distance of the other world, or of the place where it came down.
        static void Compass(FlightSession f)
        {
            double now = f.Clock.CurrentSeconds; Vec3d craft = f.Vessel.AbsolutePosition(now), middle = f.Vessel.Parent.AbsolutePosition(now), up = (craft - middle).Normalized(), axis = f.Vessel.Parent.Rotation?.SpinAxis ?? Vec3d.UnitY, east = Vec3d.Cross(axis, up).Normalized(), north = Vec3d.Cross(up, east);
            void Say(string what, in Vec3d at) { Vec3d to = at - craft; Console.WriteLine($"  {what}: heading {Math.Atan2(Vec3d.Dot(to, east), Vec3d.Dot(to, north)) * 180 / Math.PI:N0}, {Math.Asin(Vec3d.Dot(to.Normalized(), up)) * 180 / Math.PI:N0} degrees up, {to.Length / 1000:N0} km, {Math.Acos(Math.Clamp(Vec3d.Dot((at - middle).Normalized(), up), -1, 1)) * 180 / Math.PI:N0} degrees round"); }
            if (f.ComingCollision is { } next) Say(next.Smaller.Name, next.Smaller.AbsolutePosition(now)); Say("sun", f.System.SunOver(craft, now).AbsolutePosition(now));
            if (Meetings.Of(f) is [.., var struckAt]) Console.WriteLine($"  site at latitude, longitude {Game.Core.Flight.Geography.FromDirection(struckAt.Larger.Site)}, new ground after {struckAt.Film.Renewed:N1} s");
            if (Meetings.Of(f) is [.., var met] && f.System.Bodies.FirstOrDefault(b => b.Name == met.Larger.Name) is { } struck) { Vec3d c = struck.AbsolutePosition(now), light = (f.System.SunOver(c, now).AbsolutePosition(now) - c).Normalized(), n = met.Film.Normal; Console.WriteLine($"  met {Math.Acos(Vec3d.Dot(light, n)) * 180 / Math.PI * Math.Sign(Vec3d.Dot(Vec3d.Cross(light, n), Vec3d.UnitY)):N0} degrees from noon, positive is evening"); }
            if (Meetings.Of(f) is [.., var m] && f.System.Bodies.FirstOrDefault(b => b.Name == m.Larger.Name) is { } one) { Vec3d site = m.Film.Over(now - m.Contact) * one.Radius; Say("site", one.AbsolutePosition(now) + (one.Rotation?.ToParentRelative(m.Larger.Site, now) ?? site) * one.Radius); }
        }
        // From the larger world's side: MEET_LOOK degrees round from the line to the smaller one, MEET_HIGH over its path.
        Func<FlightSession, (Vec3d, Vec3d, double, Vec3d)> Over(double far, double look, double high, double forward) => f =>
        {
            double now = f.Clock.CurrentSeconds; var (centre, normal, onward, radius) = Line(f, now); Vec3d side = Vec3d.Cross(normal, onward).Normalized(), sun = f.System.SunOver(centre, now).AbsolutePosition(now) - centre; if (Vec3d.Dot(side, sun) < 0) side = -side;
            double a = Number("MEET_LOOK", look) * Math.PI / 180, b = Number("MEET_HIGH", high) * Math.PI / 180; return (centre + normal * (Number("MEET_AT", forward) * radius), (side * (Math.Cos(a) * Math.Cos(b)) + normal * (Math.Sin(a) * Math.Cos(b)) + onward * Math.Sin(b)).Normalized(), Number("MEET_FAR", far) * radius, onward);
        };
        // What each pass of the last picture cost, with MEET_COSTS=1. SPACE_WORLD_FRAMES=300 lets the card wake up first.
        static void Costs(Game.Rendering.SceneRenderer r, int frame)
        {
            if (Number("MEET_COSTS", 0) == 0) return; r.TimingsEnabled = r.TimingsWait = true;
            if (frame == WorldFrames - 1) Console.WriteLine($"  {r.Timings.Sum(t => t.Milliseconds):N2} ms GPU: {string.Join("  ", r.Timings.Select(t => $"{t.Name} {t.Milliseconds:N3}"))}");
        }
        static (Vec3d Centre, Vec3d Normal, Vec3d Onward, double Radius) Line(FlightSession f, double now)
        {
            if (Meetings.Of(f) is [.., var m]) { double age = now - m.Contact; Vec3d c = f.System.Bodies.FirstOrDefault(b => b.Name == m.Larger.Name)?.AbsolutePosition(now) ?? default; return (c - m.Behind(age), m.Film.Normal, m.Film.Onward, m.Film.Radius); }
            var n = f.ComingCollision!.Value; var one = n.Larger.AbsoluteState(now); var two = n.Smaller.AbsoluteState(now); Vec3d to = (two.Position - one.Position).Normalized(), moves = two.Velocity - one.Velocity; moves -= to * Vec3d.Dot(moves, to); return (one.Position, to, moves.Normalized(), n.Larger.Radius);
        }
        foreach (var (name, set) in new[] { ("luna", "luna-falls"), ("pebble", "pebble-falls"), ("moons", "moons-meet") })
        {
            yield return new($"meet-{name}-high", s => new HighSeat(s, At(s, LaunchKind.Orbit, set, age), Over(4.4, 40, 12, .35), false), null, WorldFrames);
            Game.Rendering.SceneRenderer? renderer = null; yield return new($"meet-{name}-ground", s =>
            {
                renderer = s.Renderer;
                var screen = new FlightScreen(s, At(s, LaunchKind.Pad, set, age)); screen.Hud.Visible = Number("MEET_HUD", 0) > 0; screen.Camera.Yaw = -Number("MEET_HEADING", 90) * Math.PI / 180; screen.Camera.Pitch = Number("MEET_PITCH", -12) * Math.PI / 180; screen.Camera.Distance = Number("MEET_FAR", 60); return screen;
            }, (_, frame) => Costs(renderer!, frame), WorldFrames);
            yield return new($"meet-{name}-watch", s => { var screen = new FlightScreen(s, At(s, Number("MEET_PAD", 0) > 0 ? LaunchKind.Pad : LaunchKind.Orbit, set, age)); if (Number("MEET_MAP", 0) is > 0 and var wide) { screen.ToggleMap(); screen.Map.Settle(wide); } else if (Number("MEET_HUD", 0) == 0) screen.WatchEvent(); return screen; }, (screen, _) => { if (age < 300 && Number("MEET_STILL", 0) == 0) ((FlightScreen)screen).FixedTick(); }, frames);
        }
    }
}
