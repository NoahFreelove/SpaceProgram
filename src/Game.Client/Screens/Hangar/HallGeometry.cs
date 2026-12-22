using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Rendering;
using Game.Client.Visuals;
using Game.Rendering;

namespace Game.Client.Screens.Hangar;

/// <summary>Collects boxes, beams and quads into one mesh. Hall metres, counter-clockwise from outside.</summary>
internal sealed class HallMesh
{
    private readonly List<Vector3> _positions = [], _normals = []; private readonly List<Vector2> _uvs = []; private readonly List<uint> _indices = [];
    /// <summary>Metres covered by one repeat of a texture.</summary>
    internal float Tile { get; init; } = 1;
    internal bool IsEmpty => _indices.Count == 0;
    internal MeshData Build() => new([.. _positions], [.. _normals], [.. _uvs], [.. _indices]);

    internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => Quad(a, b, c, d, Vector2.Zero, new((b - a).Length() / Tile, (d - a).Length() / Tile));
    internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 uv0, Vector2 uv1)
    {
        var normal = Vector3.Normalize(Vector3.Cross(b - a, d - a)); uint first = (uint)_positions.Count;
        _positions.AddRange([a, b, c, d]); _normals.AddRange([normal, normal, normal, normal]);
        _uvs.AddRange([new(uv0.X, uv1.Y), uv1, new(uv1.X, uv0.Y), uv0]); _indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
    }

    internal void Box(float x0, float y0, float z0, float x1, float y1, float z1) =>
        Beam(new((x0 + x1) / 2, (y0 + y1) / 2, z0), new((x0 + x1) / 2, (y0 + y1) / 2, z1), x1 - x0, y1 - y0);

    /// <summary>A bar between two points. Width lies level where it can, height is at right angles to it.</summary>
    internal void Beam(Vector3 from, Vector3 to, float width, float height)
    {
        Vector3 along = Vector3.Normalize(to - from), side =
            Vector3.Normalize(Vector3.Cross(MathF.Abs(along.Y) > .99f ? Vector3.UnitZ : Vector3.UnitY, along)) * (width / 2), up =
            Vector3.Normalize(Vector3.Cross(along, side)) * (height / 2);
        Vector3 P(float s, float u, bool end) => (end ? to : from) + side * s + up * u;
        Quad(P(-1, -1, true), P(1, -1, true), P(1, 1, true), P(-1, 1, true)); Quad(P(1, -1, false), P(-1, -1, false), P(-1, 1, false), P(1, 1, false));
        Quad(P(1, -1, true), P(1, -1, false), P(1, 1, false), P(1, 1, true)); Quad(P(-1, -1, false), P(-1, -1, true), P(-1, 1, true), P(-1, 1, false));
        Quad(P(-1, 1, true), P(1, 1, true), P(1, 1, false), P(-1, 1, false)); Quad(P(-1, -1, false), P(1, -1, false), P(1, -1, true), P(-1, -1, true));
    }

    /// <summary>Four chords joined by a zigzag, like any gantry.</summary>
    internal void Truss(Vector3 from, Vector3 to, float size, float bar)
    {
        Vector3 along = Vector3.Normalize(to - from), side =
            Vector3.Normalize(Vector3.Cross(MathF.Abs(along.Y) > .99f ? Vector3.UnitZ : Vector3.UnitY, along)) * (size / 2), up =
            Vector3.Normalize(Vector3.Cross(along, side)) * (size / 2);
        Vector3[] corners = [side + up, side - up, -side - up, -side + up];
        float length = Vector3.Distance(from, to); int bays = Math.Max(1, (int)MathF.Round(length / (size * 1.25f)));
        for (int i = 0; i < 4; i++)
        {
            Beam(from + corners[i], to + corners[i], bar, bar); var next = corners[(i + 1) % 4];
            for (int b = 0; b < bays; b++)
            {
                Vector3 a = from + along * (length * b / bays), c = from + along * (length * (b + 1) / bays); bool flip = (b & 1) == 0;
                Beam(a + (flip ? corners[i] : next), c + (flip ? next : corners[i]), bar * .6f, bar * .6f);
            }
        }
    }

    /// <summary>Turned solid about a vertical axis: pairs of height and radius from the bottom up.</summary>
    internal void Lathe(Vector3 foot, ReadOnlySpan<(float Y, float R)> profile, int segments = 24)
    {
        for (int row = 0; row + 1 < profile.Length; row++)
            for (int i = 0; i < segments; i++)
            {
                float a = MathF.Tau * i / segments, b = MathF.Tau * (i + 1) / segments; var (y0, r0) = profile[row]; var (y1, r1) = profile[row + 1];
                Vector3 P(float angle, float y, float r) => foot + new Vector3(MathF.Cos(angle) * r, y, MathF.Sin(angle) * r);
                var normalAt = Vector2.Normalize(new Vector2(y1 - y0, r0 - r1));
                Vector3 N(float angle) => new(MathF.Cos(angle) * normalAt.X, normalAt.Y, MathF.Sin(angle) * normalAt.X);
                uint first = (uint)_positions.Count; _positions.AddRange([P(a, y0, r0), P(a, y1, r1), P(b, y1, r1), P(b, y0, r0)]);
                _normals.AddRange([N(a), N(a), N(b), N(b)]);
                _uvs.AddRange([new(0, 1), new(0, 0), new(1, 0), new(1, 1)]);
                if (r1 > 0) _indices.AddRange([first, first + 1, first + 2]);
                if (r0 > 0) _indices.AddRange([first, first + 2, first + 3]);
            }
    }
}

