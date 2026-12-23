using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// A body to be created by a transaction (design record §8.1, addendum
/// §5.1): parent, μ, radius and the parent-relative state vectors it starts
/// from. Elements are DERIVED from <paramref name="ParentRelativeState"/> at
/// the commit tick under <paramref name="Parent"/>'s μ — state vectors are
/// the invariant, elements are derived (§5.2), so a fragment is authored the
/// way it physically exists rather than as pre-baked Kepler elements.
/// </summary>
/// <param name="Name">Unique within the system, and not already taken by
/// another body (including one staged earlier in the same transaction).</param>
/// <param name="Parent">Must be a member of the committing controller's
/// <see cref="StarSystem"/> — a body added by the SAME transaction cannot be
/// a parent (it is not a member yet; refused eagerly).</param>
/// <param name="GravitationalParameter">μ, m³/s². Finite and &gt; 0.</param>
/// <param name="Radius">Meters. Finite and &gt; 0.</param>
/// <param name="ParentRelativeState">Position and velocity relative to
/// <paramref name="Parent"/>, at the commit tick.</param>
/// <param name="Atmosphere">Optional; validated eagerly by
/// <see cref="CelestialBody"/>'s own constructor.</param>
/// <param name="Rotation">Optional analytic spin.</param>
public readonly record struct BodySpec(
    string Name, CelestialBody Parent, double GravitationalParameter,
    double Radius, OrbitalState ParentRelativeState,
    AtmosphereModel? Atmosphere = null, BodyRotation? Rotation = null);

/// <summary>
/// Reported once per body a commit removes from the system (design record
/// §8.2 step 9, addendum B15) — after every structural change is applied, in
/// PRE-ORDER of the pre-transaction hierarchy. The engine reports; whether a
/// destroyed world is a catastrophe or a plot point is game-side (§2).
/// </summary>
/// <param name="Body">The removed body. Still a live OBJECT — its own
/// <see cref="CelestialBody.Parent"/> and <see cref="CelestialBody.Orbit"/>
/// are deliberately left intact (that is what lets an orphaned vessel
/// compose its old chain, §12) — but it is no longer reachable from
/// <see cref="StarSystem.Bodies"/>, the name indexer, or its former parent's
/// <see cref="CelestialBody.Children"/>.</param>
/// <param name="FormerParentName">The name of the body it orbited, captured
/// by name for symmetry with <see cref="VesselOrphanedEventArgs"/>.</param>
/// <param name="FinalParentRelativeState">Its parent-relative state at the
/// commit tick — where it was when it stopped existing.</param>
public readonly record struct BodyDestroyedEventArgs(
    CelestialBody Body, string FormerParentName, OrbitalState FinalParentRelativeState);

/// <summary>
/// Reported once per body a commit adds to the system (design record §8.2
/// step 9, addendum B15), in PRE-ORDER of the resulting hierarchy, after
/// every removal event.
/// </summary>
/// <param name="Body">The new body, already wired into the hierarchy and
/// reachable by name.</param>
/// <param name="ParentName">The name of its parent in the RESULT hierarchy —
/// which is not necessarily <see cref="BodySpec.Parent"/>, since §8.3's
/// SOI-membership recompute runs before this fires.</param>
/// <param name="Orbit">The elements derived from the spec's state vectors at
/// the commit tick, under the result parent's μ.</param>
public readonly record struct BodyCreatedEventArgs(
    CelestialBody Body, string ParentName, OrbitalElements Orbit);

/// <summary>
/// An atomic set of structural changes to a <see cref="StarSystem"/>, applied
/// at one exact tick (design record §8.1, addendum §5.1/B8/B9). Obtained from
/// <see cref="BodyStateController.BeginTransaction"/> and handed back to
/// <see cref="BodyStateController.Commit"/>; every method here is STAGING
/// ONLY — nothing in the world moves until the commit, and a refused commit
/// moves nothing at all (acceptance (g)).
/// </summary>
/// <remarks>
/// <para>
/// <b>Structural change exists only inside a transaction (B8).</b> The
/// single-mutation methods on <see cref="BodyStateController"/>
/// (<see cref="BodyStateController.AddCrater"/>,
/// <see cref="BodyStateController.SetAtmosphere"/>,
/// <see cref="BodyStateController.SetMass"/>) remain valid for
/// non-structural edits; add/remove/reparent/debris-spawn exist ONLY here.
/// </para>
/// <para>
/// <b>One-shot.</b> A transaction is consumed by its commit — successful OR
/// refused. Staging on a consumed transaction, and committing one twice, both
/// throw: a refused transaction cannot be amended and retried, because every
/// refusal message describes the transaction AS STAGED and a partially
/// re-staged retry would silently mean something else.
/// </para>
/// <para>
/// <b>Two-phase AddBody (post-ratification decision, flagged).</b> The
/// ratified signature is <c>CelestialBody AddBody(in BodySpec)</c> — it hands
/// back the body object immediately — but <see cref="CelestialBody"/>'s
/// constructor WIRES ITSELF into its parent's child list, so constructing a
/// child at staging time would mutate the live tree before the commit was
/// validated. The resolution: <see cref="AddBody"/> constructs the object
/// through the constructor's ROOT path (parent null, orbit null), which runs
/// every name/μ/radius/atmosphere/rotation check eagerly but attaches
/// nothing, and stores the spec's state vectors alongside it. The commit then
/// wires it (<c>SetParentInternal</c> → <c>SetOrbitInternal</c> →
/// <c>SetSoiRadiusInternal</c> → <c>StarSystem.AddBodyInternal</c>). Between
/// <see cref="AddBody"/> and the commit the returned object is a real,
/// parentless <see cref="CelestialBody"/>: readable, not yet part of any
/// system.
/// </para>
/// <para>
/// <b>SpawnDebris returns void (post-ratification decision, flagged).</b>
/// Spawning is staged like everything else, and cap culling
/// (<see cref="BodyStateController.MaxDebrisParticles"/>) can legitimately
/// leave a spawned field empty — in which case the commit still SUCCEEDS and
/// the field simply is not in <see cref="BodyStateController.DebrisFields"/>.
/// Rather than invent a commit-result record for that, game code reads
/// <see cref="BodyStateController.DebrisFields"/> after the commit returns;
/// fields appear there in staging order.
/// </para>
/// </remarks>
/// <summary>The size, spin and ground of a body.</summary>
/// <param name="NewGround">Whether this is another surface than the body had, so that nothing dug into the old one is left.</param>
internal readonly record struct BodyShape(double Radius, BodyRotation? Rotation, TerrainModel? Terrain, double? SeaLevelAltitude, double PhysicsAltitude, bool NewGround);

