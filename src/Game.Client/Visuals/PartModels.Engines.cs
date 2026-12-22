using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Craft;

namespace Game.Client.Visuals;

/// <summary>One nozzle of an engine part; the exit plane is y = 0.</summary>
internal readonly record struct EngineBell(double X, double Z, double ExitRadius, double Length);

/// <summary>Nozzle arrangement shared by the model and the exhaust, so each bell gets its own plume.</summary>
internal static class EngineLayout
{
    // Built whole and never written again: the hangar paints parts on several threads at once.
    private static readonly FrozenDictionary<(EngineRole, PartSize), EngineBell[]> Layouts =
        Enum.GetValues<EngineRole>().SelectMany(role => Enum.GetValues<PartSize>().Select(size => (role, size))).ToFrozenDictionary(k => k, k => Arrange(k.role, k.size));

    internal static IReadOnlyList<EngineBell> Of(PartDefinition part) => Of(part.Role, part.Bottom);
    internal static IReadOnlyList<EngineBell> Of(EngineRole role, PartSize size) => Layouts[(role, size)];

    private static EngineBell[] Arrange(EngineRole role, PartSize size)
    {
        double d = PartRules.Diameter(size);
        EngineBell[] Cluster(int ring, double at, double exit, double length, bool centre, double phase) =>
            [.. centre ? [new EngineBell(0, 0, exit * d, length * d)] : Array.Empty<EngineBell>(),
             .. Enumerable.Range(0, ring).Select(i => new EngineBell(at * d * Math.Cos(phase + Math.PI * 2 * i / ring), at * d * Math.Sin(phase + Math.PI * 2 * i / ring), exit * d, length * d))];
        // Bigger launch vehicles use more engines, not one absurd one.
        return role switch
        {
            EngineRole.Vacuum => [new(0, 0, .46 * d, .74 * d)],
            EngineRole.HeavyLift => size switch
            {
                PartSize.XS or PartSize.S => Cluster(4, .262, .172, .47, false, Math.PI / 4),
                PartSize.M => Cluster(4, .325, .148, .42, true, Math.PI / 4),
                PartSize.L => Cluster(6, .325, .135, .38, true, 0),
                _ => Cluster(8, .365, .116, .34, true, Math.PI / 8),
            },
            _ => size switch { PartSize.L => Cluster(2, .235, .21, .52, false, 0), PartSize.XL => Cluster(3, .262, .2, .5, false, Math.PI / 2), _ => [new(0, 0, .335 * d, .56 * d)] },
        };
    }
}

internal static partial class PartModels
{
    /// <summary>Bell contour: steep just below the throat, nearly straight at the lip.</summary>
    private static double Contour(double t, double exit, double throat) => throat + (exit - throat) * Math.Pow(1 - t, .62) * (1 - .06 * (1 - t));

