using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Client.Capture;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var content = ContentDatabase.LoadDefault();
var world = content.Get<WorldDefinition>("systems", "sol");
var system = world.Build();
double Arg(int i, double fallback) => args.Length > i ? double.Parse(args[i]) : fallback;

switch (args.FirstOrDefault())
{
    // map <body> <out.png> [width]                      whole globe, equirectangular
    case "map": Atlas.Globe(system[args[1]], args[2], (int)Arg(3, 1600)); break;
    // area <body> <out.png> <lat> <lon> <span-km> [size]  plan view, north up
    case "area": Atlas.Area(system[args[1]], args[2], Arg(3, 0), Arg(4, 0), Arg(5, 100) * 1000, (int)Arg(6, 900)); break;
    case "bench": Atlas.Bench(system); break;
    case "stats": Atlas.Stats(system); break;
    // lod <body> [lat] [lon]                            patch selection and building along an approach
    case "lod": Atlas.Lod(system[args[1]], Arg(2, 5), Arg(3, -30)); break;
    // check                                             validator findings, physical data and transfer costs
    case "check": Atlas.Check(world, system); break;
    default: Console.WriteLine("map | area | bench | stats | lod | check"); break;
}

internal static class Atlas
{
    /// <summary>Follows an approach at 60 frames a second and times what the planet renderer would do on the CPU.</summary>
    internal static void Lod(CelestialBody body, double latitude, double longitude)
    {
        Func<Vec3d, double> ground = d => body.SurfaceRadiusAt(d) - body.Radius; double amplitude = body.Terrain!.Value.AmplitudeMeters + Math.Abs(body.SeaLevelAltitude ?? 0);
        long start = Stopwatch.GetTimestamp(); double roughness = LodSphereGeometry.EstimateRoughness(body.Radius, ground);
        Console.WriteLine($"{body.Name}: roughness {roughness:F4} in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms, {Environment.ProcessorCount} threads");
        Vec3d up = Geography.Direction(latitude, longitude), east = Vec3d.Cross(Vec3d.UnitY, up).Normalized(); const double pixels = 900 / (Math.PI / 3), frame = 1 / 60.0;
        foreach (var (height, speed, sink) in new[] { (100e3, 2000.0, 100.0), (20e3, 1500, 150), (3e3, 300, 60), (300.0, 40, 10), (30, 3, 1.5) })
        {
            var lod = new LodSphereGeometry(body.Radius, heightFunction: ground, heightAmplitude: amplitude, terrainRoughness: roughness); var cached = new HashSet<LodPatchId>();
            var build = new List<LodPatchId>(); var shown = new Dictionary<LodPatchId, LodPatchId>(); var resident = new HashSet<LodPatchId>();
            double select = 0, worstSelect = 0, make = 0, worstMake = 0, first = 0, lag = 0; int built = 0, frames = 240;
            for (int f = 0; f < frames; f++)
            {
                double along = (f - 200) * speed * frame / body.Radius; Vec3d d = (up + east * along).Normalized();
                Vec3d camera = d * (body.SurfaceRadiusAt(d) + Math.Max(2, height + (200 - f) * sink * frame));
                long a = Stopwatch.GetTimestamp(); lod.Update(camera, pixels); double ms = Stopwatch.GetElapsedTime(a).TotalMilliseconds;
                if (f > 0) { select += ms; worstSelect = Math.Max(worstSelect, ms); }
                LodSphereRenderer.PlanPatchBuilds(lod.Selected, cached.Contains, cached.Count == 0 ? int.MaxValue : 24, build, shown, resident); cached.RemoveWhere(id => !resident.Contains(id));
                a = Stopwatch.GetTimestamp(); var patches = new LodPatch[build.Count];
                Parallel.For(0, build.Count, i => patches[i] = lod.BuildPatch(build[i])); foreach (var p in patches) { lod.Learn(p); cached.Add(p.Id); }
                ms = Stopwatch.GetElapsedTime(a).TotalMilliseconds; if (f == 0) first = ms; else { make += ms; worstMake = Math.Max(worstMake, ms); built += build.Count; }
                lag += shown.Count(x => x.Key != x.Value);
            }
            Console.WriteLine($"  {height,8:N0} m: {lod.Selected.Count,4} patches, select {select / frames:F2} ms (worst {worstSelect:F1}), build {(double)built / frames:F1} a frame in {make / frames:F2} ms (worst {worstMake:F1}), first view {first:F0} ms, {lag / frames:F0} stand-ins, finest cell {2 * body.Radius / Math.Pow(2, lod.Selected.Max(i => i.Depth)) / 16:F2} m, error {lod.Selected.Max(i => lod.ProjectedErrorPixels(i, up * (body.SurfaceRadiusAt(up) + height), pixels)):F1} px");
        }
    }

