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

    /// <summary>SOI parent this particle orbits (RAILS) or is integrated
    /// relative to (PHYSICS). Reparenting across an SOI boundary is design
    /// record §9.6 — not reachable yet; nothing mutates this in Task 4.</summary>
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
    /// size distributions are speculative, Invariant 10) and untouched by
    /// <see cref="AblateInternal"/>: shrinking it proportionally to mass is
    /// Task 11's policy to define, not this type's.</summary>
    public double RadiusMeters { get; private set; }

    /// <summary>Square meters — drag reference area for Task 11's
    /// atmospheric ablation model. Uniform per field (the spawn spec's
    /// <see cref="DebrisFieldSpec.DragArea"/>, verbatim).</summary>
    public double DragArea { get; private set; }

    /// <summary>
    /// True once a hit consumes this particle (design record §9.5 step 3) —
    /// the flag half of "consumed particles are removed from their field's
    /// list at a deterministic point" (Task 4 brief). Removal itself is
    /// <see cref="DebrisField.RemoveConsumedInternal"/>, a separate step: a
    /// stepping task may need to read a just-consumed particle (impact
    /// point, mass) before it disappears from the list, so marking and
    /// removing are deliberately not the same call. Nothing sets this flag
    /// in Task 4 — the stepping tasks (9–10) are the first callers of
    /// <see cref="MarkConsumedInternal"/>.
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
    }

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
    internal void DemoteToRailsInternal(in OrbitalElements elements)
    {
        Mode = DebrisMode.Rails;
        Orbit = elements;
    }

    /// <summary>Atmospheric mass loss (design record §9.6, Task 11). SETS
    /// MASS ONLY — <see cref="RadiusMeters"/> does not shrink here. Whether
    /// and how the radius tracks mass^(1/3) is Task 11's policy to decide
    /// and document; this stays a dumb setter so that decision has exactly
    /// one place to live.</summary>
    internal void AblateInternal(double newMassKg) => MassKg = newMassKg;

    /// <summary>Marks a hit consumed (design record §9.5 step 3). Does NOT
    /// remove the particle from its field — see <see cref="Consumed"/>'s
    /// doc comment for why removal is a deliberately separate, later
    /// step.</summary>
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
/// Nothing does so yet — Task 4 only ever spawns particles once and never
/// mutates an existing one's <see cref="DebrisParticle.Orbit"/> outside
/// spawn's own constructor call.
/// </para>
/// </remarks>
public sealed class DebrisField
{
    private readonly List<DebrisParticle> _particles;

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
        foreach (DebrisParticle particle in _particles)
        {
            OrbitalElements orbit = particle.Orbit;
            if (orbit.PeriapsisRadius < minRadius) minRadius = orbit.PeriapsisRadius;
            if (orbit.ApoapsisRadius > maxRadius) maxRadius = orbit.ApoapsisRadius;
            if (orbit.Inclination > maxInclination) maxInclination = orbit.Inclination;
        }
        MinRadius = minRadius;
        MaxRadius = maxRadius;
        MaxInclination = maxInclination;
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

    /// <summary>Minimum periapsis over the population this field was
    /// SPAWNED with, meters — the broadphase band's inner edge. See the
    /// type's remarks for why this is fixed at construction, not
    /// recomputed.</summary>
    public double MinRadius { get; }

    /// <summary>Maximum apoapsis over the population this field was spawned
    /// with, meters — the broadphase band's outer edge.</summary>
    public double MaxRadius { get; }

    /// <summary>Maximum inclination over the population this field was
    /// spawned with, radians.</summary>
    public double MaxInclination { get; }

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
    internal void RemoveParticleByIdInternal(int id) => _particles.RemoveAll(p => p.Id == id);

    /// <summary>List compaction removing every particle with
    /// <see cref="DebrisParticle.Consumed"/> set (design record §9.5 step
    /// 3), order-preserving. Task 4 implements this in isolation — nothing
    /// calls it yet; the stepping tasks (9–10) wire the actual hit path
    /// that sets the flag mid-substep and decide exactly when in the chunk
    /// this runs.</summary>
    internal void RemoveConsumedInternal() => _particles.RemoveAll(p => p.Consumed);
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
public readonly record struct DebrisFieldSpec(
    CelestialBody Parent, ulong Seed, int ParticleCount,
    double TotalMassKg, double MinPeriapsis, double MaxApoapsis,
    double MaxInclination, double MeanParticleRadius, double DragArea);