public sealed class BodyTransaction
{
    internal readonly record struct AddedBody(CelestialBody Body, BodySpec Spec);
    internal readonly record struct StagedState(CelestialBody Body, OrbitalState State);
    internal readonly record struct StagedMass(CelestialBody Body, double GravitationalParameter);
    internal readonly record struct StagedCrater(CelestialBody Body, Crater Crater);
    internal readonly record struct StagedAtmosphere(
        CelestialBody Body, AtmosphereModel? Atmosphere);

    /// <summary>One staged debris spawn. <see cref="Plan"/> is null for the
    /// seeded-draw path (<see cref="SpawnDebris"/>) and non-null for the
    /// conservation-corrected path (<see cref="SpawnDebrisFromPlan"/>), whose
    /// <see cref="Spec"/> is always <c>Plan.FieldSpec</c>. Both live in ONE
    /// ordered list so field ids follow staging order deterministically.</summary>
    internal readonly record struct StagedShape(CelestialBody Body, BodyShape Shape);
    /// <summary>A moon that goes on round another body, because the one it went round is removed.</summary>
    internal readonly record struct Adoption(CelestialBody Body, CelestialBody NewParent, OrbitalState State);

    internal readonly record struct StagedSpawn(DebrisFieldSpec Spec, DisruptionPlan? Plan);

    private readonly BodyStateController _owner;
    private readonly List<CelestialBody> _removals = [];
    private readonly List<AddedBody> _additions = [];
    private readonly List<StagedState> _states = [];
    private readonly List<StagedMass> _masses = [];
    private readonly List<StagedCrater> _craters = [];
    private readonly List<StagedAtmosphere> _atmospheres = [];
    private readonly List<StagedSpawn> _spawns = [];
    private readonly List<DebrisField> _fieldRemovals = [];
    private readonly List<StagedShape> _shapes = [];
    private readonly List<Adoption> _adoptions = [];
    internal IReadOnlyList<StagedShape> Shapes => _shapes;
    internal IReadOnlyList<Adoption> Adoptions => _adoptions;
    internal IReadOnlyList<DebrisField> FieldRemovals => _fieldRemovals;

    internal BodyTransaction(BodyStateController owner) => _owner = owner;

    internal IReadOnlyList<CelestialBody> Removals => _removals;
    internal IReadOnlyList<AddedBody> Additions => _additions;
    internal IReadOnlyList<StagedState> States => _states;
    internal IReadOnlyList<StagedMass> Masses => _masses;
    internal IReadOnlyList<StagedCrater> Craters => _craters;
    internal IReadOnlyList<StagedAtmosphere> Atmospheres => _atmospheres;
    internal IReadOnlyList<StagedSpawn> Spawns => _spawns;

    internal bool IsConsumed { get; private set; }

    internal bool IsEmpty =>
        _removals.Count == 0 && _additions.Count == 0 && _states.Count == 0 &&
        _masses.Count == 0 && _craters.Count == 0 && _atmospheres.Count == 0 &&
        _spawns.Count == 0 && _fieldRemovals.Count == 0 && _shapes.Count == 0 && _adoptions.Count == 0;

    internal bool IsOwnedBy(BodyStateController controller) => ReferenceEquals(_owner, controller);

    /// <summary>Marks this transaction consumed. Called by
    /// <see cref="BodyStateController.Commit"/> BEFORE it does any work, so a
    /// refusal consumes the transaction exactly as a success does.</summary>
    internal void MarkConsumedInternal() => IsConsumed = true;

    /// <summary>The one refusal shape for a commit: names the violation and
    /// restates the atomicity guarantee, mirroring
    /// <c>BodyStateController.SetMass</c>'s own <c>Refused</c>.</summary>
    internal static InvalidOperationException Refused(string violation, Exception? inner = null) =>
        new($"Commit refused: {violation}. Nothing was changed — no body was added, removed, " +
            "reparented or re-derived, no debris was spawned, no vessel was orphaned, and " +
            "Generation did not move.", inner);

    /// <summary>
    /// Stages the removal of <paramref name="body"/> from the system (design
    /// record §8.1). Every CHILD of <paramref name="body"/> must be staged
    /// for removal in the SAME transaction — the commit refuses otherwise
    /// (there is no reparent-the-orphans-for-me rule; §8.3's membership
    /// recompute moves bodies between SURVIVING parents, it does not adopt
    /// bodies whose parent stopped existing). Vessels are handled: any vessel
    /// parented to a removed body is orphaned by the commit (§12).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="body"/> is not a
    /// member of the committing controller's system, is the root (the origin
    /// of absolute coordinates — Invariant 3 has nothing to compose against
    /// without it), or is already staged for removal.</exception>
    /// <exception cref="InvalidOperationException">This transaction has
    /// already been committed or refused.</exception>
    public void RemoveBody(CelestialBody body)
    {
        RequireOpen();
        _owner.RequireMember(body);
        if (body.Parent is null)
            throw new ArgumentException(
                $"'{body.Name}' is the root of the system and cannot be removed — it is the " +
                "origin absolute coordinates compose against (Invariant 3).", nameof(body));
        foreach (CelestialBody staged in _removals)
            if (ReferenceEquals(staged, body))
                throw new ArgumentException(
                    $"'{body.Name}' is already staged for removal in this transaction.",
                    nameof(body));
        _removals.Add(body);
    }

