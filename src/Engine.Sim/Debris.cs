using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Which propagation regime a debris particle is in — the same RAILS/PHYSICS
/// duality vessels have (design record §9.2, addendum §5.2): on rails a
/// particle costs nothing per warp step (an analytic evaluation, done only
/// when someone needs its position); in physics it is integrated alongside
/// a vessel inside its collision bubble (Tasks 9–10). There is no LANDED
/// third mode for debris — §9.6 reuses the touchdown crossing test directly
/// and removes (or craters) the particle rather than parking it on a
/// surface.
/// </summary>
public enum DebrisMode
{
    /// <summary>Analytic Kepler propagation via <see cref="DebrisParticle.Orbit"/>
    /// — the default, and by far the common case (design record §9.2).</summary>
    Rails,

    /// <summary>RK4-integrated alongside a vessel inside its collision
    /// bubble (design record §9.4–§9.5; wired starting Task 9).</summary>
    Physics,
}

/// <summary>
/// One debris particle: a test particle (feels gravity from massive bodies,
/// exerts none — design record §9.1) with the same RAILS/PHYSICS duality as
/// <see cref="Vessel"/>. Structural authority (spawn, culling, save/restore)
/// belongs to <see cref="BodyStateController"/>, the only PUBLIC path;
/// per-substep physics integration and hit consumption belong to
/// <see cref="SimulationModeController"/> through the internal mutators
/// below — the same authority split ratified for vessels (addendum B7).
/// Every property is <c>{ get; private set; }</c> (addendum §5.2, verbatim):
/// nothing outside this assembly may mutate a particle directly.
/// </summary>
public sealed class DebrisParticle
{
    /// <summary>
    /// Constructs a fresh RAILS particle. Mirrors <see cref="Vessel"/>'s
    /// own constructor guard (task review fix round 1, finding 1b): a
    /// particle's <paramref name="orbit"/> must carry the SAME μ as
    /// <paramref name="parent"/> — the house invariant that lets a debris
    /// orbit be treated as authoritative RAILS state (Tasks 9–10 read it as
    /// collision truth) rather than something that could silently disagree
    /// with its own parent. This is the only place the invariant is
    /// enforced by the type itself; <see cref="DemoteToRailsInternal"/>
    /// bypasses the constructor and is a caller-trusted dumb setter — see
    /// its own doc comment.
    /// </summary>
    internal DebrisParticle(
        int id, CelestialBody parent, in OrbitalElements orbit,
        double massKg, double radiusMeters, double dragArea)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (orbit.GravitationalParameter != parent.GravitationalParameter)
            throw new ArgumentException(
                $"Orbit mu {orbit.GravitationalParameter} does not match parent " +
                $"'{parent.Name}' mu {parent.GravitationalParameter}.", nameof(orbit));