/// <summary>Which wall a piece stands against; it is left out when the camera has backed through that wall.</summary>
internal enum HallSide { Everywhere, Left, Right, Front, Back }
internal sealed record HallPiece(MeshData Mesh, SurfaceMaterial Material, HallSide Side = HallSide.Everywhere, string? Texture = null);

/// <summary>The inside of the assembly building that stands at every launch site: white and navy cladding, orange
/// steelwork and one very tall door.</summary>
/// <remarks>Sizes follow the exterior in SitePlan.AssemblyBuilding. The build stand is at the origin and the door is in the
/// -Z wall, looking out at the pad. Walls face inwards only, so a camera that has backed out of the building sees in.</remarks>
internal static class HallGeometry
{
    internal const float HalfWidth = 35.5f, Front = -30, Back = 45, Height = 86, DoorHalfWidth = 13.5f, DoorHeight = 73;
    private const float Bay = 10.5f;

    private static Vector4 C(float r, float g, float b) => new(r, g, b, 1);
    private static readonly SurfaceMaterial
        Floor = new(C(1, 1, 1)) { Roughness = .55f }, Cladding = new(C(1, 1, 1)) { Roughness = .75f }, Steel = SiteFinishes.Orange, Navy = SiteFinishes.Navy,
        Rail = SiteFinishes.YellowPaint, Grating = new(C(.12f, .125f, .13f)) { Roughness = .7f }, Leaf = new(C(.46f, .475f, .485f)) { Roughness = .6f },
        Lamp = new(C(.9f, .9f, .85f)) { Roughness = .4f, Emissive = new(4.6f, 3.9f, 2.9f), CastsShadow = false },
        Apron = new(C(.40f, .39f, .37f)) { Finish = SurfaceFinish.Concrete, Roughness = .92f }, Dark = new(C(.05f, .053f, .06f)) { Roughness = .6f };

    /// <summary>Work lights on the gantries: where they hang, for the lamps' real light.</summary>
    internal static readonly Vector3[] WorkLights = [new(-26, 11, 14), new(26, 11, 14), new(-26, 32, 14), new(26, 32, 14), new(-26, 54, 14),
        new(26, 54, 14), new(0, 14, 36), new(0, 44, 36)];
    private static readonly float[] Decks = [9.5f, 20, 30.5f, 41, 51.5f, 62];