    /// <summary>
    /// Stages a new body and returns it (design record §8.1; see the type's
    /// remarks for the two-phase construction this signature forces). The
    /// returned object is REAL and fully validated, but parentless and
    /// unregistered until the commit wires it in; its
    /// <see cref="CelestialBody.Orbit"/> and
    /// <see cref="CelestialBody.SoiRadius"/> are only meaningful afterwards.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="spec"/>'s parent is
    /// not a member of the committing controller's system; the name is
    /// already taken (by a live body or one staged earlier here); or any
    /// value fails the <see cref="CelestialBody"/> constructor's own checks
    /// (name, μ, radius, atmosphere/rotation shape) — those run EAGERLY, so a
    /// malformed spec is refused at staging time, not at commit time.</exception>
    /// <exception cref="InvalidOperationException">This transaction has
    /// already been committed or refused.</exception>
    public CelestialBody AddBody(in BodySpec spec)
    {
        RequireOpen();
        _owner.RequireMember(spec.Parent);
        if (spec.Name is not null && _owner.HasBodyNamed(spec.Name))
            throw new ArgumentException(
                $"A body named '{spec.Name}' already exists in this system. (Removing a body " +
                "and re-adding its name in the SAME transaction is not supported.)",
                nameof(spec));
        foreach (AddedBody added in _additions)
            if (string.Equals(added.Body.Name, spec.Name, StringComparison.Ordinal))
                throw new ArgumentException(
                    $"A body named '{spec.Name}' is already staged for addition in this " +
                    "transaction.", nameof(spec));

        // The constructor's ROOT path: every check runs (name, μ, radius,
        // rotation/atmosphere shape, the derived physics altitude), and
        // `parent?._children.Add(this)` is a no-op against a null parent, so
        // NOTHING in the live tree is touched. The parent/orbit XOR check
        // passes because both are null here; the child-shaped checks the
        // constructor would otherwise run (orbit.Validate, orbit-μ-matches-
        // parent) are re-created by the commit, which derives the elements
        // itself and validates the whole RESULT hierarchy.
        var body = new CelestialBody(
            spec.Name, spec.GravitationalParameter, spec.Radius,
            parent: null, orbit: null, spec.Rotation, spec.Atmosphere);
        _additions.Add(new AddedBody(body, spec));
        return body;
    }

    /// <summary>
    /// Stages a new parent-relative state for <paramref name="body"/> (design
    /// record §8.1). Elements are re-derived from it at the commit tick under
    /// the RESULT parent's μ — state vectors are the invariant (§5.2).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="body"/> is not a
    /// member of the committing controller's system, is the root (which has
    /// no parent-relative state), or already has a staged state here.</exception>
    /// <exception cref="InvalidOperationException">This transaction has
    /// already been committed or refused.</exception>
    public void SetState(CelestialBody body, in OrbitalState parentRelative)
    {
        RequireOpen();
        _owner.RequireMember(body);
        if (body.Parent is null)
            throw new ArgumentException(
                $"'{body.Name}' is the root of the system; it has no parent-relative state.",
                nameof(body));
        foreach (StagedState staged in _states)
            if (ReferenceEquals(staged.Body, body))
                throw new ArgumentException(
                    $"'{body.Name}' already has a staged state in this transaction.",
                    nameof(body));
        _states.Add(new StagedState(body, parentRelative));
    }

    /// <summary>
    /// Stages a μ change for <paramref name="body"/>. At commit time this
    /// runs <see cref="BodyStateController.SetMass"/>'s OWN eight-check
    /// refusal predicate, byte-identical messages included, over the RESULT
    /// hierarchy's membership — a child, grandchild or vessel the same
    /// transaction removes or reparents away is not judged against a sphere
    /// recomputed for a relationship the commit dissolves — with the
    /// pre-transaction spheres and μ as its numbers.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="body"/> is not a
    /// member of the committing controller's system, or already has a staged
    /// mass change here.</exception>
    /// <exception cref="InvalidOperationException">This transaction has
    /// already been committed or refused.</exception>
    public void SetMass(CelestialBody body, double gravitationalParameter)
    {
        RequireOpen();
        _owner.RequireMember(body);
        foreach (StagedMass staged in _masses)
            if (ReferenceEquals(staged.Body, body))
                throw new ArgumentException(
                    $"'{body.Name}' already has a staged mass change in this transaction.",
                    nameof(body));
        _masses.Add(new StagedMass(body, gravitationalParameter));
    }

    /// <summary>Stages one impact crater. Bounds are checked at commit time
    /// through <see cref="CraterValidation.FirstViolation"/> — the SAME
    /// predicate <see cref="BodyStateController.AddCrater"/> and
    /// <see cref="SaveGame"/> use (addendum B4/B6). Several craters may be
    /// staged for the same body; they are applied in staging order, which is
    /// the order <see cref="CelestialBody.SurfaceRadiusAt"/> composes
    /// them in.</summary>
    /// <exception cref="ArgumentException"><paramref name="body"/> is not a
    /// member of the committing controller's system.</exception>
    /// <exception cref="InvalidOperationException">This transaction has
    /// already been committed or refused.</exception>
    public void AddCrater(CelestialBody body, in Crater crater)
    {
        RequireOpen();
        _owner.RequireMember(body);
        _craters.Add(new StagedCrater(body, crater));
    }

    /// <summary>Stages an atmosphere replacement (null = strip the air).
    /// Validated at commit time exactly as
    /// <see cref="BodyStateController.SetAtmosphere"/> validates it: the
    /// model's own shape, then the constructor's body-shape checks through
    /// <c>ValidateAtmosphereCandidateInternal</c>.</summary>
    /// <exception cref="ArgumentException"><paramref name="body"/> is not a
    /// member of the committing controller's system, or already has a staged
    /// atmosphere here.</exception>
    /// <exception cref="InvalidOperationException">This transaction has
    /// already been committed or refused.</exception>
    public void SetAtmosphere(CelestialBody body, AtmosphereModel? atmosphere)
    {
        RequireOpen();
        _owner.RequireMember(body);
        foreach (StagedAtmosphere staged in _atmospheres)
            if (ReferenceEquals(staged.Body, body))
                throw new ArgumentException(
                    $"'{body.Name}' already has a staged atmosphere in this transaction.",
                    nameof(body));
        _atmospheres.Add(new StagedAtmosphere(body, atmosphere));
    }

    /// <summary>Stages removal of an owned debris field. Predictions are
    /// cancelled only when the entire transaction commits successfully.</summary>
    public void RemoveDebrisField(DebrisField field)
    {
        RequireOpen();
        ArgumentNullException.ThrowIfNull(field);
        if (!_owner.DebrisFields.Contains(field))
            throw new ArgumentException("Field is not owned by this controller.", nameof(field));
        if (_fieldRemovals.Contains(field))
            throw new ArgumentException("Field removal is already staged.", nameof(field));
        _fieldRemovals.Add(field);
    }

