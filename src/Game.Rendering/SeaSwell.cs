using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;

namespace Game.Rendering;

/// <summary>Where a bit of the surface has gone from its place on a flat sea.</summary>
/// <param name="Shift">Metres, body axes: up and down, and to and fro with the wave.</param>
/// <param name="Slope">How steeply the water rises towards each side, body axes, along the surface.</param>
public readonly record struct SeaPoint(Vec3d Shift, Vec3d Slope);

/// <summary>
/// The waves of one sea at one moment. Picture and hulls ask the same object, so a craft rises on the wave that is drawn below it.
/// Nothing here is part of the simulation, for which a sea is flat.
/// </summary>
/// <remarks>
/// A sum of travelling waves, in four groups by length. The waves of a group fit a whole number of times into a square that itself fits
/// into 4096 m a whole number of times, so a place is known exactly however far from the middle of the world it lies. The phase of each
/// wave is worked out anew from the time in doubles, so nothing adds up and nothing ever starts over. Heights follow the spectrum of a
/// sea that the wind has blown over for long (Pierson and Moskowitz 1964), and the swell of a wind somewhere else.
/// </remarks>
public sealed class SeaSwell
{
    internal const int Groups = 4, Each = 48, Halvings = 9, Texels = 256;
    /// <summary>Metres after which every group has repeated a whole number of times.</summary>
    internal const double Home = 4096;
    /// <summary>How often the square of each group fits into <see cref="Home"/>: sides of 315, 67, 14 and 3 metres.</summary>
    internal static ReadOnlySpan<int> Repeats => [13, 61, 293, 1361];
    internal static double Period(int group) => Home / Repeats[group];
    /// <summary>The crests are drawn together this much more than the troughs are wide.</summary>
    internal const double Choppy = 1.25;
    /// <summary>Width of the seam between two of the six ways to lay the waves over a world, metres.</summary>
    internal const double Seam = 500;
    private const int Swells = 12;

    /// <summary>One wave: turns along both sides of its square, length of the wave number per metre, and the share of the spectrum it stands for.</summary>
    private readonly record struct Wave(int East, int North, double Number, double Start, double Band);
    private readonly Wave[] _waves = new Wave[Groups * Each];
    private readonly double[] _height = new double[Groups * Each], _phase = new double[Groups * Each], _rate = new double[Groups * Each], _kept = new double[Groups * Each * Halvings];
    private readonly Vector4[] _gusts = new Vector4[4]; private readonly double[] _gustRate = new double[4], _gustStart = new double[4];
    private readonly double _radius, _gravity; private readonly OceanAppearance _look;

    /// <param name="name">Of the world: two seas do not have the same waves.</param>
    /// <param name="radius">Of the surface of the sea, metres.</param>
    /// <param name="gravity">On that surface, m/s². It decides how fast waves run.</param>
    public SeaSwell(string name, OceanAppearance look, double radius, double gravity)
    {
        _look = look; _radius = radius; _gravity = Math.Max(.05, gravity); var random = new SplitMix64((ulong)SceneRenderer.StableHash(name) + 77); var taken = new HashSet<(int, int, int)>();
        double wind = random.NextInRange(-.6, .6), swell = wind + random.NextInRange(.5, 1.0);
        for (int g = 0; g < Groups; g++)
        {
            double side = Period(g), longest = g == 0 ? side / 3 : Period(g - 1) / Shortest(g - 1), shortest = side / Shortest(g), span = Math.Log(longest / shortest);
            int own = g == 0 ? Swells : 0;
            for (int i = 0; i < Each; i++)
            {
                bool far = i < own; double length = far ? random.NextInRange(42, 105) : longest * Math.Exp(-span * (i - own + random.NextInRange(0, 1)) / (Each - own));
                // Long waves run with the wind, short ones every which way.
                double spread = far ? .17 : .42 + .20 * g, way = (far ? swell : wind) + spread * Bell(ref random); int east, north;
                do { east = (int)Math.Round(side / length * Math.Cos(way)); north = (int)Math.Round(side / length * Math.Sin(way)); if (east == 0 && north == 0) east = 1; way += .05; length *= .998; } while (!taken.Add((g, east, north)));
                double number = 2 * Math.PI * Math.Sqrt(east * east + north * north) / side; int k = g * Each + i;
                _waves[k] = new(east, north, number, random.NextInRange(0, 2 * Math.PI), far ? 0 : span / (Each - own)); _rate[k] = Math.Sqrt(_gravity * number);
                for (int h = 0; h < Halvings; h++) { double blur = .6 * number * side / Texels * (1 << h); _kept[k * Halvings + h] = Math.Exp(-blur * blur); }
            }
        }
        // Calm and rough days: slow waves of wind strength some hundred kilometres long, which pass in hours to days.
        for (int i = 0; i < 4; i++)
        {
            Vec3d axis; do axis = new(random.NextInRange(-1, 1), random.NextInRange(-1, 1), random.NextInRange(-1, 1)); while (axis.Length is < .2 or > 1);
            _gusts[i] = new(CameraRelative.ToRenderDirection(axis.Normalized() * (5 + 4 * i)), 0); _gustRate[i] = 2 * Math.PI / (3600 * (31 - 6.5 * i)) * (i % 2 == 0 ? 1 : -1); _gustStart[i] = random.NextInRange(0, 2 * Math.PI);
        }
        Set(Vec3d.UnitZ, 0, 1);
    }
    /// <summary>How many of its shortest waves lie side by side in the square of a group.</summary>
    private static double Shortest(int group) => group == Groups - 1 ? 25 : 22;
    private static double Bell(ref SplitMix64 random) => Math.Clamp(random.NextInRange(-1, 1) + random.NextInRange(-1, 1) + random.NextInRange(-1, 1), -2.6, 2.6);