    internal static IEnumerable<HallPiece> Create()
    {
        yield return Piece(m => m.Quad(new(-HalfWidth, 0, Back), new(HalfWidth, 0, Back), new(HalfWidth, 0, Front), new(-HalfWidth, 0, Front)), Floor,
            texture: "floor", tile: 10);
        yield return Piece(m => m.Quad(new(-9, .012f, 9), new(9, .012f, 9), new(9, .012f, -9), new(-9, .012f, -9), Vector2.Zero, Vector2.One),
            Floor with { CastsShadow = false }, texture: "stand");
        yield return Piece(m =>
        {
            m.Quad(new(-60, -.02f, Front), new(60, -.02f, Front), new(60, -.02f, -170), new(-60, -.02f, -170));
            m.Quad(new(60, -.02f, -170), new(-60, -.02f, -170), new(-60, -6, -170), new(60, -6, -170));
        }, Apron with { CastsShadow = false });
        yield return Piece(Walls, Cladding, texture: "cladding", tile: CladdingWidth); yield return Piece(DoorWall, Cladding, texture: "door-wall");
        yield return Piece(Ceiling, SiteFinishes.Wall);
        yield return Piece(DoorLeaves, Leaf, HallSide.Front); yield return Piece(DoorTrim, Navy, HallSide.Front);
        foreach (var side in new[] { HallSide.Left, HallSide.Right, HallSide.Back })
        {
            var (frame, decks, rails, lamps) = (new HallMesh(), new HallMesh(), new HallMesh(), new HallMesh()); Side(side, frame, decks, rails, lamps);
            yield return new(frame.Build(), Steel, side); yield return new(decks.Build(), Grating, side); yield return new(rails.Build(), Rail, side);
            yield return new(lamps.Build(), Lamp, side);
        }
        yield return Piece(Roof, Steel); yield return Piece(RoofLamps, Lamp); yield return Piece(Crane, Rail);
        yield return Piece(Clutter, Navy); yield return Piece(Barriers, Rail);
    }

    private static HallPiece Piece(Action<HallMesh> build, SurfaceMaterial material, HallSide side = HallSide.Everywhere, string? texture = null,
        float tile = 1)
    { var mesh = new HallMesh { Tile = tile }; build(mesh); return new(mesh.Build(), material, side, texture); }

    /// <summary>Width of the wall covered by one repeat of the cladding, which runs once from floor to roof.</summary>
    private const float CladdingWidth = 12;
    private static void Walls(HallMesh m)
    {
        const float w = HalfWidth; float across = 2 * w / CladdingWidth, along = (Back - Front) / CladdingWidth; var one = Vector2.One;
        m.Quad(new(-w, 0, Back), new(-w, 0, Front), new(-w, Height, Front), new(-w, Height, Back), Vector2.Zero, one with { X = along });
        m.Quad(new(w, 0, Front), new(w, 0, Back), new(w, Height, Back), new(w, Height, Front), Vector2.Zero, one with { X = along });
        m.Quad(new(w, 0, Back), new(-w, 0, Back), new(-w, Height, Back), new(w, Height, Back), Vector2.Zero, one with { X = across });
    }
    private static void Ceiling(HallMesh m) => m.Quad(new(-HalfWidth, Height, Front), new(HalfWidth, Height, Front), new(HalfWidth, Height, Back),
        new(-HalfWidth, Height, Back));
    private static void DoorWall(HallMesh m)
    {
        const float w = HalfWidth, d = DoorHalfWidth; float U(float x) => (x + w) / (2 * w);
        void Panel(float x0, float x1, float y0) => m.Quad(new(x0, y0, Front), new(x1, y0, Front), new(x1, Height, Front), new(x0, Height, Front),
            new(U(x0), 0), new(U(x1), 1 - y0 / Height));
        Panel(-w, -d, 0); Panel(d, w, 0); Panel(-d, d, DoorHeight);
    }

