using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Snapshot of one vessel's touchdown, captured at the settled physics state
/// (Phase 13a addendum §3.4, decision A9). 13a's impactor is always a
/// <see cref="Vessel"/>, so "impact" and "touchdown" are the same event —
/// the engine reports these numbers and decides nothing about consequences
/// (destruction, cratering, or otherwise); that judgment is entirely
/// game-side.
/// </summary>
/// <param name="Vessel">The vessel that touched down.</param>
/// <param name="Body">The parent body it landed on
/// (<c>Vessel.Parent</c> at the touchdown tick).</param>
/// <param name="BodyFixedDirection">Unit-length body-fixed direction of the
/// touchdown point: <see cref="Vessel.LandedBodyFixedPosition"/>.Normalized()
/// — the SAME <c>Normalized()</c> call the engine performs on that exact
/// value, not an independently recomputed direction, so it is bit-identical
/// to a caller normalizing <see cref="Vessel.LandedBodyFixedPosition"/>
/// itself.</param>
/// <param name="TouchdownSpeed">Air-relative impact speed, m/s — equal to
/// <see cref="Vessel.TouchdownSpeed"/> as recorded by this same touchdown.</param>
/// <param name="VesselMassKg">The vessel's mass at the settled touchdown
/// state, kg (<c>Vessel.MassKg</c> after this touchdown's <c>StepPhysics</c>,
/// before anything else can change it).</param>
/// <param name="Tick">The exact sim tick the touchdown was detected at —
/// the substep that crossed the surface, which may be earlier than the tick
/// the enclosing <see cref="SimulationModeController.Advance"/> call ends
/// at.</param>
public readonly record struct TouchdownEventArgs(
    Vessel Vessel, CelestialBody Body, Vec3d BodyFixedDirection,
    double TouchdownSpeed, double VesselMassKg, SimTime Tick);

/// <summary>
/// One debris particle striking one vessel (Phase 13b, design record §9.5
/// step 4, addendum B14/B15). Reported, never acted on: the engine applies
/// the impulse and removes the particle, and whether the vessel survives is
/// a game rule reading these numbers — the same policy-free stance
/// <see cref="TouchdownEventArgs"/> takes (spec §2/§22.11, "the engine does
/// not destroy the vessel").
/// </summary>
/// <param name="Vessel">The vessel that was hit.</param>
/// <param name="ParticleId">The particle's <see cref="DebrisParticle.Id"/>,
/// which is scoped to its field — pair it with <paramref name="FieldId"/> for
/// a system-wide identity. The particle itself is deliberately NOT handed
/// out: it is consumed and removed from its field in the same step, so a
/// reference would be to an object that no longer exists anywhere.</param>
/// <param name="FieldId">The owning <see cref="DebrisField.Id"/>, which IS
/// globally unique and never reused.</param>
/// <param name="ImpactSpeed">|<paramref name="RelativeVelocity"/>|, m/s.</param>
/// <param name="RelativeVelocity">Particle velocity MINUS vessel velocity in
/// the parent's inertial frame, m/s, at the substep the hit was detected in —
/// the vector whose sign convention makes
/// <c>Δv = ParticleMassKg·RelativeVelocity/vessel.MassKg</c> the impulse the
/// vessel actually received.</param>
/// <param name="ParticleMassKg">The particle's mass AT THE HIT, kg — which
/// for a particle ablating its way down an atmosphere (Task 11) is less than
/// the mass it started the chunk with, and is the mass the impulse above was
/// actually computed from. NOT added to the vessel: B14 is an impulse, not an
/// accretion model.</param>
/// <param name="ImpactPointBody">The closest-approach point in the vessel's
/// BODY frame, meters from the body-frame origin — where to put the scorch
/// mark. The torque arm the engine used is this minus
/// <see cref="Vessel.CenterOfMass"/>.</param>
public readonly record struct DebrisImpactEventArgs(
    Vessel Vessel, int ParticleId, int FieldId, double ImpactSpeed,
    Vec3d RelativeVelocity, double ParticleMassKg, Vec3d ImpactPointBody);

/// <summary>
/// THE mode chokepoint (Invariant 7): every rails↔physics transition, every
/// SOI reparenting, and every physics integration step for every registered
/// vessel goes through this class. No other code may switch a vessel's mode
/// — <see cref="Vessel"/>'s mutators are internal to enforce that at
/// compile time.
/// </summary>
/// <remarks>
/// <para>
/// Per fixed step the app calls <see cref="Advance"/> with the requested
/// warp factor. Physics mode is warp-limited to
/// <see cref="MaxPhysicsWarpFactor"/> (each warp multiple costs one full
/// RK4 substep of dt per tick — substep LENGTH never changes, so accuracy
/// per sim-second is warp-independent and the cap is purely a per-frame
/// CPU budget, PRECISION.md §30; beyond it, put the vessel on rails).
/// While any vessel is integrating, Advance splits its clock jumps into
/// chunks of at most <see cref="PhysicsChunkTicks"/> ticks so the
/// per-chunk SOI safety net keeps its Phase-4 cadence at any warp:
/// warp factors on the same 4-tick grid are bit-identical (100x ≡ 25
/// calls at the ratified 4x, test-pinned across a live SOI handoff),
/// and ANY two warps are bit-identical over windows without an SOI
/// crossing — detection timing is quantized to the chunk grid, which
/// warp 1 samples more finely. Rails vessels are untouched by Advance —
/// they are pure functions of time.
/// </para>
/// <para>
/// SOI transitions are checked every Advance for every vessel, rails or
/// physics, so a vessel warping at 1e6x still hands off when a tick lands
/// inside a moon's sphere (tick-granular detection; EXACT-tick event
/// scheduling is Phase 5's step-splitting). Handoffs conserve the absolute
/// state exactly up to double composition — acceptance (b).
/// </para>
/// </remarks>
public sealed partial class SimulationModeController
{
    private long _workChunks;
    private long _workCandidates;
    private long _workParticleSubsteps;

    /// <summary>Deterministic work counts for the last Advance, for profiling
    /// only. They never feed scheduling, physics, or serialized state.</summary>
    public (long Chunks, long DebrisCandidates, long ParticleSubsteps) LastAdvanceWork =>
        (_workChunks, _workCandidates, _workParticleSubsteps);

    private readonly SimClock _clock;
    // Broadphase temporaries never escape PlanDebrisChunk and no callbacks
    // run inside it. Reuse storage across chunks without changing scan or
    // commit order. StepBy consumes its staging buffers before invoking
    // post-commit callbacks; no buffer is read after a callback can re-enter.
    private readonly List<(Vessel Vessel, double Radius, double HalfWidth)> _debrisReachScratch = [];
    private readonly List<int> _debrisCandidateScratch = [];
    private readonly List<(DebrisField Field, DebrisParticle Particle, Vec3d Position, Vec3d Velocity)> _activeDebrisScratch = [];
    private readonly List<StagedParticle> _stagedDebrisScratch = [];
    private readonly List<(Vec3d Position, Vec3d Velocity, double Mass)> _debrisPathScratch = [];

    private readonly List<Vessel> _vessels = [];
    private readonly Dictionary<Vessel, SimEventHandle> _transitionEvents = [];
    // Debris band warp rule (13b Task 8, addendum §5.4/B16). Pending
    // exact-tick crossing predictions, mirroring _transitionEvents' shape
    // exactly — see RescheduleDebrisCrossing.
    private readonly Dictionary<Vessel, SimEventHandle> _debrisCrossingEvents = [];
    // Per-PARTICLE forced atmosphere/surface entry (13b Task 11, design record
    // §9.6) — the meteor-shower path. Same shape and same discipline as the
    // two dictionaries above: looked up, added to and removed from BY KEY
    // only, never enumerated, so no hash order can reach sim state
    // (Invariant 6). Armed lazily at spawn and at bubble demotion, and only
    // for a particle whose periapsis is actually below the boundary — see
    // ScheduleDebrisEntriesInternal.
    private readonly Dictionary<DebrisParticle, SimEventHandle> _debrisEntryEvents = [];
    // Null until BodyStateController's constructor attaches it (once,
    // BSC → SMC — see AttachDebrisSource's remarks). ClampWarp and the
    // debris-crossing predictor are both null-safe: no source attached
    // means the debris rule simply never engages, exactly as if no
    // fields existed — every pre-13b caller and every test that builds
    // an SMC standalone.
    private Func<IReadOnlyList<DebrisField>>? _debrisSource;
    // The other half of the same attach seam (Task 11): applies ONE crater
    // from a debris surface impact, targeting BodyStateController's own
    // internal clamping path. A delegate, not a reference — SMC still never
    // names BSC (Invariant 7 extended, B7). Null-safe exactly like
    // _debrisSource: a standalone controller simply leaves no craters.
    private Action<CelestialBody, Crater>? _debrisCraterSink;
    // Touchdown queue (Phase 13a addendum §3.4, decision A9): populated while
    // vessels are stepped, drained only after every vessel's state AND the
    // SOI safety net for this chunk are settled — see the drain site at the
    // end of StepBy for why, and the Touchdown event doc for the ordering
    // guarantee this gives handlers. Cleared defensively in a `finally`
    // around the drain so a handler exception (propagated, never caught)
    // cannot leave stale entries to double-fire on a later step.
    private readonly List<TouchdownEventArgs> _touchdownQueue = [];
    // Debris-impact queue (13b Task 10, design record §9.5 step 4, addendum
    // B15) — the same shape, the same drain site and the same defensive
    // clearing as _touchdownQueue above, because it is the same pattern:
    // populated while the chunk is committed, raised only once every vessel's
    // state for the step is settled.
    private readonly List<DebrisImpactEventArgs> _debrisImpactQueue = [];

    public SimulationModeController(SimClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        Scheduler = new SimEventScheduler(clock);
    }

    /// <summary>
    /// The sim-timeline event scheduler (Phase 5). <see cref="Advance"/>
    /// splits its clock jumps at the next event tick, so warp can never skip
    /// an event: every event fires with the clock at EXACTLY its tick
    /// (acceptance c). Rails SOI transitions are scheduled here
    /// automatically from trajectory prediction.
    /// </summary>
    public SimEventScheduler Scheduler { get; }

    /// <summary>Physics-mode warp ceiling (PRECISION.md §16, raised 4→100
    /// in §30). Sits exactly on a <see cref="TimeWarp"/> ladder rung so the
    /// warp UI can request it directly.</summary>
    public const long MaxPhysicsWarpFactor = 100;

    /// <summary>Debris-band warp ceiling (design record §9.3, addendum
    /// §5.4/B16) — a SEPARATE named constant from
    /// <see cref="MaxPhysicsWarpFactor"/> but pinned to the identical
    /// value "as ruled": the two clamps are independent conditions (a
    /// RAILS vessel whose orbit intersects an active debris band, vs any
    /// vessel actually integrating) that happen to share a cap. Deriving
    /// it FROM <see cref="MaxPhysicsWarpFactor"/> rather than repeating
    /// the literal makes that equality a compile-time fact instead of a
    /// comment that can drift.</summary>
    public const long MaxDebrisWarpFactor = MaxPhysicsWarpFactor;

    /// <summary>
    /// Collision-bubble radius around a PHYSICS vessel, meters (design record
    /// §9.4, addendum §5.5/B17, pinned at 5.0e4). A rails debris particle
    /// whose position at a chunk boundary lands inside this radius is promoted
    /// to PHYSICS and integrated alongside the vessel; everything else stays
    /// on rails, untouched.
    /// </summary>
    /// <remarks>
    /// The membership test is CENTRE distance against
    /// <c>BubbleRadius + particle.RadiusMeters</c>, not against this constant
    /// alone. 13b's spawn spec makes <see cref="DebrisParticle.RadiusMeters"/>
    /// an authored per-field value with no upper bound, and a small-N
    /// disruption of a lunar-mass body legitimately produces particles
    /// hundreds of kilometres across — whose SURFACE can be well inside the
    /// bubble while their centre is far outside it. Adding the particle radius
    /// keeps the promotion test consistent with the narrowphase's own
    /// <c>R_vessel + R_particle</c> criterion (§9.5), which would otherwise be
    /// unreachable for exactly the biggest, most consequential debris.
    /// </remarks>
    public const double BubbleRadius = 5.0e4;

    /// <summary>
    /// A PHYSICS particle returns to rails once it is beyond this multiple of
    /// its own promotion radius from EVERY physics vessel (design record §9.4:
    /// "particles leaving the bubble... demote"). Strictly greater than 1, so
    /// promotion and demotion can never both fire on the same geometry: a
    /// particle drifting across the boundary promotes once, and does not
    /// demote until it is twice as far away, which costs one extra bubble's
    /// worth of integration and buys immunity to per-chunk flip-flop churn on
    /// a particle sitting exactly at the edge.
    /// </summary>
    private const double DebrisDemotionHysteresis = 2.0;

    /// <summary>
    /// Safety multiplier on the straight-line distance a physics vessel could
    /// cover during one chunk, used to widen the radial window the candidate
    /// scan runs over: <c>|v|·chunkSeconds·2 + BubbleRadius</c>. The chunk is
    /// at most <see cref="PhysicsChunkTicks"/> ticks, so at dt = 0.02 s and
    /// orbital speeds this term is metres against a 50 km bubble — the factor
    /// costs effectively nothing and covers the two ways the straight-line
    /// estimate can understate the truth: the vessel accelerates during the
    /// chunk, and a particle is a candidate if it can reach the vessel, not
    /// only if the vessel can reach it. The window is a filter, never a
    /// decision — everything it admits still faces the exact bubble test.
    /// </summary>
    private const double DebrisChunkTravelSafety = 2.0;

    /// <summary>
    /// Ablation rate coefficient (design record §9.6, addendum B19, pinned at
    /// 1.0e-9): per substep a PHYSICS particle inside an atmosphere loses
    /// <c>dm = −AblationCoefficient · (π·R²) · HeatFluxProxy(ρ, v_air) · dt</c>
    /// kilograms.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A GAMEPLAY constant, not a physical one — <see cref="AtmospherePhysics.HeatFluxProxy"/>
    /// is the Sutton–Graves SHAPE without its nose-radius constant, so its
    /// units are arbitrary-but-consistent and this coefficient is what turns
    /// them into kilograms. It is tuned so that a metre-scale rock entering
    /// Terra's atmosphere at 7.8 km/s sheds roughly half its mass on the way
    /// down and a five-kilogram one burns up in eleven seconds; the exact
    /// decay curve both produce is generator-pinned
    /// (<c>tools/gen_ablation_reference.py</c>, <c>DebrisAblationTests</c>).
    /// </para>
    /// <para>
    /// The area term is the particle's own geometric cross-section π·R², NOT
    /// its <see cref="DebrisParticle.DragArea"/>: ablation is a heating
    /// phenomenon on the physical surface, and making it uniform (a
    /// zero-DragArea particle still burns) mirrors the Phase 7 rule that
    /// forced entry and peak-q sampling are DragArea-independent — so a later
    /// DragArea change can never make an in-atmosphere history retroactively
    /// wrong.
    /// </para>
    /// <para>
    /// <b>The converse is a ratified simplification:</b> ablation shrinks
    /// <see cref="DebrisParticle.RadiusMeters"/>, and therefore this area, but
    /// leaves <see cref="DebrisParticle.DragArea"/> at its spawn value. A rock
    /// that has burned down to a tenth of its mass keeps decelerating like the
    /// rock it used to be. That is deliberate: <c>DragArea</c> is an authored
    /// per-FIELD Cd·A product (13b gives every particle in a field the spec's
    /// single value), not a derived geometric quantity, and deriving one half
    /// of it from a mass history while the other half stays authored would be
    /// a per-particle drag model the phase has no requirement for
    /// (Invariant 10). Ablation is a mass-and-size model; drag stays authored.
    /// </para>
    /// </remarks>
    public const double AblationCoefficient = 1.0e-9;

    /// <summary>
    /// Kilograms below which an ablating particle has burned up and is removed
    /// from its field (design record §9.6, addendum B19, pinned at 0.1).
    /// STRICT: a particle sitting exactly on this mass survives.
    /// </summary>
    /// <remarks>
    /// A floor, not a physical threshold: ablation is exponential-ish in the
    /// tail, so without one a particle would asymptote toward zero mass while
    /// still costing an RK4 substep per tick. It also keeps
    /// <see cref="PhysicsIntegrator"/>'s "mass must be finite and &gt; 0"
    /// precondition comfortably away from the boundary.
    /// </remarks>
    public const double MinParticleMassKg = 0.1;

    /// <summary>
    /// Kilograms ABOVE which a particle striking a body's surface leaves a
    /// crater (design record §9.6, addendum B19, pinned at 1e9). At or below
    /// it the particle is simply removed — the engine reports nothing and
    /// decides nothing, exactly as it does for a vessel touchdown.
    /// </summary>
    /// <remarks>
    /// Strictly greater, so a particle exactly on the threshold leaves no
    /// mark. The crater itself comes from <see cref="CraterScaling.FromImpact"/>
    /// and is applied through <see cref="BodyStateController"/>'s internal,
    /// B4-CLAMPING path — see that method's remarks for why mid-step bounds
    /// clamp rather than refuse.
    /// </remarks>
    public const double CraterMassThresholdKg = 1.0e9;

    /// <summary>Placeholder vₑ for the debris integration path. Debris never
    /// thrusts, so the value is unused (mass flow is ṁ = −T/vₑ with T = 0);
    /// <see cref="PhysicsIntegrator"/> validates it as finite and &gt; 0
    /// regardless, so the call site needs SOMETHING, and a documented 1.0
    /// beats a magic number at the call site.</summary>
    private const double DebrisExhaustVelocity = 1.0;

    /// <summary>
    /// Whether the engine moves vessels between RAILS and PHYSICS on its own
    /// (round 7, PRECISION.md §38). Two triggers: a vessel below its parent's
    /// <see cref="CelestialBody.PhysicsAltitude"/> is forced into PHYSICS at
    /// the exact crossing tick, and a RAILS vessel commanded to thrust
    /// switches at that tick — rails is an analytic conic and cannot
    /// represent a burn.
    /// </summary>
    /// <remarks>
    /// Default TRUE. Turning it off restores the pre-round-7 behaviour
    /// exactly: manual switches only, plus Phase 7's atmosphere-entry forcing
    /// (which is not optional — rails cannot represent drag).
    /// </remarks>
    public bool AutoModeSwitching
    {
        get => _autoModeSwitching;
        set
        {
            if (_autoModeSwitching == value)
                return;
            _autoModeSwitching = value;
            // Live, not load-time: the flag decides which radius a forced
            // entry is armed against, so every rails vessel's pending
            // transition is re-predicted here. Without this, turning the
            // policy off left already-armed entries to fire anyway (review
            // wf_a03022bb).
            foreach (Vessel vessel in _vessels)
                if (vessel.Mode == VesselMode.Rails)
                    RescheduleTransition(vessel);
        }
    }

    private bool _autoModeSwitching = true;

    /// <summary>Max ticks per integrating chunk (PRECISION.md §30). The SOI
    /// safety net, touchdown handling, and event checks run per chunk;
    /// holding chunks to the ORIGINAL 4-tick cap means raising
    /// <see cref="MaxPhysicsWarpFactor"/> never coarsens them.</summary>
    private const long PhysicsChunkTicks = 4;

    /// <summary>All registered vessels, in registration order.</summary>
    public IReadOnlyList<Vessel> Vessels => _vessels;

