using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Optional geology for a <see cref="TerrainModel"/>. Every section is optional and
/// every horizontal size is a length in metres along the datum sphere. A model with a
/// shape ignores <see cref="TerrainModel.FeatureScale"/> and <see cref="TerrainModel.Octaves"/>;
/// its seed and hard amplitude bound keep their meaning.
/// </summary>
/// <remarks>Evaluation order: continents and landforms, mountains, canyons, terraces, large
/// craters, lava flooding, hills, dunes, cracks, polar caps, small craters, amplitude bound,
/// plateaus. See docs/WORLD-AUTHORING.md.</remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TerrainShape
{
    private TerrainEvaluator? _evaluator;

    /// <summary>Datum radius the lengths refer to. The system loader fills in the body's radius.</summary>
    public double ReferenceRadius { get; init; }
    /// <summary>Bends every large feature so coasts and ranges meander. Null leaves them straight.</summary>
    public WarpShape? Warp { get; init; }
    public ContinentShape? Continents { get; init; }
    public Landform[]? Landforms { get; init; }
    public MountainShape? Mountains { get; init; }
    public CanyonShape? Canyons { get; init; }
    public TerraceShape? Terraces { get; init; }
    public CraterShape? Craters { get; init; }
    public FloodShape? Flood { get; init; }
    public HillShape? Hills { get; init; }
    public DuneShape? Dunes { get; init; }
    public CrackShape? Cracks { get; init; }
    public PolarCapShape? PolarCaps { get; init; }
    public Plateau[]? Plateaus { get; init; }

    internal TerrainEvaluator Evaluator(int seed, double amplitude)
    {
        // A `with` copy also copies this cache, so the owner is part of the key.
        var cached = _evaluator;
        if (cached is not null && ReferenceEquals(cached.Shape, this) && cached.Seed == seed && cached.Amplitude == amplitude) return cached;
        return _evaluator = new(this, seed, amplitude);
    }

    /// <summary>Same data, compared by value; the arrays make member-wise equality useless.</summary>
    public bool Equals(TerrainShape? other) => ReferenceEquals(this, other) ||
        other is not null && JsonSerializer.Serialize(this) == JsonSerializer.Serialize(other);
    public override int GetHashCode() => HashCode.Combine(ReferenceRadius, Landforms?.Length, Plateaus?.Length, Hills, Craters, Mountains);

    /// <summary>Every rule this shape breaks, or an empty list.</summary>
    internal IReadOnlyList<string> Problems(double amplitude)
    {
        var problems = new List<string>();
        double r = ReferenceRadius;
        void Require(bool ok, string message) { if (!ok) problems.Add(message); }
        void Length(double value, string name) => Require(double.IsFinite(value) && value > 0 && value <= Math.PI * Math.Max(r, 0), $"{name} {value} m must be > 0 and at most half way round the body");
        void Height(double value, string name) => Require(double.IsFinite(value) && Math.Abs(value) <= 4 * amplitude, $"{name} {value} m must be finite and comparable with the amplitude {amplitude} m");
        void Fraction(double value, string name) => Require(double.IsFinite(value) && value is >= 0 and <= 1, $"{name} {value} must be in [0, 1]");
        Require(double.IsFinite(r) && r > 0, $"referenceRadius {r} m must be finite and > 0");
        if (problems.Count > 0) return problems;
        // The finest lattice coordinate is radius/scale; the hash wraps at 2^32 but the noise
        // keeps full precision only while the fractional part has bits to spare.
        void Fine(double smallest, string name) => Require(double.IsFinite(smallest) && smallest >= .25 && r / smallest < 1e9, $"{name} {smallest} m is too fine for this body");
        if (Warp is { } w) { Length(w.ScaleMeters, "warp.scaleMeters"); Require(double.IsFinite(w.AmountMeters) && w.AmountMeters >= 0 && w.AmountMeters <= w.ScaleMeters, "warp.amountMeters must be between 0 and warp.scaleMeters"); }
        if (Continents is { } c)
        {
            Length(c.ScaleMeters, "continents.scaleMeters"); Require(c.Octaves is >= 1 and <= 16, $"continents.octaves {c.Octaves} must be in [1, 16]"); Require(c.Gain is >= .3 and <= .8, $"continents.gain {c.Gain} must be in [0.3, 0.8]");
            var p = c.Profile;
            if (p is not { Length: >= 2 and <= 32 } || p.Any(k => k is not { Length: 2 } || !double.IsFinite(k[0]) || !double.IsFinite(k[1])))
                problems.Add("continents.profile needs 2 to 32 [value, height] pairs");
            else
            {
                for (int i = 1; i < p.Length; i++) Require(p[i][0] > p[i - 1][0], "continents.profile values must increase");
                foreach (var k in p) Height(k[1], "continents.profile height");
            }
        }
        foreach (var (f, i) in (Landforms ?? []).Select((f, i) => (f, i)))
        {
            if (f is null) { problems.Add($"landforms[{i}] is null"); continue; }
            Direction(f.Direction, $"landforms[{i}].direction"); Length(f.RadiusMeters, $"landforms[{i}].radiusMeters");
            Require(Enum.IsDefined(f.Kind), $"landforms[{i}].kind is unknown");
            if (f.Kind is LandformKind.Bias or LandformKind.Range) Require(double.IsFinite(f.Height) && Math.Abs(f.Height) <= 4, $"landforms[{i}].height is a dimensionless strength in [-4, 4]");
            else Height(f.Height, $"landforms[{i}].height");
        }
        Require((Landforms?.Length ?? 0) <= 64, "at most 64 landforms");
        if (Mountains is { } m) { Length(m.BeltScaleMeters, "mountains.beltScaleMeters"); Length(m.ScaleMeters, "mountains.scaleMeters"); Fine(m.SmallestMeters, "mountains.smallestMeters"); Fraction(m.Coverage, "mountains.coverage"); Height(m.HeightMeters, "mountains.heightMeters"); }
        if (Canyons is { } y) { Length(y.ScaleMeters, "canyons.scaleMeters"); Length(y.WidthMeters, "canyons.widthMeters"); Height(y.DepthMeters, "canyons.depthMeters"); Fraction(y.Coverage, "canyons.coverage"); }
        if (Terraces is { } t) { Require(double.IsFinite(t.StepMeters) && t.StepMeters > 0, "terraces.stepMeters must be > 0"); Require(t.RiserFraction is > .01 and <= 1, "terraces.riserFraction must be in (0.01, 1]"); Fraction(t.Strength, "terraces.strength"); }
        if (Craters is { } k2)
        {
            Fine(k2.SmallestMeters, "craters.smallestMeters");
            Require(double.IsFinite(k2.LargestMeters) && k2.LargestMeters >= k2.SmallestMeters && k2.LargestMeters <= .06 * r, $"craters.largestMeters {k2.LargestMeters} m must be at least smallestMeters and at most 6% of the radius; use a basin landform for more");
            Require(k2.Density is > 0 and <= 2, "craters.density must be in (0, 2]"); Require(k2.DepthRatio is > 0 and <= .3, "craters.depthRatio must be in (0, 0.3]"); Fraction(k2.FloodedDensity, "craters.floodedDensity");
        }
        if (Flood is { } l) { Height(l.LevelMeters, "flood.levelMeters"); Require(double.IsFinite(l.ShoreMeters) && l.ShoreMeters > 0, "flood.shoreMeters must be > 0"); }
        if (Hills is { } h) { Length(h.ScaleMeters, "hills.scaleMeters"); Fine(h.SmallestMeters, "hills.smallestMeters"); Height(h.HeightMeters, "hills.heightMeters"); Fraction(h.Plains, "hills.plains"); Require(h.Gain is >= .3 and <= .7, "hills.gain must be in [0.3, 0.7]"); Require(double.IsFinite(h.Erosion) && h.Erosion >= 0, "hills.erosion must be >= 0"); }
        if (Dunes is { } d) { Length(d.SpacingMeters, "dunes.spacingMeters"); Length(d.RegionMeters, "dunes.regionMeters"); Height(d.HeightMeters, "dunes.heightMeters"); Fraction(d.Coverage, "dunes.coverage"); Fraction(d.Ragged, "dunes.ragged"); Require(d.MinLatitude is >= 0 and <= 90 && d.MaxLatitude is >= 0 and <= 90 && d.MaxLatitude > d.MinLatitude, "dunes latitudes must satisfy 0 <= min < max <= 90"); }
        if (Cracks is { } x) { Length(x.ScaleMeters, "cracks.scaleMeters"); Length(x.WidthMeters, "cracks.widthMeters"); Height(x.DepthMeters, "cracks.depthMeters"); Height(x.RidgeMeters, "cracks.ridgeMeters"); Fraction(x.Coverage, "cracks.coverage"); }
        if (PolarCaps is { } i2) { Require(i2.Latitude is > 0 and < 90, "polarCaps.latitude must be in (0, 90)"); Height(i2.ThicknessMeters, "polarCaps.thicknessMeters"); }
        foreach (var (f, i) in (Plateaus ?? []).Select((f, i) => (f, i)))
        {
            if (f is null) { problems.Add($"plateaus[{i}] is null"); continue; }
            Direction(f.Direction, $"plateaus[{i}].direction"); Length(f.RadiusMeters, $"plateaus[{i}].radiusMeters"); Length(f.BlendMeters, $"plateaus[{i}].blendMeters");
            Require(double.IsFinite(f.HeightMeters) && Math.Abs(f.HeightMeters) <= amplitude, $"plateaus[{i}].heightMeters {f.HeightMeters} m must stay inside the amplitude bound {amplitude} m");
        }
        Require((Plateaus?.Length ?? 0) <= 64, "at most 64 plateaus");
        return problems;

        void Direction(double[]? v, string name) => Require(v is { Length: 3 } && v.All(double.IsFinite) && v[0] * v[0] + v[1] * v[1] + v[2] * v[2] > 1e-12, $"{name} must be three finite numbers and not zero");
    }
}

