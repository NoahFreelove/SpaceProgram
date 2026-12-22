using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;

namespace Game.Rendering;

/// <summary>Things that stand or lie on the ground. The order is the order of instances within a patch.</summary>
internal enum ScatterKind { Broadleaf, Conifer, Palm, Boulder, Shrub, Stone, Grass }

/// <summary>Things of similar size, placed and drawn together.</summary>
/// <param name="Edge">Wanted side of a patch in metres.</param>
/// <param name="Cells">Candidate places along one side, one per cell.</param>
/// <param name="Reach">Distance at which the last ones have shrunk away, at full quality.</param>
/// <param name="Exact">Take the ground at every single place rather than between samples of a grid. Needed where patches are large.</param>
internal sealed record ScatterLayer(int Index, double Edge, int Cells, double Reach, bool Exact, ScatterKind[] Kinds)
{
    internal static readonly ScatterLayer[] All =
    [
        new(0, 420, 46, 2800, true, [ScatterKind.Broadleaf, ScatterKind.Conifer, ScatterKind.Palm, ScatterKind.Boulder]),
        new(1, 64, 30, 260, false, [ScatterKind.Shrub, ScatterKind.Stone]),
        new(2, 26, 44, 85, false, [ScatterKind.Grass]),
    ];
    /// <summary>Depth in the cube quadtree whose cells come closest to the wanted size.</summary>
    internal int Depth(double radius) => Math.Clamp((int)Math.Round(Math.Log2(2 * radius / Edge)), 0, 22);
}

/// <summary>One plant or stone. Mirrors Thing in scatter.vert.</summary>
/// <param name="Offset">Metres from the patch origin, body axes.</param>
/// <param name="Rank">0..1: the higher, the nearer the camera must be before this one appears.</param>
internal readonly record struct Scattered(Vector3 Offset, float Size, float Yaw, float Tint, float Rank, float Lush);

/// <summary>What one patch holds, sorted by kind.</summary>
internal sealed class ScatterPatchData
{
    internal const int Capacity = 2116;
    internal readonly Scattered[] Things = new Scattered[Capacity];
    internal readonly int[] Counts = new int[KindCount];
    internal static readonly int KindCount = Enum.GetValues<ScatterKind>().Length;
    internal Vec3d Origin; internal double Bound;
    private readonly Scattered[] _loose = new Scattered[Capacity]; private readonly byte[] _kinds = new byte[Capacity]; private readonly GroundSample[] _grid = new GroundSample[17 * 17];
    private static readonly IComparer<Scattered> ByRank = Comparer<Scattered>.Create(static (a, b) => a.Rank.CompareTo(b.Rank));
    internal int Total { get { int sum = 0; foreach (int n in Counts) sum += n; return sum; } }

