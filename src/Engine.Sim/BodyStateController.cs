using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Reported when a Phase 13b transaction commit forces a vessel out of its
/// current SOI parent — the vessel's world was removed, or its parent chain
/// otherwise changed out from under it (design record §12, spec pin k). The
/// engine reports; it never decides whether this is a death or a very bad
/// day (§2, §22.14) — that judgment is entirely game-side.
/// </summary>
/// <param name="Vessel">The vessel that was orphaned.</param>
/// <param name="FormerParentName">The name of the body <see cref="Vessel"/>
/// was parented to immediately before the commit — captured by name because
/// the body object itself may already be gone from the system by the time a
/// handler runs.</param>
/// <param name="Cause">Free-text describing why (the same string
/// <see cref="SimulationModeController.OrphanVessel"/> was called with) —
/// e.g. the triggering event's id.</param>
/// <param name="NewParentRelativeState">The vessel's PHYSICS state relative
/// to its new SOI parent, immediately after the reparent — the same values
/// now readable from <see cref="Engine.Sim.Vessel.ParentRelativeState"/>.</param>
public readonly record struct VesselOrphanedEventArgs(
    Vessel Vessel, string FormerParentName, string Cause, OrbitalState NewParentRelativeState);

/// <summary>
/// Invariant 7's SECOND chokepoint (design record
/// docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md §0.2/§5, addendum §3.3): the
/// ONLY public mutator of celestial-body state, mirroring
/// <see cref="SimulationModeController"/>'s role for vessels. Every
/// <see cref="CelestialBody"/> mutator (<see cref="CelestialBody.AddCraterInternal"/>,
/// <see cref="CelestialBody.SetAtmosphereInternal"/>, and the rest of the
/// "chokepoint-only mutators" group) is <c>internal</c> precisely so this
/// class is the only path in from outside <c>Engine.Sim</c>.
/// </summary>
/// <remarks>
/// Call direction is ONE-WAY and enforced by convention, not the compiler:
/// this class may call into <see cref="SimulationModeController"/> (a body
/// event can reparent or re-predict a vessel — wired starting Task 6's
/// SetMass μ cascade); the reverse is FORBIDDEN.
/// <see cref="SimulationModeController"/> must never reference this type —
/// no cycles between the two chokepoints (Invariant 7, extended).
/// </remarks>
public sealed partial class BodyStateController
{
    // ---- Phase 13b Task 7 (design record §12, spec pin k): the orphaning
    // event surface. VesselOrphanedEventArgs and the event itself ship now so
    // Task 6's BodyTransaction.Commit has something to raise; the raise
    // itself (RaiseVesselOrphanedInternal's call site, in deterministic
    // order post-commit per §8.2 step 9) is Task 6's wiring, not this one's.
    private readonly StarSystem _system;
    private readonly SimClock _clock;
    // Unused by the Task 5 subset (AddCrater/SetAtmosphere touch no
    // vessels); stored now because the ctor's public shape is fixed by the
    // design record and Task 6's SetMass μ cascade re-predicts vessel
    // transitions through this exact reference (BSC → SMC, the one
    // permitted call direction).
    private readonly SimulationModeController _vessels;

    // Phase 13b Task 4 (design record §9.2-§9.3/§9.7, addendum §5.2/B12):
    // this controller's own debris registry. _debrisFields is insertion-
    // ordered (append-only, list-backed) — deliberately NOT a Dictionary,
    // so nothing here can accidentally feed non-deterministic enumeration
    // order into sim state (the same discipline StarSystem.Bodies's own
    // "never feed sim state" warning calls out for a Dictionary view).
    // _nextDebrisFieldId is system-wide and never reused, even once the
    // field it named is fully culled and removed — see DebrisField.Id's
    // doc comment for why that matters to cap-cull's tie-break.
    private readonly List<DebrisField> _debrisFields = [];
    private int _nextDebrisFieldId;

    /// <summary>
    /// Creates the chokepoint over an existing system.
    /// </summary>
    /// <param name="system">The system whose bodies this controller alone
    /// may mutate. Membership is checked by reference on every call — a
    /// body from a different <see cref="StarSystem"/> instance is refused.</param>
    /// <param name="clock">The shared sim clock (Task 6+: mutation ticks).</param>
    /// <param name="vessels">The vessel chokepoint this one may call into
    /// (one-way; see remarks on the type).</param>
    /// <param name="masterSeed">Stored and saved (Task 8) for Phase 13b's
    /// per-event deterministic substreams (design record §0.4). Not drawn
    /// from anywhere in 13a — no randomness is introduced by this task.</param>
    /// <exception cref="ArgumentNullException"><paramref name="system"/>,
    /// <paramref name="clock"/>, or <paramref name="vessels"/> is null.</exception>
    public BodyStateController(
        StarSystem system, SimClock clock, SimulationModeController vessels, ulong masterSeed)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(vessels);
        _system = system;
        _clock = clock;
        _vessels = vessels;
        MasterSeed = masterSeed;