    /// <summary>
    /// Stages one seeded debris-field spawn (design record §9.2–§9.3). The
    /// population is DRAWN at commit time from
    /// <see cref="DebrisFieldSpec.Seed"/> with uniform per-particle mass; for
    /// a disruption that must conserve mass and angular momentum, use
    /// <see cref="SpawnDebrisFromPlan"/> instead.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="spec"/>'s parent is
    /// not a member of the committing controller's system.</exception>
    /// <exception cref="InvalidOperationException">This transaction has
    /// already been committed or refused.</exception>
    public void SpawnDebris(in DebrisFieldSpec spec)
    {
        RequireOpen();
        _owner.RequireMember(spec.Parent);
        _spawns.Add(new StagedSpawn(spec, null));
    }

    /// <summary>
    /// Stages a debris field built from a <see cref="DisruptionPlan"/> — the
    /// conservation-corrected path (spec pin (h)). POST-RATIFICATION
    /// ADDITION: addendum §5.1 lists only <c>SpawnDebris(spec)</c>, but
    /// <see cref="DisruptionPlanner"/>'s whole point is per-particle masses
    /// that a seeded re-draw would destroy (its plan record says so
    /// explicitly), so the plan must reach the spawn as DATA.
    /// </summary>
    /// <remarks>
    /// <b>Plan-epoch invariant.</b> Every orbit in the plan carries
    /// <see cref="OrbitalElements.EpochSeconds"/> equal to the instant the
    /// plan was solved at, and the masses conserve the target's angular
    /// momentum AT THAT INSTANT. The commit therefore refuses — atomically —
    /// unless the commit tick's <see cref="SimClock.CurrentSeconds"/> equals
    /// that epoch exactly. Silently spawning a stale plan would look like it
    /// worked and quietly violate pin (h).
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> is null.</exception>
    /// <exception cref="ArgumentException">The plan's field parent is not a
    /// member of the committing controller's system.</exception>
    /// <exception cref="InvalidOperationException">This transaction has
    /// already been committed or refused.</exception>
    public void SpawnDebrisFromPlan(DisruptionPlan plan)
    {
        RequireOpen();
        ArgumentNullException.ThrowIfNull(plan);
        _owner.RequireMember(plan.FieldSpec.Parent);
        _spawns.Add(new StagedSpawn(plan.FieldSpec, plan));
    }

    /// <summary>Lets a body be on a way that no body may stay on, because the next thing that happens to it is another window.</summary>
    internal void Loosen(CelestialBody body) { RequireOpen(); _loose.Add(body); }
    internal IReadOnlyList<CelestialBody> Loose => _loose;
    private readonly List<CelestialBody> _loose = [];
    /// <summary>Whether a fault of the resulting system is only that a body on its way through is not on an orbit.</summary>
    internal bool Excuses(ValidationIssue issue) => issue.Rule is "periapsis-below-surface" or "child-outside-soi" or "body-orbit-open" && _loose.Any(b => issue.BodyPath == b.Name || issue.BodyPath.EndsWith("/" + b.Name, StringComparison.Ordinal));

    /// <summary>Whether anything has been staged that decides what becomes of a body.</summary>
    internal bool Touches(CelestialBody body) => _removals.Contains(body) || _states.Any(s => ReferenceEquals(s.Body, body)) || _masses.Any(m => ReferenceEquals(m.Body, body));

    /// <summary>Stages another size, spin or ground.</summary>
    internal void Reshape(CelestialBody body, in BodyShape shape)
    {
        RequireOpen(); _owner.RequireMember(body);
        foreach (StagedShape staged in _shapes) if (ReferenceEquals(staged.Body, body)) throw new ArgumentException($"'{body.Name}' already has a staged shape in this transaction.", nameof(body));
        _shapes.Add(new(body, shape));
    }

    /// <summary>Stages a moon of a body that is removed to go on round another one.</summary>
    internal void Adopt(CelestialBody body, CelestialBody newParent, in OrbitalState state)
    {
        RequireOpen(); _owner.RequireMember(body); _owner.RequireMember(newParent); _adoptions.Add(new(body, newParent, state));
    }

    private void RequireOpen()
    {
        if (IsConsumed)
            throw new InvalidOperationException(
                "This BodyTransaction has already been committed or refused; a transaction is " +
                "one-shot. Call BodyStateController.BeginTransaction() for a new one.");
    }
}

/// <summary>
/// The RESULT hierarchy a <see cref="BodyTransaction"/> would produce,
/// computed WITHOUT touching the live tree (design record §8.2 steps 1–5).
/// This is what makes the commit validate-then-apply rather than
/// apply-then-roll-back: every refusal — conflicting operations, a removed
/// body whose children survive, an un-derivable conic, an SOI-membership
/// cycle, and finally the Phase 11 validator's own verdict on the serialized
/// result — is decided here, before <see cref="BodyStateController.Commit"/>
/// calls its first internal mutator.
/// </summary>
internal sealed class StagedHierarchy
{
    /// <summary>Mirrors <see cref="SimulationModeController.UpdateSoiParent"/>'s
    /// own hop cap: an SOI walk that has not settled in this many hops means
    /// the system definition is suspect, and the commit says so rather than
    /// looping.</summary>
    private const int MaxSoiHops = 16;

    /// <summary>One body in the staged result. <see cref="Body"/> is the REAL
    /// object (live, or the parentless one <see cref="BodyTransaction.AddBody"/>
    /// constructed); every other field is the value that object WOULD have
    /// after the commit.</summary>
    internal sealed class Node(CelestialBody body, bool isNew)
    {
        internal CelestialBody Body { get; } = body;
        internal bool IsNew { get; } = isNew;
        internal Node? Parent { get; set; }
        internal List<Node> Children { get; } = [];
        internal double Mu { get; set; }
        internal OrbitalState State { get; set; }
        internal OrbitalElements? Orbit { get; set; }
        internal double SoiRadius { get; set; }
        internal AtmosphereModel? Atmosphere { get; set; }
        internal bool ParentChanged { get; set; }
        internal BodyShape? Shape { get; set; }
        internal Vec3d AbsolutePosition { get; set; }
        internal Vec3d AbsoluteVelocity { get; set; }
    }