        Id = id;
        Parent = parent;
        Mode = DebrisMode.Rails;
        Orbit = orbit;
        MassKg = massKg;
        RadiusMeters = radiusMeters;
        DragArea = dragArea;
        RefreshRadialInterval();
    }

    /// <summary>
    /// Restore-only constructor (Save v8, Task 12 carry 2/3): rebuilds a
    /// PHYSICS-mode particle directly from saved integrator state, with no
    /// orbit at all — <see cref="Orbit"/> is left at its default value and
    /// <see cref="CachedPeriapsisRadius"/>/<see cref="CachedApoapsisRadius"/>
    /// at zero (never refreshed, since there is nothing to refresh them
    /// from).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why no orbit.</b> A promoted particle's <see cref="Orbit"/> is
    /// left stale by <see cref="PromoteToPhysicsInternal"/> — "the state it
    /// will come home to if nothing perturbs it" — but that stale value is
    /// NOT authoritative and is deliberately not part of the save's PHYSICS
    /// representation (<c>SaveGame</c>'s nullable-slot mode split, Task 12):
    /// saving it would invite a future reader to treat it as meaningful when
    /// it is merely leftover. This constructor mirrors that choice by never
    /// deriving one.
    /// </para>
    /// <para>
    /// <b>Why this is safe.</b> Every call site that reads a particle's
    /// <see cref="Orbit"/> (or the cached radii) guards on
    /// <see cref="Mode"/> first: <see cref="SimulationModeController"/>'s
    /// forced-entry (re)scheduling and its entry-event handler both bail
    /// immediately when <c>Mode != DebrisMode.Rails</c>, and its promotion
    /// filter 3 (the only place a rails particle's <c>Orbit</c> is ever
    /// evaluated during the broadphase) drops any candidate whose mode is
    /// not <see cref="DebrisMode.Rails"/> before ever touching <c>Orbit</c>.
    /// A restored PHYSICS particle's zeroed cached interval can therefore
    /// only ever appear as a harmless, over-inclusive broadphase candidate —
    /// filtered out by the same Mode check before <c>Orbit</c> is read — and
    /// is fully replaced the moment a genuine demotion runs
    /// <see cref="DemoteToRailsInternal"/>, which overwrites both.
    /// </para>
    /// <para>
    /// <b><paramref name="previousPosition"/> is write-only today</b>
    /// (fold-in 4): nothing in the sim or renderer reads
    /// <see cref="PreviousPhysicsPosition"/> back for a restored particle,
    /// unlike <c>Vessel</c>'s own analogue (consumed by render-side
    /// interpolation). It is a required parameter here purely for shape
    /// parity with the saved DTO and the live <see cref="StepPhysicsInternal"/>
    /// shape.
    /// </para>
    /// </remarks>
    internal DebrisParticle(
        int id, CelestialBody parent, double massKg, double radiusMeters, double dragArea,
        in Vec3d position, in Vec3d velocity, in Vec3d previousPosition)
    {
        ArgumentNullException.ThrowIfNull(parent);
        Id = id;
        Parent = parent;
        Mode = DebrisMode.Physics;
        MassKg = massKg;
        RadiusMeters = radiusMeters;
        DragArea = dragArea;
        PhysicsPosition = position;
        PhysicsVelocity = velocity;
        PreviousPhysicsPosition = previousPosition;
    }

    /// <summary>
    /// Ascending, assigned from a counter SCOPED TO THE FIELD that spawned
    /// this particle (Task 4 brief, addendum §5.2): unique within the
    /// owning <see cref="DebrisField.Particles"/> list, but NOT globally —
    /// two particles in two different fields may legitimately share an Id.
    /// System-wide cap culling (<see cref="BodyStateController.MaxDebrisParticles"/>)
    /// therefore never breaks ties by this Id alone; see
    /// <see cref="DebrisField.Id"/>'s doc comment and the cull
    /// implementation for the composite key that makes it a strict total
    /// order. The setter exists only for shape consistency with the rest of
    /// this type (addendum §5.2's "all <c>{ get; private set; }</c>") —
    /// nothing ever calls it after construction.
    /// </summary>
    public int Id { get; private set; }

    /// <summary>
    /// SOI parent this particle orbits (RAILS) or is integrated relative to
    /// (PHYSICS). NOTHING mutates this — a constructor-time fact, and
    /// deliberately so: design record §9.6's escape rule reads "reparent if
    /// there is a valid new parent, otherwise remove", and in 13b the reparent
    /// branch has nowhere to put the particle. A field's own
    /// <see cref="DebrisField.Parent"/> is <c>{ get; }</c>, <c>SaveGame</c>
    /// refuses any saved particle whose parent differs from its field's, and
    /// <see cref="Id"/> is unique only WITHIN a field — so a particle cannot
    /// outlive its field's frame, and the branch 13b actually takes is REMOVAL
    /// (<c>BodyStateController.ApplyDebrisSoiEscape</c>, which carries the full
    /// reasoning and flags the choice for the architect's queue).
    /// </summary>
    public CelestialBody Parent { get; private set; }

    /// <summary>RAILS or PHYSICS (no LANDED — see the enum's own docs).</summary>
    public DebrisMode Mode { get; private set; }

    /// <summary>Rails elements; authoritative only in <see cref="DebrisMode.Rails"/>.
    /// Evaluated LAZILY — <see cref="OrbitalMechanics.ToStateVectors(in OrbitalElements, double)"/>
    /// is called only when a position is actually needed (camera-relative
    /// rendering or a broadphase/collision candidate check), never on a
    /// per-tick schedule (design record §9.2: "a 2048-particle ring nobody
    /// is near costs approximately zero").</summary>
    public OrbitalElements Orbit { get; private set; }

    /// <summary>Parent-relative position, meters; authoritative only in
    /// <see cref="DebrisMode.Physics"/>.</summary>
    public Vec3d PhysicsPosition { get; private set; }

    /// <summary>Parent-relative velocity, meters/second; authoritative only
    /// in <see cref="DebrisMode.Physics"/>.</summary>
    public Vec3d PhysicsVelocity { get; private set; }

    /// <summary>Previous substep's position — the swept narrowphase test's
    /// other endpoint (design record §9.5), mirroring
    /// <see cref="Vessel.PreviousPhysicsPosition"/>.</summary>
    public Vec3d PreviousPhysicsPosition { get; private set; }

    /// <summary>Kilograms. Set at spawn (uniform across a field: TotalMassKg
    /// / ParticleCount — conservation correction is Task 5's disruption
    /// planner's job, not this type's); mutated afterward only by
    /// <see cref="AblateInternal"/> (atmospheric mass loss, Task 11).</summary>
    public double MassKg { get; private set; }

    /// <summary>Meters — collision radius, and (Task 11) the basis for the
    /// ablation surface area. Uniform per field at spawn (13b; per-particle
    /// size distributions are speculative, Invariant 10), and shrunk by
    /// <see cref="AblateInternal"/> as the particle burns: Task 11's ratified
    /// policy is CONSTANT DENSITY, so the radius tracks the cube root of the
    /// mass — see <see cref="AblatedRadius"/>, which is the single place that
    /// formula lives.</summary>
    public double RadiusMeters { get; private set; }

    /// <summary>Square meters — drag reference area. Uniform per field (the
    /// spawn spec's <see cref="DebrisFieldSpec.DragArea"/>, verbatim). Read by
    /// <see cref="SimulationModeController"/>'s PHYSICS-mode debris
    /// integration (Task 9) as the Cd·A product handed to
    /// <see cref="PhysicsIntegrator.DragEnvironment"/> — exactly the role
    /// <see cref="Vessel.DragArea"/> plays on the vessel path, and, like it, a
    /// zero here means "no drag".
    /// <para>
    /// Task 11's ablation model deliberately does NOT read this: it burns the
    /// particle's geometric cross-section π·<see cref="RadiusMeters"/>², so a
    /// zero-drag particle still ablates. See
    /// <see cref="SimulationModeController.AblationCoefficient"/> for why that
    /// rule is uniform.
    /// </para>
    /// </summary>
    public double DragArea { get; private set; }

    /// <summary>
    /// Cached periapsis radius of <see cref="Orbit"/>, meters — the sort key
    /// of the owning field's broadphase index and the lower end of the
    /// per-particle radial interval (design record §9.4: "precomputed per
    /// particle, stored, invalidated on orbit change").
    /// </summary>
    /// <remarks>
    /// Kept honest by construction rather than by discipline: this and
    /// <see cref="CachedApoapsisRadius"/> are refreshed in the constructor and
    /// in <see cref="DemoteToRailsInternal"/>, and those two are the ONLY
    /// places <see cref="Orbit"/> is ever written. No caller can leave the
    /// cache stale, because no caller can change the orbit without going
    /// through one of them.
    /// </remarks>
    internal double CachedPeriapsisRadius { get; private set; }

    /// <summary>
    /// Cached apoapsis radius of <see cref="Orbit"/>, meters — +∞ in the open
    /// regime (<see cref="OrbitalElements.ApoapsisRadius"/>'s own convention),
    /// which is the right over-approximation here: a hyperbolic particle can
    /// reach any radius above its periapsis, so an interval that always
    /// overlaps on the upper side is sound. See
    /// <see cref="CachedPeriapsisRadius"/> for the invalidation argument.
    /// </summary>
    internal double CachedApoapsisRadius { get; private set; }

    private void RefreshRadialInterval()
    {
        CachedPeriapsisRadius = Orbit.PeriapsisRadius;
        CachedApoapsisRadius = Orbit.ApoapsisRadius;
    }

    /// <summary>
    /// True once this particle is CLAIMED and due for removal — the flag half
    /// of "consumed particles are removed from their field's list at a
    /// deterministic point" (Task 4 brief). Removal itself is
    /// <see cref="DebrisField.RemoveConsumedInternal"/>, a separate step: a
    /// stepping task may need to read a just-consumed particle (impact
    /// point, mass) before it disappears from the list, so marking and
    /// removing are deliberately not the same call.
    /// <para>
    /// THREE mechanisms set it, all inside one <c>StepBy</c> commit and all
    /// mutually exclusive by construction (a particle is claimed once):
    /// a vessel hit (design record §9.5 step 3, Task 10), burning up in an
    /// atmosphere, and striking the parent's surface (§9.6, Task 11). Vessel
    /// hits take precedence over the other two when both would land in the
    /// same substep — see <see cref="SimulationModeController"/>'s debris
    /// commit for the pinned ordering.
    /// </para>
    /// </summary>
    public bool Consumed { get; private set; }

    // ---- chokepoint-only mutators (Phase 13b, addendum B7) ---------------
    //
    // Structural authority is BodyStateController (spawn, cull, save);
    // PER-SUBSTEP physics authority is SimulationModeController, reached
    // only through these internal mutators — exactly the split ratified for
    // Vessel (Vessel.cs's own "chokepoint-only mutators" group). Nothing
    // calls these yet in Task 4 (spawn only ever produces RAILS particles);
    // Tasks 9–11 are the first real callers.

    /// <summary>Records one substep's integrated state. Mirrors
    /// <see cref="Vessel.StepPhysics(in Vec3d, in Vec3d, double)"/>'s shape,
    /// minus mass (debris neither thrusts nor burns propellant).</summary>
    internal void StepPhysicsInternal(
        in Vec3d position, in Vec3d velocity, in Vec3d previousPosition)
    {
        PhysicsPosition = position;
        PhysicsVelocity = velocity;
        PreviousPhysicsPosition = previousPosition;
        WindowRootStateInternal = null;
    }

    // Authoritative during an n-body window; PhysicsPosition/Velocity remain
    // derived parent-relative presentation/collision caches for existing APIs.
    internal OrbitalState? WindowRootStateInternal { get; private set; }
    internal void SetWindowRootStateInternal(OrbitalState? state) => WindowRootStateInternal = state;

    /// <summary>Bubble promotion (design record §9.4): enters PHYSICS with
    /// the state a lazy rails evaluation just produced. Mirrors
    /// <see cref="Vessel.EnterPhysics(in OrbitalState)"/>.</summary>
    internal void PromoteToPhysicsInternal(in OrbitalState state)
    {
        Mode = DebrisMode.Physics;
        PhysicsPosition = state.Position;
        PhysicsVelocity = state.Velocity;
        PreviousPhysicsPosition = state.Position;
    }

    /// <summary>
    /// Leaving the bubble (design record §9.4): returns to RAILS under
    /// freshly re-derived elements. Mirrors <see cref="Vessel.EnterRails"/>.
    /// </summary>
    /// <remarks>
    /// ALSO reused by <see cref="BodyStateController.SetMass"/>'s μ cascade
    /// (task review fix round 1, finding 1) to rewrite an ALREADY-rails
    /// particle's <see cref="Orbit"/> in place — <see cref="Mode"/> is
    /// already <see cref="DebrisMode.Rails"/> and setting it again is a
    /// no-op, so this is a legitimate same-mode reuse, not a mode
    /// transition. That is exactly the reuse
    /// <see cref="SimulationModeController.SetRailsOrbit"/> makes of
    /// <see cref="Vessel.EnterRails"/> for the identical situation (a
    /// vessel already in <c>Rails</c> mode getting its elements rewritten
    /// under a new parent μ).
    /// <para>
    /// <b>μ contract — CALLER'S responsibility, not enforced here</b> (task
    /// review fix round 1, finding 2): <paramref name="elements"/>.<see cref="OrbitalElements.GravitationalParameter"/>
    /// MUST equal <see cref="Parent"/>'s current
    /// <see cref="CelestialBody.GravitationalParameter"/> before this is
    /// called. Unlike the constructor (finding 1b's new guard), this dumb
    /// setter does not check it — every caller (Tasks 9–11's bubble
    /// promotion/demotion, and <see cref="BodyStateController.SetMass"/>'s
    /// cascade above) is trusted to have derived <paramref name="elements"/>
    /// under the CURRENT μ already, the same trust
    /// <see cref="SimulationModeController.SetRailsOrbit"/> places in ITS
    /// caller.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// <para>
    /// <b>Call it through the FIELD, not directly</b> (Task 9). Rewriting an
    /// orbit invalidates two pieces of derived state the broadphase depends
    /// on: this particle's cached radial interval (handled right here) and
    /// the owning field's band + sorted index (which this type cannot see).
    /// <see cref="DebrisField.DemoteParticleInternal"/> and
    /// <see cref="DebrisField.RewriteRailsOrbitInternal"/> are the two
    /// wrappers that keep BOTH consistent; they are what every caller uses.
    /// This method stays internal-but-unwrapped only so those wrappers, and
    /// nobody else, can reach it.
    /// </para>
    /// </remarks>
    internal void DemoteToRailsInternal(in OrbitalElements elements)
    {
        WindowRootStateInternal = null;
        Mode = DebrisMode.Rails;
        Orbit = elements;
        RefreshRadialInterval();
    }

    /// <summary>
    /// Atmospheric mass loss (design record §9.6, Task 11): commits ONE
    /// chunk's worth of ablation, mass and radius together.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Both, never one.</b> The (mass, radius) pair is the whole state of
    /// the per-substep ablation recurrence
    /// <see cref="SimulationModeController"/> runs — the substep's ablated
    /// area is π·R² of the CURRENT radius, and the current radius is a
    /// function of the current mass. Committing only the mass would leave the
    /// next chunk re-deriving the radius from a different starting pair, which
    /// is exactly what would make the decay curve depend on how the advance
    /// happened to be split into chunks. Carrying both makes the curve
    /// chunk-length-independent to the bit (test-pinned).
    /// </para>
    /// <para>
    /// The caller passes the radius it computed with
    /// <see cref="AblatedRadius"/> rather than this method recomputing it,
    /// because the stepping loop needs that same value per substep anyway;
    /// the formula still lives in exactly one place.
    /// </para>
    /// </remarks>
    internal void AblateInternal(double newMassKg, double newRadiusMeters)
    {
        MassKg = newMassKg;
        RadiusMeters = newRadiusMeters;
    }

    /// <summary>
    /// THE constant-density ablation policy (Task 11, ruled): a particle that
    /// loses mass keeps its bulk density, so R′ = R·∛(m′/m). One multiply and
    /// one <see cref="Math.Cbrt(double)"/> against the PREVIOUS pair rather
    /// than a spawn-relative closed form, so the recurrence carries its own
    /// state and no extra per-particle constant has to be stored (or saved).
    /// </summary>
    /// <remarks>
    /// A particle ablated to zero (or below) has no radius left either; both
    /// collapse to 0 rather than producing a negative cube root. That state is
    /// unreachable in practice — <see cref="SimulationModeController.MinParticleMassKg"/>
    /// removes the particle long before — but the clamp keeps this a total
    /// function.
    /// </remarks>
    internal static double AblatedRadius(
        double radiusMeters, double newMassKg, double massKg) =>
        newMassKg <= 0.0 ? 0.0 : radiusMeters * Math.Cbrt(newMassKg / massKg);

    /// <summary>Marks a particle claimed and due for removal. Does NOT remove
    /// it from its field — see <see cref="Consumed"/>'s doc comment for why
    /// removal is a deliberately separate, later step.</summary>
    internal void MarkConsumedInternal() => Consumed = true;
}

