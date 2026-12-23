using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.Client.Visuals;

/// <summary>Lays out the permanent installation in local metres (+X east, +Z south) over sampled ground.</summary>
/// <param name="groundHeight">Ground level relative to the pad, or NaN over water.</param>
/// <param name="garden">What grows here. Left out, it is what grows at home.</param>
internal sealed partial class SitePlan(Func<double, double, double> groundHeight, SiteGarden? garden = null)
{
    /// <summary>Tall hardware around the vehicle, the rest of the site, and small things only drawn nearby.</summary>
    internal readonly PartModels.Kit Core = new(), Campus = new(), Detail = new();
    private PartModels.Kit Large = null!;
    internal readonly List<Vector3> Lamps = [], Beacons = [];
    private readonly List<(double X0, double Z0, double X1, double Z1)> _occupied = [];
    private uint _random = 0x51F15EED;

    private double Next() { _random ^= _random << 13; _random ^= _random >> 17; _random ^= _random << 5; return (_random & 0xFFFFFF) / 16777216.0; }
    private static Vector3 V(double x, double y, double z) => new((float)x, (float)y, (float)z);
    private double Ground(double x, double z) { double h = groundHeight(x, z); return double.IsNaN(h) ? 0 : h; }
    private double Lowest(double x0, double z0, double x1, double z1) => Math.Min(Math.Min(Ground(x0, z0), Ground(x1, z0)), Math.Min(Ground(x0, z1), Ground(x1, z1)));
    private void Occupy(double x0, double z0, double x1, double z1) => _occupied.Add((Math.Min(x0, x1), Math.Min(z0, z1), Math.Max(x0, x1), Math.Max(z0, z1)));
    private static MeshKit Metric(MeshKit kit, double tile) { kit.UvPerMetre = 1 / tile; return kit; }
    private static void In(MeshKit kit, Matrix4x4 frame, Action<MeshKit> draw) { var saved = kit.Frame; kit.Frame = frame * saved; draw(kit); kit.Frame = saved; }
    private static Matrix4x4 Place(double x, double y, double z, double yaw = 0) => Matrix4x4.CreateRotationY((float)yaw) * Matrix4x4.CreateTranslation(V(x, y, z));

    /// <param name="fromAssemblyHall">Leaves out the shell of the assembly building, for looking at the site from inside it.</param>
    internal void Compose(bool fromAssemblyHall = false)
    {
        Large = Core; Pad(); LightPoles(); WaterTower();
        Large = Campus; Crawlerway(); if (fromAssemblyHall) Occupy(-90, -870, 120, -630); else AssemblyBuilding(); ControlCentre(); Offices(); TankFarm(); Runway(); Dishes(); Roads(); Fence(); Planting();
    }

    // ---- surfaces -----------------------------------------------------------