    /// <summary>A body leaving the system, captured at the commit tick for
    /// the removal apply and the <see cref="BodyDestroyedEventArgs"/>.</summary>
    internal readonly record struct RemovedBody(
        CelestialBody Body, string FormerParentName, OrbitalState FinalParentRelativeState);

    // Reference-identity lookups ONLY — never enumerated, so no hash order
    // can reach sim state (Invariant 6). Every ordered walk below comes from
    // _preOrder, the transaction's own staging lists, or a tree walk.
    private readonly Dictionary<CelestialBody, Node> _byBody = [];
    private readonly HashSet<CelestialBody> _removed = [];
    private readonly HashSet<CelestialBody> _statedBodies = [];
    private List<Node> _preOrder = [];
    private readonly List<Node> _added = [];
    private List<Node> _addedInPreOrder = [];
    private readonly List<RemovedBody> _removedInPreOrder = [];
    private Node _root = null!;

    /// <summary>Every surviving body, in RESULT-tree pre-order.</summary>
    internal IReadOnlyList<Node> PreOrder => _preOrder;

    /// <summary>Bodies this transaction adds, in RESULT-tree pre-order —
    /// which is NOT staging order once two additions land under different
    /// parents, and pre-order is what §8.2 step 9 pins the
    /// <see cref="BodyStateController.BodyCreated"/> sequence to.</summary>
    internal IReadOnlyList<Node> Added => _addedInPreOrder;

    /// <summary>Bodies this transaction removes, in PRE-TRANSACTION-tree
    /// pre-order (so the removal apply can walk it BACKWARD and always detach
    /// a body's children before the body itself).</summary>
    internal IReadOnlyList<RemovedBody> Removed => _removedInPreOrder;

    internal Node? Find(CelestialBody body) =>
        _byBody.TryGetValue(body, out Node? node) ? node : null;

    internal bool IsRemoved(CelestialBody body) => _removed.Contains(body);

    /// <summary>Whether a body keeps the parent it has for now, wherever it is: see <see cref="BodyTransaction.Loosen"/>.</summary>
    internal bool IsLoose(CelestialBody body) => _loose.Contains(body);
    private readonly HashSet<CelestialBody> _loose = [];

    /// <summary>Builds the staged result, or throws the refusal that stops
    /// the commit. Nothing here mutates anything.</summary>
    internal static StagedHierarchy Build(
        StarSystem system, BodyTransaction transaction, double timeSeconds)
    {
        var staged = new StagedHierarchy();
        staged.StageRemovals(transaction); staged._loose.UnionWith(transaction.Loose);
        staged.CheckOperationConflicts(transaction);
        if (transaction.Additions.Count > 0 &&
            system.Bodies.Count() - transaction.Removals.Count + transaction.Additions.Count > StarSystem.MaxBodies)
            throw BodyTransaction.Refused(
                $"the system would have more than {StarSystem.MaxBodies} bodies, and could not be loaded again");
        staged.StageStateMarks(transaction);
        staged.StageSurvivors(system, transaction, timeSeconds);
        staged.StageAdditions(transaction);
        staged.DeriveOrbitsAndSpheres(timeSeconds);
        staged.RecomputeSoiMembership(timeSeconds);
        return staged;
    }

    // ---- step 2a: removals ------------------------------------------------

    private void StageRemovals(BodyTransaction transaction)
    {
        foreach (CelestialBody body in transaction.Removals)
            _removed.Add(body);
        // Every child of a removed body must be removed too. §8.3 moves
        // bodies between SURVIVING parents; it never adopts a body whose
        // parent stopped existing, and a body left pointing at a body that
        // is no longer in the system is exactly the "reachable from the tree
        // but not by name" inconsistency StarSystem.RemoveBodyInternal's
        // backstop refuses.
        foreach (CelestialBody body in transaction.Removals)
            foreach (CelestialBody child in body.Children)
                if (!_removed.Contains(child) && !transaction.Adoptions.Any(a => ReferenceEquals(a.Body, child)))
                    throw BodyTransaction.Refused(
                        $"'{body.Name}' is staged for removal but its child '{child.Name}' is " +
                        "not — remove every child in the same transaction (a body cannot be " +
                        "left orbiting a body that no longer exists)");
    }

    // ---- staging-level conflicts ------------------------------------------

    private void CheckOperationConflicts(BodyTransaction transaction)
    {
        // Duplicate ops per body are already refused at staging time; what is
        // left is "you staged an edit to a body you also removed", which is
        // ambiguous rather than merely redundant.
        foreach (BodyTransaction.StagedState staged in transaction.States)
            RefuseIfRemoved(staged.Body, "a state change");
        foreach (BodyTransaction.StagedMass staged in transaction.Masses)
            RefuseIfRemoved(staged.Body, "a mass change");
        foreach (BodyTransaction.StagedCrater staged in transaction.Craters)
            RefuseIfRemoved(staged.Body, "a crater");
        foreach (BodyTransaction.StagedAtmosphere staged in transaction.Atmospheres)
            RefuseIfRemoved(staged.Body, "an atmosphere change");
        foreach (BodyTransaction.StagedShape staged in transaction.Shapes)
            RefuseIfRemoved(staged.Body, "another shape");
        foreach (BodyTransaction.Adoption adoption in transaction.Adoptions)
        { RefuseIfRemoved(adoption.Body, "another parent"); RefuseIfRemoved(adoption.NewParent, $"parenthood of '{adoption.Body.Name}'"); }
        foreach (BodyTransaction.AddedBody added in transaction.Additions)
            RefuseIfRemoved(added.Spec.Parent,
                $"parenthood of the new body '{added.Body.Name}'");
        foreach (BodyTransaction.StagedSpawn spawn in transaction.Spawns)
            RefuseIfRemoved(spawn.Spec.Parent, "a debris field");
    }

    private void RefuseIfRemoved(CelestialBody body, string what)
    {
        if (_removed.Contains(body))
            throw BodyTransaction.Refused(
                $"'{body.Name}' is staged for removal, so {what} on it cannot also be staged " +
                "in the same transaction");
    }

    // ---- step 1 + 2b: capture surviving bodies ----------------------------