/// <summary>
/// A population of <see cref="DebrisParticle"/>s sharing a parent, a spawn
/// event, and a seed (design record §9.3, addendum §5.2, verbatim shape).
/// The band [<see cref="MinRadius"/>, <see cref="MaxRadius"/>] is the
/// broadphase's first, cheapest filter (Task 9): "almost always rejects the
/// entire field in one comparison" (design record §9.4).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="MinRadius"/>/<see cref="MaxRadius"/>/<see cref="MaxInclination"/>
/// are computed ONCE, at construction, from the population this field was
/// spawned with ("computed FROM the drawn population", addendum §5.2) — and
/// deliberately never recomputed merely because particles are later
/// REMOVED by cap culling or consumption. Removal-only staleness is safe:
/// a coarse reject-filter band only needs to be an over-approximation of
/// where surviving particles can be, and removing particles can only ever
/// shrink the true band, never grow it, so a band fixed at spawn time
/// stays a sound (if occasionally slightly loose) bound under REMOVAL
/// alone. Recomputing on every removal would cost more than it buys and
/// isn't what the ruled shape (plain <c>{ get; }</c>, no setter at all)
/// asks for.
/// </para>
/// <para>
/// <b>This soundness argument does NOT extend to orbit MUTATION</b> (task
/// review fix round 1, finding 3). Once a particle's
/// <see cref="DebrisParticle.Orbit"/> itself changes in place — bubble
/// demotion re-deriving elements (Tasks 9–11), or
/// <see cref="BodyStateController.SetMass"/>'s μ cascade rewriting a rails
/// particle's elements under μ′ — its periapsis/apoapsis/inclination can
/// move in EITHER direction relative to the band computed here, including
/// NARROWER than reality: a particle's new apoapsis could exceed the
/// cached <see cref="MaxRadius"/>, or its new inclination exceed the
/// cached <see cref="MaxInclination"/>. A band that is too narrow is
/// unsafe, not merely loose — it would let the broadphase silently reject
/// a field a vessel is actually inside (a dropped collision candidate, and
/// a warp clamp that fails to engage through a live field). Design record
/// §9.4's own discipline for the analogous per-particle radial interval —
/// "precomputed... invalidated on orbit change" — applies here too: the
/// task that first mutates a live particle's <see cref="DebrisParticle.Orbit"/>
/// (Task 9's bubble promotion/demotion, or a future μ-cascade path) owns
/// recomputing or otherwise invalidating this field's band at that point.
/// </para>
/// <para>
/// <b>Task 9 closes that hole, by WIDENING only.</b> Every in-place orbit
/// rewrite now goes through <see cref="DemoteParticleInternal"/> or
/// <see cref="RewriteRailsOrbitInternal"/>, and both absorb the particle's
/// new interval into this band (<see cref="AbsorbIntoBand"/>). The ruled
/// property the broadphase and the warp rule both rely on is therefore an
/// invariant with a one-line proof: <b>the band is a superset of every live
/// particle's radial interval at all times</b> — true at construction (the
/// band is computed as the exact hull of the drawn population), preserved by
/// removal (a hull can only shrink, and a stale-wide hull is still a
/// superset), and preserved by mutation (the only mutators widen the band to
/// cover the new interval before returning). Widening is always sound
/// (over-approximation costs candidate tests, never correctness); shrinking
/// is performed only by the explicit all-rails maintenance operation
/// <see cref="BodyStateController.RebuildDebrisBands"/> (2026-09-30 follow-up).
/// Ordinary removals/rewrites keep the widening behavior. See
/// <see cref="MaxRadius"/> for the single, proven cap.
/// </para>
/// </remarks>
public sealed class DebrisField
{
    private readonly List<DebrisParticle> _particles;