    internal static void Check(WorldDefinition world, StarSystem system)
    {
        foreach (var issue in StarSystem.Validate(world.Root.ToJsonString()).Issues) Console.WriteLine(issue);
        const double day = 21600;
        Console.WriteLine($"{"body",-9}{"around",-9}{"a km",14}{"e",7}{"i",7}{"R km",8}{"g",7}{"SOI km",12}{"year d",9}{"day h",9}{"phys km",8}{"atm Pa",9}");
        foreach (var b in system.Bodies)
            Console.WriteLine($"{b.Name,-9}{b.Parent?.Name,-9}{b.Orbit?.SemiMajorAxis / 1000,14:N0}{b.Orbit?.Eccentricity,7:F3}{b.Orbit?.Inclination * 180 / Math.PI,7:F1}{b.Radius / 1000,8:N0}{b.GravitationalParameter / b.Radius / b.Radius,7:F2}"
                + $"{(double.IsInfinity(b.SoiRadius) ? 0 : b.SoiRadius / 1000),12:N0}{b.Orbit?.Period / day,9:F1}{b.Rotation?.SiderealPeriodSeconds / 3600,9:F1}{b.PhysicsAltitude / 1000,8:F1}"
                + $"{(b.Atmosphere is { } air ? air.SeaLevelDensity * air.ScaleHeight * b.GravitationalParameter / b.Radius / b.Radius : 0),9:N0}");
        Console.WriteLine($"{"to",-9}{"depart",8}{"plane",8}{"capture",8}{"land",8}{"total",8}  {"flight d",9}{"first d",9}{"every d",9}");
        foreach (var t in TransferEstimates.From(system, system["Terra"], 80_000))
            Console.WriteLine($"{t.Body,-9}{t.Departure,8:N0}{t.PlaneChange,8:N0}{t.Capture,8:N0}{t.Landing,8:N0}{t.Total,8:N0}{(t.Aerobraking ? "*" : " ")} {t.FlightSeconds / day,9:N0}{t.WindowSeconds / day,9:N0}{t.WindowPeriodSeconds / day,9:N0}");
    }

    private static Vec3d Sun = new Vec3d(-.62, .45, .64).Normalized();   // west, north, up: map convention

    internal static void Globe(CelestialBody body, string path, int width)
    {
        int height = width / 2; double metresPerPixel = 2 * Math.PI * body.Radius / width;
        Render(body, path, width, height, metresPerPixel, (x, y) => Geography.Direction(90 - (y + .5) * 180 / height, (x + .5) * 360 / width - 180),
            (x, y) => Math.Max(.15, Math.Cos((90 - (y + .5) * 180 / height) * Math.PI / 180)));
    }
    internal static void Area(CelestialBody body, string path, double latitude, double longitude, double span, int size)
    {
        Vec3d up = Geography.Direction(latitude, longitude), east = Vec3d.Cross(Vec3d.UnitY, up).Normalized(), north = Vec3d.Cross(up, east);
        double step = span / size / body.Radius;
        Render(body, path, size, size, span / size, (x, y) => (up + east * ((x + .5 - size / 2.0) * step) + north * ((size / 2.0 - y - .5) * step)).Normalized(), (_, _) => 1);
    }