    /// <summary>Two stacks of telescoping leaves, slid open, with stiffening ribs like the outside.</summary>
    private static void DoorLeaves(HallMesh m)
    {
        for (int side = -1; side <= 1; side += 2)
            for (int i = 0; i < 3; i++)
            {
                float a = side * (DoorHalfWidth + .2f + i * .55f), b = side * (DoorHalfWidth + 10.5f), x0 = Math.Min(a, b), x1 = Math.Max(a, b), z =
                    Front + .7f + i * .75f;
                m.Box(x0, .1f, z, x1, DoorHeight - .5f, z + .5f); if (i < 2) continue;
                for (float y = 1; y < DoorHeight - 3; y += 6) m.Box(x0, y, z + .5f, x1, y + .45f, z + .78f);
                for (int k = 0; k <= 4; k++)
                {
                    float x = x0 + .2f + (x1 - x0 - .4f) * k / 4; m.Box(x - .16f, .1f, z + .5f, x + .16f, DoorHeight - .5f, z + .7f);
                }
            }
        m.Box(-DoorHalfWidth - 11, DoorHeight - .5f, Front + .2f, DoorHalfWidth + 11, DoorHeight + 2.4f, Front + 3.2f);
    }
    private static void DoorTrim(HallMesh m)
    {
        for (int side = -1; side <= 1; side += 2)
        {
            float x = side * (DoorHalfWidth - .95f); m.Box(x - .22f, 0, Front + 2.1f, x + .22f, DoorHeight - .5f, Front + 2.8f);
        }
        m.Box(-DoorHalfWidth - 11, DoorHeight + 2.4f, Front + .2f, DoorHalfWidth + 11, DoorHeight + 2.9f, Front + 3.3f);
    }

    private static void Side(HallSide side, HallMesh frame, HallMesh decks, HallMesh rails, HallMesh lamps)
    {
        // Everything is described along one wall, then turned to face the right way.
        float length = side == HallSide.Back ? 2 * HalfWidth : Back - Front, from = side == HallSide.Back ? -HalfWidth : Front;
        int bays = (int)MathF.Round(length / Bay);
        float step = length / bays;
        Vector3 At(float along, float y, float off) => side switch { HallSide.Left => new(-HalfWidth + off, y, along), HallSide.Right =>
            new(HalfWidth - off, y, along), _ => new(along, y, Back - off) };
        void Bar(HallMesh m, float a0, float y0, float o0, float a1, float y1, float o1)
        {
            Vector3 p = At(a0, y0, o0), q = At(a1, y1, o1);
            m.Box(Math.Min(p.X, q.X), Math.Min(p.Y, q.Y), Math.Min(p.Z, q.Z), Math.Max(p.X, q.X), Math.Max(p.Y, q.Y), Math.Max(p.Z, q.Z));
        }
        const float depth = 4.2f;
        for (int i = 0; i <= bays; i++)
        {
            float a = from + step * i; Bar(frame, a - .3f, 0, .05f, a + .3f, Height, 1.1f);
            if (i == bays) break;
            foreach (float y in Decks) frame.Beam(At(a, y - 9, .55f), At(a + step, y - .6f, .55f), .22f, .22f);
        }
        foreach (float y in Decks)
        {
            Bar(frame, from, y - .55f, .1f, from + length, y - .12f, .5f); Bar(frame, from, y - .5f, depth - .3f, from + length, y - .1f, depth);
            Bar(decks, from, y - .1f, .1f, from + length, y, depth);
            for (int rail = 1; rail <= 2; rail++) Bar(rails, from, y + rail * .55f - .03f, depth - .09f, from + length, y + rail * .55f + .03f, depth - .03f);
            Bar(rails, from, y - .42f, depth, from + length, y - .16f, depth + .03f);
            for (float a = from + 1.3f; a < from + length; a += step / 4) Bar(rails, a - .03f, y, depth - .09f, a + .03f, y + 1.13f, depth - .03f);
            for (int i = 0; i < bays; i++)
            {
                float a = from + step * (i + .5f); Bar(lamps, a - 1.5f, y - .32f, depth * .55f, a + 1.5f, y - .22f, depth * .55f + .3f);
            }
        }
        // Stairs between the decks, one bay in from the corner.
        for (int i = 0; i < Decks.Length; i++)
        {
            float low = i == 0 ? 0 : Decks[i - 1], high = Decks[i], a0 = from + step * (1 + (i & 1)), a1 = from + step * (2 - (i & 1));
            for (float off = 1.6f; off < 3; off += 1.1f) rails.Beam(At(a0, low, off), At(a1, high, off), .08f, .3f);
        }
    }