/// <summary>Domain warp: displaces the sampling point by up to about <paramref name="AmountMeters"/>.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WarpShape(double ScaleMeters, double AmountMeters);

/// <summary>Large-scale relief: a fractal field mapped to heights through a smooth monotone curve.</summary>
/// <param name="ScaleMeters">Lattice spacing of the largest octave.</param>
/// <param name="Profile">[value, height] pairs. Values have a standard deviation of about 0.36, so the
/// share of the globe below a height is chosen by where the curve crosses it.</param>
/// <param name="SeaLevelMeters">When set, relief fades out below this height: beaches, shelves and a smooth sea floor.</param>
/// <param name="Gain">Amplitude ratio between octaves. More makes coasts rougher; a world hardly larger than its largest octave needs it, or its coasts run straight for long stretches.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ContinentShape(double ScaleMeters, int Octaves, double[][] Profile, double? SeaLevelMeters = null, double Gain = .52);

[JsonConverter(typeof(JsonStringEnumConverter<LandformKind>))]
public enum LandformKind
{
    /// <summary>Adds <c>Height</c> (dimensionless) to the continental field: pushes a coastline around.</summary>
    Bias,
    /// <summary>A smooth swell or hollow of <c>Height</c> metres.</summary>
    Rise,
    /// <summary>An impact basin <c>Height</c> metres deep with a raised rim.</summary>
    Basin,
    /// <summary>A shield volcano <c>Height</c> metres tall with a summit caldera.</summary>
    Volcano,
    /// <summary>Raises the mountain mask by <c>Height</c> (dimensionless, 1 = full range).</summary>
    Range,
}
/// <summary>One authored large feature at a body-fixed direction.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Landform(LandformKind Kind, double[] Direction, double RadiusMeters, double Height);

