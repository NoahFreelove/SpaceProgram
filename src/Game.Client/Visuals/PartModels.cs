using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Game.Craft;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>What besides the sun can light a section.</summary>
internal enum SectionGlow : byte { None, Nozzle, Window, Lamp }

/// <summary>One mesh of a part. <paramref name="Skin"/> names a <see cref="PartSkins"/> texture;
/// <paramref name="Node"/> selects the moving piece it belongs to (0 is fixed).</summary>
internal sealed record PartModelSection(MeshData Mesh, SurfaceMaterial Material, string? Skin = null, int Node = 0, SectionGlow Glow = SectionGlow.None);

/// <summary>Part-local pose of a moving piece as a function of deployment, 0 stowed to 1 deployed.</summary>
internal delegate (Vec3d Position, QuatD Rotation, double Scale) PartNode(double deployed);

/// <summary>Part geometry in local metres: +Y is the stack axis, ports at y = 0 and y = Height.</summary>
internal sealed record PartModel(IReadOnlyList<PartModelSection> Sections, IReadOnlyList<PartNode> Nodes)
{
    /// <summary>Bakes the moving pieces at one deployment into as few meshes as possible.</summary>
    internal PartModel Flatten(double deployed)
    {
        if (Nodes.Count == 0) return this;
        var merged = new List<PartModelSection>();
        foreach (var group in Sections.GroupBy(s => (s.Material, s.Skin, s.Glow)))
        {
            var kit = new MeshKit();
            foreach (var section in group)
            {
                if (section.Node > 0)
                {
                    var (p, q, scale) = Nodes[section.Node - 1](deployed); if (scale <= 0) continue;
                    kit.Frame = Matrix4x4.CreateScale((float)scale) * Matrix4x4.CreateFromQuaternion(new((float)q.X, (float)q.Y, (float)q.Z, (float)q.W))
                        * Matrix4x4.CreateTranslation((float)p.X, (float)p.Y, (float)p.Z);
                }
                else kit.Frame = Matrix4x4.Identity;
                kit.Append(section.Mesh);
            }
            if (kit.TriangleCount > 0) merged.Add(new(kit.Build(), group.Key.Material, group.Key.Skin, 0, group.Key.Glow));
        }
        return new(merged, []);
    }
}

/// <summary>Everything a model needs to know about a part. New part kinds only need a builder
/// registered under their <see cref="PartKind"/> name.</summary>
internal readonly record struct PartShape(string Archetype, double Bottom, double Top, double Height, PartSize Size, EngineRole Role)
{
    internal double Diameter => Math.Max(Bottom, Top);
    /// <summary>How far a part on the side of a hull sticks out when open; 0 for parts in the stack.</summary>
    internal double Depth { get; init; }
    /// <summary>The same before it opens.</summary>
    internal double Folded { get; init; }
    /// <summary>Where an extended landing leg puts its foot: out from, and below, the part's bottom inner corner.</summary>
    internal (double Reach, double Drop) Foot { get; init; }
    /// <summary>Fairing shell standing on the top port.</summary>
    internal (double Length, double Radius) Shell { get; init; }
    /// <summary>Radius of a fully open parachute; 0 picks one that suits the size.</summary>
    internal double Canopy { get; init; }
    /// <summary>Tells apart parts of one kind: an experiment id, "generator", "propellant", "truss", "control" or "drogue".</summary>
    internal string Detail { get; init; } = "";

    public PartShape() : this("", 0, 0, 0, PartSize.S, EngineRole.None) { }
    internal static PartShape Of(PartDefinition part) =>
        new(part.Kind.ToString(), PartRules.Diameter(part.Bottom), PartRules.Diameter(part.Top), PartDimensions.Height(part), part.Bottom > part.Top ? part.Bottom : part.Top, part.Role)
        {
            Depth = PartDimensions.IsSurfacePart(part) ? PartDimensions.Depth(part) : 0, Folded = PartDimensions.IsSurfacePart(part) ? PartDimensions.FoldedDepth(part) : 0,
            Foot = part.Leg is { } leg ? (leg.ReachMeters, leg.DropMeters) : default,
            Shell = part.Fairing is { } fairing ? (fairing.LengthMeters, PartDimensions.ShellRadius(part)) : default,
            Canopy = part.Parachute is { } chute ? Math.Sqrt(chute.DragArea / (1.5 * Math.PI)) : 0,
            Detail = part.Science?.Experiment ?? (part.Fin is { ControlRadians: > 0 } ? "control" : part.Parachute is { FullAltitude: > 5000 } ? "drogue"
                : part.GeneratorWatts > 0 ? "generator" : part.Kind == PartKind.Structural && part.MonopropellantKg > 0 ? "propellant" : ""),
        };
}