    /// <summary>Decides what grows and lies on one patch. The same patch always gets the same things.</summary>
    internal void Build(ScatterLayer layer, SurfaceShape shape, PlanetAppearance look, in LodPatchId id)
    {
        Array.Clear(Counts); int loose = 0; Bound = 0; double radius = shape.Radius, cells = 1L << id.Depth, size = 2 / cells, u0 = -1 + id.X * size, v0 = -1 + id.Y * size; var ground = shape.Ground;
        var middle = LodSphereGeometry.FaceDirection(id.Face, u0 + size / 2, v0 + size / 2); if (ground is null) { Origin = middle * radius; return; }
        double sea = shape.OceanLevel ?? double.NegativeInfinity, edge = TerrainTile.EdgeMeters(radius, id.Depth); int coarse = layer.Exact ? 8 : 12, row = coarse + 1; bool promising = false;
        for (int j = 0; j < row; j++) for (int i = 0; i < row; i++) { var s = _grid[j * row + i] = ground.Sample(LodSphereGeometry.FaceDirection(id.Face, u0 + size * i / coarse, v0 + size * j / coarse), layer.Exact ? 60 : 0); promising |= s.Height > sea - 8; }
        Origin = middle * (radius + _grid[row * (coarse / 2) + coarse / 2].Height); if (!promising) return;
        ulong seed = Mix(unchecked((ulong)id.Face * 0x9E3779B97F4A7C15UL ^ (ulong)id.Depth << 58 ^ (ulong)(uint)id.X * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(uint)id.Y * 0x165667B19E3779F9UL ^ (ulong)layer.Index << 50)); int n = layer.Cells;
        for (int cell = 0; cell < n * n; cell++)
        {
            ulong h = Mix(seed + (ulong)cell * 0x2545F4914F6CDD1DUL), g = Mix(h); double a = (cell % n + Unit(h, 0)) / n, b = (cell / n + Unit(h, 16)) / n, luck = Unit(h, 32), x = a * coarse, y = b * coarse; int i = Math.Min(coarse - 1, (int)x), j = Math.Min(coarse - 1, (int)y); x -= i; y -= j;
            ref readonly var s00 = ref _grid[j * row + i]; ref readonly var s10 = ref _grid[j * row + i + 1]; ref readonly var s01 = ref _grid[(j + 1) * row + i]; ref readonly var s11 = ref _grid[(j + 1) * row + i + 1];
            double h0 = s00.Height + (s10.Height - s00.Height) * x, h1 = s01.Height + (s11.Height - s01.Height) * x, height = h0 + (h1 - h0) * y, step = edge / coarse;
            double rise = Math.Sqrt(Square((s10.Height - s00.Height) * (1 - y) + (s11.Height - s01.Height) * y) + Square((s01.Height - s00.Height) * (1 - x) + (s11.Height - s10.Height) * x)) / step;
            var here = x + y < 1 ? s00 : s11; if (height < sea - 5 || Math.Min(Math.Min(s00.Wild, s10.Wild), Math.Min(s01.Wild, s11.Wild)) <= 0 && !layer.Exact) continue;
            var direction = LodSphereGeometry.FaceDirection(id.Face, u0 + size * a, v0 + size * b);
            if (layer.Exact) { if (luck > Most(look, here, rise)) continue; here = ground.Sample(direction, 0); height = here.Height; }
            if (here.Wild < 1 || Choose(layer, look, here, height - sea, rise, luck, Unit(h, 48)) is not { } kind || loose == Capacity) continue;
            double big = SizeOf(kind, Unit(g, 0), here), sink = kind is ScatterKind.Boulder or ScatterKind.Stone ? big * .22 : .05 * big + rise * big * .06; var offset = CameraRelative.ToRenderDirection(direction * (radius + height - sink) - Origin);
            _kinds[loose] = (byte)kind; _loose[loose++] = new(offset, (float)big, (float)(Unit(g, 16) * 2 * Math.PI), (float)Unit(g, 32), (float)Unit(g, 48), here.Moisture); Counts[(int)kind]++; Bound = Math.Max(Bound, offset.Length() + big * 1.5);
        }
        Span<int> at = stackalloc int[KindCount]; for (int k = 1; k < at.Length; k++) at[k] = at[k - 1] + Counts[k - 1];
        for (int i = 0; i < loose; i++) Things[at[_kinds[i]]++] = _loose[i];
        // In order of rank, so that a distant patch can be drawn by its first few.
        for (int k = 0, first = 0; k < KindCount; first += Counts[k++]) Array.Sort(Things, first, Counts[k], ByRank);
    }

    /// <summary>Upper bound on what <see cref="Choose"/> can want, to spare most of the exact samples.</summary>
    private static double Most(PlanetAppearance look, in GroundSample s, double rise) => look.Climate is null ? .10 * look.Boulders : s.Moisture < .3 && s.Wood <= 0 ? .16 : 1;