    /// <summary>True when any registered vessel is integrating.</summary>
    /// <remarks>
    /// VESSELS only. A bubble-promoted debris particle in
    /// <see cref="DebrisMode.Physics"/> (Task 9) is not a vessel and
    /// deliberately does not show up here, so it does not tighten
    /// <see cref="ClampWarp"/>: warp near debris is governed by the band rule
    /// (design record §9.3, <see cref="MaxDebrisWarpFactor"/>) plus any
    /// genuinely integrating vessel. <see cref="AnyPhysicsDebris"/> exists for
    /// the separate question of CHUNK LENGTH, which is not a warp clamp.
    /// <para>
    /// <b>Task 11 narrowed the old rationale here, ledgered.</b> Until the
    /// per-particle forced entry landed, this note argued the omission was
    /// harmless because a promoted particle IMPLIED a physics vessel within
    /// <see cref="BubbleRadius"/>, which clamps warp anyway. That is no longer
    /// true: a meteor promotes off rails with no vessel anywhere near it. The
    /// consequence is bounded rather than unbounded — an entering particle
    /// leaves PHYSICS within one atmospheric pass (it craters, burns up, or
    /// climbs back out), and while it is integrating
    /// <see cref="AnyPhysicsDebris"/> holds the chunk to
    /// <see cref="PhysicsChunkTicks"/>, so a 1e6× advance costs that pass's
    /// tick count divided by four, not a million. Whether a lone meteor should
    /// ALSO clamp the player's warp is a policy question about
    /// <see cref="MaxDebrisWarpFactor"/>'s meaning, not a correctness one —
    /// architect's call, deliberately not taken here.
    /// </para>
    /// </remarks>
    public bool AnyPhysicsVessel
    {
        get
        {
            foreach (Vessel vessel in _vessels)
                if (vessel.Mode == VesselMode.Physics)
                    return true;
            return false;
        }
    }

    /// <summary>
    /// Whether any debris particle anywhere is currently integrating — one
    /// integer test per field, never a particle scan.
    /// </summary>
    /// <remarks>
    /// Used by <see cref="Advance"/> for the chunk cap only, NOT by
    /// <see cref="ClampWarp"/> (see <see cref="AnyPhysicsVessel"/>).
    /// <para>
    /// <b>Load-bearing since Task 11.</b> It used to be redundant under normal
    /// operation — a promoted particle implied a physics vessel within
    /// <see cref="BubbleRadius"/>, which already capped the chunk. The
    /// per-particle forced entry (design record §9.6) promotes a meteor with
    /// no vessel involved at all, and THIS is then the only thing holding that
    /// particle's integration to a 4-tick cadence instead of handing it a
    /// million-tick chunk.
    /// </para>
    /// <para>
    /// <b>What it actually buys: a bounded RETRY CADENCE</b> (task review fix
    /// round 1, finding 2 — the original note here had the rationale
    /// backwards). Chunking does not change how much integration happens: the
    /// substep is a fixed dt, so an N-tick advance costs N substeps whether it
    /// runs as one chunk or as N/4 chunks. Capping the chunk makes this
    /// situation slightly MORE expensive, not less, by adding chunk overheads.
    /// </para>
    /// <para>
    /// The case it exists for is a particle whose conic recovery was REFUSED
    /// (the unsupported parabolic band, a radial state), which leaves it
    /// integrating after the last physics vessel is gone. That refusal is
    /// transient — it depends on the particle's state, which the integration
    /// keeps changing — and the demotion is retried at every CHUNK boundary.
    /// So the cap bounds how long a particle can stay stuck in PHYSICS after
    /// it should have come home: four ticks, rather than however many ticks
    /// the warp step asked for (up to a million at 1e6x, during which pass A
    /// would not run once). The recoverable case never reaches here at all —
    /// pass A demotes it before the integration pass, so it does not integrate
    /// even one substep.
    /// </para>
    /// </remarks>
    private bool AnyPhysicsDebris
    {
        get
        {
            if (_debrisSource is not { } source)
                return false;
            IReadOnlyList<DebrisField> fields = source();
            for (int i = 0; i < fields.Count; i++)
                if (fields[i].PhysicsParticleCountInternal > 0)
                    return true;
            return false;
        }
    }

    /// <summary>Adds a vessel to the managed set and, for rails vessels,
    /// predicts and schedules its next SOI transition.</summary>
    public void Register(Vessel vessel)
    {
        ArgumentNullException.ThrowIfNull(vessel);
        if (_vessels.Contains(vessel))
            throw new ArgumentException($"Vessel '{vessel.Name}' already registered.");
        _vessels.Add(vessel);
        RescheduleTransition(vessel);
    }

    /// <summary>
    /// The warp factor <see cref="Advance"/> would actually apply. Two
    /// independent conditions can each tighten it (design record §9.3,
    /// addendum §5.4/B16): any vessel actually integrating
    /// (<see cref="AnyPhysicsVessel"/>), or any RAILS vessel whose orbit
    /// intersects an active debris band around its own parent
    /// (<see cref="AnyRailsVesselInDebrisBand"/>) — both cap at the same
    /// value, but for unrelated reasons, so they are checked and
    /// documented separately rather than folded into one condition.
    /// </summary>
    public long ClampWarp(long requestedWarpFactor)
    {
        long limit = requestedWarpFactor;
        if (_nBodySource?.Invoke() is { } window)
        {
            limit = Math.Min(limit, window.SuggestedWarp);
            int particles = 0;
            if (_debrisSource?.Invoke() is { } fields)
                foreach (DebrisField field in fields) particles += field.PhysicsParticleCountInternal;
            if (particles > 0)
                limit = Math.Min(limit, Math.Max(1, MaxPhysicsWarpFactor / (1 + particles / 32)));
        }
        if (AnyPhysicsVessel)
            limit = Math.Min(limit, MaxPhysicsWarpFactor);
        if (AnyRailsVesselInDebrisBand())
            limit = Math.Min(limit, MaxDebrisWarpFactor);
        return limit;
    }

    /// <summary>
    /// Whether any registered RAILS vessel's orbit (one that somebody is
    /// flying, see <see cref="Vessel.Unattended"/>) intersects any ACTIVE
    /// (non-empty — an emptied field is inert, design record §9.3) debris
    /// field around the SAME parent body. Deterministic: iterates
    /// <see cref="_vessels"/> (a <see cref="List{T}"/>) against whatever
    /// <see cref="_debrisSource"/> returns (itself a <see cref="List{T}"/>
    /// under <see cref="BodyStateController._debrisFields"/>) — never a
    /// hash-ordered container. Null-safe: no attached source means the
    /// rule never engages.
    /// </summary>
    private bool AnyRailsVesselInDebrisBand()
    {
        if (_debrisSource is not { } source)
            return false;
        IReadOnlyList<DebrisField> fields = source();
        if (fields.Count == 0)
            return false;

        foreach (Vessel vessel in _vessels)
        {
            if (vessel.Mode != VesselMode.Rails || vessel.Unattended)
                continue;
            foreach (DebrisField field in fields)
                if (VesselOverlapsField(vessel, field))
                    return true;
        }
        return false;
    }

    /// <summary>
    /// Whether <paramref name="vessel"/>'s radial interval overlaps
    /// <paramref name="field"/>'s <see cref="DebrisField.MinRadius"/>/
    /// <see cref="DebrisField.MaxRadius"/> band around the SAME parent
    /// (design record §9.3, addendum §5.4/B16): rails elliptic uses the
    /// STATIC, orbit-wide interval [periapsis, apoapsis] — conservative
    /// for the vessel's entire orbit, mirroring the always-on style of
    /// <see cref="AnyPhysicsVessel"/>'s own clamp, and correct precisely
    /// because periapsis/apoapsis never change without an orbit-changing
    /// event (a maneuver, a mode switch, an SOI handoff), every one of
    /// which already re-predicts this vessel via
    /// <see cref="RescheduleTransition"/>'s hook points. Rails hyperbolic
    /// has no finite apoapsis, so it degenerates to the single point
    /// "current radius at the clamp evaluation's tick" — genuinely
    /// time-varying over a flyby, but "conservative-enough": hyperbolic
    /// passes are brief, so a live check does not flicker the way it
    /// would matter for a returning elliptic orbit. An emptied field
    /// (<see cref="DebrisField.Particles"/>.Count == 0) never matches —
    /// checked here, once, rather than at every call site.
    /// </summary>
    private bool VesselOverlapsField(Vessel vessel, DebrisField field)
    {
        if (field.Scattered || field.Particles.Count == 0 || !ReferenceEquals(field.Parent, vessel.Parent))
            return false;

        OrbitalElements orbit = vessel.Orbit;
        double rMin, rMax;
        if (orbit.IsHyperbolic)
        {
            double r = vessel.ParentRelativeState(_clock.CurrentSeconds).Position.Length;
            rMin = r;
            rMax = r;
        }
        else
        {
            rMin = orbit.PeriapsisRadius;
            rMax = orbit.ApoapsisRadius;
        }
        return rMin <= field.MaxRadius && field.MinRadius <= rMax;
    }

    /// <summary>
    /// One fixed step of the whole simulation: clamps warp, then advances
    /// the clock toward now+warp in chunks that LAND EXACTLY on every
    /// scheduled event tick (step splitting — warp cannot skip events).
    /// Each chunk integrates physics vessels (one RK4 substep of dt per
    /// tick) and runs SOI safety checks; due events fire between chunks.
    /// When an event flips a vessel into PHYSICS mid-call (a Phase 7 forced
    /// atmosphere entry under high warp), the REMAINDER of the call
    /// re-clamps to <see cref="MaxPhysicsWarpFactor"/> — the call may
    /// therefore advance fewer ticks than requested. Returns the number of
    /// ticks actually advanced.
    /// </summary>
    /// <remarks>
    /// Throw semantics (§30): each chunk COMMITS as it completes — it must,
    /// exact-tick events fire on committed state mid-call. If integration
    /// throws (propellant depletion), only the failing ≤4-tick chunk is
    /// discarded; chunks already committed in this call stand, bit-identical
    /// to a clean run of that many ticks (test-pinned). The return value is
    /// lost to the exception — a caller that needs the committed tick count
    /// diffs <see cref="SimClock.TickCount"/> around the call. "Throw ⇒
    /// nothing happened" holds only for a single-chunk call (warp ≤ 4 with
    /// no event splitting the window).
    /// </remarks>
    public long Advance(long requestedWarpFactor)
    {
        if (requestedWarpFactor < 1)
            throw new ArgumentOutOfRangeException(nameof(requestedWarpFactor));

        _workChunks = _workCandidates = _workParticleSubsteps = 0;
        _scenarioSettle?.Invoke();
        Scheduler.FireDue(_clock.Now);   // events scheduled at the current tick
        _nBodySource?.Invoke()?.DispatchBoundary();
        EnsureWindowPhysics();

        // Thrust implies physics (§38) — and it must be applied BEFORE the
        // clamp, or the clamp sees a rails-only world and hands the burn a
        // million-tick chunk (review wf_a03022bb: one Advance(1e6) call burned
        // a 2000 kg vessel down to 0.09 kg before throwing).
        ApplyThrustEntries();
        long remaining = ClampWarp(requestedWarpFactor);
        long advanced = 0;
        while (remaining > 0)
        {
            long chunk = remaining;
            if (Scheduler.NextEventTime is { } next)
            {
                long distance = next.Ticks - _clock.TickCount;
                if (distance <= 0)
                {
                    Scheduler.FireDue(_clock.Now);
                    continue;
                }
                chunk = Math.Min(chunk, distance);
            }
            // Integrating chunks are capped at the Phase-4 cadence so the
            // per-chunk SOI safety net is no coarser at 100x than it was at
            // 4x (§30). Rails-only advances stay one analytic jump. Debris
            // that is itself integrating caps the chunk too, but for its own
            // reason — bounding how long a particle whose conic recovery was
            // refused can stay stuck in PHYSICS, since the retry happens at
            // chunk boundaries. It does NOT clamp warp; see AnyPhysicsDebris.
            if (AnyPhysicsVessel || AnyPhysicsDebris)
                chunk = Math.Min(chunk, PhysicsChunkTicks);

            if (_scenarioPlan is not null) chunk = _scenarioPlan(chunk);
            NBodyWindow? window = _nBodySource?.Invoke();
            if (window is not null)
            {
                // Moving Hill spheres need the same exact-tick safety net
                // regardless of the caller's requested partition. A LANDED
                // vessel is analytic in its body's frame and needs none.
                if (AnyPhysicsVessel || AnyPhysicsDebris) chunk = Math.Min(chunk, 1);
                try { chunk = window.Prepare(checked(_clock.TickCount + chunk)) - _clock.TickCount; }
                catch (InvalidOperationException ex) when (_scenarioAbandon?.Invoke(window, ex.Message) == true) { continue; }
                if (chunk <= 0)
                {
                    window.DiscardPrepared(); window.DispatchBoundary();
                    if (!window.IsResolved && _scenarioAbandon?.Invoke(window, "nbody-unresolved-boundary: the encounter has no possible ending.") != true)
                        throw new InvalidOperationException("nbody-unresolved-boundary: resolve the window before advancing.");
                    continue;
                }
            }
            try { StepBy(chunk, window); }
            finally { window?.DiscardPrepared(); }
            remaining -= chunk;
            advanced += chunk;
            Scheduler.FireDue(_clock.Now);
            _nBodySource?.Invoke()?.DispatchBoundary();
            _scenarioSettle?.Invoke();
            EnsureWindowPhysics();
            // Mode changes above (events, touchdowns) can tighten the
            // clamp; the remainder of this call honors the new one.
            if (remaining > 0)
            {
                ApplyThrustEntries();
                remaining = ClampWarp(remaining);
            }
        }
        return advanced;
    }

    /// <summary>
    /// Switches every RAILS vessel that is being commanded to thrust. Rails is
    /// an analytic conic and cannot represent a burn, so asking for thrust is
    /// asking for physics. LANDED is deliberately excluded — takeoff stays an
    /// explicit act.
    /// </summary>
    private void ApplyThrustEntries()
    {
        if (!AutoModeSwitching)
            return;

        List<Vessel>? thrusting = null;
        foreach (Vessel vessel in _vessels)
            // CommandedThrustNewtons, not ThrustNewtons: a vessel burning on
            // mounted thrusters is just as unrepresentable on rails (Phase 10).
            if (vessel.Mode == VesselMode.Rails && vessel.CommandedThrustNewtons != 0.0)
                (thrusting ??= []).Add(vessel);
        if (thrusting is null)
            return;

        foreach (Vessel vessel in thrusting)
            SwitchToPhysics(vessel, engineManaged: true);
    }

    /// <summary>How one PHYSICS particle's chunk ended (Task 11, design record
    /// §9.6). <see cref="None"/> is the overwhelming case: it is still flying
    /// at the chunk boundary.</summary>
    private enum DebrisEnding
    {
        None,

        /// <summary>Ablated below <see cref="MinParticleMassKg"/>.</summary>
        BurnedUp,

        /// <summary>Crossed <see cref="CelestialBody.SurfaceRadiusAt"/>.</summary>
        Impacted,
    }

    /// <summary>
    /// One PHYSICS particle's staged chunk — everything the commit phase needs
    /// and nothing it does not, so no particle is touched until every vessel
    /// has also survived its integration (the atomicity rule the vessel
    /// staging follows).
    /// </summary>
    /// <param name="Previous">The position the LAST travelled substep started
    /// at — chunk-grained on commit, exactly like
    /// <see cref="Vessel.PreviousPhysicsPosition"/>.</param>
    /// <param name="Segments">How many of this chunk's substep segments the
    /// particle actually travelled: <c>ticks</c> unless it ended early. The
    /// swept narrowphase may only use segments below this — past it the
    /// particle no longer exists, and its padded path samples are frozen
    /// copies rather than a trajectory.</param>
    private readonly record struct StagedParticle(
        DebrisField Field, DebrisParticle Particle,
        Vec3d Position, Vec3d Velocity, Vec3d Previous,
        double MassKg, double RadiusMeters, int Segments, DebrisEnding Ending,
        OrbitalState? WindowRoot = null);