    /// <summary>Wind over the water where this was last asked about, m/s.</summary>
    public double Wind { get; private set; }
    /// <summary>Height of the larger waves from trough to crest, metres.</summary>
    public double Height { get; private set; }
    /// <summary>How far below a flat sea the deepest trough may go, metres.</summary>
    internal double Deepest => Height * 1.15 + .3;
    /// <summary>0 for a sea without waves that stand up, 1 for all of them.</summary>
    public double Strength { get; private set; }

    /// <summary>Chooses the moment, the place that weather is taken from, and how much of the waves is wanted.</summary>
    /// <param name="place">Unit direction, body axes.</param>
    /// <param name="pace">Seconds of game time between two pictures. A wave that turns over in little more than that would only flicker, and is left out.</param>
    public void Set(in Vec3d place, double time, double strength, double pace = 0)
    {
        double gust = 0; for (int i = 0; i < 4; i++) { double turn = (_gustRate[i] * time + _gustStart[i]) % (2 * Math.PI); _gusts[i].W = (float)turn; gust += Math.Sin(_gusts[i].X * place.X + _gusts[i].Y * place.Y + _gusts[i].Z * place.Z + turn); }
        Wind = WindOf(gust); Strength = strength; double energy = 0, lull = .75 + .25 * Math.Sin(_gustStart[0] + _gustRate[0] * time * .37), reach = _gravity / Math.Max(1e-3, Wind * Wind);
        for (int k = 0; k < _waves.Length; k++)
        {
            ref readonly var w = ref _waves[k]; double height;
            if (w.Band == 0) height = .25 * _look.Swell * lull * Math.Sqrt(2.0 / Swells);
            else { double over = reach / w.Number; height = Math.Sqrt(.0081 / (w.Number * w.Number) * Math.Exp(-.74 * over * over) * w.Band) * _look.Waves; }
            double haste = Math.Clamp((_rate[k] * pace - .9) / .9, 0, 1); height *= strength * (1 - haste); _height[k] = height; energy += height * height / 2; _phase[k] = (_rate[k] * time + w.Start) % (2 * Math.PI);
        }
        Height = 4 * Math.Sqrt(energy);
    }
    private double WindOf(double gust) => _look.Wind * (.30 + 1.45 * Math.Pow(.5 + .5 * Math.Clamp(gust / 2.6, -1, 1), 1.25));

    /// <summary>How much of the waves is left over shallow water: they lie down where it is not as deep as they are high.</summary>
    public double Shoal(double depth) => 1 - Math.Exp(-Math.Max(0, depth) / (1.2 + .9 * Height));
    /// <summary>Metres of water that waves are taken to have below them, where the sea may be frozen: none under ice, all of it where the air is some degrees too warm for that.</summary>
    public static double Thawed(double depth, double celsius, float? freezesBelow)
    {
        if (freezesBelow is not { } cold) return depth; double t = Math.Clamp((celsius - cold - 9) / 5, 0, 1); t *= t * (3 - 2 * t); return t >= 1 ? depth : t <= 0 ? -1 : Math.Min(depth, 9) * t;
    }

    // ---- what a hull asks ------------------------------------------------