    // Broadphase index (design record §9.4 filter 2): _periapsisOrder holds
    // indices into _particles ordered by CachedPeriapsisRadius ascending, and
    // _periapsisKeys is the parallel array of those keys so the range scan can
    // binary-search without chasing references. Built LAZILY on the first scan
    // and dropped to null by anything that can change either the population or
    // a cached interval — a field nobody is near never builds one at all.
    private int[]? _periapsisOrder;
    private double[]? _periapsisKeys;

    /// <summary>Whether the pieces lie so far apart that flying among them holds up no clock.</summary>
    public bool Scattered { get; internal init; }

    internal DebrisField(
        int id, CelestialBody parent, ulong seed, IReadOnlyList<DebrisParticle> particles)
    {
        Id = id;
        Parent = parent;
        Seed = seed;
        _particles = new List<DebrisParticle>(particles);

        // "Field's MinRadius/MaxRadius = min periapsis / max apoapsis OVER
        // THE DRAWN POPULATION" (Task 4 brief) -- a single pass over
        // exactly the particles this field was built with, never revisited
        // (see the type's remarks). ParticleCount > 0 is validated before
        // this constructor ever runs, so _particles is never empty here.
        double minRadius = double.PositiveInfinity;
        double maxRadius = 0.0;
        double maxInclination = 0.0;
        double maxParticleRadius = 0.0;
        int physicsParticles = 0;
        foreach (DebrisParticle particle in _particles)
        {
            OrbitalElements orbit = particle.Orbit;
            if (orbit.PeriapsisRadius < minRadius) minRadius = orbit.PeriapsisRadius;
            if (orbit.ApoapsisRadius > maxRadius) maxRadius = orbit.ApoapsisRadius;
            if (orbit.Inclination > maxInclination) maxInclination = orbit.Inclination;
            if (particle.RadiusMeters > maxParticleRadius)
                maxParticleRadius = particle.RadiusMeters;
            // Zero for every path that exists today (spawn produces RAILS
            // particles only), counted anyway so a future restore-from-save
            // that hands us PHYSICS particles cannot silently desynchronize
            // PhysicsParticleCountInternal from the population.
            if (particle.Mode == DebrisMode.Physics) physicsParticles++;
        }
        MinRadius = minRadius;
        MaxRadius = maxRadius;
        MaxInclination = maxInclination;
        MaxParticleRadiusInternal = maxParticleRadius;
        PhysicsParticleCountInternal = physicsParticles;
    }