    private void StepBy(long ticks, NBodyWindow? window = null)
    {
        _activeDebrisScratch.Clear();
        _stagedDebrisScratch.Clear();
        _debrisPathScratch.Clear();
        _workChunks++;
        double dt = _clock.FixedDeltaTime;
        long startTick = _clock.TickCount;
        if (window is not null && (AnyPhysicsVessel || AnyPhysicsDebris)) window.PrepareGravityFrames(startTick);

        // Debris broadphase (design record §9.4, addendum §4/B7), run at the
        // CHUNK boundary, before anything integrates: it reads every physics
        // vessel's chunk-start state, so it has to come first, and its output
        // is pure DECISIONS — no particle is touched until the commit phase
        // below, for exactly the atomicity reason the vessel staging has.
        PlanDebrisChunk(
            ticks * dt,
            out List<(DebrisField Field, DebrisParticle Particle, OrbitalState State)>? promotions,
            out List<(DebrisField Field, DebrisParticle Particle, OrbitalElements Elements)>? demotions,
            out List<(DebrisField Field, DebrisParticle Particle, Vec3d Position, Vec3d Velocity)>? active);

        // PHYSICS-mode debris, same substep cadence and the same stage-then-
        // commit discipline as the vessels below (design record §9.4 step 4).
        // Debris are TEST PARTICLES (§9.1): gravity from the SOI parent only —
        // they feel no vessel and no other particle — plus atmospheric drag,
        // which is the one force that can act on them at bubble range. There is
        // no thrust and no attitude, so this is the point-mass overload.
        //
        // BEFORE the vessels, and recording every substep boundary rather than
        // just the last (Task 10). The swept narrowphase (§9.5) tests the
        // vessel's substep segment against the particle's segment over THE SAME
        // window [t, t+h], so one of the two has to be fully known before the
        // other is stepped. Debris is the one that can go first, and not by
        // accident: the coupling between them is strictly one-way — a particle
        // is a test particle and feels nothing from the vessel, while the
        // vessel feels the particle only through the hit impulse. So a
        // particle's trajectory is identical whether or not it is struck, and
        // computing it first is exact rather than an approximation. (The
        // vessel's own segment is tracked locally in its loop below;
        // Vessel.PreviousPhysicsPosition is chunk-grained and would be the
        // wrong window at any chunk longer than one tick.)
        // Index-aligned with `active`, one entry per active particle.
        List<StagedParticle>? stagedDebris = null;
        // Flat, stride debrisSamples: particle a's boundary i is at
        // a*debrisSamples + i, i ∈ [0, ticks]. `active` is non-empty only when
        // a particle is already integrating or a physics vessel is promoting
        // one, and BOTH of those cap the chunk at PhysicsChunkTicks in Advance
        // — so this is at most 5 samples per particle. `checked` says so out
        // loud rather than trusting that argument to survive future edits.
        // The MASS rides along (Task 11): a particle ablating through the
        // chunk is lighter at the end of it than at the start, and the impulse
        // it delivers to a vessel is the mass it had at the instant it hit.
        List<(Vec3d Position, Vec3d Velocity, double Mass)>? debrisPath = null;
        int debrisSamples = active is null ? 0 : checked((int)ticks + 1);
        if (active is not null)
        {
            debrisPath = _debrisPathScratch;
            debrisPath.EnsureCapacity(active.Count * debrisSamples);
            foreach ((DebrisField field, DebrisParticle particle,
                      Vec3d startPosition, Vec3d startVelocity) in active)
            {
                CelestialBody parent = field.Parent;
                Vec3d parentSpin = parent.Rotation?.AngularVelocity ?? Vec3d.Zero;
                PhysicsIntegrator.DragEnvironment? drag =
                    particle.DragArea > 0.0 && parent.Atmosphere is { } atmosphere
                        ? new PhysicsIntegrator.DragEnvironment(
                            atmosphere, parent.Radius, parentSpin, particle.DragArea)
                        : null;
                var debrisState = new PhysicsIntegrator.PhysicsState(
                    startPosition, startVelocity, particle.MassKg);
                double particleRadius = particle.RadiusMeters;
                var ending = DebrisEnding.None;
                Vec3d previous = startPosition;
                int segments = 0;
                OrbitalState? rootResult = null;
                debrisPath.Add(
                    (debrisState.Position, debrisState.Velocity, debrisState.Mass));
                for (long i = 0; i < ticks; i++)
                {
                    Vec3d segmentStart = debrisState.Position;
                    _workParticleSubsteps++;
                    if (window is null)
                        debrisState = PhysicsIntegrator.Step(debrisState, parent.GravitationalParameter,
                            Vec3d.UnitX, 0.0, DebrisExhaustVelocity, drag, dt);
                    else
                    {
                        var gravity = window.GravityFor(parent, rootCoordinates: true);
                        OrbitalState parentStart = gravity.ParentState(0);
                        OrbitalState root = particle.WindowRootStateInternal ??
                            new OrbitalState(parentStart.Position + debrisState.Position, parentStart.Velocity + debrisState.Velocity);
                        var integrated = PhysicsIntegrator.StepWithWindowGravity(
                            new PhysicsIntegrator.PhysicsState(root.Position, root.Velocity, debrisState.Mass),
                            parent.GravitationalParameter, Vec3d.UnitX, 0, DebrisExhaustVelocity, drag, dt, gravity);
                        rootResult = new OrbitalState(integrated.Position, integrated.Velocity);
                        OrbitalState parentEnd = gravity.ParentState(1);
                        debrisState = new PhysicsIntegrator.PhysicsState(integrated.Position - parentEnd.Position,
                            integrated.Velocity - parentEnd.Velocity, integrated.Mass);
                    }

                    // Surface crossing (design record §9.6) — the VESSEL
                    // touchdown test, verbatim, against the same surface of
                    // record (SurfaceRadiusAt, with the sphere-only fast path).
                    // A particle has no LANDED mode: it either craters the body
                    // or vanishes, both at the commit below.
                    double surfaceRadius = parent.Radius;
                    if (parent.HasElevatedSurface)
                    {
                        double tSubstep = _clock.ToSeconds(new SimTime(startTick + i + 1));
                        Vec3d substepBodyFixed = parent.Rotation is { } spin
                            ? spin.ToBodyFixed(debrisState.Position, tSubstep)
                            : debrisState.Position;
                        surfaceRadius = parent.SurfaceRadiusAt(substepBodyFixed);
                    }
                    if (debrisState.Position.Length <= surfaceRadius)
                    {
                        ending = DebrisEnding.Impacted;
                    }
                    else
                    {
                        // Ablation (§9.6), sampled at the substep BOUNDARY —
                        // the peak-q cadence, and excluded on the crossing
                        // substep for the same reason peak q is: that state is
                        // below the analytic surface, where the density profile
                        // extrapolates non-physically.
                        //
                        // The (mass, radius) pair is the whole recurrence: the
                        // area is π·R² of the CURRENT radius, and the radius
                        // follows the mass at constant density. Both are
                        // carried across chunk boundaries by AblateInternal, so
                        // the curve does not depend on the chunking.
                        if (parent.Atmosphere is { } air)
                        {
                            double density = air.DensityAt(
                                debrisState.Position.Length - parent.Radius);
                            if (density > 0.0)
                            {
                                double airSpeed = AtmospherePhysics.AirRelativeVelocity(
                                    debrisState.Position, debrisState.Velocity,
                                    parentSpin).Length;
                                double area = Math.PI * particleRadius * particleRadius;
                                double loss = AblationCoefficient * area
                                    * AtmospherePhysics.HeatFluxProxy(density, airSpeed) * dt;
                                // Clamped at zero: a particle that ablated past
                                // nothing in a single substep has no mass and
                                // no radius left, and must never hand a
                                // NEGATIVE mass to the swept narrowphase,
                                // which may read this very boundary for its
                                // impulse. BurnedUp fires either way below.
                                double ablated = Math.Max(debrisState.Mass - loss, 0.0);
                                particleRadius = DebrisParticle.AblatedRadius(
                                    particleRadius, ablated, debrisState.Mass);
                                debrisState = debrisState with { Mass = ablated };
                                if (ablated < MinParticleMassKg)
                                    ending = DebrisEnding.BurnedUp;
                            }
                        }
                    }

                    debrisPath.Add(
                        (debrisState.Position, debrisState.Velocity, debrisState.Mass));
                    previous = segmentStart;
                    segments = (int)i + 1;
                    if (ending != DebrisEnding.None)
                        break;
                }
                // Pad the stride so the flat indexing above stays valid for a
                // particle that ended early. The padding is a frozen copy of
                // the terminal boundary, never a trajectory — the narrowphase
                // is barred from those segments by `Segments`, not by the
                // values.
                for (int i = segments; i < (int)ticks; i++)
                    debrisPath.Add(debrisPath[^1]);

                (stagedDebris ??= _stagedDebrisScratch).Add(new StagedParticle(
                    field, particle, debrisState.Position, debrisState.Velocity, previous,
                        debrisState.Mass, particleRadius, segments, ending, rootResult));
            }
        }
        // Hits staged, never applied in place (atomicity, same rule as the
        // vessel staging): a depletion throw later in this chunk must leave
        // every particle exactly as it was. `debrisConsumed` is the in-flight
        // half of that — a particle already claimed this chunk must not be
        // claimed again by a later substep or a second vessel — parallel to
        // `active` so no set or dictionary is consulted (Invariant 6).
        List<(DebrisField Field, DebrisParticle Particle, DebrisImpactEventArgs Args)>?
            hits = null;
        bool[]? debrisConsumed = active is null ? null : new bool[active.Count];

        // Integrate FIRST, mutate nothing until every vessel succeeds: a
        // depletion throw must leave the clock and all vessels exactly as
        // they were (atomicity — review wf_54df589b-40a). Atmospheric peaks
        // accumulate in locals for the same reason.
        List<(Vessel Vessel, PhysicsIntegrator.PhysicsState State, long? LandedAtTick,
              long? ExitAtTick, OrbitalElements ExitElements,
              double PeakQ, double PeakHeat, AttitudeState? Attitude)>? staged = null;
        foreach (Vessel vessel in _vessels)
        {
            if (vessel.Mode != VesselMode.Physics)
                continue;
            Vec3d angularVelocity = vessel.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero;
            PhysicsIntegrator.DragEnvironment? drag =
                (vessel.DragArea > 0.0 || vessel.Aerodynamics is not null) && vessel.Parent.Atmosphere is { } dragAtmosphere
                    ? new PhysicsIntegrator.DragEnvironment(
                        dragAtmosphere, vessel.Parent.Radius, angularVelocity,
                        vessel.DragArea)
                    : null;
            var state = new PhysicsIntegrator.PhysicsState(
                vessel.PhysicsPosition, vessel.PhysicsVelocity, vessel.MassKg);
            // Attitude rides the SAME RK4 (Phase 10): one integrator advances
            // the whole state, so translation and rotation can never land on
            // different ticks. A vessel with no tensor never enters this path
            // and its arithmetic is untouched (decision 8).
            bool hasAttitude = vessel.Inertia is not null;
            var rigid = new PhysicsIntegrator.RigidState(
                state, vessel.Orientation, vessel.AngularVelocityBody);
            var rigidProperties = new PhysicsIntegrator.RigidProperties(
                vessel.Inertia ?? default, vessel.CenterOfMass, vessel.ThrusterSpan,
                vessel.ControlTorque, vessel.CenterOfPressure, vessel.Aerodynamics);
            long? landedAtTick = null;
            long? exitAtTick = null;
            OrbitalElements exitElements = default;
            double peakQ = 0.0;
            double peakHeat = 0.0;
            for (long i = 0; i < ticks; i++)
            {
                // The vessel's own end of the swept test's segment. Tracked
                // here, per substep, and NOT read from
                // Vessel.PreviousPhysicsPosition, which is chunk-grained: at
                // four ticks per chunk that endpoint is up to four substeps
                // stale, which is exactly the tunnelling §9.5 exists to stop.
                Vec3d segmentStart = state.Position;
                if (hasAttitude)
                {
                    rigid = window is null ? PhysicsIntegrator.Step(
                        rigid, vessel.Parent.GravitationalParameter, rigidProperties,
                        vessel.ThrustDirection, vessel.ThrustNewtons, vessel.ExhaustVelocity,
                        drag, dt) : PhysicsIntegrator.StepWithWindowGravity(rigid, vessel.Parent.GravitationalParameter, rigidProperties,
                            vessel.ThrustDirection, vessel.ThrustNewtons, vessel.ExhaustVelocity, drag, dt,
                            window.GravityFor(vessel.Parent, rootCoordinates: false));
                    state = rigid.Linear;
                }
                else
                {
                    state = window is null ? PhysicsIntegrator.Step(
                        state, vessel.Parent.GravitationalParameter,
                        vessel.ThrustDirection, vessel.ThrustNewtons, vessel.ExhaustVelocity,
                        drag, dt) : PhysicsIntegrator.StepWithWindowGravity(state, vessel.Parent.GravitationalParameter,
                            vessel.ThrustDirection, vessel.ThrustNewtons, vessel.ExhaustVelocity, drag, dt,
                            window.GravityFor(vessel.Parent, rootCoordinates: false));
                }
                // Touchdown (Phase 7; surface generalized by Phase 9b):
                // the surface of record is SurfaceRadiusAt — the datum
                // sphere unless the body has terrain or an ocean, in which
                // case the crossing costs one HeightAt per substep (fast
                // path keeps sphere-only bodies bit-identical to Phase 7).
                // Stop integrating this vessel at the substep that crossed.
                double surfaceRadius = vessel.Parent.Radius;
                if (vessel.Parent.HasElevatedSurface)
                {
                    double tSubstep = _clock.ToSeconds(
                        new SimTime(_clock.TickCount + i + 1));
                    Vec3d substepBodyFixed = vessel.Parent.Rotation is { } spin
                        ? spin.ToBodyFixed(state.Position, tSubstep)
                        : state.Position;
                    surfaceRadius = vessel.Parent.SurfaceRadiusAt(substepBodyFixed);
                }
                if (vessel.GroundContactPoints.Count > 0
                    ? GroundClearance(vessel, state.Position, hasAttitude ? rigid.Orientation : vessel.Orientation,
                        _clock.ToSeconds(new SimTime(_clock.TickCount + i + 1)), out _) <= 0
                    : state.Position.Length <= surfaceRadius)
                {
                    landedAtTick = _clock.TickCount + i + 1;
                    break;
                }
                // Auto return to rails (§38), detected at the substep that
                // crossed so the tick is warp-independent — the same shape as
                // touchdown above. Integration stops here; the conic is
                // recovered from THIS state, epoch'd at THIS tick.
                if (window is null && CanAutoExit(vessel, state.Position, state.Velocity)
                    && TryRecoverConic(vessel, state, _clock.TickCount + i + 1, out OrbitalElements recovered))
                {
                    exitAtTick = _clock.TickCount + i + 1;
                    exitElements = recovered;
                    break;
                }
                // Peak q / heat-flux tracking (Phase 8): sampled at every
                // substep boundary while inside the atmosphere, independent
                // of DragArea (mirrors the uniform forced-entry rule). The
                // touchdown-crossing substep is excluded above — its state
                // is below the analytic surface, where the density profile
                // would extrapolate non-physically.
                if (vessel.Parent.Atmosphere is { } atmosphere)
                {
                    double density = atmosphere.DensityAt(
                        state.Position.Length - vessel.Parent.Radius);
                    if (density > 0.0)
                    {
                        double airSpeed = AtmospherePhysics.AirRelativeVelocity(
                            state.Position, state.Velocity, angularVelocity).Length;
                        peakQ = Math.Max(peakQ,
                            AtmospherePhysics.DynamicPressure(density, airSpeed));
                        peakHeat = Math.Max(peakHeat,
                            AtmospherePhysics.HeatFluxProxy(density, airSpeed));
                    }
                }
                // Swept debris narrowphase (design record §9.5, addendum
                // B14/B17/B18) — the peak-q cadence and the peak-q position in
                // the loop, for the same reason: per SUBSTEP, because per tick
                // is too coarse for kilometre-per-second closing speeds. It
                // runs after the peak-q sample so an impulse cannot contaminate
                // this substep's q, and after the touchdown/auto-exit branches
                // so a vessel that has already stopped integrating is not
                // handed a segment it never travelled.
                //
                // ORDER, when more than one hit lands in one chunk. Particles
                // are taken in `active` order, which PlanDebrisChunk fixes at
                // field id then particle id; several hitting in the SAME
                // substep are all tested against this substep's single vessel
                // segment (an impulse changes where the vessel goes NEXT, not
                // where it has already been) and their impulses accumulate in
                // the order they were tested. Across vessels the loop is
                // vessel-major, so a particle that would strike two vessels in
                // one chunk is claimed by the earlier-REGISTERED one even if
                // the other's hit is at an earlier substep — deterministic,
                // and a stated simplification rather than an oversight: the
                // exact case needs two physics vessels inside one 50 km bubble
                // and one particle threading both in four ticks.
                if (debrisPath is not null)
                {
                    double contactRadius = vessel.CollisionRadius;
                    // Substep index as int: `active` non-empty caps the chunk
                    // at PhysicsChunkTicks, so i is in [0, 4). See debrisPath.
                    int sample = (int)i;
                    for (int a = 0; a < active!.Count; a++)
                    {
                        if (debrisConsumed![a])
                            continue;
                        // PRECEDENCE, pinned (Task 11). A particle that burned
                        // up or hit the ground during segment `k` travelled
                        // segments 0..k and no further, so it is still a legal
                        // target on every one of them — including k itself,
                        // where both endings are live at once — and is simply
                        // absent afterwards. A vessel claiming it on any of
                        // those segments WINS: the staged ending is discarded
                        // at the commit below (see the terminal stage), so the
                        // particle is consumed exactly once, by exactly one
                        // mechanism, and a rock caught mid-air never also
                        // craters the planet.
                        if (sample >= stagedDebris![a].Segments)
                            continue;
                        (DebrisField field, DebrisParticle particle, _, _) = active[a];
                        // Positions on both sides are PARENT-RELATIVE, so they
                        // are only comparable under a shared parent (Invariant
                        // 3). A particle around another body is not near this
                        // vessel in any sense the subtraction would report.
                        bool sameParent = ReferenceEquals(field.Parent, vessel.Parent);
                        if (!sameParent && window is null)
                            continue;
                        int start = a * debrisSamples + sample;
                        Vec3d particleStart = debrisPath[start].Position;
                        Vec3d particleEnd = debrisPath[start + 1].Position;
                        Vec3d particleVelocity = debrisPath[start + 1].Velocity;
                        if (!sameParent)
                        {
                            var debrisFrame = window!.GravityFor(field.Parent, rootCoordinates: true);
                            var vesselFrame = window.GravityFor(vessel.Parent, rootCoordinates: false);
                            particleStart += debrisFrame.ParentState(0).Position - vesselFrame.ParentState(0).Position;
                            particleEnd += debrisFrame.ParentState(1).Position - vesselFrame.ParentState(1).Position;
                            particleVelocity += debrisFrame.ParentState(1).Velocity - vesselFrame.ParentState(1).Velocity;
                        }
                        if (!TrySweptContact(
                                segmentStart, state.Position,
                                particleStart, particleEnd,
                                contactRadius + particle.RadiusMeters,
                                out _, out Vec3d separation))
                            continue;

                        // Velocities at the substep's END — the instant the
                        // impulse is applied at, so the momentum transfer and
                        // the state it is applied to are the same instant. The
                        // MASS is read at the same boundary for the same
                        // reason (Task 11): a particle half burned away carries
                        // half the momentum, and particle.MassKg is still the
                        // chunk-START mass until the commit below runs.
                        Vec3d relativeVelocity =
                            particleVelocity - state.Velocity;
                        double particleMass = debrisPath[start + 1].Mass;
                        // The arm runs from the vessel's centre of mass (which
                        // is what PhysicsPosition tracks) to the closest-
                        // approach point; `separation` is vessel MINUS
                        // particle, so the arm is its negation.
                        Vec3d armInertial = -separation;
                        Vec3d armBody = armInertial;
                        state = state with
                        {
                            Velocity = state.Velocity + ImpulseDeltaV(
                                relativeVelocity, particleMass, state.Mass),
                        };
                        // Angular only for a vessel that HAS rotational
                        // inertia (B14). A tensor-less vessel has no attitude
                        // at all (Phase 10 decision 8) — its orientation is
                        // pinned to identity, which is also why armBody needs
                        // no rotation in that branch. This is the same
                        // predicate as `hasAttitude` above (nothing can change
                        // the tensor mid-chunk), which is what makes writing
                        // `rigid` here safe: it is only live on this branch.
                        if (vessel.Inertia is { } inertia)
                        {
                            QuatD toBody = rigid.Orientation.Conjugate();
                            armBody = toBody.Rotate(armInertial);
                            Vec3d deltaOmega = ImpulseDeltaOmegaBody(
                                inertia, armBody,
                                toBody.Rotate(relativeVelocity * particleMass));
                            rigid = new PhysicsIntegrator.RigidState(
                                state, rigid.Orientation,
                                rigid.AngularVelocityBody + deltaOmega);
                        }
                        debrisConsumed[a] = true;
                        (hits ??= []).Add((field, particle, new DebrisImpactEventArgs(
                            vessel, particle.Id, field.Id, relativeVelocity.Length,
                            relativeVelocity, particleMass,
                            vessel.CenterOfMass + armBody)));
                    }
                }
            }
            (staged ??= []).Add((vessel, state, landedAtTick, exitAtTick, exitElements,
                peakQ, peakHeat, hasAttitude ? rigid.Attitude : null));
        }

        _clock.Advance(ticks);
        window?.CommitPrepared();
        // Everything below that can touch _touchdownQueue is wrapped in one
        // try/finally: whatever throws — a landing snap, UpdateSoiParent, or
        // a Touchdown handler itself (NOT caught; deterministic propagation
        // is the contract) — the finally still runs and clears the field.
        // Without this, an exception between "queue a landing" and "drain
        // the queue" would leave stale entries that a LATER, unrelated
        // StepBy call would append onto and then fire alongside its own
        // fresh ones — a cross-call double-fire (self-review, Task 7).
        try
        {
            if (staged is not null)
            {
                foreach ((Vessel vessel, PhysicsIntegrator.PhysicsState state, long? landedTick,
                          long? exitTick, OrbitalElements exitElements,
                          double peakQ, double peakHeat, AttitudeState? attitude) in staged)
                {
                    vessel.RecordAtmosphericPeaks(peakQ, peakHeat);
                    if (landedTick is not { } tick)
                    {
                        if (attitude is { } stepped)
                            vessel.StepPhysics(state.Position, state.Velocity, state.Mass, stepped);
                        else
                            vessel.StepPhysics(state.Position, state.Velocity, state.Mass);
                        if (exitTick is not null)
                        {
                            vessel.EnterRails(exitElements);
                            vessel.SetModeAuthority(true);
                            RescheduleTransition(vessel);
                        }
                        continue;
                    }
                    // Snap radially to the surface and freeze into the rotating
                    // frame at the touchdown tick's time — the ground then
                    // carries the vessel for the rest of the chunk.
                    double tTouchdown = _clock.ToSeconds(new SimTime(tick));
                    double snapRadius = vessel.Parent.Radius;
                    if (vessel.Parent.HasElevatedSurface)
                    {
                        Vec3d touchdownBodyFixed = vessel.Parent.Rotation is { } spin
                            ? spin.ToBodyFixed(state.Position, tTouchdown)
                            : state.Position;
                        snapRadius = vessel.Parent.SurfaceRadiusAt(touchdownBodyFixed);
                    }
                    QuatD contactOrientation = attitude?.Orientation ?? vessel.Orientation;
                    Vec3d snapped = vessel.GroundContactPoints.Count == 0 ? state.Position.Normalized() * snapRadius
                        : SeatGround(vessel, state.Position, contactOrientation, tTouchdown);
                    Vec3d angular = vessel.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero;
                    Vec3d contactArm = Vec3d.Zero;
                    if (vessel.GroundContactPoints.Count > 0)
                        GroundClearance(vessel, snapped, contactOrientation, tTouchdown, out contactArm);
                    Vec3d contactVelocity = state.Velocity + Vec3d.Cross(
                        contactOrientation.Rotate(attitude?.AngularVelocityBody ?? Vec3d.Zero), contactArm);
                    double impactSpeed = AtmospherePhysics.AirRelativeVelocity(
                        snapped + contactArm, contactVelocity, angular).Length;
                    Vec3d bodyFixed = vessel.Parent.Rotation is { } rotation
                        ? rotation.ToBodyFixed(snapped, tTouchdown)
                        : snapped;
                    if (attitude is { } touchdownAttitude)
                        vessel.StepPhysics(snapped, state.Velocity, state.Mass, touchdownAttitude);
                    else
                        vessel.StepPhysics(snapped, state.Velocity, state.Mass);
                    // Freeze the POSE into the rotating frame exactly as the
                    // position is frozen: from here the ground carries both, and
                    // the vessel turns with the planet at any warp (decision 7).
                    // The engine does not stand it upright — that is a game rule.
                    QuatD bodyFixedOrientation = vessel.Parent.Rotation is { } spinAtTouchdown
                        ? spinAtTouchdown.OrientationAt(tTouchdown).Conjugate() * vessel.Orientation
                        : vessel.Orientation;
                    vessel.EnterLanded(bodyFixed, impactSpeed, bodyFixedOrientation);
                    RescheduleTransition(vessel);   // cancels any pending event
                    // Queued now (this vessel's own physics numbers, right where
                    // they are all in scope); RAISED only after every vessel below
                    // is settled — see the drain below and the Touchdown doc.
                    _touchdownQueue.Add(new TouchdownEventArgs(
                        vessel, vessel.Parent, bodyFixed.Normalized(), impactSpeed,
                        vessel.MassKg, new SimTime(tick)));
                }
            }

            // Debris commit (design record §9.4, addendum §4/B7): nothing
            // above this line touched a particle, so a vessel depletion throw
            // discards the chunk's debris exactly as it discards the chunk's
            // vessels. Demotions before promotions, each list already ordered
            // by field id then particle id — the two sets are disjoint by
            // construction (a demotion candidate was PHYSICS at decision time
            // and a promotion candidate was RAILS), so the order between them
            // is presentational, not semantic.
            if (demotions is not null)
                foreach ((DebrisField field, DebrisParticle particle,
                          OrbitalElements elements) in demotions)
                {
                    field.DemoteParticleInternal(particle, elements);
                    // The second of the two moments a particle's rails conic
                    // comes into existence (spawn is the other): re-arm its
                    // forced entry against the elements it just came home on
                    // (Task 11). A particle that left the bubble on a
                    // ground-intersecting conic is a meteor from here.
                    RescheduleDebrisEntry(field, particle);
                }
            if (promotions is not null)
                foreach ((DebrisField field, DebrisParticle particle,
                          OrbitalState state) in promotions)
                {
                    field.PromoteParticleInternal(particle, state);
                    // Already in PHYSICS: its armed entry has nothing left to
                    // do. The handler would no-op on it anyway (it guards on
                    // mode), but leaving it queued would split a chunk at a
                    // tick with no work at it.
                    CancelDebrisEntryInternal(particle);
                }
            // Last, so a particle promoted THIS chunk keeps the integrated
            // state rather than the rails evaluation it entered with. The
            // ablated (mass, radius) pair commits alongside the state, in the
            // same pass and for the same reason: the next chunk's recurrence
            // starts from exactly what this one produced.
            if (stagedDebris is not null)
                foreach (StagedParticle stepped in stagedDebris)
                {
                    stepped.Particle.StepPhysicsInternal(
                        stepped.Position, stepped.Velocity, stepped.Previous);
                    stepped.Particle.SetWindowRootStateInternal(stepped.WindowRoot);
                    stepped.Particle.AblateInternal(
                        stepped.MassKg, stepped.RadiusMeters);
                }

            // Consumption (design record §9.5 step 3 and §9.6), LAST of the
            // debris commits so a claimed particle is stepped and then removed
            // rather than removed and then stepped. Marking and removing stay
            // two passes: the args/craters above already captured everything
            // the events need, but the flag is what RemoveConsumedInternal
            // reads, and it must be set on every claimed particle in a field
            // before that field is compacted once.
            //
            // One compaction per distinct field, in first-loss order — a list
            // scanned by reference, never a hash set, so the removal order is
            // a function of the claim order alone (Invariant 6).
            List<DebrisField>? compacted = null;
            List<(CelestialBody Body, Crater Crater)>? craters = null;
            // Atmospheric and surface endings (Task 11) FIRST, in `active`
            // order (field id, then particle id). A particle a vessel already
            // claimed is skipped outright — the pinned precedence: its ending
            // was staged before any vessel had been stepped, and the vessel
            // got there first.
            if (stagedDebris is not null)
                for (int a = 0; a < stagedDebris.Count; a++)
                {
                    StagedParticle ended = stagedDebris[a];
                    if (ended.Ending == DebrisEnding.None || debrisConsumed![a])
                        continue;
                    if (ended.Ending == DebrisEnding.Impacted
                        && ended.MassKg > CraterMassThresholdKg)
                        (craters ??= []).Add(
                            (ended.Field.Parent, ImpactCrater(ended, startTick)));
                    if (ended.Ending == DebrisEnding.Impacted) _scenarioImpact?.Invoke(ended.Field.Parent, _clock.Now);
                    ClaimParticle(ended.Field, ended.Particle, ref compacted);
                }
            if (hits is not null)
                foreach ((DebrisField field, DebrisParticle particle,
                          DebrisImpactEventArgs args) in hits)
                {
                    _debrisImpactQueue.Add(args);
                    ClaimParticle(field, particle, ref compacted);
                }
            if (compacted is not null)
                foreach (DebrisField field in compacted)
                    field.RemoveConsumedInternal();

            // Safety net (physics vessels rely on it; rails vessels normally
            // hand off via their scheduled transition events instead).
            foreach (Vessel vessel in _vessels)
                UpdateSoiParent(vessel);

            // Debris craters (design record §9.6, Task 11), applied at END of
            // step: every vessel's state AND the SOI safety net are settled,
            // so the re-seat BodyStateController performs for each crater
            // cannot re-enter a chokepoint that is still mid-mutation. Ordered
            // by the staging above, which is `active` order, so which crater
            // lands first — and therefore which one the 64-per-body cap evicts
            // — is a function of field id and particle id alone (Invariant 6).
            // Null sink (a controller nobody attached a BodyStateController
            // to) simply leaves no marks, exactly like a null debris source.
            if (craters is not null && _debrisCraterSink is { } craterSink)
                foreach ((CelestialBody body, Crater crater) in craters)
                    craterSink(body, crater);

            // Drain AFTER the SOI safety net above: every vessel's state for
            // this step — position, mode, SOI parent — is fully settled
            // before any handler runs (addendum §3.4).
            if (_touchdownQueue.Count > 0)
            {
                // Snapshot-then-clear BEFORE invoking anything: if a handler
                // throws (NOT caught — deterministic propagation is the
                // contract), the field is already empty, not merely "about
                // to be cleared".
                TouchdownEventArgs[] due = [.. _touchdownQueue];
                _touchdownQueue.Clear();
                foreach (TouchdownEventArgs args in due)
                    if (_vessels.Contains(args.Vessel))   // a handler may Remove a later entry (Phase 8)
                        Touchdown?.Invoke(args);
            }

            // Debris impacts, drained the same way and for the same reasons
            // (design record §9.5 step 4, addendum B15), after touchdowns so a
            // handler watching both for one vessel sees the mode change first.
            if (_debrisImpactQueue.Count > 0)
            {
                DebrisImpactEventArgs[] due = [.. _debrisImpactQueue];
                _debrisImpactQueue.Clear();
                foreach (DebrisImpactEventArgs args in due)
                    if (_vessels.Contains(args.Vessel))
                        DebrisImpact?.Invoke(args);
            }
        }
        finally
        {
            _touchdownQueue.Clear();
            _debrisImpactQueue.Clear();
        }
    }