    /// <summary>What stands at a place, if anything.</summary>
    /// <param name="above">Metres above the sea; infinite where there is none.</param>
    /// <param name="rise">Tangent of the slope.</param>
    internal static ScatterKind? Choose(ScatterLayer layer, PlanetAppearance look, in GroundSample s, double above, double rise, double luck, double pick)
    {
        if (above < .8 || s.Wild < 1) return null; bool alive = look.Climate is not null; double snow = Math.Clamp((-2 - s.Temperature) / 4, 0, 1);
        switch (layer.Index)
        {
            case 0:
                double stones = (alive ? (rise > .45 ? .10 : s.Moisture < .28 ? .02 : .004) + s.Sand * -.02 : .09 * look.Boulders * (1 - .7 * s.Plain) * (1 - s.Sand)) * (1 - .8 * snow); if (luck < stones) return ScatterKind.Boulder;
                if (!alive || rise > .75 || s.Temperature < 1) return null;
                // Forest, and single trees out on the grass.
                double trees = s.Wood > .02 ? .90 * s.Wood : 0; trees = Math.Max(trees, .035 * Math.Clamp((s.Moisture - .30) * 5, 0, 1)); if (above < 4) trees = 0;
                bool coast = s.Temperature > 19 && above < 13; if (coast) trees = Math.Max(trees, above > 2.5 ? .16 : 0); if (luck > stones + trees * (1 - stones)) return null;
                if (coast) return ScatterKind.Palm; return pick < Math.Clamp((13 - s.Temperature) / 9, .04, 1) ? ScatterKind.Conifer : ScatterKind.Broadleaf;
            case 1:
                double small = alive ? rise > .4 ? .35 : above < 5 ? .03 : s.Moisture < .3 ? .10 : .02 : .8 * look.Boulders * (1 - .5 * s.Plain) * (1 - .8 * s.Sand); if (luck < small * (1 - .8 * snow)) return ScatterKind.Stone;
                double shrubs = !alive || s.Temperature < -1 || rise > .8 || above < 3 ? 0 : (.02 + .09 * Math.Clamp(1 - Math.Abs(s.Moisture - .40) * 3.4, 0, 1) + .13 * s.Wood) * (1 - s.Sand); return luck < small + shrubs ? ScatterKind.Shrub : null;
            default: return alive && above > 4 && rise < .8 && s.Temperature > 0 && luck < Math.Clamp((s.Moisture - .17) * 3.2, 0, 1) * (1 - s.Sand) * (1 - .35 * s.Wood) ? ScatterKind.Grass : null;
        }
    }

    /// <summary>Height of a plant or width of a stone in metres. Large ones are rare.</summary>
    private static double SizeOf(ScatterKind kind, double t, in GroundSample s) => kind switch
    {
        ScatterKind.Broadleaf => 6 + 6 * t + 4 * s.Moisture, ScatterKind.Conifer => 7 + 9 * t, ScatterKind.Palm => 6 + 5 * t, ScatterKind.Boulder => .7 + .9 * t + 5.5 * Math.Pow(t, 14), ScatterKind.Shrub => .6 + 1.3 * t * t,
        ScatterKind.Stone => .10 + .22 * t + .7 * Math.Pow(t, 10), _ => .28 + .30 * t + .25 * s.Moisture,
    };
    private static double Square(double x) => x * x;
    private static double Unit(ulong h, int shift) => (h >> shift & 0xFFFF) / 65536.0;
    private static ulong Mix(ulong h) { h ^= h >> 30; h = unchecked(h * 0xBF58476D1CE4E5B9UL); h ^= h >> 27; h = unchecked(h * 0x94D049BB133111EBUL); return h ^ h >> 31; }

    /// <summary>Patches of a layer that reach within a distance of the eye, nearest parts of the cube faces first pruned.</summary>
    /// <param name="ground">Radius of the ground below the eye.</param>
    internal static void Near(ScatterLayer layer, double radius, double ground, in Vec3d eye, double reach, List<LodPatchId> result)
    {
        int depth = layer.Depth(radius); if (eye.Length - ground > reach) return; double along = Math.Sqrt(Math.Max(0, reach * reach - Square(Math.Max(0, eye.Length - ground)))) / ground; var up = eye.Normalized();
        for (int face = 0; face < 6; face++) Descend(new(face, 0, 0, 0), up, along, depth, result);
    }
    private static void Descend(in LodPatchId id, in Vec3d up, double along, int depth, List<LodPatchId> result)
    {
        // Half a diagonal of a cell on the cube is never longer than this seen from the centre.
        double span = Math.Min(Math.PI, 1.4143 / (1L << id.Depth)), away = Math.Acos(Math.Clamp(Vec3d.Dot(up, LodSphereGeometry.PatchCenterDirection(id)), -1, 1)); if (away - span > along) return;
        if (id.Depth == depth) { result.Add(id); return; }
        for (int i = 0; i < 4; i++) Descend(id.Child(i), up, along, depth, result);
    }
}