    private void StageSurvivors(
        StarSystem system, BodyTransaction transaction, double timeSeconds)
    {
        // Lookup-only maps built from the transaction's ordered lists.
        var masses = new Dictionary<CelestialBody, double>();
        foreach (BodyTransaction.StagedMass staged in transaction.Masses)
            masses[staged.Body] = staged.GravitationalParameter;
        var states = new Dictionary<CelestialBody, OrbitalState>();
        foreach (BodyTransaction.StagedState staged in transaction.States)
            states[staged.Body] = staged.State;
        var atmospheres = new Dictionary<CelestialBody, AtmosphereModel?>();
        foreach (BodyTransaction.StagedAtmosphere staged in transaction.Atmospheres)
            atmospheres[staged.Body] = staged.Atmosphere;

        var shapes = new Dictionary<CelestialBody, BodyShape>(); foreach (BodyTransaction.StagedShape staged in transaction.Shapes) shapes[staged.Body] = staged.Shape;
        var adopted = new HashSet<CelestialBody>(); foreach (BodyTransaction.Adoption adoption in transaction.Adoptions) adopted.Add(adoption.Body);

        if (_removed.Contains(system.Root))
            throw BodyTransaction.Refused($"the root body '{system.Root.Name}' cannot be removed");

        var preOrder = new List<Node>();
        Node Walk(CelestialBody body, Node? parent)
        {
            var node = new Node(body, isNew: false)
            {
                Parent = parent,
                Mu = masses.TryGetValue(body, out double mu) ? mu : body.GravitationalParameter,
                Atmosphere = atmospheres.TryGetValue(body, out AtmosphereModel? air)
                    ? air
                    : body.Atmosphere,
                // §8.2 step 1: ONE clock read for the whole commit, so every
                // captured state below is the same instant BY CONSTRUCTION.
                State = states.TryGetValue(body, out OrbitalState state)
                    ? state
                    : body.ParentRelativeState(timeSeconds),
            };
            _byBody[body] = node;
            preOrder.Add(node);
            parent?.Children.Add(node);
            if (shapes.TryGetValue(body, out BodyShape shape)) node.Shape = shape;
            foreach (CelestialBody child in body.Children)
            {
                if (_removed.Contains(child))
                {
                    CollectRemovedSubtree(child, timeSeconds);
                    continue;
                }
                if (!adopted.Contains(child)) Walk(child, node);
            }
            foreach (BodyTransaction.Adoption adoption in transaction.Adoptions)
                if (ReferenceEquals(adoption.NewParent, body)) { states[adoption.Body] = adoption.State; _statedBodies.Add(adoption.Body); Walk(adoption.Body, node).ParentChanged = true; }
            return node;
        }

        _root = Walk(system.Root, null);
        _preOrder = preOrder;

        // Every staged removal must have been reached by the walk above: a
        // body that is a member of the system but not reachable from the root
        // would be a pre-existing corruption, and a body reached twice is
        // impossible in a tree.
        if (_removedInPreOrder.Count != _removed.Count)
            throw BodyTransaction.Refused(
                $"{_removed.Count} body/bodies are staged for removal but the walk from the " +
                $"system root reached {_removedInPreOrder.Count} of them — a staged removal is " +
                "not reachable from the root, so the hierarchy is not the tree this assumes");
    }

    private void CollectRemovedSubtree(CelestialBody body, double timeSeconds)
    {
        _removedInPreOrder.Add(new RemovedBody(
            body, body.Parent!.Name, body.ParentRelativeState(timeSeconds)));
        // Every child is also staged for removal (StageRemovals proved it),
        // so the whole subtree leaves together, in pre-order.
        foreach (CelestialBody child in body.Children)
            if (_removed.Contains(child)) CollectRemovedSubtree(child, timeSeconds);
    }

    // ---- step 2c: additions ------------------------------------------------

    private void StageAdditions(BodyTransaction transaction)
    {
        foreach (BodyTransaction.AddedBody added in transaction.Additions)
        {
            if (!_byBody.TryGetValue(added.Spec.Parent, out Node? parent))
                throw BodyTransaction.Refused(
                    $"the parent '{added.Spec.Parent.Name}' of the new body " +
                    $"'{added.Body.Name}' is not part of the resulting hierarchy");
            var node = new Node(added.Body, isNew: true)
            {
                Parent = parent,
                Mu = added.Body.GravitationalParameter,
                Atmosphere = added.Body.Atmosphere,
                State = added.Spec.ParentRelativeState,
            };
            parent.Children.Add(node);
            _byBody[added.Body] = node;
            _added.Add(node);
        }
        if (_added.Count > 0)
            RebuildPreOrder();
    }

    // ---- steps 3 + 4: spheres and elements ---------------------------------

    private void DeriveOrbitsAndSpheres(double timeSeconds)
    {
        // Pre-order guarantees a parent is finished before its children, so
        // the μ every child derives under is already the staged one.
        foreach (Node node in _preOrder)
        {
            if (node.Parent is null)
            {
                node.Orbit = null;
                node.SoiRadius = double.PositiveInfinity;
                continue;
            }
            // A body whose parent's μ is unchanged AND whose state was not
            // staged keeps its elements BIT-IDENTICAL: re-deriving them from
            // their own evaluation (state = ToStateVectors(orbit, t), then
            // FromStateVectors back again) would move the last few bits for
            // no reason, and §8.2 step 3 scopes the recompute to bodies whose
            // μ, parent μ or a actually changed. Everything else — new
            // bodies, staged states, a changed parent μ — goes through
            // FromStateVectors under the staged μ (§8.2 step 4).
            bool reDerive = node.IsNew
                || StateWasStaged(node)
                || node.Parent.Mu != node.Body.Parent!.GravitationalParameter;
            node.Orbit = reDerive
                ? Derive(node, node.Parent.Mu, timeSeconds)
                : node.Body.Orbit!.Value;
            node.SoiRadius = CelestialBody.SoiRadiusFor(
                node.Orbit.Value.SemiMajorAxis, node.Orbit.Value.Eccentricity, node.Mu, node.Parent.Mu, node.Parent.Parent is null);
        }
    }

    private bool StateWasStaged(Node node) => _statedBodies.Contains(node.Body);

