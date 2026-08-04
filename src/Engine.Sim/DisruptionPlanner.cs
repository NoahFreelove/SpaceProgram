using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// The mass- and angular-momentum-conserving debris ring a disruption plans
/// (design record §9, spec pin (h), PRECISION §46): a fully-formed
/// <see cref="DebrisFieldSpec"/> plus the exact per-particle masses and
/// orbits <see cref="DisruptionPlanner.PlanRing"/> solved for. PURE DATA —
/// this record itself mutates nothing.
/// </summary>
/// <remarks>
/// <b>Coupling note (Task 5 → Task 6 seam):</b> Task 6's transaction spawns
/// debris by consuming <see cref="ParticleOrbits"/>/<see cref="ParticleMasses"/>
/// DIRECTLY — this plan record is the authority, not
/// <see cref="DebrisFieldSpec.Seed"/> re-drawn through
/// <c>BodyStateController.SpawnFieldInternal</c>'s own RNG loop (which
/// produces a UNIFORM mass per particle, TotalMassKg/ParticleCount — the
/// exact thing this planner corrects away). <see cref="FieldSpec"/> carries
/// <see cref="DebrisFieldSpec.Seed"/> purely for save-file provenance
/// (mirroring <see cref="DebrisField.Seed"/>'s own doc comment: "NEVER read
/// to regenerate the population"); nothing may re-derive orbits from it.
/// Task 6 needs a SECOND internal spawn-from-plan entry point on
/// <c>BodyStateController</c> (accepting pre-solved orbits/masses rather
/// than drawing them) — not built here; see this type's own task brief.
/// </remarks>
/// <param name="FieldSpec">The spawn spec Task 6 will hand to its
/// spawn-from-plan entry point. <see cref="DebrisFieldSpec.TotalMassKg"/>
/// equals <paramref name="PlannedTotalMass"/> exactly; the periapsis/
/// apoapsis/inclination bounds are computed FROM the drawn population (min
/// periapsis, max apoapsis, max inclination) — mirroring Task 4's own
/// <see cref="DebrisField"/> construction, not the request that was drawn
/// from.</param>
/// <param name="ParticleMasses">The conservation-corrected masses, one per
/// drawn orbit, same order as <paramref name="ParticleOrbits"/>. Every
/// entry is strictly positive (enforced by <see cref="DisruptionPlanner.PlanRing"/>
/// before this record is ever constructed).</param>
/// <param name="ParticleOrbits">The N drawn orbits, parent-relative, under
/// the target's PARENT's μ (the parent the debris ring itself will
/// orbit).</param>
/// <param name="PlannedTotalMass">M = target μ / G — see
/// <see cref="DisruptionPlanner.GravitationalConstant"/>.</param>
/// <param name="PlannedAngularMomentum">L — the disrupted body's own
/// parent-relative orbital angular momentum at the plan's
/// <c>timeSeconds</c>, <c>M · (r × v)</c>. Spin (rotational) angular
/// momentum is NOT included: bodies' rotational inertia is not modeled in
/// this engine (queue-entry line, PRECISION §46) — <see cref="CelestialBody"/>
/// carries an optional <c>BodyRotation</c> for RENDERING/analytic surface
/// spin only, never a moment of inertia, so there is no spin-L to
/// conserve or transfer here even in principle.</param>
public sealed record DisruptionPlan(
    DebrisFieldSpec FieldSpec,
    IReadOnlyList<double> ParticleMasses,
    IReadOnlyList<OrbitalElements> ParticleOrbits,
    double PlannedTotalMass,
    Vec3d PlannedAngularMomentum);

/// <summary>
/// Plans a mass- and angular-momentum-conserving debris ring for a
/// disrupted body: draws N orbits from the seed, then solves the unique
/// minimum-norm per-particle mass assignment matching Σm = M and
/// Σ mᵢ·ℓᵢ = L (4 linear constraints via symmetric 4×4 Lagrange system;
/// closed form, deterministic). PRECISION §46. Pure planning — nothing here
/// mutates any engine state; the plan is consumed by Task 6's transaction.
/// </summary>
public static class DisruptionPlanner
{
    /// <summary>
    /// Newtonian gravitational constant, m³·kg⁻¹·s⁻², used ONLY to convert a
    /// body's μ (GM) into a mass for this planner's conservation bookkeeping
    /// (μ itself is never divided by G anywhere else in the engine —
    /// Invariant 8's "SI units everywhere, no conversions inside systems" is
    /// not violated: this IS the system that needs a mass, not a display
    /// boundary). Gameplay-standard CODATA-2018-truncated value (the full
    /// CODATA 2018 recommended value is 6.67430(15)e-11; this engine pins
    /// the truncated 6.674e-11 throughout — same provenance discipline as
    /// the Phase 12 IUPAC-table truncations). PRECISION §46.
    /// </summary>
    public const double GravitationalConstant = 6.674e-11;