    /// <summary>
    /// Restore-only constructor (Save v8, Task 12): rebuilds a field from
    /// its SAVED band (<paramref name="minRadius"/>/<paramref name="maxRadius"/>/
    /// <paramref name="maxInclination"/>) rather than recomputing it by
    /// hulling <paramref name="particles"/>' own <see cref="DebrisParticle.Orbit"/> —
    /// exactly what the normal constructor above does, and exactly what
    /// this one must NOT do, because a restored PHYSICS particle carries no
    /// orbit to hull (see that constructor's own restore-only overload).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="PhysicsParticleCountInternal"/> is recomputed here exactly
    /// as the normal constructor recomputes it: safe to derive from the
    /// restored population in either mode, since <see cref="DebrisParticle.Mode"/>
    /// is always present — unlike the band, nothing here needs saving
    /// separately.
    /// </para>
    /// <para>
    /// <b><see cref="MaxParticleRadiusInternal"/> is NOT the same claim</b>
    /// (review fix round 1, fold-in 3) — despite reusing the identical
    /// "scan the population" shape. The LIVE value is a MONOTONE HULL (see
    /// <see cref="AbsorbIntoBand"/> and this property's own remarks): it
    /// only ever grows, even after the single largest particle it ever
    /// reflected is later culled, consumed, or ablated down by Task 11's
    /// shrinking. This constructor instead computes the EXACT max over
    /// whatever population it is HANDED — which can come out SMALLER than
    /// the live hull held immediately before the save that produced
    /// <paramref name="particles"/>, if the biggest particle is no longer
    /// among the survivors. That is SAFE, not merely harmless: the
    /// invariant this term exists to satisfy is "particleReach is at least
    /// the <see cref="DebrisParticle.RadiusMeters"/> of every LIVE
    /// particle" (see the broadphase remarks this property itself
    /// documents), and an exact max over the CURRENT population satisfies
    /// that with equality — tighter than the hull, never looser. The
    /// hull's looseness on the live object is a cost-saving choice
    /// ("recomputing on every removal would cost more than it buys"), not
    /// a correctness requirement this restore path needs to reproduce.
    /// </para>
    /// </remarks>
    internal DebrisField(
        int id, CelestialBody parent, ulong seed, IReadOnlyList<DebrisParticle> particles,
        double minRadius, double maxRadius, double maxInclination)
    {
        Id = id;
        Parent = parent;
        Seed = seed;
        _particles = new List<DebrisParticle>(particles);
        MinRadius = minRadius;
        MaxRadius = maxRadius;
        MaxInclination = maxInclination;

        double maxParticleRadius = 0.0;
        int physicsParticles = 0;
        foreach (DebrisParticle particle in _particles)
        {
            if (particle.RadiusMeters > maxParticleRadius)
                maxParticleRadius = particle.RadiusMeters;
            if (particle.Mode == DebrisMode.Physics) physicsParticles++;
        }
        MaxParticleRadiusInternal = maxParticleRadius;
        PhysicsParticleCountInternal = physicsParticles;
    }

    /// <summary>
    /// Ascending, assigned from a counter that is SYSTEM-WIDE on the owning
    /// <see cref="BodyStateController"/> — unlike <see cref="DebrisParticle.Id"/>,
    /// this one IS globally unique and is never reused, even after the
    /// field it named is fully culled and removed. This is what lets cap
    /// culling build a genuine total order across fields: sorting candidates
    /// by (mass, this Id, the particle's own field-scoped Id) can never tie
    /// on the last two components for two distinct particles.
    /// </summary>
    public int Id { get; }

    /// <summary>The body every particle in this field orbits (or, once
    /// PHYSICS-promoted, is integrated relative to).</summary>
    public CelestialBody Parent { get; }

