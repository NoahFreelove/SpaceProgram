using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    /// <summary>A hand-placed view of celestial bodies with no simulation behind it.</summary>
    private sealed class WorldStage(GameServices services) : IScreen
    {
        internal readonly List<PlanetInstance> Planets = [];
        internal readonly GameServices Services = services;
        internal Vec3d Eye, Sun = new(SceneAu, 0, 0); internal QuatD Look = QuatD.Identity; internal double Fov = Math.PI / 3, Time = 4000;
        internal Action<SceneRenderer>? Extra;
        internal PlanetAppearance Appearance(string id) => Services.Content.Get<PlanetAppearance>("planets", id);

        internal WorldStage Add(string id, in Vec3d at, double radius, QuatD? spin = null, TerrainModel? terrain = null, Func<Vec3d, double>? height = null, double amplitude = 0)
        {
            var look = Appearance(id); double sea = look.Ocean?.LevelMeters ?? double.NegativeInfinity;
            if (terrain is { } t) { height = d => t.HeightAt(d); amplitude = t.AmplitudeMeters; }
            var solid = height; Planets.Add(new(id, at, spin ?? QuatD.Identity, radius, look, solid is null ? null : d => Math.Max(solid(d), sea), amplitude) { SolidHeightAt = solid }); return this;
        }
        /// <summary>Stands over a point of the first body. Heading and pitch in degrees; the sun is placed relative to that horizon.</summary>
        internal WorldStage Stand(double latitude, double longitude, double altitude, double heading, double pitch, double sunElevation, double sunHeading, double sunDistance = SceneAu)
        {
            var body = Planets[0]; Vec3d up = Geography.Direction(latitude, longitude); double ground = body.Radius + (body.HeightAt?.Invoke(up) ?? 0); up = body.Orientation.Rotate(up);
            var frame = FlightCameraFrame.Upright(up, body.Orientation.Rotate(Vec3d.UnitY)); const double deg = Math.PI / 180;
            Eye = body.Position + up * (ground + altitude) + frame.Rotate(Vec3d.UnitX) * Glide; Look = frame * QuatD.FromYawPitchRoll(-heading * deg, pitch * deg, 0);
            double e = sunElevation * deg, h = sunHeading * deg; Sun = body.Position + frame.Rotate(new Vec3d(Math.Cos(e) * Math.Sin(h), Math.Sin(e), -Math.Cos(e) * Math.Cos(h))) * sunDistance; return this;
        }
        /// <summary>Looks at a point with the sun somewhere around it: phase 0 is fully lit, 180 is behind.</summary>
        internal WorldStage Aim(in Vec3d target, in Vec3d eye, double phase, double tilt = 0, double sunDistance = SceneAu)
        {
            Eye = eye; Vec3d back = (eye - target).Normalized(); Look = FlightCameraFrame.Upright(Vec3d.UnitY, Vec3d.UnitZ); var side = Vec3d.Cross(Vec3d.UnitY, back).Normalized(); var up = Vec3d.Cross(back, side);
            Look = FromAxes(side, up, back); double p = phase * Math.PI / 180, t = tilt * Math.PI / 180; Sun = target + (back * Math.Cos(p) + (side * Math.Cos(t) + up * Math.Sin(t)) * Math.Sin(p)) * sunDistance; Eye += side * Glide; return this;
        }
        private static QuatD FromAxes(in Vec3d x, in Vec3d y, in Vec3d z)
        {
            var first = QuatD.FromToRotation(Vec3d.UnitZ, z); Vec3d turned = first.Rotate(Vec3d.UnitX); return QuatD.FromAxisAngle(z, Math.Atan2(Vec3d.Dot(Vec3d.Cross(turned, x), z), Vec3d.Dot(turned, x))) * first;
        }
        public void Update(double frameSeconds) => Time += frameSeconds;
        public void Render(double alpha)
        {
            var r = Services.Renderer; r.TimingsEnabled = true; if (Enum.TryParse<RenderQuality>(Environment.GetEnvironmentVariable("SPACE_WORLD_QUALITY"), true, out var quality)) r.Quality = quality; r.BeginFrame(new SceneView(new CameraState(Eye, Look, Fov, .05), Sun, 6.96e8, Time)); foreach (var planet in Planets) r.DrawPlanet(planet); Extra?.Invoke(r); r.EndFrame();
            if (r.TimePieces && ++_drawn > WorldFrames / 2) foreach (var pass in r.Timings) { if (!_longest.TryGetValue(pass.Name, out var times)) _longest[pass.Name] = times = []; times.Add((pass.Milliseconds, pass.Longest)); }
        }
        private readonly Dictionary<string, List<(double Pass, double Draw)>> _longest = []; private int _drawn;
        internal static void Report(IScreen screen, int frame)
        {
            if (frame != WorldFrames - 1) return;
            foreach (var (name, times) in ((WorldStage)screen)._longest) Console.WriteLine($"  longest {name} pass {times.Select(t => t.Pass).Order().ElementAt(times.Count / 2):N3} draw {times.Select(t => t.Draw).Order().ElementAt(times.Count / 2):N4}");
            var r = ((WorldStage)screen).Services.Renderer; Console.WriteLine($"  {r.DeviceName} {r.Width}x{r.Height} {r.Quality}: {r.Timings.Sum(t => t.Milliseconds):N2} ms GPU, {r.Stats.DrawCalls} draws, {r.Stats.Triangles / 1000}k triangles, {r.ResidentTiles} tiles\n  " + string.Join("  ", r.Timings.Select(t => $"{t.Name} {t.Milliseconds:N2}")));
        }
    }

    private const double SceneAu = 1.496e11;
    // GPU clocks only ramp up under sustained load, so raise this when reading the printed timings.
    private static int WorldFrames => int.TryParse(Environment.GetEnvironmentVariable("SPACE_WORLD_FRAMES"), out int frames) ? frames : 60;
    /// <summary>Metres to move the eye sideways. Two captures a pixel apart show what a still picture hides: shimmer.</summary>
    private static double Glide => double.TryParse(Environment.GetEnvironmentVariable("SPACE_WORLD_GLIDE"), out double metres) ? metres : 0;
    private static readonly TerrainModel TerraGround = new(11, 5200, .42, 12);

    /// <summary>A row of every finish on a slab; at night a row of rising heat under coloured lamps instead.</summary>
    private static WorldStage Showroom(WorldStage stage, bool night)
    {
        var r = stage.Services.Renderer; Mesh ball = r.CreateMesh(MeshGenerators.UvSphere(96, 48)), cube = r.CreateMesh(MeshGenerators.Cube());
        Vec3d up = stage.Eye.Normalized(), ahead = stage.Look.Rotate(-Vec3d.UnitZ); ahead = (ahead - up * Vec3d.Dot(ahead, up)).Normalized(); var side = Vec3d.Cross(ahead, up); var level = QuatD.FromToRotation(Vec3d.UnitY, up); Vec3d floor = stage.Eye - up * 4.2;
        (SurfaceFinish Finish, Vector4 Color, float Metal, float Rough)[] looks =
        [
            (SurfaceFinish.Plain, new(.6f, .6f, .6f, 1), 0, .6f), (SurfaceFinish.PaintedPanels, new(.75f, .75f, .72f, 1), 0, .45f), (SurfaceFinish.BareMetal, new(.62f, .6f, .58f, 1), 1, .35f), (SurfaceFinish.Insulation, new(.85f, .58f, .2f, 1), 1, .3f), (SurfaceFinish.Glass, new(.1f, .14f, .16f, 1), 0, .05f),
            (SurfaceFinish.SolarCells, new(.02f, .035f, .11f, 1), 0, .2f), (SurfaceFinish.Ablator, new(.13f, .09f, .06f, 1), 0, .9f), (SurfaceFinish.Concrete, new(.4f, .39f, .37f, 1), 0, .9f), (SurfaceFinish.Rubber, new(.03f, .03f, .03f, 1), 0, .8f),
        ];
        stage.Extra = scene =>
        {
            void Put(Mesh mesh, double x, double z, double y, double size, SurfaceMaterial material) => scene.DrawMesh(mesh, material, new WorldTransform(floor + side * x + ahead * z + up * y, level, size));
            Put(cube, 0, 15, -11.4, 24, new(new(.4f, .39f, .37f, 1)) { Finish = SurfaceFinish.Concrete });
            for (int i = 0; i < looks.Length; i++)
            {
                var look = looks[i]; var material = new SurfaceMaterial(look.Color) { Finish = look.Finish, Metallic = look.Metal, Roughness = look.Rough, Heat = night ? i / 8f : 0 }; double x = (i - 4) * 2.3;
                Put(ball, x, 11, 1.5, .9, material); Put(cube, x, 14.5, 1.35, 1.5, material);
            }
            if (!night) return;
            scene.AddLight(floor + side * -7 + ahead * 9 + up * 3, new(9, 2.2f, .8f), 14); scene.AddLight(floor + side * 1 + ahead * 9 + up * 3, new(1, 5, 9), 14); scene.AddLight(floor + side * 8 + ahead * 9 + up * 3, new(6, 6, 5), 14);
        };
        return stage;
    }

    // A cratered test surface: rolling highlands plus a fixed scatter of bowls with raised rims.
    private static Func<Vec3d, double> Cratered(int seed, double amplitude, int count, double largest)
    {
        var random = new SplitMix64((ulong)seed); var craters = new (Vec3d At, double Size)[count];
        for (int i = 0; i < count; i++) { double y = random.NextInRange(-1, 1), phi = random.NextInRange(0, 2 * Math.PI), r = Math.Sqrt(1 - y * y); craters[i] = (new(r * Math.Cos(phi), y, r * Math.Sin(phi)), largest * Math.Pow(random.NextInRange(.02, 1), 2.4) + largest * .02); }
        var hills = new TerrainModel(seed, amplitude * .45, .5, 11);
        return d =>
        {
            double h = hills.HeightAt(d);
            foreach (var (at, size) in craters)
            {
                double dot = Vec3d.Dot(at, d); if (dot < 1 - size * size * 4) continue; double x = Math.Acos(Math.Min(1, dot)) / size; if (x > 2.4) continue;
                double depth = Math.Min(amplitude * .5, size * 26000); h += x < 1 ? depth * (-1 + 1.35 * Math.Pow(x, 3.2)) : depth * .35 * Math.Exp(-(x - 1) * 3.2);
            }
            return Math.Clamp(h, -amplitude, amplitude);
        };
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> StagedWorldScenes()
    {
        CaptureScene Scene(string name, Func<WorldStage, WorldStage> build) => new("world-" + name, s => build(new WorldStage(s)), WorldStage.Report, WorldFrames);
        WorldStage Terra(WorldStage s) => s.Add("terra", Vec3d.Zero, 600000, terrain: TerraGround).Add("luna", new(9e6, 1.2e6, -7.6e6), 200000);
        // Coast near the test terrain's equator.
        const double lat = 4, lon = 31;
        yield return Scene("noon", s => Terra(s).Stand(lat, lon, 25, 30, 4, 52, 140));
        yield return Scene("sunset", s => Terra(s).Stand(lat, lon, 40, 270, 6, 2.2, 262));
        yield return Scene("dusk", s => Terra(s).Stand(lat, lon, 40, 270, 10, -4, 262));
        yield return Scene("moonlight", s => Terra(s).Stand(lat, lon, 25, 30, 4, -40, 270));
        yield return Scene("ascent20", s => Terra(s).Stand(lat, lon, 20000, 90, -12, 38, 150));
        yield return Scene("ascent40", s => Terra(s).Stand(lat, lon, 40000, 90, -14, 30, 160));
        yield return Scene("orbit", s => Terra(s).Stand(lat, lon, 110000, 60, -24, 48, 200));
        yield return Scene("terminator", s => Terra(s).Stand(lat, lon, 180000, 270, -36, 8, 285));
        // One place on the way up, looking at the same clouds each time; then low sun and other weather from orbit.
        foreach (int km in new[] { 10, 20, 40, 100, 200, 400 }) yield return Scene($"rise-{km}", s => Terra(s).Stand(lat, lon, km * 1000, 90, -68, 38, 150));
        yield return Scene("orbit-dawn", s => Terra(s).Stand(lat, lon, 110000, 60, -30, 5, 95));
        yield return Scene("orbit-dawn-high", s => Terra(s).Stand(lat, lon, 400000, 60, -58, 4, 95));
        yield return Scene("orbit-north", s => Terra(s).Stand(48, 10, 200000, 90, -42, 40, 170));
        yield return Scene("orbit-south", s => Terra(s).Stand(-46, -100, 200000, 90, -42, 40, 10));
        yield return Scene("orbit-sea", s => Terra(s).Stand(-16, 118, 110000, 60, -40, 48, 200));
        yield return Scene("night", s => Terra(s).Stand(18, 60, 160000, 40, -34, -32, 40));
        yield return Scene("limb", s => { var t = Terra(s).Stand(lat, lon, 160000, 270, -33, -20, 270); t.Fov = .42; return t; });
        yield return Scene("disc", s => Terra(s).Aim(Vec3d.Zero, new(0, 5e5, 1.9e6), 38, 12));
        yield return Scene("under-clouds", s => Terra(s).Stand(lat, lon, 1500, 120, 12, 35, 60));
        yield return Scene("in-clouds", s => Terra(s).Stand(lat, lon, 7200, 120, -4, 24, 90));
        yield return Scene("ocean", s => Terra(s).Stand(-12, 120, 12, 90, -4, 18, 95));
        WorldStage Luna(WorldStage s) => s.Add("luna", Vec3d.Zero, 200000, height: Cratered(5, 5200, 420, .11), amplitude: 5200).Add("terra", new(-1.1e7, 1.5e6, 4e6), 600000);
        yield return Scene("luna", s => Luna(s).Aim(Vec3d.Zero, new(1.2e5, 1.4e5, 5.6e5), 62, 10));
        yield return Scene("luna-ground", s => Luna(s).Stand(10, 40, 30, 60, -3, 14, 110));
        yield return Scene("goliath", s => s.Add("goliath", Vec3d.Zero, 6e6, QuatD.FromAxisAngle(Vec3d.UnitX, .42)).Aim(Vec3d.Zero, new(4e6, 7e6, 2.3e7), 55, 5, 4.2 * SceneAu));
        yield return Scene("rings", s => s.Add("goliath", Vec3d.Zero, 6e6, QuatD.FromAxisAngle(Vec3d.UnitX, .3)).Aim(new(5e6, 0, 0), new(1.15e7, 3.2e6, 8.5e6), 130, 20, 4.2 * SceneAu));
        yield return Scene("finishes", s => Showroom(Terra(s).Stand(lat, lon, 4.2, 30, -8, 34, 160), false));
        yield return Scene("glow", s => Showroom(Terra(s).Stand(lat, lon, 4.2, 30, -8, -14, 160), true));
        yield return Scene("eclipse", s => { var t = Terra(s).Aim(Vec3d.Zero, new(3e5, 3e5, 1.7e6), 20, 30); t.Planets[1] = t.Planets[1] with { Position = t.Sun.Normalized() * 1.19e7 }; return t; });
        yield return Scene("totality", s => { var t = Terra(s).Stand(lat, lon, 60, 80, 22, 24, 88); t.Planets[1] = t.Planets[1] with { Position = t.Eye + (t.Sun - t.Eye).Normalized() * 1.2e7, Radius = 60000 }; return t; });
        yield return Scene("space", s => s.Add("goliath", new(-2e10, 1e9, -6e10), 6e6).Add("terra", new(3e9, -6e8, -7e9), 600000).Aim(new(0, 0, -1), Vec3d.Zero, 140, 20));
        yield return Scene("sun", s => s.Add("sun", Vec3d.Zero, 6.96e8).Aim(Vec3d.Zero, new(0, 4e8, 2.1e9), 0) is var t ? Fix(t) : t);
        static WorldStage Fix(WorldStage t) { t.Sun = Vec3d.Zero; return t; }
        foreach (var (id, radius, distance) in new[] { ("cinder", 250000.0, .39), ("veil", 700000, .72), ("rust", 320000, 1.52), ("rime", 180000, 4.2), ("forge", 210000, 4.2), ("murk", 350000, 7), ("sable", 3.2e6, 11) })
        {
            var ground = id is "sable" ? null : id is "cinder" or "rust" ? Cratered(StableSeed(id), 4000, 260, .10) : (Func<Vec3d, double>?)(d => new TerrainModel(StableSeed(id), 2600, .4, 11).HeightAt(d));
            yield return Scene(id, s => s.Add(id, Vec3d.Zero, radius, QuatD.FromAxisAngle(Vec3d.UnitX, .25), height: ground, amplitude: 4000).Aim(Vec3d.Zero, new Vec3d(.3, .35, 1).Normalized() * radius * 2.75, 48, 10, distance * SceneAu));
            if (ground is not null) yield return Scene(id + "-ground", s => s.Add(id, Vec3d.Zero, radius, height: ground, amplitude: 4000).Stand(8, 25, 60, 50, 2, 22, 100, distance * SceneAu));
        }
    }
    private static int StableSeed(string id) => id.Aggregate(17, (h, c) => h * 31 + c) & 0xffff;
}