    private static void Roof(HallMesh m)
    {
        for (float z = Front + 5; z < Back; z += Bay) m.Truss(new(-HalfWidth, Height - 2.2f, z), new(HalfWidth, Height - 2.2f, z), 2.8f, .3f);
        for (int side = -1; side <= 1; side += 2) m.Box(side * 30 - .5f, CraneHeight - .6f, Front, side * 30 + .5f, CraneHeight + .8f, Back);
    }
    private static void RoofLamps(HallMesh m)
    {
        for (float x = -24; x <= 24; x += 9.6f)
            for (float z = Front + 9; z < Back - 4; z += Bay) m.Box(x - .5f, Height - 4.4f, z, x + .5f, Height - 4.2f, z + 5);
    }

    /// <summary>Height at which the hoist's cables leave the bridge crane.</summary>
    internal const float CraneHeight = 77;
    private static void Crane(HallMesh m)
    {
        const float y = CraneHeight + .8f, reach = 30;
        for (int side = -1; side <= 1; side += 2)
        {
            m.Box(-reach, y, side * 1.6f - .5f, reach, y + 2.2f, side * 1.6f + .5f); m.Box(side * reach - .8f, y, -3.2f, side * reach + .8f, y + 1, 3.2f);
        }
        m.Box(-2.1f, y + .8f, -2.4f, 2.1f, y + 3.4f, 2.4f); m.Box(-.7f, CraneHeight, -.7f, .7f, y + .8f, .7f);
    }

    /// <summary>Cradles under the stock that lies along the walls, tool cabinets and a workbench.</summary>
    private static void Clutter(HallMesh m)
    {
        foreach (var (x, z, r) in new[] { (-29f, 11f, 2.5f), (-29f, 17f, 2.5f), (27f, 32.5f, 1.875f), (27f, 37f, 1.875f) })
        {
            m.Box(x - r - .4f, 0, z - .25f, x + r + .4f, .5f, z + .25f);
            for (int side = -1; side <= 1; side += 2) m.Beam(new(x + side * (r + .2f), .3f, z), new(x + side * r * .82f, r * .55f + .6f, z), .5f, .35f);
        }
        foreach (var (x, z, w, h, d) in new[] { (-17.5f, -26f, 5f, 1.05f, 1.1f), (-13.2f, 33.5f, 5f, 1.05f, 1.1f), (17.2f, 25f, .8f, 1.9f, 4.8f),
            (-30f, 26f, .8f, 1.9f, 3.6f) })
            m.Box(x - w / 2, 0, z - d / 2, x + w / 2, h, z + d / 2);
    }
    private static void Barriers(HallMesh m)
    {
        for (int i = 0; i < 16; i++)
        {
            // Open towards the default view.
            float a = MathF.Tau * i / 16, b = MathF.Tau * (i + 1) / 16; if (i is >= 1 and <= 6) continue;
            Vector3 p = new(MathF.Cos(a) * 11.5f, 0, MathF.Sin(a) * 11.5f), q = new(MathF.Cos(b) * 11.5f, 0, MathF.Sin(b) * 11.5f);
            m.Beam(p, p + Vector3.UnitY * 1.1f, .07f, .07f); m.Beam(q, q + Vector3.UnitY * 1.1f, .07f, .07f);
            m.Beam(p + Vector3.UnitY * 1.07f, q + Vector3.UnitY * 1.07f, .06f, .06f);
            m.Beam(p + Vector3.UnitY * .55f, q + Vector3.UnitY * .55f, .05f, .05f);
        }
    }