    /// <summary>
    /// Assumed uniform debris density, kg/m³ (documented gameplay constant —
    /// no per-body composition model exists or is planned; roughly rocky/
    /// icy-body order of magnitude). Used only to size
    /// <see cref="DebrisFieldSpec.MeanParticleRadius"/> from the mean
    /// particle mass. PRECISION §46.
    /// </summary>
    public const double AssumedDebrisDensity = 3000.0;

    /// <summary>
    /// Plans a debris ring replacing <paramref name="target"/>: draws
    /// <paramref name="particleCount"/> orbits from <paramref name="seed"/>,
    /// then solves the unique minimum-norm mass correction conserving total
    /// mass and angular momentum to floating-point precision (spec pin (h):
    /// 1e-10 relative, met with comfortable margin — this closed form is
    /// exact algebra, not an iterative approximation).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Math (PRECISION §46).</b> Target mass <c>M = target.GravitationalParameter
    /// / </c><see cref="GravitationalConstant"/>. Target angular momentum
    /// <c>L = M · (r × v)</c>, with <c>(r, v)</c> the target's OWN
    /// parent-relative state (<see cref="OrbitalMechanics.ToStateVectors(in OrbitalElements, double)"/>
    /// on <c>target.Orbit</c> at <paramref name="timeSeconds"/>) — the
    /// disrupted body's orbital angular momentum about its parent. Spin
    /// angular momentum is not modeled or conserved (see
    /// <see cref="DisruptionPlan.PlannedAngularMomentum"/>'s own doc
    /// comment).
    /// </para>
    /// <para>
    /// <b>Draw shape — six <see cref="SplitMix64"/> draws per particle, in
    /// this exact order</b> (transcribed from
    /// <c>BodyStateController.SpawnFieldInternal</c>'s own draw loop; see
    /// <c>tools/gen_disruption_reference.py</c> for the independently
    /// re-derived Python transcription this was checked against):
    /// periapsis, apoapsis (both from the SAME band, swapped if drawn
    /// out of order), inclination, longitude of ascending node (Ω),
    /// argument of periapsis (ω), mean anomaly (M₀). The periapsis/apoapsis
    /// band is <c>r(t) · (1 ± bandHalfWidthFraction)</c> where <c>r(t)</c>
    /// is the target's own orbital radius at <paramref name="timeSeconds"/>
    /// — exactly the spec's own formula. <b>Inclination and Ω are ALSO
    /// banded, around the TARGET'S OWN values</b> (<c>i_target · (1 ±
    /// bandHalfWidthFraction)</c>, <c>Ω_target · (1 ± bandHalfWidthFraction)</c>)
    /// rather than SpawnFieldInternal's generic <c>[0, MaxInclination]</c> /
    /// <c>[0, 2π)</c> — a planner-level design decision (there is no
    /// separate MaxInclination parameter here), made for two independent
    /// reasons, both verified empirically before being pinned: (1)
    /// physically, a shattered body's debris roughly preserves the
    /// disrupted body's ORIGINAL orbital plane, not a randomly reoriented
    /// one; (2) mathematically, it is the only draw shape under which
    /// "widen the band or add particles" — this method's own actionable
    /// refusal message — is actually true. With inclination and Ω drawn
    /// fully free over their natural ranges instead, every combination
    /// tried (N up to 200, bandHalfWidthFraction from 0.01 to 0.99, several
    /// hundred seeds) still produced a negative mass for the reference
    /// Luna-like target — the opposite of the intended remedy — because a
    /// small nonzero target inclination makes the debris population's
    /// off-axis angular-momentum components collapse toward zero as N
    /// grows (symmetric Ω cancels), while the target's OWN off-axis
    /// components stay fixed, so the required correction (an absolute
    /// quantity) grows relative to the shrinking mean mass. Argument of
    /// periapsis and mean anomaly stay literal <c>NextInRange(0, 2π)</c>,
    /// mirroring SpawnFieldInternal exactly: a Kepler orbit's specific
    /// angular momentum <c>ℓ = r × v</c> is a constant of motion that
    /// depends only on (a, e, i, Ω) — never on ω or M₀ (verified directly:
    /// holding a/e/i/Ω fixed and varying ω/M₀ reproduces the identical ℓ to
    /// full double precision) — so banding them would change nothing about
    /// solvability and would only narrow the ring's physical spread for no
    /// reason.
    /// </para>
    /// <para>
    /// <b>Mass solve.</b> Elements per particle use the PARENT's μ (the body
    /// the debris ring itself orbits — the same parent <paramref name="target"/>
    /// orbited). <c>ℓᵢ = rᵢ(t) × vᵢ(t)</c> (full vectors, not unit) via
    /// <see cref="OrbitalMechanics.ToStateVectors(in OrbitalElements, double)"/>
    /// at <paramref name="timeSeconds"/> (each particle's own elements carry
    /// <c>EpochSeconds = timeSeconds</c>, so this is exactly M₀ — no
    /// propagation). <c>m = m̄ + Jᵀλ</c>, <c>m̄ᵢ = M/N</c>, <c>J</c> the 4×N
    /// matrix with rows <c>[1…1; ℓx; ℓy; ℓz]</c>, <c>λ</c> solved from the
    /// symmetric 4×4 system <c>(J Jᵀ) λ = b − J m̄</c> (<c>b = (M, Lx, Ly,
    /// Lz)</c>) via closed-form Cholesky decomposition (no pivoting, fixed
    /// operation order — deterministic; documented inline on the private
    /// solver).
    /// </para>
    /// <para>
    /// <b>Refusal.</b> Throws <see cref="InvalidOperationException"/>,
    /// atomically (nothing is mutated regardless — this method is pure), if
    /// <c>J Jᵀ</c> is not positive definite (a degenerate draw set — e.g.
    /// fewer than 4 particles, or a rank-deficient population) or if any
    /// solved mass is ≤ 0 (the conservation correction could not be met
    /// without an unphysical mass). Both messages suggest a wider
    /// <paramref name="bandHalfWidthFraction"/> or more particles.
    /// </para>
    /// <para>
    /// <b>Determinism.</b> Same inputs → bit-identical outputs: one
    /// <see cref="SplitMix64"/> stream from <paramref name="seed"/>, no
    /// other source of nondeterminism.
    /// </para>
    /// </remarks>
    /// <param name="target">The body to disrupt. Must have a parent (its
    /// <see cref="CelestialBody.Orbit"/> must be non-null) — a root body
    /// (a star) cannot be disrupted by this planner.</param>
    /// <param name="particleCount">N, must be &gt; 0 (in practice ≥ 4 to
    /// have any chance of a non-degenerate 4×4 solve — fewer always refuse
    /// via the "not positive definite" path).</param>
    /// <param name="seed">Seed for the single <see cref="SplitMix64"/>
    /// stream every draw comes from.</param>
    /// <param name="bandHalfWidthFraction">Must be finite and in (0, 1) —
    /// keeps the periapsis/apoapsis band's lower edge strictly positive.
    /// </param>
    /// <param name="timeSeconds">Absolute sim time of the disruption; also
    /// becomes every drawn orbit's epoch.</param>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is
    /// null.</exception>
    /// <exception cref="ArgumentException"><paramref name="target"/> has no
    /// parent (<see cref="CelestialBody.Orbit"/> is null); <paramref name="particleCount"/>
    /// is not &gt; 0; <paramref name="bandHalfWidthFraction"/> is not finite
    /// or not in (0, 1); or <paramref name="timeSeconds"/> is not
    /// finite.</exception>
    /// <exception cref="InvalidOperationException">The draw produced a
    /// degenerate (not positive definite) system, or a non-positive
    /// mass.</exception>
    public static DisruptionPlan PlanRing(
        CelestialBody target, int particleCount, ulong seed,
        double bandHalfWidthFraction, double timeSeconds)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (particleCount <= 0)
            throw new ArgumentException(
                $"particleCount must be > 0, was {particleCount}.", nameof(particleCount));
        if (!double.IsFinite(bandHalfWidthFraction)
            || !(bandHalfWidthFraction > 0.0) || !(bandHalfWidthFraction < 1.0))
            throw new ArgumentException(
                $"bandHalfWidthFraction must be finite and in (0, 1), was {bandHalfWidthFraction}.",
                nameof(bandHalfWidthFraction));
        if (!double.IsFinite(timeSeconds))
            throw new ArgumentException("timeSeconds must be finite.", nameof(timeSeconds));
        if (target.Orbit is not { } targetOrbit)
            throw new ArgumentException(
                $"'{target.Name}' has no parent orbit — a root body cannot be disrupted.",
                nameof(target));

