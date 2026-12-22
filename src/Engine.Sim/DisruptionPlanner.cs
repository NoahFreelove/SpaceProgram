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
/// <para>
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
/// </para>
/// <para>
/// <b>Epoch invariant.</b> Every orbit in <see cref="ParticleOrbits"/>
/// carries <see cref="OrbitalElements.EpochSeconds"/> equal to the
/// <c>timeSeconds</c> the plan was built at. Task 6 MUST commit the
/// transaction at that exact tick — spawning later without re-deriving the
/// mean anomalies would silently break the conservation this plan solved
/// for (the masses are correct for the ℓᵢ evaluated AT that instant, not
/// wherever the orbits have propagated to by the time of a delayed commit).
/// </para>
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
/// closed form, deterministic, Jacobi-equilibrated before the Cholesky
/// solve). PRECISION §46. Pure planning — nothing here mutates any engine
/// state; the plan is consumed by Task 6's transaction.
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
    /// Minimum particle count: the 4×4 conservation system (mass plus three
    /// angular-momentum components) needs at least four independent free
    /// masses to have any chance of a unique solution — fewer than four
    /// particles makes <c>J Jᵀ</c> singular BY CONSTRUCTION (rank ≤ N &lt;
    /// 4), not merely ill-conditioned. Enforced as argument validation, not
    /// left to the Cholesky solve's own "not positive definite" refusal:
    /// review (fix round 1) found that roundoff in <c>J Jᵀ</c>'s tiny
    /// pivots let N &lt; 4 draws slip PAST the solver's hard <c>&gt; 0</c>
    /// gate and return a plan violating pin (h) by up to 2.4e-1 relative —
    /// silently wrong, not loudly refused. See
    /// <c>DisruptionPlannerTests.PlanRing_ParticleCountLessThanFour_ThrowsArgumentException</c>.
    /// </summary>
    public const int MinimumParticleCount = 4;

    /// <summary>
    /// Radians of inclination half-width per unit <c>bandHalfWidthFraction</c>
    /// — e.g. bandHalfWidthFraction=0.1 bands inclination ±0.025 rad around
    /// the target's own value, clamped into [0, π]. A gameplay geometry
    /// knob, not physics (PRECISION §46 records the value).
    /// </summary>
    private const double InclinationHalfWidthRadiansPerUnitBand = 0.25;

    /// <summary>
    /// Radians of longitude-of-ascending-node (Ω) half-width per unit
    /// <c>bandHalfWidthFraction</c> — e.g. bandHalfWidthFraction=0.1 bands Ω
    /// ±0.1π rad (~18°) around the target's own value, wrapped into
    /// [0, 2π). A gameplay geometry knob, not physics (PRECISION §46
    /// records the value). <see cref="Math.PI"/> is itself a compile-time
    /// constant, so this is legally a <c>const</c>.
    /// </summary>
    private const double RaanHalfWidthRadiansPerUnitBand = Math.PI;

    /// <summary>
    /// Plans a debris ring replacing <paramref name="target"/>: draws
    /// <paramref name="particleCount"/> orbits from <paramref name="seed"/>,
    /// then solves the minimum-norm mass correction conserving total mass
    /// and angular momentum. Pin (h) (1e-10 relative) is met with large
    /// floating-point margin in every case this method actually returns —
    /// the solve is closed-form (not iterative), though the equilibration
    /// step below means it is not literally "exact algebra": it is a
    /// numerically-conditioned linear solve whose residual is bounded by
    /// double-precision roundoff, not by any approximation of the physics.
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
    /// — exactly the spec's own formula.
    /// </para>
    /// <para>
    /// <b>Inclination and Ω are ALSO banded around the target's own values —
    /// ADDITIVELY, not multiplicatively (fix round 1 correction).</b> An
    /// earlier version banded inclination as <c>i_target · (1 ±
    /// bandHalfWidthFraction)</c> and Ω the same way; review rejected this:
    /// it makes an EQUATORIAL target (i₀ = 0 — the spec's own headline ring
    /// case) refuse for essentially every seed (a multiplicative band around
    /// zero never leaves zero), it breaks Ω-origin invariance (Ω and Ω + 2π
    /// describe the same physical orbit but multiply to unrelated bands, so
    /// one could refuse while the other doesn't), and it could draw an
    /// inclination above π or push the population's apoapsis at or past the
    /// parent's SOI — both states Task 4's own spawn validation would
    /// refuse on. The fix: <c>i</c> is drawn in <c>[max(0, i₀ − Δi),
    /// min(π, i₀ + Δi)]</c> with <c>Δi = bandHalfWidthFraction ·</c>
    /// <see cref="InclinationHalfWidthRadiansPerUnitBand"/>; Ω is drawn in
    /// <c>[Ω₀ − ΔΩ, Ω₀ + ΔΩ]</c> with <c>ΔΩ = bandHalfWidthFraction ·</c>
    /// <see cref="RaanHalfWidthRadiansPerUnitBand"/> and then WRAPPED into
    /// [0, 2π) — and <c>Ω₀</c> itself is normalized into [0, 2π) BEFORE
    /// EITHER the band is built OR the target's own state (hence L) is
    /// evaluated: the target's <see cref="OrbitalElements"/> is copied with
    /// its Ω replaced by the normalized value before the one
    /// <see cref="OrbitalMechanics.ToStateVectors(in OrbitalElements, double)"/>
    /// call this method makes on it, so two targets whose Ω values reduce
    /// to the identical double under that normalization produce
    /// bit-identical plans end to end — L included, not just the drawn
    /// population (see
    /// <c>DisruptionPlannerTests.PlanRing_OmegaOriginInvariance_...</c> —
    /// note this is verified for angles that happen to round-trip exactly
    /// through ordinary floating-point <c>+2π</c>, not literally every
    /// double: adding 2π and reducing mod 2π is not lossless for a generic
    /// input, an IEEE-754 fact independent of this method).
    /// </para>
    /// <para>
    /// <b>Why banding around the target at all, rather than SpawnFieldInternal's
    /// generic <c>[0, MaxInclination]</c> / <c>[0, 2π)</c>:</b> there is no
    /// separate MaxInclination parameter here, and free draws fail almost
    /// universally for a realistic small-inclination target — verified
    /// empirically (N up to 200, bandHalfWidthFraction 0.01–0.99, hundreds
    /// of seeds, always a negative mass) — because a small nonzero target
    /// inclination makes the debris population's off-axis angular-momentum
    /// components collapse toward zero as N grows (symmetric Ω cancels)
    /// while the target's own off-axis components stay fixed, so the
    /// required correction grows relative to the shrinking mean mass.
    /// Banding around the target keeps the population's angular-momentum
    /// directions correlated with the target's own, which is what makes
    /// "wider band, more particles" an actual remedy rather than a red
    /// herring for the general case. Argument of periapsis and mean anomaly
    /// stay literal <c>NextInRange(0, 2π)</c>, mirroring SpawnFieldInternal
    /// exactly: a Kepler orbit's specific angular momentum <c>ℓ = r × v</c>
    /// is a constant of motion that depends only on (a, e, i, Ω) — never on
    /// ω or M₀ (verified directly: holding a/e/i/Ω fixed and varying ω/M₀
    /// reproduces the identical ℓ to full double precision) — so banding
    /// them would change nothing about solvability.
    /// </para>
    /// <para>
    /// <b>The degenerate-pole rule (fix round 2 — corrects an earlier,
    /// mistaken "wide band" workaround).</b> An EXACTLY equatorial target
    /// (i₀ = 0 — the spec's own headline "shatter a body into a ring" case)
    /// has no ascending node: Ω is not merely small there, it is physically
    /// MEANINGLESS. Banding a meaningless coordinate around a value that
    /// doesn't mean anything manufactures an artificial one-sided tilt fan
    /// — every particle's off-axis angular-momentum contribution pushed the
    /// same direction — which is what made the exactly-equatorial case
    /// nearly unsolvable at the conventional bandHalfWidthFraction (0.1)
    /// in an earlier version of this method. An earlier fix round shipped a
    /// "use a much wider band instead" workaround (bandHalfWidthFraction ≈
    /// 0.9); review correctly rejected this as treating the symptom, not
    /// the cause, and the reviewer's own sweep proved the real fix: draw Ω
    /// freely over the FULL [0, 2π) — not the banded range — whenever the
    /// inclination band's lower edge touches the pole, i.e. <c>i₀ ≤ Δi</c>
    /// (a plain double comparison, no epsilon — this is an exact boundary
    /// test on the band construction itself, not a "nearly zero" heuristic
    /// on the physical inclination). With that one change, the
    /// CONVENTIONAL bandHalfWidthFraction = 0.1 works for an i = 0 target —
    /// no solver change, no wide-band workaround (see
    /// <c>DisruptionPlannerTests.PlanRing_EquatorialTarget_SucceedsAndConserves_HeadlineRingCase</c>,
    /// which pins the first seed (swept from 0 upward, deterministically)
    /// that succeeds at N = 8, bandHalfWidthFraction = 0.1).
    /// </para>
    /// <para>
    /// <b>Two distinct failure mechanisms for a fixed seed (fix round 2
    /// correction — the earlier "no sign change in sin/cos(Ω)" explanation
    /// was itself wrong).</b> Re-swept the negative-mass reference case
    /// (seed 42, i₀ = 0.0895) across bandHalfWidthFraction 0.01–0.99 in
    /// steps of 0.01 against the FINAL code (including the degenerate-pole
    /// rule above — note that rule fires here too once Δi = f · 0.25
    /// exceeds i₀, i.e. roughly f &gt; 0.358, so this target is pole-
    /// degenerate at the wider end of the swept range, not "never" as an
    /// earlier draft of this comment claimed), and independently classified
    /// every failure via a linear-feasibility check (does ANY positive-mass
    /// point exist satisfying the same 4 linear constraints, not just the
    /// closed-form minimum-norm one — equivalent to asking whether the
    /// target's specific angular momentum lies in the convex hull of the
    /// drawn population's own). Result: 21 of 99 values succeed, forming
    /// the contiguous band [0.15, 0.35]. Of the 78 failures, two DIFFERENT
    /// things are happening, and neither is "the Ω band lacks a sign
    /// change" (false: at, e.g., f = 0.5, ΔΩ = 0.5π ≈ 90°, comfortably
    /// spanning both signs of sin/cos already — and past f ≈ 0.358, Ω is
    /// drawn fully free regardless): 9 values (f ∈ [0.01, 0.09], a clean
    /// contiguous band) are genuinely INFEASIBLE — no positive-mass
    /// assignment exists at all, because the target's specific angular
    /// momentum falls outside the convex hull the drawn population's own
    /// angular-momentum directions can reach; 69 values (everything else —
    /// f ∈ [0.10, 0.14] ∪ [0.36, 0.99]) ARE feasible — a positive-mass
    /// solution exists — but the specific closed-form minimum-norm point
    /// this method returns isn't it. There is no clean "narrow band →
    /// infeasible, wide band → min-norm-only" split; the infeasible values
    /// are a narrow band immediately below the success band, not "small f
    /// in general." (The feasibility check itself needed its own fix mid-
    /// investigation: mixing M ~ 10²² and L ~ 10³³ directly with ℓ
    /// components ~ 10¹⁰–10¹¹ in one linear-program tableau gave numerically
    /// meaningless results — normalizing to a per-unit-mass target first,
    /// same spirit as this method's own Jacobi equilibration, fixed it.)
    /// The refusal message therefore leads with "try a different seed" —
    /// see below.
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
    /// Lz)</c>) via Jacobi-equilibrated closed-form Cholesky decomposition
    /// (no pivoting, fixed operation order — deterministic; documented
    /// inline on the private solver). Equilibration — scaling row/column k
    /// by <c>1/√(diagₖ)</c> before the Cholesky factorization, then
    /// unscaling λ afterward — is what makes a near-equatorial population
    /// solvable at all: its off-axis rows (tiny ℓx/ℓz against the dominant
    /// "N particles" and in-plane rows) are wildly different in scale from
    /// the rest of the matrix, and un-equilibrated Cholesky's own roundoff
    /// in that scale gap is exactly what let N &lt; 4 slip through the old
    /// hard gate (see <see cref="MinimumParticleCount"/>'s own doc comment).
    /// </para>
    /// <para>
    /// <b>Refusal.</b> Throws <see cref="InvalidOperationException"/>,
    /// atomically (nothing is mutated regardless — this method is pure), if
    /// <c>J Jᵀ</c> is not positive definite (a genuinely rank-deficient
    /// draw set — always possible in principle, not just for N &lt; 4,
    /// which is now rejected up front by <see cref="MinimumParticleCount"/>),
    /// if any solved mass is ≤ 0, or if the drawn population's max apoapsis
    /// reaches or exceeds the target's parent's
    /// <see cref="CelestialBody.SoiRadius"/> (mirroring Task 4's own spawn
    /// validation — a field beyond the SOI is authoring nonsense, and this
    /// plan's <see cref="DebrisFieldSpec"/> must be constructible by that
    /// validation, not merely hope to be). <b>Remedy text is honest, not
    /// aspirational:</b> at a fixed seed, widening the band does NOT
    /// reliably fix a negative-mass refusal — verified (fix round 2
    /// correction: an earlier claim that the brief's own reference seed
    /// "refuses across every bandHalfWidthFraction from 0.01 to 0.99" was
    /// simply wrong; re-swept and it actually succeeds for 21 of 99 values
    /// forming the contiguous band bandHalfWidthFraction ∈ [0.15, 0.35] —
    /// see the "two distinct failure mechanisms" remark above). The honest
    /// claim is narrower: widening the band is not a RELIABLE fix (78 of 99
    /// swept values still fail, including nearly all of the wider half of
    /// the range, and the successful band's exact location is not
    /// predictable without sweeping) — the real-world remedy that always
    /// works eventually is trying a different seed, so the message leads
    /// with that. This method never resamples internally (determinism —
    /// the caller owns the seed and the retry decision).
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
    /// <param name="particleCount">N, must be ≥ <see cref="MinimumParticleCount"/>
    /// (4) — the 4×4 conservation system needs at least four free
    /// masses.</param>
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
    /// is less than <see cref="MinimumParticleCount"/>; <paramref name="bandHalfWidthFraction"/>
    /// is not finite or not in (0, 1); or <paramref name="timeSeconds"/> is
    /// not finite.</exception>
    /// <exception cref="InvalidOperationException">The draw produced a
    /// degenerate (not positive definite) system, a non-positive mass, or a
    /// population reaching/exceeding the parent's sphere of influence.
    /// </exception>
    public static DisruptionPlan PlanRing(
        CelestialBody target, int particleCount, ulong seed,
        double bandHalfWidthFraction, double timeSeconds) =>
        PlanRing(target, particleCount, seed, bandHalfWidthFraction, timeSeconds, settled: false);

    /// <summary>As above; with <paramref name="settled"/> the band is centred on the circular orbit that has the
    /// target's angular momentum instead of on its distance at this moment, and the particles are tilted evenly
    /// about the target's own orbital plane instead of within a band of node longitudes. For a round, level
    /// orbit the two are much the same. A moon knocked onto an eccentric, tilted one is almost never at the
    /// distance or in the band its debris must settle to, and then no positive masses conserve its angular
    /// momentum.</summary>
    public static DisruptionPlan PlanRing(
        CelestialBody target, int particleCount, ulong seed,
        double bandHalfWidthFraction, double timeSeconds, bool settled)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (particleCount < MinimumParticleCount)
            throw new ArgumentException(
                $"particleCount must be >= {MinimumParticleCount} (four conservation " +
                "constraints — mass plus three angular-momentum components — need at least " +
                $"four free per-particle masses), was {particleCount}.", nameof(particleCount));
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
        // Orbit non-null implies Parent non-null (CelestialBody's own
        // constructor invariant: "Root bodies have no orbit; children need
        // one"), so this is a safe narrowing, not an unchecked assumption.
        CelestialBody parent = target.Parent!;

        if (target.WindowInternal is not null)
        {
            OrbitalState live = target.ParentRelativeState(timeSeconds);
            targetOrbit = OrbitalMechanics.FromStateVectors(live.Position, live.Velocity, parent.GravitationalParameter, timeSeconds);
        }
        double parentMu = targetOrbit.GravitationalParameter;
        double massTotal = target.GravitationalParameter / GravitationalConstant;

        // Canonicalize Ω BEFORE it is ever fed to trig (ToStateVectors, then
        // the band center below) — not just for the drawn population's band,
        // but for the target's OWN state (hence L) too. Without this, two
        // targets whose Ω values are mathematically the same angle but
        // differ in raw representation (e.g. Ω and Ω + 2π) would evaluate
        // sin/cos on different-magnitude arguments and get L values that
        // agree only to ~1e-16 relative, not bit-for-bit — invisible at
        // pin (h)'s tolerance, but enough to break the bit-identical-plan
        // invariance a fixed seed promises. Canonicalizing once, up front,
        // means every downstream use (L, r(t), the Ω band center) reads the
        // identical double regardless of how the caller wrote Ω.
        var canonicalTargetOrbit = targetOrbit with
        {
            LongitudeOfAscendingNode = NormalizeAngleToTwoPi(targetOrbit.LongitudeOfAscendingNode),
        };

        OrbitalState targetState = OrbitalMechanics.ToStateVectors(canonicalTargetOrbit, timeSeconds);
        Vec3d angularMomentum = massTotal * Vec3d.Cross(targetState.Position, targetState.Velocity);
        double r = settled ? Vec3d.Cross(targetState.Position, targetState.Velocity).LengthSquared / parentMu : targetState.Position.Length;

        double bandLow = r * (1.0 - bandHalfWidthFraction);
        double bandHigh = r * (1.0 + bandHalfWidthFraction);

        double targetInclination = canonicalTargetOrbit.Inclination;
        double deltaIncl = bandHalfWidthFraction * InclinationHalfWidthRadiansPerUnitBand;
        // Math.Clamp (not separate Max/Min on each end) so an authoring
        // error putting targetInclination outside [0, π] cannot invert
        // these bounds — Clamp is monotonic, so inclLow <= inclHigh is
        // preserved regardless (fix round 2 fold-in; out-of-scope hygiene
        // note from review, not a scenario this method's own contract
        // otherwise produces).
        double inclLow = Math.Clamp(targetInclination - deltaIncl, 0.0, Math.PI);
        double inclHigh = Math.Clamp(targetInclination + deltaIncl, 0.0, Math.PI);

        // Degenerate-pole rule (fix round 2 adjudication): when the
        // inclination band's lower edge would touch (or has already
        // touched) zero, Ω is physically meaningless there — there is no
        // ascending node for an equatorial orbit, so a plane that close to
        // equatorial has no well-defined "longitude of ascending node" to
        // band around. Banding Ω anyway manufactures an artificial
        // one-sided tilt fan (every particle's off-axis contribution
        // pushed the same direction), which is what made an exactly
        // equatorial target nearly unsolvable — not a property of the
        // physics, an artifact of banding a meaningless coordinate. Fix:
        // when i₀ ≤ Δi (plain double compare, no epsilon — this is an exact
        // boundary test, not a "nearly zero" heuristic), draw Ω uniformly
        // over the full [0, 2π) instead of the banded range. Verified
        // empirically (see DisruptionPlannerTests' equatorial headline
        // test and its own doc comment): this alone restores the
        // conventional bandHalfWidthFraction=0.1 as workable for an i=0
        // target, no solver change required.
        bool inclinationTouchesDegeneratePole = targetInclination <= deltaIncl;

        double targetRaanNormalized = canonicalTargetOrbit.LongitudeOfAscendingNode;
        double deltaRaan = bandHalfWidthFraction * RaanHalfWidthRadiansPerUnitBand;
        double raanLow = targetRaanNormalized - deltaRaan;
        double raanHigh = targetRaanNormalized + deltaRaan;
        double twoPi = 2.0 * Math.PI;

        var rng = new SplitMix64(seed);
        var orbits = new List<OrbitalElements>(particleCount);
        var ells = new List<Vec3d>(particleCount);
        QuatD ownPlane = QuatD.FromToRotation(Vec3d.UnitY, angularMomentum.Normalized());
        for (int i = 0; i < particleCount; i++)
        {
            double periapsis = rng.NextInRange(bandLow, bandHigh);
            double apoapsis = rng.NextInRange(bandLow, bandHigh);
            if (periapsis > apoapsis)
                (periapsis, apoapsis) = (apoapsis, periapsis);
            double semiMajorAxis = (periapsis + apoapsis) / 2.0;
            double eccentricity = (apoapsis - periapsis) / (apoapsis + periapsis);
            double inclination = settled ? rng.NextInRange(0.0, deltaIncl) : rng.NextInRange(inclLow, inclHigh);
            double raan = settled || inclinationTouchesDegeneratePole
                ? rng.NextInRange(0.0, twoPi)
                : NormalizeAngleToTwoPi(rng.NextInRange(raanLow, raanHigh));
            double argPe = rng.NextInRange(0.0, 2.0 * Math.PI);
            double meanAnomaly = rng.NextInRange(0.0, 2.0 * Math.PI);

            var elements = new OrbitalElements(
                semiMajorAxis, eccentricity, inclination, raan, argPe, meanAnomaly,
                timeSeconds, parentMu);
            if (settled)
            {
                OrbitalState level = OrbitalMechanics.ToStateVectors(elements, timeSeconds);
                elements = OrbitalMechanics.FromStateVectors(ownPlane.Rotate(level.Position), ownPlane.Rotate(level.Velocity), parentMu, timeSeconds);
            }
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
        double[] lambda = SolveSymmetric4x4Equilibrated(jjt, rhs, target.Name);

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
                "correction could not be met without an unphysical mass. Try a different seed; " +
                "a wider bandHalfWidthFraction or more particles can also help.");

        double minPeriapsis = orbits.Min(o => o.PeriapsisRadius);
        double maxApoapsis = orbits.Max(o => o.ApoapsisRadius);
        double maxInclination = orbits.Max(o => o.Inclination);

        // Task 4's own spawn validation refuses a field at or beyond the
        // parent's SOI ("a field beyond the SOI is authoring nonsense") —
        // this plan's FieldSpec must be constructible by that validation BY
        // CONSTRUCTION, not merely hope to be, so the same check is enforced
        // here too (fix round 1, IMPORTANT 3c).
        double parentSoi = parent.SoiRadius;
        if (maxApoapsis >= parentSoi)
            throw new InvalidOperationException(
                $"Disruption plan for '{target.Name}': drawn max apoapsis {maxApoapsis:R} m " +
                $"reaches or exceeds '{parent.Name}'s sphere of influence " +
                $"({parentSoi:R} m) — a field beyond the SOI is authoring nonsense (mirrors " +
                "Task 4's own spawn validation). Try a different seed; a narrower " +
                "bandHalfWidthFraction can also help.");

        double meanParticleRadius = Math.Pow(
            meanMass / (4.0 / 3.0 * Math.PI * AssumedDebrisDensity), 1.0 / 3.0);
        double dragArea = Math.PI * meanParticleRadius * meanParticleRadius;

        var fieldSpec = new DebrisFieldSpec(
            parent, seed, particleCount, massTotal,
            minPeriapsis, maxApoapsis, maxInclination, meanParticleRadius, dragArea);

        return new DisruptionPlan(fieldSpec, masses, orbits, massTotal, angularMomentum);
    }

    /// <summary>
    /// Reduces an angle into [0, 2π) via <c>x − 2π·⌊x / 2π⌋</c> — a single
    /// fixed formula, no branches, deterministic. Applied to the target's Ω
    /// BEFORE banding (so the band is built from a canonical value) and to
    /// each drawn raw Ω AFTER the band draw (so every returned orbit's Ω is
    /// itself canonical). NOTE ON EXACTNESS: this is exact for ANY exactly-
    /// representable multiple of 2π away from an already-reduced angle, and
    /// for many (not all) ordinary angles — but "x + 2π" computed via plain
    /// double addition is not universally invertible by ANY downstream
    /// reduction, because the addition itself can already round away the
    /// bits needed to recover x exactly (an IEEE-754 fact, not a limitation
    /// of this formula specifically — verified empirically: 0.4 fails to
    /// round-trip through "+2π then reduce", while 1.0, 3.0, π, and 5.5 all
    /// do). Two <see cref="OrbitalElements"/> whose Ω values reduce to the
    /// identical double under this function produce bit-identical plans;
    /// two Ω values that are mathematically equal but differ in their last
    /// bit (as "x" and "fl(x + 2π)" generically do) are, correctly, treated
    /// as the distinct doubles they are.
    /// </summary>
    private static double NormalizeAngleToTwoPi(double angle)
    {
        double twoPi = 2.0 * Math.PI;
        return angle - twoPi * Math.Floor(angle / twoPi);
    }

    /// <summary>
    /// Jacobi-equilibrated closed-form Cholesky solve of the symmetric
    /// positive-definite 4×4 system <c>matrix · x = rhs</c>. Equilibration
    /// first: scales row/column <c>k</c> by <c>dₖ = 1/√(matrixₖₖ)</c> (a
    /// congruence transform, <c>Ã = D·matrix·D</c>, <c>b̃ = D·rhs</c>) so the
    /// equilibrated diagonal is all 1s — this preserves positive-
    /// definiteness exactly (a similarity/congruence transform can't change
    /// it) while collapsing the scale disparity between, say, a near-
    /// equatorial population's tiny off-axis rows and its dominant "N
    /// particles" / in-plane rows. Un-equilibrated, that disparity is
    /// exactly what let roundoff in a genuinely tiny (but mathematically
    /// positive) pivot masquerade as a clean solve for N &lt; 4 populations
    /// (the bug <see cref="MinimumParticleCount"/>'s own doc comment
    /// describes) — equilibration does not paper over a true singularity
    /// (still refuses), but it is what makes a near-equatorial population's
    /// large-but-solvable system actually solvable instead of condition-
    /// number-doomed. Then decomposes the equilibrated system
    /// <c>Ã = L·Lᵀ</c> (lower triangular <c>L</c>), forward-substitutes
    /// <c>L·y = b̃</c>, back-substitutes <c>Lᵀ·x̃ = y</c>, and unscales
    /// <c>x = D·x̃</c>. NO PIVOTING anywhere — every operation below is
    /// spelled out in a fixed row/column order (0, 1, 2, 3), so the same
    /// input always produces the same sequence of floating-point
    /// operations, hence bit-identical output (Invariant 6). Throws
    /// <see cref="InvalidOperationException"/> the moment any diagonal
    /// term (including the initial <c>matrixₖₖ</c> equilibration divisors)
    /// would take a square root of a non-positive value — the matrix is
    /// not positive definite (a genuinely rank-deficient draw set).
    /// </summary>
    private static double[] SolveSymmetric4x4Equilibrated(double[,] matrix, double[] rhs, string targetName)
    {
        double RequirePositive(double value, string where)
        {
            if (!(value > 0.0))
                throw new InvalidOperationException(
                    $"Disruption plan for '{targetName}': J J^T is not positive definite " +
                    $"({where} = {value:R}) — the drawn orbits' angular-momentum directions " +
                    "are too close to degenerate to solve uniquely. Try a different seed; a " +
                    "wider bandHalfWidthFraction or more particles can also help.");
            return value;
        }

        double d0 = 1.0 / Math.Sqrt(RequirePositive(matrix[0, 0], "diagonal[0]"));
        double d1 = 1.0 / Math.Sqrt(RequirePositive(matrix[1, 1], "diagonal[1]"));
        double d2 = 1.0 / Math.Sqrt(RequirePositive(matrix[2, 2], "diagonal[2]"));
        double d3 = 1.0 / Math.Sqrt(RequirePositive(matrix[3, 3], "diagonal[3]"));

        double a00 = matrix[0, 0] * d0 * d0;
        double a10 = matrix[1, 0] * d1 * d0;
        double a11 = matrix[1, 1] * d1 * d1;
        double a20 = matrix[2, 0] * d2 * d0;
        double a21 = matrix[2, 1] * d2 * d1;
        double a22 = matrix[2, 2] * d2 * d2;
        double a30 = matrix[3, 0] * d3 * d0;
        double a31 = matrix[3, 1] * d3 * d1;
        double a32 = matrix[3, 2] * d3 * d2;
        double a33 = matrix[3, 3] * d3 * d3;

        double b0 = rhs[0] * d0;
        double b1 = rhs[1] * d1;
        double b2 = rhs[2] * d2;
        double b3 = rhs[3] * d3;

        double l00 = Math.Sqrt(RequirePositive(a00, "L00^2"));
        double l10 = a10 / l00;
        double l11 = Math.Sqrt(RequirePositive(a11 - l10 * l10, "L11^2"));
        double l20 = a20 / l00;
        double l21 = (a21 - l20 * l10) / l11;
        double l22 = Math.Sqrt(RequirePositive(a22 - l20 * l20 - l21 * l21, "L22^2"));
        double l30 = a30 / l00;
        double l31 = (a31 - l30 * l10) / l11;
        double l32 = (a32 - l30 * l20 - l31 * l21) / l22;
        double l33 = Math.Sqrt(RequirePositive(a33 - l30 * l30 - l31 * l31 - l32 * l32, "L33^2"));

        // Forward substitution: L y = b (equilibrated rhs).
        double y0 = b0 / l00;
        double y1 = (b1 - l10 * y0) / l11;
        double y2 = (b2 - l20 * y0 - l21 * y1) / l22;
        double y3 = (b3 - l30 * y0 - l31 * y1 - l32 * y2) / l33;

        // Back substitution: L^T xTilde = y.
        double xt3 = y3 / l33;
        double xt2 = (y2 - l32 * xt3) / l22;
        double xt1 = (y1 - l21 * xt2 - l31 * xt3) / l11;
        double xt0 = (y0 - l10 * xt1 - l20 * xt2 - l30 * xt3) / l00;

        // Unscale: x = D * xTilde.
        return [xt0 * d0, xt1 * d1, xt2 * d2, xt3 * d3];
    }
}