    private OrbitalElements Derive(Node node, double parentMu, double timeSeconds)
    {
        try
        {
            return OrbitalMechanics.FromStateVectors(
                node.State.Position, node.State.Velocity, parentMu, timeSeconds);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw BodyTransaction.Refused(
                $"'{node.Body.Name}'s state at t = {timeSeconds:R} s has no conic the engine " +
                $"can represent around '{node.Parent!.Body.Name}' ({ex.Message})", ex);
        }
    }

    // ---- step 5: §8.3 body reparenting by SOI membership -------------------

    private void RecomputeSoiMembership(double timeSeconds)
    {
        // ONE frozen snapshot of absolute states, composed up the staged
        // chain in pre-order. Every membership question below is answered
        // against this same snapshot, so the outcome cannot depend on the
        // order bodies are considered in.
        foreach (Node node in _preOrder)
        {
            node.AbsolutePosition = node.Parent is null
                ? Vec3d.Zero
                : node.Parent.AbsolutePosition + node.State.Position;
            node.AbsoluteVelocity = node.Parent is null
                ? Vec3d.Zero
                : node.Parent.AbsoluteVelocity + node.State.Velocity;
        }

        // The vessel predicate (SimulationModeController.UpdateSoiParent),
        // applied to bodies: leave a sphere you are outside of, descend into
        // a sibling sphere you are inside of, repeat until stable. A body's
        // OWN descendants are excluded from the descend scan — "your moon
        // swallowed you" is not a reparent, it is the cycle §8.3 forbids, and
        // proposing it only to refuse it would turn an unrelated commit into
        // a cycle error.
        //
        // ONE PASS, deliberately (Invariant 10). Every proposal is answered
        // against the pre-reparent spheres; a body whose own sphere MOVES as
        // a result is not re-litigated against its descendants in the same
        // commit. That cannot produce a silently broken hierarchy: any
        // descendant left outside its parent's recomputed sphere is the
        // validator's child-outside-soi ERROR on the result, which refuses
        // the whole commit a few lines later.
        var proposals = new List<(Node Node, Node Parent)>(_preOrder.Count);
        foreach (Node node in _preOrder)
        {
            if (node.Parent is null || IsLoose(node.Body)) continue;
            Node settled = ResolveSoiParent(node.Parent, node.AbsolutePosition, exclude: node)
                ?? throw BodyTransaction.Refused(
                    $"the sphere-of-influence walk for '{node.Body.Name}' did not settle in " +
                    $"{MaxSoiHops} hops — the resulting hierarchy's spheres are suspect");
            proposals.Add((node, settled));
        }

        RefuseCycles(proposals);

        bool rewired = false;
        foreach ((Node node, Node parent) in proposals)
        {
            if (ReferenceEquals(parent, node.Parent)) continue;
            node.Parent!.Children.Remove(node);
            parent.Children.Add(node);
            node.Parent = parent;
            node.ParentChanged = true;
            // Physically nothing moved: the body keeps its absolute state and
            // is simply expressed against a different parent (the same
            // composition SimulationModeController.Reparent does for a
            // vessel). Its own descendants are unaffected — their states are
            // relative to a parent that did not move.
            node.State = new OrbitalState(
                node.AbsolutePosition - parent.AbsolutePosition,
                node.AbsoluteVelocity - parent.AbsoluteVelocity);
            node.Orbit = Derive(node, parent.Mu, timeSeconds);
            node.SoiRadius = CelestialBody.SoiRadiusFor(
                node.Orbit.Value.SemiMajorAxis, node.Orbit.Value.Eccentricity, node.Mu, parent.Mu, parent.Parent is null);
            rewired = true;
        }
        if (rewired)
            RebuildPreOrder();
    }

    /// <summary>
    /// THE SOI-membership walk over the staged RESULT hierarchy, in one place:
    /// leave a sphere you are outside of, descend into a child's sphere you are
    /// inside of, repeat until stable — <see cref="SimulationModeController.UpdateSoiParent"/>'s
    /// own predicate, evaluated against the frozen absolute snapshot
    /// <see cref="RecomputeSoiMembership"/> composed.
    /// </summary>
    /// <param name="start">Where the walk begins: a body's staged parent for
    /// §8.3 reparenting, and the nearest SURVIVING ancestor for §12's orphan
    /// resolution.</param>
    /// <param name="absolutePosition">The point whose membership is being
    /// resolved, in the same staged absolute frame as
    /// <see cref="Node.AbsolutePosition"/>.</param>
    /// <param name="exclude">A node (and its whole subtree) that may not be
    /// proposed as the answer — the body being placed, for §8.3, since "your
    /// own moon swallowed you" is the cycle §8.3 forbids rather than a
    /// reparent. Null for a vessel, which owns no subtree.</param>
    /// <returns>The settled node, or null if the walk did not stabilize within
    /// <see cref="MaxSoiHops"/> — the caller decides how to phrase that
    /// refusal.</returns>
    /// <remarks>
    /// Shared by §8.3 (bodies) and <see cref="BodyStateController.Commit"/>'s
    /// §12 orphan resolution (vessels), so the two can never drift: the
    /// commit used to hand an orphan to the nearest surviving ANCESTOR, which
    /// silently skipped a surviving SIBLING whose sphere the vessel was
    /// actually sitting in, contradicting both §12's "find the new SOI parent"
    /// and <see cref="SimulationModeController.OrphanVessel"/>'s own promise of
    /// "the same predicate UpdateSoiParent uses internally" (13b whole-branch
    /// review, finding G). Removed bodies cannot be candidates for free: they
    /// are not in this tree at all.
    /// </remarks>
    internal Node? ResolveSoiParent(Node start, in Vec3d absolutePosition, Node? exclude)
    {
        Node current = start;
        for (int hop = 0; hop < MaxSoiHops; hop++)
        {
            if (current.Parent is not null &&
                (absolutePosition - current.AbsolutePosition).Length > current.SoiRadius)
            {
                current = current.Parent;
                continue;
            }
            Node? descend = null;
            foreach (Node candidate in current.Children)
            {
                if (exclude is not null
                    && (ReferenceEquals(candidate, exclude) || IsDescendantOf(candidate, exclude)))
                    continue;
                if ((absolutePosition - candidate.AbsolutePosition).Length < candidate.SoiRadius)
                {
                    descend = candidate;
                    break;
                }
            }
            if (descend is null) return current;
            current = descend;
        }
        return null;
    }