    /// <summary>One thrust chamber: open nozzle, throat, chamber, injector and its plumbing.</summary>
    private static void Chamber(Kit kit, in EngineBell bell, string skin, int bands, bool detailed)
    {
        double e = bell.ExitRadius, l = bell.Length, throat = e * (skin == "bell:vacuum" ? .17 : .27), wall = Math.Max(.006, e * .025); int seg = e > .5 ? 56 : 40;
        var place = Matrix4x4.CreateTranslation(V(bell.X, 0, bell.Z)); var bellAt = bell;
        void In(MeshKit k, Action<MeshKit> draw) { var saved = k.Frame; k.Frame = place * saved; draw(k); k.Frame = saved; }
        var outside = new (double, double)[19]; var inside = new (double, double)[20];
        for (int i = 0; i < 19; i++) { double t = i / 18.0; outside[i] = (t * l, Contour(t, e, throat)); inside[18 - i] = (t * l, Math.Max(throat * .8, Contour(t, e, throat) - wall)); }
        inside[19] = (0, e);
        In(kit.Skinned(skin, l, Finishes.Bell), k => k.Lathe(outside, seg));
        In(kit[Finishes.Soot, SectionGlow.Nozzle], k => { k.Lathe(inside, seg); k.Lathe([(l * .985, 0), (l * .985, throat)], 24); });
        for (int i = 0; i < bands; i++)
        {
            double t = (i + .35) / (bands + .6), radius = Contour(t, e, throat), w = Math.Max(.006, l * .014);
            In(kit[skin == "bell:vacuum" ? Finishes.Titanium : Finishes.Steel], k => k.Lathe([(t * l - w, radius), (t * l - w * .7, radius + w * 1.3), (t * l + w * .7, radius + w * 1.3), (t * l + w, radius)], seg));
        }
        In(kit[Finishes.Steel], k => k.Ring(.004 + wall * .6, e - wall * .2, wall * .8, seg));

        // Converging section, combustion chamber and injector dome.
        double c = throat * 1.75, top = l + e * .62;
        In(kit[Finishes.Titanium], k => k.Lathe([(l * .97, throat * 1.02), (l + throat * .25, throat * 1.04), (l + throat * 1.25, c * .97), (l + throat * 1.5, c), (top - .1 * e, c)], 32));
        In(kit[Finishes.Steel], k => { k.Lathe([(top - .1 * e, c), (top - .1 * e, c * 1.22), (top - .03 * e, c * 1.22), (top - .03 * e, c * 1.05), (top + .06 * e, c * .8), (top + .11 * e, c * .3), (top + .12 * e, 0)], 32); k.Bolts(16, top - .03 * e, c * 1.13, Math.Max(.005, e * .022), axial: true); });
        In(kit[Finishes.Copper], k => k.Ring(l * .93, Contour(.93, e, throat) + e * .055, e * .055, 32));
        if (!detailed) return;
        for (int i = 0; i < 2; i++)
        {
            // Coolant feeds from the manifold up to the injector.
            double a = i * Math.PI + .5; double r0 = Contour(.93, e, throat) + e * .06;
            In(kit[Finishes.Copper], k => k.Pipe([Polar(r0, l * .93, a), Polar(r0 + e * .16, l * .98, a), Polar(c + e * .16, top - e * .2, a), Polar(c * .8, top + e * .02, a)], e * .035, 8));
        }
    }

    /// <summary>Two-stage pump with volutes, inlet and discharge lines.</summary>
    private static void Turbopump(Kit kit, Vector3 at, double size, double angle, Vector3 discharge, double inletTop)
    {
        var frame = Matrix4x4.CreateRotationY((float)-angle) * Matrix4x4.CreateTranslation(at);
        void In(MeshKit k, Action<MeshKit> draw) { var saved = k.Frame; k.Frame = frame * saved; draw(k); k.Frame = saved; }
        In(kit[Finishes.Steel], k =>
        {
            k.Lathe([(-size, 0), (-size, size * .30), (-size * .72, size * .42), (-size * .35, size * .42), (-size * .3, size * .3), (size * .1, size * .3), (size * .15, size * .46), (size * .6, size * .46), (size * .68, size * .34), (size, size * .3), (size, 0)], 24);
            k.Ring(-size * .52, size * .42, size * .15, 28); k.Ring(size * .38, size * .46, size * .13, 28);
        });
        In(kit[Finishes.DarkSteel], k => { k.Bolts(10, size * .64, size * .38, size * .045, axial: true); k.Lathe([(-size * 1.35, 0), (-size * 1.35, size * .2), (-size, size * .26)], 16); });
        kit[Finishes.Steel].Pipe([at + V(0, size, 0), V(at.X, inletTop - size * .4, at.Z), V(at.X * .8, inletTop, at.Z * .8)], size * .26, 12);
        kit[Finishes.Steel].Pipe([at + Polar(size * .45, -size * .52, angle), at + Polar(size * 1.0, -size * .7, angle), Vector3.Lerp(at, discharge, .7f) + V(0, size * .1, 0), discharge], size * .17, 10);
    }