    /// <summary>The spawn's <see cref="SplitMix64"/> seed — saved for
    /// provenance (Task 12); NEVER read to regenerate the population (design
    /// record §9.7 explicitly rejects reseeding as fragile the moment a
    /// single particle has been perturbed or destroyed).</summary>
    public ulong Seed { get; }

    /// <summary>The broadphase band's inner edge, meters: the minimum
    /// periapsis over the population this field was SPAWNED with, lowered
    /// since if an orbit rewrite took a particle below it. Explicit
    /// <see cref="BodyStateController.RebuildDebrisBands"/> may raise it
    /// after all surviving particles return to rails. Ordinary removals
    /// deliberately do not recompute it.</summary>
    /// <remarks>The setter is private and reached only through
    /// <see cref="AbsorbIntoBand"/> or <see cref="RebuildRailsBandInternal"/>;
    /// the property was <c>{ get; }</c> in
    /// Task 4 and is publicly read-only either way, so this is a shape
    /// change, not an API change.</remarks>
    public double MinRadius { get; private set; }

    /// <summary>
    /// The broadphase band's outer edge, meters: the maximum apoapsis over the
    /// spawned population, raised since only if an orbit rewrite took a
    /// particle above it. Never lowered.
    /// </summary>
    /// <remarks>
    /// <b>Capped at <see cref="Parent"/>'s <see cref="CelestialBody.SoiRadius"/>
    /// when widening</b>, which keeps the band finite even when a rewrite
    /// leaves a particle on an open (apoapsis +∞) conic. That cap cannot cause
    /// a false reject, and the proof is short: the band test asks
    /// <c>low ≤ MaxRadius</c>, where <c>low</c> is a vessel's current radius
    /// minus a positive travel bound; a vessel parented to
    /// <see cref="Parent"/> is inside its sphere of influence, so its radius —
    /// and therefore <c>low</c> — is at most <see cref="CelestialBody.SoiRadius"/>,
    /// which is exactly the capped <see cref="MaxRadius"/>. The one bounded
    /// exception is a vessel that has drifted past the SOI edge but has not
    /// yet been handed off; the per-chunk SOI safety net closes that within a
    /// single chunk, and it describes a vessel LEAVING the field's parent.
    /// Without the cap, one hyperbolic particle would pin the band at +∞
    /// forever — sound, but it would also clamp warp for every vessel around
    /// that body for the rest of the game (design record §9.3's rule reads
    /// this same band).
    /// </remarks>
    public double MaxRadius { get; private set; }

    /// <summary>Maximum inclination over the population, radians — spawned
    /// value, raised on an orbit rewrite that exceeds it. Widened for the same
    /// soundness reason as the radii even though 13b's broadphase does not
    /// read it: a band that is a superset in two of three components is not a
    /// superset.</summary>
    public double MaxInclination { get; private set; }

    /// <summary>How many of <see cref="Particles"/> are currently in
    /// <see cref="DebrisMode.Physics"/>. Maintained by the two mode-changing
    /// mutators below and by both removal paths, so
    /// <see cref="SimulationModeController"/> can skip a field's entire
    /// particle list in one integer test — this is what keeps a field nobody
    /// is near at genuinely zero per-particle cost per chunk, demotion pass
    /// included.</summary>
    internal int PhysicsParticleCountInternal { get; private set; }

    /// <summary>
    /// Monotone hull over <see cref="DebrisParticle.RadiusMeters"/> across this
    /// field's population, meters — the term that makes the broadphase's cheap
    /// filters an actual SUPERSET of the bubble test they gate (task review
    /// fix round 1, finding 1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Filter 3 promotes on <c>centre distance &lt; BubbleRadius +
    /// particle.RadiusMeters</c>, so filters 1 and 2 must admit anything that
    /// could satisfy that. Their radial window is built around the vessel's
    /// radius, and a particle satisfying the bubble test can sit up to
    /// <c>BubbleRadius + RadiusMeters</c> away in radius — so the window's
    /// half-width has to carry a <c>RadiusMeters</c> term too. Without it the
    /// filters silently drop candidates, and they drop the BIGGEST ones: 13b's
    /// spawn spec makes the radius authored and unbounded, and the shipped
    /// disruption planner emits ~390 km particles for a lunar-mass body split
    /// 100 ways, against roughly a kilometre of slack in the travel term. The
    /// most massive object in the field would pass straight through a vessel
    /// with no promotion.
    /// </para>
    /// <para>
    /// <b>Widening only, independent of explicit band maintenance.</b> Uniform per field today
    /// (both spawn paths give every particle the spec's
    /// <see cref="DebrisFieldSpec.MeanParticleRadius"/>), so this is that one
    /// value; it is a hull rather than a constant so that Task 11's ablation —
    /// which may shrink radii as particles burn up — can only ever make it
    /// loose, never unsound. It is absorbed on every particle addition and on
    /// every <see cref="AbsorbIntoBand"/>, and is never recomputed downward on
    /// removal, for the identical reason <see cref="MaxRadius"/> is not.
    /// </para>
    /// </remarks>
    internal double MaxParticleRadiusInternal { get; private set; }

    /// <summary>Particles, in ascending <see cref="DebrisParticle.Id"/>
    /// order (spawn order) with survivors' relative order preserved across
    /// every removal — mutable only through this class's internal
    /// methods.</summary>
    public IReadOnlyList<DebrisParticle> Particles => _particles;

    // ---- chokepoint-only mutators (Phase 13b) -----------------------------

