using System;
using System.Runtime;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Capture;

/// <summary>One scripted route. <paramref name="Step"/> runs before each frame, as in a capture scene.</summary>
/// <param name="WarmUp">Frames at the start that are reported apart: loading a view from nothing is not a hitch.</param>
internal sealed record BenchmarkRoute(string Name, Func<GameServices, IScreen> Create, Action<IScreen, int> Step, int Frames, int WarmUp = 60);

/// <summary>Flies scripted routes in a hidden window at 60 frames a second and reports what each frame cost.</summary>
/// <remarks>Frames are paced like on a real display, so background work gets the time it would get in play,
/// but the wait is not counted: a frame's time runs from the start of its update until its picture is handed over.</remarks>
internal sealed class Benchmark(IReadOnlyList<BenchmarkRoute> routes)
{
    private const double FrameSeconds = 1.0 / 60; private static readonly bool Rush = Environment.GetEnvironmentVariable("SPACE_BENCHMARK_RUSH") == "1";
    private readonly record struct Sample(double Total, double Update, double Render, double Ui, double Gpu, long Allocated, int Tiles, int Missing, double Compiling, long Methods);
    private readonly List<Sample> _samples = [];
    private readonly Dictionary<string, double> _passes = [];
    private readonly Dictionary<string, List<(double Milliseconds, int Frame)>> _longest = [];
    private int _route = -1, _frame, _tiles; private long _start, _updated, _rendered, _drawn, _allocated; private (int, int, int) _collections; private TimeSpan _paused;
    private TimeSpan _compiling; private long _methods;
    private double _ready; private bool _started, _finished;

    internal static readonly IReadOnlyList<BenchmarkRoute> All =
    [
        new("menu", s => new MainMenuScreen(s), (screen, _) => screen.FixedTick(), 240), new("launch", s => CaptureScenes.StageFlight(s, LaunchKind.Pad, 0), Launch, 3400), new("luna-low", s => new RouteScreen(s, LunaLow), RouteScreen.Advance, 1800), new("luna-landing", s => new RouteScreen(s, LunaLanding), RouteScreen.Advance, 1800),
        // Worlds with several patterns of ground on top of each other.
        new("rust-landing", s => new RouteScreen(s, (system, t) => Landing(system["Rust"], -12.4, 113.4, 60, t)), RouteScreen.Advance, 1800), new("forge-landing", s => new RouteScreen(s, (system, t) => Landing(system["Forge"], 13.8, 23, 60, t)), RouteScreen.Advance, 1800),
        new("terra-low", s => new RouteScreen(s, TerraLow), RouteScreen.Advance, 1500), new("map-switch", s => CaptureScenes.StageFlight(s, LaunchKind.Orbit, 1), MapSwitch, 960), new("plumes", s => new PlumeScreen(s), (screen, _) => screen.FixedTick(), 60 + PlumeScreen.Shots * PlumeScreen.Each), new("warp", s => CaptureScenes.StageFlight(s, LaunchKind.Orbit, 1), Warp, 1200),
        // The first light of a strike and the minute of glow after it.
        new("strike", s => CaptureScenes.All["strike-60"].Create(s), (screen, frame) => CaptureScenes.All["strike-60"].Step!(screen, frame), 1200),
        // Two worlds that run into each other: contact, the front, the ground that takes the place of the old one.
        new("worlds", CaptureScenes.Worlds, CaptureScenes.Worlds, 2100),
        // Out of the system, out of the galaxy and back, and down to the face of a sun.
        new("galaxy", s => CaptureScenes.All["map-far"].Create(s), (screen, frame) => { var map = ((Screens.FlightScreen)screen).Map; map.Settle(Math.Pow(10, 13 + 9 * Math.Abs(Math.Sin(frame * Math.PI / 600)))); }, 900),
        new("sun", s => CaptureScenes.Sun(s, "Sun", 60), (screen, frame) => CaptureScenes.Approach(screen, 1.05 + 30 * Math.Pow(Math.Cos(frame * Math.PI / 900), 4)), 900),
        // Every world of the list in turn, a second each.
        new("start", CaptureScenes.All["start-terra"].Create, (screen, frame) => { if (frame % 60 != 0) return; var choice = ((Screens.Start.StartScreen)screen).Choice; var all = choice.System.System.Bodies.ToArray(); choice.Pick(choice.System, all[frame / 60 % all.Length]); ((Screens.Start.StartScreen)screen).Meet(); }, 1100), Opening(),
    ];
    /// <summary>From the main menu to the list of worlds, as a player comes to it for the first time.</summary>
    private static BenchmarkRoute Opening()
    {
        GameServices? services = null;
        return new("opening", s => { services = s; return new MainMenuScreen(s); }, (screen, frame) => { if (frame == 300) GameFlow.Sandbox(services!); else if (screen is MainMenuScreen) screen.FixedTick(); }, 600);
    }
    internal static Benchmark? Named(string name) => name == "all" ? new(All) : All.Where(r => r.Name == name).ToArray() is { Length: > 0 } some ? new(some) : null;