/// <summary>Shared finishes. Colours are linear.</summary>
internal static class Finishes
{
    private static Vector4 C(float r, float g, float b) => new(r, g, b, 1);
    internal static readonly SurfaceMaterial Skin = new(C(1, 1, 1)) { Finish = SurfaceFinish.Plain, Roughness = .5f };
    internal static readonly SurfaceMaterial White = new(C(.78f, .79f, .78f)) { Roughness = .45f };
    internal static readonly SurfaceMaterial Black = new(C(.035f, .037f, .042f)) { Roughness = .5f };
    internal static readonly SurfaceMaterial Orange = new(C(.80f, .25f, .035f)) { Roughness = .45f };
    internal static readonly SurfaceMaterial Yellow = new(C(.80f, .52f, .04f)) { Roughness = .5f };
    internal static readonly SurfaceMaterial Red = new(C(.55f, .05f, .035f)) { Roughness = .45f };
    internal static readonly SurfaceMaterial WhiteCloth = new(C(.80f, .79f, .75f)) { Finish = SurfaceFinish.Cloth, Roughness = .85f };
    internal static readonly SurfaceMaterial OrangeCloth = WhiteCloth with { BaseColor = C(.86f, .24f, .03f) };
    internal static readonly SurfaceMaterial RedCloth = WhiteCloth with { BaseColor = C(.62f, .05f, .03f) };
    internal static readonly SurfaceMaterial Steel = new(C(.52f, .54f, .56f)) { Finish = SurfaceFinish.BareMetal, Metallic = 1, Roughness = .34f };
    internal static readonly SurfaceMaterial DarkSteel = new(C(.15f, .16f, .175f)) { Finish = SurfaceFinish.BareMetal, Metallic = .8f, Roughness = .45f };
    internal static readonly SurfaceMaterial Titanium = new(C(.34f, .32f, .30f)) { Finish = SurfaceFinish.BareMetal, Metallic = .9f, Roughness = .4f };
    internal static readonly SurfaceMaterial Copper = new(C(.62f, .29f, .15f)) { Finish = SurfaceFinish.BareMetal, Metallic = 1, Roughness = .32f };
    internal static readonly SurfaceMaterial Soot = new(C(.028f, .026f, .025f)) { Roughness = .9f };
    internal static readonly SurfaceMaterial Foil = new(C(.80f, .50f, .13f)) { Finish = SurfaceFinish.Insulation, Metallic = .85f, Roughness = .3f };
    internal static readonly SurfaceMaterial Blanket = new(C(.62f, .62f, .60f)) { Finish = SurfaceFinish.Insulation, Roughness = .8f };
    internal static readonly SurfaceMaterial Glass = new(C(.012f, .02f, .03f)) { Finish = SurfaceFinish.Glass, Roughness = .05f };
    internal static readonly SurfaceMaterial Cells = new(C(.02f, .035f, .11f)) { Finish = SurfaceFinish.SolarCells, Metallic = .3f, Roughness = .2f };
    internal static readonly SurfaceMaterial Ablator = new(C(.11f, .062f, .04f)) { Finish = SurfaceFinish.Ablator, Roughness = .95f };
    internal static readonly SurfaceMaterial Rubber = new(C(.03f, .03f, .032f)) { Finish = SurfaceFinish.Rubber, Roughness = .9f };
    internal static readonly SurfaceMaterial Lamp = new(C(.9f, .9f, .85f)) { Roughness = .2f };
    internal static readonly SurfaceMaterial Bell = Skin with { Metallic = .85f, Roughness = .38f };
}

/// <summary>Procedural part models. Real-world sizes (a hatch, a bolt, a panel) stay constant
/// across size classes, so a wide part looks big instead of looking zoomed in.</summary>
internal static partial class PartModels
{
    private static readonly Dictionary<string, Action<Kit, PartShape>> Builders = new(StringComparer.Ordinal)
    {
        ["Command"] = Command, ["Tank"] = Tank, ["Engine"] = Engine, ["Decoupler"] = Decoupler, ["RadialDecoupler"] = RadialDecoupler,
        ["Adapter"] = Adapter, ["LandingGear"] = LandingGear,
        ["Parachute"] = Parachute, ["HeatShield"] = HeatShield, ["NoseCone"] = NoseCone, ["Fins"] = Fins, ["SolarPanel"] = SolarPanel, ["Battery"] = Battery,
        ["Rcs"] = Rcs, ["ReactionWheel"] = ReactionWheel, ["Science"] = Science, ["Antenna"] = Antenna, ["Light"] = Light, ["Fairing"] = Fairing,
        ["SolidBooster"] = SolidBooster, ["Strut"] = Strut, ["LandingLeg"] = LandingLeg, ["Structural"] = Structural, ["DockingPort"] = DockingPort,
    };
    internal static IEnumerable<string> Archetypes => Builders.Keys;