        double parentMu = targetOrbit.GravitationalParameter;
        double massTotal = target.GravitationalParameter / GravitationalConstant;

        OrbitalState targetState = OrbitalMechanics.ToStateVectors(targetOrbit, timeSeconds);
        double r = targetState.Position.Length;
        Vec3d angularMomentum = massTotal * Vec3d.Cross(targetState.Position, targetState.Velocity);

        double bandLow = r * (1.0 - bandHalfWidthFraction);
        double bandHigh = r * (1.0 + bandHalfWidthFraction);
        double targetInclination = targetOrbit.Inclination;
        double inclLow = targetInclination * (1.0 - bandHalfWidthFraction);
        double inclHigh = targetInclination * (1.0 + bandHalfWidthFraction);
        double targetRaan = targetOrbit.LongitudeOfAscendingNode;
        double raanLow = targetRaan * (1.0 - bandHalfWidthFraction);
        double raanHigh = targetRaan * (1.0 + bandHalfWidthFraction);

        var rng = new SplitMix64(seed);
        var orbits = new List<OrbitalElements>(particleCount);
        var ells = new List<Vec3d>(particleCount);
        for (int i = 0; i < particleCount; i++)
        {
            double periapsis = rng.NextInRange(bandLow, bandHigh);
            double apoapsis = rng.NextInRange(bandLow, bandHigh);
            if (periapsis > apoapsis)
                (periapsis, apoapsis) = (apoapsis, periapsis);
            double semiMajorAxis = (periapsis + apoapsis) / 2.0;
            double eccentricity = (apoapsis - periapsis) / (apoapsis + periapsis);
            double inclination = rng.NextInRange(inclLow, inclHigh);
            double raan = rng.NextInRange(raanLow, raanHigh);
            double argPe = rng.NextInRange(0.0, 2.0 * Math.PI);
            double meanAnomaly = rng.NextInRange(0.0, 2.0 * Math.PI);

            var elements = new OrbitalElements(
                semiMajorAxis, eccentricity, inclination, raan, argPe, meanAnomaly,
                timeSeconds, parentMu);
            orbits.Add(elements);

            OrbitalState state = OrbitalMechanics.ToStateVectors(elements, timeSeconds);
            ells.Add(Vec3d.Cross(state.Position, state.Velocity));
        }