    /// <summary>Someone to stand next to the rocket, 1.8 m tall in a hard hat. The surest height scale there is.</summary>
    internal static IEnumerable<HallPiece> Engineer()
    {
        yield return Piece(m =>
        {
            foreach (int side in new[] { -1, 1 })
            {
                m.Lathe(new(side * .1f, .06f, 0), [(0, 0), (0, .085f), (.42f, .075f), (.84f, .095f), (.86f, 0)], 12);
                m.Beam(new(side * .25f, 1.42f, .01f), new(side * .3f, 1.12f, .05f), .1f, .1f);
                m.Beam(new(side * .3f, 1.12f, .05f), new(side * .12f, 1.08f, .27f), .085f, .085f);
            }
        }, new(C(.055f, .09f, .17f)) { Roughness = .9f });
        yield return Piece(m => m.Lathe(new(0, .86f, 0), [(0, 0), (0, .17f), (.2f, .165f), (.5f, .215f), (.6f, .19f), (.66f, .07f), (.7f, .065f)],
            14), new(C(.82f, .30f, .03f)) { Roughness = .8f });
        yield return Piece(m => m.Lathe(new(0, 1.55f, 0), [(0, 0), (.02f, .06f), (.08f, .098f), (.15f, .1f), (.2f, .07f)], 14),
            new(C(.42f, .24f, .15f)) { Roughness = .8f });
        yield return Piece(m =>
        {
            m.Lathe(new(0, 1.69f, 0), [(0, 0), (0, .15f), (.015f, .15f), (.02f, .118f), (.08f, .098f), (.125f, .04f), (.13f, 0)], 16);
            m.Box(-.19f, 1.1f, .2f, .19f, 1.115f, .42f);
        }, new(C(.85f, .85f, .82f)) { Roughness = .4f });
        yield return Piece(m => { foreach (int side in new[] { -1, 1 }) m.Box(side * .1f - .055f, 0, -.09f, side * .1f + .055f, .08f, .2f); }, Dark);
    }

    // ---- painted floors ----------------------------------------------------

    internal static TextureData Texture(string name) => name switch
    { "stand" => Paint(1024, 18, Stand), "cladding" => Sheeting(CladdingWidth, 256, false), "door-wall" => Sheeting(2 * HalfWidth, 1024, true), _ =>
        Paint(1024, 10, Grid) };

    /// <summary>White corrugated sheeting over a navy base with the programme's orange line, as on the outside.</summary>
    private static TextureData Sheeting(double width, int pixels, bool lettered)
    {
        Vector3 white = new(.60f, .605f, .595f), navy = new(.022f, .06f, .145f), orange = new(.78f, .24f, .035f);
        var c = new SkinCanvas(width, Height, pixels, 1024, white);
        for (double x = 0; x < width - .1; x += .75) c.Rect(x, 0, x + .24, Height, Vector3.Zero, .10);
        for (double y = 10; y < Height; y += 7.9) c.Rect(0, y, width, y + .24, new(.12f), .4);
        c.Rect(0, 0, width, 5.4, navy); c.Rect(0, 5.4, width, 6.1, orange); c.Rect(0, Height - 6, width, Height, navy, .9);
        if (lettered) { c.Emblem(5.9, 54, 4.6, navy, new(.8f), orange); c.Text("MERIDIAN", width - 7.4, 42, 5, navy, .17, vertical: true); }
        c.Weather(.14, 91, .8); return c.Build();
    }