    /// <summary>Kinds that stick out from a side socket: +X points away from the hull, the mount plane is x = 0.</summary>
    internal static bool IsRadial(string archetype) => archetype is "RadialDecoupler" or "Fins" or "SolarPanel" or "Antenna" or "Light" or "Strut" or "Science" or "LandingLeg";

    internal static PartModel Create(PartDefinition part) => Create(PartShape.Of(part));
    internal static PartModel Create(in PartShape shape)
    {
        var kit = new Kit();
        Builders.GetValueOrDefault(shape.Archetype, Generic)(kit, shape);
        return kit.Build();
    }

    /// <summary>Collects geometry by material and moving node.</summary>
    internal sealed class Kit
    {
        private readonly Dictionary<(SurfaceMaterial, string?, int, SectionGlow), MeshKit> _kits = [];
        private readonly List<PartNode> _nodes = [];
        /// <summary>Moving piece that receives geometry requested from now on; 0 is the fixed body.</summary>
        internal int Node { get; set; }
        internal MeshKit this[SurfaceMaterial material, SectionGlow glow = SectionGlow.None] => Get(material, null, glow);
        /// <summary>Kit textured by a named skin wrapped once around the part over <paramref name="height"/>.</summary>
        internal MeshKit Skinned(string skin, double height, SurfaceMaterial? material = null)
        { var kit = Get(material ?? Finishes.Skin, skin, SectionGlow.None); kit.WrapHeight = height; return kit; }
        /// <summary>Kit textured by a skin that repeats in metres.</summary>
        internal MeshKit Tiled(string skin) => Get(skin is "slab" or "scorched" ? SiteFinishes.Concrete : SiteFinishes.Textured, skin, SectionGlow.None);
        private MeshKit Get(SurfaceMaterial material, string? skin, SectionGlow glow)
        {
            var key = (material, skin, Node, glow);
            if (!_kits.TryGetValue(key, out var kit)) _kits[key] = kit = new();
            return kit;
        }
        internal int AddNode(PartNode node) { _nodes.Add(node); return Node = _nodes.Count; }
        internal PartModel Build() => new(_kits.Where(k => k.Value.TriangleCount > 0)
            .Select(k => new PartModelSection(k.Value.Build(), k.Key.Item1, k.Key.Item2, k.Key.Item3, k.Key.Item4)).ToArray(), _nodes);
    }

    /// <summary>Skin for a hull of a given size class and real length, so lettering never stretches.</summary>
    private static string Livery(string name, in PartShape s, bool varied = false) =>
        string.Create(CultureInfo.InvariantCulture, $"{name}:{s.Size}:{(varied ? "{v}" : "0")}:{s.Height:0.###}");

    private static Vector3 V(double x, double y, double z) => new((float)x, (float)y, (float)z);
    private static Vector3 Polar(double r, double y, double a) => V(r * Math.Cos(a), y, r * Math.Sin(a));
    private const double Front = Math.PI / 2;
    private static int Segments(double diameter) => diameter < 1 ? 40 : diameter < 3 ? 64 : 88;

    /// <summary>Bolted joint ring drawn at every stack port.</summary>
    private static void Flange(Kit kit, double y, double height, double radius, SurfaceMaterial? material = null)
    {
        double lip = Math.Min(.02, height * .3); int count = (int)Math.Clamp(Math.PI * 2 * radius / .16, 12, 72);
        kit[material ?? Finishes.Steel].Lathe([(y, radius * .9), (y, radius - lip), (y + lip * .5, radius), (y + height - lip * .5, radius), (y + height, radius - lip), (y + height, radius * .9)], Segments(radius * 2));
        kit[Finishes.DarkSteel].Bolts(count, y + height / 2, radius - .002, Math.Min(.016, height * .28));
    }

    private static void Generic(Kit kit, PartShape s)
    {
        double r = s.Bottom / 2, t = s.Top / 2, h = s.Height;
        kit[Finishes.White].Lathe([(0, 0), (0, r * .97), (.03 * h, r), (.97 * h, t), (h, t * .97), (h, 0)], Segments(s.Diameter));
        Flange(kit, 0, .05 * h, r); Flange(kit, .95 * h, .05 * h, t);
    }

    // ---- tanks and structure ----------------------------------------------