        double n = particleCount;
        double meanMass = massTotal / n;

        double sx = 0.0, sy = 0.0, sz = 0.0;
        double sxx = 0.0, sxy = 0.0, sxz = 0.0, syy = 0.0, syz = 0.0, szz = 0.0;
        foreach (Vec3d ell in ells)
        {
            sx += ell.X; sy += ell.Y; sz += ell.Z;
            sxx += ell.X * ell.X; sxy += ell.X * ell.Y; sxz += ell.X * ell.Z;
            syy += ell.Y * ell.Y; syz += ell.Y * ell.Z; szz += ell.Z * ell.Z;
        }

        var jjt = new double[4, 4]
        {
            { n, sx, sy, sz },
            { sx, sxx, sxy, sxz },
            { sy, sxy, syy, syz },
            { sz, sxz, syz, szz },
        };
        var rhs = new double[4]
        {
            massTotal - meanMass * n,
            angularMomentum.X - meanMass * sx,
            angularMomentum.Y - meanMass * sy,
            angularMomentum.Z - meanMass * sz,
        };
        double[] lambda = SolveSymmetric4x4(jjt, rhs, target.Name);

        var masses = new List<double>(particleCount);
        for (int i = 0; i < particleCount; i++)
        {
            Vec3d ell = ells[i];
            masses.Add(meanMass + lambda[0] + lambda[1] * ell.X + lambda[2] * ell.Y + lambda[3] * ell.Z);
        }
        int negativeIndex = masses.FindIndex(m => !(m > 0.0));
        if (negativeIndex >= 0)
            throw new InvalidOperationException(
                $"Disruption plan for '{target.Name}' produced a non-positive particle mass " +
                $"(particle {negativeIndex}: {masses[negativeIndex]:R} kg) — the conservation " +
                "correction could not be met without an unphysical mass. Try a wider " +
                "bandHalfWidthFraction or more particles.");