    private static void Engine(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, r = d / 2; int seg = Segments(d); var bells = EngineLayout.Of(s.Role, s.Size);
        double ring = Math.Min(.07 * h, .12);
        Flange(kit, h - ring, ring, r);
        kit[Finishes.Titanium].Lathe([(h - .008, r * .92), (h - .008, 0)], seg);
        if (s.Role == EngineRole.HeavyLift) HeavyEngine(kit, s, bells, ring, seg);
        else if (s.Role == EngineRole.Vacuum) VacuumEngine(kit, s, bells[0], ring, seg);
        else PioneerEngine(kit, s, bells, ring, seg);
    }

    // Open-cycle workhorse: everything interesting hangs in the open under a short skirt.
    private static void PioneerEngine(Kit kit, PartShape s, IReadOnlyList<EngineBell> bells, double ring, int seg)
    {
        double d = s.Diameter, h = s.Height, r = d / 2, plate = .80 * h;
        kit.Skinned(Livery("skirt", s), h).Lathe([(plate, r * .955), (h - ring, r * .985)], seg);
        kit[Finishes.DarkSteel].Lathe([(plate, 0), (plate, r * .90), (plate - .012, r * .93), (plate, r * .955)], seg);
        int ribs = Math.Clamp((int)(Math.PI * d / .3), 8, 36);
        for (int i = 0; i < ribs; i++) { double a = Math.PI * 2 * i / ribs, w = .012 / r; kit[Finishes.White].Patch(y => r * (.955 + .03 * (y - plate) / (h - ring - plate)), plate, h - ring, a - w, a + w, .012, 1); }
        bool single = bells.Count == 1;
        for (int b = 0; b < bells.Count; b++)
        {
            var bell = bells[b]; double e = bell.ExitRadius, top = bell.Length + e * .62;
            Chamber(kit, bell, "bell:regen", s.Size >= PartSize.M ? 5 : 3, true);
            var centre = V(bell.X, 0, bell.Z);
            // Gimbal block and thrust cone.
            kit[Finishes.DarkSteel].Rod(centre + V(0, top + e * .1, 0), centre + V(0, plate, 0), e * .13, 14, e * .24);
            double away = single ? 0 : Math.Atan2(bell.Z, bell.X);
            for (int i = 0; i < 2; i++)
            {
                // Gimbal actuators, piston in sleeve.
                double a = away + Math.PI * .78 + i * Math.PI / 2;
                Vector3 low = centre + Polar(Contour(.72, e, e * .27) * 1.05, bell.Length * .74, a), high = centre + Polar(Math.Min(e * 1.02, r * .8), plate, a);
                kit[Finishes.Steel].Rod(low, high, e * .028, 8); kit[Finishes.White].Rod(Vector3.Lerp(low, high, .42f), high, e * .052, 10);
                kit[Finishes.DarkSteel].Sphere(low, e * .045, 10);
            }
            double side = away + (single ? -.35 : Math.PI / 2 + .1), size = e * (single ? .40 : .36), reach = Math.Min(single ? e * .98 : e * .86, r * .86 - size * .4);
            Vector3 pump = centre + Polar(reach, Math.Min(plate - size * 1.15, bell.Length * 1.04), side);
            Turbopump(kit, pump, size, side + Math.PI, centre + V(0, top, 0), plate);
            // Gas generator exhaust, flared and dumped beside the bell.
            double duct = side + (single ? .62 : .3);
            Vector3 exit = centre + Polar(e * 1.10, .10 * h, duct);
            kit[Finishes.Titanium].Pipe([pump + V(0, -size * 1.3, 0), pump + V(0, -size * 1.75, 0), centre + Polar(e * 1.02, bell.Length * .52, duct), exit + V(0, .14 * h, 0), exit + V(0, .02 * h, 0)], e * .075, 12);
            kit[Finishes.Soot].Rod(exit + V(0, .02 * h, 0), exit + V(0, -.02 * h, 0), e * .08, 14, e * .115);
            if (!single) continue;
            // Helium spheres and a wiring loom fill the quiet side.
            for (int i = 0; i < 3; i++)
            {
                double a = side + Math.PI * .62 + i * .52; Vector3 at = Polar(r * .68, plate - e * .24, a);
                kit[i == 1 ? Finishes.Foil : Finishes.Titanium].Sphere(at, e * .2, 18); kit[Finishes.DarkSteel].Rod(at + V(0, e * .18, 0), V(at.X, plate, at.Z), e * .05, 8);
            }
            kit[Finishes.Rubber].Pipe([Polar(r * .8, plate, 2.2), Polar(r * .72, plate - e * .5, 2.0), Polar(e * .62, bell.Length * .98, 1.7), Polar(e * .5, bell.Length * .82, 1.2)], e * .022, 6);
        }
    }