    private static void Tank(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, r = d / 2, shell = r * .985, ring = Math.Min(.045 * h, .16); int seg = Segments(d);
        kit.Skinned(Livery("tank", s, true), h).Lathe([(ring, shell * .97), (ring, shell), (h - ring, shell), (h - ring, shell * .97)], seg);
        Flange(kit, 0, ring, r); Flange(kit, h - ring, ring, r);
        // Closed ends; the dome stays below the port plane so a stacked part never meets it.
        kit[Finishes.DarkSteel].Lathe([(.004, 0), (.004, r * .91)], seg);
        kit[Finishes.Titanium].Lathe([(h - .02, r * .91), (h - ring * 1.2, r * .86), (h - ring * .9, r * .6), (h - .02, r * .22), (h - .012, 0)], seg);

        // Cable tunnel on one side, propellant line on the other.
        double tunnel = Math.Min(.11, .07 * d) / r;
        kit[Finishes.White].Patch(_ => shell, ring * 1.05, h - ring * 1.05, -Math.PI / 2 - tunnel, -Math.PI / 2 + tunnel, Math.Min(.05, .03 * d), 3);
        for (int i = 0, n = Math.Max(2, (int)(h / .7)); i < n; i++)
            kit[Finishes.DarkSteel].Patch(_ => shell, ring + (h - 2 * ring) * (i + .5) / n - .012, ring + (h - 2 * ring) * (i + .5) / n + .012, -Math.PI / 2 - tunnel * 1.35, -Math.PI / 2 + tunnel * 1.35, Math.Min(.058, .036 * d), 3);
        double pipe = Math.Clamp(.018 * d, .012, .07), out_ = shell + pipe * 1.35, a = Math.PI * .08;
        kit[Finishes.Steel].Pipe([Polar(shell * .97, h * .90, a), Polar(out_, h * .885, a), Polar(out_, h * .115, a), Polar(shell * .97, h * .10, a)], pipe, 12);
        for (int i = 0, n = Math.Max(2, (int)(h / .8)); i < n; i++)
        {
            double y = h * (.16 + .68 * (n == 1 ? .5 : i / (n - 1.0)));
            kit[Finishes.DarkSteel].Patch(_ => shell, y - .014, y + .014, a - pipe * 1.7 / r, a + pipe * 1.7 / r, pipe * 2.5, 4);
        }
        // Real stiffeners only on the wide tanks, where the eye expects them.
        if (s.Size >= PartSize.L)
        {
            int ribs = s.Size == PartSize.L ? 72 : 96; double y0 = h * .40, y1 = h * .60;
            for (int i = 0; i < ribs; i++)
            {
                double c = Math.PI * 2 * (i + .5) / ribs, w = Math.PI * .42 / ribs;
                if (Math.Abs(Math.IEEERemainder(c - a, Math.PI * 2)) < .05 || Math.Abs(Math.IEEERemainder(c + Math.PI / 2, Math.PI * 2)) < tunnel * 1.6) continue;
                kit[Finishes.White].Patch(_ => shell, y0, y1, c - w, c + w, .022, 1);
            }
            kit[Finishes.Steel].Lathe([(y0 - .03, shell), (y0 - .03, shell + .03), (y0, shell + .03), (y0, shell)], seg);
            kit[Finishes.Steel].Lathe([(y1, shell), (y1, shell + .03), (y1 + .03, shell + .03), (y1 + .03, shell)], seg);
        }
        Hatch(kit, _ => shell, h * (s.Size >= PartSize.L ? .22 : .30), Front + 1.05, Math.Min(.26, .16 * d));
        // Vent and fill valves.
        kit[Finishes.DarkSteel].Bolts(1, h * .80, shell, Math.Min(.045, .03 * d), phase: Front - .92);
        kit[Finishes.Steel].Bolts(1, h * .73, shell, Math.Min(.032, .024 * d), phase: Front - .92);
    }

    /// <summary>Round access door with a raised frame and fasteners.</summary>
    private static void Hatch(Kit kit, Func<double, double> radius, double y, double angle, double size)
    {
        double r = radius(y); int n = 14;
        kit[Finishes.Steel].Patch(radius, y - size, y + size, angle - size * .82 / r, angle + size * .82 / r, .012, 6, 2);
        kit[Finishes.White].Patch(radius, y - size * .84, y + size * .84, angle - size * .68 / r, angle + size * .68 / r, .019, 6, 2);
        for (int i = 0; i < n; i++)
        {
            double t = Math.PI * 2 * i / n, v = Math.Clamp(1.25 * Math.Sin(t), -.92, .92) * size, u = Math.Clamp(1.25 * Math.Cos(t), -.92, .92) * size * .82;
            kit[Finishes.DarkSteel].Bolts(1, y + v, radius(y + v) + .012, .009, phase: angle + u / r);
        }
        kit[Finishes.DarkSteel].Patch(radius, y - size * .12, y + size * .12, angle + size * .42 / r, angle + size * .52 / r, .035, 1);
    }