    /// <summary>
    /// Marks one particle claimed and queues its owning field for the single
    /// end-of-commit compaction — the shared tail of all three ways a particle
    /// can leave a chunk (a vessel hit, burning up, striking the surface).
    /// </summary>
    /// <remarks>
    /// Also cancels whatever forced entry the particle had armed: a removed
    /// thing takes its crossing event with it, the same invariant Task 8
    /// pinned for a vessel's debris-band crossing. Without it the scheduler
    /// keeps a handle to an object nothing else holds, and every meteor that
    /// ever fell leaves a chunk split behind at a tick with no work at it.
    /// </remarks>
    private void ClaimParticle(
        DebrisField field, DebrisParticle particle, ref List<DebrisField>? compacted)
    {
        particle.MarkConsumedInternal();
        CancelDebrisEntryInternal(particle);
        compacted ??= [];
        if (!compacted.Contains(field))
            compacted.Add(field);
    }

    /// <summary>
    /// The crater one above-threshold surface impact leaves (design record
    /// §9.6): <see cref="CraterScaling.FromImpact"/> at the impact point, with
    /// the AIR-RELATIVE impact speed and the parent's own surface gravity —
    /// exactly the three numbers <see cref="TouchdownEventArgs"/> reports for a
    /// vessel, so a debris crater and a game-side crater built from a
    /// touchdown are the same computation on the same inputs.
    /// </summary>
    /// <remarks>
    /// The direction is the impact point's body-fixed direction at the impact
    /// TICK, not the chunk's end — a fast-spinning body turns measurably in
    /// four ticks, and the crater belongs where the rock actually hit.
    /// Whether the result is legal is <see cref="CraterValidation.ClampToBounds"/>'s
    /// business, downstream: this method reports the physics and clamps
    /// nothing.
    /// </remarks>
    private Crater ImpactCrater(in StagedParticle staged, long startTick)
    {
        CelestialBody parent = staged.Field.Parent;
        double tImpact = _clock.ToSeconds(new SimTime(startTick + staged.Segments));
        Vec3d angular = parent.Rotation?.AngularVelocity ?? Vec3d.Zero;
        double impactSpeed = AtmospherePhysics.AirRelativeVelocity(
            staged.Position, staged.Velocity, angular).Length;
        Vec3d bodyFixed = parent.Rotation is { } rotation
            ? rotation.ToBodyFixed(staged.Position, tImpact)
            : staged.Position;
        double surfaceGravity =
            parent.GravitationalParameter / (parent.Radius * parent.Radius);
        return CraterScaling.FromImpact(
            bodyFixed.Normalized(), staged.MassKg, impactSpeed, surfaceGravity);
    }

    /// <summary>
    /// One chunk's debris broadphase (design record §9.4): decides which rails
    /// particles enter PHYSICS, which physics particles come home, and which
    /// physics particles integrate this chunk. Decides ONLY — every mutation
    /// happens in <see cref="StepBy"/>'s commit phase.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Cost.</b> A field no physics vessel is near costs one integer test
    /// (its PHYSICS count, for the demotion pass) plus, per physics vessel
    /// around its parent, one interval comparison against
    /// [<see cref="DebrisField.MinRadius"/>, <see cref="DebrisField.MaxRadius"/>]
    /// — and nothing else, at any warp. No particle is read, no orbit is
    /// evaluated, no list is allocated. That is design record §9.2's "a
    /// 2048-particle ring that nobody is near costs approximately zero",
    /// verbatim, and it holds per CHUNK, not per tick.
    /// </para>
    /// <para>
    /// <b>The vessel's radial reach.</b> <c>[r − bound, r + bound]</c> with
    /// <c>bound = |v|·chunkSeconds·<see cref="DebrisChunkTravelSafety"/> +
    /// <see cref="BubbleRadius"/></c>, taken at the chunk-start state. This is
    /// the window the candidate scan runs over: a particle outside it cannot
    /// share a radius with the vessel at any point in the chunk, and radius is
    /// the only thing a cached Kepler interval knows.
    /// </para>
    /// <para>
    /// <b>Determinism.</b> Fields come from a <see cref="List{T}"/> in spawn
    /// order, particles from a <see cref="List{T}"/> in id order, and the
    /// merged candidate set is sorted before use — so promotion and demotion
    /// order is field id then particle id regardless of how many physics
    /// vessels there are, which one is registered first, or which one's scan
    /// happened to admit a given particle. No hash container is iterated
    /// anywhere on this path.
    /// </para>
    /// </remarks>
    private void PlanDebrisChunk(
        double chunkSeconds,
        out List<(DebrisField Field, DebrisParticle Particle, OrbitalState State)>? promotions,
        out List<(DebrisField Field, DebrisParticle Particle, OrbitalElements Elements)>? demotions,
        out List<(DebrisField Field, DebrisParticle Particle, Vec3d Position, Vec3d Velocity)>? active)
    {
        promotions = null;
        demotions = null;
        active = null;
        if (_debrisSource is not { } source)
            return;
        IReadOnlyList<DebrisField> fields = source();
        if (fields.Count == 0)
            return;

        // Every physics vessel's chunk reach, computed once. Almost always
        // empty or one entry; null when empty so the common "no vessel is
        // integrating" case allocates nothing.
        //
        // Stored as (radius, half-width) rather than a finished interval,
        // because the last term of the half-width is PER FIELD: a particle
        // satisfying the bubble test (centre distance < BubbleRadius +
        // particle.RadiusMeters) can be that far away in RADIUS too, so the
        // window has to carry the field's largest particle radius or filters 1
        // and 2 stop being a superset of filter 3 (task review fix round 1,
        // finding 1 — see DebrisField.MaxParticleRadiusInternal).
        _debrisReachScratch.Clear();
        List<(Vessel Vessel, double Radius, double HalfWidth)>? reach = null;
        foreach (Vessel vessel in _vessels)
        {
            if (vessel.Mode != VesselMode.Physics)
                continue;
            (reach ??= _debrisReachScratch).Add((
                vessel,
                vessel.PhysicsPosition.Length,
                vessel.PhysicsVelocity.Length * chunkSeconds * DebrisChunkTravelSafety
                    + BubbleRadius));
        }

        double t = _clock.CurrentSeconds;

        // ---- pass A: demotion, and the surviving PHYSICS set.
        //
        // Deliberately NOT gated on the band test. A particle that is already
        // integrating must be able to come home even if its field's band no
        // longer overlaps anything (its own orbit may have carried it right
        // out of the band, which is precisely what widened the band), and it
        // must come home when the last physics vessel disappears, when a
        // vessel switches to rails, or when it is simply left behind.
        foreach (DebrisField field in fields)
        {
            if (field.PhysicsParticleCountInternal == 0)
                continue;
            CelestialBody parent = field.Parent;
            // Hoisted per field: CelestialBody.HighestSurfaceRadius walks the crater list.
            double physicsFloor = DebrisPhysicsFloor(parent);
            IReadOnlyList<DebrisParticle> particles = field.Particles;
            for (int i = 0; i < particles.Count; i++)
            {
                DebrisParticle particle = particles[i];
                if (particle.Mode != DebrisMode.Physics)
                    continue;
                // Hysteresis against the particle's OWN promotion radius, so
                // the keep-alive band is strictly wider than the promotion
                // bubble for any particle size (see the constant's docs).
                double keepRadius =
                    DebrisDemotionHysteresis * (BubbleRadius + particle.RadiusMeters);
                bool nearAVessel = false;
                if (reach is not null)
                {
                    foreach ((Vessel vessel, double _, double _) in reach)
                    {
                        if (!ReferenceEquals(vessel.Parent, parent))
                            continue;
                        if (Vec3d.DistanceSquared(vessel.PhysicsPosition, particle.PhysicsPosition)
                            < keepRadius * keepRadius)
                        {
                            nearAVessel = true;
                            break;
                        }
                    }
                }
                // A particle inside its parent's atmosphere — or below its
                // physics altitude — may NOT go back on rails, whatever the
                // vessels are doing (Task 11, design record §9.6): rails
                // represents neither the drag that is ablating it nor the
                // impact that will end it. This is the debris half of Phase
                // 7's rule, hysteresis and all, and it is what keeps a
                // meteor-shower particle integrating all the way to the
                // ground with no vessel anywhere near it.
                bool mayLeave = DebrisMayLeavePhysics(
                    parent, particle.PhysicsPosition.Length);
                // A conic that cannot be recovered from the exit state (the
                // unsupported parabolic band, a purely radial state) is not an
                // error and never throws out of a step: the particle simply
                // stays in PHYSICS, keeps integrating, and is retried at the
                // next chunk boundary — by which point its state has moved.
                //
                // TWO independent grounds for coming home, and the second is
                // the ESCAPE VALVE that stops the altitude test from being a
                // trap (review fix round 1, finding 2): a conic clear of both
                // the air and the ground needs no integration AT ALL, so it may
                // leave regardless of how low it is. Without it, a rails ring
                // around an airless body sitting between the surface and
                // PhysicsExitRadius — promoted by a passing vessel's bubble, or
                // by anything else — would integrate forever, holding every
                // chunk to PhysicsChunkTicks for the rest of the session while
                // never ablating, never dragging and never impacting. The
                // recovered conic is the honest thing to test: a PHYSICS
                // particle has no authoritative Orbit, and this is the same
                // conic it would come home ON.
                if (_nBodySource?.Invoke() is null && !nearAVessel &&
                    TryRecoverDebrisConic(particle, parent, t, out OrbitalElements exitElements) &&
                    (mayLeave || !DebrisNeedsPhysics(physicsFloor, exitElements.PeriapsisRadius)))
                {
                    (demotions ??= []).Add((field, particle, exitElements));
                    continue;
                }
                (active ??= _activeDebrisScratch).Add(
                    (field, particle, particle.PhysicsPosition, particle.PhysicsVelocity));
            }
        }

        // ---- pass B: promotion. Nothing to promote toward without a vessel.
        if (reach is null)
            return;

        List<int>? candidates = null;
        foreach (DebrisField field in fields)
        {
            CelestialBody parent = field.Parent;
            if (field.Particles.Count == 0)
                continue;

            // The field-dependent half of the radial window (finding 1). Read
            // once per field and applied to BOTH filters below, which have to
            // use the identical window or the cheaper one can reject something
            // the other would have admitted.
            double particleReach = field.MaxParticleRadiusInternal;

            // (1) Band test — the cheap one, per physics vessel around this
            //     field's parent. Almost always rejects the entire field.
            bool bandOverlaps = false;
            foreach ((Vessel vessel, double radius, double halfWidth) in reach)
            {
                if (!ReferenceEquals(vessel.Parent, parent))
                    continue;
                if (Overlaps(radius, halfWidth + particleReach, field))
                {
                    bandOverlaps = true;
                    break;
                }
            }
            if (!bandOverlaps)
                continue;

            // (2) Per-particle radial interval overlap, as a range scan over
            //     the field's periapsis-sorted index. Scans are merged across
            //     vessels (a union, not a hull, so a second vessel far away
            //     around the same parent does not drag the first one's window
            //     open) and then sorted, which both dedupes and fixes the
            //     iteration order at ascending particle id.
            (candidates ??= _debrisCandidateScratch).Clear();
            foreach ((Vessel vessel, double radius, double halfWidth) in reach)
            {
                if (!ReferenceEquals(vessel.Parent, parent))
                    continue;
                double reachWidth = halfWidth + particleReach;
                if (!Overlaps(radius, reachWidth, field))
                    continue;
                field.CollectRadialCandidatesInternal(
                    Math.Max(0.0, radius - reachWidth), radius + reachWidth, candidates);
            }
            if (candidates.Count == 0)
                continue;
            // Sorting is what makes the dedupe below correct, not merely tidy:
            // it is an ADJACENCY dedupe (skip == previousIndex), so duplicates
            // must be adjacent. Two vessels sharing a radius admit the same
            // particles twice, and promoting one twice double-counts
            // PhysicsParticleCountInternal — a counter that never returns to
            // zero, stranding the field in the "has physics particles" branch
            // and the chunk cap forever. Anything appended to `candidates`
            // after this line re-opens that bug.
            candidates.Sort();

            // (3) Bubble test. THIS is the only place a rails particle's
            //     position is ever computed — lazily, once per candidate per
            //     chunk, for the handful that survived both filters.
            int previousIndex = -1;
            for (int c = 0; c < candidates.Count; c++)
            {
                int index = candidates[c];
                if (index == previousIndex)
                    continue;               // admitted by more than one vessel's scan
                previousIndex = index;
                _workCandidates++;
                DebrisParticle particle = field.Particles[index];
                if (particle.Mode != DebrisMode.Rails)
                    continue;
                OrbitalState state = OrbitalMechanics.ToStateVectors(particle.Orbit, t);
                double bubble = BubbleRadius + particle.RadiusMeters;
                bool insideABubble = false;
                foreach ((Vessel vessel, double _, double _) in reach)
                {
                    if (!ReferenceEquals(vessel.Parent, parent))
                        continue;
                    if (Vec3d.DistanceSquared(vessel.PhysicsPosition, state.Position)
                        < bubble * bubble)
                    {
                        insideABubble = true;
                        break;
                    }
                }
                if (!insideABubble)
                    continue;
                (promotions ??= []).Add((field, particle, state));
                (active ??= _activeDebrisScratch).Add((field, particle, state.Position, state.Velocity));
            }
        }
    }