    /// <summary>
    /// Removes the single particle with this <see cref="DebrisParticle.Id"/>
    /// (unique within this field) via ordinary list compaction — surviving
    /// particles keep their relative order, the same shift-down precedent
    /// as <see cref="CelestialBody.DetachChildInternal"/>. A no-op if no
    /// particle in this field carries that Id. Called by
    /// <see cref="BodyStateController"/>'s system-wide cap cull
    /// (<see cref="BodyStateController.MaxDebrisParticles"/>); the caller is
    /// responsible for removing this field entirely once it empties.
    /// </summary>
    internal void RemoveParticleByIdInternal(int id)
    {
        int removed = 0;
        // Back to front so each RemoveAt only shifts elements this loop has
        // already passed — survivors keep their relative order either way.
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            if (_particles[i].Id != id) continue;
            if (_particles[i].Mode == DebrisMode.Physics) PhysicsParticleCountInternal--;
            _particles.RemoveAt(i);
            removed++;
        }
        if (removed > 0) InvalidateRadialIndex();
    }

    /// <summary>List compaction removing every particle with
    /// <see cref="DebrisParticle.Consumed"/> set (design record §9.5 step
    /// 3), order-preserving. Task 4 implements this in isolation — nothing
    /// calls it yet; the stepping tasks (9–10) wire the actual hit path
    /// that sets the flag mid-substep and decide exactly when in the chunk
    /// this runs.</summary>
    internal void RemoveConsumedInternal()
    {
        int write = 0;
        for (int read = 0; read < _particles.Count; read++)
        {
            DebrisParticle particle = _particles[read];
            if (particle.Consumed)
            {
                if (particle.Mode == DebrisMode.Physics) PhysicsParticleCountInternal--;
                continue;
            }
            _particles[write++] = particle;
        }
        if (write == _particles.Count) return;
        _particles.RemoveRange(write, _particles.Count - write);
        InvalidateRadialIndex();
    }

    /// <summary>Explicit maintenance at a settled simulation boundary. A
    /// PHYSICS particle has no authoritative conic, so its entire field is
    /// left conservative until all survivors are on rails. Empty fields
    /// remain inert and retain their serialized bounds.</summary>
    internal bool RebuildRailsBandInternal()
    {
        if (_particles.Count == 0 || PhysicsParticleCountInternal != 0) return false;
        double min = double.PositiveInfinity, max = 0, inclination = 0;
        foreach (DebrisParticle particle in _particles)
        {
            // Also inspect mode: never trust a stale count to shrink a hull.
            if (particle.Mode != DebrisMode.Rails || particle.Consumed) return false;
            min = Math.Min(min, particle.CachedPeriapsisRadius);
            max = Math.Max(max, Math.Min(particle.CachedApoapsisRadius, Parent.SoiRadius));
            inclination = Math.Max(inclination, particle.Orbit.Inclination);
        }
        // Open conics wholly outside a parent's SOI can produce min > max.
        // Retain the old hull in that case; do not install an invalid save.
        if (!double.IsFinite(min) || !double.IsFinite(max) || min > max) return false;
        if (min == MinRadius && max == MaxRadius && inclination == MaxInclination) return false;
        MinRadius = min;
        MaxRadius = max;
        MaxInclination = inclination;
        return true;
    }

    // ---- broadphase mutators (Phase 13b Task 9, design record §9.4) -------
    //
    // The two orbit-writing paths and the one promotion path, wrapped here so
    // the band, the sorted index and the PHYSICS count are updated in lockstep
    // with the particle itself. SimulationModeController calls all three;
    // BodyStateController's mu cascade calls RewriteRailsOrbitInternal.

    /// <summary>Bubble promotion: hands <paramref name="state"/> — the rails
    /// evaluation the broadphase just performed — to the particle and counts
    /// it. The particle's <see cref="DebrisParticle.Orbit"/> is left alone (it
    /// is the state it will come home to if nothing perturbs it), so neither
    /// the band nor the index moves.</summary>
    internal void PromoteParticleInternal(DebrisParticle particle, in OrbitalState state)
    {
        particle.PromoteToPhysicsInternal(state);
        PhysicsParticleCountInternal++;
    }

    /// <summary>Bubble demotion: rails elements freshly derived from the
    /// particle's exit state, plus the bookkeeping that rewrite implies. The
    /// elements can be anything the integration produced — that is exactly why
    /// the band has to absorb them.</summary>
    internal void DemoteParticleInternal(DebrisParticle particle, in OrbitalElements elements)
    {
        particle.DemoteToRailsInternal(elements);
        PhysicsParticleCountInternal--;
        AbsorbIntoBand(particle);
    }

    /// <summary>Same-mode orbit rewrite for a particle that is ALREADY on
    /// rails — <see cref="BodyStateController.SetMass"/>'s μ cascade. Identical
    /// derived-state consequences as a demotion (the orbit changed), minus the
    /// mode change and the count, because nothing about the mode moved.</summary>
    internal void RewriteRailsOrbitInternal(
        DebrisParticle particle, in OrbitalElements elements)
    {
        particle.DemoteToRailsInternal(elements);
        AbsorbIntoBand(particle);
    }

    /// <summary>Widens this field's band to cover <paramref name="particle"/>'s
    /// freshly recomputed interval and drops the sorted index, which was keyed
    /// on the old one. See <see cref="MaxRadius"/> for the SOI cap's
    /// justification.</summary>
    private void AbsorbIntoBand(DebrisParticle particle)
    {
        double periapsis = particle.CachedPeriapsisRadius;
        if (periapsis < MinRadius) MinRadius = periapsis;
        double apoapsis = Math.Min(particle.CachedApoapsisRadius, Parent.SoiRadius);
        if (apoapsis > MaxRadius) MaxRadius = apoapsis;
        double inclination = particle.Orbit.Inclination;
        if (inclination > MaxInclination) MaxInclination = inclination;
        // A no-op today (nothing mutates RadiusMeters), absorbed here anyway so
        // the hull stays sound the moment Task 11 gives the radius a setter —
        // this is the one place every live-particle mutation already funnels
        // through. See MaxParticleRadiusInternal's remarks.
        if (particle.RadiusMeters > MaxParticleRadiusInternal)
            MaxParticleRadiusInternal = particle.RadiusMeters;
        InvalidateRadialIndex();
    }

    /// <summary>
    /// Appends the INDEX (into <see cref="Particles"/>) of every particle
    /// whose cached radial interval overlaps
    /// [<paramref name="lowRadius"/>, <paramref name="highRadius"/>] to
    /// <paramref name="destination"/> — design record §9.4's filter 2, as a
    /// range scan over the periapsis-sorted index rather than a linear pass.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Overlap is <c>periapsis ≤ high &amp;&amp; low ≤ apoapsis</c>. Sorting by
    /// periapsis bounds that from both sides. Let <c>first</c> be the first
    /// sorted position with <c>periapsis ≥ low</c> and <c>last</c> the first
    /// with <c>periapsis &gt; high</c> (two binary searches). Then:
    /// </para>
    /// <list type="bullet">
    /// <item>positions in <c>[first, last)</c> have their periapsis INSIDE the
    /// window, so they overlap unconditionally — emitted with no per-particle
    /// test at all;</item>
    /// <item>positions in <c>[0, first)</c> have <c>periapsis &lt; low ≤ high</c>,
    /// so they overlap iff their apoapsis reaches <c>low</c> — one comparison
    /// each, and the only part of the population that is ever touched
    /// individually;</item>
    /// <item>positions at or past <c>last</c> have <c>periapsis &gt; high</c>
    /// and cannot overlap — never touched.</item>
    /// </list>
    /// <para>
    /// Results come out in sorted-index order, NOT particle order; the caller
    /// sorts, because it merges the scans of several vessels anyway.
    /// </para>
    /// </remarks>
    internal void CollectRadialCandidatesInternal(
        double lowRadius, double highRadius, List<int> destination)
    {
        // Written as !(low <= high) so a NaN bound scans nothing rather than
        // reaching the binary searches with an unordered comparison.
        if (_particles.Count == 0 || !(lowRadius <= highRadius)) return;
        EnsureRadialIndex();
        double[] keys = _periapsisKeys!;
        int[] order = _periapsisOrder!;
        int first = LowerBound(keys, lowRadius);
        int last = UpperBound(keys, highRadius);
        for (int i = first; i < last; i++)
            destination.Add(order[i]);
        for (int i = 0; i < first; i++)
            if (_particles[order[i]].CachedApoapsisRadius >= lowRadius)
                destination.Add(order[i]);
    }

    private void InvalidateRadialIndex()
    {
        _periapsisOrder = null;
        _periapsisKeys = null;
    }

    private void EnsureRadialIndex()
    {
        if (_periapsisOrder is not null) return;
        int count = _particles.Count;
        var order = new int[count];
        for (int i = 0; i < count; i++) order[i] = i;
        // Ties broken by list position (== ascending DebrisParticle.Id) so the
        // order is a STRICT total order: Array.Sort is introsort and is not
        // stable, and a ring of near-identical particles ties constantly.
        // Without the tiebreak the index — and therefore promotion order —
        // would depend on the sort's internal pivot choices (Invariant 6).
        Array.Sort(order, (a, b) =>
        {
            int byPeriapsis = _particles[a].CachedPeriapsisRadius.CompareTo(
                _particles[b].CachedPeriapsisRadius);
            return byPeriapsis != 0 ? byPeriapsis : a.CompareTo(b);
        });
        var keys = new double[count];
        for (int i = 0; i < count; i++)
            keys[i] = _particles[order[i]].CachedPeriapsisRadius;
        _periapsisOrder = order;
        _periapsisKeys = keys;
    }

    /// <summary>First position holding a key ≥ <paramref name="value"/>.</summary>
    private static int LowerBound(double[] keys, double value)
    {
        int low = 0, high = keys.Length;
        while (low < high)
        {
            int mid = low + ((high - low) >> 1);
            if (keys[mid] < value) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    /// <summary>First position holding a key &gt; <paramref name="value"/>.</summary>
    private static int UpperBound(double[] keys, double value)
    {
        int low = 0, high = keys.Length;
        while (low < high)
        {
            int mid = low + ((high - low) >> 1);
            if (keys[mid] <= value) low = mid + 1;
            else high = mid;
        }
        return low;
    }
}

/// <summary>
/// Spawn request for one <see cref="DebrisField"/> (design record addendum
/// §5.2, verbatim). Consumed only by
/// <see cref="BodyStateController.SpawnFieldInternal"/> — public spawn
/// arrives via Task 6's <c>BodyTransaction.SpawnDebris</c> (design record
/// B8).
/// </summary>
/// <param name="Parent">Must be a member of the spawning controller's
/// <see cref="StarSystem"/>.</param>
/// <param name="Seed">Explicit in 13b; master-seed-derived substreams
/// arrive with 13d's authored events (design record §0.4).</param>
/// <param name="ParticleCount">Must be &gt; 0.</param>
/// <param name="TotalMassKg">Finite and &gt; 0; divided evenly across
/// <paramref name="ParticleCount"/> (uniform — conservation correction
/// happens in Task 5's disruption planner, not in this spawn).</param>
/// <param name="MinPeriapsis">Meters. Finite, &gt; 0, and &lt;
/// <paramref name="MaxApoapsis"/>.</param>
/// <param name="MaxApoapsis">Meters. Finite, and must stay under
/// <paramref name="Parent"/>'s <see cref="CelestialBody.SoiRadius"/> — a
/// field beyond the SOI is authoring nonsense.</param>
/// <param name="MaxInclination">Radians, in [0, π].</param>
/// <param name="MeanParticleRadius">Meters. Finite and &gt; 0; becomes every
/// particle's <see cref="DebrisParticle.RadiusMeters"/> in 13b (uniform —
/// per-particle size distributions are speculative, Invariant 10).</param>
/// <param name="DragArea">Square meters. Finite and ≥ 0.</param>
/// <param name="Scattered">Spread so thin, along the whole way round a star, that nobody has to look out for it: flying through it holds up no clock.</param>
public readonly record struct DebrisFieldSpec(
    CelestialBody Parent, ulong Seed, int ParticleCount,
    double TotalMassKg, double MinPeriapsis, double MaxApoapsis,
    double MaxInclination, double MeanParticleRadius, double DragArea, bool Scattered = false);