    // Upper-stage engine: a big extension hung from a light truss, all foil and thin tube.
    private static void VacuumEngine(Kit kit, PartShape s, EngineBell bell, double ring, int seg)
    {
        double d = s.Diameter, h = s.Height, r = d / 2, e = bell.ExitRadius, l = bell.Length, throat = e * .17, top = l + e * .62;
        Chamber(kit, bell, "bell:vacuum", s.Size switch { PartSize.XS => 2, PartSize.S => 3, PartSize.M => 5, _ => 7 }, true);
        kit[Finishes.Foil].Lathe([(h - ring - .05 * h, 0), (h - ring - .05 * h, r * .62), (h - ring - .02 * h, r * .80), (h - ring, r * .82)], seg);
        double hub = Math.Min(top + e * .08, h - ring - .07 * h);
        kit[Finishes.Steel].Lathe([(hub - .02 * h, 0), (hub - .02 * h, .15 * d), (hub + .01 * h, .15 * d), (hub + .01 * h, 0)], 28);
        int struts = s.Size >= PartSize.L ? 8 : 6;
        for (int i = 0; i < struts; i++)
            foreach (int k in new[] { -1, 1 })
            { double a = Math.PI * 2 * i / struts; kit[Finishes.White].Rod(Polar(.135 * d, hub - .005 * h, a + k * .12), Polar(r * .90, h - ring, a + k * Math.PI / struts * .92), .011 * d, 10); }
        kit[Finishes.DarkSteel].Rod(V(0, top, 0), V(0, hub, 0), .035 * d, 14);
        // Expander-cycle pumps tucked against the chamber, wrapped where they stay cold.
        for (int i = 0; i < 2; i++)
        {
            double a = .6 + i * Math.PI; Vector3 at = Polar(.175 * d, l + .10 * d, a);
            Turbopump(kit, at, .062 * d, a, V(0, top - .02 * d, 0) + Polar(.05 * d, 0, a), h - ring - .05 * h);
            kit[Finishes.Foil].Sphere(Polar(.27 * d, l + .20 * d, a + 1.1), .055 * d, 18);
            kit[Finishes.Steel].Pipe([Polar(.27 * d, l + .20 * d, a + 1.1), Polar(.22 * d, l + .10 * d, a + 1.0), Polar(throat * 1.5, l + throat, a + .8)], .009 * d, 8);
        }
        // Coolant manifold where the regenerative section meets the radiative extension.
        double joint = l * .58, jr = Contour(.58, e, throat);
        kit[Finishes.Copper].Ring(joint, jr + .012 * d, .016 * d, seg);
        for (int i = 0; i < 4; i++) { double a = i * Math.PI / 2 + .9; kit[Finishes.Copper].Pipe([Polar(jr + .014 * d, joint, a), Polar(jr + .02 * d, joint + .09 * d, a), Polar(throat * 2.4, l + .02 * d, a), Polar(throat * 1.9, l + .09 * d, a)], .007 * d, 8); }
        for (int i = 0; i < 2; i++)
        {
            double a = 2.2 + i * Math.PI / 2; Vector3 low = Polar(Contour(.8, e, throat) + .01 * d, l * .8, a), high = Polar(r * .72, h - ring - .02 * h, a);
            kit[Finishes.Steel].Rod(low, high, .008 * d, 8); kit[Finishes.DarkSteel].Rod(Vector3.Lerp(low, high, .4f), high, .015 * d, 10);
        }
    }