    /// <summary>
    /// Whether the radial window <c>[radius − halfWidth, radius + halfWidth]</c>
    /// overlaps <paramref name="field"/>'s band. ONE definition, called by both
    /// the band test and the candidate scan, so the two filters cannot drift
    /// apart — the scan's window being wider than the band test's would make
    /// the band test reject candidates the scan would have found (task review
    /// fix round 1, finding 1).
    /// </summary>
    private static bool Overlaps(double radius, double halfWidth, DebrisField field) =>
        Math.Max(0.0, radius - halfWidth) <= field.MaxRadius
        && field.MinRadius <= radius + halfWidth;

    /// <summary>
    /// A demoting particle's rails conic, recovered from its physics state at
    /// the chunk boundary. Mirrors <see cref="TryRecoverConic"/>'s shape and
    /// its reason for existing: failure means "not this chunk", never an
    /// exception out of a step.
    /// </summary>
    private static bool TryRecoverDebrisConic(
        DebrisParticle particle, CelestialBody parent, double t, out OrbitalElements elements)
    {
        try
        {
            elements = OrbitalMechanics.FromStateVectors(
                particle.PhysicsPosition, particle.PhysicsVelocity,
                parent.GravitationalParameter, t);
            return true;
        }
        catch (InvalidOperationException) { elements = default; return false; }
        catch (ArgumentException) { elements = default; return false; }
    }

    /// <summary>
    /// The conic for an auto-exit, recovered from the state AT THE EXIT TICK
    /// and carrying that epoch — which is what makes the exit independent of
    /// how many ticks the surrounding chunk happened to cover.
    /// </summary>
    /// <remarks>
    /// Recovery is attempted BEFORE the exit is committed to: the parabolic
    /// band makes it throw, and a vessel that has already stopped integrating
    /// would then be left holding a state older than the clock (review
    /// wf_a03022bb). Failing here simply means no exit this substep.
    /// </remarks>
    private bool TryRecoverConic(
        Vessel vessel, in PhysicsIntegrator.PhysicsState state, long exitTick,
        out OrbitalElements elements)
    {
        try
        {
            elements = OrbitalMechanics.FromStateVectors(
                state.Position, state.Velocity, vessel.Parent.GravitationalParameter,
                _clock.ToSeconds(new SimTime(exitTick)));
            return true;
        }
        catch (InvalidOperationException) { elements = default; return false; }
        catch (ArgumentException) { elements = default; return false; }
    }

    /// <summary>
    /// Raised once per vessel that enters LANDED during a <see cref="StepBy"/>
    /// call inside <see cref="Advance"/> (Phase 7; args upgraded to
    /// <see cref="TouchdownEventArgs"/> in Phase 13a, addendum §3.4, decision
    /// A9). Audited for this task: <c>StepBy</c> has exactly ONE call to
    /// <see cref="Vessel.EnterLanded"/> (the touchdown-snap path below), and
    /// it is unconditional — atmospheric and airless bodies alike land
    /// through it (the atmosphere-only difference is which surface radius is
    /// computed upstream, not a separate landing branch) — so this event
    /// fires for every LANDED transition reachable from stepping, with no
    /// silent gap. <see cref="Vessel.EnterLanded"/>'s only other call site
    /// is <c>SaveGame.Load</c>'s state restore, entirely outside this
    /// class and outside <c>StepBy</c>: that call replays an
    /// already-recorded touchdown from a save file rather than detecting a
    /// new one, and does NOT raise this event.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Queued while vessels are stepped; invoked only AFTER every vessel's
    /// state for the step — including the SOI safety net — is fully settled,
    /// in registration order. That ordering is what makes it safe for a
    /// handler to call <see cref="BodyStateController"/> mutators (e.g.
    /// <see cref="BodyStateController.AddCrater"/>): the handler runs
    /// entirely outside <c>StepBy</c>'s own mid-step state, so it cannot
    /// re-enter a chokepoint that is still mutating.
    /// </para>
    /// <para>
    /// Call direction is the mirror of <see cref="BodyStateController"/>'s
    /// one-way rule: that class may call into this one, never the reverse.
    /// This event is the one exception in spirit, not in code — it does not
    /// call <c>BodyStateController</c> itself, it merely notifies whatever
    /// game-side code chooses to. <see cref="SimulationModeController"/>
    /// still never references <see cref="BodyStateController"/> directly.
    /// </para>
    /// <para>
    /// Handler exceptions are NOT caught here — they propagate out of the
    /// triggering <see cref="Advance"/> call, deterministically (subscriber
    /// order = registration order = the order handlers were added). The
    /// internal queue is still cleared defensively before and after
    /// invocation, so a throwing handler cannot leave stale entries behind
    /// to double-fire on a later step.
    /// </para>
    /// </remarks>
    public event Action<TouchdownEventArgs>? Touchdown;

    /// <summary>
    /// Raised once per debris particle that struck a vessel during a
    /// <see cref="StepBy"/> call inside <see cref="Advance"/> (Phase 13b,
    /// design record §9.5 step 4, addendum B15). Queued while vessels are
    /// stepped and drained only after every vessel's state for the step is
    /// settled — the <see cref="Touchdown"/> pattern exactly, including the
    /// registration-order invocation, the uncaught (deterministically
    /// propagating) handler exceptions, and the defensive queue clear that
    /// stops a throwing handler leaving entries to double-fire later.
    /// </summary>
    /// <remarks>
    /// Drained AFTER <see cref="Touchdown"/>, so a handler watching both for
    /// the same vessel sees the mode change first. The particle is already
    /// consumed and removed from its field by the time this fires, which is
    /// why <see cref="DebrisImpactEventArgs"/> carries ids and numbers rather
    /// than the object.
    /// </remarks>
    public event Action<DebrisImpactEventArgs>? DebrisImpact;

    /// <summary>
    /// Closest approach between two straight segments over ONE substep window
    /// (design record §9.5): with Δp(t) = Δp₀ + t·Δd, minimising |Δp(t)|² over
    /// t ∈ [0, 1] gives t* = clamp(−Δp₀·Δd / Δd·Δd, 0, 1). Closed form, no
    /// iteration, no tolerance.
    /// </summary>
    /// <remarks>
    /// <b>Δd·Δd == 0 is the documented degenerate case</b> (PRECISION §46):
    /// the two objects move identically across the substep — parallel motion,
    /// or no relative motion at all — so the separation is constant and every
    /// t is equally close. 0 is returned, which is the exact answer rather
    /// than an arbitrary one, and it keeps the division out of a path where it
    /// would produce NaN and silently turn every subsequent comparison false
    /// (a MISSED hit, the failure mode this whole test exists to prevent).
    /// The test is <c>== 0.0</c>, not a tolerance: any non-zero Δd·Δd, however
    /// small, is real relative motion, and the clamp already handles the
    /// enormous t* a tiny denominator produces.
    /// </remarks>
    private static double SweptClosestApproachFraction(
        in Vec3d relativeStart, in Vec3d relativeMotion)
    {
        double motionSquared = Vec3d.Dot(relativeMotion, relativeMotion);
        if (motionSquared == 0.0)
            return 0.0;
        double fraction = -Vec3d.Dot(relativeStart, relativeMotion) / motionSquared;
        return fraction < 0.0 ? 0.0 : (fraction > 1.0 ? 1.0 : fraction);
    }

    /// <summary>
    /// The swept narrowphase test itself (design record §9.5): whether the
    /// vessel's substep segment and the particle's CONTEMPORANEOUS substep
    /// segment pass within <paramref name="contactRadius"/> of each other.
    /// </summary>
    /// <remarks>
    /// Why swept and not discrete: relative velocities here are kilometres per
    /// second, so at dt = 0.02 s the pair moves tens to hundreds of metres per
    /// substep while a vessel is metres across. A discrete overlap test
    /// sampled at substep boundaries misses almost every real hit — the
    /// tunnelling this replaces, pinned by <c>DebrisCollisionTests</c>'
    /// acceptance (i).
    /// </remarks>
    /// <param name="separation">Vessel MINUS particle at t*, so its negation
    /// is the impact arm from the vessel's centre of mass.</param>
    private static bool TrySweptContact(
        in Vec3d vesselStart, in Vec3d vesselEnd,
        in Vec3d particleStart, in Vec3d particleEnd, double contactRadius,
        out double fraction, out Vec3d separation)
    {
        Vec3d relativeStart = vesselStart - particleStart;
        Vec3d relativeMotion = (vesselEnd - vesselStart) - (particleEnd - particleStart);
        fraction = SweptClosestApproachFraction(relativeStart, relativeMotion);
        separation = relativeStart + relativeMotion * fraction;
        // Squared on both sides: same predicate as |Δp(t*)| < R, one fewer
        // square root on the reject path, which is the path taken for every
        // bubble particle on every substep that does NOT hit.
        return separation.LengthSquared < contactRadius * contactRadius;
    }

    /// <summary>Linear impulse, design record §9.5 step 1:
    /// Δv = m_d·v_rel/m_v, with v_rel the PARTICLE's velocity relative to the
    /// vessel — a perfectly inelastic momentum transfer that does not add the
    /// particle's mass to the vessel (B14 is an impulse, not accretion).</summary>
    private static Vec3d ImpulseDeltaV(
        in Vec3d relativeVelocity, double particleMassKg, double vesselMassKg) =>
        relativeVelocity * (particleMassKg / vesselMassKg);

    /// <summary>Angular impulse, design record §9.5 step 2:
    /// Δω = I⁻¹(r × p), everything in the BODY frame — the frame the tensor is
    /// expressed in and the frame <see cref="Vessel.AngularVelocityBody"/>
    /// lives in. A glancing hit sets the vessel tumbling, which is the
    /// point.</summary>
    private static Vec3d ImpulseDeltaOmegaBody(
        in InertiaTensor inertia, in Vec3d armBody, in Vec3d linearImpulseBody) =>
        inertia.Solve(Vec3d.Cross(armBody, linearImpulseBody));

    /// <summary>
    /// Schedules an impulsive maneuver: at EXACTLY <paramref name="node"/>'s
    /// tick (even across 1e6x warp — step splitting) the Δv is applied in
    /// the prograde/normal/radial frame of the vessel's state at that
    /// instant, and the vessel's rails elements are replaced through this
    /// chokepoint. Rails-only; a vessel that has gone physics by then skips
    /// the burn (the handle's Fired flag still sets — inspect the vessel).
    /// Prediction of the post-burn trajectory: <see cref="ManeuverPlanner"/>.
    /// </summary>
    public SimEventHandle ScheduleManeuver(Vessel vessel, ManeuverNode node)
    {
        RequireRegistered(vessel);
        if (vessel.Mode != VesselMode.Rails)
            throw new InvalidOperationException("Maneuver nodes are rails-timeline constructs.");
        return Scheduler.Schedule(node.Time, $"Maneuver: {vessel.Name}",
            () => ExecuteManeuver(vessel, node));
    }

    private void ExecuteManeuver(Vessel vessel, ManeuverNode node)
    {
        // Registration guard (Phase 8, review wf_ada46826-c17): the mode
        // check below is not enough — a vessel Removed while still on rails
        // would otherwise execute the burn and re-arm a zombie transition
        // event through RescheduleTransition. Removed vessels no-op; the
        // handle's Fired flag still sets (scheduler semantics, matching the
        // rails-only skip).
        if (!_vessels.Contains(vessel))
            return;
        if (vessel.Mode != VesselMode.Rails)
            return;
        double t = _clock.CurrentSeconds;   // == the node's tick, exactly
        OrbitalState state = OrbitalMechanics.ToStateVectors(vessel.Orbit, t);
        Vec3d newVelocity = state.Velocity + ManeuverFrame.ToInertial(node.DeltaVPnr, state);
        OrbitalElements elements = OrbitalMechanics.FromStateVectors(
            state.Position, newVelocity, vessel.Parent.GravitationalParameter, t);
        vessel.EnterRails(elements);
        RescheduleTransition(vessel);
    }

    /// <summary>
    /// The radius whose inbound crossing forces RAILS → PHYSICS, or null when
    /// nothing does. Phase 7's atmosphere top is not optional (rails cannot
    /// represent drag); round 7's physics altitude sits at or above it, so
    /// the outer of the two is the one that fires, and only for an orbit that
    /// comes down to <see cref="PhysicsFloor"/> somewhere (§80).
    /// </summary>
    private double? ForcedEntryRadius(Vessel vessel)
    {
        var parent = vessel.Parent;
        double? atmosphere = parent.Atmosphere is null ? null : parent.AtmosphereTopRadius;
        if (!AutoModeSwitching)
            return atmosphere;
        if (vessel.Orbit.PeriapsisRadius >= PhysicsFloor(vessel))
            return null;
        double entry = Math.Max(parent.PhysicsEntryRadius, GroundEntryRadius(vessel));
        return atmosphere is { } top ? Math.Max(top, entry) : entry;
    }

    /// <summary>
    /// The lowest an orbit may come and still need no integrating: above all
    /// air and above the highest ground there could be, with the vessel's own
    /// reach. The vessel half of <see cref="DebrisPhysicsFloor"/>, for the same
    /// reason: a low ring round an airless body meets nothing, and holding it
    /// in PHYSICS holds everybody's time at <see cref="MaxPhysicsWarpFactor"/>
    /// for as long as it circles (§80).
    /// </summary>
    private static double PhysicsFloor(Vessel vessel) =>
        Math.Max(DebrisPhysicsFloor(vessel.Parent), GroundEntryRadius(vessel));

    /// <summary>
    /// Whether an unpowered <paramref name="vessel"/> meets neither air nor
    /// ground on the orbit it is on, so that it can be on rails even below its
    /// parent's physics altitude (§80). False for a landed one.
    /// </summary>
    public bool CoastsClear(Vessel vessel)
    {
        ArgumentNullException.ThrowIfNull(vessel);
        if (vessel.Mode == VesselMode.Landed)
            return false;
        OrbitalState state = vessel.ParentRelativeState(_clock.CurrentSeconds);
        return CoastsClear(vessel, state.Position, state.Velocity);
    }

    /// <summary>
    /// Whether the conic through this state stays above
    /// <see cref="PhysicsFloor"/> all the way round. One metre more than the
    /// floor itself, so that rounding in the recovered conic cannot arm the
    /// entry again it has just come home from.
    /// </summary>
    private static bool CoastsClear(Vessel vessel, in Vec3d position, in Vec3d velocity)
    {
        double floor = PhysicsFloor(vessel) + 1.0;
        if (position.LengthSquared < floor * floor)
            return false;
        double mu = vessel.Parent.GravitationalParameter;
        double parameter = Vec3d.Cross(position, velocity).LengthSquared / mu;
        double energy = 0.5 * velocity.LengthSquared - mu / position.Length;
        double eccentricity = Math.Sqrt(Math.Max(0.0, 1.0 + 2.0 * energy * parameter / mu));
        return parameter / (1.0 + eccentricity) >= floor;
    }

    /// <summary>
    /// Whether a coasting PHYSICS vessel at this state may return to rails.
    /// Altitude alone is not enough: a burning vessel must stay integrated,
    /// and rails cannot represent drag (§38). It is not necessary either: an
    /// orbit that meets nothing may come home from any height (§80).
    /// </summary>
    private bool CanAutoExit(Vessel vessel, in Vec3d position, in Vec3d velocity)
    {
        if (!AutoModeSwitching || !vessel.ModeIsEngineManaged ||
            vessel.CommandedThrustNewtons != 0.0)
            return false;
        double radius = position.Length;
        return radius >= Math.Max(vessel.Parent.PhysicsExitRadius, GroundEntryRadius(vessel) + (vessel.GroundContactPoints.Count > 0 ? 1 : 0))
            && radius >= vessel.Parent.AtmosphereTopRadius
            || CoastsClear(vessel, position, velocity);
    }

    private void RescheduleTransition(Vessel vessel)
    {
        if (_transitionEvents.Remove(vessel, out SimEventHandle? old))
            Scheduler.Cancel(old);
        // Debris band crossing (13b Task 8, addendum §5.4/B16), co-located
        // HERE rather than duplicated at every call site: every hook point
        // that already re-predicts this vessel's rails transition
        // (Register, a maneuver executing, an SOI handoff, entering or
        // leaving rails, AutoModeSwitching toggling, a μ cascade's
        // RepredictForBodyChange) is exactly the set of events that can
        // invalidate a debris-crossing prediction too — an orbit change is
        // an orbit change, whichever prediction is reading it. This is
        // "the existing hook points" pin (l) asks the debris rearm to
        // reuse.
        RescheduleDebrisCrossing(vessel);
        if (vessel.Mode != VesselMode.Rails)
            return;

        CelestialBody? next = null;
        SimTime? soiTick = _nBodySource?.Invoke() is null
            ? TrajectoryPredictor.NextSoiTransition(vessel.Parent, vessel.Orbit, _clock, _clock.Now, out next)
            : null; // Active windows use the per-tick moving-Hill safety net.
        // Rails cannot represent drag: an orbit dipping below the parent's
        // atmosphere top forces PHYSICS at the exact entry tick (Phase 7).
        // The rule is uniform — even a zero-DragArea vessel switches, so a
        // later DragArea change can never make an in-atmosphere rails state
        // retroactively wrong.
        SimTime? entryTick = ForcedEntryRadius(vessel) is { } entryRadius
            ? TrajectoryPredictor.NextRadiusCrossing(
                vessel.Parent, vessel.Orbit, _clock, _clock.Now, entryRadius)
            : null;

        if (entryTick is { } entry && (soiTick is not { } s || entry.Ticks <= s.Ticks))
        {
            if (entry.Ticks < _clock.TickCount)
                entry = _clock.Now;
            _transitionEvents[vessel] = Scheduler.Schedule(
                entry, $"Forced physics entry: {vessel.Name} @ {vessel.Parent.Name}",
                () => OnAtmosphereEntryEvent(vessel));
            return;
        }

        if (soiTick is not { } t || next is null)
            return;
        if (t.Ticks < _clock.TickCount)
            t = _clock.Now;
        _transitionEvents[vessel] = Scheduler.Schedule(
            t, $"SOI transition: {vessel.Name} -> {next.Name}", () => OnTransitionEvent(vessel));
    }

    /// <summary>
    /// Cancels and re-computes the pending transition prediction of EVERY
    /// registered vessel, because <paramref name="body"/> changed underneath
    /// them (Phase 13a, design record addendum §3.7 — the one additive
    /// Invariant-9 change this task makes to a completed-phase interface).
    /// Predictions are pure functions of the bodies' μ, elements and SOI
    /// radii, all of which a μ cascade rewrites; without this, a vessel would
    /// keep an SOI handoff or forced-entry event armed at a tick computed
    /// from numbers that no longer exist.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THIS is the SMC-side entry point <c>BodyStateController</c> calls at
    /// the end of its cascade — direction BSC → SMC, the one permitted
    /// direction between the two chokepoints (ruled; see the remarks on
    /// <see cref="BodyStateController"/>). Nothing here may call back into
    /// body mutation.
    /// </para>
    /// <para>
    /// 13a re-predicts the DETERMINISTIC SUPERSET: every registered vessel in
    /// registration order, not just those whose prediction referenced
    /// <paramref name="body"/>. Per-vessel filtering is an optimization the
    /// phase does not need, and the superset cannot be wrong — rescheduling a
    /// vessel nothing touched recomputes the identical tick from identical
    /// inputs. <paramref name="body"/> is therefore only the reason, not a
    /// filter; it is validated so the call site is still checkable.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is null.</exception>
    public void RepredictForBodyChange(CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        // RescheduleTransition never adds to or removes from _vessels, so
        // iterating it directly is safe and keeps registration order — the
        // scheduling order of the new events is deterministic (Invariant 6).
        foreach (Vessel vessel in _vessels)
            RescheduleTransition(vessel);
    }

