using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;

namespace Game.Client.Visuals;

// Hardware that touches the vehicle: launch table, hold-down clamps, service tower and swing arms.
internal sealed partial class LaunchComplexVisuals
{
    private static Vector3 V(double x, double y, double z) => new((float)x, (float)y, (float)z);
    private static Vector3 Polar(double r, double y, double a) => V(r * Math.Cos(a), y, r * Math.Sin(a));
    private static double Ease(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

    internal static PartModel ServiceStructure(in VehicleFit fit, out List<Vector3> lamps, out List<Vector3> beacons, out double towerTop)
    {
        var kit = new PartModels.Kit(); lamps = []; beacons = [];
        LaunchTable(kit, fit); Deluge(kit, fit); Clamps(kit, fit);
        // Tower stands north-west, clear of the trench and of the eastward climb-out.
        double reach = Math.Max(0, fit.Radius - 2.5), tx = -7.6 - reach * .7, tz = -8.6 - reach * .7; double height = Math.Max(20, Math.Ceiling((fit.Height + 5) / 4) * 4);
        Tower(kit, tx, tz, height, lamps); beacons.Add(V(tx, height + 13.5, tz)); towerTop = height + 14;
        double[] levels = fit.Height < 9 ? [.55] : fit.Height < 22 ? [.36, .66] : [.26, .50, .74];
        foreach (double level in levels) Arm(kit, tx, tz, fit.Height * level, fit, crew: false);
        Arm(kit, tx, tz, Math.Max(2.5, fit.Height - 1.4), fit, crew: true);
        return kit.Build();
    }

    /// <summary>What a small pad has instead: only what carries the craft and lets go of it.</summary>
    private static PartModel FieldStructure(in VehicleFit fit) { var kit = new PartModels.Kit(); LaunchTable(kit, fit); Clamps(kit, fit); return kit.Build(); }

    private static double Opening(in VehicleFit fit, double half) => Math.Clamp(fit.BaseRadius + .55, 1.3, half - 1.8);
    private static void LaunchTable(PartModels.Kit kit, in VehicleFit fit)
    {
        // Steel deck bridging the trench with an exhaust opening sized to the engines above it.
        double half = Math.Max(6.2, fit.Radius + 3.2), hole = Opening(fit, half), y = .06; const int n = 32; var deck = kit.Tiled("grating"); deck.UvPerMetre = .5; var steel = kit[SiteFinishes.Steel];
        Vector2 Edge(double a) { double c = Math.Cos(a), s = Math.Sin(a), k = half / Math.Max(Math.Abs(c), Math.Abs(s)); return new((float)(c * k), (float)(s * k)); }
        for (int i = 0; i < n; i++)
        {
            double a0 = Math.PI * 2 * i / n, a1 = Math.PI * 2 * (i + 1) / n; Vector2 e0 = Edge(a0), e1 = Edge(a1); Vector3 o0 = V(e0.X, y, e0.Y), o1 = V(e1.X, y, e1.Y), h0 = Polar(hole, y, a0), h1 = Polar(hole, y, a1);
            deck.Triangle(h0, h1, o1); deck.Triangle(h0, o1, o0); steel.Quad(h1, h0, h0 - Vector3.UnitY * 1.1f, h1 - Vector3.UnitY * 1.1f);
            steel.Quad(h0 + Vector3.UnitY * .14f, h1 + Vector3.UnitY * .14f, Polar(hole + .22, y + .14, a1), Polar(hole + .22, y + .14, a0)); steel.Quad(h1, h1 + Vector3.UnitY * .14f, h0 + Vector3.UnitY * .14f, h0); steel.Quad(Polar(hole + .22, y, a0), Polar(hole + .22, y + .14, a0), Polar(hole + .22, y + .14, a1), Polar(hole + .22, y, a1));
        }
        foreach (int s in new[] { -1, 1 }) { steel.Box(-half, half, y - 1.1, y - .03, s * half - .3, s * half + .3); steel.Box(s * half - .3, s * half + .3, y - 1.1, y - .03, -half, half); }
        foreach (int s in new[] { -1, 1 }) kit[SiteFinishes.YellowPaint].Box(-half, half, y, y + .03, s * half - .28, s * half + .28);
    }
    /// <summary>Nozzles all round the opening, to drown the noise.</summary>
    private static void Deluge(PartModels.Kit kit, in VehicleFit fit)
    {
        double hole = Opening(fit, Math.Max(6.2, fit.Radius + 3.2)), y = .06;
        for (int i = 0; i < 12; i++) { double a = Math.PI * 2 * (i + .5) / 12; Vector3 at = Polar(hole + .85, y, a); kit[SiteFinishes.WhiteTank].Pipe([at, at + V(0, .5, 0), at + V(0, .62, 0) + Polar(-.34, 0, a)], .07, 8, 1); }
        kit[SiteFinishes.WhiteTank].Ring(y + .10, hole + .85, .075, 40);
    }

    private static void Clamps(PartModels.Kit kit, in VehicleFit fit)
    {
        double hull = fit.Reach(fit.GripHeight), grip = Math.Max(.5, fit.GripHeight), pivot = hull + .55 + .08 * hull;
        for (int i = 0; i < 4; i++)
        {
            double a = i * Math.PI / 2; var turn = QuatD.FromAxisAngle(Vec3d.UnitY, -a); kit.Node = 0;
            void Fixed(MeshKit k, Action<MeshKit> draw) { var saved = k.Frame; k.Frame = Matrix4x4.CreateRotationY((float)-a) * saved; draw(k); k.Frame = saved; }
            Fixed(kit[SiteFinishes.Steel], k => { k.Box(pivot - .28, pivot + .62, .06, .34, -.42, .42); foreach (int s in new[] { -1, 1 }) k.Quad(V(pivot - .2, .34, s * .3 + .05), V(pivot + .5, .34, s * .3 + .05), V(pivot + .1, .82, s * .3 + .05), V(pivot - .1, .82, s * .3 + .05)); foreach (int s in new[] { -1, 1 }) k.Box(pivot - .16, pivot + .16, .3, .8, s * .3 - .05, s * .3 + .05); k.Rod(V(pivot, .62, -.42), V(pivot, .62, .42), .09, 12); });
            // The hook swings outboard about its base pin at release.
            kit.AddNode(t => (turn.Rotate(new Vec3d(pivot, .62, 0)), turn * QuatD.FromAxisAngle(Vec3d.UnitZ, -.72 * Ease(t * 2.4)), 1));
            var arm = kit[SiteFinishes.Orange]; arm.Beam(V(0, 0, 0), V(.06, grip - .52, 0), .34, .30, Vector3.UnitZ); arm.Beam(V(.10, grip - .60, 0), V(hull - pivot + .015, grip - .60, 0), .26, .22, Vector3.UnitZ);
            kit[SiteFinishes.Steel].Box(hull - pivot + .01, hull - pivot + .11, grip - .80, grip - .42, -.19, .19); kit[SiteFinishes.Steel].Rod(V(.38, -.30, 0), V(.12, (grip - .6) * .72, 0), .055, 10);
        }
        kit.Node = 0;
    }

    private static void Tower(PartModels.Kit kit, double x, double z, double height, List<Vector3> lamps)
    {
        const double side = 5; double s = side / 2; var red = kit[SiteFinishes.Tower]; var steel = kit[SiteFinishes.Steel]; var rail = kit[SiteFinishes.YellowPaint]; SitePlan.Lattice(x, .05, z, side, height, red, 4, .17);
        var deck = kit.Tiled("grating"); int floors = (int)(height / 4);
        for (int i = 1; i <= floors; i++)
        {
            double y = .05 + i * 4; deck.UvPerMetre = .5; deck.Box(x - s, x + s, y - .06, y, z - s, z + s);
            foreach (double h in new[] { .55, 1.1 }) foreach (int k in new[] { -1, 1 }) { rail.Box(x - s, x + s, y + h - .025, y + h + .025, z + k * s - .025, z + k * s + .025); rail.Box(x + k * s - .025, x + k * s + .025, y + h - .025, y + h + .025, z - s, z + s); }
            // Switchback stairs.
            double x0 = x - s + .5, x1 = x + s - .7; red.Beam(V(i % 2 == 0 ? x0 : x1, y - 4, z - s + .8), V(i % 2 == 0 ? x1 : x0, y, z - s + .8), .9, .08, Vector3.UnitZ);
            if (i % 3 == 0) steel.Box(x + s - 1.7, x + s - .3, y, y + 1.3, z - s + 1.8, z - s + 2.6);
        }
        // Lift shaft, cable tray and propellant risers.
        kit[SiteFinishes.Wall].Box(x - .95, x + .95, .05, height + 2.6, z + .1, z + 2.1); steel.Box(x - s - .55, x - s, .05, height, z - .5, z + .5);
        for (int i = 0; i < 3; i++) (i == 0 ? kit[SiteFinishes.WhiteTank] : steel).Rod(V(x + s + .22, .05, z - 1.6 + i * .62), V(x + s + .22, height * (.95 - i * .14), z - 1.6 + i * .62), .17 - .03 * i, 10);
        // Hammerhead crane and lightning mast on the crown.
        double top = height + .05; SitePlan.Lattice(x, top, z, 2.6, 4.2, red, 2.1, .11); Vector3 out_ = Vector3.Normalize(V(-x, 0, -z)); Vector3 root = V(x, top + 4.2, z), tip = root + out_ * 11.5f, tail = root - out_ * 4.5f;
        for (int k = -1; k <= 1; k += 2) { Vector3 sideways = Vector3.Cross(out_, Vector3.UnitY) * (.55f * k); red.Beam(tail + sideways, tip + sideways, .16, .22); red.Rod(root + V(0, 2.4, 0), tip + sideways, .06, 5); red.Rod(root + V(0, 2.4, 0), tail + sideways, .06, 5); }
        for (int i = 0; i < 10; i++) { Vector3 at = Vector3.Lerp(tail, tip, (i + .5f) / 10), w = Vector3.Cross(out_, Vector3.UnitY) * .55f; red.Rod(at - w, at + w + out_ * 1.2f, .05, 4); }
        kit[SiteFinishes.Dark].Box(tail.X - .7, tail.X + .7, tail.Y - 1, tail.Y + .5, tail.Z - .7, tail.Z + .7); Vector3 hook = root + out_ * 8.5f; kit[SiteFinishes.Dark].Rod(hook, hook - Vector3.UnitY * 3.6f, .035, 4); kit[SiteFinishes.YellowPaint].Box(hook.X - .22, hook.X + .22, hook.Y - 4.2, hook.Y - 3.6, hook.Z - .22, hook.Z + .22);
        kit[SiteFinishes.WhiteTank].Rod(V(x, top + 4.2, z), V(x, top + 11.5, z), .22, 10, .12); steel.Rod(V(x, top + 11.5, z), V(x, top + 14, z), .04, 5, .015);
        for (int i = 1; i < floors; i += 2) { kit[SiteFinishes.Lamp, SectionGlow.Lamp].Box(x + s, x + s + .12, .05 + i * 4 + 2.2, .05 + i * 4 + 2.45, z + s - .5, z + s); if (i % 4 == 1) lamps.Add(V(x + s + .2, .05 + i * 4 + 2.3, z + s)); }
    }

    /// <summary>Truss gangway hinged on the tower's near corner; swings clear at release.</summary>
    private static void Arm(PartModels.Kit kit, double tx, double tz, double y, VehicleFit fit, bool crew)
    {
        var hinge = new Vec3d(tx + 2.5, y, tz + 2.5); double bearing = Math.Atan2(-hinge.Z, -hinge.X), length = Math.Sqrt(hinge.X * hinge.X + hinge.Z * hinge.Z) - fit.Reach(y) - (crew ? .12 : .06); if (length < 1) return;
        double swing = crew ? 1.75 : 1.45, delay = crew ? 0 : .12; var aim = QuatD.FromAxisAngle(Vec3d.UnitY, -bearing);
        kit.AddNode(t => (hinge, QuatD.FromAxisAngle(Vec3d.UnitY, swing * Ease((t - delay) / (1 - delay))) * aim, 1));
        var truss = kit[crew ? SiteFinishes.Wall : SiteFinishes.Tower]; double w = crew ? .75 : .42, h = crew ? 2.1 : .85, end = crew ? Math.Max(1.2, length - 2.0) : length - .5; int bays = Math.Max(2, (int)(length / 1.3));
        foreach (int s in new[] { -1, 1 })
        {
            truss.Beam(V(0, 0, s * w), V(end, 0, s * w), .10, .10); truss.Beam(V(0, h, s * w), V(end, h, s * w), .10, .10);
            for (int i = 0; i <= bays; i++) { double x = end * i / bays; truss.Box(x - .04, x + .04, 0, h, s * w - .04, s * w + .04); if (i < bays) truss.Rod(V(x, i % 2 == 0 ? 0 : h, s * w), V(end * (i + 1) / bays, i % 2 == 0 ? h : 0, s * w), .035, 4); }
        }
        var deck = kit.Tiled("grating"); deck.UvPerMetre = .5; deck.Box(0, end, -.03, .03, -w, w); kit[SiteFinishes.Steel].Rod(V(0, -.6, 0), V(0, h + .5, 0), .14, 10);
        if (crew)
        {
            // White room against the hatch.
            var white = kit[SiteFinishes.WhiteTank]; white.Box(end, length - .15, -.1, 2.5, -1.15, 1.15); kit[SiteFinishes.Dark].Box(length - .15, length, .15, 2.2, -.8, .8); kit[SiteFinishes.Orange].Box(end - .01, length - .14, 2.05, 2.25, -1.17, 1.17); kit[SiteFinishes.Glass, SectionGlow.Window].Box(end + .3, length - .5, 1.1, 1.75, -1.17, 1.17); return;
        }
        // Umbilical plate and slack hoses.
        kit[SiteFinishes.Steel].Box(length - .5, length - .12, -.05, h + .05, -.36, .36); kit[SiteFinishes.Orange].Box(length - .12, length, .12, h - .12, -.26, .26);
        for (int i = 0; i < 3; i++) { double z = -.28 + i * .28; kit[i == 1 ? SiteFinishes.WhiteTank : SiteFinishes.Dark].Pipe([V(0, h * .4, z), V(length * .3, -.55 - .15 * i, z), V(length * .72, -.75 - .1 * i, z), V(length - .35, .15 + .2 * i, z)], .055 + .015 * (i % 2), 8, 2); }
    }
}