    private static void Adapter(Kit kit, PartShape s)
    {
        double h = s.Height, rb = s.Bottom / 2, rt = s.Top / 2, ring = Math.Min(.06 * h, .12); int seg = Segments(s.Diameter);
        // The shell meets each flange square, then follows a gentle ogive between them.
        double Radius(double y)
        { double t = Math.Clamp((y - ring) / (h - 2 * ring), 0, 1), k = s.Bottom > s.Top ? 1 - Math.Pow(t, 1.35) : Math.Pow(1 - t, 1.35); return (rt + (rb - rt) * k) * .985; }
        var outline = new (double, double)[15]; for (int i = 0; i < 15; i++) { double y = ring + (h - 2 * ring) * i / 14; outline[i] = (y, Radius(y)); }
        kit.Skinned(Livery("adapter", s), h).Lathe(outline, seg);
        Flange(kit, 0, ring, rb); Flange(kit, h - ring, ring, rt);
        kit[Finishes.DarkSteel].Lathe([(.004, 0), (.004, rb * .92)], seg); kit[Finishes.Titanium].Lathe([(h - .012, rt * .92), (h - .012, 0)], seg);
        int ribs = Math.Clamp((int)(Math.PI * s.Diameter / .32), 10, 40);
        for (int i = 0; i < ribs; i++)
        {
            double a = Math.PI * 2 * (i + .5) / ribs, w = .016 / Radius(h * .5);
            kit[Finishes.White].Patch(Radius, ring * 1.2, h - ring * 1.2, a - w, a + w, .014, 1, 10);
        }
        Hatch(kit, Radius, h * .34, Front + .55, Math.Min(.24, .09 * s.Diameter));
        double tunnel = Math.Min(.09, .06 * s.Top) / rt;
        kit[Finishes.White].Patch(Radius, ring, h - ring, -Math.PI / 2 - tunnel, -Math.PI / 2 + tunnel, .04, 3, 10);
    }

    private static void Decoupler(Kit kit, PartShape s)
    {
        double h = s.Height, r = s.Diameter / 2; int seg = Segments(s.Diameter);
        kit[Finishes.DarkSteel].Lathe([(.002, 0), (.002, r * .96)], seg); kit[Finishes.DarkSteel].Lathe([(h - .002, r * .96), (h - .002, 0)], seg);
        kit[Finishes.Steel].Lathe([(0, r * .95), (0, r * .985), (.05 * h, r), (.22 * h, r), (.25 * h, r * .975)], seg);
        kit.Skinned("ring:hazard", h).Lathe([(.25 * h, r * .975), (.46 * h, r * .975)], seg);
        kit[Finishes.Soot].Lathe([(.46 * h, r * .975), (.46 * h, r * .955), (.54 * h, r * .955), (.54 * h, r * .975)], seg);
        kit.Skinned("ring:hazard", h).Lathe([(.54 * h, r * .975), (.75 * h, r * .975)], seg);
        kit[Finishes.Steel].Lathe([(.75 * h, r * .975), (.78 * h, r), (.95 * h, r), (h, r * .985), (h, r * .95)], seg);
        int count = Math.Clamp((int)(Math.PI * s.Diameter / .55), 6, 24); double size = Math.Min(.05, h * .22);
        for (int i = 0; i < count; i++)
        {
            // Explosive bolt housings straddle the split line.
            double a = Math.PI * 2 * (i + .5) / count;
            kit[i % 2 == 0 ? Finishes.Red : Finishes.Steel].Patch(_ => r * .97, h * .5 - size, h * .5 + size, a - size * .55 / r, a + size * .55 / r, Math.Min(.028, r * .03), 2);
        }
        int bolts = Math.Clamp((int)(Math.PI * s.Diameter / .14), 12, 90);
        kit[Finishes.DarkSteel].Bolts(bolts, .13 * h, r, Math.Min(.012, h * .06)); kit[Finishes.DarkSteel].Bolts(bolts, .87 * h, r, Math.Min(.012, h * .06));
    }

    private static void RadialDecoupler(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height;
        foreach (int side in new[] { -1, 1 })
        {
            kit[Finishes.Steel].Box(side < 0 ? -.08 * d : .055 * d, side < 0 ? -.055 * d : .08 * d, 0, h, -.22 * d, .22 * d);
            kit[Finishes.DarkSteel].Box(side < 0 ? -.055 * d : .045 * d, side < 0 ? -.045 * d : .055 * d, .06 * h, .94 * h, -.2 * d, .2 * d);
            foreach (double y in new[] { .14 * h, .5 * h, .86 * h })
                foreach (double z in new[] { -.19 * d, .19 * d })
                {
                    var bolts = kit[Finishes.DarkSteel]; var saved = bolts.Frame;
                    bolts.Frame = MeshKit.Aim(V(side * .08 * d, y, z), Vector3.UnitX * side, Vector3.UnitY); bolts.Cylinder(0, .008 * d, .013 * d, 6); bolts.Frame = saved;
                }
        }
        foreach (double y in new[] { .22 * h, .78 * h })
        {
            kit[Finishes.Orange].Box(-.045 * d, .045 * d, y - .09 * h, y + .09 * h, -.17 * d, .17 * d);
            foreach (double z in new[] { -.1 * d, .1 * d }) kit[Finishes.Red].Rod(V(-.05 * d, y, z), V(.05 * d, y, z), .022 * d, 10);
        }
        // Small separation motors that push the booster's nose away.
        foreach (double z in new[] { -.13 * d, .13 * d })
        { kit[Finishes.White].Rod(V(0, .34 * h, z), V(0, .66 * h, z), .035 * d, 12); kit[Finishes.Soot].Rod(V(0, .30 * h, z), V(0, .34 * h, z), .030 * d, 10, .015 * d); }
    }