    /// <summary>
    /// Arms the forced entry of every rails vessel round <paramref name="body"/>
    /// whose orbit now comes below <see cref="PhysicsFloor"/>, because a crater
    /// has raised the highest ground there could be (§80). A loaded save arms
    /// from the same numbers, so leaving it out would make the two differ.
    /// </summary>
    internal void RearmGroundEntries(CelestialBody body)
    {
        foreach (Vessel vessel in _vessels)
            if (vessel.Mode == VesselMode.Rails && vessel.Parent == body
                && vessel.Orbit.PeriapsisRadius < PhysicsFloor(vessel))
                RescheduleTransition(vessel);
    }

    /// <summary>
    /// Wires this controller's read-only view of the LIVE debris field set
    /// (design record §9.3, addendum §5.4/B16) — called EXACTLY ONCE, by
    /// <see cref="BodyStateController"/>'s own constructor.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Post-ratification wiring decision (13b Task 8), flagged for the
    /// record.</b> The debris warp rule needs THIS controller to read
    /// <see cref="BodyStateController.DebrisFields"/> without ever holding
    /// a reference to <see cref="BodyStateController"/> itself — the
    /// one-way rule forbids it (Invariant 7, extended: SMC may never call
    /// into BSC). Neither constructor ordering solves this directly: SMC
    /// cannot be built holding a BSC (BSC does not exist yet when SMC is
    /// constructed — every demo and test builds SMC first), and BSC cannot
    /// be built without an SMC (its own constructor REQUIRES one, as the
    /// vessel chokepoint it is allowed to call into). A closure resolves
    /// the ordering problem the pointer would not: BSC's constructor,
    /// which already receives this very instance as its <c>vessels</c>
    /// parameter, hands back a delegate that reads its OWN
    /// <see cref="BodyStateController.DebrisFields"/> property — SMC ends
    /// up able to READ the field list on demand while never holding a
    /// reference to the object that owns it. The call direction is still
    /// BSC → SMC, exactly like every other wiring on this class
    /// (<see cref="RepredictForBodyChange"/>, <see cref="ReseatLandedVessels"/>).
    /// </para>
    /// <para>
    /// Null-safe throughout <see cref="ClampWarp"/> and
    /// <see cref="RescheduleDebrisCrossing"/>: a controller built without
    /// ever attaching a source — every pre-13b demo and test, and any 13b
    /// test that constructs an <see cref="SimulationModeController"/>
    /// standalone — sees the debris rule simply never engage, exactly as
    /// if no fields existed.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or
    /// <paramref name="craterSink"/> is null.</exception>
    /// <exception cref="InvalidOperationException">A source is already
    /// attached (review fix round 1) — this method's own doc claims
    /// "EXACTLY ONCE"; a second call is a wiring bug (e.g. two
    /// <see cref="BodyStateController"/> instances built over the same
    /// controller), not a legitimate re-wiring, and stays loud about it —
    /// the same house style <see cref="Register"/> uses for a duplicate
    /// vessel.</exception>
    /// <param name="source">Reads the live field list on demand.</param>
    /// <param name="craterSink">Applies ONE crater from a debris surface
    /// impact (Task 11, design record §9.6), targeting
    /// <c>BodyStateController.AddCraterFromDebrisInternal</c>. Handed over as
    /// a delegate for exactly the reason <paramref name="source"/> is: this
    /// class may never name <c>BodyStateController</c>, and invoking a
    /// delegate someone else closed over keeps the reference direction clean.
    /// Invoked only from <see cref="StepBy"/>'s end-of-step crater stage,
    /// never mid-commit.</param>
    internal void AttachDebrisSource(
        Func<IReadOnlyList<DebrisField>> source, Action<CelestialBody, Crater> craterSink)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(craterSink);
        if (_debrisSource is not null)
            throw new InvalidOperationException(
                "A debris source is already attached; AttachDebrisSource may be called exactly " +
                "once (by BodyStateController's own constructor).");
        _debrisSource = source;
        _debrisCraterSink = craterSink;
    }

    /// <summary>
    /// The radius whose inbound crossing forces a RAILS debris particle into
    /// PHYSICS (design record §9.6) — the debris analogue of
    /// <see cref="ForcedEntryRadius"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>max(atmosphere top, physics-entry radius)</c>, which for every body
    /// the loader can build IS the physics-entry radius (a body with air must
    /// have its physics altitude at or above the atmosphere top —
    /// <c>CelestialBody</c>'s own constructor validation), and for an airless
    /// one is <c>Radius + PhysicsAltitude</c>. Written as the explicit max
    /// anyway, so this does not silently depend on that constructor invariant
    /// continuing to hold.
    /// </para>
    /// <para>
    /// <b>Unconditional — deliberately NOT gated on
    /// <see cref="AutoModeSwitching"/>,</b> unlike the vessel rule. That flag
    /// is a policy about who owns a VESSEL's mode ("let the player fly on
    /// rails at low altitude if they insist"). A particle has no player and no
    /// mode authority: rails can represent neither the drag that ablates it
    /// nor the impact that ends it, so a rails particle below this radius is
    /// simply wrong, at any setting.
    /// </para>
    /// <para>
    /// <b>This is WHERE to promote, not WHETHER to</b> (review fix round 1,
    /// finding 2). The margin above the surface is deliberate — a particle
    /// enters PHYSICS well before it can touch anything, which is what keeps
    /// the impact detection sound against terrain and crater rims — but it is
    /// far too generous to double as "does this conic need integrating at
    /// all?". That question is <see cref="DebrisPhysicsFloor"/>'s, and the two
    /// must be separate or a low ring around an airless body is promoted for
    /// nothing and then cannot come home. See <see cref="DebrisNeedsPhysics"/>.
    /// </para>
    /// </remarks>
    private static double DebrisEntryRadius(CelestialBody parent) =>
        Math.Max(parent.AtmosphereTopRadius, parent.PhysicsEntryRadius);

    /// <summary>
    /// The radius below which a debris conic genuinely REQUIRES integration —
    /// <c>max(atmosphere top, the body's maximum surface radius)</c>, i.e. the
    /// two and only two things rails cannot represent for a particle: the drag
    /// that ablates it, and the ground it hits.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Distinct from <see cref="DebrisEntryRadius"/>, and the distinction is
    /// load-bearing (review fix round 1, finding 2). For an airless body the
    /// entry radius is <c>1.02·R</c> while this is <c>R</c> plus whatever
    /// relief the body actually has — usually exactly <c>R</c>. A rails
    /// particle orbiting inside the entry radius but clear of the ground needs
    /// no integration at all, and arming it would promote it into a state it
    /// could never leave: the demotion altitude test wants
    /// <c>PhysicsExitRadius</c> = <c>1.022·R</c>, which such an orbit never
    /// reaches. It would then integrate forever, holding every chunk to
    /// <see cref="PhysicsChunkTicks"/> for the rest of the session.
    /// </para>
    /// <para>
    /// Used by BOTH sides, which is what keeps them consistent: nothing is
    /// armed unless it needs physics, and anything that does not need physics
    /// may always come home. An orbit can therefore never be promoted and
    /// stuck, nor demoted and instantly re-armed.
    /// </para>
    /// </remarks>
    private static double DebrisPhysicsFloor(CelestialBody parent) => parent.ClearRadius;

    /// <summary>Whether a rails conic dips below
    /// <see cref="DebrisPhysicsFloor"/> at all — the single predicate that
    /// decides both "arm a forced entry for this particle" and "this particle
    /// may not come home yet".</summary>
    private static bool DebrisNeedsPhysics(double physicsFloor, double periapsisRadius) =>
        periapsisRadius < physicsFloor;

    /// <summary>
    /// Whether a PHYSICS particle at <paramref name="radius"/> is high enough
    /// to be allowed back onto rails on ALTITUDE alone — the debris half of
    /// <see cref="CanAutoExit"/>'s altitude test, hysteresis included
    /// (<see cref="CelestialBody.PhysicsExitRadius"/> sits 10% of the entry
    /// altitude above <see cref="DebrisEntryRadius"/>, so a particle skipping
    /// off the top of an atmosphere cannot flip modes every few ticks).
    /// </summary>
    /// <remarks>
    /// One of TWO independent grounds for demotion; see the call site in
    /// <see cref="PlanDebrisChunk"/>'s pass A. This one covers "it climbed out
    /// of the band"; <see cref="DebrisNeedsPhysics"/> covers "it was never
    /// going to reach anything down there in the first place".
    /// </remarks>
    private static bool DebrisMayLeavePhysics(CelestialBody parent, double radius) =>
        radius >= parent.PhysicsExitRadius && radius >= parent.AtmosphereTopRadius;

    /// <summary>
    /// Arms one forced-entry event per RAILS particle in
    /// <paramref name="field"/> that can actually reach its parent's
    /// <see cref="DebrisEntryRadius"/> — the meteor-shower path (design record
    /// §9.6, Task 11). Called by <see cref="BodyStateController"/> after every
    /// spawn (BSC → SMC, the one permitted direction).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Scheduling is CAPPED, and the cap is the physics, not a budget.</b>
    /// Only a particle whose PERIAPSIS reaches <see cref="DebrisPhysicsFloor"/>
    /// gets an event — a Kepler conic's periapsis is a permanent fact about
    /// it, so a particle that never dips into the air and never reaches the
    /// ground has nothing to wait for. The surviving count is test-pinned.
    /// It is emphatically NOT the (much higher)
    /// <see cref="DebrisEntryRadius"/>: arming against that would promote low
    /// rings that need no integration and could never demote (review fix round
    /// 1, finding 2).
    /// </para>
    /// <para>
    /// Lazily, exactly like the rest of the debris machinery: the moments a
    /// particle's rails conic comes into existence or changes are spawn,
    /// bubble DEMOTION, and a body mutation that re-derives it (a μ cascade,
    /// an atmosphere replacement, a crater) — all of them arm here, through
    /// <see cref="RescheduleDebrisEntry"/>. Nothing re-predicts on a schedule.
    /// </para>
    /// </remarks>
    internal void ScheduleDebrisEntriesInternal(DebrisField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        CelestialBody parent = field.Parent;
        // Hoisted: both are pure functions of the parent, and CelestialBody.HighestSurfaceRadius
        // walks the crater list. Per field, not per particle.
        double physicsFloor = DebrisPhysicsFloor(parent);
        double entryRadius = DebrisEntryRadius(parent);
        IReadOnlyList<DebrisParticle> particles = field.Particles;
        // Ascending particle id (the list's own order) — the scheduling order,
        // and therefore the same-tick firing order, is a function of that
        // alone (Invariant 6).
        for (int i = 0; i < particles.Count; i++)
            RescheduleDebrisEntry(field, particles[i], physicsFloor, entryRadius);
    }

    /// <summary>
    /// Re-arms EVERY particle's forced entry across every field — the particle
    /// analogue of <see cref="RepredictForBodyChange"/> and
    /// <see cref="RepredictDebrisBands"/>, called by
    /// <see cref="BodyStateController"/> whenever a body mutation can have
    /// moved either side of the prediction (review fix round 1, finding 1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two things feed a particle's armed tick and a body mutation can move
    /// BOTH: its own rails conic (a μ cascade re-derives every rails particle's
    /// authoritative elements under μ′) and the boundary that conic is measured
    /// against (an atmosphere replacement moves
    /// <see cref="CelestialBody.AtmosphereTopRadius"/>; a crater moves
    /// <see cref="CelestialBody.HighestSurfaceRadius"/>). The dangerous half is a particle that
    /// had NO event and now needs one — raising a body's μ lowers its
    /// particles' periapses, and an unarmed particle simply flies through the
    /// entry band and into the ground on rails, forever. The converse (an armed
    /// event at a stale tick) self-heals through a spurious promote/demote, but
    /// the unarmed case has nothing to heal it. This is the same defect class
    /// 13a's <c>SetAtmosphere</c> find (<c>wf_0b509b36-4f3</c>) ruled for
    /// vessels, and it is a live-vs-reload divergence too the moment save/load
    /// re-arms from restored elements.
    /// </para>
    /// <para>
    /// Re-predicts the deterministic SUPERSET — every field, every particle —
    /// for the identical reason <see cref="RepredictForBodyChange"/> does: the
    /// superset can never be wrong, only occasionally redundant, and the
    /// per-particle work is one comparison against a cached periapsis unless
    /// the particle genuinely needs an event. Null-safe (no attached source is
    /// a no-op).
    /// </para>
    /// </remarks>
    internal void RepredictDebrisEntries()
    {
        if (_debrisSource is not { } source)
            return;
        IReadOnlyList<DebrisField> fields = source();
        // Spawn order (a List<T> on BodyStateController), never a hash
        // container — the re-arm order is a function of field id alone.
        for (int i = 0; i < fields.Count; i++)
            ScheduleDebrisEntriesInternal(fields[i]);
    }

    /// <summary>Cancels <paramref name="particle"/>'s armed forced entry, if
    /// any. Called by <see cref="BodyStateController"/>'s cap cull and by
    /// <see cref="StepBy"/>'s own removal paths — the same "a removed thing
    /// takes its crossing event with it" invariant Task 8 pinned for
    /// vessels.</summary>
    internal void CancelDebrisEntryInternal(DebrisParticle particle)
    {
        if (_debrisEntryEvents.Remove(particle, out SimEventHandle? old))
            Scheduler.Cancel(old);
    }

    /// <summary>
    /// (Re)arms one particle's forced entry: cancel whatever was pending, then
    /// schedule the next inbound crossing of
    /// <see cref="DebrisEntryRadius"/> if the conic has one.
    /// </summary>
    private void RescheduleDebrisEntry(DebrisField field, DebrisParticle particle) =>
        RescheduleDebrisEntry(field, particle,
            DebrisPhysicsFloor(field.Parent), DebrisEntryRadius(field.Parent));

    /// <param name="physicsFloor">Hoisted <see cref="DebrisPhysicsFloor"/> —
    /// per field, since it walks the parent's crater list.</param>
    /// <param name="entryRadius">Hoisted <see cref="DebrisEntryRadius"/>.</param>
    private void RescheduleDebrisEntry(
        DebrisField field, DebrisParticle particle, double physicsFloor, double entryRadius)
    {
        CancelDebrisEntryInternal(particle);
        if (particle.Mode != DebrisMode.Rails || particle.Consumed)
            return;
        // THE cap (review fix round 1, finding 2): does this conic need
        // integrating at all? Measured against the FLOOR — the air and the
        // ground — not against the (much higher) radius we would promote it
        // AT. Arming against the entry radius instead would put a low airless
        // ring into PHYSICS with nothing to do and no way back, and the
        // demotion escape valve in pass A would then hand it straight back
        // here to be re-armed at the current tick, once per chunk, forever.
        // Reads the periapsis the broadphase already caches, so a particle
        // that needs nothing costs one comparison (design record §9.2).
        if (!DebrisNeedsPhysics(physicsFloor, particle.CachedPeriapsisRadius))
            return;
        if (TrajectoryPredictor.NextRadiusCrossing(
                field.Parent, particle.Orbit, _clock, _clock.Now, entryRadius) is not { } tick)
            return;
        if (tick.Ticks < _clock.TickCount)
            tick = _clock.Now;
        _debrisEntryEvents[particle] = Scheduler.Schedule(
            tick,
            $"Debris entry: field {field.Id} particle {particle.Id} @ {field.Parent.Name}",
            () => OnDebrisEntryEvent(field, particle));
    }

    /// <summary>
    /// Fires at exactly the tick <see cref="RescheduleDebrisEntry"/> predicted
    /// and promotes the particle into PHYSICS at its rails state for that
    /// instant — the debris mirror of <see cref="OnAtmosphereEntryEvent"/>,
    /// including its membership/mode guard.
    /// </summary>
    /// <remarks>
    /// The guard is a scan of the field's particle LIST, not a hash lookup: a
    /// particle removed since the event was armed (culled, burned up, struck a
    /// vessel) is no longer in it, and a field emptied entirely was dropped
    /// from the controller's registry — so one containment test covers every
    /// way this can arrive stale. It is O(n) on a per-particle, once-in-a-
    /// lifetime path.
    /// </remarks>
    private void OnDebrisEntryEvent(DebrisField field, DebrisParticle particle)
    {
        _debrisEntryEvents.Remove(particle);
        if (particle.Mode != DebrisMode.Rails || particle.Consumed)
            return;
        IReadOnlyList<DebrisParticle> particles = field.Particles;
        bool present = false;
        for (int i = 0; i < particles.Count && !present; i++)
            present = ReferenceEquals(particles[i], particle);
        if (!present)
            return;
        field.PromoteParticleInternal(
            particle, OrbitalMechanics.ToStateVectors(particle.Orbit, _clock.CurrentSeconds));
    }

    /// <summary>
    /// Re-predicts every registered RAILS vessel's debris band crossing
    /// (pin l) — the debris analogue of <see cref="RepredictForBodyChange"/>,
    /// called by <see cref="BodyStateController"/> whenever the FIELD SET
    /// itself changes shape: a spawn, a cap-cull that empties a field, or a
    /// transaction commit's debris step.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Post-ratification wiring decision (13b Task 8), flagged for the
    /// record.</b> A vessel's armed (or no-longer-needed) debris crossing
    /// event is a pure function of the CURRENT field list, exactly the way
    /// its rails transition is a pure function of a body's μ or atmosphere
    /// — and this is the one signal that the field list changed, mirroring
    /// <see cref="RepredictForBodyChange"/>'s role for a body mutation.
    /// Re-predicts the deterministic SUPERSET (every registered vessel, not
    /// only ones touching the changed field) for the identical reason
    /// <see cref="RepredictForBodyChange"/> does: the superset can never be
    /// wrong, only occasionally redundant, and per-vessel filtering is an
    /// optimization this call does not need.
    /// </para>
    /// <para>
    /// Calling this when nothing actually changed (or when no source is
    /// attached) is a harmless, cheap no-op — every vessel simply
    /// recomputes the identical prediction from identical inputs.
    /// </para>
    /// </remarks>
    internal void RepredictDebrisBands()
    {
        // Mirrors RepredictForBodyChange's own ordering guarantee:
        // RescheduleDebrisCrossing never adds to or removes from _vessels.
        foreach (Vessel vessel in _vessels)
            RescheduleDebrisCrossing(vessel);
    }

    /// <summary>The ground of a body has been given other axes. Craft that stand on it stay where they are and point where they pointed.</summary>
    internal void TurnLandedVessels(CelestialBody body, in QuatD turn)
    {
        foreach (Vessel vessel in _vessels)
            if (vessel.Mode == VesselMode.Landed && ReferenceEquals(vessel.Parent, body)) vessel.EnterLanded(turn.Rotate(vessel.LandedBodyFixedPosition), vessel.TouchdownSpeed, (turn * vessel.LandedBodyFixedOrientation).Normalized());
        ReseatLandedVessels(body);
    }

    /// <summary>
    /// Puts every registered LANDED vessel parented to <paramref name="body"/>
    /// back ON that body's surface of record, and returns how many actually
    /// moved (Phase 13a, adversarial find <c>wf_0b509b36-4f3</c>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Invariant 9, additive.</b> A second public entry point on this
    /// completed-phase interface, added for the same reason
    /// <see cref="RepredictForBodyChange"/> was: <c>BodyStateController</c>
    /// can now change a body underneath vessels that are already sitting on
    /// it. <see cref="CelestialBody.SurfaceRadiusAt"/> is THE surface — the
    /// drawn ground and the touchdown ground both read it — so a crater
    /// appearing under a landed vessel leaves that vessel hovering at the
    /// pre-crater radius (the reference bolide digs ≈6 km, which is exactly
    /// how far above its own crater floor the demo's lander was left standing)
    /// until this runs. Nothing else on this class may write a landed seat;
    /// this is the one path, and <c>BodyStateController.AddCrater</c> is its
    /// one caller (direction BSC → SMC, never the reverse).
    /// </para>
    /// <para>
    /// The body-fixed DIRECTION is preserved bit-for-bit — a crater moves the
    /// ground up or down, it does not slide anything sideways — and so are
    /// <see cref="Vessel.TouchdownSpeed"/> and
    /// <see cref="Vessel.LandedBodyFixedOrientation"/>: those record what
    /// happened at touchdown and are not re-litigated by a later terrain
    /// edit. Only the radius changes.
    /// </para>
    /// <para>
    /// <b>Unconditional, not "only where the surface moved".</b> Every landed
    /// vessel on <paramref name="body"/> is re-seated on every call, and the
    /// return value is how many that was. A conditional version was tried and
    /// rejected: no skip predicate over this representation is exactly stable,
    /// because a seat stored as <c>direction * radius</c> does not renormalize
    /// back to the same <c>direction</c> bit-for-bit, so "skip if already
    /// seated" would fire or not fire on last-ulp luck — a worse property than
    /// simply doing the same deterministic thing every time. The practical
    /// cost is that a vessel far from a new crater is re-seated onto the
    /// unchanged surface under it, moving it by a fraction of a nanometre
    /// (measured ≈2.3e-10 m); it never moves by more than the surface did.
    /// </para>
    /// </remarks>
    /// <param name="body">The body whose surface changed. Vessels landed on
    /// any OTHER body are out of scope, and RAILS/PHYSICS vessels have no
    /// landed seat to move.</param>
    /// <returns>The number of LANDED vessels on <paramref name="body"/> that
    /// were re-seated.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is null.</exception>
    public int ReseatLandedVessels(CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        int reseated = 0;
        var sunk = new Dictionary<Vessel, double>();
        foreach (Vessel vessel in _vessels)
        {
            if (vessel.Mode != VesselMode.Landed || !ReferenceEquals(vessel.Parent, body) || vessel.RestsOn.Count > 0)
                continue;
            double radius = vessel.LandedBodyFixedPosition.Length;
            Vec3d direction = vessel.LandedBodyFixedPosition.Normalized();
            // EnterLanded is the existing landed-state writer and it takes all
            // three fields at once, so feeding the vessel's OWN touchdown speed
            // and body-fixed pose straight back through it preserves them
            // bit-for-bit — no new Vessel mutator, no partial write.
            vessel.EnterLanded(
                direction * body.SurfaceRadiusAt(direction),
                vessel.TouchdownSpeed, vessel.LandedBodyFixedOrientation);
            ReseatGround(vessel);
            sunk[vessel] = vessel.LandedBodyFixedPosition.Length - radius;
            reseated++;
        }
        return reseated + CarryAlong(body, sunk);
    }

    private void OnAtmosphereEntryEvent(Vessel vessel)
    {
        _transitionEvents.Remove(vessel);
        if (vessel.Mode == VesselMode.Rails)
            SwitchToPhysics(vessel, engineManaged: true);
    }

    private void OnTransitionEvent(Vessel vessel)
    {
        _transitionEvents.Remove(vessel);
        if (!UpdateSoiParent(vessel))
        {
            // Prediction landed a tick shy (coarse-scan edge). Re-predict;
            // the guard in RescheduleTransition keeps it in the future.
            RescheduleTransition(vessel);
        }
    }

    /// <summary>
    /// Predicts and (re)schedules <paramref name="vessel"/>'s next debris
    /// band ENTRY as an exact-tick event (design record §9.3, addendum
    /// §5.4/B16, acceptance pin (l)) — the debris analogue of
    /// <see cref="RescheduleTransition"/>'s atmosphere-entry scheduling,
    /// called from that exact method so it shares every hook point.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why elliptic vessels almost never schedule anything, and that is
    /// correct.</b> <see cref="VesselOverlapsField"/>'s elliptic branch is
    /// the STATIC interval [periapsis, apoapsis] — a property of the fixed
    /// conic that cannot become newly true by the vessel simply continuing
    /// to orbit. If it is already true, <see cref="ClampWarp"/> is already
    /// clamped and there is nothing to wait for (this method returns
    /// immediately below). If it is false, one of exactly two things holds
    /// — periapsis is beyond the field's <see cref="DebrisField.MaxRadius"/>
    /// (the orbit never dips that low), or apoapsis is short of the
    /// field's <see cref="DebrisField.MinRadius"/> (the orbit never climbs
    /// that high) — and BOTH are permanent facts about an unperturbed
    /// Kepler conic: no future tick makes either one cross. So for an
    /// elliptic vessel not already overlapping, EVERY field's
    /// <see cref="TrajectoryPredictor.NextRadiusCrossing"/> call below
    /// correctly returns null, and nothing is ever scheduled — proven, not
    /// merely observed, and exercised by the "no overlap ever" test.
    /// </para>
    /// <para>
    /// <b>Where a real crossing exists: hyperbolic flybys.</b> A hyperbolic
    /// orbit's radius decreases monotonically to periapsis and back out to
    /// infinity — a SINGLE inbound crossing of any threshold radius on the
    /// way in. A vessel currently outside a field it is about to fly
    /// through has a genuine future tick where
    /// <see cref="TrajectoryPredictor.NextRadiusCrossing"/> against the
    /// field's <see cref="DebrisField.MaxRadius"/> (the outer edge — the
    /// first one an inbound flyby reaches) returns a real answer, and that
    /// is the tick this method schedules a no-op event at, mirroring
    /// Phase 7's forced-entry shape exactly: <see cref="Advance"/>'s
    /// EXISTING step-splitting lands the clock precisely there, and the
    /// loop's OWN re-clamp-after-events step re-evaluates
    /// <see cref="ClampWarp"/> immediately afterward with fresh state —
    /// this event's entire job is forcing that landing, nothing more.
    /// </para>
    /// <para>
    /// Applied uniformly to both regimes (no elliptic/hyperbolic branch in
    /// this method itself) precisely because the elliptic case is proven
    /// to be a harmless no-op above — one code path, not two.
    /// </para>
    /// </remarks>
    private void RescheduleDebrisCrossing(Vessel vessel)
    {
        if (_debrisCrossingEvents.Remove(vessel, out SimEventHandle? old))
            Scheduler.Cancel(old);
        if (vessel.Mode != VesselMode.Rails || _debrisSource is not { } source)
            return;

        IReadOnlyList<DebrisField> fields = source();
        if (fields.Count == 0)
            return;

        foreach (DebrisField field in fields)
            if (VesselOverlapsField(vessel, field))
                return;   // already clamped by ClampWarp; nothing to wait for

        CelestialBody parent = vessel.Parent;
        OrbitalElements orbit = vessel.Orbit;
        // Current radius, computed once: the guard below needs it for BOTH
        // regimes (a hyperbolic vessel's "radial interval" already IS this
        // single value; an elliptic vessel's current radius is bounded
        // above by its apoapsis).
        double currentRadius = vessel.ParentRelativeState(_clock.CurrentSeconds).Position.Length;
        SimTime? earliest = null;
        foreach (DebrisField field in fields)
        {
            if (field.Scattered || field.Particles.Count == 0 || !ReferenceEquals(field.Parent, parent))
                continue;
            // Guards a false positive in TrajectoryPredictor.NextRadiusCrossing
            // itself: given "not currently overlapping" (checked above), an
            // orbit whose CURRENT radius is already below the field's outer
            // edge is NOT approaching it from outside — it is either
            // entirely below the band's inner edge (an elliptic orbit whose
            // apoapsis never reaches MinRadius, proven un-crossable — see
            // this method's own remarks) or already past the band on the
            // inner side (hyperbolic). Either way NextRadiusCrossing would
            // report "already inside" (it only tests the ONE MaxRadius
            // threshold, blind to MinRadius) and hand back a bogus
            // immediate tick. Only a vessel currently AT OR BEYOND the
            // outer edge — genuinely approaching from outside — has a real
            // entry ahead of it.
            if (currentRadius < field.MaxRadius)
                continue;
            SimTime? crossing = TrajectoryPredictor.NextRadiusCrossing(
                parent, orbit, _clock, _clock.Now, field.MaxRadius);
            if (crossing is { } c && (earliest is not { } e || c.Ticks < e.Ticks))
                earliest = c;
        }
        if (earliest is not { } tick)
            return;
        if (tick.Ticks < _clock.TickCount)
            tick = _clock.Now;
        _debrisCrossingEvents[vessel] = Scheduler.Schedule(
            tick, $"Debris band entry: {vessel.Name}", () => OnDebrisCrossingEvent(vessel));
    }

    /// <summary>
    /// Fires at the exact tick <see cref="RescheduleDebrisCrossing"/>
    /// predicted. Registration-guarded no-op (Phase 8 precedent,
    /// <see cref="ExecuteManeuver"/>'s identical guard) — there is nothing
    /// left to DO once it passes: this event's only purpose is forcing
    /// <see cref="Advance"/>'s chunk boundary onto this exact tick, and the
    /// loop's own re-clamp-after-events step reads live orbit/field state
    /// fresh immediately afterward, so <see cref="ClampWarp"/> already
    /// reflects the crossing with no help from this handler.
    /// </summary>
    private void OnDebrisCrossingEvent(Vessel vessel)
    {
        _debrisCrossingEvents.Remove(vessel);
        if (!_vessels.Contains(vessel))
            return;
    }

    /// <summary>Rails → physics: evaluate the elements at the current tick,
    /// activate integration (Invariant 7 transition A). From LANDED this is
    /// TAKEOFF (Phase 7): the initial state is the surface point moving at
    /// the body's surface velocity ω × r — rotation help comes for free.</summary>
    public void SwitchToPhysics(Vessel vessel) => SwitchToPhysics(vessel, engineManaged: false);

    /// <summary>The shared body. <paramref name="engineManaged"/> false means
    /// a caller asked for physics explicitly, so automatic switching must not
    /// take it back out (§38).</summary>
    private void SwitchToPhysics(Vessel vessel, bool engineManaged)
    {
        RequireRegistered(vessel);
        if (vessel.Mode == VesselMode.Physics)
            throw new InvalidOperationException($"'{vessel.Name}' is already in physics mode.");
        OrbitalState state = vessel.Mode == VesselMode.Landed
            ? vessel.ParentRelativeState(_clock.CurrentSeconds)
            : OrbitalMechanics.ToStateVectors(vessel.Orbit, _clock.CurrentSeconds);
        // Takeoff inherits the body's rotation the same way it inherits ω × r:
        // ParentRelativeAttitude returns the co-rotating pose and the parent's
        // angular velocity while LANDED, and the frozen pose on rails.
        AttitudeState attitude = vessel.ParentRelativeAttitude(_clock.CurrentSeconds);
        bool stood = vessel.Mode == VesselMode.Landed;
        vessel.EnterPhysics(state, attitude);
        vessel.SetModeAuthority(engineManaged);
        RescheduleTransition(vessel);   // cancels the rails transition event
        if (stood) LetFall(vessel);
    }

    /// <summary>Physics → rails: recover elements from the integrated state
    /// at the current tick (Invariant 7 transition B). Throws if the state
    /// is in the unsupported parabolic band, or inside the parent's
    /// atmosphere — rails cannot represent drag (Phase 7).</summary>
    public void SwitchToRails(Vessel vessel)
    {
        RequireRegistered(vessel);
        if (_nBodySource?.Invoke() is not null)
            throw new InvalidOperationException("Active n-body windows require integrated vessel motion.");
        if (vessel.Mode != VesselMode.Physics)
            throw new InvalidOperationException(
                $"'{vessel.Name}' is not in physics mode (landed vessels take off via SwitchToPhysics).");
        if (vessel.PhysicsPosition.Length < vessel.Parent.AtmosphereTopRadius)
            throw new InvalidOperationException(
                $"'{vessel.Name}' is inside {vessel.Parent.Name}'s atmosphere — " +
                "rails cannot represent drag (Phase 7).");
        // With the policy on, a manual switch below the physics altitude
        // would be undone at the next tick. Refusing is stateless: nothing to
        // remember, nothing to save, nothing to diverge across a reload
        // (§38). Turn AutoModeSwitching off to have it your way.
        if (AutoModeSwitching
            && vessel.PhysicsPosition.Length < Math.Max(vessel.Parent.PhysicsEntryRadius, GroundEntryRadius(vessel))
            && !CoastsClear(vessel, vessel.PhysicsPosition, vessel.PhysicsVelocity))
            throw new InvalidOperationException(
                $"'{vessel.Name}' is below {vessel.Parent.Name}'s physics altitude " +
                $"({vessel.Parent.PhysicsAltitude:N0} m) on an orbit that reaches the ground or the air — automatic switching would " +
                "put it straight back. Set AutoModeSwitching = false to override.");
        OrbitalElements elements = OrbitalMechanics.FromStateVectors(
            vessel.PhysicsPosition, vessel.PhysicsVelocity,
            vessel.Parent.GravitationalParameter, _clock.CurrentSeconds);
        vessel.EnterRails(elements);
        vessel.SetModeAuthority(true);
        RescheduleTransition(vessel);
    }

    /// <summary>
    /// Forces <paramref name="vessel"/> out from under its current parent
    /// into PHYSICS around <paramref name="newParent"/> — the orphaning
    /// operation a Phase 13b transaction commit runs when it removes a
    /// vessel's world, or otherwise changes its parent chain out from under
    /// it (design record §12, spec pin k). INTERNAL: there is no game-side
    /// caller — <c>BodyTransaction.Commit</c> (Task 6) is the only one, the
    /// same one-way BSC → SMC direction every other body-triggered vessel
    /// mutation already uses (<see cref="ReseatLandedVessels"/>,
    /// <see cref="RepredictForBodyChange"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deliberately NOT a call to <see cref="SwitchToPhysics(Vessel)"/>: that
    /// method asserts registration and a not-already-physics precondition
    /// meant for a live, ordinary caller, and reasons about
    /// <see cref="Vessel.Parent"/> as today's still-legal SOI owner. During a
    /// commit, <paramref name="vessel"/>'s CURRENT <see cref="Vessel.Parent"/>
    /// may be a body the SAME transaction just removed — still reachable as
    /// an OBJECT (see below), but not something a live-caller-shaped guard
    /// should be reasoning about.
    /// </para>
    /// <para>
    /// <b>Continuity (pin k).</b> The vessel's absolute position and
    /// velocity — including LANDED's ω×r surface-velocity term — are
    /// conserved to 1e-9 relative across the call. The OLD absolute state is
    /// composed via <paramref name="vessel"/>'s OLD parent OBJECT chain: the
    /// same private <see cref="AbsoluteState(Vessel, double)"/> helper
    /// <see cref="Reparent"/> already trusts for an ordinary live SOI
    /// handoff, which walks <see cref="CelestialBody.Parent"/> pointers
    /// directly rather than looking the old parent up BY NAME in a
    /// <see cref="StarSystem"/>'s registry (which may no longer contain it).
    /// This is why a removed body still composes correctly here: removing a
    /// body from the system unlinks it from its OWN parent's
    /// <see cref="CelestialBody.Children"/> via
    /// <see cref="CelestialBody.DetachChildInternal"/>, which by design does
    /// NOT touch the removed body's own <see cref="CelestialBody.Parent"/> —
    /// see that method's doc comment. <paramref name="newParent"/>'s absolute
    /// state is read the ordinary public way
    /// (<see cref="CelestialBody.AbsoluteState"/>): it is the SURVIVING new
    /// SOI owner, untouched by whatever removed <paramref name="vessel"/>'s
    /// old one.
    /// </para>
    /// <para>
    /// Attitude is captured via <see cref="Vessel.ParentRelativeAttitude"/>
    /// BEFORE anything mutates — LANDED's co-rotating pose is only
    /// meaningful relative to the OLD parent and mode, both about to change.
    /// </para>
    /// <para>
    /// Entry is <see cref="Vessel.EnterPhysics(in OrbitalState, in AttitudeState)"/>
    /// (mode + attitude, and — per that method's own semantics — zeroes the
    /// atmospheric peaks the same way an ordinary physics entry does, while
    /// leaving <see cref="Vessel.TouchdownSpeed"/> untouched) followed by
    /// <see cref="Vessel.ReparentPhysics"/> (the exact mutator
    /// <see cref="Reparent"/> already uses for an ordinary PHYSICS-mode SOI
    /// handoff) to fix <see cref="Vessel.Parent"/> and restate the
    /// new-parent-relative position/velocity. Mode authority is forced to
    /// engine-managed (<see cref="Vessel.SetModeAuthority"/> true): the
    /// vessel did not ask for this move, so automatic switching may act on it
    /// again exactly as it would any other engine-initiated transition
    /// (round 7, §38). <see cref="RescheduleTransition"/> cancels whatever
    /// rails transition was pending — <paramref name="vessel"/> is now
    /// PHYSICS, so nothing new is scheduled, mirroring
    /// <see cref="SwitchToPhysics(Vessel, bool)"/>'s own last line.
    /// </para>
    /// </remarks>
    /// <param name="vessel">The vessel to orphan. Assumed already registered
    /// (an ordinary live vessel) — not re-validated the way a public,
    /// live-caller-facing method would.</param>
    /// <param name="newParent">The new SOI owner, already resolved by the
    /// caller (the commit walks the post-transaction hierarchy with the same
    /// predicate <see cref="UpdateSoiParent"/> uses internally).</param>
    /// <param name="cause">Free-text, forwarded by the caller to
    /// <see cref="BodyStateController.VesselOrphaned"/> — this method itself
    /// raises nothing; it only accepts the value so Task 6 has one fewer
    /// thing to plumb around this call.</param>
    internal void OrphanVessel(Vessel vessel, CelestialBody newParent, string cause) =>
        OrphanVesselWithCapturedFrames(vessel, newParent, cause, null, null);

    internal void OrphanVesselWithCapturedFrames(Vessel vessel, CelestialBody newParent, string cause,
        OrbitalState? capturedRoot, OrbitalState? resultingParentRoot)
    {
        ArgumentNullException.ThrowIfNull(vessel);
        ArgumentNullException.ThrowIfNull(newParent);
        ArgumentNullException.ThrowIfNull(cause);

        double t = _clock.CurrentSeconds;

        // Attitude first: LANDED's co-rotating pose reads Parent.Rotation
        // and Mode, both about to change under this vessel.
        AttitudeState attitude = vessel.ParentRelativeAttitude(t);

        // Absolute state via the OLD parent OBJECT chain (see remarks above)
        // — reusing the exact composition Reparent() already trusts for a
        // live SOI handoff, never the StarSystem registry.
        OrbitalState vesselAbsolute = capturedRoot ?? AbsoluteState(vessel, t);
        OrbitalState newParentAbsolute = resultingParentRoot ?? newParent.AbsoluteState(t);
        var relative = new OrbitalState(
            vesselAbsolute.Position - newParentAbsolute.Position,
            vesselAbsolute.Velocity - newParentAbsolute.Velocity);

        // Order between these two mutators only matters for which existing
        // mutator gets reused for which field (EnterPhysics owns mode +
        // attitude + peak resets; ReparentPhysics owns Parent + position/
        // velocity) — swapping them would leave a single-tick window where
        // Parent and Mode briefly disagree, but that window is internal to
        // this call and invisible to any external observer, so it is not a
        // correctness constraint the way the attitude-capture ordering above
        // is.
        vessel.EnterPhysics(relative, attitude);
        vessel.ReparentPhysics(newParent, relative.Position, relative.Velocity);
        vessel.SetModeAuthority(true);
        RescheduleTransition(vessel);
    }

    /// <summary>
    /// Replaces a RAILS vessel's elements outright — scenario setup and
    /// (Phase 5) impulsive maneuver execution. This is a chokepoint
    /// operation like the mode switches: it exists precisely so no caller
    /// ever needs another path to a vessel's orbit (Invariant 7).
    /// </summary>
    public void SetRailsOrbit(Vessel vessel, in OrbitalElements orbit)
    {
        RequireRegistered(vessel);
        if (vessel.Mode != VesselMode.Rails)
            throw new InvalidOperationException(
                $"'{vessel.Name}' is in physics mode; orbit replacement is a rails operation.");
        orbit.Validate();
        if (orbit.GravitationalParameter != vessel.Parent.GravitationalParameter)
            throw new ArgumentException(
                $"Orbit mu {orbit.GravitationalParameter} does not match SOI parent " +
                $"'{vessel.Parent.Name}'.", nameof(orbit));
        vessel.EnterRails(orbit);
        RescheduleTransition(vessel);
    }

    /// <summary>
    /// Pass-through to <see cref="Vessel.RefreshDisplayOrbitInternal"/> (13b
    /// hygiene, addendum B6): <c>BodyStateController.SetMass</c>'s one-way
    /// call direction (BSC → SMC, Invariant 7 extended) means it may never
    /// touch a <see cref="Vessel"/>'s internals directly, even for a
    /// same-mode display-only field write — this hop is the discipline, not
    /// <see cref="Vessel.RefreshDisplayOrbitInternal"/>'s own accessibility
    /// (which stays <c>internal</c>; nothing about its signature changed).
    /// No membership/mode checks: <see cref="BodyStateController"/> has
    /// already done everything relevant before calling this, the same
    /// stance <see cref="SetRailsOrbit"/> takes for its own vessel. Not
    /// public — unlike <see cref="SetRailsOrbit"/>, this is never a
    /// legitimate game operation on its own.
    /// </summary>
    internal void RefreshDisplayOrbitInternal(Vessel vessel, in OrbitalElements elements) =>
        vessel.RefreshDisplayOrbitInternal(elements);

    /// <summary>
    /// Splits a PHYSICS-mode vessel (Phase 8): a new debris/stage vessel is
    /// created at the source's exact position, registered, and left in
    /// PHYSICS mode; the source keeps integrating with the remaining mass.
    /// <paramref name="relativeSeparationVelocity"/> (debris minus
    /// remainder, parent-inertial frame; <see cref="Vec3d.Zero"/> allowed)
    /// is applied as a mass-weighted, momentum-conserving split:
    /// v_d = v + Δv·(m_r/m), v_r = v − Δv·(m_d/m), so
    /// m_d·v_d + m_r·v_r = m·v to FP64 rounding — a spring pushes both
    /// ways. Positions stay coincident at the split tick; the Δv separates
    /// the trajectories from the next tick on. Tick-boundary operation like
    /// every chokepoint call. Design record:
    /// docs/PROPOSAL-VESSEL-LIFECYCLE.md.
    /// </summary>
    /// <exception cref="ArgumentException">Source unregistered.</exception>
    /// <exception cref="InvalidOperationException">Source not in PHYSICS
    /// mode (staging happens under thrust; rails-mode separation is out of
    /// scope).</exception>
    /// <exception cref="ArgumentOutOfRangeException">Debris mass outside
    /// (0, source.MassKg), non-finite separation velocity, or invalid
    /// debris drag area / exhaust velocity.</exception>
    /// <param name="debrisProperties">Phase 10: the debris's own centre of mass
    /// and inertia tensor. Null (the default) makes it a point mass with no
    /// attitude, exactly as before. Either way the debris inherits the source's
    /// ORIENTATION and ANGULAR VELOCITY — both halves of a rigid body do. The
    /// ω × r velocity difference between the two new centres of mass is
    /// deliberately NOT modelled: the ratified Phase 8 stance is that the
    /// halves are coincident at the split tick, and a rotational velocity split
    /// would contradict a coincident position.</param>
    public Vessel Separate(
        Vessel source, string debrisName, double debrisMassKg,
        in Vec3d relativeSeparationVelocity,
        double debrisDragArea = 0.0, double debrisExhaustVelocity = 3000.0,
        MassProperties? debrisProperties = null)
    {
        RequireRegistered(source);
        if (source.Mode != VesselMode.Physics)
            throw new InvalidOperationException(
                $"'{source.Name}' is not in physics mode — separation is a PHYSICS-only " +
                "operation (docs/PROPOSAL-VESSEL-LIFECYCLE.md).");
        if (!double.IsFinite(debrisMassKg) ||
            debrisMassKg <= 0.0 || debrisMassKg >= source.MassKg)
            throw new ArgumentOutOfRangeException(nameof(debrisMassKg), debrisMassKg,
                $"Debris mass must be finite and inside (0, {source.MassKg}).");
        if (!double.IsFinite(relativeSeparationVelocity.X) ||
            !double.IsFinite(relativeSeparationVelocity.Y) ||
            !double.IsFinite(relativeSeparationVelocity.Z))
            throw new ArgumentOutOfRangeException(nameof(relativeSeparationVelocity));

        double mass = source.MassKg;
        double remainderMass = mass - debrisMassKg;   // bit-exact by construction
        Vec3d velocity = source.PhysicsVelocity;
        Vec3d debrisVelocity =
            velocity + relativeSeparationVelocity * (remainderMass / mass);
        Vec3d remainderVelocity =
            velocity - relativeSeparationVelocity * (debrisMassKg / mass);

        // The Vessel ctor demands rails elements whose mu matches the parent,
        // and a physics-mode source's stored Orbit can be stale across SOI
        // reparenting. A deterministic circular placeholder keeps the ctor
        // honest; it is never read in PHYSICS mode (same as every physics
        // vessel's Orbit today) and round-trips through saves byte-identically.
        var placeholder = new OrbitalElements(
            source.PhysicsPosition.Length, 0.0, 0.0, 0.0, 0.0, 0.0,
            _clock.CurrentSeconds, source.Parent.GravitationalParameter);
        var debris = new Vessel(debrisName, source.Parent, placeholder,
            debrisMassKg, debrisExhaustVelocity)
        {
            DragArea = debrisDragArea,
        };
        if (debrisProperties is { } rigid)
        {
            if (rigid.MassKg != debrisMassKg)
                throw new ArgumentException(
                    $"Debris mass properties say {rigid.MassKg} kg but debrisMassKg is " +
                    $"{debrisMassKg} kg; one vessel cannot have two masses.",
                    nameof(debrisProperties));
            if (rigid.InertiaAboutCom is { IsInvertible: false } singular)
                throw new ArgumentException(
                    $"Debris inertia tensor {singular} is singular.", nameof(debrisProperties));
            debris.SetRigidPropertiesInternal(rigid.CenterOfMass, rigid.InertiaAboutCom);
        }
        // PHYSICS before Register, so registration never predicts (and
        // schedules) a transition event from the placeholder elements. The
        // debris inherits the source's pose and spin — one rigid body split in
        // two keeps rotating as one until something acts on a half.
        debris.EnterPhysics(
            new OrbitalState(source.PhysicsPosition, debrisVelocity),
            new AttitudeState(source.Orientation, source.AngularVelocityBody));
        Register(debris);
        source.ApplySeparationImpulse(remainderVelocity, remainderMass);
        return debris;
    }

    /// <summary>
    /// Sets a vessel's mass (and optionally vₑ) outright (Phase 8) — the
    /// primitive behind stage jettison without tracked debris, engine
    /// swaps, and any future game-side refuel. Any mode, tick-boundary.
    /// Policy-free by ratified ruling (2026-07-13): the engine does NOT
    /// enforce monotonic decrease — propellant accounting is game-side.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Non-finite or
    /// non-positive mass or exhaust velocity.</exception>
    public void SetMassProperties(Vessel vessel, double massKg,
        double? exhaustVelocity = null)
    {
        RequireRegistered(vessel);
        if (!double.IsFinite(massKg) || massKg <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(massKg), massKg,
                "Mass must be finite and > 0.");
        if (exhaustVelocity is { } ve && (!double.IsFinite(ve) || ve <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(exhaustVelocity), ve,
                "Exhaust velocity must be finite and > 0.");
        vessel.SetMassPropertiesInternal(massKg, exhaustVelocity);
    }

    /// <summary>
    /// Sets mass, centre of mass and inertia tensor together (Phase 10) — the
    /// Phase 8 primitive widened to the full rigid body. Any mode,
    /// tick-boundary, policy-free in the same ratified sense: increases are
    /// allowed and propellant accounting stays game-side.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THIS is where semi-definite becomes definite. A non-null tensor must be
    /// invertible; a degenerate one — a rod of point masses, which has no
    /// inertia about the rod — is refused by name here rather than producing
    /// infinite angular acceleration inside the integrator. A null tensor is
    /// accepted and means the vessel does not rotate (decision 8).
    /// </para>
    /// <para>
    /// The engine NEVER scales the tensor as mass depletes (decision 1): it
    /// cannot know how the game's tanks drain, and a uniform scale would keep
    /// the centre of mass stationary, which is precisely the effect a builder
    /// wants to feel. A game that burns off most of its mass should call this
    /// again.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Invalid mass properties or
    /// exhaust velocity.</exception>
    /// <exception cref="InvalidOperationException">A singular tensor, or
    /// clearing the tensor on a vessel that has thrusters mounted (they would
    /// produce torque with nothing to resist it). Clearing it on a SPINNING
    /// vessel is allowed and zeroes the spin — a body with no rotational
    /// inertia cannot be rotating.</exception>
    public void SetMassProperties(Vessel vessel, in MassProperties properties,
        double? exhaustVelocity = null)
    {
        RequireRegistered(vessel);
        properties.Validate();
        if (exhaustVelocity is { } ve && (!double.IsFinite(ve) || ve <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(exhaustVelocity), ve,
                "Exhaust velocity must be finite and > 0.");
        if (properties.InertiaAboutCom is { } inertia)
        {
            if (!inertia.IsInvertible)
                throw new InvalidOperationException(
                    $"'{vessel.Name}' was given a singular inertia tensor {inertia}: it has " +
                    "no inertia about at least one axis (a point mass, or a rod of point " +
                    "masses about the rod), so its angular acceleration is undefined. Give " +
                    "at least one part real extent.");
        }
        else if (vessel.Thrusters.Count > 0)
        {
            throw new InvalidOperationException(
                $"'{vessel.Name}' has {vessel.Thrusters.Count} mounted thruster(s); clearing " +
                "its inertia tensor would leave torque with nothing to resist it. Unmount " +
                "them first with SetThrusters([]).");
        }

        Vec3d before = HullOrigin(vessel);
        vessel.SetMassPropertiesInternal(properties.MassKg, exhaustVelocity);
        vessel.SetRigidPropertiesInternal(properties.CenterOfMass, properties.InertiaAboutCom);
        // Fuel that moves about inside does not move a hull that lies on something.
        if (vessel.RestsOn.Count > 0) vessel.MoveLandedInternal(before + vessel.LandedBodyFixedOrientation.Rotate(vessel.CenterOfMass));
        ReseatGround(vessel);
        LetFallIfMoved(vessel, before);
        if (vessel.Mode == VesselMode.Rails && vessel.GroundContactPoints.Count > 0) RescheduleTransition(vessel);
    }

    /// <summary>
    /// Sets orientation and body-frame angular velocity outright (Phase 10) —
    /// scenario setup, and the only way to point a craft somewhere without
    /// torquing it there. Tick-boundary, like every chokepoint call.
    /// </summary>
    /// <remarks>The orientation is normalized on entry: a non-unit input is a
    /// composition artefact, not a mistake, so it is fixed rather than
    /// refused.</remarks>
    /// <remarks>LANDED: the pose is stored BODY-FIXED, so a craft repointed on
    /// the pad keeps turning with the ground and stays exact under any warp.
    /// The angular velocity of a landed vessel is the parent's, analytically,
    /// so a non-zero spin is refused rather than silently overwritten.</remarks>
    /// <exception cref="InvalidOperationException">The vessel has no inertia
    /// tensor — attitude is not simulated for it (decision 8) — or a non-zero
    /// spin was asked of a LANDED vessel.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Non-finite input, or an
    /// orientation of zero length.</exception>
    public void SetAttitude(Vessel vessel, in QuatD orientation, in Vec3d angularVelocityBody)
    {
        RequireRegistered(vessel);
        if (vessel.Inertia is null)
            throw new InvalidOperationException(
                $"'{vessel.Name}' has no inertia tensor, so it has no attitude to set. " +
                "Give it mass properties first (SetMassProperties).");
        if (!double.IsFinite(orientation.X) || !double.IsFinite(orientation.Y) ||
            !double.IsFinite(orientation.Z) || !double.IsFinite(orientation.W))
            throw new ArgumentOutOfRangeException(nameof(orientation), orientation.ToString(),
                "Orientation must be finite.");
        if (orientation.LengthSquared <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(orientation), orientation.ToString(),
                "Orientation must have non-zero length.");
        if (!double.IsFinite(angularVelocityBody.X) || !double.IsFinite(angularVelocityBody.Y) ||
            !double.IsFinite(angularVelocityBody.Z))
            throw new ArgumentOutOfRangeException(nameof(angularVelocityBody),
                angularVelocityBody.ToString(), "Angular velocity must be finite.");

        QuatD normalized = orientation.Normalized();
        if (vessel.Mode == VesselMode.Landed)
        {
            // Adversarial review, finding 2: this used to write only the
            // PHYSICS-side fields, which the LANDED read path never consults —
            // so pointing a rocket on the pad silently did nothing, and
            // takeoff carried the touchdown pose instead. LANDED keeps its
            // pose in the rotating frame, so convert into it exactly as
            // touchdown does.
            if (angularVelocityBody != Vec3d.Zero)
                throw new InvalidOperationException(
                    $"'{vessel.Name}' is landed, so its angular velocity is the parent's " +
                    $"(ω × r comes for free); {angularVelocityBody} cannot be imposed on it. " +
                    "Pass Vec3d.Zero, or take off first with SwitchToPhysics.");
            vessel.SetLandedOrientationInternal(
                vessel.Parent.Rotation is { } rotation
                    ? rotation.OrientationAt(_clock.CurrentSeconds).Conjugate() * normalized
                    : normalized);
        }

        vessel.SetAttitudeInternal(normalized, angularVelocityBody);
        ReseatGround(vessel);
        if (vessel.Mode == VesselMode.Landed) LetFall(vessel);
    }

    /// <summary>
    /// Mounts (or replaces) a vessel's thrusters (Phase 10). A build-time act,
    /// like mass properties — per-tick throttling is
    /// <see cref="Vessel.SetThrottle"/>, and gimballing is a re-mount. Passing
    /// an empty list unmounts everything and restores the legacy single-vector
    /// thrust path.
    /// </summary>
    /// <exception cref="InvalidOperationException">The vessel's legacy
    /// <see cref="Vessel.ThrustNewtons"/> is non-zero (the two paths are
    /// mutually exclusive, decision 2), or it has no inertia tensor to torque.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A thruster fails
    /// <see cref="Thruster.Validate"/>.</exception>
    public void SetThrusters(Vessel vessel, IReadOnlyList<Thruster> thrusters)
    {
        RequireRegistered(vessel);
        ArgumentNullException.ThrowIfNull(thrusters);
        if (thrusters.Count > 0)
        {
            if (vessel.ThrustNewtons != 0.0)
                throw new InvalidOperationException(
                    $"'{vessel.Name}' is commanding {vessel.ThrustNewtons} N through the legacy " +
                    "thrust path; it and mounted thrusters are mutually exclusive. Zero " +
                    "ThrustNewtons first.");
            if (vessel.Inertia is null)
                throw new InvalidOperationException(
                    $"'{vessel.Name}' has no inertia tensor, so an off-centre thruster would " +
                    "have nothing to torque. Give it mass properties first.");
            foreach (Thruster thruster in thrusters)
                thruster.Validate();
        }
        vessel.SetThrustersInternal(thrusters);
    }

    /// <summary>
    /// Unregisters a vessel (Phase 8) — the inverse of
    /// <see cref="Register"/>, and what a game-side burning-up rule calls
    /// after deciding destruction. Cancels the vessel's engine-scheduled
    /// transition event (atmosphere entry / SOI). Outstanding maneuver
    /// events for it stay queued and fire as no-ops with the handle's
    /// Fired flag set (matching the rails-only skip's observable
    /// semantics). Legal from event and <see cref="Touchdown"/> callbacks —
    /// those run between integration chunks. The engine NEVER calls this
    /// itself: destruction is a game rule.
    /// </summary>
    /// <exception cref="ArgumentException">Vessel not registered (including
    /// double-removal).</exception>
    public void Remove(Vessel vessel)
    {
        RequireRegistered(vessel);
        if (_transitionEvents.Remove(vessel, out SimEventHandle? pending))
            Scheduler.Cancel(pending);
        // Mirrors the line above exactly (review fix round 1): a debris
        // crossing event left armed on a removed vessel is a live
        // Scheduler entry closing over an object nothing else references —
        // a GC leak, AND a phantom chunk boundary that throttles every
        // OTHER vessel's warp (Advance's step-splitting has no way to know
        // the event is meaningless) until it fires, which for a vessel on
        // an elliptic orbit that was still only "approaching" may never
        // happen at all.
        if (_debrisCrossingEvents.Remove(vessel, out SimEventHandle? pendingDebris))
            Scheduler.Cancel(pendingDebris);
        _vessels.Remove(vessel);
        LetFall(vessel);
    }

    /// <summary>
    /// SOI-transition check and handoff for one vessel: exits to the
    /// grandparent when outside the parent's sphere, descends into a child
    /// body's sphere when inside one. Repeats until stable (a single tick
    /// can legitimately exit a moon AND enter another sibling at high warp).
    /// Absolute position and velocity are conserved through every handoff
    /// (acceptance b). Returns true if the parent changed.
    /// </summary>
    public bool UpdateSoiParent(Vessel vessel)
    {
        RequireRegistered(vessel);
        if (vessel.Mode == VesselMode.Landed)
            return false;   // on the ground = in the parent's sphere, always
        double t = _clock.CurrentSeconds;
        bool changed = false;

        // Bounded by tree depth per iteration direction; loop caps at a
        // handful of hops in any sane system.
        for (int hop = 0; hop < 16; hop++)
        {
            OrbitalState relative = vessel.ParentRelativeState(t);
            CelestialBody parent = vessel.Parent;

            CelestialBody? newParent = null;
            if (parent.Parent is not null && relative.Position.Length > parent.SoiRadius)
            {
                newParent = parent.Parent;
            }
            else
            {
                foreach (CelestialBody child in parent.Children)
                {
                    Vec3d childRelative = child.ParentRelativeState(t).Position;
                    if ((relative.Position - childRelative).Length < child.SoiRadius)
                    {
                        newParent = child;
                        break;
                    }
                }
            }

            if (newParent is null)
            {
                if (changed)
                    RescheduleTransition(vessel);   // new leg → new prediction
                return changed;
            }

            Reparent(vessel, newParent, t);
            changed = true;
        }
        throw new InvalidOperationException(
            $"SOI handoff for '{vessel.Name}' did not stabilize — system definition suspect.");
    }

    private void Reparent(Vessel vessel, CelestialBody newParent, double t)
    {
        // Compose to absolute, re-express relative to the new parent.
        OrbitalState vesselAbs = AbsoluteState(vessel, t);
        OrbitalState parentAbs = newParent.AbsoluteState(t);
        Vec3d position = vesselAbs.Position - parentAbs.Position;
        Vec3d velocity = vesselAbs.Velocity - parentAbs.Velocity;

        if (vessel.Mode == VesselMode.Physics)
        {
            vessel.ReparentPhysics(newParent, position, velocity);
        }
        else
        {
            OrbitalElements elements = OrbitalMechanics.FromStateVectors(
                position, velocity, newParent.GravitationalParameter, t);
            vessel.ReparentRails(newParent, elements);
        }
    }

    private static OrbitalState AbsoluteState(Vessel vessel, double t)
    {
        OrbitalState parent = vessel.Parent.AbsoluteState(t);
        OrbitalState local = vessel.ParentRelativeState(t);
        return new OrbitalState(parent.Position + local.Position, parent.Velocity + local.Velocity);
    }

    private void RequireRegistered(Vessel vessel)
    {
        ArgumentNullException.ThrowIfNull(vessel);
        if (!_vessels.Contains(vessel))
            throw new ArgumentException($"Vessel '{vessel.Name}' is not registered.");
    }
}
