using System;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Craft;

namespace Game.Client.Visuals;

// Builders for part kinds that are being added to the catalogue. They are looked up
// by kind name, so a new PartKind with one of these names needs no further wiring.
internal static partial class PartModels
{
    private static double Ease(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
    private static void At(MeshKit kit, Matrix4x4 frame, Action<MeshKit> draw) { var saved = kit.Frame; kit.Frame = frame * saved; draw(kit); kit.Frame = saved; }

    /// <summary>Stowed canister on the stack; deploys drogue first, then a gored canopy above the craft.</summary>
    private static void Parachute(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, r = d / 2; int seg = Segments(d);
        kit.Skinned("chute:can", h).Lathe([(.06 * h, r * .97), (.10 * h, r * .97), (.70 * h, r * .80)], seg);
        Flange(kit, 0, .07 * h, r); kit[Finishes.DarkSteel].Lathe([(.003, 0), (.003, r * .92)], seg);
        kit[Finishes.DarkSteel].Lathe([(.70 * h, r * .80), (.70 * h, 0)], seg);
        // The cover is blown off when the chute fires.
        kit.AddNode(p => (Vec3d.Zero, QuatD.Identity, p > .02 ? 0 : 1));
        kit[Finishes.Orange].Lathe([(.70 * h, r * .80), (.78 * h, r * .76), (.90 * h, r * .52), (.97 * h, r * .22), (h, 0)], seg);
        kit[Finishes.White].Bolts(10, .74 * h, r * .775, Math.Min(.014, .02 * d));

        double canopy = Math.Max(4.2, 6.5 * d), riser = canopy * 1.55; const int gores = 24;
        kit.AddNode(p => { double open = Ease((p - .35) / .65), streamer = Ease(p / .3); return (new Vec3d(0, .72 * h, 0), QuatD.Identity, p <= .02 ? 0 : .10 + .12 * streamer + .78 * open); });
        double Radius(double t) => canopy * Math.Sin(Math.Min(1, t) * Math.PI * .56);
        double Rise(double t) => riser + canopy * .78 * Math.Cos(t * Math.PI * .5);
        const int rows = 10;
        for (int g = 0; g < gores; g++)
        {
            double a0 = Math.PI * 2 * g / gores, a1 = Math.PI * 2 * (g + 1) / gores, mid = (a0 + a1) / 2;
            var cloth = kit[(g % 4) < 2 ? Finishes.Orange : Finishes.White];
            for (int i = 1; i < rows; i++)
            {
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
        kit.Skinned($"nose:{s.Size}", h).Lathe(outline, seg);
        Flange(kit, 0, ring, r); kit[Finishes.DarkSteel].Lathe([(.003, 0), (.003, r * .92)], seg);
        kit[Finishes.Steel].Rod(V(0, h * .985, 0), V(0, h, 0), .006 * s.Diameter + .003, 8, .003);
        for (int i = 0; i < 2; i++) { double w = .02 / r; kit[Finishes.White].Patch(Radius, ring, h * .8, i * Math.PI - w, i * Math.PI + w, .010, 1, 12); }
    }

    /// <summary>One swept fin on a radial socket.</summary>
    private static void Fins(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, root = h * .92, span = Math.Max(.45 * d, h * .55), tip = root * .45, sweep = root * .38, t = Math.Max(.012, .022 * d);
        Vector3 P(double x, double y, double z) => V(x, y, z);
        kit[Finishes.DarkSteel].Box(-.01 * d, .025 * d, .02 * h, .98 * h, -t * 1.9, t * 1.9);
        // Diamond section: chamfered leading and trailing edges around a flat panel.
        void Panel(MeshKit k, double x0, double x1, double inset)
        {
            double f0 = (x0 - .02 * d) / span, f1 = (x1 - .02 * d) / span;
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
        Panel(kit[Finishes.White], .02 * d, .02 * d + span * .70, .10); Panel(kit[Finishes.Orange], .02 * d + span * .70, .02 * d + span * .82, .10); Panel(kit[Finishes.Black], .02 * d + span * .82, .02 * d + span, .10);
        kit[Finishes.DarkSteel].Rod(V(.03 * d, .12 * h, 0), V(.03 * d + span * .25, .12 * h, 0), t * 1.25, 10);
    }

    /// <summary>Accordion array on a radial socket: folded flat against the hull, then unfolded outwards.</summary>
    private static void SolarPanel(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height; const int panels = 5; double w = Math.Max(.5 * d, .35), l = Math.Max(.42 * d, .32), arm = .07 * d + .05, t = .012;
        kit[Finishes.DarkSteel].Box(-.01, .05 * d, h / 2 - .10 * d, h / 2 + .10 * d, -.10 * d, .10 * d); kit[Finishes.Steel].Rod(V(.03 * d, h / 2 - .14 * d, 0), V(.03 * d, h / 2 + .14 * d, 0), .025 * d, 14);
        for (int i = 0; i < panels; i++)
        {
            int index = i;
            kit.AddNode(p =>
            {
                // Hinges alternate, so the angle between neighbours closes to zero when folded.
                double fold = (1 - Ease(p)) * 1.52; var at = new Vec3d(arm, h / 2, 0); double angle = 0;
                for (int k = 0; k <= index; k++) { angle = (k % 2 == 0 ? 1 : -1) * fold; if (k < index) at += new Vec3d(Math.Cos(angle), 0, -Math.Sin(angle)) * l; }
                return (at + new Vec3d(.014 * index * (1 - Ease(p)), 0, 0), QuatD.FromAxisAngle(Vec3d.UnitY, angle), 1);
            });
            kit[Finishes.White].Box(.006, l - .006, -w / 2, w / 2, -t / 2, t / 2 - .003);
            const int columns = 4; int rows = Math.Max(3, (int)(w / .12));
            for (int c = 0; c < columns; c++) for (int r = 0; r < rows; r++)
            {
                double x0 = .02 + (l - .04) * c / columns, x1 = .02 + (l - .04) * (c + 1) / columns, y0 = -w / 2 + .015 + (w - .03) * r / rows, y1 = -w / 2 + .015 + (w - .03) * (r + 1) / rows;
                kit[Finishes.Cells].Box(x0 + .004, x1 - .004, y0 + .004, y1 - .004, 0, t / 2);
            }
            kit[Finishes.Steel].Rod(V(0, -w * .52, 0), V(0, w * .52, 0), .009, 8);
        }
        kit.Node = 0;
    }

    private static void Battery(Kit kit, PartShape s)
    {
        double r = s.Bottom / 2, h = s.Height; int seg = Segments(s.Diameter), n = Math.Clamp((int)(Math.PI * s.Diameter / .34), 6, 30);
        Flange(kit, 0, .14 * h, r); Flange(kit, .86 * h, .14 * h, r); kit[Finishes.DarkSteel].Lathe([(.002, 0), (.002, r * .92)], seg); kit[Finishes.DarkSteel].Lathe([(h - .002, r * .92), (h - .002, 0)], seg);
        kit[Finishes.DarkSteel].Lathe([(.14 * h, r * .88), (.86 * h, r * .88)], seg);
        for (int i = 0; i < n; i++)
        {
            double a = Math.PI * 2 * i / n, w = Math.PI * .82 / n;
            kit[i % 6 == 0 ? Finishes.Orange : Finishes.Black].Patch(_ => r * .88, .18 * h, .82 * h, a - w, a + w, r * .085, 4); kit[Finishes.Copper].Patch(_ => r * .965, .64 * h, .74 * h, a - w * .5, a + w * .5, .010, 2);
        }
    }

    private static void Rcs(Kit kit, PartShape s)
    {
        double r = s.Bottom / 2, h = s.Height, d = s.Diameter; int seg = Segments(d); double size = Math.Min(.11, Math.Min(.10 * d, h * .30));
        kit.Skinned("ring:service", h).Lathe([(.08 * h, r * .97), (.92 * h, r * .97)], seg); Flange(kit, 0, .08 * h, r); Flange(kit, .92 * h, .08 * h, r);
        kit[Finishes.DarkSteel].Lathe([(.002, 0), (.002, r * .92)], seg); kit[Finishes.DarkSteel].Lathe([(h - .002, r * .92), (h - .002, 0)], seg);
        for (int i = 0; i < 4; i++)
        {
            double a = Math.PI / 4 + i * Math.PI / 2; Vector3 out_ = Polar(1, 0, a), side = Polar(1, 0, a + Math.PI / 2);
            kit[Finishes.White].Patch(_ => r * .97, h / 2 - size * 1.3, h / 2 + size * 1.3, a - size * 1.2 / r, a + size * 1.2 / r, size * .35, 4);
            Vector3 hub = Polar(r * .97 + size * .5, h / 2, a);
            foreach (var axis in new[] { Vector3.UnitY, -Vector3.UnitY, side, -side })
                At(kit[Finishes.Titanium], MeshKit.Aim(hub + axis * (float)(size * .2), Vector3.Normalize(axis + out_ * .18f), out_), k => k.Lathe([(0, size * .16), (size * .25, size * .15), (size * .85, size * .36), (size * .85, size * .30), (size * .25, size * .08)], 16));
        }
    }

    private static void ReactionWheel(Kit kit, PartShape s)
    {
        double r = s.Bottom / 2, h = s.Height; int seg = Segments(s.Diameter); kit.Skinned("ring:service", h).Lathe([(.12 * h, r * .975), (.88 * h, r * .975)], seg);
        Flange(kit, 0, .12 * h, r); Flange(kit, .88 * h, .12 * h, r); kit[Finishes.DarkSteel].Lathe([(.002, 0), (.002, r * .92)], seg); kit[Finishes.DarkSteel].Lathe([(h - .002, r * .92), (h - .002, 0)], seg);
        for (int i = 0; i < 4; i++) { double a = i * Math.PI / 2 + Math.PI / 4, size = Math.Min(h * .30, r * .3); At(kit[Finishes.Steel], MeshKit.Aim(Polar(r * .95, h / 2, a), Polar(1, 0, a), Vector3.UnitY), k => k.Lathe([(0, size), (r * .05, size * .96), (r * .06, size * .7), (r * .045, size * .6), (r * .045, size * .25), (r * .075, size * .2), (r * .075, 0)], 28)); }
    }

    private static void Science(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, w = .20 * d;
        kit[Finishes.DarkSteel].Box(-.01, .02 * d, .08 * h, .92 * h, -w * .8, w * .8); kit[Finishes.Foil].Box(.02 * d, .24 * d, .14 * h, .86 * h, -w * .7, w * .7); kit[Finishes.White].Box(.235 * d, .25 * d, .18 * h, .82 * h, -w * .6, w * .6);
        foreach (int k in new[] { -1, 1 }) At(kit[Finishes.DarkSteel], MeshKit.Aim(V(.25 * d, h * (.5 + .16 * k), -w * .15 * k), Vector3.UnitX, Vector3.UnitY), m => m.Lathe([(0, .06 * d), (.07 * d, .06 * d), (.07 * d, .048 * d), (.02 * d, .045 * d)], 22));
        foreach (int k in new[] { -1, 1 }) At(kit[Finishes.Glass], MeshKit.Aim(V(.27 * d, h * (.5 + .16 * k), -w * .15 * k), Vector3.UnitX, Vector3.UnitY), m => m.Lathe([(0, .046 * d), (.008 * d, .025 * d), (.01 * d, 0)], 22));
        kit[Finishes.Steel].Rod(V(.12 * d, .86 * h, w * .4), V(.12 * d, h, w * .4), .008 * d, 8);
    }

    /// <summary>High-gain dish on a boom; deployment swings it clear of the hull.</summary>
    private static void Antenna(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, dish = Math.Max(.24 * d, .16);
        kit[Finishes.DarkSteel].Box(-.01, .035 * d, h / 2 - .07 * d, h / 2 + .07 * d, -.07 * d, .07 * d);
        (Vec3d, QuatD, double) Boom(double p) => (new Vec3d(.05 * d, h / 2, 0), QuatD.FromAxisAngle(Vec3d.UnitZ, (1 - Ease(p)) * 1.45), 1);
        kit.AddNode(Boom); double reach = dish * 1.55;
        kit[Finishes.Steel].Rod(V(0, 0, 0), V(reach, 0, 0), .014 * d, 10); kit[Finishes.DarkSteel].Rod(V(0, 0, -.05 * d), V(0, 0, .05 * d), .022 * d, 12);
        var bowl = new (double, double)[9]; var back = new (double, double)[9]; for (int i = 0; i < 9; i++) { double t = i / 8.0; bowl[8 - i] = (dish * .34 * t * t, dish * t); back[i] = (dish * .34 * t * t - .008 * d, dish * t); }
        var aim = MeshKit.Aim(V(reach, .01 * d, 0), Vector3.Normalize(V(.55, .83, 0)), Vector3.UnitZ);
        At(kit[Finishes.White], aim, k => { k.Lathe(back, 36); k.Lathe(bowl, 36, creaseDegrees: 60); }); At(kit[Finishes.Steel], aim, k => { for (int i = 0; i < 3; i++) k.Rod(Polar(dish * .8, dish * .22, i * 2.094), V(0, dish * .62, 0), .005 * d, 6); k.Cylinder(dish * .56, dish * .66, .02 * d, 12); });
        kit.Node = 0;
    }

    private static void Light(Kit kit, PartShape s)
    {
        double d = s.Diameter, y = s.Height / 2, size = Math.Clamp(.075 * d, .05, .14);
        kit[Finishes.DarkSteel].Box(-.01, size * .5, y - size * 1.1, y + size * 1.1, -size * 1.1, size * 1.1);
        var aim = MeshKit.Aim(V(size * .5, y, 0), Vector3.UnitX, Vector3.UnitY);
        At(kit[Finishes.DarkSteel], aim, k => { k.Lathe([(0, size * .7), (size * .4, size), (size * 1.1, size), (size * 1.1, size * .88), (size * .85, size * .85)], 24); k.Bolts(8, size * 1.1, size * .94, size * .05, axial: true); });
        At(kit[Finishes.Lamp, SectionGlow.Lamp], aim, k => k.Lathe([(size * .85, size * .86), (size * .95, size * .5), (size * .97, 0)], 24));
    }

    /// <summary>Clamshell payload fairing; deployment peels the halves away.</summary>
    private static void Fairing(Kit kit, PartShape s)
    {
        double r = s.Bottom / 2, h = s.Height, ring = Math.Min(.05 * h, .10), straight = h * .55; int seg = Segments(s.Diameter) / 2;
        Flange(kit, 0, ring, r); kit[Finishes.DarkSteel].Lathe([(.003, 0), (.003, r * .92)], seg * 2); kit[Finishes.Foil].Lathe([(ring, r * .9), (ring * 1.3, r * .5), (ring * 1.3, 0)], seg * 2);
        var outer = new (double, double)[16]; outer[0] = (ring, r * .985); for (int i = 1; i < 16; i++) { double t = (i - 1) / 14.0; outer[i] = (straight + (h - straight) * t, r * .985 * Math.Sqrt(Math.Max(0, 1 - t * t * (.35 + .65 * t)))); }
        var inner = outer.Reverse().Select(o => (o.Item1 - .004, o.Item2 * .985)).ToArray();
        for (int side = 0; side < 2; side++)
        {
            int k = side;
            kit.AddNode(p => { double q = Ease(p), sign = k == 0 ? 1 : -1; return (new Vec3d(0, 0, sign * q * r * 1.6), QuatD.FromAxisAngle(Vec3d.UnitX, sign * q * .75), p >= .999 ? 0 : 1); });
            kit.Skinned($"fairing:{s.Size}", h).Lathe(outer, seg, side * Math.PI, Math.PI); kit[Finishes.Blanket].Lathe(inner, seg, side * Math.PI, Math.PI);
        }
        kit.Node = 0;
    }

    private static void SolidBooster(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, r = d / 2, exit = .34 * d, nozzle = Math.Min(.34 * d, h * .16), case0 = nozzle * 1.15; int seg = Segments(d), joints = Math.Max(1, (int)((h - case0) / (1.5 * d)));
        kit.Skinned($"srb:{s.Size}", h).Lathe([(case0, r * .985), (h - .04 * d, r * .985)], seg);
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
}