/// <summary>Shapes for <see cref="ScatterKind"/>, made from noise. One unit is the thing's size; +Y is up.</summary>
internal static class ScatterMeshes
{
    /// <summary>Position, normal, then shade (darker inside a crown), sway, material (0 stone, 1 bark, 2 leaf, 3 grass), and how frayed: leaves end where this passes 1.</summary>
    internal const int FloatsPerVertex = 10;
    internal readonly record struct Shape(int FirstIndex, int IndexCount, int BaseVertex);

    internal static (float[] Vertices, ushort[] Indices, Shape[] Near, Shape[] Far) Create()
    {
        var v = new List<float>(); var indices = new List<ushort>(); int kinds = ScatterPatchData.KindCount; var near = new Shape[kinds]; var far = new Shape[kinds];
        Shape Add(Action<Brush> draw) { int first = indices.Count, start = v.Count / FloatsPerVertex; draw(new(v, indices, start)); return new(first, indices.Count - first, start); }
        near[(int)ScatterKind.Broadleaf] = Add(b =>
        {
            b.Trunk(.028, .50, .02); b.Crown(new(0, .66f, 0), .20, .19, 0, 1, .55);
            b.Leaves(new(0, .68f, 0), .27, .24, 40, 1); b.Leaves(new(.17f, .56f, .08f), .17, .15, 16, 2); b.Leaves(new(-.15f, .58f, .13f), .17, .15, 16, 3); b.Leaves(new(-.03f, .57f, -.19f), .18, .15, 16, 4);
        });
        far[(int)ScatterKind.Broadleaf] = Add(b => b.Crown(new(0, .58f, 0), .36, .36, 0, 1));
        near[(int)ScatterKind.Conifer] = Add(b => { b.Trunk(.016, .25, .004); for (int i = 0; i < 8; i++) b.Skirt(.09 + i * .108, .24 - i * .006, .205 - i * .0225, 8, i); });
        far[(int)ScatterKind.Conifer] = Add(b => { b.Skirt(.08, .55, .19, 5, 0); b.Skirt(.42, .56, .12, 5, 1); });
        near[(int)ScatterKind.Palm] = Add(b => { b.Trunk(.022, .86, .06); for (int i = 0; i < 9; i++) b.Frond(new(.06f, .86f, 0), i * 2.4, .40, .10 + .10 * (i % 3), i); });
        far[(int)ScatterKind.Palm] = Add(b => { b.Trunk(.022, .86, .06, 3); for (int i = 0; i < 5; i++) b.Frond(new(.06f, .86f, 0), i * 1.26, .40, .16, i, 1); });
        near[(int)ScatterKind.Boulder] = near[(int)ScatterKind.Stone] = Add(b => b.Rock(2)); far[(int)ScatterKind.Boulder] = far[(int)ScatterKind.Stone] = Add(b => b.Rock(1));
        near[(int)ScatterKind.Shrub] = Add(b => { b.Crown(new(0, .30f, 0), .34, .28, 0, 5, .5); b.Leaves(new(0, .42f, 0), .46, .36, 22, 5, .30); b.Leaves(new(.34f, .26f, .1f), .30, .24, 9, 6, .28); }); far[(int)ScatterKind.Shrub] = Add(b => b.Crown(new(0, .38f, 0), .62, .46, 0, 5));
        near[(int)ScatterKind.Grass] = Add(b => { for (int i = 0; i < 11; i++) b.Blade(i, 2); }); far[(int)ScatterKind.Grass] = Add(b => { for (int i = 0; i < 6; i++) b.Blade(i, 1); });
        return ([.. v], [.. indices], near, far);
    }