    private static void Render(CelestialBody body, string path, int width, int height, double metresPerPixel, Func<double, double, Vec3d> direction, Func<double, double, double> stretch)
    {
        var solid = new double[(width + 1) * (height + 1)];
        Parallel.For(0, height + 1, y => { for (int x = 0; x <= width; x++) solid[y * (width + 1) + x] = Solid(body, direction(x, y), metresPerPixel); });
        double sea = body.SeaLevelAltitude ?? double.NegativeInfinity, low = Math.Max(solid.Min(), sea), high = solid.Max(), relief = high - low;
        double exaggerate = Math.Clamp(metresPerPixel / 60, 1, 12);
        var rgb = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double h = solid[y * (width + 1) + x], e = Math.Max(h, sea), east = Math.Max(solid[y * (width + 1) + x + 1], sea), south = Math.Max(solid[(y + 1) * (width + 1) + x], sea);
                var normal = new Vec3d(-(east - e) / (metresPerPixel * stretch(x, y)) * exaggerate, (south - e) / metresPerPixel * exaggerate, 1).Normalized();
                double light = .25 + .95 * Math.Max(0, Vec3d.Dot(normal, Sun)); Vec3d color;
                if (h < sea) color = Vec3d.Lerp(new(.35, .62, .72), new(.05, .13, .33), Math.Min(1, Math.Sqrt((sea - h) / 4000)));
                else if (double.IsFinite(sea))
                {
                    double t = (h - sea) / Math.Max(1, high - sea);
                    color = t < .1 ? Vec3d.Lerp(new(.55, .6, .36), new(.42, .5, .27), t / .1) : t < .4 ? Vec3d.Lerp(new(.42, .5, .27), new(.5, .41, .28), (t - .1) / .3) : Vec3d.Lerp(new(.5, .41, .28), new(.97, .97, .98), (t - .4) / .5);
                }
                else color = Vec3d.One * (.35 + .5 * (h - low) / Math.Max(1, relief));
                for (int c = 0; c < 3; c++) rgb[(y * width + x) * 3 + c] = (byte)Math.Clamp((c == 0 ? color.X : c == 1 ? color.Y : color.Z) * light * 255, 0, 255);
            }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, PngEncoder.Encode(width, height, rgb));
        Console.WriteLine($"{body.Name}: {solid.Min():N0} to {solid.Max():N0} m, {metresPerPixel:N1} m/px{(double.IsFinite(sea) ? $", {solid.Count(h => h < sea) * 100.0 / solid.Length:N0}% under water" : "")} -> {path}");
    }
    private static double Solid(CelestialBody body, Vec3d d, double detail) => (body.Terrain?.HeightAt(d, detail) ?? 0) + body.Craters.Sum(c => CraterProfile.Evaluate(c, d, body.Radius));

    private static Vec3d Spiral(int i, int n)
    {
        double y = 1 - 2 * (i + .5) / n, r = Math.Sqrt(1 - y * y), a = i * 2.399963229728653; return new(r * Math.Cos(a), y, r * Math.Sin(a));
    }
    internal static void Bench(StarSystem system)
    {
        foreach (var body in system.Bodies.Where(b => b.Terrain is not null))
        {
            const int n = 100000; var points = Enumerable.Range(0, n).Select(i => Spiral(i, n)).ToArray(); double sum = 0;
            for (int pass = 0; pass < 3; pass++) foreach (var p in points) sum += body.SurfaceRadiusAt(p);
            long start = Stopwatch.GetTimestamp(); foreach (var p in points) sum += body.SurfaceRadiusAt(p);
            Console.WriteLine($"{body.Name,-10} {Stopwatch.GetElapsedTime(start).TotalNanoseconds / n,7:N0} ns/call {(sum > 0 ? "" : "?")}");
        }
    }
    /// <summary>Height distribution and the slopes a lander feels over a 10 m footprint.</summary>
    internal static void Stats(StarSystem system)
    {
        foreach (var body in system.Bodies.Where(b => b.Terrain is not null))
        {
            const int n = 40000; var terrain = body.Terrain!.Value; double sea = body.SeaLevelAltitude ?? double.NegativeInfinity;
            var heights = new double[n]; var slopes = new double[n];
            Parallel.For(0, n, i =>
            {
                Vec3d d = Spiral(i, n), east = Vec3d.Cross(Vec3d.UnitY, d).Normalized(), north = Vec3d.Cross(d, east); double a = 5 / body.Radius;
                heights[i] = terrain.HeightAt(d);
                double dx = terrain.HeightAt(d + east * a) - terrain.HeightAt(d - east * a), dy = terrain.HeightAt(d + north * a) - terrain.HeightAt(d - north * a);
                slopes[i] = heights[i] < sea ? -1 : Math.Atan(Math.Sqrt(dx * dx + dy * dy) / 10) * 180 / Math.PI;
            });
            var h = heights.Order().ToArray(); var s = slopes.Where(v => v >= 0).Order().ToArray(); double P(double[] v, double q) => v[(int)(q * (v.Length - 1))];
            Console.WriteLine($"{body.Name,-9} height min {h[0],7:N0} p5 {P(h, .05),7:N0} p50 {P(h, .5),7:N0} p95 {P(h, .95),7:N0} max {h[^1],7:N0} / {terrain.AmplitudeMeters:N0}  slope p10 {P(s, .1):N1} p50 {P(s, .5):N1} p90 {P(s, .9):N1} p99 {P(s, .99):N1} deg  <8 deg {s.Count(v => v < 8) * 100.0 / s.Length:N0}%{(body.SeaLevelAltitude is null ? "" : $"  sea {h.Count(v => v < sea) * 100.0 / n:N0}%")}");
        }
    }
}