    // ---- crew ---------------------------------------------------------------

    private static void Command(Kit kit, PartShape s)
    {
        if (s.Height < .6 * s.Diameter) { ProbeCore(kit, s); return; }
        double d = s.Diameter, h = s.Height, r = d / 2; int seg = Segments(d);
        double Hull(double y)
        {
            double t = Math.Clamp((y / h - .11) / .62, 0, 1);
            return y < .11 * h ? r * .985 : r * .985 + (.245 * d - r * .985) * t + .028 * d * Math.Sin(Math.PI * t);
        }
        var outline = new List<(double, double)> { (.085 * h, r * .97) };
        for (int i = 0; i <= 14; i++) { double y = h * (.11 + .62 * i / 14); outline.Add((y, Hull(y))); }
        outline.AddRange([(.765 * h, .222 * d), (.785 * h, .19 * d)]);
        kit.Skinned(Livery("pod", s), h).Lathe(outline.ToArray(), seg);
        // Heat shield rim and the bolted ring that ties it to the service module.
        kit[Finishes.Ablator].Lathe([(.002, 0), (.002, r * .94), (.012 * h, r * .985), (.045 * h, r), (.07 * h, r * .995), (.085 * h, r * .97)], seg);
        kit[Finishes.DarkSteel].Bolts(Math.Clamp((int)(Math.PI * d / .3), 8, 40), .058 * h, r * .998, .012);

        // Parachute compartment and docking collar.
        kit[Finishes.White].Lathe([(.785 * h, .19 * d), (.80 * h, .175 * d), (.90 * h, .155 * d), (.915 * h, .135 * d)], seg);
        kit[Finishes.Steel].Lathe([(.915 * h, .135 * d), (.915 * h, .148 * d), (.955 * h, .148 * d), (.965 * h, .135 * d), (.965 * h, .11 * d)], seg);
        kit[Finishes.DarkSteel].Lathe([(.965 * h, .115 * d), (.972 * h, .10 * d), (.972 * h, 0)], 32);
        for (int i = 0; i < 3; i++)
        {
            // Guide petals of the docking mechanism, ending exactly at the top port.
            double a = Front + i * Math.PI * 2 / 3;
            kit[Finishes.Steel].Patch(_ => .10 * d, .965 * h, h, a - .32, a + .32, .012 * d, 4, 1, .45);
        }
        kit[Finishes.Orange].Bolts(6, .845 * h, .165 * d, Math.Min(.02, .014 * d), phase: .2);

        // Windows: sized for a person, so bigger pods get more of them, not bigger ones.
        double pane = Math.Min(.20, .115 * d); int windows = s.Size switch { PartSize.XS => 1, PartSize.S => 2, PartSize.M => 3, PartSize.L => 5, _ => 7 };
        double wy = h * (s.Size >= PartSize.L ? .56 : .50), spread = pane * 2.35 / Hull(wy);
        for (int i = 0; i < windows; i++) Window(kit, Hull, wy, Front + (i - (windows - 1) / 2.0) * spread, pane, s.Size == PartSize.XS ? 0 : .22);
        if (s.Size >= PartSize.L)
            for (int i = 0; i < windows + 2; i++) Porthole(kit, Hull, h * .28, Front + (i - (windows + 1) / 2.0) * .62 / Hull(h * .28), .09);
        if (s.Size >= PartSize.S)
        {
            CrewHatch(kit, Hull, h * .37, Front - 1.35, Math.Min(.34, .19 * d));
            Porthole(kit, Hull, wy, -Front, Math.Min(.09, .07 * d));
        }

        // Attitude thrusters in recessed quads, and an umbilical plate on the back.
        for (int i = 0; i < 4; i++)
        {
            double a = Math.PI / 4 + i * Math.PI / 2, y = .205 * h, w = Math.Min(.13, .085 * d);
            kit[Finishes.DarkSteel].Patch(Hull, y - w * .75, y + w * .75, a - w / r, a + w / r, .008, 4);
            foreach (int k in new[] { -1, 1 })
            {
                var cone = kit[Finishes.Titanium]; var saved = cone.Frame;
                cone.Frame = MeshKit.Aim(Polar(Hull(y) - .005, y, a + k * w * .48 / r), Polar(1, 0, a), Vector3.UnitY);
                cone.Lathe([(0, w * .16), (w * .22, w * .30), (w * .22, w * .25), (0, w * .12)], 14); cone.Frame = saved;
            }
        }
        double plate = Math.Min(.12, .08 * d) / r;
        kit[Finishes.White].Patch(Hull, .11 * h, .34 * h, -Front + .55 - plate, -Front + .55 + plate, .035, 3, 4, .35);
        // Handrails beside the hatch.
        if (s.Size >= PartSize.S)
            foreach (int k in new[] { -1, 1 })
            {
                double a = Front - 1.35 + k * Math.Min(.46, .27 * d) / Hull(.37 * h);
                kit[Finishes.Yellow].Pipe([Polar(Hull(.28 * h), .28 * h, a), Polar(Hull(.285 * h) + .05, .285 * h, a), Polar(Hull(.46 * h) + .05, .46 * h, a), Polar(Hull(.465 * h), .465 * h, a)], .009, 8);
            }
    }