    private sealed class Brush(List<float> vertices, List<ushort> indices, int start)
    {
        private int Count => vertices.Count / FloatsPerVertex - start;
        private ushort Point(Vector3 p, Vector3 n, double shade, double sway, double material, double fray = 0) { vertices.AddRange([p.X, p.Y, p.Z, n.X, n.Y, n.Z, (float)shade, (float)sway, (float)material, (float)fray]); return (ushort)(Count - 1); }
        private void Face(int a, int b, int c) { indices.Add((ushort)a); indices.Add((ushort)b); indices.Add((ushort)c); }
        private static double Hash(int i, int salt) { uint h = unchecked((uint)(i * 374761393 + salt * 668265263)); h = (h ^ h >> 13) * 1274126177; return ((h ^ h >> 16) & 0xFFFF) / 65536.0; }

        internal void Trunk(double radius, double height, double lean, int sides = 5)
        {
            int first = Count;
            for (int r = 0; r < 2; r++) for (int i = 0; i < sides; i++) { double a = i * 2 * Math.PI / sides; Vector3 n = new((float)Math.Cos(a), 0, (float)Math.Sin(a)); Point(n * (float)(radius * (r == 0 ? 1.25 : .6)) + new Vector3((float)(lean * r), (float)(r == 0 ? -.03 : height), 0), n, r == 0 ? .5 : .7, r * height * .4, 1); }
            for (int i = 0; i < sides; i++) { int a = first + i, b = first + (i + 1) % sides; Face(a, a + sides, b); Face(b, a + sides, b + sides); }
        }

        /// <summary>A lumpy ball of leaves, dark below and inside.</summary>
        internal void Crown(Vector3 centre, double wide, double tall, int detail, int salt, double dark = 1)
        {
            var (points, faces) = Ball(detail); int first = Count;
            for (int i = 0; i < points.Count; i++)
            { var d = points[i]; float bump = (float)(.84 + .34 * Hash(i, salt)); Vector3 p = centre + new Vector3(d.X * (float)wide, d.Y * (float)tall, d.Z * (float)wide) * bump; Point(p, Vector3.Normalize(new(d.X, d.Y * 1.1f + .15f, d.Z)), dark * Math.Clamp(.42 + .5 * p.Y + .25 * d.Y, .2, 1), p.Y * .6, 2, .35); }
            foreach (var (a, b, c) in faces) Face(first + a, first + b, first + c);
        }

        /// <summary>Sprays of leaves facing every way around a crown, lit as one round surface.</summary>
        internal void Leaves(Vector3 centre, double wide, double tall, int count, int salt, double size = .13)
        {
            for (int i = 0; i < count; i++)
            {
                double y = 1 - 1.75 * (i + .5) / count, r = Math.Sqrt(Math.Max(0, 1 - y * y)), a = i * 2.399963 + salt, deep = .78 + .34 * Hash(i, salt); Vector3 d = new((float)(r * Math.Cos(a)), (float)y, (float)(r * Math.Sin(a))), p = centre + new Vector3(d.X * (float)wide, d.Y * (float)tall, d.Z * (float)wide) * (float)deep;
                Vector3 facing = Vector3.Normalize(d * .8f + new Vector3((float)Hash(i, salt + 20) - .5f, (float)Hash(i, salt + 21) - .2f, (float)Hash(i, salt + 22) - .5f) * 1.3f), u = Vector3.Normalize(Vector3.Cross(facing, new((float)Hash(i, salt + 23) - .5f, (float)Hash(i, salt + 24) - .5f, .3f))), v = Vector3.Cross(facing, u); float half = (float)(size * (.75 + .5 * Hash(i, salt + 25)));
                double shade = Math.Clamp(.34 + .55 * deep * p.Y + .30 * d.Y, .22, 1); var n = Vector3.Normalize(d + new Vector3(0, .25f, 0)); int middle = Point(p + facing * (half * .22f), n, shade, p.Y * .7, 2);
                for (int k = 0; k < 6; k++) { double angle = k * Math.PI / 3; Point(p + (u * (float)Math.Cos(angle) + v * (float)Math.Sin(angle)) * half, n, shade * .92, p.Y * .7 + .1, 2, 1.15); }
                for (int k = 0; k < 6; k++) Face(middle, middle + 1 + k, middle + 1 + (k + 1) % 6);
            }
        }

