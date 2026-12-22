using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Craft;

namespace Game.Client.Visuals;

// Builders for the parts that go around the stock stack: recovery, control, power, science and structure.
internal static partial class PartModels
{
    private static double Ease(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
    private static void At(MeshKit kit, Matrix4x4 frame, Action<MeshKit> draw) { var saved = kit.Frame; kit.Frame = frame * saved; draw(kit); kit.Frame = saved; }

    /// <summary>Outward extent of a side part, falling back to the usual proportion for its size.</summary>
    private static double Out(in PartShape s, double share = .15) => s.Depth > 0 ? s.Depth : share * s.Diameter;

    /// <summary>Stowed canister, or a side pack; deploys a streamer first, then a gored canopy above the craft.</summary>
    private static void Parachute(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, r = d / 2, x = 0, neck = .72 * h; int seg = Segments(d); PartNode cover = p => (Vec3d.Zero, QuatD.Identity, p > .02 ? 0 : 1);
        if (s.Depth > 0)
        {
            double pack = s.Depth * .46; x = s.Depth * .52; neck = .80 * h;
            kit[Finishes.DarkSteel].Box(-.03, s.Depth * .3, .10 * h, .74 * h, -pack * .7, pack * .7);
            At(kit[Finishes.White], Matrix4x4.CreateTranslation(V(x, 0, 0)), k => { k.Lathe([(.02 * h, 0), (.03 * h, pack * .7), (.10 * h, pack), (.80 * h, pack), (.80 * h, 0)], 28); });
            foreach (double y in new[] { .22, .60 }) At(kit[Finishes.Steel], Matrix4x4.CreateTranslation(V(x, 0, 0)), k => k.Lathe([(y * h, pack), (y * h, pack * 1.05), (y * h + .03 * h, pack * 1.05), (y * h + .03 * h, pack)], 28));
            kit.AddNode(cover); At(kit[Finishes.Orange], Matrix4x4.CreateTranslation(V(x, 0, 0)), k => k.Lathe([(.80 * h, pack), (.88 * h, pack * .95), (.96 * h, pack * .6), (h, 0)], 28));
        }
        else
        {
            // Slim enough to sit on a capsule's docking collar, where most of them end up.
            double pack = .46 * r; kit[Finishes.DarkSteel].Lathe([(.002, 0), (.002, pack * .80), (.05 * h, pack * .84), (.05 * h, pack * 1.04), (.10 * h, pack * 1.04), (.10 * h, pack)], seg);
            kit.Skinned("chute:can", h).Lathe([(.10 * h, pack), (.70 * h, pack * .94)], seg); kit[Finishes.DarkSteel].Lathe([(.70 * h, pack * .94), (.70 * h, 0)], seg);
            // The cover is blown off when the chute fires.
            kit.AddNode(cover);
            kit[Finishes.Orange].Lathe([(.70 * h, pack * .94), (.78 * h, pack * .88), (.90 * h, pack * .60), (.97 * h, pack * .28), (h, 0)], seg);
            kit[Finishes.White].Bolts(10, .74 * h, pack * .91, Math.Min(.014, .02 * d));
        }

        bool drogue = s.Detail == "drogue"; double canopy = s.Canopy > 0 ? s.Canopy : Math.Max(4.2, 6.5 * d), riser = canopy * (drogue ? 3 : 1.55); int gores = drogue ? 16 : 24;
        kit.AddNode(p => { double open = Ease((p - .35) / .65), streamer = Ease(p / .3); return (new Vec3d(x, neck, 0), QuatD.Identity, p <= .025 ? 0 : .10 + .12 * streamer + .78 * open); });
        double Radius(double t) => canopy * Math.Sin(Math.Min(1, t) * Math.PI * .56);
        double Rise(double t) => riser + canopy * .78 * Math.Cos(t * Math.PI * .5);
        const int rows = 10;
        for (int g = 0; g < gores; g++)
        {
            double a0 = Math.PI * 2 * g / gores, a1 = Math.PI * 2 * (g + 1) / gores, mid = (a0 + a1) / 2;
            for (int i = 1; i < rows; i++)
            {
                if (drogue && i % 3 == 0) continue; // ribbon drogues let air through slots
                var cloth = kit[drogue ? i < 4 ? Finishes.Red : Finishes.White : g % 4 < 2 ? Finishes.Orange : Finishes.White];
                double t0 = i / (double)rows, t1 = (i + 1) / (double)rows;
                // Each gore billows between its seams; a vent stays open at the crown.
                double Bulge(double t) => 1 + .055 * Math.Sin(t * Math.PI * .5);
                Vector3 a = Polar(Radius(t1), Rise(t1), a0), b = Polar(Radius(t1) * Bulge(t1), Rise(t1) + canopy * .015, mid), c = Polar(Radius(t1), Rise(t1), a1);
                Vector3 e = Polar(Radius(t0), Rise(t0), a0), f = Polar(Radius(t0) * Bulge(t0), Rise(t0) + canopy * .015, mid), k = Polar(Radius(t0), Rise(t0), a1);
                cloth.Quad(a, e, f, b); cloth.Quad(b, f, k, c); cloth.Quad(b, f, e, a); cloth.Quad(c, k, f, b);
            }
            kit[Finishes.Rubber].Rod(V(0, 0, 0), Polar(Radius(1), Rise(1), a0), canopy * .0016, 3);
        }
        kit.Node = 0;
    }

    private static void HeatShield(Kit kit, PartShape s)
    {
        double r = s.Bottom / 2, h = s.Height; int seg = Segments(s.Diameter);
        // Blunt spherical face down; tiles are cut by the skin texture.
        double sag = Math.Min(h * .55, r * .28); var face = new (double, double)[13];
        for (int i = 0; i < 13; i++) { double t = i / 12.0; face[i] = (sag * t * t, r * .985 * t); }
        kit[Finishes.Ablator].Lathe(face, seg);
        kit[Finishes.Ablator].Lathe([(sag, r * .985), (sag + .04 * h, r), (sag + .10 * h, r)], seg);
        for (int ring = 1; ring <= 4; ring++) { double t = ring / 5.0; kit[Finishes.Soot].Ring(sag * t * t, r * .985 * t, .004, seg, 4); }
        kit[Finishes.Steel].Lathe([(sag + .10 * h, r), (sag + .14 * h, r * .97), (h * .96, r * .97), (h, r * .95), (h, 0)], seg);
        kit[Finishes.DarkSteel].Bolts(Math.Clamp((int)(Math.PI * s.Diameter / .25), 8, 48), (sag + .12 * h + h) / 2, r * .97, Math.Min(.014, h * .08));
    }

    private static void NoseCone(Kit kit, PartShape s)
    {
        double r = s.Bottom / 2, h = s.Height; int seg = Segments(s.Diameter); double ring = Math.Min(.05 * h, .08);
        // Von Karman ogive.
        double Radius(double y) { double t = Math.Acos(1 - 2 * Math.Clamp((h - y) / (h - ring), 0, 1)); return r * .985 * Math.Sqrt(Math.Max(0, t - Math.Sin(2 * t) / 2) / Math.PI); }
        var outline = new (double, double)[20]; for (int i = 0; i < 20; i++) { double t = 1 - Math.Pow(1 - i / 19.0, 1.6), y = ring + (h - ring) * t; outline[i] = (y, i == 19 ? 0 : Radius(y)); }
        kit.Skinned(Livery("nose", s), h).Lathe(outline, seg);
        Flange(kit, 0, ring, r); kit[Finishes.DarkSteel].Lathe([(.003, 0), (.003, r * .92)], seg);
        kit[Finishes.Steel].Rod(V(0, h * .985, 0), V(0, h, 0), .006 * s.Diameter + .003, 8, .003);
        for (int i = 0; i < 2; i++) { double w = .02 / r; kit[Finishes.White].Patch(Radius, ring, h * .8, i * Math.PI - w, i * Math.PI + w, .010, 1, 12); }
    }

    /// <summary>One swept fin on a radial socket.</summary>
    private static void Fins(Kit kit, PartShape s)
    {
        bool moving = s.Detail == "control"; double d = s.Diameter, h = s.Height, full = s.Depth > 0 ? s.Depth : Math.Max(.45 * d, h * .55), foot = moving ? .07 * full : .012;
        double root = h * .92, span = full - foot, tip = root * .45, sweep = root * .38, t = Math.Clamp(.030 * span, .008, .06);
        Vector3 P(double x, double y, double z) => V(x, y, z);
        kit[Finishes.DarkSteel].Box(-.04, foot + (moving ? -.25 * foot : .010), .02 * h, .98 * h, -t * 1.9, t * 1.9);
        // Diamond section: chamfered leading and trailing edges around a flat panel.
        void Panel(MeshKit k, double x0, double x1, double inset)
        {
            double f0 = (x0 - foot) / span, f1 = (x1 - foot) / span;
            double Lead(double f) => .04 * h + root - sweep * f - (root - tip) * .25 * f; double Trail(double f) => .04 * h + (root - tip) * .35 * f - .10 * h * f;
            foreach (int side in new[] { -1, 1 })
            {
                double z0 = side * t * (1 - .55 * f0), z1 = side * t * (1 - .55 * f1), e0 = (Lead(f0) - Trail(f0)) * inset, e1 = (Lead(f1) - Trail(f1)) * inset;
                Vector3 a = P(x0, Trail(f0) + e0, z0), b = P(x1, Trail(f1) + e1, z1), c = P(x1, Lead(f1) - e1, z1), g = P(x0, Lead(f0) - e0, z0);
                Vector3 la = P(x0, Lead(f0), 0), lb = P(x1, Lead(f1), 0), ta = P(x0, Trail(f0), 0), tb = P(x1, Trail(f1), 0);
                if (side > 0) { k.Quad(a, b, c, g); k.Quad(g, c, lb, la); k.Quad(ta, tb, b, a); } else { k.Quad(b, a, g, c); k.Quad(c, g, la, lb); k.Quad(tb, ta, a, b); }
            }
            if (f1 > .999) { k.Quad(P(x1, Trail(1), 0), P(x1, Trail(1) + (Lead(1) - Trail(1)) * inset, -t * .45), P(x1, Lead(1) - (Lead(1) - Trail(1)) * inset, -t * .45), P(x1, Lead(1), 0)); k.Quad(P(x1, Lead(1), 0), P(x1, Lead(1) - (Lead(1) - Trail(1)) * inset, t * .45), P(x1, Trail(1) + (Lead(1) - Trail(1)) * inset, t * .45), P(x1, Trail(1), 0)); }
        }
        Panel(kit[moving ? Finishes.Black : Finishes.White], foot, foot + span * .70, .10); Panel(kit[Finishes.Orange], foot + span * .70, foot + span * .82, .10); Panel(kit[moving ? Finishes.White : Finishes.Black], foot + span * .82, foot + span, .10);
        // Movable surfaces turn on a shaft that shows in the gap at the root.
        if (moving) kit[Finishes.Steel].Rod(V(-.02, .46 * h, 0), V(foot + span * .3, .46 * h, 0), t * 1.7, 14);
        else kit[Finishes.DarkSteel].Rod(V(foot, .12 * h, 0), V(foot + span * .25, .12 * h, 0), t * 1.25, 10);
    }

    private static void CellGrid(MeshKit kit, double x0, double x1, double y0, double y1, double z0, double z1, bool flat)
    {
        double w = flat ? z1 - z0 : x1 - x0; int columns = Math.Clamp((int)(w / .12), 3, 16), rows = Math.Clamp((int)((y1 - y0) / .12), 3, 24); const double gap = .004;
        for (int c = 0; c < columns; c++) for (int r = 0; r < rows; r++)
        {
            double u0 = w * c / columns + gap, u1 = w * (c + 1) / columns - gap, v0 = y0 + (y1 - y0) * r / rows + gap, v1 = y0 + (y1 - y0) * (r + 1) / rows - gap;
            if (flat) kit.Quad(V(x1, v0, z1 - u0), V(x1, v0, z1 - u1), V(x1, v1, z1 - u1), V(x1, v1, z1 - u0)); else kit.Quad(V(x0 + u0, v0, z1), V(x0 + u1, v0, z1), V(x0 + u1, v1, z1), V(x0 + u0, v1, z1));
        }
    }

    /// <summary>Body-mounted panel, or an accordion wing that lies folded against the hull and unfolds outwards.</summary>
    private static void SolarPanel(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, reach = Out(s, 2);
        if (reach < .12)
        {
            double w = h * .42; kit[Finishes.White].Box(-.03, reach * .7, 0, h, -w, w); CellGrid(kit[Finishes.Cells], 0, reach * .8, .03 * h, .97 * h, -w * .95, w * .95, true);
            foreach (int k in new[] { -1, 1 }) kit[Finishes.Steel].Box(-.03, reach, k < 0 ? 0 : h * .985, k < 0 ? h * .015 : h, -w, w); return;
        }
        const int panels = 5; const double t = .012; double arm = Math.Min(.07 * reach + .03, .16), l = (reach - arm) / panels, tall = h * .47, stack = Math.Max(.014, ((s.Folded > 0 ? s.Folded : .12 * d) - arm) / panels * .8);
        kit[Finishes.DarkSteel].Box(-.04, arm * .55, h * .36, h * .64, -h * .12, h * .12); kit[Finishes.Steel].Rod(V(arm * .55, h * .30, 0), V(arm * .55, h * .70, 0), Math.Min(.03, h * .035), 14);
        for (int i = 0; i < panels; i++)
        {
            int index = i;
            kit.AddNode(p =>
            {
                // Hinges alternate, so the angle between neighbours closes to zero when folded.
                double fold = (1 - Ease(p)) * 1.55; var at = new Vec3d(arm, h / 2, 0); double angle = 0;
                for (int k = 0; k <= index; k++) { angle = (k % 2 == 0 ? 1 : -1) * fold; if (k < index) at += new Vec3d(Math.Cos(angle), 0, -Math.Sin(angle)) * l; }
                return (at + new Vec3d(stack * index * (1 - Ease(p)), 0, (1 - Ease(p)) * l * .5), QuatD.FromAxisAngle(Vec3d.UnitY, angle), 1);
            });
            kit[Finishes.White].Box(.006, l - .006, -tall, tall, -t / 2, t / 2 - .003); CellGrid(kit[Finishes.Cells], .016, l - .016, -tall * .97, tall * .97, 0, t / 2, false);
            kit[Finishes.Steel].Rod(V(0, -tall * 1.04, 0), V(0, tall * 1.04, 0), .009, 8); if (i == panels - 1) kit[Finishes.Orange].Box(l - .02, l, -tall, tall, -t * .6, t * .6);
        }
        kit.Node = 0;
    }

    private static void Battery(Kit kit, PartShape s)
    {
        double r = s.Bottom / 2, h = s.Height;
        if (s.Detail == "generator") { Generator(kit, Out(s), h); return; }
        if (s.Depth > 0)
        {
            double w = h * .42, x = s.Depth; kit[Finishes.DarkSteel].Box(-.03, x * .12, .15 * h, .85 * h, -w * .8, w * .8); kit[Finishes.White].Box(0, x * .80, .05 * h, .95 * h, -w, w);
            for (int i = 0; i < 3; i++) { double z = (i - 1) * w * .62; kit[Finishes.Black].Box(x * .7, x, .12 * h, .72 * h, z - w * .26, z + w * .26); kit[Finishes.Copper].Box(x * .7, x * .93, .76 * h, .84 * h, z - w * .16, z + w * .16); }
            kit[Finishes.Orange].Box(x * .7, x * .82, .88 * h, .93 * h, -w * .9, w * .9); return;
        }
        int seg = Segments(s.Diameter), n = Math.Clamp((int)(Math.PI * s.Diameter / .34), 6, 30);
        Flange(kit, 0, .14 * h, r); Flange(kit, .86 * h, .14 * h, r); kit[Finishes.DarkSteel].Lathe([(.002, 0), (.002, r * .92)], seg); kit[Finishes.DarkSteel].Lathe([(h - .002, r * .92), (h - .002, 0)], seg);
        kit[Finishes.DarkSteel].Lathe([(.14 * h, r * .88), (.86 * h, r * .88)], seg);
        for (int i = 0; i < n; i++)
        {
            double a = Math.PI * 2 * i / n, w = Math.PI * .82 / n;
            kit[i % 6 == 0 ? Finishes.Orange : Finishes.Black].Patch(_ => r * .88, .18 * h, .82 * h, a - w, a + w, r * .085, 4); kit[Finishes.Copper].Patch(_ => r * .965, .64 * h, .74 * h, a - w * .5, a + w * .5, .010, 2);
        }
    }

    /// <summary>Radioisotope generator: a hot core held off the hull inside radiator fins.</summary>
    private static void Generator(Kit kit, double depth, double h)
    {
        double x = depth * .56, r = depth * .44; var place = Matrix4x4.CreateTranslation(V(x, 0, 0));
        foreach (double y in new[] { .16, .80 }) kit[Finishes.DarkSteel].Box(-.03, x, y * h, (y + .04) * h, -r * .35, r * .35);
        At(kit[Finishes.Black], place, k => k.Lathe([(0, 0), (.02 * h, r * .5), (.08 * h, r * .56), (.92 * h, r * .56), (.98 * h, r * .5), (h, 0)], 24));
        for (int i = 0; i < 8; i++) { double a = Math.PI / 8 + i * Math.PI / 4; At(kit[Finishes.White], place, k => k.Beam(Polar(r * .74, .14 * h, a), Polar(r * .74, .86 * h, a), .008, r * .52, Polar(1, 0, a))); }
        At(kit[Finishes.Orange], place, k => k.Lathe([(.90 * h, r * .565), (.90 * h, r * .60), (.93 * h, r * .60), (.93 * h, r * .565)], 24));
    }

    private static void ThrusterBell(Kit kit, Vector3 at, Vector3 axis, Vector3 up, double size) =>
        At(kit[Finishes.Titanium], MeshKit.Aim(at, axis, up), k => k.Lathe([(0, size * .16), (size * .25, size * .15), (size * .85, size * .36), (size * .85, size * .30), (size * .25, size * .08)], 16));

    private static void Rcs(Kit kit, PartShape s)
    {
        double r = s.Bottom / 2, h = s.Height, d = s.Diameter;
        if (s.Depth > 0)
        {
            // Four bells in a cross on a small pedestal, leaning out so the jets clear the hull.
            double x = s.Depth, body = h * .26, bell = h * .30; kit[Finishes.DarkSteel].Box(-.03, x * .18, .20 * h, .80 * h, -h * .27, h * .27);
            At(kit[Finishes.White], Matrix4x4.CreateTranslation(V(0, h / 2, 0)), k => { k.Box(x * .10, x * .62, -body * .8, body * .8, -body * .8, body * .8); });
            At(kit[Finishes.Orange], MeshKit.Aim(V(x * .62, h / 2, 0), Vector3.UnitX, Vector3.UnitY), k => k.Lathe([(0, body * .78), (x * .20, body * .5), (x * .22, 0)], 18));
            foreach (var axis in new[] { Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ })
                ThrusterBell(kit, V(x * .42, h / 2, 0) + axis * (float)(body * .72), Vector3.Normalize(axis + Vector3.UnitX * .18f), Vector3.UnitX, bell);
            return;
        }
        int seg = Segments(d); double size = Math.Min(.11, Math.Min(.10 * d, h * .30));
        kit.Skinned("ring:service", h).Lathe([(.08 * h, r * .97), (.92 * h, r * .97)], seg); Flange(kit, 0, .08 * h, r); Flange(kit, .92 * h, .08 * h, r);
        kit[Finishes.DarkSteel].Lathe([(.002, 0), (.002, r * .92)], seg); kit[Finishes.DarkSteel].Lathe([(h - .002, r * .92), (h - .002, 0)], seg);
        for (int i = 0; i < 4; i++)
        {
            double a = Math.PI / 4 + i * Math.PI / 2; Vector3 out_ = Polar(1, 0, a), side = Polar(1, 0, a + Math.PI / 2);
            kit[Finishes.White].Patch(_ => r * .97, h / 2 - size * 1.3, h / 2 + size * 1.3, a - size * 1.2 / r, a + size * 1.2 / r, size * .35, 4);
            Vector3 hub = Polar(r * .97 + size * .5, h / 2, a);
            foreach (var axis in new[] { Vector3.UnitY, -Vector3.UnitY, side, -side }) ThrusterBell(kit, hub + axis * (float)(size * .2), Vector3.Normalize(axis + out_ * .18f), out_, size);
        }
    }

    private static void ReactionWheel(Kit kit, PartShape s)
    {
        double r = s.Bottom / 2, h = s.Height; int seg = Segments(s.Diameter); kit.Skinned("ring:service", h).Lathe([(.12 * h, r * .975), (.88 * h, r * .975)], seg);
        Flange(kit, 0, .12 * h, r); Flange(kit, .88 * h, .12 * h, r); kit[Finishes.DarkSteel].Lathe([(.002, 0), (.002, r * .92)], seg); kit[Finishes.DarkSteel].Lathe([(h - .002, r * .92), (h - .002, 0)], seg);
        for (int i = 0; i < 4; i++) { double a = i * Math.PI / 2 + Math.PI / 4, size = Math.Min(h * .30, r * .3); At(kit[Finishes.Steel], MeshKit.Aim(Polar(r * .95, h / 2, a), Polar(1, 0, a), Vector3.UnitY), k => k.Lathe([(0, size), (r * .05, size * .96), (r * .06, size * .7), (r * .045, size * .6), (r * .045, size * .25), (r * .075, size * .2), (r * .075, 0)], 28)); }
    }

    /// <summary>Instruments, told apart by their experiment so each reads at a glance.</summary>
    private static void Science(Kit kit, PartShape s)
    {
        double h = s.Height, x = Out(s, .24), w = h * .42;
        void Plate(double depth) => kit[Finishes.DarkSteel].Box(-.03, depth, .20 * h, .80 * h, -w * .55, w * .55);
        switch (s.Detail)
        {
            case "temperature":
                kit[Finishes.DarkSteel].Box(-.03, x * .35, .05 * h, .45 * h, -w * .4, w * .4); kit[Finishes.Steel].Rod(V(x * .55, .10 * h, 0), V(x * .55, .97 * h, 0), x * .13, 10);
                kit[Finishes.Red].Rod(V(x * .55, .12 * h, 0), V(x * .55, .30 * h, 0), x * .34, 14); break;
            case "pressure":
                Plate(x * .25);
                for (int i = 0; i < 3; i++) At(kit[i == 1 ? Finishes.Orange : Finishes.White], MeshKit.Aim(V(x * .2, h / 2, 0), Vector3.UnitX, Vector3.UnitY), k => k.Lathe([(x * .22 * i, h * .30), (x * (.22 * i + .11), h * .42), (x * .22 * (i + 1), h * .30)], 26));
                At(kit[Finishes.White], MeshKit.Aim(V(x * .86, h / 2, 0), Vector3.UnitX, Vector3.UnitY), k => k.Lathe([(0, h * .30), (x * .06, h * .14), (x * .14, h * .06), (x * .14, 0)], 26)); break;
            case "imaging":
                Plate(x * .12); kit[Finishes.White].Box(x * .05, x * .55, .16 * h, .84 * h, -w * .8, w * .8);
                At(kit[Finishes.Black], MeshKit.Aim(V(x * .5, h / 2, 0), Vector3.UnitX, Vector3.UnitY), k => k.Lathe([(0, h * .24), (x * .28, h * .24), (x * .48, h * .29), (x * .48, h * .25), (x * .25, h * .20)], 26));
                At(kit[Finishes.Glass], MeshKit.Aim(V(x * .74, h / 2, 0), Vector3.UnitX, Vector3.UnitY), k => k.Lathe([(0, h * .20), (x * .05, h * .12), (x * .07, 0)], 26)); break;
            case "magnetic-field":
                Plate(.05); double can = s.Folded > 0 ? s.Folded : x * .2; kit[Finishes.White].Box(.02, can * .6, .22 * h, .78 * h, -w * .5, w * .5);
                // Nested tubes push the sensor away from the craft's own field.
                int pieces = Math.Clamp((int)Math.Ceiling((x - can) / (can * .8)), 1, 12); double piece = (x - can) / pieces;
                for (int i = 0; i < pieces; i++) { int stage = i; kit.AddNode(p => (new Vec3d(can * .6 + piece * stage * Ease(p), h / 2, 0), QuatD.Identity, 1)); kit[stage % 2 == 0 ? Finishes.Steel : Finishes.Orange].Rod(V(-can * .1, 0, 0), V(piece, 0, 0), .017 - .008 * stage / pieces, 10); }
                kit.AddNode(p => (new Vec3d(can * .75 + (x - can) * Ease(p), h / 2, 0), QuatD.Identity, 1)); kit[Finishes.Foil].Sphere(V(0, 0, 0), can * .24, 16);
                kit.Node = 0; break;
            case "seismic":
                kit[Finishes.DarkSteel].Box(-.03, x * .4, .10 * h, .90 * h, -w * .5, w * .5); At(kit[Finishes.Yellow], Matrix4x4.CreateTranslation(V(x * .58, 0, 0)), k => k.Lathe([(.12 * h, 0), (.12 * h, x * .40), (.55 * h, x * .40), (.72 * h, x * .26), (.80 * h, 0)], 24));
                for (int i = 0; i < 3; i++) At(kit[Finishes.Steel], Matrix4x4.CreateTranslation(V(x * .58, 0, 0)), k => k.Rod(Polar(x * .2, .14 * h, i * 2.094 + .4), Polar(x * .38, 0, i * 2.094 + .4), .012, 8)); break;
            case "surface-sample":
                Plate(x * .15); kit[Finishes.White].Box(x * .10, x * .92, .08 * h, .92 * h, -w * .8, w * .8); kit[Finishes.Orange].Box(x * .90, x * .95, .60 * h, .80 * h, -w * .8, w * .8);
                kit[Finishes.DarkSteel].Box(x * .90, x * .97, .46 * h, .52 * h, -w * .3, w * .3); foreach (int k in new[] { -1, 1 }) kit[Finishes.Steel].Box(x * .92, x, .28 * h, .38 * h, k * w * .55 - .02, k * w * .55 + .02); break;
            default:
                Plate(x * .10); kit[Finishes.Foil].Box(x * .08, x * .82, .12 * h, .88 * h, -w * .75, w * .75); kit[Finishes.White].Box(x * .80, x * .86, .18 * h, .82 * h, -w * .65, w * .65);
                foreach (int k in new[] { -1, 1 })
                {
                    var aim = MeshKit.Aim(V(x * .84, h * (.5 + .16 * k), -w * .16 * k), Vector3.UnitX, Vector3.UnitY); double lens = h * .12;
                    At(kit[Finishes.DarkSteel], aim, m => m.Lathe([(0, lens), (x * .16, lens), (x * .16, lens * .8), (x * .05, lens * .75)], 22)); At(kit[Finishes.Glass], aim, m => m.Lathe([(x * .08, lens * .78), (x * .10, lens * .4), (x * .11, 0)], 22));
                }
                break;
        }
    }

    /// <summary>Whip aerial, or a high-gain dish that swings out on a boom.</summary>
    private static void Antenna(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, x = Out(s, .8);
        if (x < .2)
        {
            kit[Finishes.DarkSteel].Box(-.03, x * .9, 0, Math.Min(.12, h * .1), -x * .8, x * .8); kit[Finishes.Orange].Rod(V(x * .5, .04 * h, 0), V(x * .5, .12 * h, 0), x * .26, 12);
            kit[Finishes.Steel].Rod(V(x * .5, .12 * h, 0), V(x * .5, h * .99, 0), x * .13, 8, x * .05); kit[Finishes.White].Sphere(V(x * .5, h * .99, 0), x * .12, 10); return;
        }
        double dish = Math.Min(h * .46, x * .46), boom = x - dish * 1.02, tube = Math.Clamp(.05 * dish, .008, .05); var hinge = new Vec3d(Math.Min(.05, x * .08), h * .10, 0);
        kit[Finishes.DarkSteel].Box(-.04, hinge.X, 0, h * .22, -h * .08, h * .08);
        (Vec3d Tip, double Angle) Boom(double p) { double a = Math.PI / 2 * (1 - .72 * Ease(p)); return (hinge + new Vec3d(Math.Cos(a), Math.Sin(a), 0) * boom, a); }
        kit.AddNode(p => (hinge, QuatD.FromAxisAngle(Vec3d.UnitZ, Boom(p).Angle), 1)); kit[Finishes.Steel].Rod(V(0, 0, 0), V(boom, 0, 0), tube, 10); kit[Finishes.DarkSteel].Rod(V(0, 0, -h * .07), V(0, 0, h * .07), tube * 1.7, 12);
        // The bowl lies flat against the hull when folded and looks up and out when open.
        kit.AddNode(p => (Boom(p).Tip, QuatD.FromAxisAngle(Vec3d.UnitZ, -Math.PI / 2 + .95 * Ease(p)), 1));
        var bowl = new (double, double)[9]; var back = new (double, double)[9]; for (int i = 0; i < 9; i++) { double t = i / 8.0; bowl[8 - i] = (dish * .34 * t * t, dish * t); back[i] = (dish * .34 * t * t - dish * .03, dish * t); }
        kit[Finishes.White].Lathe(back, 36); kit[Finishes.White].Lathe(bowl, 36, creaseDegrees: 60); kit[Finishes.DarkSteel].Sphere(V(0, -dish * .02, 0), dish * .12, 14);
        for (int i = 0; i < 3; i++) kit[Finishes.Steel].Rod(Polar(dish * .8, dish * .22, i * 2.094), V(0, dish * .62, 0), dish * .018, 6); kit[Finishes.Orange].Cylinder(dish * .54, dish * .68, dish * .08, 12);
        kit.Node = 0;
    }

    private static void Light(Kit kit, PartShape s)
    {
        double x = Out(s, .12), y = s.Height / 2, size = Math.Min(s.Height * .42, x * .62);
        kit[Finishes.DarkSteel].Box(-.03, x * .28, y - size * .7, y + size * .7, -size * .7, size * .7);
        var aim = MeshKit.Aim(V(x * .2, y, 0), Vector3.UnitX, Vector3.UnitY); double l = x * .8;
        At(kit[Finishes.DarkSteel], aim, k => { k.Lathe([(0, size * .7), (l * .4, size), (l, size), (l, size * .88), (l * .8, size * .85)], 24); k.Bolts(8, l, size * .94, size * .05, axial: true); });
        At(kit[Finishes.Lamp, SectionGlow.Lamp], aim, k => k.Lathe([(l * .8, size * .86), (l * .9, size * .5), (l * .92, 0)], 24));
    }

    /// <summary>Payload adapter ring with a clamshell above its port; deployment throws the halves clear.</summary>
    private static void Fairing(Kit kit, PartShape s)
    {
        bool standing = s.Shell.Length > 0; double r = s.Bottom / 2, h = s.Height, floor = standing ? h : Math.Min(.05 * h, .10), top = floor + (standing ? s.Shell.Length : h - floor), wide = standing ? Math.Max(s.Shell.Radius, r) : r, length = top - floor;
        int seg = Segments(wide * 2) / 2; double shoulder = floor + (wide > r * 1.01 ? Math.Min(length * .16, (wide - r) * 1.7) : 0), straight = floor + length * .56;
        if (standing) { kit.Skinned("ring:service", h).Lathe([(.12 * h, r * .975), (.88 * h, r * .975)], seg * 2); Flange(kit, .88 * h, .12 * h, r); }
        Flange(kit, 0, standing ? .12 * h : floor, r); kit[Finishes.DarkSteel].Lathe([(.003, 0), (.003, r * .92)], seg * 2); kit[Finishes.Foil].Lathe([(floor - .004, r * .9), (floor - .003, 0)], seg * 2);
        var outer = new List<(double Y, double R)> { (floor, r * .985) }; if (shoulder > floor) outer.Add((shoulder, wide * .985));
        for (int i = 0; i < 15; i++) { double t = i / 14.0; outer.Add((straight + (top - straight) * t, wide * .985 * Math.Sqrt(Math.Max(0, 1 - t * t * (.35 + .65 * t))))); }
        var inner = outer.AsEnumerable().Reverse().Select(o => (o.Y - .004, o.R * .985)).ToArray();
        for (int side = 0; side < 2; side++)
        {
            double sign = side == 0 ? 1 : -1;
            // Each half tips about its foot, then falls away tumbling.
            kit.AddNode(p => { double q = p * p; return (new Vec3d(0, floor - q * length * 1.2, sign * (wide * 1.2 * p + q * length * 2.2)), QuatD.FromAxisAngle(Vec3d.UnitX, sign * (1.1 * p + 1.9 * q)), p >= .999 ? 0 : 1); });
            var shell = kit.Skinned(Livery("fairing", s with { Height = length }) + string.Create(CultureInfo.InvariantCulture, $":{wide * 2:0.###}"), length); At(shell, Matrix4x4.CreateTranslation(0, -(float)floor, 0), k => k.Lathe(outer.ToArray(), seg, side * Math.PI, Math.PI));
            At(kit[Finishes.Blanket], Matrix4x4.CreateTranslation(0, -(float)floor, 0), k => k.Lathe(inner, seg, side * Math.PI, Math.PI));
        }
        kit.Node = 0;
    }

    private static void SolidBooster(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, r = d / 2, exit = .34 * d, nozzle = Math.Min(.34 * d, h * .16), case0 = nozzle * 1.15; int seg = Segments(d), joints = Math.Max(1, (int)((h - case0) / (1.5 * d)));
        kit.Skinned(Livery("srb", s), h).Lathe([(case0, r * .985), (h - .04 * d, r * .985)], seg);
        for (int i = 0; i <= joints; i++)
        {
            double y = case0 + (h - .08 * d - case0) * i / joints; double w = Math.Min(.045 * d, .06);
            kit[Finishes.Steel].Lathe([(y, r * .985), (y, r), (y + w, r), (y + w, r * .985)], seg); kit[Finishes.DarkSteel].Bolts(Math.Clamp((int)(Math.PI * d / .12), 16, 80), y + w / 2, r, w * .16);
        }
        Flange(kit, h - .04 * d, .04 * d, r); kit[Finishes.Titanium].Lathe([(h - .01, r * .92), (h - .01, 0)], seg);
        // Aft skirt around a carbon nozzle.
        kit[Finishes.White].Lathe([(case0 * .55, r), (case0, r * .985)], seg); kit[Finishes.DarkSteel].Lathe([(case0 * .95, 0), (case0 * .95, r * .9), (case0 * .55, r * .94), (case0 * .55, r)], seg);
        kit[Finishes.Soot].Lathe([(0, exit), (nozzle * .5, exit * .82), (case0, exit * .5)], 40); kit[Finishes.Soot, SectionGlow.Nozzle].Lathe([(case0, exit * .4), (nozzle * .5, exit * .74), (0, exit * .93), (0, exit)], 40);
        double t = Math.Min(.07, .05 * d) / r; kit[Finishes.White].Patch(_ => r * .985, case0, h - .05 * d, -t, t, .035 * d, 2);
    }

    /// <summary>Bracing strut stub; long spans are drawn by scaling a unit rod between two sockets.</summary>
    private static void Strut(Kit kit, PartShape s)
    {
        double d = s.Diameter, y = s.Height / 2;
        kit[Finishes.DarkSteel].Box(-.01, .03 * d, y - .06 * d, y + .06 * d, -.05 * d, .05 * d); kit[Finishes.Steel].Sphere(V(.045 * d, y, 0), .032 * d, 14); kit[Finishes.White].Rod(V(.045 * d, y, 0), V(.30 * d, y, 0), .018 * d, 12);
    }

    /// <summary>Side-mounted leg folded against the hull.</summary>
    private static void LandingLeg(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, x = Out(s, .2), w = .11 * d; var foot = s.Foot.Reach > 0 ? s.Foot : (Reach: .88 * d, Drop: d);
        foreach (int side in new[] { -1, 1 }) kit[Finishes.DarkSteel].Box(-.04, x * .55, .78 * h, .98 * h, side * w - .02 * d, side * w + .02 * d);
        kit[Finishes.DarkSteel].Box(-.04, x * .18, .02 * h, .98 * h, -w * .8, w * .8);
        TelescopicLeg(kit, QuatD.Identity, new Vec3d(x * .42, .90 * h, 0), new Vec3d(foot.Reach, -foot.Drop, 0), Math.Min(.80 * h, .9 * d), new Vec3d(x * .25, .10 * h, .13 * d), Math.Min(.27 * d, .30 * h), d, sleeve =>
        { sleeve[Finishes.White].Box(x * .16, x * .56, -.62 * h, .04 * h, -w * .62, w * .62); sleeve[Finishes.Orange].Box(x * .16, x * .575, -.60 * h, -.54 * h, -w * .63, w * .63); });
    }

    /// <summary>Open lattice, or a propellant bay when the part carries monopropellant.</summary>
    private static void Structural(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, r = d / 2, x = Out(s); int seg = Segments(d);
        if (s.Depth > 0)
        {
            double pack = x * .46; kit[Finishes.DarkSteel].Box(-.03, x * .5, .12 * h, .88 * h, -pack * .5, pack * .5); var place = Matrix4x4.CreateTranslation(V(x * .53, 0, 0));
            At(kit[Finishes.White], place, k => k.Lathe([(0, 0), (.02 * h, pack * .55), (.10 * h, pack * .92), (.18 * h, pack), (.82 * h, pack), (.90 * h, pack * .92), (.98 * h, pack * .55), (h, 0)], 28));
            foreach (double y in new[] { .26, .70 }) At(kit[Finishes.Steel], place, k => k.Lathe([(y * h, pack), (y * h, pack * 1.05), (y * h + .04 * h, pack * 1.05), (y * h + .04 * h, pack)], 28));
            At(kit[Finishes.Yellow], place, k => k.Lathe([(.46 * h, pack * 1.002), (.46 * h, pack * 1.012), (.54 * h, pack * 1.012), (.54 * h, pack * 1.002)], 28)); return;
        }
        double ring = Math.Min(.07 * h, .10); Flange(kit, 0, ring, r); Flange(kit, h - ring, ring, r);
        kit[Finishes.DarkSteel].Lathe([(.003, 0), (.003, r * .92)], seg); kit[Finishes.DarkSteel].Lathe([(h - .003, r * .92), (h - .003, 0)], seg);
        int legs = s.Size <= PartSize.S ? 4 : 8, bays = Math.Max(1, (int)Math.Round((h - 2 * ring) / (Math.PI * d / legs * 1.1))); double tube = Math.Clamp(.022 * d, .010, .05), at = r * .93;
        if (s.Detail == "propellant")
        {
            // Spherical tanks nested in an open ring.
            int balls = Math.Clamp((int)(Math.PI * d / (h * 1.15)), 4, 10); double ball = Math.Min((h - 2 * ring) * .50, Math.PI * r * .62 / balls * 1.35);
            for (int i = 0; i < balls; i++) { double a = Math.PI * 2 * (i + .5) / balls; kit[i % 2 == 0 ? Finishes.Foil : Finishes.White].Sphere(Polar(r * .97 - ball, h / 2, a), ball, 24); kit[Finishes.Steel].Pipe([Polar(r * .97 - ball, h / 2 + ball * .9, a), Polar(r * .6, h - ring * 1.3, a), Polar(r * .3, h - ring * 1.3, a)], tube * .5, 8); }
            kit[Finishes.DarkSteel].Lathe([(ring, r * .45), (h - ring, r * .45)], seg); bays = 1; legs = balls;
        }
        for (int i = 0; i < legs; i++)
        {
            double a = Math.PI * 2 * i / legs, b = Math.PI * 2 * (i + 1) / legs; kit[Finishes.White].Rod(Polar(at, ring * .8, a), Polar(at, h - ring * .8, a), tube, 10);
            if (s.Detail == "propellant") continue;
            for (int k = 0; k < bays; k++)
            {
                double y0 = ring + (h - 2 * ring) * k / bays, y1 = ring + (h - 2 * ring) * (k + 1) / bays; bool lean = (i + k) % 2 == 0;
                kit[Finishes.Steel].Rod(Polar(at, lean ? y0 : y1, a), Polar(at, lean ? y1 : y0, b), tube * .6, 8); if (k > 0) kit[Finishes.White].Rod(Polar(at, y0, a), Polar(at, y0, b), tube * .7, 8);
            }
        }
    }

    /// <summary>Uncrewed core: a flat avionics ring with bays, star trackers and a data collar.</summary>
    private static void ProbeCore(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, r = d / 2, ring = .14 * h; int seg = Segments(d), bays = s.Size == PartSize.XS ? 6 : s.Size == PartSize.S ? 8 : 12;
        Flange(kit, 0, ring, r); Flange(kit, h - ring, ring, r); kit[Finishes.DarkSteel].Lathe([(.002, 0), (.002, r * .92)], seg); kit[Finishes.DarkSteel].Lathe([(h - .003, r * .92), (h - .003, 0)], seg);
        kit[Finishes.Foil].Lathe([(ring, r * .90), (h - ring, r * .90)], seg);
        for (int i = 0; i < bays; i++)
        {
            double a = Math.PI * 2 * (i + .5) / bays, w = Math.PI * .84 / bays; bool open = i % 4 == 1; kit[open ? Finishes.Black : Finishes.White].Patch(_ => r * .90, ring * 1.15, h - ring * 1.15, a - w, a + w, r * .065, 4);
            if (open) for (int k = 0; k < 5; k++) kit[Finishes.DarkSteel].Patch(_ => r * .965, h * (.26 + .105 * k), h * (.30 + .105 * k), a - w * .8, a + w * .8, .006, 3);
            else kit[i % 4 == 3 ? Finishes.Orange : Finishes.DarkSteel].Patch(_ => r * .965, h * .30, h * .36, a - w * .4, a + w * .4, .003, 2);
            if (i % 4 == 0) Porthole(kit, _ => r * .968, h * .58, a, Math.Min(.045, h * .12));
        }
    }
}