        double minPeriapsis = orbits.Min(o => o.PeriapsisRadius);
        double maxApoapsis = orbits.Max(o => o.ApoapsisRadius);
        double maxInclination = orbits.Max(o => o.Inclination);
        double meanParticleRadius = Math.Pow(
            meanMass / (4.0 / 3.0 * Math.PI * AssumedDebrisDensity), 1.0 / 3.0);
        double dragArea = Math.PI * meanParticleRadius * meanParticleRadius;

        var fieldSpec = new DebrisFieldSpec(
            target.Parent!, seed, particleCount, massTotal,
            minPeriapsis, maxApoapsis, maxInclination, meanParticleRadius, dragArea);

        return new DisruptionPlan(fieldSpec, masses, orbits, massTotal, angularMomentum);
    }

    /// <summary>
    /// Closed-form Cholesky solve of the symmetric positive-definite 4×4
    /// system <c>matrix · x = rhs</c>: decomposes <c>matrix = L·Lᵀ</c> (lower
    /// triangular <c>L</c>), then forward-substitutes <c>L·y = rhs</c> and
    /// back-substitutes <c>Lᵀ·x = y</c>. NO PIVOTING — the operation order
    /// below is fixed (row/column 0, 1, 2, 3 in that order, every term
    /// spelled out rather than looped) so the same input always produces
    /// the same sequence of floating-point operations, hence bit-identical
    /// output (Invariant 6). Throws <see cref="InvalidOperationException"/>
    /// the moment any diagonal term would take a square root of a
    /// non-positive value — the matrix is not positive definite (a
    /// degenerate draw set: fewer than 4 particles, or a rank-deficient
    /// angular-momentum population).
    /// </summary>
    private static double[] SolveSymmetric4x4(double[,] matrix, double[] rhs, string targetName)
    {
        double RequirePositive(double value, string where)
        {
            if (!(value > 0.0))
                throw new InvalidOperationException(
                    $"Disruption plan for '{targetName}': J J^T is not positive definite " +
                    $"({where} = {value:R}) — the drawn orbits' angular-momentum directions " +
                    "are too close to degenerate to solve uniquely. Try a wider " +
                    "bandHalfWidthFraction or more particles.");
            return value;
        }

        double l00 = Math.Sqrt(RequirePositive(matrix[0, 0], "L00^2"));
        double l10 = matrix[1, 0] / l00;
        double l11 = Math.Sqrt(RequirePositive(matrix[1, 1] - l10 * l10, "L11^2"));
        double l20 = matrix[2, 0] / l00;
        double l21 = (matrix[2, 1] - l20 * l10) / l11;
        double l22 = Math.Sqrt(RequirePositive(matrix[2, 2] - l20 * l20 - l21 * l21, "L22^2"));
        double l30 = matrix[3, 0] / l00;
        double l31 = (matrix[3, 1] - l30 * l10) / l11;
        double l32 = (matrix[3, 2] - l30 * l20 - l31 * l21) / l22;
        double l33 = Math.Sqrt(RequirePositive(
            matrix[3, 3] - l30 * l30 - l31 * l31 - l32 * l32, "L33^2"));

        // Forward substitution: L y = rhs.
        double y0 = rhs[0] / l00;
        double y1 = (rhs[1] - l10 * y0) / l11;
        double y2 = (rhs[2] - l20 * y0 - l21 * y1) / l22;
        double y3 = (rhs[3] - l30 * y0 - l31 * y1 - l32 * y2) / l33;

        // Back substitution: L^T x = y.
        double x3 = y3 / l33;
        double x2 = (y2 - l32 * x3) / l22;
        double x1 = (y1 - l21 * x2 - l31 * x3) / l11;
        double x0 = (y0 - l10 * x1 - l20 * x2 - l30 * x3) / l00;

        return [x0, x1, x2, x3];
    }
}