        /// <summary>One tier of a conifer: a ragged cone with drooping tips.</summary>
        internal void Skirt(double foot, double height, double radius, int sides, int salt)
        {
            int first = Count; Point(new(0, (float)(foot + height), 0), Vector3.UnitY, .42, (foot + height) * .5, 2);
            for (int i = 0; i < sides * 2; i++)
            {
                double a = (i + salt * .5) * Math.PI / sides, r = radius * (i % 2 == 0 ? 1 : .66) * (.85 + .3 * Hash(i, salt)); Vector3 n = Vector3.Normalize(new((float)Math.Cos(a), .55f, (float)Math.Sin(a)));
                Point(new((float)(Math.Cos(a) * r), (float)(foot + (i % 2 == 0 ? -.02 : .03) * (1 + Hash(i, salt + 9))), (float)(Math.Sin(a) * r)), n, .55 + .3 * foot, foot * .5, 2, 1.05);
            }
            int centre = Point(new(0, (float)(foot + height * .22), 0), -Vector3.UnitY, .16, foot * .4, 2);
            for (int i = 0; i < sides * 2; i++) { int a = first + 1 + i, b = first + 1 + (i + 1) % (sides * 2); Face(first, b, a); Face(centre, a, b); }
        }

        internal void Frond(Vector3 root, double yaw, double length, double droop, int salt, int steps = 4)
        {
            Vector3 way = new((float)Math.Cos(yaw), 0, (float)Math.Sin(yaw)), side = new(-way.Z, 0, way.X); int first = Count; double lift = .10 + .10 * Hash(salt, 3);
            for (int i = 0; i <= steps; i++)
            {
                double t = i / (double)steps, w = .055 * Math.Sin(Math.PI * Math.Min(1, t * .86 + .12)); Vector3 p = root + way * (float)(length * t) + Vector3.UnitY * (float)(lift * t * 2 - (lift + droop) * 1.9 * t * t);
                Point(p - side * (float)w - Vector3.UnitY * (float)(w * .5), Vector3.Normalize(Vector3.UnitY - side * .4f), .65 + .3 * t, .5 + t * .5, 2, .95); Point(p, Vector3.UnitY, .9, .5 + t * .5, 2); Point(p + side * (float)w - Vector3.UnitY * (float)(w * .5), Vector3.Normalize(Vector3.UnitY + side * .4f), .65 + .3 * t, .5 + t * .5, 2, .95);
            }
            for (int i = 0; i < steps; i++) for (int s = 0; s < 2; s++) { int a = first + i * 3 + s, b = a + 3; Face(a, a + 1, b); Face(a + 1, b + 1, b); }
        }