    private static void Window(Kit kit, Func<double, double> hull, double y, double angle, double size, double taper)
    {
        double r = hull(y), w = size * .82 / r;
        kit[Finishes.DarkSteel].Patch(hull, y - size, y + size, angle - w * 1.22, angle + w * 1.22, .016, 5, 2, taper);
        kit[Finishes.Steel].Patch(hull, y - size * .86, y + size * .86, angle - w * 1.04, angle + w * 1.04, .022, 5, 2, taper);
        kit[Finishes.Glass, SectionGlow.Window].Patch(hull, y - size * .72, y + size * .72, angle - w * .86, angle + w * .86, .0245, 5, 2, taper);
        foreach (int k in new[] { -1, 1 })
            for (int j = -1; j <= 1; j++) kit[Finishes.DarkSteel].Bolts(1, y + j * size * .75, hull(y + j * size * .75) + .016, .007, phase: angle + k * w * 1.12);
    }

    private static void Porthole(Kit kit, Func<double, double> hull, double y, double angle, double size)
    {
        double slope = (hull(y + .01) - hull(y - .01)) / .02; Vector3 normal = Vector3.Normalize(Polar(1, 0, angle) + Vector3.UnitY * (float)-slope);
        void On(MeshKit kit_, Action<MeshKit> draw) { var saved = kit_.Frame; kit_.Frame = MeshKit.Aim(Polar(hull(y) - .006, y, angle), normal, Vector3.UnitY); draw(kit_); kit_.Frame = saved; }
        On(kit[Finishes.Steel], k => k.Lathe([(0, size * 1.35), (.022, size * 1.28), (.026, size * 1.05), (.016, size)], 24));
        On(kit[Finishes.Glass, SectionGlow.Window], k => k.Lathe([(.017, size * 1.02), (.021, size * .6), (.022, 0)], 24));
        On(kit[Finishes.DarkSteel], k => k.Bolts(8, .022, size * 1.18, .006, axial: true));
    }

    private static void CrewHatch(Kit kit, Func<double, double> hull, double y, double angle, double size)
    {
        double w = size * .74 / hull(y);
        kit[Finishes.DarkSteel].Patch(hull, y - size, y + size, angle - w * 1.1, angle + w * 1.1, .010, 6, 3, .12);
        kit[Finishes.White].Patch(hull, y - size * .92, y + size * .92, angle - w, angle + w, .022, 6, 3, .12);
        kit[Finishes.Steel].Patch(hull, y - size * .10, y - size * .02, angle - w * .35, angle + w * .35, .045, 4);
        Porthole(kit, z => hull(z) + .02, y + size * .42, angle, Math.Min(.08, size * .26));
        foreach (int k in new[] { -1, 1 }) kit[Finishes.Steel].Patch(hull, y + k * size * .55 - .04, y + k * size * .55 + .04, angle - w * 1.24, angle - w * .92, .038, 2);
    }

    // ---- landing gear -------------------------------------------------------

    private static void LandingGear(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, r = d / 2, ring = Math.Min(.09 * h, .07); int seg = Segments(d);
        kit.Skinned(Livery("gear", s), h).Lathe([(ring, r * .94), (ring, r * .965), (h - ring, r * .965), (h - ring, r * .94)], seg);
        Flange(kit, 0, ring, r); Flange(kit, h - ring, ring, r);
        kit[Finishes.DarkSteel].Lathe([(.004, 0), (.004, r * .92)], seg); kit[Finishes.Titanium].Lathe([(h - .012, r * .92), (h - .012, 0)], seg);

        // Feet land exactly on the contact points used by the simulation.
        var hip = new Vec3d(.455 * d, .88 * h, 0);
        for (int i = 0; i < 4; i++)
            TelescopicLeg(kit, QuatD.FromAxisAngle(Vec3d.UnitY, -i * Math.PI / 2), hip, new Vec3d(.82 * d, -1.4 * d, 0), .476 * d, new Vec3d(.44 * d, .12 * h, .16 * d), .27 * d, d, sleeve =>
            {
                // The outer sleeve carries the fairing that closes the bay when the leg is folded.
                foreach (var (finish, y0, y1, lift) in new[] { (Finishes.White, -.80 * h, .02 * h, .016 * d), (Finishes.Orange, -.78 * h, -.72 * h, .019 * d) })
                { var door = sleeve[finish]; var saved = door.Frame; door.Frame = Matrix4x4.CreateTranslation(V(-hip.X, 0, 0)); door.Patch(_ => r * .965, y0, y1, -.36, .36, lift, 6); door.Frame = saved; }
            });
    }