    /// <summary>Ribbon draped over the terrain.</summary>
    private void Strip(MeshKit kit, double x0, double z0, double x1, double z1, double width, double lift, double tile = 24, double step = 24)
    {
        Metric(kit, tile); double length = Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0)); int n = Math.Max(1, (int)Math.Ceiling(length / step));
        double ux = (x1 - x0) / length, uz = (z1 - z0) / length, sx = -uz * width / 2, sz = ux * width / 2;
        for (int i = 0; i < n; i++)
        {
            double a = length * i / n, b = length * (i + 1) / n;
            Vector3 P(double t, double side) { double x = x0 + ux * t + sx * side, z = z0 + uz * t + sz * side; return V(x, Ground(x, z) + lift, z); }
            Vector3 p = P(a, 1), q = P(b, 1), r = P(b, -1), s = P(a, -1); float u0 = (float)(a / tile), u1 = (float)(b / tile), v = (float)(width / tile);
            if (width > 0) kit.Quad(p, q, r, s, u0, 0, u1, v);
        }
    }
    private void Road(double x0, double z0, double x1, double z1, double width = 8)
    {
        Strip(Large[SiteFinishes.Gravel], x0, z0, x1, z1, width + 3.4, .035); Strip(Large[SiteFinishes.Asphalt], x0, z0, x1, z1, width, .06);
        double length = Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0)), ux = (x1 - x0) / length, uz = (z1 - z0) / length;
        for (double t = 4; t < length - 4; t += 9) Strip(Detail[SiteFinishes.YellowPaint], x0 + ux * t, z0 + uz * t, x0 + ux * (t + 4), z0 + uz * (t + 4), .22, .085);
        double m = width / 2 + 5; Occupy(Math.Min(x0, x1) - m, Math.Min(z0, z1) - m, Math.Max(x0, x1) + m, Math.Max(z0, z1) + m);
    }
    private static void Slab(MeshKit kit, double x0, double z0, double x1, double z1, double y, double thickness = .5)
    { Metric(kit, SiteSkins.Tile); float t = (float)(1 / SiteSkins.Tile); kit.Quad(V(x0, y, z1), V(x1, y, z1), V(x1, y, z0), V(x0, y, z0), (float)x0 * t, (float)z0 * t, (float)x1 * t, (float)z1 * t);
        kit.Quad(V(x0, y - thickness, z1), V(x1, y - thickness, z1), V(x1, y, z1), V(x0, y, z1)); kit.Quad(V(x1, y - thickness, z0), V(x0, y - thickness, z0), V(x0, y, z0), V(x1, y, z0)); kit.Quad(V(x1, y - thickness, z1), V(x1, y - thickness, z0), V(x1, y, z0), V(x1, y, z1)); kit.Quad(V(x0, y - thickness, z0), V(x0, y - thickness, z1), V(x0, y, z1), V(x0, y, z0)); }

    /// <summary>Box building on a foundation that reaches below uneven ground.</summary>
    private double Block(MeshKit walls, MeshKit roof, double x, double z, double w, double d, double h, double lift = 0)
    {
        double y = Lowest(x - w / 2, z - d / 2, x + w / 2, z + d / 2) + lift; double x0 = x - w / 2, x1 = x + w / 2, z0 = z - d / 2, z1 = z + d / 2, b = y - (lift > 0 ? 0 : 3);
        walls.Quad(V(x0, b, z1), V(x1, b, z1), V(x1, y + h, z1), V(x0, y + h, z1)); walls.Quad(V(x1, b, z0), V(x0, b, z0), V(x0, y + h, z0), V(x1, y + h, z0));
        walls.Quad(V(x1, b, z1), V(x1, b, z0), V(x1, y + h, z0), V(x1, y + h, z1)); walls.Quad(V(x0, b, z0), V(x0, b, z1), V(x0, y + h, z1), V(x0, y + h, z0));
        roof.Box(x0, x1, y + h - .02, y + h, z0, z1); foreach (var (a0, a1, c0, c1) in new[] { (x0, x1, z1 - .4, z1), (x0, x1, z0, z0 + .4), (x0, x0 + .4, z0, z1), (x1 - .4, x1, z0, z1) }) roof.Box(a0, a1, y + h, y + h + .9, c0, c1);
        if (lift == 0) Occupy(x0 - 6, z0 - 6, x1 + 6, z1 + 6); return y + h;
    }

    // ---- pad ------------------------------------------------------------------

    private static double Floor(double x) { double t = Math.Clamp((Math.Abs(x) - 13) / (LaunchComplexVisuals.TrenchHalfLength - 13), 0, 1); return -LaunchComplexVisuals.TrenchDepth * (1 - t * t * (3 - 2 * t)); }

    private void Pad()
    {
        const double y = .05, r = LaunchComplexVisuals.ApronRadius, l = LaunchComplexVisuals.TrenchHalfLength, w = LaunchComplexVisuals.TrenchHalfWidth; double chamfer = r * .42;
        var slab = Large.Tiled("slab"); var burnt = Large.Tiled("scorched"); const double k = 1 / SiteSkins.Tile; Metric(slab, SiteSkins.Tile); Metric(burnt, SiteSkins.Tile);
        // Octagonal apron cut around the open trench.
        void Face(MeshKit kit, params (double X, double Z)[] p)
        {
            Metric(kit, SiteSkins.Tile);
            for (int i = 1; i < p.Length - 1; i++) kit.Triangle(V(p[0].X, y, p[0].Z), V(p[i].X, y, p[i].Z), V(p[i + 1].X, y, p[i + 1].Z));
            for (int i = 0; i < p.Length; i++) { var a = p[i]; var b = p[(i + 1) % p.Length]; kit.Quad(V(a.X, y - .8, a.Z), V(b.X, y - .8, b.Z), V(b.X, y, b.Z), V(a.X, y, a.Z)); }
        }
        const double inner = 13;
        foreach (int s in new[] { 1, -1 })
        {
            (double, double)[] Side(params (double X, double Z)[] p) { if (s < 0) { Array.Reverse(p); for (int i = 0; i < p.Length; i++) p[i].Z = -p[i].Z; } return p; }
            Face(burnt, Side((-l, inner), (l, inner), (l, w), (-l, w)));
            Face(slab, Side((-r, inner), (-r + 0, chamfer + 0), (-chamfer, r), (chamfer, r), (r, chamfer), (r, inner)));
        }
        Face(burnt, (l, inner), (r, inner), (r, -inner), (l, -inner)); Face(burnt, (-r, inner), (-l, inner), (-l, -inner), (-r, -inner));

        // Trench: walls, ramped floor and the steel deflector ridge beneath the vehicle.
        const int steps = 34;
        for (int i = 0; i < steps; i++)
        {
            double x0 = -l + 2 * l * i / steps, x1 = -l + 2 * l * (i + 1) / steps, f0 = Floor(x0), f1 = Floor(x1);
            burnt.Quad(V(x0, f0, w), V(x1, f1, w), V(x1, f1, -w), V(x0, f0, -w), (float)(x0 * k), 0, (float)(x1 * k), (float)(2 * w * k));
            burnt.Quad(V(x1, f1, w), V(x0, f0, w), V(x0, y, w), V(x1, y, w), (float)(x1 * k), 0, (float)(x0 * k), (float)(8 * k)); burnt.Quad(V(x0, f0, -w), V(x1, f1, -w), V(x1, y, -w), V(x0, y, -w), (float)(x0 * k), 0, (float)(x1 * k), (float)(8 * k));
        }
        double bottom = -LaunchComplexVisuals.TrenchDepth; var ridge = Large[SiteFinishes.Steel, SectionGlow.Nozzle];
        for (int s = -1; s <= 1; s += 2)
            for (int i = 0; i < 6; i++)
            {
                double Curve(double t) => bottom + 4.6 * (1 - t) * (1 - t); double a = i / 6.0, b = (i + 1) / 6.0, xa = 9.5 * a * s, xb = 9.5 * b * s;
                if (s > 0) ridge.Quad(V(xa, Curve(a), w - .05), V(xb, Curve(b), w - .05), V(xb, Curve(b), -w + .05), V(xa, Curve(a), -w + .05)); else ridge.Quad(V(xb, Curve(b), w - .05), V(xa, Curve(a), w - .05), V(xa, Curve(a), -w + .05), V(xb, Curve(b), -w + .05));
            }
        // Kerbs, railings and painted markings.
        var yellow = Large[SiteFinishes.YellowPaint]; var rail = Detail[SiteFinishes.YellowPaint];
        foreach (int s in new[] { -1, 1 })
        {
            Large[SiteFinishes.Wall].Box(-l, -8, y, y + .35, s * w + (s > 0 ? 0 : -.5), s * w + (s > 0 ? .5 : 0)); Large[SiteFinishes.Wall].Box(8, l, y, y + .35, s * w + (s > 0 ? 0 : -.5), s * w + (s > 0 ? .5 : 0));
            foreach (int e in new[] { -1, 1 })
            {
                for (double x = 9; x <= l; x += 2.5) rail.Box(e * x - .03, e * x + .03, y, y + 1.45, s * (w + .25) - .03, s * (w + .25) + .03);
                foreach (double h in new[] { .9, 1.42 }) rail.Box(Math.Min(e * 9, e * l), Math.Max(e * 9, e * l), y + h - .025, y + h + .025, s * (w + .25) - .025, s * (w + .25) + .025);
            }
        }
        for (int i = 0; i < 48; i++)
        {
            double a0 = Math.PI * 2 * i / 48, a1 = Math.PI * 2 * (i + .55) / 48, r0 = 19.5, r1 = 20.2; Vector3 P(double rad, double a) => V(rad * Math.Cos(a), y + .02, rad * Math.Sin(a));
            if (Math.Abs(r0 * Math.Sin((a0 + a1) / 2)) < w + 1.2) continue; yellow.Quad(P(r1, a1), P(r1, a0), P(r0, a0), P(r0, a1));
        }
        for (int i = 0; i < 8; i++)
        { double a = Math.PI / 8 + i * Math.PI / 4, c = Math.Cos(a), s = Math.Sin(a); if (Math.Abs(s) < .5) continue; Vector3 P(double rad, double side) => V(rad * c - side * s, y + .02, rad * s + side * c); yellow.Quad(P(38, .25), P(38, -.25), P(24, -.25), P(24, .25)); }

        // Blast shelter, hydrant boxes and cable trays break up the empty concrete.
        var wall = Large[SiteFinishes.Wall]; wall.Box(24, 33, y, y + 3.4, -34, -27); Large[SiteFinishes.Roof].Box(23.6, 33.4, y + 3.4, y + 3.9, -34.4, -26.6); Detail[SiteFinishes.Dark].Box(27, 28.4, y, y + 2.3, -26.98, -26.94);
        for (int i = 0; i < 5; i++) { double x = -36 + i * 3.1; Large[SiteFinishes.Steel].Box(x, x + 2.2, y, y + 2.5, 22, 24.4); Detail[SiteFinishes.Dark].Box(x + .2, x + 2, y + .3, y + 2.2, 24.4, 24.44); }
        foreach (double x in new[] { -24.0, 24.0 }) { Large[SiteFinishes.Orange].Box(x - .45, x + .45, y, y + 1.1, 14, 15.4); Large[SiteFinishes.Steel].Pipe([V(x, .5, 14), V(x, .5, 8), V(x, 1.6, 7), V(x * .55, 1.6, 6.2)], .18, 8); }
        Occupy(-r - 12, -r - 12, r + 12, r + 12);
        foreach (var (x, z) in new[] { (-50.0, -34.0), (50.0, -34.0), (0.0, 56.0) }) Mast(x, z, 74);
    }

    /// <summary>Triangular lattice mast; three of them hold the lightning wires clear of the vehicle.</summary>
    private void Mast(double x, double z, double height)
    {
        double y = Ground(x, z); var steel = Large[SiteFinishes.Steel]; const double foot = 2.6, head = .6;
        Large.Tiled("slab").Box(x - 3.4, x + 3.4, y - 2, y + .5, z - 3.4, z + 3.4); int bays = (int)(height / 5.5);
        Vector3 Leg(double t, int i) { double a = i * Math.PI * 2 / 3, r = foot + (head - foot) * t; return V(x + r * Math.Cos(a), y + height * t, z + r * Math.Sin(a)); }
        for (int i = 0; i < 3; i++)
        {
            steel.Rod(Leg(0, i), Leg(1, i), .16, 6);
            for (int b = 0; b < bays; b++) { double t0 = b / (double)bays, t1 = (b + 1.0) / bays; steel.Rod(Leg(t0, i), Leg(t1, (i + 1) % 3), .065, 4); steel.Rod(Leg(t1, i), Leg(t1, (i + 1) % 3), .065, 4); }
        }
        Large[SiteFinishes.WhiteTank].Rod(V(x, y + height, z), V(x, y + height + 11, z), .5, 10, .28); steel.Rod(V(x, y + height + 11, z), V(x, y + height + 15, z), .06, 6, .02);
        Beacons.Add(V(x, y + height + .3, z)); _masts.Add(V(x, y + height + 11, z));
        if (_masts.Count < 3) return;
        for (int i = 0; i < 3; i++)
        {
            Vector3 a = _masts[i], b = _masts[(i + 1) % 3]; var wire = new Vector3[9]; for (int k = 0; k < 9; k++) { float t = k / 8f; wire[k] = Vector3.Lerp(a, b, t) - Vector3.UnitY * (4 * t * (1 - t) * 7); }
            Detail[SiteFinishes.Dark].Pipe(wire, .035, 4, 0); double c = Math.Cos(Math.Atan2(a.Z, a.X)), s = Math.Sin(Math.Atan2(a.Z, a.X)); Detail[SiteFinishes.Dark].Pipe([a, V(a.X + c * 34, 14, a.Z + s * 34), V(a.X + c * 52, Ground(a.X + c * 52, a.Z + s * 52), a.Z + s * 52)], .035, 4, 0);
        }
    }
    private readonly List<Vector3> _masts = [];

    // ---- buildings --------------------------------------------------------------

    private void Crawlerway()
    {
        foreach (double x in new[] { -11.0, 11.0 }) { Strip(Large[SiteFinishes.Gravel], x, -46, x, -645, 13, .05); Strip(Large[SiteFinishes.Asphalt], x + (x < 0 ? -10 : 10), -60, x + (x < 0 ? -10 : 10), -645, 4.5, .055); }
        Strip(Large[_garden.At(0, -350).Scrub > .5 ? _garden.Dry : SiteFinishes.Gravel], 0, -52, 0, -645, 8, .03); Occupy(-28, -650, 28, -40);
        // Crawler transporter waiting halfway.
        double z = -330, y = Ground(0, z); var grey = Large[SiteFinishes.Steel]; grey.Box(-19, 19, y + 4.2, y + 7.2, z - 17, z + 17); Large[SiteFinishes.Wall].Box(-20, -14, y + 7.2, y + 10.2, z + 9, z + 16); Large[SiteFinishes.Glass, SectionGlow.Window].Box(-20.05, -13.95, y + 8.6, y + 9.7, z + 15, z + 16.05);
        foreach (int sx in new[] { -1, 1 }) foreach (int sz in new[] { -1, 1 })
        { double cx = sx * 12.5, cz = z + sz * 12; grey.Box(cx - 2, cx + 2, y + 2.4, y + 4.4, cz - 2.5, cz + 2.5); foreach (int k in new[] { -1, 1 }) { Large[SiteFinishes.Dark].Box(cx + k * 2.4 - 1.1, cx + k * 2.4 + 1.1, y + .3, y + 2.9, cz - 5.2, cz + 5.2); Large[SiteFinishes.Dark].Box(cx + k * 2.4 - 1.1, cx + k * 2.4 + 1.1, y + .06, y + 2.2, cz - 6.2, cz + 6.2); } }
        for (int i = 0; i < 9; i++) Large[SiteFinishes.YellowPaint].Box(-19 + i * 4.7, -18.9 + i * 4.7, y + 7.2, y + 8.3, z + 16.9, z + 17);
    }

    private void AssemblyBuilding()
    {
        const double x = 0, z = -716, w = 72, d = 96, h = 88; double y = Lowest(x - w / 2, z - d / 2, x + w / 2, z + d / 2), x0 = x - w / 2, x1 = x + w / 2, z0 = z - d / 2, z1 = z + d / 2;
        var front = Large.Tiled("vab-front"); var side = Large.Tiled("vab-side"); float below = (float)(1 + 3 / h);
        front.Quad(V(x0, y - 3, z1), V(x1, y - 3, z1), V(x1, y + h, z1), V(x0, y + h, z1), 0, 0, 1, below); front.Quad(V(x1, y - 3, z0), V(x0, y - 3, z0), V(x0, y + h, z0), V(x1, y + h, z0), 0, 0, 1, below);
        side.Quad(V(x1, y - 3, z1), V(x1, y - 3, z0), V(x1, y + h, z0), V(x1, y + h, z1), 0, 0, 1, below); side.Quad(V(x0, y - 3, z0), V(x0, y - 3, z1), V(x0, y + h, z1), V(x0, y + h, z0), 0, 0, 1, below);
        var roof = Large[SiteFinishes.Roof]; var wall = Large[SiteFinishes.Wall]; roof.Box(x0 - .4, x1 + .4, y + h, y + h + 1.2, z0 - .4, z1 + .4);
        foreach (double fx in new[] { x0 - .5, x1 - 1.1 }) foreach (double fz in new[] { z0 - .5, z1 - 1.1 }) Large[SiteFinishes.Navy].Box(fx, fx + 1.6, y, y + h + 1.2, fz, fz + 1.6);
        foreach (double bx in new[] { 21.8, 49.4 }) Large[SiteFinishes.Navy].Box(x0 + bx, x0 + bx + .9, y, y + 74, z1, z1 + 1.1); Large[SiteFinishes.Navy].Box(x0 + 21.8, x0 + 50.3, y + 73, y + 74.4, z1, z1 + 1.4);
        roof.Box(-22, 22, y + h + 1.2, y + h + 6, z - 34, z + 34); for (int i = 0; i < 6; i++) wall.Box(-31 + i * 2 % 5, -25 + i * 2 % 5, y + h + 1.2, y + h + 3.6, z - 40 + i * 13, z - 33 + i * 13);
        Large[SiteFinishes.Steel].Rod(V(30, y + h, z + 40), V(30, y + h + 16, z + 40), .3, 8, .08); Beacons.Add(V(30, y + h + 16, z + 40)); Beacons.Add(V(-34, y + h + 2, z - 44));
        // Low bay and transfer aisle.
        var office = Large.Tiled("office"); Metric(office, 12);
        Block(wall, roof, 0, z - 92, 66, 84, 32); Block(office, roof, 58, z - 10, 42, 60, 16); for (int i = 0; i < 4; i++) Large[SiteFinishes.Navy].Box(-26 + i * 14, -17 + i * 14, y, y + 22, z - 134.2, z - 133.9);
        // Mobile platform parked beside the door.
        double px = -66, pz = -668, py = Ground(px, pz); Large[SiteFinishes.Steel].Box(px - 13, px + 13, py + 3, py + 6.4, pz - 12, pz + 12); for (int i = 0; i < 4; i++) Large[SiteFinishes.Dark].Box(px + (i % 2 * 2 - 1) * 9 - 1.4, px + (i % 2 * 2 - 1) * 9 + 1.4, py - 1, py + 3, pz + (i / 2 * 2 - 1) * 8 - 1.4, pz + (i / 2 * 2 - 1) * 8 + 1.4);
        Lattice(px - 8, py + 6.4, pz - 7, 5.5, 44, Large[SiteFinishes.Tower]);
        Surface("slab", -46, -664, 92, 40); Surface("slab", 84, -742, 30, 110); Occupy(-90, -870, 120, -630);
    }

    private void Surface(string skin, double x, double z, double w, double d)
    { var kit = Large.Tiled(skin); Strip(kit, x, z + d / 2, x + w, z + d / 2, d, .055); Occupy(x - 4, z - 4, x + w + 4, z + d + 4); }

    /// <summary>Open square steelwork.</summary>
    internal static void Lattice(double x, double y, double z, double side, double height, MeshKit steel, double bay = 4, double column = .16)
    {
        double s = side / 2; int bays = Math.Max(1, (int)Math.Round(height / bay)); Vector3 C(int i, double h) => V(x + (i is 0 or 3 ? -s : s), y + h, z + (i < 2 ? -s : s));
        for (int i = 0; i < 4; i++)
        {
            steel.Beam(C(i, 0), C(i, height), column * 2, column * 2);
            for (int b = 0; b < bays; b++)
            {
                double h0 = height * b / bays, h1 = height * (b + 1) / bays; int j = (i + 1) % 4; steel.Beam(C(i, h1), C(j, h1), column, column * 1.5);
                if ((b + i) % 2 == 0) steel.Rod(C(i, h0), C(j, h1), column * .42, 4); else steel.Rod(C(j, h0), C(i, h1), column * .42, 4);
            }
        }
    }

    private void ControlCentre()
    {
        // Launch control: a wedge of glass aimed at the pad.
        double x = 128, z = -560, y = Lowest(x - 26, z - 14, x + 26, z + 14); var wall = Large[SiteFinishes.Wall]; Block(wall, Large[SiteFinishes.Roof], x, z - 6, 52, 24, 13);
        var glass = Large[SiteFinishes.Glass, SectionGlow.Window]; glass.Quad(V(x - 25, y + 6.4, z + 6.05), V(x + 25, y + 6.4, z + 6.05), V(x + 25, y + 11.6, z + 10), V(x - 25, y + 11.6, z + 10));
        wall.Quad(V(x - 25, y + 11.6, z + 10), V(x + 25, y + 11.6, z + 10), V(x + 25, y + 13, z + 10), V(x - 25, y + 13, z + 10)); Large[SiteFinishes.Roof].Box(x - 26, x + 26, y + 13, y + 13.8, z + 5, z + 10.6);
        for (int i = 0; i <= 10; i++) Large[SiteFinishes.Navy].Beam(V(x - 25 + i * 5, y + 6.4, z + 6.1), V(x - 25 + i * 5, y + 11.7, z + 10.1), .3, .3);
        Large[SiteFinishes.Orange].Box(x - 26.1, x + 26.1, y + 5.2, y + 6, z + 5.9, z + 6.25); Large[SiteFinishes.Steel].Rod(V(x + 20, y + 13, z - 10), V(x + 20, y + 34, z - 10), .25, 8, .08); Beacons.Add(V(x + 20, y + 34, z - 10));
        ParkingLot(x + 50, z - 6, 34, 46, 30);
    }

    private void Offices()
    {
        var office = Large.Tiled("office"); Metric(office, 12); var roof = Large[SiteFinishes.Roof];
        foreach (var (x, z, w, d, h) in new[] { (-190.0, -560.0, 64.0, 26.0, 15.6), (-228, -520, 24, 66, 11.6), (-150, -500, 46, 22, 7.6), (-300, -585, 52, 30, 11.6), (-352, -520, 30, 30, 7.6) })
        {
            double top = Block(office, roof, x, z, w, d, h); for (int i = 0; i < 4; i++) Large[SiteFinishes.Wall].Box(x - w * .4 + i * w * .22, x - w * .4 + i * w * .22 + 3.2, top, top + 1.9, z - 3, z + 1.5);
            Large[SiteFinishes.Navy].Box(x - 4, x + 4, top - h, top - h + 3.6, z + d / 2, z + d / 2 + 2.4);
            LitRooms(x, z, w, d, top);
        }
        // Mission control's round auditorium and the flag line in front of it.
        double cx = -190, cz = -520, cy = Ground(cx, cz); In(Large[SiteFinishes.WhiteTank], Place(cx, cy, cz), k => k.Lathe([(-2, 0), (-2, 15), (8, 15), (9, 14.4), (11.5, 9), (12.4, 0)], 40)); In(Large[SiteFinishes.Glass, SectionGlow.Window], Place(cx, cy, cz), k => k.Lathe([(3.6, 15.06), (6.6, 15.06)], 40)); Occupy(cx - 20, cz - 20, cx + 20, cz + 20);
        for (int i = 0; i < 5; i++) { double fx = -214 + i * 12, fy = Ground(fx, -480); Detail[SiteFinishes.WhiteTank].Rod(V(fx, fy, -480), V(fx, fy + 12, -480), .09, 6); Detail[i % 2 == 0 ? SiteFinishes.Orange : SiteFinishes.Navy].Box(fx, fx + 3, fy + 9.8, fy + 11.8, -480.02, -479.98); }
        ParkingLot(-262, -478, 40, 60, 44); ParkingLot(-120, -548, 30, 50, 24);
    }

    /// <summary>Panes over the painted window band that light up after dark: somebody is always still in.</summary>
    private void LitRooms(double x, double z, double w, double d, double top)
    {
        var glass = Large[SiteFinishes.Glass, SectionGlow.Window]; double x0 = x - w / 2, x1 = x + w / 2, z0 = z - d / 2, z1 = z + d / 2; const double off = .05;
        for (int side = 0; side < 4; side++)
        {
            double length = side < 2 ? w : d;
            // Rooms are three panes wide and share a light switch.
            for (int floor = 0; floor < 2; floor++) for (int i = 0; i < (int)length; i++)
            {
                if (Math.Abs(Math.Sin((x + side * 17 + floor * 5 + i / 3) * 12.9898) * 43758.5453) % 1 > .34) continue;
                double a = i + .12, b = i + .96, low = top - 8.6 + floor * 2.75, high = low + 2.4;
                Vector3 At(double t, double y) => side switch
                { 0 => V(x0 + t, y, z1 + off), 1 => V(x1 - t, y, z0 - off), 2 => V(x1 + off, y, z1 - t), _ => V(x0 - off, y, z0 + t) };
                glass.Quad(At(a, low), At(b, low), At(b, high), At(a, high));
            }
        }
    }

    private void ParkingLot(double x, double z, double w, double d, int cars)
    {
        Strip(Large[SiteFinishes.Asphalt], x - w / 2, z, x + w / 2, z, d, .06); Occupy(x - w / 2 - 3, z - d / 2 - 3, x + w / 2 + 3, z + d / 2 + 3); int perRow = Math.Max(1, (int)((d - 4) / 2.8)), rows = Math.Max(1, (int)((w - 4) / 9));
        for (int i = 0; i < perRow * rows; i++)
        {
            double px = x - w / 2 + 5 + i / perRow * 9, pz = z - d / 2 + 3 + i % perRow * 2.8, y = Ground(px, pz) + .08; Strip(Detail[SiteFinishes.Paint], px - 2.6, pz - 1.4, px + 2.6, pz - 1.4, .12, .085);
            if (cars <= 0 || Next() < .3) continue; cars--; int paint = (int)(Next() * 5); var body = Detail[paint switch { 0 => SiteFinishes.Navy, 1 => SiteFinishes.WhiteTank, 2 => SiteFinishes.Orange, 3 => SiteFinishes.Dark, _ => SiteFinishes.Car }];
            body.Box(px - 2.1, px + 2.1, y + .35, y + .95, pz - .85, pz + .85); Detail[SiteFinishes.Glass].Box(px - 1.1, px + 1.2, y + .95, y + 1.45, pz - .75, pz + .75); Detail[SiteFinishes.Dark].Box(px - 1.6, px + 1.6, y, y + .36, pz - .8, pz + .8);
        }
    }

    private void TankFarm()
    {
        var white = Large[SiteFinishes.WhiteTank]; var steel = Large[SiteFinishes.Steel];
        void Sphere(double x, double z, double r, bool banded)
        {
            double y = Ground(x, z), c = y + r + 3; In(white, Place(x, c, z), k => k.Sphere(Vector3.Zero, r, 40)); if (banded) In(Large[SiteFinishes.Navy], Place(x, c, z), k => k.Lathe([(-.5, r * 1.004), (.5, r * 1.004)], 40));
            for (int i = 0; i < 10; i++) { double a = i * Math.PI / 5; steel.Rod(V(x + Math.Cos(a) * r * .98, y - 1, z + Math.Sin(a) * r * .98), V(x + Math.Cos(a) * r * .96, c - r * .1, z + Math.Sin(a) * r * .96), .22, 6); }
            In(steel, Place(x, c + r, z), k => k.Cylinder(0, 1.2, 1, 12)); Occupy(x - r - 14, z - r - 14, x + r + 14, z + r + 14); Berm(x, z, r + 11);
        }
        void Berm(double x, double z, double half)
        { double y = Ground(x, z); foreach (int s in new[] { -1, 1 }) { Large[SiteFinishes.Wall].Box(x - half, x + half, y - 1, y + 1.5, z + s * half - .3, z + s * half + .3); Large[SiteFinishes.Wall].Box(x + s * half - .3, x + s * half + .3, y - 1, y + 1.5, z - half, z + half); } Strip(Large[SiteFinishes.Gravel], x - half, z, x + half, z, half * 2, .045); }
        Sphere(-150, -62, 10, true); Sphere(150, -70, 8.5, false);
        for (int i = 0; i < 4; i++)
        {
            double x = -148, z = 22 + i * 9, y = Ground(x, z); In(white, MeshKit.Aim(V(x - 13, y + 4, z), Vector3.UnitX, Vector3.UnitY), k => k.Lathe([(-1.6, 0), (-1.2, 1.7), (0, 2.8), (26, 2.8), (27.2, 1.7), (27.6, 0)], 28)); Large[SiteFinishes.Orange].Box(x - 2, x + 2, y + 6.78, y + 6.84, z - .6, z + .6);
            foreach (double s in new[] { -8.0, 8 }) Large[SiteFinishes.Wall].Box(x + s - .6, x + s + .6, y - 1, y + 2.4, z - 2, z + 2);
        }
        Berm(-148, 35.5, 24); Occupy(-180, 5, -118, 66);
        // Pipe rack to the pad with expansion loops.
        for (int line = 0; line < 3; line++)
        {
            double z = -20 + line * 1.1, r = .32 - .06 * line; var way = new List<Vector3> { V(-138, 2.4, -58 + line) , V(-128, 2.4, z) }; for (double x = -116; x < -52; x += 22) { way.Add(V(x, 2.4, z)); way.Add(V(x, 2.4, z - 4)); way.Add(V(x + 4, 2.4, z - 4)); way.Add(V(x + 4, 2.4, z)); } way.Add(V(-30, 2.4, z)); way.Add(V(-14, 2.4, -12.5 + line * .6));
            (line == 0 ? white : steel).Pipe([.. way], r, 8, 1);
        }
        for (double x = -124; x < -14; x += 7) { double y = Ground(x, -19); steel.Box(x - .12, x + .12, y - .5, 2.1, -20.6, -20.3); steel.Box(x - .12, x + .12, y - .5, 2.1, -17.6, -17.3); steel.Box(x - .15, x + .15, 1.95, 2.15, -20.8, -17.1); } Occupy(-130, -30, -40, -12);
        steel.Pipe([V(142, 2, -70), V(120, 2, -40), V(60, 2, -20), V(26, 2, -14), V(12, 2, -12.5)], .28, 8, 1); Occupy(40, -76, 146, -12);
        // Flare stack.
        steel.Rod(V(-196, Ground(-196, -110), -110), V(-196, Ground(-196, -110) + 30, -110), .35, 8, .22); Occupy(-202, -116, -190, -104);
    }

    private void WaterTower()
    {
        double x = 66, z = 34, y = Ground(x, z), h = 38; var steel = Large[SiteFinishes.Steel]; var white = Large[SiteFinishes.WhiteTank];
        for (int i = 0; i < 6; i++) { double a = i * Math.PI / 3, b = (i + 1) * Math.PI / 3; Vector3 L(double t, double q) => V(x + Math.Cos(q) * (9 - 2.4 * t), y + h * t, z + Math.Sin(q) * (9 - 2.4 * t)); white.Rod(L(0, a), L(1, a), .38, 8); foreach (double t in new[] { .33, .66 }) steel.Rod(L(t, a), L(t, b), .14, 5); steel.Rod(L(0, a), L(.33, b), .08, 4); steel.Rod(L(.33, a), L(.66, b), .08, 4); steel.Rod(L(.66, a), L(1, b), .08, 4); }
        In(white, Place(x, y + h, z), k => k.Lathe([(-3.2, 0), (-2.4, 4), (0, 7.4), (2.5, 8.4), (8.5, 8.4), (11, 6.8), (12.8, 3.2), (13.3, 0)], 40)); In(Large[SiteFinishes.Navy], Place(x, y + h, z), k => k.Lathe([(4.2, 8.45), (6.8, 8.45)], 40)); In(Large[SiteFinishes.Orange], Place(x, y + h, z), k => k.Lathe([(3.5, 8.46), (3.95, 8.46)], 40));
        white.Rod(V(x, y, z), V(x, y + h - 2, z), 1.1, 14); white.Pipe([V(x, y + 1.2, z), V(x - 14, 1.2, z - 8), V(26, 1.2, 13), V(16, 1.2, 8), V(9, 1, 6.4)], .75, 12, 1); Beacons.Add(V(x, y + h + 14, z)); Occupy(x - 14, z - 14, x + 14, z + 14);
    }

    private void Runway()
    {
        const double z = -1080, x0 = -1150, x1 = 950, w = 46; Strip(Large[SiteFinishes.Gravel], x0 - 20, z, x1 + 20, z, w + 18, .035); Strip(Large[SiteFinishes.Asphalt], x0, z, x1, z, w, .065);
        var paint = Large[SiteFinishes.Paint]; for (double x = x0 + 120; x < x1 - 120; x += 60) Strip(paint, x, z, x + 32, z, .9, .1);
        foreach (int s in new[] { -1, 1 }) { Strip(paint, x0 + 6, z + s * (w / 2 - 1.2), x1 - 6, z + s * (w / 2 - 1.2), .9, .1); for (int i = 0; i < 6; i++) { double q = z + s * (3.2 + i * 3.2); Strip(paint, x0 + 12, q, x0 + 46, q, 1.8, .1); Strip(paint, x1 - 46, q, x1 - 12, q, 1.8, .1); } Strip(paint, x0 + 320, z + s * 9, x0 + 370, z + s * 9, 5, .1); Strip(paint, x1 - 370, z + s * 9, x1 - 320, z + s * 9, 5, .1); }
        Occupy(x0 - 60, z - 60, x1 + 60, z + 50);
        // Apron, taxiways and two arched hangars.
        Surface("slab", -330, -1000, 220, 60); Strip(Large[SiteFinishes.Asphalt], -300, -940, -300, z + w / 2, 18, .06); Strip(Large[SiteFinishes.Asphalt], -140, -940, -140, z + w / 2, 18, .06);
        foreach (double x in new[] { -272.0, -188 })
        {
            double hz = -920, y = Lowest(x - 26, hz - 28, x + 26, hz + 28); var shell = Large.Tiled("hangar"); Metric(shell, 12); const int n = 18; Vector3 A(int i, double q) { double a = Math.PI * i / n; return V(x + Math.Cos(a) * 26, y - 1 + Math.Pow(Math.Sin(a), .8) * 21, q); }
            for (int i = 0; i < n; i++) shell.Quad(A(i, hz + 28), A(i, hz - 28), A(i + 1, hz - 28), A(i + 1, hz + 28)); var end = Large[SiteFinishes.Wall];
            for (int i = 0; i < n; i++) { end.Triangle(V(x, y - 1, hz + 27.6), A(i, hz + 27.6), A(i + 1, hz + 27.6)); end.Triangle(V(x, y - 1, hz - 27.6), A(i + 1, hz - 27.6), A(i, hz - 27.6)); }
            Large[SiteFinishes.Navy].Box(x - 17, x + 17, y, y + 12, hz - 28, hz - 27.5); for (int i = 0; i < 6; i++) Detail[SiteFinishes.Dark].Box(x - 17 + i * 6.8 - .1, x - 17 + i * 6.8 + .1, y, y + 12, hz - 28.05, hz - 27.9); Large[SiteFinishes.Orange].Box(x - 17.5, x + 17.5, y + 12, y + 13, hz - 28.2, hz - 27.5); Occupy(x - 30, hz - 32, x + 30, hz + 32);
        }
        // Control tower.
        double tx = -90, tz = -968, ty = Ground(tx, tz); In(Large[SiteFinishes.Wall], Place(tx, ty, tz), k => k.Lathe([(-2, 0), (-2, 3.2), (24, 2.6), (26, 5), (26.6, 5)], 8)); In(Large[SiteFinishes.Glass, SectionGlow.Window], Place(tx, ty, tz), k => k.Lathe([(26.6, 4.8), (30.2, 5.8)], 8)); In(Large[SiteFinishes.Roof], Place(tx, ty, tz), k => k.Lathe([(30.2, 6.2), (31, 6.2), (31.6, 4), (31.6, 0)], 8)); Large[SiteFinishes.Steel].Rod(V(tx, ty + 31, tz), V(tx, ty + 40, tz), .15, 6, .05); Beacons.Add(V(tx, ty + 40, tz)); Occupy(tx - 10, tz - 10, tx + 10, tz + 10);
    }

    private void Dishes()
    {
        void Dish(double x, double z, double r, double yaw, double tilt)
        {
            double y = Ground(x, z), pivot = y + r * 1.05; var white = Large[SiteFinishes.WhiteTank]; var steel = Large[SiteFinishes.Steel]; In(Large[SiteFinishes.Wall], Place(x, y, z), k => k.Lathe([(-2, 0), (-2, r * .42), (r * .16, r * .42), (r * .2, r * .34), (r * .2, 0)], 24));
            Vector3 aim = Vector3.Normalize(V(Math.Cos(yaw) * Math.Cos(tilt), Math.Sin(tilt), Math.Sin(yaw) * Math.Cos(tilt))), side = Vector3.Normalize(Vector3.Cross(aim, Vector3.UnitY)), hub = V(x, pivot, z); foreach (int s in new[] { -1, 1 }) for (int k = -1; k <= 1; k += 2) steel.Rod(V(x, y + r * .2, z) + side * (float)(s * r * .3) + Vector3.Cross(side, Vector3.UnitY) * (float)(k * r * .26), hub + side * (float)(s * r * .24), r * .035, 6);
            steel.Rod(hub - side * (float)(r * .3), hub + side * (float)(r * .3), r * .06, 10); var frame = MeshKit.Aim(hub + aim * (float)(r * .12), aim, side); var back = new (double, double)[13]; var bowl = new (double, double)[13]; for (int i = 0; i < 13; i++) { double t = i / 12.0; back[i] = (r * .30 * t * t - r * .02, r * t); bowl[12 - i] = (r * .30 * t * t, r * t); }
            In(white, frame, k => { k.Lathe(bowl, 40, creaseDegrees: 60); k.Lathe([(r * .28, r * .995), (r * .30, r)], 40); }); In(steel, frame, k => { k.Lathe(back, 40, creaseDegrees: 60); for (int i = 0; i < 4; i++) k.Rod(V(Math.Cos(i * Math.PI / 2 + .7) * r * .8, r * .19, Math.Sin(i * Math.PI / 2 + .7) * r * .8), V(0, r * .74, 0), r * .014, 5); k.Cylinder(r * .66, r * .78, r * .07, 14); k.Cylinder(-r * .22, 0, r * .3, 16, r * .4); });
            Occupy(x - r - 6, z - r - 6, x + r + 6, z + r + 6);
        }
        Dish(-392, -330, 21, 2.6, .95); foreach (var (x, z) in new[] { (-452.0, -392.0), (-452, -430), (-418, -412) }) Dish(x, z, 7.5, -.5, .75);
    }

    private void Roads()
    {
        Road(70, -52, 70, -600); Road(70, -52, 46, -52); Road(-80, -90, -80, -600); Road(-80, -90, -120, -90, 6); Road(-80, -600, 200, -600); Road(-80, -455, -400, -455); Road(-400, -455, -400, -370, 6); Road(-400, -470, -400, -900); Road(-400, -900, -345, -900, 7); Road(70, -52, 210, -52, 6); Road(200, -600, 200, -470); Road(200, -470, 640, -380);
    }

    private void Fence()
    {
        var kit = Detail[SiteFinishes.Steel]; const double half = 225, west = -225, north = -150, south = 120;
        void Run(double x0, double z0, double x1, double z1)
        {
            double length = Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0)); int n = (int)(length / 6);
            for (int i = 0; i < n; i++)
            {
                double x = x0 + (x1 - x0) * i / n, z = z0 + (z1 - z0) * i / n, nx = x0 + (x1 - x0) * (i + 1) / n, nz = z0 + (z1 - z0) * (i + 1) / n; if (Math.Abs(z - north) < 1 && (Math.Abs(x) < 34 || Math.Abs(x - 70) < 9 || Math.Abs(x + 80) < 9)) continue;
                double y = Ground(x, z), ny = Ground(nx, nz); kit.Box(x - .05, x + .05, y - .5, y + 2.6, z - .05, z + .05); foreach (double h in new[] { .5, 1.4, 2.4 }) kit.Beam(V(x, y + h, z), V(nx, ny + h, nz), .035, .035);
            }
        }
        Run(west, north, half, north); Run(half, north, half, south); Run(half, south, west, south); Run(west, south, west, north);
    }

    /// <summary>Mast with a rack of floods, aimed at the pad.</summary>
    private void LightPoles()
    {
        foreach (var (x, z) in new[] { (-41.0, 38.0), (41, 38), (-41, -44), (43, -44) })
        {
            double y = .05, h = 25; var steel = Large[SiteFinishes.Steel]; steel.Rod(V(x, y, z), V(x, y + h, z), .34, 8, .2); double a = Math.Atan2(-z, -x); Vector3 aim = V(Math.Cos(a), -.35, Math.Sin(a)), side = V(-Math.Sin(a), 0, Math.Cos(a)), top = V(x, y + h, z);
            for (int r = 0; r < 2; r++) { Vector3 row = top + V(0, -.9 + r * 1.5, 0); steel.Beam(row - side * 2.6f, row + side * 2.6f, .14, .14); for (int i = 0; i < 4; i++) { Vector3 c = row + side * (-2.1f + i * 1.4f) + aim * .15f; steel.Rod(c, c + aim * .5f, .42, 10, .52); Large[SiteFinishes.Lamp, SectionGlow.Lamp].Rod(c + aim * .5f, c + aim * .53f, .48, 10); } }
            Lamps.Add(top + aim * 1.1f + V(0, .1, 0));
        }
        // Street lamps along the main roads.
        for (double z = -90; z > -600; z -= 46) foreach (double x in new[] { 76.0, -74 }) { double y = Ground(x, z); Detail[SiteFinishes.Steel].Pipe([V(x, y, z), V(x, y + 8, z), V(x + (x > 0 ? -2.4 : 2.4), y + 8.6, z)], .08, 6, 1); Detail[SiteFinishes.Lamp, SectionGlow.Lamp].Box(x + (x > 0 ? -2.9 : 1.9), x + (x > 0 ? -1.9 : 2.9), y + 8.45, y + 8.6, z - .2, z + .2); }
    }

    // ---- planting -------------------------------------------------------------------

    private readonly SiteGarden _garden = garden ?? SiteGarden.Home;
    private readonly Random _luck = new(41);
    /// <summary>Whether something may grow here. Asks for no luck where everything does, so that home looks as it always has.</summary>
    private bool Grows(double share) => share >= 1 || share > 0 && _luck.NextDouble() < share;

    private void Planting()
    {
        bool Free(double x, double z) { if (Math.Abs(x) < 240 && z is > -160 and < 130) return false; foreach (var o in _occupied) if (x > o.X0 && x < o.X1 && z > o.Z0 && z < o.Z1) return false; return true; }
        int trees = 0; // Copses rather than an even scatter, with scrub filling between.
        for (int c = 0; c < 190; c++)
        {
            double a = Next() * Math.PI * 2, r = 190 + Math.Pow(Next(), .7) * 1750, cx = Math.Cos(a) * r, cz = Math.Sin(a) * r - 420, spread = 14 + Next() * 60; int n = 5 + (int)(Next() * 26); bool dry = Next() < .3;
            for (int i = 0; i < n && trees < 3200; i++)
            {
                double t = Next() * Math.PI * 2, q = Math.Sqrt(Next()) * spread, x = cx + Math.Cos(t) * q, z = cz + Math.Sin(t) * q; if (!Free(x, z)) continue; double y = groundHeight(x, z); if (double.IsNaN(y)) continue;
                double kind = Next(), size = .7 + Next() * .7; var (woods, scrub) = _garden.At(x, z); if (!Grows(kind < .35 ? scrub : woods)) continue; trees++; if (kind < .35) Bush(x, y, z, 1.3 * size, dry); else if (kind < .82) Broadleaf(x, y, z, 6.2 * size, dry); else Pine(x, y, z, 10.5 * size);
            }
        }
        for (int i = 0; i < 900; i++) { double x = (Next() - .5) * 1500, z = (Next() - .72) * 1500; if (!Free(x, z)) continue; double y = groundHeight(x, z); if (!double.IsNaN(y) && Grows(_garden.At(x, z).Scrub)) Bush(x, y, z, .5 + Next() * .9, Next() < .5); }
    }
    private MeshKit Leaves(bool dry) => Large[dry ? _garden.Dry : _garden.Leaf];
    private void Blob(MeshKit kit, double x, double y, double z, double r, double squash, int sides)
    { double turn = Next() * 6; In(kit, Place(x, y, z, turn), k => k.Lathe([(-r * squash, 0), (-r * squash * .55, r * .82), (r * squash * .12, r), (r * squash * .72, r * .62), (r * squash, 0)], sides, creaseDegrees: 75)); }
    private void Bush(double x, double y, double z, double r, bool dry) => Blob(Leaves(dry), x, y + r * .25, z, r, .62, 6);
    private void Broadleaf(double x, double y, double z, double h, bool dry)
    {
        Large[SiteFinishes.Bark].Rod(V(x, y - .4, z), V(x, y + h * .5, z), h * .035, 5, h * .02); var leaves = Leaves(dry); Blob(leaves, x, y + h * .66, z, h * .34, .78, 8);
        double a = Next() * 6; Blob(leaves, x + Math.Cos(a) * h * .20, y + h * .54, z + Math.Sin(a) * h * .20, h * .24, .75, 7); Blob(leaves, x - Math.Cos(a) * h * .17, y + h * .60, z - Math.Sin(a) * h * .17, h * .22, .8, 7);
    }
    private void Pine(double x, double y, double z, double h)
    { Large[SiteFinishes.Bark].Rod(V(x, y - .4, z), V(x, y + h * .3, z), h * .022, 5); In(Leaves(false), Place(x, y, z, Next() * 6), k => { k.Lathe([(h * .20, 0), (h * .18, h * .17), (h * .55, h * .06), (h * .56, 0)], 8); k.Lathe([(h * .44, 0), (h * .42, h * .13), (h * .78, h * .035), (h * .79, 0)], 8); k.Lathe([(h * .68, 0), (h * .66, h * .085), (h, 0)], 7); }); }
}