        // Debris band warp rule (13b Task 8, design record §9.3, addendum
        // §5.4/B16), wired ONCE, here: SMC needs read access to the LIVE
        // field list without ever holding a reference to THIS class (the
        // one-way rule forbids SMC → BSC). This constructor already
        // receives the SMC instance as `vessels`, which is what makes
        // handing it a closure over our own DebrisFields property possible
        // without inverting that direction — see
        // SimulationModeController.AttachDebrisSource's own remarks for
        // the full reasoning (flagged there as a post-ratification wiring
        // decision).
        //
        // Task 11 (design record §9.6) adds the second half of the same seam,
        // for the same reason and in the same direction: a debris particle
        // striking a body has to reach OUR crater path from inside SMC's
        // step, and SMC may not name this class. A delegate closed over this
        // instance's own internal crater method is the identical trick — SMC
        // ends up able to APPLY a crater on demand while still never holding a
        // reference to the object that owns the body state.
        vessels.AttachDebrisSource(() => DebrisFields, AddCraterFromDebrisInternal);
        vessels.AttachNBodySource(() => _nBodyWindows.Count == 0 ? null : _nBodyWindows[0]);
    }

    /// <summary>Monotonic; bumped by every successful mutation (starts at
    /// 0). Derived caches (orbit-line and LOD-patch caches, demo display
    /// data) key on this to know "did anything change" without diffing
    /// full body state (design record §13). Saved and restored across
    /// save/load (Task 8) — see <see cref="RestoreGenerationInternal"/>.</summary>
    public long Generation { get; private set; }

    /// <summary>
    /// Raised once per vessel a commit orphans (design record §12, spec pin
    /// k) — after the transaction's structural changes are fully applied, in
    /// the deterministic order <c>BodyTransaction.Commit</c> (Task 6) raises
    /// them in. The engine reports these numbers and decides nothing about
    /// consequences (§2, §22.14): whether an orphaned LANDED vessel's crew
    /// survives, or a stranded PHYSICS vessel is recoverable, is entirely
    /// game-side.
    /// </summary>
    public event Action<VesselOrphanedEventArgs>? VesselOrphaned;

    /// <summary>
    /// Fires <see cref="VesselOrphaned"/>. INTERNAL — <c>BodyTransaction.Commit</c>
    /// (Task 6) is the only caller, raising one of these per orphaned vessel
    /// in commit order, post-application (§8.2 step 9). Not called by
    /// anything in this task; the surface ships now so Task 6 has it ready.
    /// </summary>
    internal void RaiseVesselOrphanedInternal(in VesselOrphanedEventArgs args)
    {
        var captured = args;
        PublishBodyNotification(() => VesselOrphaned?.Invoke(captured));
    }

    /// <summary>The save's single seeded randomness source (design record
    /// §0.4): every event's substream derives as
    /// <c>SplitMix64(masterSeed ^ eventId ^ tick)</c>, never from
    /// <see cref="System.Random"/> or any other unseeded source. Stored and
    /// exposed from 13a; nothing in 13a draws from it yet — the first
    /// substream consumer arrives in 13b.</summary>
    public ulong MasterSeed { get; }

    /// <summary>Every debris field this controller currently holds, in
    /// spawn order (design record §9.3, addendum §5.2). Mutated only by
    /// <see cref="SpawnFieldInternal"/>; a field emptied by cap culling is
    /// removed from this list entirely, never left as an empty husk.</summary>
    public IReadOnlyList<DebrisField> DebrisFields => _debrisFields;

    /// <summary>Hard cap on the TOTAL particle count across every
    /// <see cref="DebrisField"/> this controller holds — system-wide, not
    /// per field (design record §9.7, addendum B12). A spawn that would
    /// exceed it culls the lowest-mass particles first, ties broken
    /// deterministically; see <see cref="SpawnFieldInternal"/>'s own
    /// remarks for the exact tie-break.</summary>
    public const int MaxDebrisParticles = 2048;

    /// <summary>
    /// Rebuilds conservative bounds of nonempty, entirely rails debris
    /// fields from their current conics. Call between advances or from a
    /// post-step event handler. Fields with integrated particles retain
    /// their existing hull. Returns the number of changed fields.
    /// </summary>
    /// <remarks>
    /// Explicit deterministic maintenance, never camera- or load-triggered.
    /// Updated bounds are saved normally and crossings are re-predicted
    /// before returning. Future orbit rewrites still widen bounds normally.
    /// </remarks>
    public int RebuildDebrisBands()
    {
        int changed = 0;
        foreach (DebrisField field in _debrisFields)
            if (field.RebuildRailsBandInternal()) changed++;
        if (changed != 0)
        {
            Generation++;
            _vessels.RepredictDebrisBands();
        }
        return changed;
    }


    /// <summary>
    /// Validates, then appends one crater to <paramref name="body"/> (Tier
    /// 1, design record §6) — bumps <see cref="Generation"/> on success
    /// only. Refused atomically: every check below runs BEFORE
    /// <see cref="CelestialBody.AddCraterInternal"/> is ever called, so a
    /// throw leaves <paramref name="body"/> and <see cref="Generation"/>
    /// completely unchanged. <see cref="CelestialBody.MaxCratersPerBody"/>
    /// eviction (if the body is already at the cap) is
    /// <see cref="CelestialBody.AddCraterInternal"/>'s own structural rule,
    /// not a validation failure — nothing here refuses for being "full".
    /// </summary>
    /// <remarks>
    /// On success, every LANDED vessel parented to <paramref name="body"/>
    /// is re-seated onto the newly composed surface via
    /// <see cref="SimulationModeController.ReseatLandedVessels"/> (direction
    /// BSC → SMC, the one permitted direction): a crater rewrites
    /// <see cref="CelestialBody.SurfaceRadiusAt"/> — THE surface, read by
    /// both the renderer and touchdown — so a vessel already standing on
    /// this body would otherwise be left hovering at the pre-crater radius.
    /// The re-seat runs BEFORE <see cref="Generation"/>++ and preserves each
    /// vessel's body-fixed DIRECTION and <see cref="Vessel.TouchdownSpeed"/>
    /// bit-exactly; only the radius changes, becoming
    /// <see cref="CelestialBody.SurfaceRadiusAt"/> evaluated at that same
    /// direction. See PRECISION §43's re-seat ruling for why this is
    /// unconditional (every landed vessel on the body, not only those under
    /// the new crater) rather than conditioned on whether the surface moved
    /// under it.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="body"/> belongs
    /// to a different <see cref="StarSystem"/> than the one this controller
    /// was built over; or <paramref name="crater"/> violates
    /// <see cref="CraterValidation.FirstViolation"/> — <see cref="Crater.BodyFixedDirection"/>
    /// not unit length (band |‖d‖²−1| ≤ 1e-12, the same spirit as the Phase
    /// 12 species-sum band, PRECISION §43); <see cref="Crater.RadiusMeters"/>
    /// non-finite, non-positive, or reaches/exceeds the body's hemisphere arc
    /// (π·radius — no direction on the body could stay outside a crater
    /// that large); <see cref="Crater.DepthMeters"/> / <see cref="Crater.RimHeightMeters"/>
    /// non-finite or negative; <see cref="Crater.DepthMeters"/> at or beyond
    /// the body's <see cref="CelestialBody.Radius"/>; or
    /// <see cref="Crater.RimHeightMeters"/> plus the body's terrain amplitude
    /// at or beyond its <see cref="CelestialBody.PhysicsAltitude"/> (addendum
    /// B4, ratified 2026-08-03 — a rim reaching the physics-forcing band
    /// would leave rails unable to represent touchdown there).</exception>
    public void AddCrater(CelestialBody body, in Crater crater)
    {
        RequireMember(body);

        // The single shared predicate (13b hygiene, addendum B4/B6):
        // SaveGame.ValidateCrater calls the exact same helper against the
        // exact same seven checks, so the two can never drift out of
        // lockstep again (they used to duplicate all five original checks
        // verbatim — a ledgered dedup debt).
        string? violation = CraterValidation.FirstViolation(
            crater, body.Radius, body.PhysicsAltitude, body.Terrain?.AmplitudeMeters ?? 0.0);
        if (violation is not null)
            throw new ArgumentException($"Crater on '{body.Name}': {violation}.", nameof(crater));

        // Every check above ran before this line, so from here on nothing
        // is validation — it is application. The one residual throw past
        // this point is theoretical: ReseatLandedVessels carries its own
        // defensive ArgumentNullException.ThrowIfNull(body), but body was
        // already proven non-null by RequireMember at the top of this
        // method, so that guard cannot fire. Everything else in the two
        // calls below is pure arithmetic or a dumb setter — CraterProfile.
        // Evaluate is Atan2/Cross/Dot/comparisons with no throwing path for
        // any double input (NaN and Infinity included), Vec3d.Normalized
        // divides rather than throws on a degenerate length, and
        // Vessel.EnterLanded just assigns its three fields — so "nothing
        // can throw here" is true in practice, even though it would be a
        // stronger claim than the code's shape alone guarantees.
        body.AddCraterInternal(crater);
        // A crater rewrites CelestialBody.SurfaceRadiusAt — THE surface, read
        // by both the renderer and touchdown — so any vessel already standing
        // on this body is now standing at the wrong radius (the reference
        // bolide digs ~6 km, which is exactly how far above its own crater
        // floor the demo's lander was left hovering). Re-seating happens
        // BEFORE Generation++ so that anything keyed on the generation counter
        // (LOD-patch caches, demo display state) reads a body and its landed
        // vessels that already agree (adversarial find wf_0b509b36-4f3).
        // Direction BSC → SMC, the one permitted direction.
        _vessels.ReseatLandedVessels(body);
        // A crater raises the body's MAXIMUM surface radius by its own rim
        // height, which is one of the two terms in the floor a debris
        // particle's forced entry is armed against (13b Task 11 review fix
        // round 1, finding 1). Tiny compared with an atmosphere top — for a
        // body with air the floor does not move at all — but the airless case
        // is real, and this path is outside any step, so consistency costs
        // nothing here. The MID-STEP sibling below deliberately does NOT do
        // this; see its own remarks.
        _vessels.RepredictDebrisEntries();
        _vessels.RearmGroundEntries(body);
        Generation++;
        PublishCrater(body, crater);
    }

    /// <summary>
    /// The MID-STEP crater path (Phase 13b Task 11, design record §9.6): one
    /// debris particle that struck <paramref name="body"/>'s surface, applied
    /// from inside <see cref="SimulationModeController"/>'s own step through
    /// the delegate this class handed it at construction.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this is not <see cref="AddCrater"/>.</b> Public mutators are for
    /// callers who exist outside a step and can hear a refusal. This one's
    /// caller is a rock. Two things therefore differ, both ruled for Task 11:
    /// </para>
    /// <list type="number">
    /// <item><b>B4's bounds CLAMP instead of refusing</b>
    /// (<see cref="CraterValidation.ClampToBounds"/>, which carries the full
    /// rationale). The ruled invariant — no crater on any body ever violates
    /// B4 — is preserved exactly; only the response to an oversized candidate
    /// changes, because throwing out of an unrelated
    /// <see cref="SimulationModeController.Advance"/> call is not a refusal
    /// anyone can act on. A candidate with no legal form at all (a degenerate
    /// direction, or a body whose terrain already fills its physics altitude)
    /// leaves no mark.</item>
    /// <item><b>No <see cref="RequireMember"/>.</b> The body is a debris
    /// particle's <see cref="DebrisParticle.Parent"/>, which
    /// <see cref="SpawnFieldInternal"/> already proved is a member of this
    /// controller's system, and a commit refuses to remove a body that still
    /// has a field around it. Re-checking would be re-litigating a fact the
    /// step already depends on.</item>
    /// </list>
    /// <para>
    /// <b>Everything else is <see cref="AddCrater"/>, verbatim.</b>
    /// <see cref="CelestialBody.AddCraterInternal"/> (cap eviction included),
    /// then the landed re-seat, then <see cref="Generation"/>++ — in that
    /// order, so anything keyed on the counter reads a body and its landed
    /// vessels that already agree (PRECISION §43's re-seat ruling).
    /// </para>
    /// <para>
    /// <b>Generation and re-prediction, ruled (Task 11).</b> The counter IS
    /// bumped, once per applied crater: it exists so derived caches — LOD
    /// patches, the drawn ground, demo display state — can detect that
    /// <see cref="CelestialBody.SurfaceRadiusAt"/> changed, and a debris
    /// crater changes it exactly as much as a game-side one does. Skipping the
    /// bump to save a step's worth of work would trade one integer increment
    /// for a stale-surface bug. <see cref="SimulationModeController.RepredictForBodyChange"/>
    /// is deliberately NOT called: a crater moves the SURFACE, and the only
    /// input to a vessel's prediction that depends on it is the highest ground
    /// an orbit must clear (§80), which
    /// <see cref="SimulationModeController.RearmGroundEntries"/> sees to.
    /// <see cref="AddCrater"/> makes the same call; the two paths agree.
    /// </para>
    /// <para>
    /// <b>When it runs.</b> <see cref="SimulationModeController"/> stages these
    /// during the chunk and invokes them at END of step, after every vessel's
    /// state and the SOI safety net are settled — so the re-seat below cannot
    /// re-enter a chokepoint that is still mid-mutation, and the ordering is a
    /// function of the particle iteration order alone (Invariant 6).
    /// </para>
    /// <para>
    /// <b>No <c>RepredictDebrisEntries</c> here, unlike <see cref="AddCrater"/>
    /// — deliberate, and bounded</b> (13b Task 11 review fix round 1). A crater
    /// raises the body's maximum surface radius by its own rim height, which is
    /// one term of the floor a particle's forced entry is armed against, so in
    /// principle a re-arm belongs everywhere a crater lands. The public path
    /// pays it because it is outside any step. This one does not, for two
    /// reasons that hold together: the sweep is O(live particles) and this is
    /// the one crater path that can fire several times inside a single
    /// <c>Advance</c>; and the window it leaves open is a particle whose
    /// periapsis sits within ONE RIM HEIGHT of the maximum surface — which for
    /// a body with air is no window at all (the atmosphere top dominates the
    /// floor), and for an airless one means a rock already grazing the highest
    /// ground on the planet stays on rails for one more pass. Crucially it
    /// cannot open a TRAP: the demotion escape valve reads the same floor, so
    /// nothing gets stuck in PHYSICS either way. The next mutation of any kind
    /// re-arms it.
    /// </para>
    /// </remarks>
    internal void AddCraterFromDebrisInternal(CelestialBody body, Crater crater)
    {
        if (CraterValidation.ClampToBounds(
                crater, body.Radius, body.PhysicsAltitude,
                body.Terrain?.AmplitudeMeters ?? 0.0) is not { } legal)
            return;
        body.AddCraterInternal(legal);
        _vessels.ReseatLandedVessels(body);
        _vessels.RearmGroundEntries(body);
        Generation++;
        PublishCrater(body, legal);
    }

    /// <summary>
    /// Validates, then replaces <paramref name="body"/>'s atmosphere (Tier
    /// 1, design record §6). Validation is the constructor's, twice over:
    /// first <see cref="AtmosphereModel.Validate"/> (the model's own shape —
    /// finite, positive density/scale-height/top, exactly what the
    /// constructor runs before ever looking at the body it is attached to),
    /// then the SAME body-shape checks the constructor enforces at build
    /// time — terrain amplitude, sea level, and this body's frozen physics
    /// altitude must all stay below the candidate's top altitude — via
    /// <see cref="CelestialBody.ValidateAtmosphereCandidateInternal"/>: a
    /// body that could never have been constructed with this atmosphere
    /// can never be mutated into that shape either (design record addendum
    /// A8). Refused atomically: both validation passes run BEFORE
    /// <see cref="CelestialBody.SetAtmosphereInternal"/>, so a throw leaves
    /// <paramref name="body"/> (both <see cref="CelestialBody.Atmosphere"/>
    /// and <see cref="CelestialBody.AtmosphereSpecies"/>) and
    /// <see cref="Generation"/> completely unchanged. On success,
    /// <see cref="CelestialBody.AtmosphereSpecies"/> is cleared to null —
    /// the authored species list describes the atmosphere it was derived
    /// from, and once replaced it no longer describes anything real.
    /// </summary>
    /// <remarks>
    /// On success this also re-predicts every registered vessel through
    /// <see cref="SimulationModeController.RepredictForBodyChange"/>, in the
    /// same position <see cref="SetMass"/> does it (after the mutation, after
    /// <see cref="Generation"/>++, direction BSC → SMC). Air is as much a
    /// re-prediction trigger as mass: a rails vessel's armed forced-entry tick
    /// is computed from its parent's
    /// <see cref="CelestialBody.AtmosphereTopRadius"/>, so adding air to an
    /// airless body would otherwise leave every already-registered vessel with
    /// no armed entry (it would fly through the new atmosphere on rails
    /// forever whenever
    /// <see cref="SimulationModeController.AutoModeSwitching"/> is off), and
    /// removing air would leave a stale event armed at a radius that no longer
    /// means anything. <c>SaveGame.Load</c> re-predicts on registration and so
    /// repairs both silently — which made the omission a live-vs-reload
    /// divergence, i.e. an Invariant 6 break (adversarial find
    /// <c>wf_0b509b36-4f3</c>).
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="body"/> belongs
    /// to a different <see cref="StarSystem"/>; <paramref name="atmosphere"/>
    /// fails its own <see cref="AtmosphereModel.Validate"/> (non-finite or
    /// non-positive density/scale-height/top); or, with the same message the
    /// constructor would have thrown, its top altitude does not stay above
    /// the body's terrain amplitude or sea level.</exception>
    /// <exception cref="ArgumentOutOfRangeException">With the same message
    /// the constructor would have thrown, <paramref name="atmosphere"/>'s
    /// top altitude sits above the body's frozen physics altitude — the
    /// body already forces PHYSICS closer in than the proposed atmosphere
    /// top, so a lower physics altitude could never take effect.</exception>
    public void SetAtmosphere(CelestialBody body, AtmosphereModel? atmosphere)
    {
        RequireMember(body);
        atmosphere?.Validate();
        body.ValidateAtmosphereCandidateInternal(atmosphere);
        body.SetAtmosphereInternal(atmosphere);
        Generation++;
        // Same ordering as SetMass's step 5, and for the same reason
        // (adversarial find wf_0b509b36-4f3): a rails vessel's pending
        // forced-entry event is a pure function of its parent's
        // AtmosphereTopRadius, which this call just rewrote. Without this,
        // adding air leaves every already-registered vessel with NO armed
        // entry, removing air leaves a STALE one armed at a radius with
        // nothing at it, and SaveGame.Load — which re-predicts on
        // registration — silently repairs both, so a live session and a
        // reloaded one fly differently from the same file (Invariant 6).
        _vessels.RepredictForBodyChange(body);
        // The particle half of that identical argument (13b Task 11 review fix
        // round 1, finding 1): a debris particle's forced entry is predicted
        // against its parent's AtmosphereTopRadius too, which this call just
        // rewrote. Adding air to an airless body newly puts particles in the
        // path of drag they must be integrated for; removing it leaves events
        // armed at a radius with nothing at it.
        _vessels.RepredictDebrisEntries();
    }

    /// <summary>
    /// Changes a body's μ and cascades the consequences (design record §5.2
    /// and §8.2, addendum §3.6, decision A10) — bumps
    /// <see cref="Generation"/> on success only.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>State vectors are the invariant; elements are derived</b> (§5.2).
    /// <see cref="OrbitalElements"/> carries the PARENT's μ, so changing a
    /// body's mass invalidates every child's elements by construction — mass
    /// change is never a local edit. The recipe, in §3.6's order:
    /// </para>
    /// <list type="number">
    /// <item>capture the parent-relative state of every direct child and of
    /// every registered vessel whose SOI parent is <paramref name="body"/>,
    /// all at ONE tick (the clock is read exactly once);</item>
    /// <item>run the whole refusal predicate — nothing has mutated yet;</item>
    /// <item>apply μ′, then each child's re-derived elements and
    /// <see cref="CelestialBody.SoiRadius"/>, then
    /// <paramref name="body"/>'s own <see cref="CelestialBody.SoiRadius"/>
    /// (every SOI radius goes through
    /// <c>CelestialBody.LaplaceSoiRadius</c>, so acceptance (d) is
    /// bit-exact by construction);</item>
    /// <item>hand the rails vessels' re-derived elements to the vessel
    /// chokepoint (<see cref="SimulationModeController.SetRailsOrbit"/>);
    /// PHYSICS vessels' state vectors are untouched — they already ARE the
    /// authoritative state — and LANDED vessels are body-fixed and
    /// μ-blind in the same sense; both, however, get their
    /// non-authoritative DISPLAY <see cref="Vessel.Orbit"/> re-derived from
    /// that same state under μ′ and written through
    /// <see cref="Vessel.RefreshDisplayOrbitInternal"/> (addendum B6 — kills
    /// the 13a-ledgered 9% <c>Period</c> jump a save/load round trip used to
    /// introduce silently);</item>
    /// <item>bump <see cref="Generation"/>, then re-predict through
    /// <see cref="SimulationModeController.RepredictForBodyChange"/>
    /// (direction BSC → SMC, as ruled).</item>
    /// </list>
    /// <para>
    /// <b>Continuity (acceptance (c)), scoped to what is measured.</b> Every
    /// affected child's and vessel's ABSOLUTE state at the mutation tick is
    /// unchanged to 1e-12 relative — the elements move, the world does not —
    /// <b>for re-derived eccentricities up to ≈0.9</b>, where the measured
    /// margin is three orders (PRECISION §44). It is NOT unconditional, as
    /// this comment previously claimed (adversarial find
    /// <c>wf_0b509b36-4f3</c>). Past e ≈ 0.9 the VELOCITY leg climbs steeply —
    /// the state → elements → state round trip recovers the anomaly through a
    /// division that goes singular as e → 1 — reaching ≈8.7e-12 at e = 0.99
    /// and ≈1.2e-10 at e = 0.999 in the parent-relative frame. The POSITION
    /// leg does not follow it: it plateaus around 1e-13 and never approaches
    /// the bound. Two things keep this a documentation problem rather than a
    /// correctness one: pushing a real child body past e ≈ 0.9999 requires
    /// collapsing its periapsis into its primary, which the eighth check
    /// refuses outright; and a circular child is a SEPARATE, unrelated regime
    /// (it re-derives onto an apsis, where recovering the mean anomaly goes
    /// through arccos(±1) and loses half the mantissa) — also documented in
    /// §44. The architect ruling on acceptance (c)'s own wording is pending;
    /// see the review queue.
    /// </para>
    /// <para>
    /// <b>Refusal (A10).</b> Any μ that would change SOI MEMBERSHIP is
    /// refused: 13a re-derives orbits, it does not restructure the
    /// hierarchy, and body reparenting is §8.3 / Phase 13b. The predicate is
    /// evaluated in full BEFORE the first mutator call, so a refusal leaves
    /// the system bit-identical — μ, every child's elements and SOI radius,
    /// every vessel's orbit, and <see cref="Generation"/> (the 13b
    /// transaction pin (g), applied early to the one 13a mutator that can
    /// refuse).
    /// </para>
    /// <para>
    /// <b>Scope, stated so it is auditable (Invariant 10).</b> Re-derivation
    /// is one level deep — §3.6's "every direct child of B" — because exactly
    /// two sets of SOI radii move: <paramref name="body"/>'s and its direct
    /// children's (a grandchild's own sphere does not, since neither its
    /// parent's μ nor its own <c>a</c> changes). The membership predicate
    /// covers the occupants of BOTH moved sets: children and vessels around
    /// <paramref name="body"/>, and grandchildren and vessels around each
    /// direct child. Vessels get the strict treatment because the engine acts
    /// on them unasked —
    /// <see cref="SimulationModeController.UpdateSoiParent"/> reparents a
    /// vessel the moment a sphere crosses it; bodies get it because nothing
    /// EVER reparents them, so a body left outside its parent's sphere is
    /// stranded permanently in a state the validator calls an error.
    /// </para>
    /// <para>
    /// Capture — something ending up INSIDE a sphere that grew — is checked
    /// for every vessel, in both directions: a vessel around the parent
    /// swallowed by <paramref name="body"/>'s grown sphere, and a vessel
    /// around <paramref name="body"/> swallowed by a direct child's. Both are
    /// decided on the captured positions at the mutation tick, which is the
    /// same snapshot <see cref="SimulationModeController.UpdateSoiParent"/>
    /// itself would act on at the next tick — so the predicate answers
    /// exactly the question that matters.
    /// </para>
    /// <para>
    /// ONE case is deliberately excluded: a SIBLING body sitting inside
    /// <paramref name="body"/>'s grown sphere. Not because it is
    /// undecidable — it is just as snapshot-decidable as the vessel cases —
    /// but because it is not a MEMBERSHIP change under §3.6. Bodies are never
    /// reparented: nothing in the engine moves a sibling into
    /// <paramref name="body"/>'s hierarchy, so the sibling keeps orbiting the
    /// same parent under the same elements and its membership is exactly what
    /// it was. What the state IS, is sphere OVERLAP — the same warning-class
    /// condition Phase 11's validator reports as <c>soi-exceeds-parent</c>,
    /// never an error. It becomes a real decision only when 13b introduces
    /// body reparenting (§8.3), which is where the rule for it belongs.
    /// </para>
    /// <para>
    /// <b>Debris fields (Phase 13b Task 4, fix round 1: task review finding
    /// 1).</b> Every RAILS <see cref="DebrisParticle"/> in a
    /// <see cref="DebrisField"/> parented DIRECTLY to <paramref name="body"/>
    /// carries an <see cref="OrbitalElements.GravitationalParameter"/> equal
    /// to <paramref name="body"/>'s (the house invariant, enforced by
    /// <see cref="DebrisParticle"/>'s own constructor) — exactly
    /// <paramref name="body"/>'s <c>railsAroundBody</c> vessels' situation
    /// above, and unlike a vessel's PHYSICS/LANDED display
    /// <see cref="Vessel.Orbit"/> (B6), a debris particle's RAILS
    /// <see cref="DebrisParticle.Orbit"/> is its ONLY and AUTHORITATIVE
    /// state (Tasks 9–10 read it as collision/broadphase truth). So this is
    /// captured and re-derived exactly like a rails vessel, not treated as
    /// cosmetic: a particle whose re-derived state has no representable
    /// conic refuses the WHOLE call, same as a child body or rails vessel
    /// would (see <see cref="Rederive"/>). A particle whose re-derived orbit
    /// REACHES the recomputed sphere is not refused but REMOVED — design
    /// record §9.6's SOI-escape rule, applied where the cascade creates the
    /// escape (13b whole-branch review, finding F); see
    /// <see cref="ApplyDebrisSoiEscape"/> for the rule and for why the "reparent
    /// if there is a valid new parent" branch is not reachable in 13b.
    /// PHYSICS-mode particles need
    /// nothing — their state vectors are already authoritative and
    /// untouched by a parent μ change. Fields parented to a CHILD of
    /// <paramref name="body"/> or to <paramref name="body"/>'s own parent
    /// are untouched here (their μ did not change) — mirroring the scope
    /// limit already stated above for grandchildren/<c>aroundChild</c>/
    /// <c>aroundParent</c> vessels: an SOI-membership check for THOSE
    /// fields (analogous to <c>aroundChild</c>/<c>aroundParent</c>) is not
    /// implemented by this fix round and is ledgered for whichever later
    /// task first needs it.
    /// </para>
    /// </remarks>
    /// <param name="body">The body whose μ changes.</param>
    /// <param name="gravitationalParameter">μ′, m³/s². Finite and &gt; 0.</param>
    /// <exception cref="ArgumentException"><paramref name="body"/> belongs to
    /// a different <see cref="StarSystem"/> than this controller was built
    /// over, or <paramref name="gravitationalParameter"/> is not finite
    /// and &gt; 0.</exception>
    /// <exception cref="InvalidOperationException">The new μ would produce a
    /// state the engine refuses, in any of the ways enumerated by the eight
    /// pre-mutation checks (PRECISION §44). Seven are SOI-MEMBERSHIP changes:
    /// a child body (check 1) or a registered RAILS/PHYSICS vessel (check 3)
    /// leaving <paramref name="body"/>'s sphere; a vessel around the parent
    /// captured by it (check 6); a grandchild body (check 2) or a vessel
    /// around a direct child (check 5) left outside that child's recomputed
    /// sphere; a vessel around <paramref name="body"/> captured by a direct
    /// child's grown sphere (check 4); or the new μ leaving a body's
    /// physics-exit radius at or beyond its own sphere (check 7 — the
    /// constructor's verdict, re-run against the recomputed spheres). The
    /// eighth is not a membership change but the same class of permanent
    /// damage: a direct child whose re-derived PERIAPSIS reaches or drops
    /// below <paramref name="body"/>'s surface (check 8), which is
    /// <c>StarSystemValidator</c>'s <c>periapsis-below-surface</c> ERROR and
    /// therefore a save that can be written but never loaded. Separately —
    /// not one of the eight — also thrown when a child's, a RAILS vessel's,
    /// or a RAILS <see cref="DebrisParticle"/>'s (Task 4 fix round 1)
    /// re-derived state has no conic the engine can represent under the new
    /// μ (see <see cref="Rederive"/>; all three are membership-/state-
    /// critical, so a conversion failure there is a genuine refusal, not a
    /// display-only concern). A PHYSICS or LANDED vessel's DISPLAY orbit
    /// (B6) never throws this way — <see cref="RederiveDisplayOrbit"/>
    /// falls back to patching the stale μ rather than refusing the whole
    /// call over a vessel's momentarily-degenerate state; a PHYSICS debris
    /// particle likewise never throws this way, since it has no rails
    /// Orbit to re-derive at all. Nothing is mutated and
    /// <see cref="Generation"/> does not move.</exception>
    public void SetMass(CelestialBody body, double gravitationalParameter)
    {
        RefusePairs();
        RefuseMassOrStructureDuringWindow();
        RequireMember(body);
        RequireValidMu(body, gravitationalParameter);
        // Capture + the eight checks, then apply — split into two internals
        // (Phase 13b Task 6) so BodyTransaction.Commit can run the SAME
        // predicate against a staged mass change during its validate phase
        // and apply it later, without either path duplicating a check or a
        // message. The single-mutation path below is byte-identical to what
        // it was when the two halves were one method.
        MassChangeCapture capture =
            CaptureMassChange(body, gravitationalParameter, _clock.CurrentSeconds);
        ApplyMassChange(capture);
        // ---- step 5.
        Generation++;
        _vessels.RepredictForBodyChange(body);
        // ...and the DEBRIS half of the same re-prediction (13b Task 11 review
        // fix round 1, finding 1). Step 4.75 above just rewrote every rails
        // particle's authoritative Orbit under mu', which moves its periapsis
        // — the exact input its armed forced-entry event was predicted from,
        // and the exact input that decides whether it should have one at all.
        // Raising a body's mu lowers its particles' periapses, so a particle
        // that legitimately had no event can silently acquire the need for one
        // and, unarmed, fly through the entry band and into the ground ON
        // RAILS. RepredictForBodyChange covers vessels only and
        // RepredictDebrisBands covers vessel band crossings, so neither
        // reaches this. Same position, same direction (BSC -> SMC), same
        // deterministic-superset stance as the call above.
        _vessels.RepredictDebrisEntries();
    }

    /// <summary>The μ argument check, shared by <see cref="SetMass"/> and the
    /// transaction path so both refuse the same values with the same
    /// message.</summary>
    private static void RequireValidMu(CelestialBody body, double gravitationalParameter)
    {
        if (!double.IsFinite(gravitationalParameter) || gravitationalParameter <= 0.0)
            throw new ArgumentException(
                $"New mu {gravitationalParameter} for '{body.Name}' must be finite and > 0.",
                nameof(gravitationalParameter));
    }

    /// <summary>Everything <see cref="SetMass"/>'s capture pass derived, held
    /// until the apply pass. Building one of these runs the full eight-check
    /// refusal predicate; holding one is a promise that the change is legal
    /// against the hierarchy AS CAPTURED.</summary>
    private readonly record struct MassChangeCapture(
        CelestialBody Body,
        double NewMu,
        double NewSoiRadius,
        double EscapeSoiRadius,
        (CelestialBody Body, OrbitalElements Elements, double SoiRadius, Vec3d Position)[] Children,
        List<(Vessel Vessel, OrbitalElements Elements)> RailsAroundBody,
        List<(Vessel Vessel, OrbitalElements Elements)> PhysicsDisplayOrbit,
        List<(Vessel Vessel, OrbitalElements Elements)> LandedDisplayOrbit,
        List<(DebrisField Field, DebrisParticle Particle, OrbitalElements Elements)> RailsParticles,
        List<(DebrisField Field, DebrisParticle Particle)> EscapedParticles);

    /// <summary>
    /// <see cref="SetMass"/>'s steps 1 and 2 — capture every affected state at
    /// ONE tick, then run the whole refusal predicate. NOTHING mutates here;
    /// every throw below happens before the caller's first mutator call,
    /// which is what makes both the single-mutation path and
    /// <c>BodyTransaction.Commit</c> atomic (13b pin (g)).
    /// </summary>
    /// <param name="body">The body whose μ changes.</param>
    /// <param name="gravitationalParameter">μ′.</param>
    /// <param name="t">The one tick the whole cascade is captured at.</param>
    /// <param name="staged">The MEMBERSHIP VIEW every check below is evaluated
    /// against: null on the single-mutation path (the live tree is the only
    /// tree there), and a commit's STAGED RESULT during
    /// <see cref="Commit"/>'s validate phase.</param>
    /// <remarks>
    /// <para>
    /// <b>Membership comes from <paramref name="staged"/>, values do not
    /// (13b whole-branch review, finding D).</b> WHO is in scope — which
    /// bodies are <paramref name="body"/>'s children, whose grandchildren
    /// those are, and therefore which vessels count as orbiting a direct
    /// child — is answered by <see cref="StagedHierarchy"/>'s own tree when a
    /// commit supplies one, and by the live tree otherwise. ONE view per
    /// capture, never a mix: reading the live <see cref="CelestialBody.Children"/>
    /// mid-commit re-derived a child the same transaction REMOVES and refused
    /// the transaction naming a body absent from the (validator-clean)
    /// result, which is what made "the disruption destroys the moon and most
    /// of the parent's mass" inexpressible as one atomic transaction. The
    /// same misfire reached vessels around a removed child through check 5,
    /// even though <see cref="ValidateVesselMembershipAgainstResult"/> skips
    /// exactly those vessels (§8.2 step 6 orphans them). A body §8.3
    /// reparents is likewise considered under its RESULT parent — dropped
    /// from a parent it leaves, picked up by one it arrives at — with the
    /// node's own result-parent-relative state, the only frame that body can
    /// be measured in.
    /// </para>
    /// <para>
    /// <b>What is deliberately NOT taken from the staged view.</b> The
    /// NUMBERS stay pre-transaction, exactly as
    /// <see cref="ValidateVesselMembershipAgainstResult"/>'s remarks describe
    /// the layering: <paramref name="body"/>'s own recomputed sphere is built
    /// from its LIVE semi-major axis and its LIVE parent's μ, and a child's
    /// recomputed sphere from that child's LIVE μ. Two staged mass changes on
    /// a parent/child pair therefore still each overestimate the other's
    /// resulting sphere, and the result-tree pass is still the layer that
    /// catches it — which is what keeps this layer's messages the earlier,
    /// more specific ones. Membership consistency is the whole of the change.
    /// </para>
    /// </remarks>
    private MassChangeCapture CaptureMassChange(
        CelestialBody body, double gravitationalParameter, double t,
        StagedHierarchy? staged = null)
    {
        double newMu = gravitationalParameter;
        // A staged mass change on a REMOVED body is refused by
        // StagedHierarchy.Build (CheckOperationConflicts) before this runs, so
        // the node exists; the throw is a backstop, not a reachable path.
        StagedHierarchy.Node? resultNode = staged is null
            ? null
            : staged.Find(body) ?? throw Refused(body, newMu,
                $"'{body.Name}' is not part of the resulting hierarchy");
        // ONE clock read for the whole cascade (§3.6 step 1: "at the current
        // tick") — the caller reads the clock once and passes t in, so every
        // state vector below is the same instant BY CONSTRUCTION, and a
        // commit's several cascades all share the transaction's single tick.

        // ---- step 1: capture + derive. NOTHING mutates in this block. The
        // FromStateVectors calls are the only other place this method can
        // throw, and they happen here, before anything has moved.

        // The body's own orbit is governed by its PARENT's mu, which did not
        // change — only the Laplace radius, which reads this body's mu. The
        // root has no parent and therefore no Laplace radius: +infinity, the
        // value the constructor gave it.
        double newSoiRadius = body.Parent is { } bodyParent
            ? CelestialBody.SoiRadiusFor(
                body.Orbit!.Value.SemiMajorAxis, body.Orbit.Value.Eccentricity, newMu, bodyParent.GravitationalParameter, bodyParent.Parent is null)
            : double.PositiveInfinity;

        // The sphere §9.6's DEBRIS escape rule is decided against, and the one
        // this body's sphere is actually written to (13b whole-branch review,
        // finding F). It differs from `newSoiRadius` only inside a commit, and
        // only for the layering reason this method's remarks already state:
        // `newSoiRadius` is built from PRE-transaction numbers (the live `a`,
        // the live parent's mu), while a staged node carries the sphere the
        // body will actually HAVE once the commit lands — the staged `a`, the
        // staged parent's mu, and §8.3's own reparenting. A refusal may be
        // conservative and layered (ValidateVesselMembershipAgainstResult is
        // the catch-all); an ACTION may not. Removing a particle against a
        // sphere the commit does not end up with would delete the wrong rocks
        // in one direction and leave the widen-only band unable to cover the
        // survivors in the other, so the escape rule and the sphere the band
        // caps against are deliberately the SAME number. Writing it here is not
        // a behavior change on either path: on the single-mutation path there
        // is no staged view and the two are identical, and inside a commit the
        // final pre-order pass writes this exact staged value again a few steps
        // later (see Commit's "FINAL authority" remark).
        double escapeSoiRadius = resultNode?.SoiRadius ?? newSoiRadius;

        // Position is kept alongside the derived elements: it is the centre of
        // this child's recomputed sphere, in the SAME body-relative frame as
        // the vessel positions below, which is what makes the capture check
        // one subtraction.
        IReadOnlyList<StagedHierarchy.Node>? resultChildren = resultNode?.Children;
        var children = new (CelestialBody Body, OrbitalElements Elements, double SoiRadius,
                            Vec3d Position)[resultChildren?.Count ?? body.Children.Count];
        for (int i = 0; i < children.Length; i++)
        {
            CelestialBody child = resultChildren is null ? body.Children[i]
                                                        : resultChildren[i].Body;
            // The state is read from the same view the child came from: a
            // staged node already carries its RESULT-parent-relative state
            // (§8.3 recomposes it on a reparent, and a staged SetState
            // replaces it), and for an untouched child it is the identical
            // ParentRelativeState(t) call at the identical tick.
            OrbitalState state = resultChildren is null
                ? child.ParentRelativeState(t)
                : resultChildren[i].State;
            OrbitalElements elements =
                Rederive(state, newMu, t, body, $"child body '{child.Name}'");
            children[i] = (child, elements, CelestialBody.SoiRadiusFor(
                elements.SemiMajorAxis, elements.Eccentricity, child.GravitationalParameter, newMu, body.Parent is null), state.Position);
        }

        // The cascade rewrites exactly TWO sets of spheres: this body's, and
        // every direct child's. Both sets' occupants are in scope for the
        // membership predicate (§3.6: "any body's or any rails/physics
        // vessel's SOI membership") — a child's sphere shrinking by a few
        // percent strands whatever was living in the shell it vacated, and on
        // the single-mutation path nothing ever reparents a BODY back. (Inside
        // a commit §8.3 DOES, which is exactly why the membership view above
        // is the staged result's: a body §8.3 rehomes is judged where it
        // lands, not where it started.) Reference identity is the key:
        // CelestialBody does not override Equals.
        var childSpheres = new Dictionary<CelestialBody, double>(children.Length);
        List<(CelestialBody Grandchild, double Apoapsis, CelestialBody Child, double ChildSoiRadius)>
            grandchildren = [];
        for (int i = 0; i < children.Length; i++)
        {
            (CelestialBody child, _, double childSoi, _) = children[i];
            childSpheres[child] = childSoi;
            // Same view, one level deeper — and the apoapsis is read from the
            // same view too: a staged node's Orbit is bit-identical to the
            // live one for a body nothing touched (StagedHierarchy's own
            // re-derivation gate), and the coherent value for one that moved.
            if (resultChildren is null)
                foreach (CelestialBody grandchild in child.Children)
                    grandchildren.Add(
                        (grandchild, grandchild.Orbit!.Value.ApoapsisRadius, child, childSoi));
            else
                foreach (StagedHierarchy.Node grandchild in resultChildren[i].Children)
                    grandchildren.Add(
                        (grandchild.Body, grandchild.Orbit!.Value.ApoapsisRadius, child, childSoi));
        }

        // Vessels are read from the mode controller's registered list, so
        // SetRailsOrbit below can never be handed an unregistered vessel (its
        // guard throws, which mid-application would break atomicity).
        List<(Vessel Vessel, OrbitalElements Elements)> railsAroundBody = [];
        List<(Vessel Vessel, double Radius, bool Hyperbolic, Vec3d Position)> radiusChecks = [];
        // B6 (addendum §3.4): PHYSICS/LANDED vessels parented directly to
        // `body` have a non-authoritative display Orbit whose mu is about to
        // go stale — captured here, alongside everything else, so a throw
        // from Rederive still happens during capture (nothing has mutated
        // yet), same as railsAroundBody's elements above.
        List<(Vessel Vessel, OrbitalElements Elements)> physicsDisplayOrbit = [];
        List<(Vessel Vessel, OrbitalElements Elements)> landedDisplayOrbit = [];
        List<(Vessel Vessel, CelestialBody Child, double Radius, double ChildSoiRadius, bool Hyperbolic)>
            aroundChild = [];
        List<(Vessel Vessel, double Distance)> aroundParent = [];
        Vec3d bodyPosition = body.Parent is null ? Vec3d.Zero : body.ParentRelativeState(t).Position;
        foreach (Vessel vessel in _vessels.Vessels)
        {
            // LANDED is body-fixed: analytic in the rotating frame, with no
            // conic and no dependence on mu at all for its ACTUAL state
            // (§3.6 step 4) — untouched by membership checks, which is why
            // this still `continue`s. Its DISPLAY Orbit is a different
            // question (B6): the mu it carries just changed too, if it is
            // parented directly to `body`.
            if (vessel.Mode == VesselMode.Landed)
            {
                if (ReferenceEquals(vessel.Parent, body))
                {
                    OrbitalState landedState = vessel.ParentRelativeState(t);
                    landedDisplayOrbit.Add(
                        (vessel, RederiveDisplayOrbit(landedState, newMu, t, vessel.Orbit)));
                }
                continue;
            }
            if (ReferenceEquals(vessel.Parent, body))
            {
                OrbitalState state = vessel.ParentRelativeState(t);
                if (vessel.Mode == VesselMode.Rails)
                {
                    OrbitalElements elements =
                        Rederive(state, newMu, t, body, $"vessel '{vessel.Name}'");
                    railsAroundBody.Add((vessel, elements));
                    radiusChecks.Add((vessel,
                        elements.IsHyperbolic ? state.Position.Length : elements.ApoapsisRadius,
                        elements.IsHyperbolic, state.Position));
                }
                else
                {
                    // PHYSICS: the state vectors ARE the authoritative
                    // state, so there is nothing to re-derive for
                    // MEMBERSHIP — only the radius to confirm. The DISPLAY
                    // Orbit (B6) is a separate question, re-derived from
                    // this same state under mu' below.
                    radiusChecks.Add((vessel, state.Position.Length, false, state.Position));
                    physicsDisplayOrbit.Add(
                        (vessel, RederiveDisplayOrbit(state, newMu, t, vessel.Orbit)));
                }
            }
            else if (childSpheres.TryGetValue(vessel.Parent, out double occupiedSoiRadius))
            {
                // A child's mu did NOT change, so this vessel's elements are
                // untouched — only the sphere around it moved. Nothing is
                // re-derived here; the bound is read straight off the orbit
                // it already has.
                bool open = vessel.Mode == VesselMode.Rails && vessel.Orbit.IsHyperbolic;
                double bound = vessel.Mode == VesselMode.Rails && !open
                    ? vessel.Orbit.ApoapsisRadius
                    : vessel.ParentRelativeState(t).Position.Length;
                aroundChild.Add((vessel, vessel.Parent, bound, occupiedSoiRadius, open));
            }
            else if (body.Parent is not null && ReferenceEquals(vessel.Parent, body.Parent))
            {
                aroundParent.Add((vessel,
                    (vessel.ParentRelativeState(t).Position - bodyPosition).Length));
            }
        }

        // Phase 13b Task 4 fix round 1 (task review finding 1): debris
        // fields parented DIRECTLY to `body` have RAILS particles whose
        // Orbit carries `body`'s mu too (the house invariant) — the exact
        // situation railsAroundBody captures for vessels above, except a
        // debris particle's rails Orbit is its ONLY authoritative state
        // (no PHYSICS/LANDED display-orbit fallback the way B6 gives
        // vessels), so a Rederive failure here refuses the WHOLE SetMass
        // call, same as a child body or rails vessel. PHYSICS-mode
        // particles are skipped entirely: their state vectors are already
        // authoritative and untouched by a parent mu change. Fields around
        // a CHILD of `body` or around `body`'s own parent are out of scope
        // here — see this method's own remarks for why.
        //
        // No staged-membership branch here, deliberately (finding D's audit of
        // the sibling loops): the only fields this loop looks at are the ones
        // parented to `body` itself, and `body` cannot be a body the same
        // transaction removes — StagedHierarchy.CheckOperationConflicts
        // refuses "removed AND mass-changed" outright. A field whose parent
        // leaves the system is Commit's own separate refusal.
        //
        // SOI ESCAPE (design record §9.6, 13b whole-branch review finding F).
        // The same cut that loosens a particle's orbit SHRINKS the sphere it
        // lives in, and the two move apart fast: a particle whose re-derived
        // apoapsis reaches `escapeSoiRadius` has left the body's sphere, and
        // nothing downstream would ever notice — DebrisParticle.Parent is
        // never mutated, no rails particle is ever radius-tested against its
        // parent's sphere the way UpdateSoiParent tests a vessel, and the
        // field's widen-only band CAPS at Parent.SoiRadius so it cannot even
        // represent the particle's reach (DebrisField.MaxRadius). It would
        // simply propagate in the wrong frame forever, invisible to the
        // broadphase. §9.6 rules this case: "reparent if there is a valid new
        // parent, otherwise remove"; ApplyDebrisSoiEscape, which consumes this
        // list, carries the reasoning for why REMOVE is the only branch 13b's
        // ruled structures can take — and flags that choice for the architect.
        //
        // Strict `<` (written as !(ok), so a NaN apoapsis escapes rather than
        // surviving) is the same bound the house invariant is stated in
        // everywhere else: ValidateDebrisSpec refuses a spawn whose MaxApoapsis
        // is not strictly under the parent's sphere, and the child-body check
        // above refuses at apoapsis == sphere too. An open conic falls out of
        // the same comparison with ApoapsisRadius == +infinity, which is
        // exactly right: a hyperbolic particle is leaving, definitively.
        List<(DebrisField Field, DebrisParticle Particle, OrbitalElements Elements)>
            railsParticlesAroundBody = [];
        List<(DebrisField Field, DebrisParticle Particle)> escapedParticles = [];
        foreach (DebrisField field in _debrisFields)
        {
            if (!ReferenceEquals(field.Parent, body)) continue;
            foreach (DebrisParticle particle in field.Particles)
            {
                if (particle.Mode != DebrisMode.Rails) continue;
                OrbitalState state = OrbitalMechanics.ToStateVectors(particle.Orbit, t);
                OrbitalElements elements = Rederive(
                    state, newMu, t, body, $"debris particle {particle.Id} in field {field.Id}");
                if (!(elements.ApoapsisRadius < escapeSoiRadius))
                    escapedParticles.Add((field, particle));
                else
                    railsParticlesAroundBody.Add((field, particle, elements));
            }
        }

        // ---- step 2: the refusal predicate, in full, before the first
        // mutator call. Every comparison is written as !(ok) so a NaN — which
        // compares false against everything — refuses rather than passing.

        foreach ((CelestialBody child, OrbitalElements elements, _, _) in children)
        {
            // Elliptic: the whole interval [r_peri, r_apo] must stay strictly
            // inside the recomputed sphere; r_apo is the binding end.
            // Hyperbolic falls out of the same comparison (ApoapsisRadius is
            // +infinity) and refusing is right: bodies are permanent members
            // of the hierarchy (the validator's body-orbit-open rule).
            if (staged?.IsLoose(child) == true) continue;
            if (!(elements.ApoapsisRadius < newSoiRadius))
                throw Refused(body, newMu,
                    $"child body '{child.Name}' would reach {elements.ApoapsisRadius:R} m from " +
                    $"'{body.Name}' (apoapsis under the new mu), at or beyond its recomputed " +
                    $"sphere of influence ({newSoiRadius:R} m). That is an SOI membership " +
                    "change; body reparenting ships with Phase 13b (design record §8.3)");
        }

        foreach ((CelestialBody child, OrbitalElements elements, _, _) in children)
        {
            // Check 8 (adversarial find wf_0b509b36-4f3). The other end of the
            // same re-derived conic: raising mu tightens a child's orbit, and a
            // periapsis that dips to or under THIS body's surface is exactly
            // StarSystemValidator's periapsis-below-surface ERROR — which
            // SaveGame.Load enforces, so accepting it writes a save that can
            // never be read back. Inclusive like the validator (refuse at
            // periapsis == radius, not only below it), and written as !(ok) so
            // a NaN periapsis refuses. CHILDREN ONLY: vessels legitimately fly
            // sub-surface trajectories — that is what automatic mode switching
            // and touchdown are for — and no validator rule forbids it.
            if (staged?.IsLoose(child) == true) continue;
            if (!(elements.PeriapsisRadius > body.Radius))
                throw Refused(body, newMu,
                    $"child body '{child.Name}' would drop to a periapsis of " +
                    $"{elements.PeriapsisRadius:R} m under the new mu, at or below '{body.Name}'s " +
                    $"surface ({body.Radius:R} m) — the validator's periapsis-below-surface " +
                    "ERROR, so the resulting system could be saved but never loaded again");
        }

        foreach ((CelestialBody grandchild, double apoapsis, CelestialBody child, double childSoi)
                 in grandchildren)
        {
            // A grandchild's own elements are untouched (its parent's mu did
            // not change), but the sphere it lives in just moved. Left
            // outside, it is stranded PERMANENTLY — nothing reparents bodies —
            // in the state StarSystemValidator reports as the child-outside-soi
            // ERROR, so a load of the resulting system would be refused.
            if (staged?.IsLoose(grandchild) == true) continue;
            if (!(apoapsis < childSoi))
                throw Refused(body, newMu,
                    $"body '{grandchild.Name}' orbits '{child.Name}' out to {apoapsis:R} m, at " +
                    $"or beyond '{child.Name}'s RECOMPUTED sphere of influence ({childSoi:R} m) " +
                    "— the cascade moves the child's sphere, and a body left outside one can " +
                    "never be reparented (design record §8.3, Phase 13b)");
        }

        // Where a window is being resolved every craft is handed over by its place and motion afterwards (PlanResolutionHandoffs), so
        // whose sphere it was in under the old masses decides nothing.
        if (staged is not null && _resolvingWindow is not null) { radiusChecks.Clear(); aroundChild.Clear(); aroundParent.Clear(); }

        foreach ((Vessel vessel, double radius, bool hyperbolic, _) in radiusChecks)
        {
            if (!(radius < newSoiRadius))
                throw Refused(body, newMu,
                    $"vessel '{vessel.Name}' would reach {radius:R} m from '{body.Name}' " +
                    (hyperbolic
                        ? "(its current radius, the only bound an open orbit has)"
                        : "(apoapsis under the new mu, or its current radius in PHYSICS mode)") +
                    $", at or beyond the recomputed sphere of influence ({newSoiRadius:R} m) — " +
                    "it would be handed off to another body by the change itself");
        }

        foreach ((Vessel vessel, _, _, Vec3d vesselPosition) in radiusChecks)
        {
            foreach ((CelestialBody child, _, double childSoi, Vec3d childPosition) in children)
            {
                // Capture, inward edition: lowering mu loosens a child's orbit
                // AND raises the (mu_child / mu_body) ratio, so the child's
                // sphere GROWS — and can grow over a vessel that was orbiting
                // the body outside it. Both positions were captured at the
                // same tick in the same body-relative frame, which is exactly
                // the snapshot UpdateSoiParent would test at the next Advance
                // before silently reparenting the vessel to the child.
                if (!((vesselPosition - childPosition).Length >= childSoi))
                    throw Refused(body, newMu,
                        $"vessel '{vessel.Name}' orbits '{body.Name}' only " +
                        $"{(vesselPosition - childPosition).Length:R} m from its child " +
                        $"'{child.Name}', inside that child's RECOMPUTED sphere of influence " +
                        $"({childSoi:R} m) — the cascade grows the sphere over the vessel, and " +
                        "it would be captured");
            }
        }

        foreach ((Vessel vessel, CelestialBody child, double radius, double childSoi, bool open)
                 in aroundChild)
        {
            // Same shell, vessel edition: UpdateSoiParent hands it to the
            // grandparent at the very next Advance, silently.
            if (!(radius < childSoi))
                throw Refused(body, newMu,
                    $"vessel '{vessel.Name}' orbits '{child.Name}' out to {radius:R} m " +
                    (open
                        ? "(its current radius, the only bound an open orbit has)"
                        : "(its apoapsis, or its current radius in PHYSICS mode)") +
                    $", at or beyond '{child.Name}'s RECOMPUTED sphere of influence " +
                    $"({childSoi:R} m) — the cascade shrinks the sphere out from under it");
        }

        foreach ((Vessel vessel, double distance) in aroundParent)
        {
            // The other direction: a vessel orbiting the PARENT that the
            // grown sphere would swallow. UpdateSoiParent reparents on the
            // spot at the next Advance, so this is silent capture.
            if (!(distance >= newSoiRadius))
                throw Refused(body, newMu,
                    $"vessel '{vessel.Name}' orbits '{body.Parent!.Name}' only {distance:R} m " +
                    $"from '{body.Name}', inside its recomputed sphere of influence " +
                    $"({newSoiRadius:R} m) — the change would capture it");
        }

        RequireConstructorSemantics(body, newMu, body, resultNode is { Shape: not null } ? escapeSoiRadius : newSoiRadius, resultNode?.Shape);
        foreach ((CelestialBody child, _, double childSoiRadius, _) in children)
            RequireConstructorSemantics(body, newMu, child, childSoiRadius, staged?.Find(child)?.Shape);

        return new MassChangeCapture(
            body, newMu, newSoiRadius, escapeSoiRadius, children, railsAroundBody,
            physicsDisplayOrbit, landedDisplayOrbit, railsParticlesAroundBody, escapedParticles);
    }

    /// <summary>
    /// <see cref="SetMass"/>'s steps 3, 4, 4.5, 4.75 and 4.9 — the application
    /// of a capture that already passed every check. Every derivation is done and
    /// validated, every vessel is registered, and the mutators are dumb
    /// setters, so no guard below can fire; the caller owns the
    /// <see cref="Generation"/> bump and the re-prediction (once per
    /// single-mutation call, once per COMMIT for a transaction).
    /// </summary>
    private void ApplyMassChange(in MassChangeCapture capture)
    {
        CelestialBody body = capture.Body;
        double newMu = capture.NewMu;
        var children = capture.Children;
        // ---- step 3: apply.
        body.SetGravitationalParameterInternal(newMu);
        foreach ((CelestialBody child, OrbitalElements elements, double childSoiRadius, _) in children)
        {
            child.SetOrbitInternal(elements);
            child.SetSoiRadiusInternal(childSoiRadius);
        }
        // EscapeSoiRadius, not NewSoiRadius: identical on the single-mutation
        // path, and inside a commit it is the value the staged result already
        // decided this body ends up with — the same number the debris escape
        // rule below was evaluated against and the same number the field band
        // caps its widening at. See CaptureMassChange's own remark on the two.
        body.SetSoiRadiusInternal(capture.EscapeSoiRadius);
        // ---- step 4: rails vessels, and step 4.5's PHYSICS/LANDED display
        // orbit right below it, BOTH through the VESSEL chokepoint — this
        // class never touches Vessel's internals directly (Invariant 7);
        // every hop below goes through a SimulationModeController member
        // (SetRailsOrbit, then the RefreshDisplayOrbitInternal pass-through).
        foreach ((Vessel vessel, OrbitalElements elements) in capture.RailsAroundBody)
            _vessels.SetRailsOrbit(vessel, elements);
        // ---- step 4.5: PHYSICS/LANDED vessels' DISPLAY orbit only (B6,
        // addendum §3.4). Mode, physics state, and landed state are all
        // untouched — RefreshDisplayOrbitInternal writes ONLY Orbit — so
        // this stops carrying the OLD mu that only a save/load round trip
        // used to silently rewrite (the 13a-ledgered 9% Period jump:
        // OrbitDto.ToElements always applies the parent's CURRENT mu on
        // load, while the live Orbit kept whatever mu was frozen at mode
        // entry until now).
        foreach ((Vessel vessel, OrbitalElements elements) in capture.PhysicsDisplayOrbit)
            _vessels.RefreshDisplayOrbitInternal(vessel, elements);
        foreach ((Vessel vessel, OrbitalElements elements) in capture.LandedDisplayOrbit)
            _vessels.RefreshDisplayOrbitInternal(vessel, elements);
        // ---- step 4.75 (Phase 13b Task 4 fix round 1, task review finding
        // 1): debris particles' AUTHORITATIVE rails Orbit, re-derived under
        // mu' during capture above. Reuses DemoteToRailsInternal as a
        // same-mode dumb setter (mode was already Rails and stays Rails) —
        // see that method's own doc comment for why this reuse is the right
        // call, mirroring SimulationModeController.SetRailsOrbit's identical
        // reuse of Vessel.EnterRails for a vessel already in rails mode.
        // Routed through the FIELD (Task 9), not straight at the particle: an
        // orbit rewritten under mu' moves that particle's periapsis/apoapsis in
        // either direction, which invalidates BOTH the field's cached band and
        // its periapsis-sorted broadphase index. RewriteRailsOrbitInternal is
        // the same-mode wrapper that keeps all three in lockstep — see
        // DebrisField's remarks for the superset invariant this preserves.
        foreach ((DebrisField field, DebrisParticle particle, OrbitalElements elements)
                 in capture.RailsParticles)
            field.RewriteRailsOrbitInternal(particle, elements);
        ApplyDebrisSoiEscape(capture);
    }

    /// <summary>
    /// Step 4.9 — design record §9.6's SOI-escape rule for the RAILS debris
    /// particles a mass change stranded outside the recomputed sphere (13b
    /// whole-branch review, finding F). The set was decided during capture (see
    /// the escape test there); this is the structural half, which is
    /// <see cref="BodyStateController"/>'s by B7.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>REMOVE, not reparent — a deliberate, flagged choice for the review
    /// queue.</b> §9.6 reads "reparent if there is a valid new parent,
    /// otherwise remove", and the else-branch is what 13b's ruled structures
    /// actually permit. A reparent would have to MOVE the particle into a field
    /// parented to the new body, because a particle cannot outlive its field's
    /// frame: <see cref="DebrisField.Parent"/> is <c>{ get; }</c> (addendum
    /// §5.2's verbatim shape), <c>SaveGame</c> REFUSES any saved particle whose
    /// parent differs from its field's, and <see cref="DebrisParticle.Id"/> is
    /// unique only WITHIN a field, so moving one into an existing field on the
    /// grandparent collides with that field's own ids. The remaining option —
    /// synthesizing a NEW field around the new parent — is a debris SPAWN, and
    /// B8 rules that structural change exists only inside transactions, so
    /// <see cref="SetMass"/> may not do it; doing it only on the commit path
    /// would also mean inventing an unratified id/seed policy for a field
    /// nobody staged. Removal is the branch §9.6 itself sanctions, it is what
    /// cap culling already does to particles the engine cannot keep, and it
    /// leaves the band invariant trivially intact (removal can only shrink the
    /// true hull). If the architect wants genuine reparenting, it needs a ruled
    /// home for the arriving particles — that decision is not the contractor's
    /// to invent.
    /// </para>
    /// <para>
    /// PHYSICS-mode particles are out of scope here for the same reason they
    /// are out of scope for the re-derivation itself: their state vectors are
    /// authoritative and untouched by a parent μ change, and they only exist
    /// inside a vessel's collision bubble, which
    /// <see cref="SimulationModeController"/>'s per-substep pass owns.
    /// </para>
    /// <para>
    /// Order is the existing fixed one — <see cref="_debrisFields"/> in spawn
    /// (field-id) order, then each field's particles in ascending
    /// <see cref="DebrisParticle.Id"/> — because the capture loop that built
    /// the list walked exactly that (Invariant 6). Each removal cancels the
    /// particle's armed forced entry first, the same pairing
    /// <see cref="CullDebrisToCapInternal"/> uses and for the same reason (a
    /// scheduler entry closing over a particle nothing holds any more splits
    /// chunks at a tick with nothing to do). A field emptied by escape is
    /// dropped entirely, never left as a husk; that — and only that — changes
    /// the field SET the band warp rule reads through
    /// <see cref="SimulationModeController.AttachDebrisSource"/>'s closure, so
    /// the vessel band re-prediction runs exactly when it can matter. (A commit
    /// re-predicts unconditionally at the end anyway; that call is documented
    /// as a cheap idempotent no-op, so the overlap costs nothing.)
    /// </para>
    /// </remarks>
    private void ApplyDebrisSoiEscape(in MassChangeCapture capture)
    {
        if (capture.EscapedParticles.Count == 0) return;
        foreach ((DebrisField field, DebrisParticle particle) in capture.EscapedParticles)
        {
            _vessels.CancelDebrisEntryInternal(particle);
            field.RemoveParticleByIdInternal(particle.Id);
        }
        int fieldsBefore = _debrisFields.Count;
        _debrisFields.RemoveAll(field => field.Particles.Count == 0);
        if (_debrisFields.Count != fieldsBefore)
            _vessels.RepredictDebrisBands();
    }

    /// <summary>Elements from a captured state under the new μ, with any
    /// conversion failure (the unsupported parabolic band, a radial state)
    /// re-thrown as the refusal it is: it happens during capture, so nothing
    /// has mutated.</summary>
    private static OrbitalElements Rederive(
        in OrbitalState state, double newMu, double t, CelestialBody body, string what)
    {
        try
        {
            return OrbitalMechanics.FromStateVectors(state.Position, state.Velocity, newMu, t);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw Refused(body, newMu,
                $"the {what}'s state at t = {t:R} s has no conic the engine can represent " +
                $"under the new mu ({ex.Message})", ex);
        }
    }

    /// <summary>
    /// A PHYSICS or LANDED vessel's non-authoritative DISPLAY <see cref="Vessel.Orbit"/>
    /// under μ′ (B6, addendum §3.4) — osculating elements from
    /// <paramref name="state"/> when that state actually determines an
    /// orbital plane, falling back to patching just the stale μ on
    /// <paramref name="currentOrbit"/> when it does not.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="Rederive"/> (membership-critical: a failure there
    /// means SetMass cannot even DECIDE whether the mutation is legal, so it
    /// refuses the whole call), this is purely cosmetic — nothing here can
    /// change what the eight checks decide. A radial state (h = 0) is not a
    /// data error for a vessel: a LANDED vessel on a body with no authored
    /// <see cref="BodyRotation"/> (<see cref="Vessel.ParentRelativeState"/>'s
    /// zero-velocity branch, Vessel.cs:328-329) has this EVERY time by
    /// construction, and one sitting exactly on a rotating body's pole has
    /// it too (ω×r = 0 there) — refusing an unrelated μ change because some
    /// vessel's CURRENT position has no orbital plane would be a usability
    /// regression the addendum never asked for. The fallback is exactly the
    /// minimal fix the 9% <c>Period</c>-jump bug actually needed: that bug
    /// was always about the μ field going stale, never about the shape
    /// (A, e, i, Ω, ω, M₀) of a display value nothing has ever claimed was
    /// physically authoritative in PHYSICS or LANDED.
    /// </remarks>
    private static OrbitalElements RederiveDisplayOrbit(
        in OrbitalState state, double newMu, double t, in OrbitalElements currentOrbit)
    {
        try
        {
            return OrbitalMechanics.FromStateVectors(state.Position, state.Velocity, newMu, t);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return currentOrbit with { GravitationalParameter = newMu };
        }
    }

    /// <summary>
    /// The constructor's own semantic checks, re-run against the RECOMPUTED
    /// sphere (design record addendum §3.6 step 2): a body that could never
    /// have been built this way may not be mutated into that shape either.
    /// </summary>
    private static void RequireConstructorSemantics(
        CelestialBody body, double newMu, CelestialBody subject, double soiRadius, BodyShape? reshaped = null)
    {
        // The two atmosphere-shape checks (CelestialBody.cs:40 and :93),
        // re-run through the same shared helper SetAtmosphere uses. Provably
        // invariant under a mass change — none of terrain amplitude, sea
        // level, PhysicsAltitude or the atmosphere top reads mu, elements, or
        // SoiRadius — but re-running them costs nothing and makes "the
        // constructor's verdict still holds" a fact rather than an argument.
        subject.ValidateAtmosphereCandidateInternal(subject.Atmosphere);
        // The ctor's SOI clause (CelestialBody.cs:104-108) IS mu-sensitive: a
        // shrinking sphere can swallow the physics-exit radius, and then
        // nothing inside could ever return to rails — stuck at the physics
        // warp cap forever. Applied unconditionally, unlike the ctor's
        // explicit-physicsAltitude gate: a body does not remember whether its
        // PhysicsAltitude was authored or derived, and a derived one is just
        // as unreachable behind a collapsed sphere.
        double exit = reshaped is { } shape ? shape.Radius + shape.PhysicsAltitude * CelestialBody.PhysicsExitMargin : subject.PhysicsExitRadius;
        if (!(exit < soiRadius))
            throw Refused(body, newMu,
                $"'{subject.Name}' would keep vessels in physics out to " +
                $"{exit:R} m, at or beyond its recomputed sphere of " +
                $"influence ({soiRadius:R} m) — nothing could ever return to rails");
    }

    /// <summary>The one refusal shape: names the body, the μ that was asked
    /// for, the specific condition, and the atomicity guarantee.</summary>
    private static InvalidOperationException Refused(
        CelestialBody body, double newMu, string violation, Exception? inner = null) =>
        new($"SetMass('{body.Name}', mu = {newMu:R}) refused: {violation}. Nothing was " +
            "changed — no mu, elements, SOI radius, vessel orbit, debris particle orbit, or " +
            "Generation moved.", inner);

    // ---- debris: spawn + caps (Phase 13b Task 4, design record §9.2-§9.3/
    // §9.7, addendum §5.2/B12) ------------------------------------------

    /// <summary>
    /// Validates, then spawns one <see cref="DebrisField"/> from
    /// <paramref name="spec"/> — the seeded, deterministic draw pinned by
    /// design record addendum §5.2 and PRECISION §46
    /// (<c>tools/gen_debris_spawn_reference.py</c> is the third-party
    /// reference <see cref="DebrisSpawnTests"/> pins against). INTERNAL:
    /// public spawn arrives only via Task 6's
    /// <c>BodyTransaction.SpawnDebris</c> (design record B8) — this is the
    /// entry that transaction will call at Commit time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Draw order is normative</b> — six <see cref="SplitMix64"/> draws
    /// per particle, from ONE stream seeded by <paramref name="spec"/>'s
    /// <see cref="DebrisFieldSpec.Seed"/>, in this exact order: periapsis,
    /// apoapsis (swapped if periapsis drew larger than apoapsis — guarantees
    /// 0 ≤ e &lt; 1 since both draws land in the strictly-positive
    /// [MinPeriapsis, MaxApoapsis) band), then inclination, Ω, ω, M₀, each
    /// in [0, its own upper bound). <c>tools/gen_debris_spawn_reference.py</c>
    /// mirrors this loop operation-for-operation; every particle's six
    /// elements are asserted bit-exact against its captured output.
    /// </para>
    /// <para>
    /// <b>Caps (design record §9.7, addendum B12).</b> After this field's
    /// particles are drawn and it is appended to <see cref="DebrisFields"/>,
    /// if the SYSTEM-WIDE particle count exceeds <see cref="MaxDebrisParticles"/>,
    /// the lowest-mass particles are culled first across EVERY field this
    /// controller holds — not just the new one — ties broken by (the owning
    /// field's <see cref="DebrisField.Id"/>, then the particle's own
    /// field-scoped <see cref="DebrisParticle.Id"/>): a strict total order,
    /// since a field's Id is itself a system-wide monotonic counter never
    /// reused. <see cref="DebrisParticle.Id"/> alone cannot serve as the
    /// sole tie-break because it is unique only WITHIN a field (a
    /// field-scoped counter), so two particles in two different fields can
    /// legitimately carry the same Id. A field emptied down to zero
    /// particles by culling is removed from <see cref="DebrisFields"/>
    /// entirely.
    /// </para>
    /// <para>
    /// <b>Generation seam (RESOLVED, Task 6).</b> This method still bumps
    /// <see cref="Generation"/> itself — it is a single-mutation entry point
    /// like every other public mutator here, and its behavior is unchanged
    /// bit for bit. The draw/append/cull core was extracted into
    /// <see cref="SpawnFieldNoBumpInternal"/>, which is what
    /// <see cref="Commit"/> calls: a transaction bumps
    /// <see cref="Generation"/> exactly ONCE for the whole commit, spawns
    /// included, so nothing double-counts.
    /// </para>
    /// </remarks>
    /// <param name="spec">The spawn request. See the type's own parameter
    /// docs for every validated bound.</param>
    /// <returns>The newly spawned field, reflecting its FINAL population
    /// after cap culling (the same object <see cref="DebrisFields"/> now
    /// contains, unless culling emptied it entirely).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="spec"/>'s
    /// <see cref="DebrisFieldSpec.Parent"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="spec"/>'s Parent
    /// is not a member of this controller's <see cref="StarSystem"/>, or any
    /// other validated field is out of range — refused atomically: every
    /// check runs before any particle is drawn or any state mutated, so a
    /// throw leaves <see cref="DebrisFields"/> and <see cref="Generation"/>
    /// completely unchanged.</exception>
    internal DebrisField SpawnFieldInternal(in DebrisFieldSpec spec)
    {
        RequireMember(spec.Parent);
        ValidateDebrisSpec(spec, spec.Parent.SoiRadius, "sphere of influence");
        DebrisField field = SpawnFieldNoBumpInternal(spec);
        Generation++;
        // Debris band warp rule (13b Task 8, addendum §5.4/B16): a spawn
        // changes the field SET this controller exposes through
        // AttachDebrisSource's closure, which can newly put a
        // already-registered rails vessel's orbit inside a band (or arm a
        // future crossing for one flying toward it). BSC → SMC, the one
        // permitted direction — same position SetMass's own
        // RepredictForBodyChange call sits in.
        _vessels.RepredictDebrisBands();
        return field;
    }

    /// <summary>
    /// <see cref="SpawnFieldInternal"/>'s draw/append/cull core, WITHOUT
    /// validation and WITHOUT the <see cref="Generation"/> bump — the shared
    /// half, so a commit can spawn several fields and still bump the counter
    /// exactly once (§8.2 step 7). Validation is the caller's: the
    /// single-mutation path runs it immediately above, and
    /// <see cref="Commit"/> runs it during its validate phase, before any
    /// mutation at all.
    /// </summary>
    private DebrisField SpawnFieldNoBumpInternal(in DebrisFieldSpec spec)
    {
        // ONE clock read for the whole spawn (SetMass's same discipline):
        // every particle's epoch is this exact instant.
        double epoch = _clock.CurrentSeconds;
        double parentMu = spec.Parent.GravitationalParameter;
        double massPerParticle = spec.TotalMassKg / spec.ParticleCount;

        var rng = new SplitMix64(spec.Seed);
        var particles = new List<DebrisParticle>(spec.ParticleCount);
        for (int i = 0; i < spec.ParticleCount; i++)
        {
            double periapsis = rng.NextInRange(spec.MinPeriapsis, spec.MaxApoapsis);
            double apoapsis = rng.NextInRange(spec.MinPeriapsis, spec.MaxApoapsis);
            if (periapsis > apoapsis)
                (periapsis, apoapsis) = (apoapsis, periapsis);
            double semiMajorAxis = (periapsis + apoapsis) / 2.0;
            // apo + peri > 0 always: both draws land in the strictly
            // positive [MinPeriapsis, MaxApoapsis) band (MinPeriapsis > 0
            // is enforced by ValidateDebrisSpec), so this division never
            // sees a zero denominator (the brief's own guard note).
            double eccentricity = (apoapsis - periapsis) / (apoapsis + periapsis);
            double inclination = rng.NextInRange(0.0, spec.MaxInclination);
            double raan = rng.NextInRange(0.0, 2.0 * Math.PI);
            double argPe = rng.NextInRange(0.0, 2.0 * Math.PI);
            double meanAnomaly = rng.NextInRange(0.0, 2.0 * Math.PI);

            var elements = new OrbitalElements(
                semiMajorAxis, eccentricity, inclination, raan, argPe, meanAnomaly,
                epoch, parentMu);
            particles.Add(new DebrisParticle(
                i, spec.Parent, elements, massPerParticle, spec.MeanParticleRadius, spec.DragArea));
        }

        var field = new DebrisField(_nextDebrisFieldId, spec.Parent, spec.Seed, particles);
        _nextDebrisFieldId++;
        _debrisFields.Add(field);

        CullDebrisToCapInternal();
        // AFTER the cull, so a particle that never survived the spawn never
        // arms an event (Task 11; BSC → SMC, the one permitted direction).
        _vessels.ScheduleDebrisEntriesInternal(field);

        return field;
    }

    /// <summary>
    /// Spawns one <see cref="DebrisField"/> from a <see cref="DisruptionPlan"/>
    /// — the conservation-corrected path (spec pin (h), design record §10).
    /// The orbits and per-particle masses are the PLAN's, used verbatim:
    /// re-drawing them from <see cref="DebrisFieldSpec.Seed"/> would produce
    /// the uniform mass distribution the planner exists to correct away (see
    /// <see cref="DisruptionPlan"/>'s own coupling note). The seed is carried
    /// onto the field for provenance only. Same cap/cull machinery, same
    /// no-bump contract as <see cref="SpawnFieldNoBumpInternal"/>; validation
    /// (including the plan-epoch equality) belongs to <see cref="Commit"/>'s
    /// validate phase.
    /// </summary>
    private DebrisField SpawnFieldFromPlanNoBumpInternal(DisruptionPlan plan)
    {
        DebrisFieldSpec spec = plan.FieldSpec;
        var particles = new List<DebrisParticle>(plan.ParticleOrbits.Count);
        for (int i = 0; i < plan.ParticleOrbits.Count; i++)
            particles.Add(new DebrisParticle(
                i, spec.Parent, plan.ParticleOrbits[i], plan.ParticleMasses[i],
                spec.MeanParticleRadius, spec.DragArea));

        var field = new DebrisField(_nextDebrisFieldId, spec.Parent, spec.Seed, particles) { Scattered = spec.Scattered };
        _nextDebrisFieldId++;
        _debrisFields.Add(field);

        CullDebrisToCapInternal();
        _vessels.ScheduleDebrisEntriesInternal(field);   // see the sibling above

        return field;
    }

    /// <summary>Every check <see cref="SpawnFieldInternal"/> runs BEFORE
    /// drawing a single particle (atomic refusal). Membership
    /// (<paramref name="spec"/>'s Parent must belong to this controller's
    /// <see cref="StarSystem"/>) is <see cref="RequireMember"/>'s job, run
    /// by the caller first — not repeated here.</summary>
    /// <param name="spec">The spawn request.</param>
    /// <param name="parentSoiRadius">The sphere
    /// <see cref="DebrisFieldSpec.MaxApoapsis"/> must stay under. The CALLER
    /// owns which sphere that is: the parent's LIVE radius on the
    /// single-mutation path, and the RESULT hierarchy's on the transactional
    /// one (13b whole-branch review, finding E — reading
    /// <c>spec.Parent.SoiRadius</c> here made the transactional bound
    /// min(live, result) and refused a spawn the same transaction's mass
    /// change legitimately made room for, contradicting
    /// <see cref="ValidateStagedSpawn"/>'s own contract). Every other check
    /// below reads only the spec, so this parameter is the whole of the
    /// difference between the two callers — one predicate, one copy.</param>
    /// <param name="soiDescription">How <paramref name="parentSoiRadius"/> is
    /// named in the refusal, so the one message can still say WHICH sphere it
    /// measured against.</param>
    private static void ValidateDebrisSpec(
        in DebrisFieldSpec spec, double parentSoiRadius, string soiDescription)
    {
        if (spec.ParticleCount <= 0)
            throw new ArgumentException(
                $"ParticleCount must be > 0, was {spec.ParticleCount}.", nameof(spec));
        if (!double.IsFinite(spec.TotalMassKg) || spec.TotalMassKg <= 0.0)
            throw new ArgumentException(
                $"TotalMassKg must be finite and > 0, was {spec.TotalMassKg}.", nameof(spec));
        if (!double.IsFinite(spec.MinPeriapsis) || !double.IsFinite(spec.MaxApoapsis)
            || !(spec.MinPeriapsis > 0.0) || !(spec.MinPeriapsis < spec.MaxApoapsis))
            throw new ArgumentException(
                $"Need 0 < MinPeriapsis ({spec.MinPeriapsis}) < MaxApoapsis " +
                $"({spec.MaxApoapsis}), both finite.", nameof(spec));
        if (!(spec.MaxApoapsis < parentSoiRadius))
            throw new ArgumentException(
                $"MaxApoapsis {spec.MaxApoapsis:R} m must stay under '{spec.Parent.Name}'s " +
                $"{soiDescription} ({parentSoiRadius:R} m) — a field beyond the SOI " +
                "is authoring nonsense.", nameof(spec));
        if (!double.IsFinite(spec.MaxInclination) || spec.MaxInclination < 0.0
            || spec.MaxInclination > Math.PI)
            throw new ArgumentException(
                $"MaxInclination must be in [0, pi], was {spec.MaxInclination}.", nameof(spec));
        if (!double.IsFinite(spec.MeanParticleRadius) || spec.MeanParticleRadius <= 0.0)
            throw new ArgumentException(
                $"MeanParticleRadius must be finite and > 0, was {spec.MeanParticleRadius}.",
                nameof(spec));
        if (!double.IsFinite(spec.DragArea) || spec.DragArea < 0.0)
            throw new ArgumentException(
                $"DragArea must be finite and >= 0, was {spec.DragArea}.", nameof(spec));
    }

    /// <summary>
    /// Enforces <see cref="MaxDebrisParticles"/> system-wide (design record
    /// §9.7, addendum B12). While the total exceeds the cap, removes the
    /// single lowest-mass particle across every field this controller
    /// holds, one at a time, in the strict total order documented on
    /// <see cref="SpawnFieldInternal"/> (mass, then owning field's Id, then
    /// the particle's own Id) — never by iterating a hash container (this
    /// method's only enumerable inputs are <see cref="_debrisFields"/>,
    /// this controller's own append-only <see cref="List{T}"/>, and each
    /// field's own <see cref="DebrisField.Particles"/>, itself list-backed
    /// in spawn order). Fields emptied by culling are removed entirely.
    /// </summary>
    private void CullDebrisToCapInternal()
    {
        int totalCount = 0;
        foreach (DebrisField field in _debrisFields) totalCount += field.Particles.Count;
        int excess = totalCount - MaxDebrisParticles;
        if (excess <= 0) return;

        var candidates = new List<(DebrisField Field, DebrisParticle Particle)>(totalCount);
        foreach (DebrisField field in _debrisFields)
            foreach (DebrisParticle particle in field.Particles)
                candidates.Add((field, particle));

        // A strict total order over DISTINCT (field, particle) pairs: two
        // different candidates can never compare equal, because the last
        // two keys alone (field Id, then the particle's field-scoped Id)
        // already uniquely identify one particle. List<T>.Sort is not
        // guaranteed stable, but stability is irrelevant when no two
        // elements ever tie.
        candidates.Sort((a, b) =>
        {
            int byMass = a.Particle.MassKg.CompareTo(b.Particle.MassKg);
            if (byMass != 0) return byMass;
            int byFieldId = a.Field.Id.CompareTo(b.Field.Id);
            return byFieldId != 0 ? byFieldId : a.Particle.Id.CompareTo(b.Particle.Id);
        });

        for (int i = 0; i < excess; i++)
        {
            // A culled particle takes its armed forced-entry event with it
            // (Task 11) — the same "Remove() cancels crossing events"
            // discipline Task 8 pinned for a vessel's band crossing. Without
            // this, the scheduler would keep a handle to a particle nothing
            // holds any more, splitting a chunk at a tick with nothing to do
            // and leaking one entry per culled particle for the session.
            _vessels.CancelDebrisEntryInternal(candidates[i].Particle);
            candidates[i].Field.RemoveParticleByIdInternal(candidates[i].Particle.Id);
        }

        _debrisFields.RemoveAll(field => field.Particles.Count == 0);
    }

    /// <summary>Restores <see cref="Generation"/> to a saved value (Save
    /// v7, Task 8): the counter is persisted, not recomputed, since it
    /// exists precisely so derived caches can detect "did anything change"
    /// across a load. Internal — the only legitimate caller is the
    /// save/load path, reached from within this assembly (no
    /// InternalsVisibleTo; house style).</summary>
    internal void RestoreGenerationInternal(long generation) => Generation = generation;

    /// <summary>The next id <see cref="SpawnFieldInternal"/> (and the plan
    /// spawn path) will assign — read by <see cref="SaveGame.Save"/> (Save
    /// v8, Task 12 carry 1) so the counter can be persisted EXPLICITLY
    /// rather than derived at load time from the saved fields' own ids. See
    /// <see cref="RestoreDebrisInternal"/> for why that derivation would be
    /// unsound. Internal — no InternalsVisibleTo (house style); the only
    /// legitimate reader is <see cref="SaveGame"/>.</summary>
    internal int NextDebrisFieldIdInternal => _nextDebrisFieldId;

    /// <summary>
    /// Restores this controller's entire debris registry from a save (v8,
    /// Task 12): the field list, in SAVED order, and the next-field-id
    /// counter — the debris analogue of <see cref="RestoreGenerationInternal"/>.
    /// Internal — the only legitimate caller is <see cref="SaveGame.Load"/>,
    /// reached from within this assembly (no InternalsVisibleTo; house
    /// style). <paramref name="fields"/> must already be fully built (through
    /// <see cref="DebrisField"/>'s and <see cref="DebrisParticle"/>'s own
    /// restore-only constructors) — this method is dumb registry surgery
    /// only, mirroring every other internal mutator on this class.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why <paramref name="nextFieldId"/> is a saved counter, not
    /// <c>max(fields[i].Id) + 1</c>.</b> A field that was spawned, then
    /// fully culled to zero particles and removed from
    /// <see cref="DebrisFields"/> BEFORE the save ran, leaves no trace in
    /// <paramref name="fields"/> at all — yet its id was still, genuinely,
    /// assigned and used. <see cref="DebrisField.Id"/>'s own doc comment
    /// promises ids are "never reused, even once the field it named is
    /// fully culled and removed"; deriving the restored counter from the
    /// SURVIVING population's maximum id would hand out that retired id
    /// again the moment a lower-numbered field outlives a higher-numbered
    /// one that was later emptied — a real ordering, since cap culling
    /// removes the lowest-MASS particles first, which has nothing to do
    /// with field id order. An explicit saved counter (the same choice
    /// <see cref="RestoreGenerationInternal"/> already made for
    /// <see cref="Generation"/>, for the identical reason) sidesteps the
    /// question entirely: it is simply the live value, restored.
    /// </para>
    /// <para>
    /// <b>Ordering (caller's convention, not this method's only guarantee).</b>
    /// <see cref="SaveGame.Load"/> calls this BEFORE any vessel in the same
    /// load is registered: <see cref="SimulationModeController.Register"/>'s
    /// own <c>RescheduleTransition</c> reads the CURRENT field set through the
    /// <see cref="AttachDebrisSource"/> closure at registration time (design
    /// record §9.3/B16, "the existing hook points"), so a vessel registered
    /// against an empty registry would never see fields that are wired in a
    /// moment later. Re-arms every restored RAILS particle's forced-entry
    /// event before returning (Task 12 carry 3, Invariant 6) — a pure
    /// function of each particle's elements and its parent, so nothing else
    /// needs to exist yet for that half to be correct.
    /// </para>
    /// <para>
    /// <b>The vessel-side half is ALSO made ordering-independent</b> (review
    /// fix round 1, finding 2): a rails vessel's own debris-band-crossing
    /// prediction (<see cref="SimulationModeController.RepredictDebrisBands"/>)
    /// is called here too, not left to depend solely on
    /// <see cref="SaveGame.Load"/> registering vessels in the right order
    /// relative to this call. That call's own doc comment already frames a
    /// redundant invocation as a harmless, cheap no-op — every vessel simply
    /// recomputes the identical prediction from identical inputs — so calling
    /// it unconditionally here costs nothing when the caller's ordering is
    /// already correct (today's <see cref="SaveGame.Load"/>) and repairs the
    /// exact same class of defect finding 1's own remark warns about
    /// (§9.6's "the dangerous half is a particle that had NO event and now
    /// needs one") if a future refactor ever reorders the two calls.
    /// </para>
    /// </remarks>
    internal void RestoreDebrisInternal(List<DebrisField> fields, int nextFieldId)
    {
        _debrisFields.Clear();
        _debrisFields.AddRange(fields);
        _nextDebrisFieldId = nextFieldId;
        _vessels.RepredictDebrisEntries();
        _vessels.RepredictDebrisBands();
    }

    /// <summary>Whether <paramref name="system"/> IS (by reference) the
    /// exact <see cref="StarSystem"/> this controller was built over — the
    /// same identity check <see cref="RequireMember"/> applies to a body,
    /// surfaced so <see cref="SaveGame.Save"/> can refuse a
    /// controller/system mismatch BEFORE serializing a body tree this
    /// controller was never given authority over (13b hygiene, addendum
    /// B6). Internal — no InternalsVisibleTo (house style); the only
    /// legitimate caller is <see cref="SaveGame"/>, reached from within this
    /// assembly.</summary>
    internal bool Owns(StarSystem system) => ReferenceEquals(_system, system);

    /// <summary>Refuses a null body, or one that is not a member of the
    /// <see cref="StarSystem"/> this controller was built over — the
    /// "foreign body" guard every mutator runs first, so a caller can never
    /// mutate a body belonging to a different loaded system through this
    /// instance. Internal rather than private since Phase 13b Task 6:
    /// <see cref="BodyTransaction"/>'s staging methods run the identical
    /// guard EAGERLY, so a foreign body is refused when it is staged rather
    /// than at commit time.</summary>
    internal void RequireMember(CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!_system.Bodies.Contains(body))
            throw new ArgumentException(
                $"'{body.Name}' does not belong to the StarSystem this controller was built over.",
                nameof(body));
    }

    /// <summary>Whether a body of this name is already registered — the
    /// duplicate-name guard <see cref="BodyTransaction.AddBody"/> runs
    /// eagerly, phrased as a question so the transaction never touches the
    /// registry itself.</summary>
    internal bool HasBodyNamed(string name)
    {
        foreach (CelestialBody body in _system.Bodies)
            if (string.Equals(body.Name, name, StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>The LIVE hierarchy serialized in the system-definition
    /// schema — the same builder <see cref="Commit"/> runs
    /// <see cref="StarSystem.Validate"/> over on its STAGED result, exposed
    /// so the acceptance tests can assert "the committed hierarchy is
    /// validator-clean" directly instead of inferring it from the commit not
    /// having thrown. Internal; no game-side caller exists.</summary>
    internal string HierarchyJsonInternal() => StagedHierarchy.LiveSystemJson(_system.Root);

    // ---- transactions (Phase 13b Task 6, design record §8, addendum
    // §5.1/B8/B9) ---------------------------------------------------------

    /// <summary>
    /// Raised once per body a commit removes, after everything is applied, in
    /// PRE-ORDER of the pre-transaction hierarchy (design record §8.2 step 9).
    /// </summary>
    public event Action<BodyDestroyedEventArgs>? BodyDestroyed;

    /// <summary>
    /// Raised once per body a commit adds, after every
    /// <see cref="BodyDestroyed"/>, in PRE-ORDER of the resulting hierarchy
    /// (design record §8.2 step 9).
    /// </summary>
    public event Action<BodyCreatedEventArgs>? BodyCreated;

    /// <summary>
    /// Opens a new, empty transaction over this controller's system (design
    /// record §8.1). Nothing is reserved or locked: several open transactions
    /// may exist at once, and the first one committed simply wins — a later
    /// one whose assumptions no longer hold is refused by the same validation
    /// every commit runs, atomically.
    /// </summary>
    public BodyTransaction BeginTransaction() => new(this);

    /// <summary>
    /// Applies a transaction, or refuses it with nothing changed — spec
    /// §8.2's nine steps, in normative order (design record §8, addendum
    /// B8/B9).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Validate-then-apply, never apply-then-roll-back.</b> Steps 1–6 are
    /// computed against a STAGED description of the result
    /// (<see cref="StagedHierarchy"/>) — parent-relative states captured at
    /// the single commit tick, mass changes run through
    /// <see cref="SetMass"/>'s own eight-check predicate, removals and
    /// additions applied to the staged tree, spheres recomputed, elements
    /// re-derived, §8.3's SOI-membership reparenting resolved (a cycle is the
    /// spec's <c>nbody-hierarchy-cycle</c> refusal), the crater/atmosphere/
    /// debris-spec predicates re-run, the plan-epoch equality checked, and
    /// finally the whole staged hierarchy serialized and handed to the Phase
    /// 11 validator. ONLY then does the first internal mutator run. That is
    /// what makes acceptance (g) true by construction rather than by careful
    /// undo code.
    /// </para>
    /// <para>
    /// <b>Order of the apply.</b> Mass cascades, craters (each followed by the
    /// same landed re-seat <see cref="AddCrater"/> performs), atmospheres,
    /// removals (deepest first, via
    /// <see cref="CelestialBody.DetachChildInternal"/> — NEVER
    /// <c>SetParentInternal(null)</c>, because an orphaned vessel composes
    /// its absolute state through the removed body's own surviving
    /// <see cref="CelestialBody.Parent"/> pointer, spec pin (k)), additions,
    /// the surviving tree's reparent/element/sphere writes, debris spawns,
    /// then vessel orphaning (§8.2 step 6). Afterwards
    /// <see cref="Generation"/> is bumped ONCE (step 7),
    /// <see cref="SimulationModeController.RepredictForBodyChange"/> runs once
    /// for the affected-body set (step 8), and the events fire in the pinned order
    /// (step 9): removals, additions, orphanings.
    /// </para>
    /// <para>
    /// <b>Two membership predicates, layered (Invariant 10 — auditable).</b>
    /// A staged mass change's eight checks run per capture, over the STAGED
    /// RESULT's membership but with PRE-transaction numbers (finding D; see
    /// <see cref="CaptureMassChange"/>'s own remarks for that split): for a
    /// single mass change they refuse earliest and name the exact cascade
    /// relationship. They are NOT
    /// sufficient on their own, and the earlier claim that "conservative in
    /// the safe direction" covered the gap was WRONG in the unsafe direction
    /// (fix round 1, review finding 1): they never fire for a staged
    /// <see cref="BodyTransaction.SetState"/>, which moves a sphere just as
    /// surely, and two staged mass changes on a parent/child pair each
    /// capture against the other's LIVE μ and so both overestimate the
    /// resulting sphere. The Phase 11 validator cannot backstop either —
    /// it has zero vessel rules. So
    /// <see cref="ValidateVesselMembershipAgainstResult"/> runs ONCE against
    /// the finished result tree and refuses any vessel whose membership
    /// would CHANGE. What is still deliberately NOT refused: a body-level
    /// arrangement the result validator accepts, and a membership change
    /// that was already true before the commit (that handoff was coming
    /// anyway — ordinary sphere-crossing drift stays
    /// <see cref="SimulationModeController.UpdateSoiParent"/>'s job at the
    /// next tick, exactly as today).
    /// </para>
    /// <para>
    /// <b>Vessel handling in step 6</b> is scoped to what a transaction
    /// UNIQUELY causes: a vessel whose parent LEAVES THE SYSTEM is orphaned
    /// here, because nothing else could ever repair it; a vessel whose parent
    /// merely moved keeps its parent-relative state and needs nothing
    /// (Invariant 3). The orphan's new parent is resolved with
    /// <see cref="StagedHierarchy.ResolveSoiParent"/> — §12's "find the new SOI
    /// parent", the same predicate §8.3 applies to bodies and
    /// <see cref="SimulationModeController.UpdateSoiParent"/> to vessels,
    /// against the RESULT hierarchy. It used to be a bare surviving-ANCESTOR
    /// walk, which handed a vessel sitting inside a surviving SIBLING's sphere
    /// to the grandparent instead (13b whole-branch review, finding G).
    /// </para>
    /// <para>
    /// <b>The residual throws past the first mutation</b> (the same honesty
    /// <see cref="AddCrater"/> and <see cref="SetMass"/> owe): every mutator
    /// the apply calls is a dumb setter or a list operation whose guard was
    /// already proven satisfied — <see cref="StarSystem.RemoveBodyInternal"/>
    /// only throws with children still attached (removals run deepest first),
    /// <see cref="StarSystem.AddBodyInternal"/> only on a duplicate name
    /// (refused eagerly at <see cref="BodyTransaction.AddBody"/> and again by
    /// the validator's <c>name-duplicate</c> rule),
    /// <see cref="DebrisParticle"/>'s constructor only on a μ mismatch
    /// (checked against the RESULT μ). What remains is theoretical:
    /// <c>KeplerSolver</c> throws on non-convergence, and the re-prediction
    /// pass walks every registered vessel. And the step-9 event handlers are
    /// GAME code — a handler that throws propagates out of a commit that has
    /// already fully applied, the same contract every other event on this
    /// class and on <see cref="SimulationModeController"/> has.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/>
    /// is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="transaction"/> came
    /// from a different controller.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/>
    /// has already been committed or refused; is empty; or any refusal above
    /// fires. Nothing is applied and <see cref="Generation"/> does not
    /// move.</exception>
    public void Commit(BodyTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        // Deliberately BEFORE the one-shot consumption below: a transaction
        // handed to the wrong controller is a caller mistake, not a decision
        // about the transaction, and it must stay committable through the
        // controller that actually opened it.
        if (!transaction.IsOwnedBy(this))
            throw new ArgumentException(
                "This BodyTransaction was opened by a different BodyStateController; commit it " +
                "through the controller that began it.", nameof(transaction));
        if (transaction.IsConsumed)
            throw new InvalidOperationException(
                "This BodyTransaction has already been committed or refused; a transaction is " +
                "one-shot. Call BeginTransaction() for a new one.");
        // Consumed by the ATTEMPT, so a refused transaction cannot be
        // amended and retried (see BodyTransaction's own remarks).
        transaction.MarkConsumedInternal();
        RefusePairs();
        RefuseMassOrStructureDuringWindow();
        if (transaction.IsEmpty)
            throw BodyTransaction.Refused(
                "the transaction is empty — stage at least one operation before committing " +
                "(an empty commit would still have to decide what Generation and the events " +
                "mean, so it is refused rather than quietly defined as a no-op)");

        // ONE clock read for the whole commit (§8.2 step 1).
        double t = _clock.CurrentSeconds;

        // ================= VALIDATE (nothing mutates below this line) ======

        // Steps 2–5: the staged result hierarchy (removals, additions,
        // spheres, elements, §8.3 reparenting and its tree constraint).
        // FIRST, because the mass captures below are evaluated against its
        // membership (13b whole-branch review, finding D) — nothing here
        // mutates, so this is a reordering of two pure computations only.
        StagedHierarchy staged = StagedHierarchy.Build(_system, transaction, t);

        // Step 2's mass half, through SetMass's own capture + eight checks,
        // with the STAGED RESULT as the membership view (see
        // CaptureMassChange's remarks for exactly what that does and does not
        // take from it).
        var massCaptures = new List<MassChangeCapture>(transaction.Masses.Count);
        foreach ((CelestialBody body, double mu) in transaction.Masses)
        {
            try
            {
                RequireValidMu(body, mu);
                massCaptures.Add(CaptureMassChange(body, mu, t, staged));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                throw BodyTransaction.Refused(
                    $"the staged mass change on '{body.Name}' was refused ({ex.Message})", ex);
            }
        }

        // The vessel-membership predicate, run ONCE against the RESULT tree
        // (fix round 1, review finding 1). See the method's own docs for why
        // the per-capture eight checks cannot cover this.
        List<SimulationModeController.WindowHandoff>? windowHandoffs = null;
        if (_resolvingWindow is null) ValidateVesselMembershipAgainstResult(staged, t);
        else windowHandoffs = PlanResolutionHandoffs(staged, t);

        // Crater bounds — the SHARED predicate (addendum B4/B6), so a
        // transaction can never accept a crater AddCrater would refuse.
        foreach ((CelestialBody body, Crater crater) in transaction.Craters)
        {
            BodyShape ground = staged.Find(body)?.Shape ?? body.Shape;
            string? violation = CraterValidation.FirstViolation(
                crater, ground.Radius, ground.PhysicsAltitude, ground.Terrain?.AmplitudeMeters ?? 0.0);
            if (violation is not null)
                throw BodyTransaction.Refused($"crater on '{body.Name}': {violation}");
        }

        // Atmospheres — SetAtmosphere's own two passes, verbatim.
        foreach ((CelestialBody body, AtmosphereModel? atmosphere) in transaction.Atmospheres)
        {
            try
            {
                atmosphere?.Validate();
                body.ValidateAtmosphereCandidateInternal(atmosphere);
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
            {
                throw BodyTransaction.Refused(
                    $"the staged atmosphere for '{body.Name}' was refused ({ex.Message})", ex);
            }
        }

        foreach (DebrisField field in transaction.FieldRemovals)
            if (!_debrisFields.Contains(field))
                throw BodyTransaction.Refused($"debris field {field.Id} is no longer owned by this controller");
        foreach (BodyTransaction.StagedSpawn spawn in transaction.Spawns)
            ValidateStagedSpawn(spawn, staged, t);

        // An existing field whose parent leaves the system would be stranded
        // around a body that no longer exists.
        foreach (DebrisField field in _debrisFields)
            if (staged.IsRemoved(field.Parent) && !transaction.FieldRemovals.Contains(field))
                throw BodyTransaction.Refused(
                    $"debris field {field.Id} orbits '{field.Parent.Name}', which this " +
                    "transaction removes — a field cannot outlive its parent body");

        // Step 7 of the brief's ordering: the Phase 11 validator on the
        // RESULT hierarchy. Warnings never block (they never have);
        // any Error refuses.
        string resultJson;
        try
        {
            resultJson = staged.ToSystemJson();
        }
        catch (Exception ex) when (
            ex is System.Text.Json.JsonException or ArgumentException or NotSupportedException)
        {
            throw BodyTransaction.Refused(
                $"the resulting hierarchy could not even be serialized for validation " +
                $"({ex.Message})", ex);
        }
        SystemValidationReport report = StarSystem.Validate(resultJson);
        if (report.Errors.Any(e => !transaction.Excuses(e)))
            throw BodyTransaction.Refused(
                "the resulting hierarchy fails the system validator:\n" +
                string.Join("\n", report.Errors.Where(e => !transaction.Excuses(e)).Select(SystemValidationReport.Format)));

        // Step 6, decided (not yet applied): which vessels are orphaned. A
        // vessel whose parent SURVIVES but was reparented needs nothing —
        // parent-relative storage means it moves with its parent for free
        // (Invariant 3), and its elements carry its parent's own μ, which a
        // reparent does not change.
        var orphans = new List<(Vessel Vessel, CelestialBody NewParent, string FormerParentName,
                                string Cause)>();
        Dictionary<Vessel, (OrbitalState Root, OrbitalState Parent)>? windowOrphans =
            _resolvingWindow is null ? null : new();
        foreach (Vessel vessel in _vessels.Vessels)
        {
            CelestialBody formerParent = vessel.Parent;
            if (!staged.IsRemoved(formerParent)) continue;
            // §12 step 2 is "find the new SOI PARENT", not "find the nearest
            // surviving ancestor" (13b whole-branch review, finding G). The
            // walk needs the vessel's absolute position in the staged frame:
            // its own parent-relative position, plus every REMOVED ancestor's
            // parent-relative position — unchanged by this commit, since
            // StagedHierarchy.CheckOperationConflicts refuses staging a state
            // change on a body the same transaction removes — composed onto the
            // first surviving ancestor's STAGED absolute position, which is
            // where the result tree's own numbers take over.
            Vec3d absolutePosition = vessel.ParentRelativeState(t).Position;
            CelestialBody? survivor = formerParent;
            while (survivor is not null && staged.IsRemoved(survivor))
            {
                absolutePosition += survivor.ParentRelativeState(t).Position;
                survivor = survivor.Parent;
            }
            if (survivor is null)
                throw BodyTransaction.Refused(
                    $"vessel '{vessel.Name}' orbits '{formerParent.Name}', which this " +
                    "transaction removes, and no surviving ancestor is left to hand it to");
            StagedHierarchy.Node survivorNode = staged.Find(survivor)
                ?? throw BodyTransaction.Refused(
                    $"vessel '{vessel.Name}' orbits '{formerParent.Name}', which this " +
                    $"transaction removes, and its nearest surviving ancestor '{survivor.Name}' " +
                    "is not part of the resulting hierarchy");
            absolutePosition += survivorNode.AbsolutePosition;
            // Window resolution preserves pre-transaction root state even
            // when the authored outcome translates a surviving ancestor.
            // The ordinary rails transaction keeps its existing semantics.
            OrbitalState orphanRoot = default;
            if (windowOrphans is not null)
            {
                OrbitalState parentRoot = formerParent.AbsoluteState(t);
                OrbitalState relative = vessel.ParentRelativeState(t);
                orphanRoot = new OrbitalState(parentRoot.Position + relative.Position,
                    parentRoot.Velocity + relative.Velocity);
                absolutePosition = orphanRoot.Position;
            }
            // From there, the SAME predicate §8.3 applies to bodies and
            // UpdateSoiParent applies to vessels — so a vessel sitting inside a
            // surviving SIBLING's sphere is handed to that sibling instead of
            // being pushed up to the grandparent, given state relative to the
            // wrong SOI owner in VesselOrphaned, and left integrating under the
            // wrong mu until the end-of-chunk safety net notices. `exclude` is
            // null: a vessel owns no subtree that could swallow it.
            CelestialBody newParent =
                (staged.ResolveSoiParent(survivorNode, absolutePosition, exclude: null)
                 ?? throw BodyTransaction.Refused(
                     $"the sphere-of-influence walk for vessel '{vessel.Name}' did not settle — " +
                     "the resulting hierarchy's spheres are suspect")).Body;
            orphans.Add((vessel, newParent, formerParent.Name,
                $"body '{formerParent.Name}' was removed by a transaction commit"));
            if (windowOrphans is not null)
            {
                var parentNode = staged.Find(newParent)!;
                windowOrphans.Add(vessel, (orphanRoot, new OrbitalState(parentNode.AbsolutePosition, parentNode.AbsoluteVelocity)));
            }
        }

        // ================= APPLY ===========================================

        foreach (MassChangeCapture capture in massCaptures)
            ApplyMassChange(capture);

        foreach ((CelestialBody body, BodyShape shape) in transaction.Shapes)
            body.ReshapeInternal(shape);

        foreach ((CelestialBody body, Crater crater) in transaction.Craters)
            body.AddCraterInternal(crater);
        // The same re-seat AddCrater performs, once per body that got at
        // least one crater, in staging order (BSC → SMC, the one permitted
        // direction): a crater rewrites THE surface, and a vessel already
        // standing there would otherwise hover at the pre-crater radius.
        var reseated = new HashSet<CelestialBody>();
        foreach ((CelestialBody body, Crater _) in transaction.Craters)
            if (reseated.Add(body))
                _vessels.ReseatLandedVessels(body);
        foreach ((CelestialBody body, BodyShape _) in transaction.Shapes)
            if (reseated.Add(body))
                _vessels.ReseatLandedVessels(body);

        foreach ((CelestialBody body, AtmosphereModel? atmosphere) in transaction.Atmospheres)
            body.SetAtmosphereInternal(atmosphere);

        // Removals, DEEPEST FIRST (the pre-order list walked backward), so a
        // body's children are already detached when it is unregistered —
        // StarSystem.RemoveBodyInternal's backstop then never fires.
        foreach (BodyTransaction.Adoption adoption in transaction.Adoptions)
            adoption.Body.SetParentInternal(staged.Find(adoption.Body)!.Parent!.Body);
        for (int i = staged.Removed.Count - 1; i >= 0; i--)
        {
            CelestialBody body = staged.Removed[i].Body;
            body.Parent!.DetachChildInternal(body);
            _system.RemoveBodyInternal(body);
        }

        // Additions: parent first, then orbit, then sphere, then the
        // registry. Nothing runs between these four calls, so the transient
        // "parented but orbit-less" instant is unobservable.
        foreach (StagedHierarchy.Node node in staged.Added)
        {
            node.Body.SetParentInternal(node.Parent!.Body);
            node.Body.SetOrbitInternal(node.Orbit!.Value);
            node.Body.SetSoiRadiusInternal(node.SoiRadius);
            _system.AddBodyInternal(node.Body);
        }

        // The surviving tree's structural result: §8.3 reparenting, then the
        // elements and spheres the staged pass derived. Bodies nothing
        // touched get their OWN values written back, bit for bit. This pass
        // is the FINAL authority on every body's parent, elements and sphere:
        // a mass cascade above may have written intermediate values for a
        // child that this transaction also changes (two staged mass changes
        // on a parent and its child, say, each captured against the
        // pre-transaction μ of the other), and the staged values — derived
        // from the staged μ of the staged parent — are the coherent ones.
        foreach (StagedHierarchy.Node node in staged.PreOrder)
        {
            if (node.IsNew || node.Parent is null) continue;
            if (node.ParentChanged)
                node.Body.SetParentInternal(node.Parent.Body);
            node.Body.SetOrbitInternal(node.Orbit!.Value);
            node.Body.SetSoiRadiusInternal(node.SoiRadius);
        }

        foreach (DebrisField field in transaction.FieldRemovals)
        {
            foreach (DebrisParticle particle in field.Particles) _vessels.CancelDebrisEntryInternal(particle);
            _debrisFields.Remove(field);
        }

        foreach (BodyTransaction.StagedSpawn spawn in transaction.Spawns)
        {
            if (spawn.Plan is { } plan) SpawnFieldFromPlanNoBumpInternal(plan);
            else SpawnFieldNoBumpInternal(spawn.Spec);
        }

        // §8.2 step 6, applied: vessel orphaning, in registration order.
        foreach ((Vessel vessel, CelestialBody newParent, string _, string cause) in orphans)
        {
            if (windowOrphans is not null)
            {
                var captured = windowOrphans[vessel];
                _vessels.OrphanVesselWithCapturedFrames(vessel, newParent, cause, captured.Root, captured.Parent);
            }
            else _vessels.OrphanVessel(vessel, newParent, cause);
        }

        if (_resolvingWindow is { } resolving)
        {
            resolving.MarkResolved();
            _nBodyWindows.Clear();
            _vessels.LeaveWindowDebris();
            foreach (SimulationModeController.WindowHandoff handoff in windowHandoffs!)
                _vessels.ApplyWindowHandoff(handoff);
            _resolvingWindow = null; // Ordinary semantics for any reentrant post-commit callbacks.
        }

        // §8.2 step 7: ONE bump for the whole transaction.
        Generation++;

        // §8.2 step 8: cancel and re-predict. RepredictForBodyChange
        // re-predicts the deterministic SUPERSET (every registered vessel),
        // so one call covers ALL affected bodies after the whole tree has
        // settled. The argument is a reason, not a filter. Repeating this
        // per body only cancels and rebuilds the identical global predictions.
        var affected = AffectedBodies(transaction, staged);
        if (affected.Count > 0)
            _vessels.RepredictForBodyChange(affected[0]);
        // Debris band warp rule (13b Task 8, addendum §5.4/B16): a commit
        // that spawned any field changed the set AttachDebrisSource's
        // closure exposes, exactly like SpawnFieldInternal's single-
        // mutation call above — but a commit bumps Generation and
        // re-predicts ONCE for the whole transaction (step 7/8's own
        // discipline), so this runs unconditionally here rather than once
        // per staged spawn. A commit with no spawns pays a harmless,
        // cheap no-op (every vessel recomputes the identical prediction).
        _vessels.RepredictDebrisBands();
        // And the per-particle forced entries (13b Task 11 review fix round 1,
        // finding 1). A commit can apply a mass change — ApplyMassChange
        // re-derives every rails particle's Orbit under mu' — and can replace
        // an atmosphere or add a crater, all three of which move a particle's
        // armed tick or its need for one. Unconditional and once, exactly like
        // the band re-prediction above: a commit that touched none of them pays
        // one comparison per particle.
        _vessels.RepredictDebrisEntries();

        // §8.2 step 9: events, in the pinned deterministic order.
        foreach ((CelestialBody body, Crater crater) in transaction.Craters)
            PublishCrater(body, crater);
        foreach (StagedHierarchy.RemovedBody removed in staged.Removed)
            PublishBodyNotification(() => BodyDestroyed?.Invoke(new BodyDestroyedEventArgs(
                removed.Body, removed.FormerParentName, removed.FinalParentRelativeState)));
        foreach (StagedHierarchy.Node node in staged.Added)
            PublishBodyNotification(() => BodyCreated?.Invoke(new BodyCreatedEventArgs(
                node.Body, node.Parent!.Body.Name, node.Orbit!.Value)));
        foreach ((Vessel vessel, CelestialBody _, string formerParentName, string cause) in orphans)
            RaiseVesselOrphanedInternal(new VesselOrphanedEventArgs(
                vessel, formerParentName, cause, vessel.ParentRelativeState(t)));
    }

    /// <summary>
    /// The vessel half of §8.2's membership protection, evaluated ONCE
    /// against the RESULT hierarchy — every registered vessel, every staged
    /// change, one predicate (Task 6 fix round 1, review finding 1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this exists, stated precisely.</b> The eight checks
    /// <see cref="CaptureMassChange"/> runs fire ONLY for a staged mass
    /// change, and each capture's NUMBERS are taken against the
    /// PRE-transaction hierarchy (its membership is the staged result's —
    /// finding D — but its spheres and μ are still the live ones).
    /// Two demonstrated holes followed, and the Phase 11 validator
    /// cannot backstop either of them because it has no vessel rules at all:
    /// (a) a staged <see cref="BodyTransaction.SetState"/> moves a body's
    /// semi-major axis and therefore its Laplace sphere with NO membership
    /// predicate running anywhere, so a rails vessel could be left outside a
    /// sphere that shrank under it and get silently handed off at the next
    /// <see cref="SimulationModeController.UpdateSoiParent"/>; (b) two staged
    /// mass changes on a parent and its child each capture against the
    /// other's LIVE μ, so both OVERESTIMATE the child's resulting sphere and
    /// a vessel between the two estimates and the true result passes both
    /// checks. This pass closes both by asking the only question that
    /// actually matters — "does this vessel's SOI membership CHANGE because
    /// of the transaction?" — of the finished result tree.
    /// </para>
    /// <para>
    /// <b>Layering (both kept, deliberately).</b> The per-capture eight
    /// checks stay: for a single mass change they refuse EARLIER and with a
    /// message that names the specific cascade relationship (child body,
    /// grandchild, vessel around a child, capture by a grown sphere). This
    /// pass is the catch-all for everything the per-capture view cannot see —
    /// cross-effects between staged changes, and change kinds that have no
    /// capture of their own. A single-change transaction therefore usually
    /// reports the older, more specific message; nothing here weakens that.
    /// </para>
    /// <para>
    /// <b>Only CHANGES are refused.</b> Each test is "legal before AND
    /// illegal after", never "illegal after" alone: a vessel already outside
    /// its parent's sphere (a handoff the next tick was going to make anyway)
    /// is not this transaction's doing, and refusing unrelated commits over
    /// it would be wrong. LANDED vessels are skipped — body-fixed state is
    /// μ-blind and sphere-blind — and so are vessels whose parent is being
    /// REMOVED, which step 6 orphans deliberately.
    /// </para>
    /// </remarks>
    private void ValidateVesselMembershipAgainstResult(StagedHierarchy staged, double t)
    {
        foreach (Vessel vessel in _vessels.Vessels)
        {
            if (vessel.Mode == VesselMode.Landed) continue;
            CelestialBody parent = vessel.Parent;
            if (staged.IsRemoved(parent)) continue;
            StagedHierarchy.Node parentNode = staged.Find(parent)
                ?? throw BodyTransaction.Refused(
                    $"vessel '{vessel.Name}' orbits '{parent.Name}', which is not part of the " +
                    "resulting hierarchy");

            // Parent-relative state is unchanged by ANY commit (Invariant 3:
            // a vessel moves with its parent for free), so the same state
            // answers both the before and the after question; only the μ the
            // elements are expressed under, and the sphere they are compared
            // against, move.
            OrbitalState state = vessel.ParentRelativeState(t);
            double liveBound = MembershipBound(vessel.Mode, vessel.Orbit, state);
            double resultBound = liveBound;
            if (vessel.Mode == VesselMode.Rails
                && parentNode.Mu != parent.GravitationalParameter)
            {
                OrbitalElements resultOrbit;
                try
                {
                    resultOrbit = OrbitalMechanics.FromStateVectors(
                        state.Position, state.Velocity, parentNode.Mu, t);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                {
                    throw BodyTransaction.Refused(
                        $"vessel '{vessel.Name}'s state at t = {t:R} s has no conic the engine " +
                        $"can represent under '{parent.Name}'s resulting mu ({ex.Message})", ex);
                }
                resultBound = MembershipBound(VesselMode.Rails, resultOrbit, state);
            }

            // Leaving: the sphere shrank (or the orbit loosened) out from
            // under a vessel that was comfortably inside it.
            if (liveBound < parent.SoiRadius && !(resultBound < parentNode.SoiRadius))
                throw BodyTransaction.Refused(
                    $"vessel '{vessel.Name}' would reach {resultBound:R} m from '{parent.Name}', " +
                    $"at or beyond that body's sphere of influence in the RESULTING hierarchy " +
                    $"({parentNode.SoiRadius:R} m, was {parent.SoiRadius:R} m) — the change " +
                    "itself would hand the vessel off to another body at the next tick");

            // Capture: a sibling body's sphere grew (or a body arrived) over
            // a vessel that was orbiting the parent outside it. Positions are
            // the staged ones, which differ from the live ones exactly when a
            // staged state moved a body.
            Vec3d liveVesselPosition = parent.AbsolutePosition(t) + state.Position;
            Vec3d resultVesselPosition = parentNode.AbsolutePosition + state.Position;
            foreach (StagedHierarchy.Node child in parentNode.Children)
            {
                double resultDistance = (resultVesselPosition - child.AbsolutePosition).Length;
                if (!(resultDistance < child.SoiRadius)) continue;
                bool insideBefore =
                    !child.IsNew
                    && ReferenceEquals(child.Body.Parent, parent)
                    && (liveVesselPosition - child.Body.AbsolutePosition(t)).Length
                        < child.Body.SoiRadius;
                if (insideBefore) continue;
                throw BodyTransaction.Refused(
                    $"vessel '{vessel.Name}' orbits '{parent.Name}' only {resultDistance:R} m " +
                    $"from '{child.Body.Name}', inside that body's sphere of influence in the " +
                    $"RESULTING hierarchy ({child.SoiRadius:R} m) — the change would capture it");
            }
        }
    }

    /// <summary>The radial bound a vessel's SOI membership is decided on: an
    /// elliptic rails orbit is bounded by its apoapsis, an open one and a
    /// PHYSICS vessel only by where they actually are (the same three-way
    /// choice <see cref="SetMass"/>'s own checks make).</summary>
    private static double MembershipBound(
        VesselMode mode, in OrbitalElements orbit, in OrbitalState state) =>
        mode == VesselMode.Rails && !orbit.IsHyperbolic
            ? orbit.ApoapsisRadius
            : state.Position.Length;

    /// <summary>Every staged spawn's refusals, computed before any mutation:
    /// the same <see cref="ValidateDebrisSpec"/> the single-mutation path
    /// runs, measured against the RESULT hierarchy's sphere of influence (not
    /// the pre-transaction one), and — for the plan path — the shape,
    /// positivity, μ agreement and EPOCH EQUALITY that make
    /// <see cref="DisruptionPlan"/>'s conservation meaningful.</summary>
    /// <remarks>
    /// The result sphere is the ONLY sphere the band is measured against
    /// (13b whole-branch review, finding E). It used to be measured against
    /// both — <see cref="ValidateDebrisSpec"/> read the live
    /// <see cref="CelestialBody.SoiRadius"/> and a second, separately-worded
    /// clause here read the staged one — which made the effective bound
    /// min(live, result) and refused a band that a staged mass change grows
    /// the sphere to accommodate. The shrink direction is unaffected: the
    /// result radius is the smaller one there, and it is the one checked.
    /// </remarks>
    private void ValidateStagedSpawn(
        in BodyTransaction.StagedSpawn spawn, StagedHierarchy staged, double t)
    {
        DebrisFieldSpec spec = spawn.Spec;
        StagedHierarchy.Node parent;
        try
        {
            RequireMember(spec.Parent);
            // The result node is resolved FIRST because the spec check needs
            // its sphere. Its own refusal is an InvalidOperationException,
            // which this ArgumentException catch deliberately lets past
            // unwrapped — it is already a commit refusal, not a spec fault.
            parent = staged.Find(spec.Parent)
                ?? throw BodyTransaction.Refused(
                    $"the debris field's parent '{spec.Parent.Name}' is not part of the " +
                    "resulting hierarchy");
            ValidateDebrisSpec(
                spec, parent.SoiRadius, "sphere of influence in the RESULTING hierarchy");
        }
        catch (ArgumentException ex)
        {
            throw BodyTransaction.Refused($"the staged debris field was refused ({ex.Message})", ex);
        }

        if (spawn.Plan is not { } plan) return;

        if (plan.ParticleOrbits.Count != spec.ParticleCount
            || plan.ParticleMasses.Count != spec.ParticleCount)
            throw BodyTransaction.Refused(
                $"the disruption plan carries {plan.ParticleOrbits.Count} orbit(s) and " +
                $"{plan.ParticleMasses.Count} mass(es) but its spec says " +
                $"{spec.ParticleCount} particle(s)");
        for (int i = 0; i < plan.ParticleOrbits.Count; i++)
        {
            OrbitalElements orbit = plan.ParticleOrbits[i];
            // THE plan-epoch invariant (DisruptionPlan's own doc comment):
            // the masses conserve the target's angular momentum AT the
            // instant the plan was solved for. Committing at any other tick
            // spawns a ring that silently violates pin (h).
            if (orbit.EpochSeconds != t)
                throw BodyTransaction.Refused(
                    $"the disruption plan was solved at epoch {orbit.EpochSeconds:R} s but this " +
                    $"commit is at t = {t:R} s — the plan's masses conserve mass and angular " +
                    "momentum only at their own epoch, so it must be committed at that exact " +
                    "tick (re-plan at the current tick instead)");
            if (orbit.GravitationalParameter != parent.Mu)
                throw BodyTransaction.Refused(
                    $"the disruption plan's orbits carry mu {orbit.GravitationalParameter:R} but " +
                    $"'{spec.Parent.Name}' has mu {parent.Mu:R} in the resulting hierarchy");
            if (!(plan.ParticleMasses[i] > 0.0))
                throw BodyTransaction.Refused(
                    $"the disruption plan's particle {i} has a non-positive mass " +
                    $"({plan.ParticleMasses[i]:R} kg)");
        }
    }

    /// <summary>Every body a commit touched, deduplicated, in a fixed order
    /// (removals, additions, then each staging list in order, then bodies
    /// §8.3 reparented) — the argument list for step 8's re-predictions.
    /// Built as an ordered <see cref="List{T}"/> with a
    /// <see cref="HashSet{T}"/> used ONLY for the "seen" test, never
    /// enumerated (Invariant 6).</summary>
    private static List<CelestialBody> AffectedBodies(
        BodyTransaction transaction, StagedHierarchy staged)
    {
        var affected = new List<CelestialBody>();
        var seen = new HashSet<CelestialBody>();
        void Add(CelestialBody body)
        {
            if (seen.Add(body)) affected.Add(body);
        }
        foreach (StagedHierarchy.RemovedBody removed in staged.Removed) Add(removed.Body);
        foreach (StagedHierarchy.Node node in staged.Added) Add(node.Body);
        foreach ((CelestialBody body, double _) in transaction.Masses) Add(body);
        foreach ((CelestialBody body, OrbitalState _) in transaction.States) Add(body);
        foreach ((CelestialBody body, Crater _) in transaction.Craters) Add(body);
        foreach ((CelestialBody body, AtmosphereModel? _) in transaction.Atmospheres) Add(body);
        foreach (BodyTransaction.StagedSpawn spawn in transaction.Spawns) Add(spawn.Spec.Parent);
        foreach (StagedHierarchy.Node node in staged.PreOrder)
            if (node.ParentChanged) Add(node.Body);
        return affected;
    }
}