/// <summary>Ridged ranges along meandering belts.</summary>
/// <param name="Coverage">0..1, roughly the share of land inside a belt.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MountainShape(double BeltScaleMeters, double Coverage, double ScaleMeters, double HeightMeters, double SmallestMeters = 12);

/// <summary>Constant-width canyons with benched walls.</summary>
/// <param name="WidthMeters">Rim to rim.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CanyonShape(double ScaleMeters, double WidthMeters, double DepthMeters, double Coverage);

/// <summary>Quantises large-scale height into steps, like stacked lava flows.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TerraceShape(double StepMeters, double RiserFraction = .25, double Strength = 1);

/// <summary>Procedural crater population over a range of rim radii, sizes a factor of two apart per octave.</summary>
/// <param name="Density">1 is close to a saturated highland per octave; up to 2.</param>
/// <param name="DepthRatio">Depth over diameter of a fresh small crater.</param>
/// <param name="ComplexMeters">Rim radius above which craters get flat floors and central peaks.</param>
/// <param name="FloodedDensity">Strength multiplier on flooded plains.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CraterShape(double LargestMeters, double SmallestMeters, double Density, double DepthRatio = .12, double ComplexMeters = 6000, double FloodedDensity = .5);

/// <summary>Lava plains: everything below a level is filled to it. Craters larger than
/// <paramref name="BuriesCratersAbove"/> are older than the lava, smaller ones younger.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FloodShape(double LevelMeters, double ShoreMeters = 120, double BuriesCratersAbove = 3000);