    /// <summary>Colours are linear in, stored the way the mesh shader expects.</summary>
    private static TextureData Paint(int size, float metres, Func<float, float, float, Vector3> color)
    {
        var pixels = new byte[size * size * 4]; float step = metres / size;
        System.Threading.Tasks.Parallel.For(0, size, y =>
        {
            for (int x = 0; x < size; x++)
            {
                var c = color((x + .5f) * step - metres / 2, (y + .5f) * step - metres / 2, step); int i = (y * size + x) * 4;
                byte B(float v) => (byte)Math.Clamp(MathF.Pow(Math.Clamp(v, 0, 1), 1 / 2.2f) * 255 + .5f, 0, 255);
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (B(c.X), B(c.Y), B(c.Z), 255);
            }
        });
        return new(size, size, pixels);
    }
    private static readonly Vector3 Slab = new(.215f, .222f, .225f), White = new(.62f, .62f, .60f), Amber = new(.62f, .33f, .035f), Blue =
        new(.05f, .10f, .19f);
    /// <summary>Coverage of a painted line of some width whose middle is <paramref name="distance"/> away.</summary>
    private static float Line(float distance, float width, float pixel) => Math.Clamp((width / 2 - MathF.Abs(distance)) / pixel + .5f, 0, 1);
    private static float Wrapped(float v, float period) => v - period * MathF.Round(v / period);
    private static float Stain(float x, float y)
    {
        // Sums of sines that repeat every ten metres, so tiles join without a seam.
        const float k = MathF.Tau / 10;
        return .5f * MathF.Sin(k * (x * 2 + 1.7f * MathF.Sin(k * y * 3))) * MathF.Sin(k * (y * 3 + 1.1f * MathF.Sin(k * x)))
            + .3f * MathF.Sin(k * (x * 7 + 2 * MathF.Sin(k * y * 4))) * MathF.Sin(k * y * 6);
    }

    private static Vector3 Grid(float x, float y, float pixel)
    {
        var c = Slab * (1 + .10f * Stain(x, y));
        float fine = Math.Max(Line(Wrapped(x, 1), .022f, pixel), Line(Wrapped(y, 1), .022f, pixel)), broad = Math
            .Max(Line(Wrapped(x - 5, 10), .09f, pixel), Line(Wrapped(y - 5, 10), .09f, pixel));
        float joint = Math.Max(Line(Wrapped(x, 5), .03f, pixel), Line(Wrapped(y, 5), .03f, pixel)); c = Vector3.Lerp(c, c * 1.9f, fine * .55f);
        c = Vector3.Lerp(c, new(.06f), joint * .5f);
        return Vector3.Lerp(c, White * .8f, broad * .75f);
    }
    private static Vector3 Stand(float x, float y, float pixel)
    {
        float r = MathF.Sqrt(x * x + y * y), degrees = MathF.Atan2(y, x) * 180 / MathF.PI; var c = Grid(x, y, pixel); if (r > 8.8f) return c;
        // A steel turntable: dark plate, amber rim, a tick every five degrees and a cross for the centre line.
        var plate = Blue * (1 + .12f * Stain(x * 1.3f, y)) + new Vector3(.012f); c = Vector3.Lerp(c, plate, Math.Clamp((8.4f - r) / pixel, 0, 1));
        c = Vector3.Lerp(c, Amber, Line(r - 8.4f, .22f, pixel)); c = Vector3.Lerp(c, White * .7f, Line(r - 7.6f, .05f, pixel) * .8f);
        float tick = Line(Wrapped(degrees, 5) * r * MathF.PI / 180, .05f, pixel), major = Line(Wrapped(degrees, 45) * r * MathF.PI / 180, .1f, pixel);
        if (r is > 7.6f and < 7.95f) c = Vector3.Lerp(c, White * .7f, tick * .8f);
        if (r is > 6.9f and < 8.1f) c = Vector3.Lerp(c, White, major);
        foreach (float ring in stackalloc[] { 2.5f, 5 }) c = Vector3.Lerp(c, White * .55f, Line(r - ring, .035f, pixel) * .6f);
        if (r < 6.9f) c = Vector3.Lerp(c, White * .5f, Math.Max(Line(x, .03f, pixel), Line(y, .03f, pixel)) * .45f); return c;
    }
}