        internal void Rock(int detail)
        {
            var (points, faces) = Ball(detail); var moved = new Vector3[points.Count]; var normals = new Vector3[points.Count];
            for (int i = 0; i < moved.Length; i++)
            {
                var d = points[i]; float r = .5f + .10f * MathF.Sin(d.X * 3.1f + d.Y * 1.7f) + .07f * MathF.Sin(d.Z * 4.3f - d.X * 2.2f + 1) + .05f * MathF.Sin(d.Y * 7.7f + d.Z * 5.1f);
                // Broken faces: flatten whatever sticks out past a few random planes.
                for (int k = 0; k < 7; k++) { var plane = Vector3.Normalize(new((float)Hash(k, 1) - .5f, (float)Hash(k, 2) - .35f, (float)Hash(k, 3) - .5f)); float over = Vector3.Dot(d, plane) * r - (.33f + .09f * (float)Hash(k, 4)); if (over > 0) r -= over * .85f; }
                moved[i] = new Vector3(d.X, d.Y * .78f, d.Z) * r + new Vector3(0, .26f, 0);
            }
            foreach (var (a, b, c) in faces) { var n = Vector3.Cross(moved[b] - moved[a], moved[c] - moved[a]); normals[a] += n; normals[b] += n; normals[c] += n; }
            int first = Count; for (int i = 0; i < moved.Length; i++) Point(moved[i], Vector3.Normalize(normals[i]), Math.Clamp(.55 + moved[i].Y, .3, 1), 0, 0); foreach (var (a, b, c) in faces) Face(first + a, first + b, first + c);
        }

        internal void Blade(int i, int steps)
        {
            double a = i * 2.4 + Hash(i, 1), reach = .12 + .55 * Hash(i, 2), lean = .15 + .5 * Hash(i, 3), height = .55 + .45 * Hash(i, 4), wide = .030 + .02 * Hash(i, 5); Vector3 way = new((float)Math.Cos(a), 0, (float)Math.Sin(a)), side = new(-way.Z, 0, way.X); Vector3 root = way * (float)reach * .6f; int first = Count; if (steps == 1) wide *= 2;
            for (int s = 0; s <= steps; s++)
            {
                double t = s / (double)steps; Vector3 p = root + way * (float)(lean * t * t) + Vector3.UnitY * (float)(height * t * (1 - .15 * t)), n = Vector3.Normalize(Vector3.UnitY + way * .35f); double w = wide * (1 - t * .85);
                Point(p - side * (float)w, n, .35 + .65 * t, t, 3); if (s < steps) Point(p + side * (float)w, n, .35 + .65 * t, t, 3);
            }
            for (int s = 0; s < steps; s++) { int k = first + s * 2; Face(k, k + 1, k + 2); if (s < steps - 1) Face(k + 1, k + 3, k + 2); }
        }

        /// <summary>Icosahedron split a number of times: 12, 42 or 162 points on the unit sphere.</summary>
        private static (List<Vector3> Points, List<(int A, int B, int C)> Faces) Ball(int detail)
        {
            float t = (1 + MathF.Sqrt(5)) / 2; var points = new List<Vector3>(); foreach (var p in new Vector3[] { new(-1, t, 0), new(1, t, 0), new(-1, -t, 0), new(1, -t, 0), new(0, -1, t), new(0, 1, t), new(0, -1, -t), new(0, 1, -t), new(t, 0, -1), new(t, 0, 1), new(-t, 0, -1), new(-t, 0, 1) }) points.Add(Vector3.Normalize(p));
            List<(int A, int B, int C)> faces = [(0, 11, 5), (0, 5, 1), (0, 1, 7), (0, 7, 10), (0, 10, 11), (1, 5, 9), (5, 11, 4), (11, 10, 2), (10, 7, 6), (7, 1, 8), (3, 9, 4), (3, 4, 2), (3, 2, 6), (3, 6, 8), (3, 8, 9), (4, 9, 5), (2, 4, 11), (6, 2, 10), (8, 6, 7), (9, 8, 1)];
            for (int d = 0; d < detail; d++)
            {
                var middles = new Dictionary<(int, int), int>(); int Middle(int a, int b) { var key = (Math.Min(a, b), Math.Max(a, b)); if (!middles.TryGetValue(key, out int m)) { middles[key] = m = points.Count; points.Add(Vector3.Normalize(points[a] + points[b])); } return m; }
                var finer = new List<(int, int, int)>(); foreach (var (a, b, c) in faces) { int ab = Middle(a, b), bc = Middle(b, c), ca = Middle(c, a); finer.Add((a, ab, ca)); finer.Add((b, bc, ab)); finer.Add((c, ca, bc)); finer.Add((ab, bc, ca)); }
                faces = finer;
            }
            return (points, faces);
        }
    }
}