    private BenchmarkRoute Route => routes[_route];
    private static double Milliseconds(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

    /// <summary>Call first thing every frame. Returns the next screen when a route begins; sets <paramref name="done"/> after the last.</summary>
    internal IScreen? BeginFrame(GameServices services, out bool done)
    {
        long now = Stopwatch.GetTimestamp(); done = _finished; if (done) return null; IScreen? next = null; var renderer = services.Renderer;
        if (_started)
        {
            _samples.Add(new(Milliseconds(_start, now), Milliseconds(_start, _updated), Milliseconds(_updated, _rendered), Milliseconds(_rendered, _drawn), renderer.LastGpuMilliseconds, GC.GetTotalAllocatedBytes() - _allocated, renderer.TilesBuilt - _tiles, renderer.TilesMissing,
                (JitInfo.GetCompilationTime(true) - _compiling).TotalMilliseconds, JitInfo.GetCompiledMethodCount(true) - _methods));
            if (_samples.Count == 1) _ready = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;
            if (_frame > Route.WarmUp) foreach (var pass in renderer.Timings)
            {
                _passes[pass.Name] = _passes.GetValueOrDefault(pass.Name) + pass.Milliseconds; if (!renderer.TimePieces || pass.Longest <= 0) continue;
                if (!_longest.TryGetValue(pass.Name, out var times)) _longest[pass.Name] = times = []; times.Add((pass.Longest, _frame));
            }
            // Single draws are timed at full speed, or the GPU lowers its clock and everything looks several times longer. For the same reason two versions can only be compared in a rush.
            bool rush = renderer.TimePieces || Rush; double left = rush ? 0 : FrameSeconds * 1000 - Milliseconds(_start, Stopwatch.GetTimestamp()); if (left > 1) Thread.Sleep((int)left); while (!rush && Milliseconds(_start, Stopwatch.GetTimestamp()) < FrameSeconds * 1000) Thread.SpinWait(50);
        }
        if (!_started || _frame >= Route.Frames)
        {
            if (_started) Report(renderer); if (++_route >= routes.Count) { _route--; _started = false; _finished = done = true; return null; }
            renderer.TimingsEnabled = true; renderer.TimingsWait = Rush; long loading = Stopwatch.GetTimestamp(); next = Route.Create(services); Console.WriteLine($"{Route.Name}: screen built in {Milliseconds(loading, Stopwatch.GetTimestamp()):N0} ms");
            _samples.Clear(); _passes.Clear(); _longest.Clear(); _frame = 0; _started = true; _collections = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)); _paused = GC.GetTotalPauseDuration();
        }
        _start = Stopwatch.GetTimestamp(); _allocated = GC.GetTotalAllocatedBytes(); _tiles = renderer.TilesBuilt;
        _compiling = JitInfo.GetCompilationTime(true); _methods = JitInfo.GetCompiledMethodCount(true); return next;
    }
    internal void Step(IScreen screen) => Route.Step(screen, _frame++);
    internal void Updated() => _updated = Stopwatch.GetTimestamp();
    internal void Rendered() => _rendered = Stopwatch.GetTimestamp();
    internal void Drawn() => _drawn = Stopwatch.GetTimestamp();

    private void Report(SceneRenderer renderer)
    {
        if (_route == 0) Console.WriteLine($"{renderer.DeviceName}, {renderer.Width}x{renderer.Height}, {renderer.Quality}; first frame shown {_ready:N2} s after the process started");
        var warm = _samples.Take(Route.WarmUp).ToArray(); var steady = _samples.Skip(Route.WarmUp).ToArray(); int n = steady.Length;
        string Spread(Func<Sample, double> of) { var v = steady.Select(of).Order().ToArray(); double At(double p) => v[Math.Min(n - 1, (int)(p * n))]; return $"p50 {At(.5),6:N2}  p95 {At(.95),6:N2}  p99 {At(.99),6:N2}  max {v[^1],7:N2}"; }
        Console.WriteLine($"== {Route.Name}: {n} frames\n   CPU ms   {Spread(s => s.Total)}   over 16.7 ms: {steady.Count(s => s.Total > 16.7)}, over 25 ms: {steady.Count(s => s.Total > 25)}");
        Console.WriteLine($"   GPU ms   {Spread(s => s.Gpu)}\n   by pass  " + string.Join("  ", _passes.OrderByDescending(p => p.Value).Take(9).Select(p => $"{p.Key} {p.Value / n:N2}")));
        // Another program's turn on the GPU counts into whichever draw it interrupts. A draw that is slow by itself is slow for some frames on end.
        static (double Milliseconds, int Frame) Lasting(List<(double Milliseconds, int Frame)> times)
        {
            var worst = times[0]; for (int i = 1; i + 1 < times.Count; i++) { double a = times[i - 1].Milliseconds, b = times[i].Milliseconds, c = times[i + 1].Milliseconds, middle = Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c)); if (i == 1 || middle > worst.Milliseconds) worst = (middle, times[i].Frame); }
            return worst;
        }
        foreach (var (name, times) in _longest.OrderByDescending(p => Lasting(p.Value).Milliseconds))
        {
            var (lasting, frame) = Lasting(times); times.Sort(); string At(int rank) => times[rank].Milliseconds.ToString("N3").PadLeft(6);
            Console.WriteLine($"   longest  {name,-12} p50 {At(times.Count / 2)}  p99 {At(times.Count * 99 / 100)}  peak {lasting,6:N3} near frame {frame,4}  (interrupted {At(times.Count - 1)}) ms for a single draw");
        }
        Console.WriteLine($"   memory   {steady.Average(s => s.Allocated) / 1024:N0} KB a frame (worst {steady.Max(s => s.Allocated) / 1048576.0:N1} MB); collections {GC.CollectionCount(0) - _collections.Item1}/{GC.CollectionCount(1) - _collections.Item2}/{GC.CollectionCount(2) - _collections.Item3}, paused {(GC.GetTotalPauseDuration() - _paused).TotalMilliseconds:N0} ms");
        Console.WriteLine($"   tiles    {steady.Sum(s => (long)s.Tiles):N0} built, worst frame {steady.Max(s => s.Tiles)}, {renderer.ResidentTiles} resident, missing {steady.Average(s => s.Missing):N0} a frame (worst {steady.Max(s => s.Missing)}); {renderer.Stats.DrawCalls} draws, {renderer.Stats.Triangles / 1000:N0}k triangles");
        Console.WriteLine($"   warm-up  first frame {warm[0].Total:N0} ms, worst after {warm.Skip(1).Max(s => s.Total):N1} ms");
        foreach (var (s, i) in _samples.Select((s, i) => (s, i)).Skip(Route.WarmUp).OrderByDescending(x => x.s.Total).Take(4))
            Console.WriteLine($"   slow     frame {i}: {s.Total:N1} ms = update {s.Update:N1}, scene {s.Render:N1}, interface {s.Ui:N1}, present {s.Total - s.Update - s.Render - s.Ui:N1}; {s.Tiles} tiles, {s.Allocated / 1024} KB, {s.Compiling:N1} ms compiling {s.Methods} methods");
    }

    // ---- routes ---------------------------------------------------------

    private static void Launch(IScreen screen, int frame)
    {
        var s = (FlightScreen)screen; for (int i = 0; i < (frame < 1200 ? 1 : 4); i++) { CaptureScenes.Ascend(s.Session); s.FixedTick(); }
        s.Camera.Distance = 40 + Math.Min(60, frame * .02); s.Camera.Yaw = frame * .002; s.Camera.Pitch = .25;
    }
    private static void MapSwitch(IScreen screen, int frame) { var s = (FlightScreen)screen; s.FixedTick(); if (frame % 120 == 119) s.ToggleMap(); }
    private static void Warp(IScreen screen, int frame) { var s = (FlightScreen)screen; s.Session.RequestedWarp = frame < 600 ? 100 : 1000; s.Camera.Pitch = .3; s.Camera.Distance = 40; s.FixedTick(); }

    /// <summary>Where the camera is after some seconds: body, body-fixed position, and where it looks.</summary>
    private static Pose LunaLow(StarSystem system, double t) => Along(system["Luna"], 5, -30, 70, 1500 * t, _ => 2000, 14);
    private static Pose TerraLow(StarSystem system, double t) => Along(system["Terra"], -1.2, 137.2, -76, 700 * t, _ => 900, 12);
    private static Pose LunaLanding(StarSystem system, double t) => Landing(system["Luna"], 5, -30, 70, t);
    private static Pose Landing(CelestialBody body, double latitude, double longitude, double heading, double t)
    {
        double left = Math.Max(0, 1 - t / 27), ahead = 24000 * left * left; return Along(body, latitude, longitude, heading, 24000 - ahead, _ => 4 + 11000 * left * left * left, 10 + 22 * left);
    }
    private readonly record struct Pose(CelestialBody Body, Vec3d Local, Vec3d Forward, Vec3d Up);
    private static Pose Along(CelestialBody body, double latitude, double longitude, double heading, double metres, Func<double, double> height, double down)
    {
        Vec3d start = Geography.Direction(latitude, longitude), east = Vec3d.Cross(Vec3d.UnitY, start).Normalized(), north = Vec3d.Cross(start, east); double h = heading * Math.PI / 180, a = metres / body.Radius, pitch = down * Math.PI / 180;
        Vec3d way = east * Math.Sin(h) + north * Math.Cos(h), up = start * Math.Cos(a) + way * Math.Sin(a), forward = way * Math.Cos(a) - start * Math.Sin(a);
        // Held over the smoothed ground, as an autopilot would, so the route itself does not jump.
        double ground = 0; for (int i = -4; i <= 4; i++) ground = Math.Max(ground, body.SurfaceRadiusAt((up + forward * (i * 700 / body.Radius)).Normalized()));
        return new(body, up * (ground + height(metres)), forward * Math.Cos(pitch) - up * Math.Sin(pitch), up);
    }

    /// <summary>Four clusters side by side in nothing: the exhaust from every side and in every density of air, and little else to draw.</summary>
    private sealed class PlumeScreen(GameServices services) : IScreen
    {
        internal const int Shots = 12, Each = 60;
        private readonly Visuals.CraftVisuals _craft = new(services); private int _frame;
        public void FixedTick() => _frame++;
        public void Render(double alpha)
        {
            int shot = Math.Max(0, _frame - 60) / Each % Shots; double pressure = (shot % 3) switch { 0 => 1, 1 => .05, _ => 1e-6 }; var part = services.Parts["heavy-L"];
            // From the side, close up, from below, and from inside the flame.
            Vec3d eye = (shot / 3) switch { 0 => new(0, -12, 60), 1 => new(3, -3, 9), 2 => new(6, -55, 5), _ => new(.5, -11, .5) }, at = shot / 3 == 0 ? new(0, -12, 0) : new(0, 0, 0), back = (eye - at).Normalized();
            var look = QuatD.FromAxisAngle(Vec3d.UnitY, Math.Atan2(back.X, back.Z)) * QuatD.FromAxisAngle(Vec3d.UnitX, Math.Asin(-back.Y));
            services.Renderer.BeginFrame(new SceneView(new(eye, look, Math.PI / 3, .05), new(-9e10, 1.0e11, 1.3e11), 7e8, _frame / 60.0));
            for (int i = 0; i < 4; i++)
            {
                var place = new Vec3d((i % 2 - .5) * 5, 0, (i / 2 - .5) * 5); _craft.DrawPart(part, new WorldTransform(place, QuatD.Identity, 1), new Visuals.PartPresentation(0, .9f));
                _craft.DrawEngine(part, place, QuatD.Identity, -Vec3d.UnitY, 1, Visuals.CraftVisuals.ExpansionAt(pressure), Visuals.CraftVisuals.StyleOf(part), i * 7 + 3);
            }
            services.Renderer.EndFrame();
        }
        public void Dispose() => _craft.Dispose();
    }

    /// <summary>A flight in orbit elsewhere, seen by a camera that follows a route of its own.</summary>
    private sealed class RouteScreen(GameServices services, Func<StarSystem, double, Pose> route) : IScreen
    {
        private readonly FlightView _view = new(services); private readonly FlightSession _session = FlightScreen.StockFlight(services, LaunchKind.Orbit); private double _seconds; private Vec3d _smooth;
        internal static void Advance(IScreen screen, int frame) { var s = (RouteScreen)screen; s._session.Tick(); s._view.Tick(s._session); s._seconds = frame / 60.0; }
        public void Render(double alpha)
        {
            var pose = route(_session.System, _seconds); double time = _session.Clock.CurrentSeconds, height = pose.Local.Length; if (_smooth == default) _smooth = pose.Local;
            Vec3d local = pose.Up * Math.Max(pose.Body.SurfaceRadiusAt(pose.Up) + 3, _smooth.Length + (height - _smooth.Length) * .04); _smooth = local;
            Vec3d centre = pose.Body.AbsolutePosition(time); var turn = pose.Body.Rotation?.OrientationAt(time) ?? QuatD.Identity;
            var camera = new FlightCamera { Up = turn.Rotate(pose.Up), Axis = turn.Rotate(Vec3d.UnitY), Distance = .01, MinDistance = .001 }; Vec3d forward = turn.Rotate(pose.Forward); var frame = FlightCameraFrame.Upright(camera.Up, camera.Axis).Conjugate().Rotate(forward);
            camera.Yaw = Math.Atan2(-frame.X, -frame.Z); camera.Pitch = Math.Asin(-frame.Y); camera.Focus = centre + turn.Rotate(local); _view.Draw(_session, camera, alpha, false); _view.Finish();
        }
        public void Dispose() => _view.Dispose();
    }
}