    /// <summary>One folding leg with side braces: straight down from its hip when stowed, foot on <paramref name="ground"/> when deployed.</summary>
    /// <param name="stowed">Folded length; the tubes extend by telescoping.</param>
    /// <param name="brace">Hull socket of the brace on the +Z side.</param>
    /// <param name="rest">Folded brace length.</param>
    /// <param name="d">Size class diameter, which sets tube and foot sizes.</param>
    /// <param name="cover">Adds whatever moves with the outer tube, in its frame.</param>
    private static void TelescopicLeg(Kit kit, QuatD turn, Vec3d hip, Vec3d ground, double stowed, Vec3d brace, double rest, double d, Action<Kit>? cover)
    {
        const int stages = 4; const double ankleHeight = .055; var end = ground + Vec3d.UnitY * (ankleHeight * d);
        double fullLength = (end - hip).Length, fullAngle = Math.Atan2(end.X - hip.X, hip.Y - end.Y);
        (double Angle, double Length) Leg(double p) => (fullAngle * Ease(p * 1.7) - .02 * (1 - p), stowed + (fullLength - stowed) * Ease((p - .3) / .7));
        for (int k = 0; k < stages; k++)
        {
            int stage = k;
            kit.AddNode(p =>
            {
                var (angle, length) = Leg(p); var along = new Vec3d(Math.Sin(angle), -Math.Cos(angle), 0);
                return (turn.Rotate(hip + along * ((length - stowed) * stage / (stages - 1))), turn * QuatD.FromAxisAngle(Vec3d.UnitZ, angle), 1);
            });
            double tube = d * (.034 - .006 * k);
            kit[k == 0 ? Finishes.White : k == stages - 1 ? Finishes.Steel : Finishes.Titanium].Rod(V(0, 0, 0), V(0, -stowed, 0), tube, 16);
            kit[Finishes.DarkSteel].Rod(V(0, -stowed + .035 * d, 0), V(0, -stowed, 0), tube * 1.22, 16);
            if (k != 0) continue;
            cover?.Invoke(kit); kit[Finishes.DarkSteel].Rod(V(0, 0, -.07 * d), V(0, 0, .07 * d), .022 * d, 12);
        }
        kit.AddNode(p => { var (angle, length) = Leg(p); return (turn.Rotate(hip + new Vec3d(Math.Sin(angle), -Math.Cos(angle), 0) * length), turn * QuatD.FromAxisAngle(Vec3d.UnitZ, (1 - Ease(p)) * .5), .55 + .45 * Ease(p * 1.5)); });
        double pad = .105 * d, sole = -ankleHeight * d;
        kit[Finishes.Steel].Lathe([(sole, 0), (sole, pad * .82), (sole + .012 * d, pad), (sole + .02 * d, pad), (sole + .022 * d, pad * .7), (sole + .030 * d, pad * .3), (sole + .030 * d, 0)], 28);
        kit[Finishes.DarkSteel].Sphere(V(0, 0, 0), .034 * d, 14);
        for (int k = 0; k < 6; k++) kit[Finishes.DarkSteel].Beam(Polar(pad * .26, sole + .028 * d, k * Math.PI / 3), Polar(pad * .92, sole + .02 * d, k * Math.PI / 3), .008 * d, .014 * d);
        foreach (int side in new[] { -1, 1 })
            for (int k = 0; k < 3; k++)
            {
                int stage = k; var root = new Vec3d(brace.X, brace.Y, side * brace.Z);
                kit.AddNode(p =>
                {
                    var (angle, length) = Leg(p); Vec3d knee = hip + new Vec3d(Math.Sin(angle), -Math.Cos(angle), 0) * (length * .56), span = knee - root;
                    double l = Math.Max(rest, span.Length); Vec3d along = span.Normalized();
                    return (turn.Rotate(root + along * ((l - rest) * stage / 2)), turn * QuatD.FromToRotation(-Vec3d.UnitY, along), 1);
                });
                kit[k == 0 ? Finishes.DarkSteel : Finishes.Steel].Rod(V(0, 0, 0), V(0, -rest, 0), d * (.018 - .0035 * k), 12);
            }
        kit.Node = 0;
    }
}