    // First-stage cluster in an armoured boat tail.
    private static void HeavyEngine(Kit kit, PartShape s, IReadOnlyList<EngineBell> bells, double ring, int seg)
    {
        double d = s.Diameter, h = s.Height, r = d / 2, l = bells[0].Length, e = bells[0].ExitRadius, floor = l * .72 + .02 * h;
        // Skirt with a flared lower edge, and the heat shield the bells poke through.
        kit.Skinned(Livery("skirt", s), h).Lathe([(floor, r * .985), (floor + .02 * h, r), (floor + .10 * h, r * .985), (h - ring, r * .985)], seg);
        kit[Finishes.DarkSteel].Lathe([(floor + .03 * h, 0), (floor + .03 * h, r * .90), (floor, r * .93), (floor, r * .985)], seg);
        int panels = bells.Count > 1 ? Math.Max(4, bells.Count - 1) : 4;
        for (int i = 0; i < panels; i++)
        {
            // Bay doors line up with the engines behind them.
            double a = Math.PI * 2 * (i + .5) / panels + (bells.Count == 9 ? Math.PI / 8 : bells.Count == 7 ? 0 : Math.PI / 4), w = Math.Min(.9, d * .30) / 2 / r;
            kit[Finishes.White].Patch(_ => r * .985, floor + .13 * h, h - ring - .05 * h, a - w, a + w, .014, 6);
            foreach (int k in new[] { -1, 1 })
                foreach (double y in new[] { .16, .5, .84 })
                { double at = floor + .13 * h + (h - ring - .18 * h - floor) * y; kit[Finishes.DarkSteel].Patch(_ => r * .985, at - .02, at + .02, a + k * w * .96 - .02 / r, a + k * w * .96 + .02 / r, .024, 1); }
        }
        // Hold-down brackets at the four corners; the launch clamps grab these.
        for (int i = 0; i < 4; i++)
        {
            double a = i * Math.PI / 2, w = Math.Min(.10, .05 * d) / r;
            kit[Finishes.DarkSteel].Patch(_ => r * .985, floor + .005 * h, floor + .09 * h, a - w, a + w, .015 * d, 2);
        }
        foreach (var bell in bells)
        {
            Chamber(kit, bell, "bell:regen", s.Size >= PartSize.L ? 3 : 2, false);
            var centre = V(bell.X, 0, bell.Z);
            // Flexible boot sealing the bell to the shield.
            double rb = Contour(floor / l, e, e * .27);
            var boot = kit[Finishes.Blanket]; var saved = boot.Frame; boot.Frame = Matrix4x4.CreateTranslation(centre);
            boot.Lathe([(floor + .03 * h, rb * 1.42), (floor + .012 * h, rb * 1.34), (floor + .004 * h, rb * 1.2), (floor - .004 * h, rb * 1.02)], 32); boot.Frame = saved;
        }
        foreach (var bell in bells.Where(b => bells.Count < 6 || Math.Abs(b.X) + Math.Abs(b.Z) > 1e-6))
        {
            double a = Math.Atan2(bell.Z, bell.X) + Math.PI / Math.Max(4, bells.Count - 1), at = Math.Min(Math.Sqrt(bell.X * bell.X + bell.Z * bell.Z) * 1.12 + .02 * d, r * .84);
            kit[Finishes.Titanium].Rod(Polar(at, floor + .03 * h, a), Polar(at, floor - .05 * h, a), .020 * d, 12); kit[Finishes.Soot].Rod(Polar(at, floor - .05 * h, a), Polar(at, floor - .09 * h, a), .021 * d, 12, .030 * d);
        }
    }
}