/// <summary>Fractal detail from kilometres down to metres, smoother on slopes the way erosion leaves it.</summary>
/// <param name="HeightMeters">Size of the largest octave.</param>
/// <param name="Plains">Relief left in the flattest regions, 0..1.</param>
/// <param name="Gain">Amplitude ratio between octaves; 0.5 keeps the same slope at every scale.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HillShape(double ScaleMeters, double HeightMeters, double SmallestMeters = 2, double Plains = .25, double Gain = .48, double Erosion = 12);

/// <summary>Dune fields with crests running north-south, confined to a latitude band.</summary>
/// <param name="Ragged">0 to 1. At 0 fields are upright strips cut off at the two latitudes; at 1 they have a natural outline.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DuneShape(double SpacingMeters, double HeightMeters, double RegionMeters, double Coverage, double MinLatitude = 0, double MaxLatitude = 40, double Ragged = 0);

/// <summary>Networks of double-ridged fractures at four scales.</summary>
/// <param name="Coverage">Share of the globe that is fractured.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrackShape(double ScaleMeters, double WidthMeters, double DepthMeters, double RidgeMeters, double Coverage = 1);

/// <summary>Ice sheets over both poles.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PolarCapShape(double Latitude, double ThicknessMeters);

/// <summary>A perfectly level site: exactly <paramref name="HeightMeters"/> above the datum inside
/// <paramref name="RadiusMeters"/>, easing into the terrain over <paramref name="BlendMeters"/>.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Plateau(double[] Direction, double RadiusMeters, double BlendMeters, double HeightMeters);

/// <summary>What the ground is made of at one point; masks run from 0 to 1.</summary>
/// <param name="Height">Metres above the datum, exactly <see cref="TerrainModel.HeightAt(in Vec3d)"/>.</param>
/// <param name="Mountains">Inside a mountain range.</param>
/// <param name="Rugged">0 on plains, 1 in the hilliest regions.</param>
/// <param name="Flooded">Lava plain or mare.</param>
/// <param name="Crater">Inside the bowl of a large crater or basin.</param>
/// <param name="Ice">Under a polar cap.</param>
/// <param name="Plateau">On an authored level site.</param>
public readonly record struct TerrainTraits(double Height, double Mountains = 0, double Rugged = 0, double Flooded = 0,
    double Crater = 0, double Canyon = 0, double Dunes = 0, double Cracks = 0, double Ice = 0, double Volcano = 0, double Plateau = 0);