    /// <summary>Which side of a cube a place is on, which way east and north run there, and the same of the next side with its share.</summary>
    internal static (Vec3d East, Vec3d North, Vec3d East2, Vec3d North2, double Second) Lay(in Vec3d d, double radius)
    {
        double x = Math.Abs(d.X), y = Math.Abs(d.Y), z = Math.Abs(d.Z); int most = x >= y && x >= z ? 0 : y >= z ? 1 : 2, next = most == 0 ? (y >= z ? 1 : 2) : most == 1 ? (x >= z ? 0 : 2) : (x >= y ? 0 : 1);
        double Of(int i) => i == 0 ? x : i == 1 ? y : z; var (e, n) = Axes(d, most); var (e2, n2) = Axes(d, next); double t = Math.Clamp(1 - (Of(most) - Of(next)) * radius / Seam, 0, 1); return (e, n, e2, n2, .5 * t * t * (3 - 2 * t));
    }
    private static (Vec3d, Vec3d) Axes(in Vec3d d, int axis)
    {
        double s = (axis == 0 ? d.X : axis == 1 ? d.Y : d.Z) < 0 ? -1 : 1; return axis switch { 0 => (new(0, 0, -s), Vec3d.UnitY), 1 => (Vec3d.UnitX, new(0, 0, -s)), _ => (new(s, 0, 0), Vec3d.UnitY) };
    }

    /// <summary>The surface at a place of the flat sea.</summary>
    /// <param name="place">Metres from the middle of the world, body axes.</param>
    /// <param name="width">Half the width of what lies there, metres. Waves much shorter than that do not lift it.</param>
    public SeaPoint At(in Vec3d place, double width)
    {
        Vec3d d = place.Normalized(), shift = Vec3d.Zero, slope = Vec3d.Zero; var (east, north, east2, north2, second) = Lay(d, _radius);
        Lie(east, north, 1 - second, place); if (second > 0) Lie(east2, north2, second, place); return new(shift, slope - d * Vec3d.Dot(slope, d));
        void Lie(in Vec3d e, in Vec3d n, double share, in Vec3d at)
        {
            double u = Vec3d.Dot(e, at) % Home, v = Vec3d.Dot(n, at) % Home, up = 0, se = 0, sn = 0, de = 0, dn = 0;
            for (int g = 0; g < 3; g++)
            {
                double side = Period(g), a = u / side, b = v / side; a -= Math.Floor(a); b -= Math.Floor(b);
                for (int i = 0; i < Each; i++)
                {
                    int k = g * Each + i; ref readonly var w = ref _waves[k]; double calm = w.Number * width, height = _height[k] * Math.Exp(-calm * calm / 6); if (height < 1e-5) continue;
                    var (sin, cos) = Math.SinCos(2 * Math.PI * (w.East * a + w.North * b) - _phase[k]); double turn = 2 * Math.PI / side, length = w.Number;
                    up += height * cos; se -= height * turn * w.East * sin; sn -= height * turn * w.North * sin; de -= Choppy * height * turn * w.East / length * sin; dn -= Choppy * height * turn * w.North / length * sin;
                }
            }
            Vec3d along = e * de + n * dn, over = Vec3d.Cross(e, n); shift += (d * up + along - over * (Vec3d.Dot(along, d) / Vec3d.Dot(over, d))) * share; slope += (e * se + n * sn) * share;
        }
    }

    // ---- what the graphics card asks --------------------------------------

    /// <summary>Per wave: turns along both sides of the square, height, phase.</summary>
    internal void Write(Span<Vector4> waves) { for (int k = 0; k < _waves.Length; k++) waves[k] = new(_waves[k].East, _waves[k].North, (float)_height[k], (float)_phase[k]); }
    /// <summary>Mean square of the slope that is left of each group after so many halvings of its texture.</summary>
    internal void WriteSeen(Span<Vector4> seen)
    {
        for (int h = 0; h < Halvings; h++)
        {
            Vector4 row = default; for (int g = 0; g < Groups; g++) { double sum = 0; for (int i = 0; i < Each; i++) { int k = g * Each + i; double s = _height[k] * _waves[k].Number; sum += s * s / 2 * _kept[k * Halvings + h]; } row[g] = (float)sum; }
            seen[h] = row;
        }
    }
    internal ReadOnlySpan<Vector4> Gusts => _gusts;
    /// <summary>After so many squares both a square and the same one turned (TURN in waves.glsl) have repeated a whole number of times.</summary>
    internal const int Round = 13;
    /// <summary>Where a place lies among the squares of each group, in sides of one, 0 to <see cref="Round"/>. One number per body axis.</summary>
    internal static void Origins(in Vec3d place, Span<Vector4> result)
    { for (int g = 0; g < Groups; g++) { double side = Period(g); static double Part(double x) => x - Math.Floor(x / Round) * Round; result[g] = new(CameraRelative.ToRenderDirection(new(Part(place.X / side), Part(place.Y / side), Part(place.Z / side))), 0); } }
}
