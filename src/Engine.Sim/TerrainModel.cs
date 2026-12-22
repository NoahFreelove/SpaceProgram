using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Analytic terrain for one body (Phase 9b): height above the datum sphere
/// as a PURE function of body-fixed direction. No meshes, no assets, no
/// mutable state — the ratified amendment keeps the Phase 7 decision's
/// spirit: the surface stays analytic, it just stops being the
/// constant-radius special case. h ≡ 0 (a null TerrainModel on the body)
/// reproduces the Phase 7 sphere bit-exactly.
/// </summary>
/// <remarks>
/// Deterministic by construction (PRECISION.md §33): fractal value noise
/// over a 3D integer lattice — SplitMix-style integer hashing, quintic
/// polynomial smoothing, trilinear blending. No library transcendentals in
/// the evaluation path; equal inputs give bit-equal outputs (Invariant 6).
/// Sampling 3D noise AT the unit direction makes the field seamless over
/// the whole sphere — no cube-face or pole artifacts. Every octave's
/// contribution is a convex combination of lattice values in [−1, 1], so
/// |h| ≤ <see cref="AmplitudeMeters"/> is a hard bound, not a statistic.
/// </remarks>
/// <param name="Seed">Lattice hash seed — the body's identity.</param>
/// <param name="AmplitudeMeters">Hard bound on |height|, meters.</param>
/// <param name="FeatureScale">Angular size of the largest features,
/// radians (Invariant 8). Terra-like continents ≈ 0.3–0.6.</param>
/// <param name="Octaves">Fractal octave count, 1–12; each octave halves
/// the feature size and the contribution.</param>
public readonly record struct TerrainModel(
    int Seed, double AmplitudeMeters, double FeatureScale, int Octaves)
{
    /// <summary>Continents, craters, dunes and the rest; null keeps the original
    /// plain fractal, bit for bit.</summary>
    public TerrainShape? Shape { get; init; }

    /// <summary>Throws when any field is outside its documented domain.
    /// Amplitude-vs-atmosphere validation lives in CelestialBody, which
    /// knows the atmosphere.</summary>
    public void Validate()
    {
        if (!double.IsFinite(AmplitudeMeters) || AmplitudeMeters <= 0.0)
            throw new InvalidOperationException(
                $"Terrain amplitude must be finite and > 0, got {AmplitudeMeters}.");
        if (!double.IsFinite(FeatureScale) || FeatureScale <= 0.0 || FeatureScale > Math.PI)
            throw new InvalidOperationException(
                $"Terrain feature scale must be in (0, π] radians, got {FeatureScale}.");
        if (Octaves is < 1 or > 12)
            throw new InvalidOperationException(
                $"Terrain octaves must be in [1, 12], got {Octaves}.");
        // Lattice coordinates reach 2^(Octaves−1)/FeatureScale; keep them
        // far below int32 saturation (review wf_5fa90467: the double→int
        // conversion SATURATES silently on net10.0, collapsing the finest
        // octave to a smooth two-corner field — a quality cliff, not a
        // crash, so it must be rejected at the data boundary).
        if (Math.Pow(2.0, Octaves - 1) / FeatureScale >= 16_777_216.0)
            throw new InvalidOperationException(
                $"FeatureScale {FeatureScale} is too small for {Octaves} octaves " +
                "(finest lattice coordinate must stay below 2^24).");
        if (Shape?.Problems(AmplitudeMeters) is { Count: > 0 } problems)
            throw new InvalidOperationException("Terrain shape: " + string.Join("; ", problems) + ".");
    }

    /// <summary>Height without features smaller than <paramref name="smallestMeters"/>, for
    /// maps and distant level-of-detail patches. The real ground is <see cref="HeightAt(in Vec3d)"/>.</summary>
    public double HeightAt(in Vec3d bodyFixedDirection, double smallestMeters) =>
        Shape is { } shape ? shape.Evaluator(Seed, AmplitudeMeters).Evaluate(bodyFixedDirection.Normalized(), smallestMeters, false).Height : HeightAt(bodyFixedDirection);

    /// <summary>Height plus what kind of ground it is; only <see cref="TerrainTraits.Height"/> is
    /// set for a model without a <see cref="Shape"/>.</summary>
    public TerrainTraits TraitsAt(in Vec3d bodyFixedDirection) =>
        Shape is { } shape ? shape.Evaluator(Seed, AmplitudeMeters).Evaluate(bodyFixedDirection.Normalized(), 0, true) : new(HeightAt(bodyFixedDirection));

    /// <summary><see cref="TraitsAt(in Vec3d)"/> without features smaller than <paramref name="smallestMeters"/>;
    /// 0 gives exactly the same result as the full version.</summary>
    public TerrainTraits TraitsAt(in Vec3d bodyFixedDirection, double smallestMeters) =>
        Shape is { } shape ? shape.Evaluator(Seed, AmplitudeMeters).Evaluate(bodyFixedDirection.Normalized(), smallestMeters, true) : new(HeightAt(bodyFixedDirection));

    /// <summary>Height above the datum sphere, meters, in
    /// [−AmplitudeMeters, +AmplitudeMeters]. Pure and bit-deterministic;
    /// the input need not be normalized (it is normalized internally so
    /// callers can pass positions).</summary>
    public double HeightAt(in Vec3d bodyFixedDirection)
    {
        Vec3d direction = bodyFixedDirection.Normalized();
        if (Shape is { } shape) return shape.Evaluator(Seed, AmplitudeMeters).Evaluate(direction, 0, false).Height;
        double frequency = 1.0 / FeatureScale;
        double amplitude = 1.0;
        double sum = 0.0;
        double total = 0.0;
        for (int octave = 0; octave < Octaves; octave++)
        {
            sum += amplitude * ValueNoise(
                direction * frequency, unchecked(Seed + octave * 0x3779B9));
            total += amplitude;
            amplitude *= 0.5;
            frequency *= 2.0;
        }
        return AmplitudeMeters * (sum / total);
    }

    private static double ValueNoise(in Vec3d p, int seed)
    {
        double floorX = Math.Floor(p.X), floorY = Math.Floor(p.Y), floorZ = Math.Floor(p.Z);
        int x = (int)floorX, y = (int)floorY, z = (int)floorZ;
        double tx = Quintic(p.X - floorX);
        double ty = Quintic(p.Y - floorY);
        double tz = Quintic(p.Z - floorZ);

        double c000 = Lattice(x, y, z, seed), c100 = Lattice(x + 1, y, z, seed);
        double c010 = Lattice(x, y + 1, z, seed), c110 = Lattice(x + 1, y + 1, z, seed);
        double c001 = Lattice(x, y, z + 1, seed), c101 = Lattice(x + 1, y, z + 1, seed);
        double c011 = Lattice(x, y + 1, z + 1, seed), c111 = Lattice(x + 1, y + 1, z + 1, seed);

        double x00 = c000 + (c100 - c000) * tx;
        double x10 = c010 + (c110 - c010) * tx;
        double x01 = c001 + (c101 - c001) * tx;
        double x11 = c011 + (c111 - c011) * tx;
        double y0 = x00 + (x10 - x00) * ty;
        double y1 = x01 + (x11 - x01) * ty;
        return y0 + (y1 - y0) * tz;
    }

    /// <summary>C² polynomial fade t³(t(6t − 15) + 10) — smooth lattice
    /// blending with zero first and second derivative at cell borders.</summary>
    private static double Quintic(double t) => t * t * t * (t * (6.0 * t - 15.0) + 10.0);

    /// <summary>Lattice-point value in [−1, 1): SplitMix64-style avalanche
    /// over the integer cell coordinates and seed — add/mul/xor/shift only,
    /// bit-identical everywhere.</summary>
    private static double Lattice(int x, int y, int z, int seed)
    {
        ulong h = unchecked((ulong)(uint)x * 0x9E3779B185EBCA87UL
                          ^ (ulong)(uint)y * 0xC2B2AE3D27D4EB4FUL
                          ^ (ulong)(uint)z * 0x165667B19E3779F9UL
                          ^ (ulong)(uint)seed * 0x27D4EB2F165667C5UL);
        h ^= h >> 33;
        h = unchecked(h * 0xFF51AFD7ED558CCDUL);
        h ^= h >> 33;
        h = unchecked(h * 0xC4CEB9FE1A85EC53UL);
        h ^= h >> 33;
        return (h >> 11) * (2.0 / 9007199254740992.0) - 1.0;   // 53 bits → [−1, 1)
    }
}