    private static bool IsDescendantOf(Node candidate, Node ancestor)
    {
        for (Node? walk = candidate.Parent; walk is not null; walk = walk.Parent)
            if (ReferenceEquals(walk, ancestor)) return true;
        return false;
    }

    /// <summary>The §8.3 tree constraint: a proposed parentage that is not a
    /// tree is the spec's <c>nbody-hierarchy-cycle</c> error and fails the
    /// transaction. Checked on the PROPOSAL, before anything is rewired, so
    /// the staged tree stays walkable for the refusal message.</summary>
    private void RefuseCycles(List<(Node Node, Node Parent)> proposals)
    {
        var proposed = new Dictionary<Node, Node>(proposals.Count);
        foreach ((Node node, Node parent) in proposals)
            proposed[node] = parent;

        foreach ((Node node, Node _) in proposals)
        {
            Node walk = node;
            for (int step = 0; step <= proposals.Count; step++)
            {
                if (!proposed.TryGetValue(walk, out Node? next))
                    break;                          // reached the root: fine
                walk = next;
                if (!ReferenceEquals(walk, node)) continue;
                throw BodyTransaction.Refused(
                    $"the sphere-of-influence recompute would put '{node.Body.Name}' inside a " +
                    $"parent chain that returns to itself — nbody-hierarchy-cycle (design " +
                    "record §8.3); the result must remain a tree");
            }
            // A self-loop needs no separate check: it is the one-step case of
            // the walk above (proposed[node] == node returns to node on the
            // first hop and throws there).
        }
    }

    private void RebuildPreOrder()
    {
        var preOrder = new List<Node>(_preOrder.Count + _added.Count);
        void Walk(Node node)
        {
            preOrder.Add(node);
            foreach (Node child in node.Children) Walk(child);
        }
        Walk(_root);
        _preOrder = preOrder;

        if (_added.Count == 0) return;
        var added = new List<Node>(_added.Count);
        foreach (Node node in _preOrder)
            if (node.IsNew) added.Add(node);
        _addedInPreOrder = added;
    }

    /// <summary>Records that <paramref name="body"/>'s state was staged, so
    /// its elements are re-derived even when nothing else about it moved.
    /// Called by <see cref="Build"/>'s capture pass.</summary>
    private void MarkStateStaged(CelestialBody body) => _statedBodies.Add(body);

    // ---- validation input --------------------------------------------------

    /// <summary>The staged result serialized in the system-definition schema,
    /// for <see cref="StarSystem.Validate"/> (design record §8.2 step 7,
    /// addendum B9). Craters are not part of that schema — the validator has
    /// no crater rules — so they are validated separately, through the shared
    /// <see cref="CraterValidation.FirstViolation"/> predicate.</summary>
    internal string ToSystemJson() =>
        JsonSerializer.Serialize(StagedDto(_root), StarSystem.JsonOptions);

    /// <summary>The LIVE hierarchy in the same schema — the shared builder,
    /// so what a test (or a later save path) validates is exactly the shape
    /// the commit validated.</summary>
    internal static string LiveSystemJson(CelestialBody root) =>
        JsonSerializer.Serialize(LiveDto(root), StarSystem.JsonOptions);

    private static StarSystem.BodyDto StagedDto(Node node)
    {
        StarSystem.BodyDto[]? children = null;
        if (node.Children.Count > 0)
        {
            children = new StarSystem.BodyDto[node.Children.Count];
            for (int i = 0; i < children.Length; i++) children[i] = StagedDto(node.Children[i]);
        }
        return Dto(node.Body, node.Mu, node.Orbit, node.Atmosphere, children, node.Shape ?? node.Body.Shape);
    }

    private static StarSystem.BodyDto LiveDto(CelestialBody body)
    {
        StarSystem.BodyDto[]? children = null;
        if (body.Children.Count > 0)
        {
            children = new StarSystem.BodyDto[body.Children.Count];
            for (int i = 0; i < children.Length; i++) children[i] = LiveDto(body.Children[i]);
        }
        return Dto(body, body.GravitationalParameter, body.Orbit, body.Atmosphere, children, body.Shape);
    }

    /// <summary>Everything the validator reads, in the system-definition
    /// schema. The RESOLVED <see cref="CelestialBody.PhysicsAltitude"/> is
    /// always written, the same self-describing choice
    /// <see cref="SaveGame"/> makes; a physical-form atmosphere is written in
    /// the legacy scalar form (its derived profile IS what the body carries),
    /// again exactly as <see cref="SaveGame"/> does.</summary>
    private static StarSystem.BodyDto Dto(
        CelestialBody body, double mu, OrbitalElements? orbit, AtmosphereModel? atmosphere,
        StarSystem.BodyDto[]? children, in BodyShape shape) =>
        new(body.Name, mu, shape.Radius,
            orbit is { } o
                ? new StarSystem.OrbitDto(
                    o.SemiMajorAxis, o.Eccentricity, o.Inclination,
                    o.LongitudeOfAscendingNode, o.ArgumentOfPeriapsis,
                    o.MeanAnomalyAtEpoch, o.EpochSeconds)
                : null,
            shape.Rotation is { } r
                ? new StarSystem.RotationDto(
                    r.SiderealPeriodSeconds, r.AngleAtEpochRadians,
                    [r.SpinAxis.X, r.SpinAxis.Y, r.SpinAxis.Z], r.EpochSeconds)
                : null,
            atmosphere is { } a
                ? new StarSystem.AtmosphereDto(
                    a.SeaLevelDensity, a.ScaleHeight, a.TopAltitude, a.Composition,
                    null, null, null)
                : null,
            shape.Terrain is { } terrain
                ? StarSystem.TerrainDto.From(terrain)
                : null,
            shape.SeaLevelAltitude,
            shape.PhysicsAltitude,
            children);

    /// <summary>Records which bodies carry a staged state, so
    /// <see cref="DeriveOrbitsAndSpheres"/> knows whose elements must be
    /// re-derived even though nothing else about them moved.</summary>
    private void StageStateMarks(BodyTransaction transaction)
    {
        foreach (BodyTransaction.StagedState staged in transaction.States)
            _statedBodies.Add(staged.Body);
    }

    private StagedHierarchy() { }
}
