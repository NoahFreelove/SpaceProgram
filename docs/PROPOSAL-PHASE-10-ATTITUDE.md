# PROPOSAL — Phase 10: attitude dynamics & multi-part mass properties

**Status: ACCEPTED as Phase 10 — interfaces approved by Noah 2026-07-25
("Go"), all eleven decisions ratified as ruled in §13, plus the five
sub-decisions in §14. Implementation follows under the standing delegation.**

The contract's "interface first" rule applies to phases, and Noah chose this
phase from the option that spelled it out; he then asked for the decisions to
be made rather than posed ("make all the decisions you think are reasonable
and echo them to me"), approved the set unchanged, and this document is now
the design record. Numerics land in PRECISION.md §39; the round's decisions
and evidence in docs/REVIEW-QUEUE.md.

One thing changed between the proposal and the ruling, and is corrected in
place below rather than quietly: `CenterOfPressure` is a public settable
property on `Vessel`, not a `SetCenterOfPressure` chokepoint method — it is a
game-supplied aerodynamic property, which is exactly what `DragArea` already
is, and inventing a chokepoint call for it would break that precedent for no
gain.

Written against commit `3a55595`, 421 tests green.

---

## 1. Why this phase exists

Noah (2026-07-25): *"Proper spaceship building simulator would be a next
milestone."* The builder is his — CLAUDE.md reserves parts, staging and
flight UI for the game, and permanently excludes an editor GUI. What the
engine owes him is the physics that makes a builder *mean* something, and
that physics does not exist:

> Vessels are point masses with a commanded thrust direction. There is no
> attitude state, no angular velocity, no inertia tensor, no torque. Where
> you mount an engine cannot change how the craft flies, because the craft
> has no orientation to change.

This phase adds rotation. It does not add parts.

## 2. The engine/game boundary

The engine must never learn what a "part" is. It needs exactly three things
from the game, and gives back one:

| The game supplies | The engine does |
|---|---|
| Aggregate mass properties: mass, body-fixed centre of mass, inertia tensor about that centre | Integrates Euler's equations and quaternion kinematics inside the existing RK4 |
| Thrusters as (body-fixed point, body-fixed direction, newtons) | Sums force, sums torque `Σ (r − com) × F` |
| A body-frame control torque (what RCS and reaction wheels produce) | Adds it to the torque sum |

Composition is offered as a **helper** (`MassProperties.Combine`, parallel-axis
theorem) so every game does not re-derive it, but the engine stores only the
aggregate. Staging, fuel flow, part catalogues, SAS autopilots and the editor
stay on Noah's side of the line, exactly where CLAUDE.md puts them.

## 3. New types in Engine.Core

There is no 3×3 matrix type today. Rather than add a general `Mat3d` whose
surface would be 90% unused (Invariant 10), the phase adds a purpose-built
tensor that makes symmetry structural rather than checked, and that validates
definiteness at the one place it actually matters.

```csharp
namespace Engine.Core;

/// <summary>
/// A symmetric, positive-SEMI-definite inertia tensor in kg·m², expressed in
/// a body-fixed frame about a stated point (by convention the centre of mass).
/// Symmetry is structural — only six components are stored, so an asymmetric
/// tensor is unrepresentable rather than merely rejected.
/// </summary>
/// <remarks>
/// <para>
/// The products of inertia use the NEGATIVE convention, i.e. the matrix is
/// <c>[[Ixx, −Ixy, −Ixz], [−Ixy, Iyy, −Iyz], [−Ixz, −Iyz, Izz]]</c> with
/// <c>Ixy = ∫xy dm</c>. This is the convention of the rigid-body literature;
/// it is stated here because getting it backwards is silent and wrong.
/// </para>
/// <para>
/// SEMI-definite, not definite, and the distinction is load-bearing: a point
/// mass has zero inertia about the axis through it, and so does a rod of
/// point masses about the rod. Those are legitimate COMPOSITION intermediates,
/// so construction admits them. Strict definiteness is required only where the
/// tensor must be inverted — the chokepoint checks it when the game hands over
/// a vessel's aggregate (decision 10).
/// </para>
/// </remarks>
public readonly record struct InertiaTensor
{
    /// <summary>Moment about the body X axis, kg·m².</summary>
    public double Ixx { get; }
    /// <summary>Moment about the body Y axis, kg·m².</summary>
    public double Iyy { get; }
    /// <summary>Moment about the body Z axis, kg·m².</summary>
    public double Izz { get; }
    /// <summary>Product of inertia ∫xy dm, kg·m² (enters the matrix negated).</summary>
    public double Ixy { get; }
    /// <summary>Product of inertia ∫xz dm, kg·m².</summary>
    public double Ixz { get; }
    /// <summary>Product of inertia ∫yz dm, kg·m².</summary>
    public double Iyz { get; }

    /// <summary>The zero tensor — a point mass about its own centre. A valid
    /// composition input; never a valid vessel tensor.</summary>
    public static readonly InertiaTensor Zero;

    /// <summary>True when the tensor can be inverted, i.e. all three leading
    /// principal minors are &gt; 0. What the chokepoint requires of a vessel's
    /// aggregate, and the precondition of <see cref="Solve"/>.</summary>
    public bool IsInvertible { get; }

    /// <summary>A diagonal tensor — the body's principal axes are its frame
    /// axes. The common case for a rocket built along one axis.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Any moment non-finite
    /// or negative.</exception>
    public static InertiaTensor FromPrincipalMoments(double ixx, double iyy, double izz);

    /// <summary>The general symmetric tensor.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Non-finite components, or
    /// a matrix that is not positive-semi-definite.</exception>
    public static InertiaTensor FromComponents(
        double ixx, double iyy, double izz, double ixy, double ixz, double iyz);

    /// <summary>The tensor of a point mass at <paramref name="offset"/> about
    /// the frame origin: m·(|d|²·E − d⊗d). This IS the parallel-axis term.
    /// Always singular about the offset direction — hence semi-definite
    /// construction.</summary>
    public static InertiaTensor PointMass(double massKg, in Vec3d offset);

    /// <summary>I·v — the angular momentum of a body spinning at v.</summary>
    public Vec3d Multiply(in Vec3d v);

    /// <summary>I⁻¹·v, by the closed-form cofactor inverse: branch-free and
    /// pivot-free once entered, so the result is bit-reproducible
    /// (Invariant 6).</summary>
    /// <exception cref="InvalidOperationException">The tensor is singular
    /// (<see cref="IsInvertible"/> false). Unreachable from the integrator:
    /// the chokepoint refuses a singular vessel tensor, so the check never
    /// fires on the hot path — it exists so a direct caller fails loudly
    /// instead of getting infinities.</exception>
    public Vec3d Solve(in Vec3d v);

    /// <summary>Parallel-axis shift: this tensor, taken about the centre of
    /// mass, re-expressed about a point displaced by <paramref name="offset"/>
    /// FROM that centre. Equals <c>this + PointMass(massKg, offset)</c>.</summary>
    public InertiaTensor Shifted(double massKg, in Vec3d offset);

    /// <summary>The same tensor seen from a frame rotated by
    /// <paramref name="rotation"/>: R·I·Rᵀ. This is what lets a part be
    /// mounted at an angle.</summary>
    public InertiaTensor Rotated(in QuatD rotation);

    /// <summary>Componentwise sum. Valid only for tensors about the SAME
    /// point — <see cref="MassProperties.Combine"/> is the safe path.</summary>
    public static InertiaTensor operator +(in InertiaTensor a, in InertiaTensor b);

    /// <summary>Uniform scale, e.g. by a mass ratio.</summary>
    public static InertiaTensor operator *(in InertiaTensor t, double scale);
}

/// <summary>
/// Rigid-body mass properties in a body-fixed frame: total mass, the centre
/// of mass as an offset from the body-frame ORIGIN, and the inertia tensor
/// about that CENTRE OF MASS (not about the origin).
/// </summary>
/// <remarks>
/// <para>
/// This is the composition vehicle between game and engine. The game builds
/// it from its part tree — the engine never sees the tree — and hands the
/// aggregate over through
/// <see cref="Engine.Sim.SimulationModeController.SetMassProperties"/>.
/// </para>
/// <para>
/// A null <see cref="InertiaAboutCom"/> means EXACTLY the zero tensor: all the
/// mass at one point. It is the natural state of a single point-mass part, and
/// it is also what a vessel carries when the game has not given it rotational
/// inertia — the two nulls line up deliberately (decision 8).
/// </para>
/// </remarks>
public readonly record struct MassProperties(
    double MassKg, Vec3d CenterOfMass, InertiaTensor? InertiaAboutCom)
{
    /// <summary>A part with all its mass at one point — no tensor of its own.
    /// Two of these combined DO have inertia: the parallel-axis terms.</summary>
    public static MassProperties PointMass(double massKg, in Vec3d position);

    /// <summary>One part: its mass, where its own centre of mass sits in the
    /// vessel frame, how it is rotated, and its tensor about its own centre
    /// in its own frame (null for a point mass).</summary>
    public static MassProperties Part(
        double massKg, in Vec3d centerOfMass, in QuatD orientation,
        in InertiaTensor? inertiaAboutOwnCom);

    /// <summary>Two parts as one rigid body: masses add, the centre of mass
    /// is the mass-weighted mean, and each tensor is parallel-axis shifted to
    /// the combined centre before summing. The result's tensor is null only
    /// when the composed tensor is exactly zero — i.e. every part is a point
    /// mass and they are all at the same point.</summary>
    public static MassProperties Combine(in MassProperties a, in MassProperties b);

    /// <summary>Fold over many parts, LEFT TO RIGHT in the given order.
    /// Floating-point summation is order-dependent, so a game that wants
    /// bit-identical results across runs must keep a stable part order
    /// (Invariant 6) — the engine does not sort for it.</summary>
    public static MassProperties Combine(ReadOnlySpan<MassProperties> parts);

    /// <summary>Throws when mass is non-finite or ≤ 0, or the centre of mass
    /// is non-finite. Does NOT require an invertible tensor — that is a
    /// vessel-level requirement, checked at the chokepoint.</summary>
    public void Validate();
}
```

`QuatD` gains the two operators RK4 needs and does not have — additive, and
the type's existing Hamilton convention is unchanged:

```csharp
/// <summary>Componentwise sum. Not a rotation composition — this exists for
/// integrators, which take linear combinations of quaternion DERIVATIVES.</summary>
public static QuatD operator +(in QuatD a, in QuatD b);

/// <summary>Componentwise scale, same rationale as operator +.</summary>
public static QuatD operator *(in QuatD q, double scale);
```

**Placement.** `InertiaTensor` and `MassProperties` go in Engine.Core: they
are pure math with no simulation concepts, which is exactly what Core is for,
and it keeps Engine.Sim about propagation. The alternative — both in
Engine.Sim next to `Vessel` — is decision 11.

## 4. New types in Engine.Sim

```csharp
namespace Engine.Sim;

/// <summary>
/// A vessel's rotational state: orientation of the body frame in the parent's
/// INERTIAL frame, and angular velocity in the BODY frame (which is the frame
/// Euler's equations want, and the frame the inertia tensor is constant in).
/// Mirrors <see cref="OrbitalState"/> for translation.
/// </summary>
public readonly record struct AttitudeState(QuatD Orientation, Vec3d AngularVelocityBody)
{
    /// <summary>Angular velocity in the parent's inertial frame — what a UI
    /// wants. q·ω_body.</summary>
    public Vec3d AngularVelocityWorld => Orientation.Rotate(AngularVelocityBody);

    /// <summary>Not rotating, body frame aligned with the parent frame.</summary>
    public static readonly AttitudeState Identity;
}

/// <summary>
/// One force application point, body-fixed. The engine's entire notion of an
/// engine: no fuel, no ignition, no gimbal — the game moves
/// <see cref="Throttle"/> and, if it wants gimballing, re-mounts the thruster
/// through the chokepoint.
/// </summary>
/// <param name="Position">Mount point in the body frame, meters, measured
/// from the body-frame ORIGIN (not from the centre of mass — the arm is
/// computed against the live centre of mass, which moves as tanks drain).</param>
/// <param name="Direction">Unit direction of the FORCE ON THE VESSEL in the
/// body frame (i.e. where the nozzle points, negated). Must be unit length.</param>
/// <param name="MaxThrustNewtons">Thrust at full throttle, N, ≥ 0.</param>
/// <param name="ExhaustVelocity">Effective vₑ for THIS thruster, m/s, &gt; 0.
/// Per-thruster because RCS and a main engine differ by 3× in Isp and a single
/// vessel-wide vₑ would silently mis-bill propellant (decision 5).</param>
/// <param name="Throttle">Commanded throttle in [0, 1]. Set through
/// <see cref="Vessel.SetThrottle"/>, not by rebuilding the mount.</param>
public readonly record struct Thruster(
    Vec3d Position, Vec3d Direction, double MaxThrustNewtons,
    double ExhaustVelocity, double Throttle)
{
    /// <summary>Current force magnitude, N: MaxThrustNewtons × Throttle.</summary>
    public double ThrustNewtons => MaxThrustNewtons * Throttle;

    /// <summary>Throws on non-unit direction (1e-9 tolerance, same rule as
    /// <see cref="BodyRotation.Validate"/>), non-finite or negative thrust,
    /// non-positive vₑ, or throttle outside [0, 1].</summary>
    public void Validate();
}
```

## 5. Additions to `Vessel`

Every mutator stays `internal` (Invariant 7 — handoff trap 1); the only new
*public* mutation is the per-tick throttle command, which is the same kind of
thing `ThrustNewtons` already is.

```csharp
public sealed class Vessel
{
    /// <summary>Body-fixed offset from the body-frame origin to the centre of
    /// mass, meters. Default <see cref="Vec3d.Zero"/> — a point mass whose
    /// origin IS its centre. Set only through the chokepoint.</summary>
    public Vec3d CenterOfMass { get; }

    /// <summary>Inertia tensor about <see cref="CenterOfMass"/>, body frame,
    /// or NULL when the game has not given this vessel rotational inertia.
    /// Null is the default and means ATTITUDE IS NOT SIMULATED: orientation is
    /// constant, angular velocity is zero, and the integrator's rotational
    /// branch is never entered — which is why every pre-Phase-10 vessel keeps
    /// bit-identical behaviour by construction, not merely by test
    /// (decision 8).</summary>
    public InertiaTensor? Inertia { get; }

    /// <summary>Mounted thrusters, in mount order. Empty by default; the
    /// legacy <see cref="ThrustNewtons"/> / <see cref="ThrustDirection"/> pair
    /// and a non-empty thruster list are MUTUALLY EXCLUSIVE (decision 2).</summary>
    public IReadOnlyList<Thruster> Thrusters { get; }

    /// <summary>Commanded body-frame control torque, N·m — what RCS and
    /// reaction wheels produce. The engine applies it as given and does NOT
    /// cap it: authority limits are game policy, the same ratified stance as
    /// propellant accounting (decision 4). Validated finite.</summary>
    public Vec3d ControlTorque { get; set; }

    /// <summary>Body-fixed centre of pressure, or null (the default) to apply
    /// drag at the centre of mass exactly as Phase 7 does today. When set,
    /// drag acts at this point and its offset from the centre of mass produces
    /// aerodynamic torque — this is what makes a capsule fly retrograde and a
    /// nose-heavy rocket flip (decision 3). Public and settable like
    /// <see cref="DragArea"/>, which is the same kind of game-supplied
    /// aerodynamic property; validated finite.</summary>
    public Vec3d? CenterOfPressure { get; set; }

    /// <summary>Total commanded thrust, N, across BOTH paths — the legacy
    /// scalar or the sum over throttled thrusters. Round 7's automatic
    /// switching triggers read this, not <see cref="ThrustNewtons"/>, so a
    /// vessel burning on thrusters still implies PHYSICS and still blocks the
    /// automatic return to rails (handoff trap 3).</summary>
    public double CommandedThrustNewtons { get; }

    /// <summary>Per-tick throttle command for mounted thruster
    /// <paramref name="index"/>, clamped domain [0, 1] (validated, not
    /// silently clamped). Public like <see cref="ThrustNewtons"/>: it is a
    /// command, not a state mutation.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Index out of range, or
    /// throttle non-finite or outside [0, 1].</exception>
    public void SetThrottle(int index, double throttle);

    /// <summary>
    /// Attitude at a given time, with the same mode semantics as
    /// <see cref="ParentRelativeState"/>. RAILS: frozen — orientation is
    /// constant and angular velocity is the value preserved from the last
    /// physics tick (decision 6). LANDED: analytic — the body-fixed
    /// orientation carried by the parent's spin, angular velocity = the
    /// parent's ω, exactly as position is carried at ω × r (decision 7).
    /// PHYSICS: the integrated state at the current tick;
    /// <paramref name="timeSeconds"/> is ignored, use
    /// <see cref="InterpolatedAttitude"/> for rendering.
    /// </summary>
    public AttitudeState ParentRelativeAttitude(double timeSeconds);

    /// <summary>Render-side helper: orientation slerped between the previous
    /// and current tick, angular velocity lerped. Pairs with
    /// <see cref="InterpolatedPhysicsPosition"/>.</summary>
    public AttitudeState InterpolatedAttitude(double alpha);
}
```

**The centre-of-mass trap, stated once, loudly.** `PhysicsPosition` is — and
always was — the position of the vessel's **centre of mass**. For a point mass
those coincide, so nothing changes numerically and Invariant 9 is untouched;
but with a `CenterOfMass` offset the render transform is no longer the sim
position. The body-frame origin sits at

```
originWorld = comWorld − q·CenterOfMass
```

and that subtraction is the game's to make when it builds its
`WorldTransform`. Changing the centre of mass therefore moves the *model*
relative to the trajectory, never the trajectory relative to the world.

## 6. Additions to the chokepoint

```csharp
public sealed class SimulationModeController
{
    /// <summary>Sets mass, centre of mass and inertia tensor together, plus
    /// optionally vₑ — the Phase 8 primitive widened to the full rigid body
    /// (handoff trap 2: this path, not a second one). Any mode, tick-boundary,
    /// policy-free: increases are allowed, propellant accounting stays
    /// game-side. The existing (massKg, exhaustVelocity) overload keeps its
    /// exact signature and leaves centre of mass and tensor untouched.</summary>
    /// <remarks>THIS is where semi-definite becomes definite: a non-null
    /// tensor must be invertible, and a degenerate one (a rod of point masses,
    /// which has no inertia about the rod) is refused by name rather than
    /// producing infinite angular acceleration later. A null tensor is
    /// accepted and means the vessel does not rotate.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">Invalid mass properties
    /// or exhaust velocity.</exception>
    /// <exception cref="InvalidOperationException">A non-null tensor that is
    /// singular, or clearing the tensor on a vessel that is currently
    /// rotating or has thrusters mounted.</exception>
    public void SetMassProperties(
        Vessel vessel, in MassProperties properties, double? exhaustVelocity = null);

    /// <summary>Sets orientation and body-frame angular velocity outright —
    /// scenario setup, and the only way a game can point a craft somewhere
    /// without torquing it there. The orientation is normalized on entry;
    /// a non-unit input is accepted rather than rejected because it is a
    /// composition artefact, not a mistake.</summary>
    /// <exception cref="InvalidOperationException">The vessel has no inertia
    /// tensor and a non-zero angular velocity was requested — a body with no
    /// rotational inertia cannot spin (decision 8).</exception>
    public void SetAttitude(Vessel vessel, in QuatD orientation, in Vec3d angularVelocityBody);

    /// <summary>Mounts (or replaces) the vessel's thrusters. A build-time act,
    /// like mass properties — per-tick throttling is
    /// <see cref="Vessel.SetThrottle"/>. Passing an empty list restores the
    /// legacy single-vector thrust path.</summary>
    /// <exception cref="InvalidOperationException">The vessel's legacy
    /// <see cref="Vessel.ThrustNewtons"/> is non-zero (decision 2), or a
    /// non-empty list is mounted on a vessel with no inertia tensor.</exception>
    public void SetThrusters(Vessel vessel, IReadOnlyList<Thruster> thrusters);

    /// <summary>Phase 8 separation, plus the debris's rigid properties. When
    /// <paramref name="debrisProperties"/> is null the debris is a point mass
    /// with no attitude, exactly as today. The debris inherits the source's
    /// ORIENTATION and ANGULAR VELOCITY (both halves of a rigid body do); the
    /// linear split is unchanged and still momentum-conserving.</summary>
    public Vessel Separate(
        Vessel source, string debrisName, double debrisMassKg,
        in Vec3d relativeSeparationVelocity,
        double debrisDragArea = 0.0, double debrisExhaustVelocity = 3000.0,
        MassProperties? debrisProperties = null);
}
```

Deliberately NOT modelled at separation: the ω × r velocity difference between
the two new centres of mass. The ratified Phase 8 stance is that the halves
are coincident at the split tick and the caller's Δv separates them; adding a
rotational velocity split would contradict a coincident position. Documented,
not silently dropped.

## 7. The dynamics

Body-frame angular velocity with a body-frame tensor gives Euler's equations
in standard form, with the tensor constant unless the game changes it:

```
ω̇ = I⁻¹ · (τ − ω × (I·ω))          τ, ω in the body frame
q̇ = ½ · q ⊗ (ω, 0)                 Hamilton convention, body-frame ω
```

Per RK4 stage, with `com = CenterOfMass`:

```
F_body = Σᵢ throttleᵢ · maxTᵢ · dirᵢ
F_world = q · F_body                          (legacy path: thrustDir · T, unrotated)
a       = −μ·r/|r|³  +  F_world/m  +  a_drag
τ_body  = Σᵢ (posᵢ − com) × (throttleᵢ · maxTᵢ · dirᵢ)
        + ControlTorque
        + (cop − com) × (q⁻¹ · F_drag_world)  (only when CenterOfPressure is set)
ṁ       = −Σᵢ (throttleᵢ · maxTᵢ) / vₑᵢ
```

Gravity acts at the centre of mass and produces no torque — the uniform-field
assumption. Gravity-gradient torque is out of scope (it is ~10⁻⁷ of RCS
authority for a 10 m vessel in LEO).

All of it goes into the EXISTING RK4 alongside position/velocity/mass, so one
integrator advances the whole state, determinism is unchanged, and there is no
second timestep to reason about. The quaternion is renormalized once per
completed step (not per stage).

### Integrator surface

`PhysicsState` is a positional record constructed at ~20 sites across the
tests; growing it would break every one of them for no gain, and it is
completed-phase API (Invariant 9). It stays exactly as it is. The rotational
path is a new overload:

```csharp
/// <summary>Position/velocity/mass PLUS orientation and body-frame angular
/// velocity — the full rigid state.</summary>
public readonly record struct RigidState(
    PhysicsState Linear, QuatD Orientation, Vec3d AngularVelocityBody);

/// <summary>Everything rotation needs about the vessel for one step, held
/// constant across it (commands change only at tick boundaries —
/// determinism). A ref struct so the thruster span costs no allocation on
/// the per-substep path.</summary>
public readonly ref struct RigidProperties
{
    public InertiaTensor Inertia { get; init; }
    public Vec3d CenterOfMass { get; init; }
    public ReadOnlySpan<Thruster> Thrusters { get; init; }
    public Vec3d ControlTorque { get; init; }
    public Vec3d? CenterOfPressure { get; init; }
}

/// <summary>One RK4 step of the full rigid body. The linear derivative is
/// computed by the same expressions in the same order as the Phase 4/7
/// overloads, so a vessel with no thrusters, no control torque and no centre
/// of pressure integrates BIT-IDENTICALLY to
/// <see cref="Step(in PhysicsState, double, in Vec3d, double, double, in DragEnvironment?, double)"/>
/// — pinned by acceptance (h), not merely asserted here.</summary>
public static RigidState Step(
    in RigidState state, double mu, in RigidProperties body,
    in Vec3d thrustDirection, double thrustNewtons, double exhaustVelocity,
    in DragEnvironment? drag, double dtSeconds);
```

`SimulationModeController.StepBy` grows the staged tuple by two fields
(orientation, angular velocity). The `staged`/`landedAtTick`/`exitAtTick`
block's invariant — commit only whole chunks, mutate nothing until every
vessel's integration succeeds — is preserved; attitude accumulates in the same
locals and commits at the same point (handoff trap 4).

## 8. Attitude across the mode chokepoint

| Transition | Orientation | Angular velocity |
|---|---|---|
| RAILS → PHYSICS | carried through unchanged | carried through unchanged |
| PHYSICS → RAILS | frozen at the switch tick | frozen at the switch tick |
| PHYSICS → LANDED (touchdown) | converted to body-fixed, like position | becomes the parent's ω (co-rotating) |
| LANDED → PHYSICS (takeoff) | body-fixed orientation carried into the inertial frame | inherits the parent's ω, as position inherits ω × r |
| SOI reparent | unchanged — both parents' frames are the same non-rotating inertial frame | unchanged |

Rails is analytic, and torque-free rotation of an asymmetric body is not; so on
rails orientation is **frozen**, and that is stated out loud rather than
pretending the engine tumbles a rails vessel correctly. Angular velocity is
preserved as a value so a vessel that goes rails spinning comes back spinning.
Round 7's engine-initiated transitions happen without a keypress, so both
sides of every row above are well defined with no player involvement.

LANDED co-rotation is the one place the engine rotates a vessel outside
PHYSICS, and it is analytic and exact at any warp — a rocket on the pad turns
with the planet, which is the attitude analogue of the ratified ω × r rule.

**Warp.** Attitude advances only in PHYSICS, already capped at 100×
(PRECISION §30). Substep length is unchanged, so accuracy per sim-second stays
warp-independent. Nothing new.

## 9. Save schema v5 → v6

New per-vessel fields: orientation, body-frame angular velocity, centre of
mass, inertia tensor (six components, nullable), centre of pressure
(nullable), control torque, and the thruster array (mount + throttle). All of
them affect propagation, so all of them are saved — a reload that propagated
differently would break Invariant 6. v5 is rejected without migration, the
standing rule since v1→v2 (no shipped saves exist).

## 10. Acceptance criteria

Headless-numeric and test-pinned, in the Phase 7/8 style.

- **(a) Torque-free symmetric body.** ω is constant to FP64 rounding and the
  orientation advances at exactly ω — checked against the closed-form
  axis-angle solution.
- **(b) Torque-free ASYMMETRIC body.** ‖I·ω‖ (angular momentum magnitude — a
  rotation invariant, so no frame composition needed) and rotational energy
  ½ ω·(I·ω) conserved to a threshold measured and recorded in PRECISION §39
  over a documented interval; and the intermediate-axis (Dzhanibekov) flip
  reproduced with its period matched against an offline stdlib-Python RK4
  reference in `tools/` — the classic discriminator that catches a wrong Euler
  equation. No SciPy on this machine; generator committed, provenance named in
  the test comment.
- **(c) Mass composition.** Two point masses on a rod match the hand-computed
  `diag(0, 2md², 2md²)` exactly — including the zero about the rod axis, and
  including the chokepoint refusing that degenerate body as a vessel tensor;
  parallel-axis and the rotated-part case pinned against the same offline
  reference; `Combine` is order-stable for a fixed part order.
- **(d) Torque geometry.** Thrust through the centre of mass produces
  `Vec3d.Zero` torque bit-exactly (the arm is exactly zero, so the cross
  product is exactly zero); thrust offset by a known arm produces exactly
  `Vec3d.Cross(arm, force)`, bit-identical.
- **(e) Mass-property changes.** A `SetMassProperties` call at a tick boundary
  changes the following step's rotational response and nothing before it; the
  engine never scales the tensor implicitly during depletion (decision 1) and
  a test pins that a burn leaves `Inertia` untouched.
- **(f) Determinism and saves.** A scripted attitude scenario is bit-identical
  across two headless runs, and save→load→save is byte-identical with a
  spinning physics vessel, a frozen rails vessel and a landed vessel
  (schema v6).
- **(g) Quaternion norm.** |‖q‖ − 1| stays below a documented tolerance over
  an hour of simulated time at dt = 0.02.
- **(h) No regression, structurally.** All 421 existing tests stay green, and
  a vessel with no tensor, no thrusters, no control torque and no centre of
  pressure integrates BIT-IDENTICALLY through the new overload — pinned by
  comparing the two `Step` paths tick by tick.
- **(i) Round-7 interaction.** A vessel burning on thrusters (legacy thrust
  zero) still forces RAILS → PHYSICS at the thrust tick and still blocks the
  automatic return to rails.
- **(j) LANDED attitude.** Bit-exact through 1e6× warp and through save/load;
  takeoff inherits the parent's ω; the orientation tracks the parent's spin
  analytically.
- **(k) Aerodynamic torque** *(only if decision 3 is accepted).* A body with
  its centre of pressure BEHIND the centre of mass, released at an angle of
  attack in atmosphere, converges toward retrograde; ahead of it, diverges.
  The oscillation is undamped by construction — see decision 3.

## 11. Demo.Phase10

A vessel in a 400 km orbit with a main engine mounted off-axis and four RCS
blocks. Keys command body-frame torque; the ImGui pane shows the quaternion,
its norm, ω in both frames, ‖L‖ and rotational energy live, and the current
centre of mass. Firing the offset main engine visibly torques the craft, and
re-mounting it on-axis (a key) stops that — the phase's whole point in one
keypress. A second scenario spins an asymmetric body about its intermediate
axis and lets the Dzhanibekov flip run. If decision 3 lands, a third drops a
capsule with an offset centre of pressure into Terra's atmosphere and it
weathervanes to retrograde on its own.

Rendering is free: `WorldTransform` already carries a `QuatD Rotation`, and
round 4's glTF loader already puts a real mesh on screen.

## 12. Out of scope — permanently, or until asked

Part trees and attachment graphs; docking and joints; any multi-body
constraint solver; SAS/autopilot controllers (a game builds those on
`ControlTorque`); gimbal actuation models; attitude-dependent drag AREA (see
decision 3); per-part drag or heating; aerodynamic damping derivatives;
gravity-gradient and magnetic torques; flexible bodies; rails-mode rotation.

## 13. Decisions — ALL RATIFIED (Noah, 2026-07-25)

Noah asked for these to be ruled rather than posed, then approved the set
unchanged. Each keeps the reasoning and the cost of the ruling below, because
the cost is what a future session needs to know before changing one. **Flag
before changing any of them.**

1. **Depletion does NOT scale the tensor.** *(RATIFIED.)* Burning from 2000 kg
   to 200 kg leaves `Inertia` exactly as the game last set it, so a rocket that
   sheds 90% of its mass stays 10× too hard to rotate until the game calls
   `SetMassProperties` again. The alternative is to scale I linearly with mass,
   which is exact only if propellant drains uniformly from the whole body — and
   the shift a builder actually wants to feel is the centre of mass walking as
   *one* tank empties, which linear scaling gets wrong (it never moves the
   centre at all). The engine cannot know the shape, so it should not pretend.
   Recomputing per tick is a `MassProperties.Combine` call over a few dozen
   parts — cheap, and it is the same call the builder already makes.
2. **Legacy thrust and thrusters are mutually exclusive, enforced loudly.**
   *(RATIFIED.)* `SetThrusters` throws if legacy thrust is live; setting
   legacy thrust throws if thrusters are mounted. The alternative — thrusters
   silently win — is one less exception but hides a real bug, and this repo
   fails loudly by precedent. Migration for a game is one thruster at the
   centre of mass. Every existing demo and test is untouched either way.
3. **Centre of pressure IN, attitude-dependent drag area OUT.** *(RATIFIED.)* One nullable
   body-fixed vector and one cross-product term buys the single most game-visible consequence of this phase: capsules that fly
   retrograde, rockets that flip when they get nose-heavy. What it does NOT
   buy is drag *magnitude* varying with attitude — `DragArea` stays the scalar
   Cd·A it has been since Phase 7, so a capsule feels the same drag broadside
   as nose-on. That is a stated simplification, not an oversight, and widening
   it later is additive. Also honest: with no damping term, a statically
   stable body oscillates about retrograde forever instead of settling. Real
   air damps it; we do not model that — a game that wants settling adds its own
   rate-damping term through `ControlTorque`.
4. **No engine-side control-torque cap.** *(RATIFIED.)* Reaction-wheel and RCS
   authority is game policy, exactly like the ratified propellant stance; the
   game clamps before setting.
5. **Per-thruster exhaust velocity.** *(RATIFIED.)* RCS and a main engine
   differ ~3× in Isp; one vessel-wide vₑ would mis-bill propellant whenever
   both fire. Costs one double per thruster.
6. **Rails freezes orientation, preserves ω.** *(RATIFIED.)* Honest and cheap;
   the alternative is analytic torque-free rotation, which exists in closed
   form only for the axisymmetric case and would be inconsistent for everything
   else.
7. **LANDED co-rotates analytically; takeoff inherits the parent's ω.**
   *(RATIFIED.)* The attitude analogue of the ratified ω × r rule.
8. **A null inertia tensor means attitude is not simulated.** *(RATIFIED.)*
   This is what makes "no behaviour change for existing vessels" structural
   rather than a test result, and it keeps point-mass vessels first-class.
9. **Names:** `InertiaTensor`, `MassProperties`, `AttitudeState`, `Thruster`,
   `RigidState`, `RigidProperties`, `SetAttitude`, `SetThrusters`,
   `SetThrottle`, `CommandedThrustNewtons` — all stand. Flagged at ruling time
   as the two most likely to draw a later veto: `RigidProperties` (plumbing;
   `VesselRigidBody` was the alternative) and `CommandedThrustNewtons`
   (precise but long).
10. **Semi-definite at construction, definite at the chokepoint; the triangle
    inequality is not enforced.** *(RATIFIED.)* Composition intermediates are
    legitimately singular (a point mass, a rod), so `InertiaTensor` admits
    them and `SetMassProperties` is where invertibility is demanded. A physical
    tensor also satisfies Ixx + Iyy ≥ Izz and its permutations; enforcing that
    would reject deliberately unphysical game tensors and is not needed for the
    solver to be total, so it is documented rather than checked.
11. **`InertiaTensor` and `MassProperties` live in Engine.Core.** *(RATIFIED.)*
    Pure math, no sim concepts. The alternative is Engine.Sim beside `Vessel`.

## 14. Sub-decisions ruled alongside — also RATIFIED

Smaller than §13 and ruled without being posed separately, but recorded
because each is load-bearing somewhere:

- **Body frame: −Z is the nose.** Documentation only — the engine never reads
  it, since thrusters carry their own body-fixed directions. Mirrors the world
  convention in PRECISION §1 so the two never disagree on paper.
- **The quaternion is renormalized once per COMPLETED step**, not per RK4
  stage. Per-stage normalization would distort the derivative estimates it is
  meant to protect.
- **`RigidProperties` is a `readonly ref struct`** holding a
  `ReadOnlySpan<Thruster>` — no allocation on the per-substep path, and no
  hidden mutable state for determinism to trip over.
- **`Separate` does not model the ω × r velocity split** between the two new
  centres of mass. The ratified Phase 8 stance is that the halves are
  coincident at the split tick; a rotational velocity difference would
  contradict a coincident position. Debris inherits orientation and ω.
- **Save v6 rejects v5** without migration — the standing rule since v1→v2.

## 15. What ships

Per the standing rhythm: implementation → acceptance pins → ONE adversarial
review (3 opus finders + high-effort sonnet refuters, worktree-isolated) →
fixes red-first with mutation verification → measured evidence artifact →
REVIEW-QUEUE entry recording every decision → Noah's UAT. Plus PRECISION.md §39 (tensor inverse method, normalization cadence,
measured conservation and norm-drift thresholds, Dzhanibekov reference
provenance) and an ARCHITECTURE-NOTES entry.

---

## 16. Amendments from the adversarial review (2026-07-26) — AWAITING RATIFY-OR-VETO

The review confirmed nine findings (seven distinct defects). Five were closed
without touching a ratified decision. Two changed what a ratified decision
*says*, so they are recorded here rather than applied silently. Both are listed
in the REVIEW-QUEUE entry for ratify-or-veto.

**16.1 — Decision 8 widened: no rotational inertia now means no ATTITUDE, not
just no spin.** As ratified, decision 8 read "a body with no rotational inertia
cannot be spinning." Three code paths then disagreed about the *pose*:
`SetRigidPropertiesInternal` kept it, `EnterPhysics` discarded it, and
`ParentRelativeAttitude` refused to report it in any mode. The disagreement was
observable through the save file — which wrote the raw field — so a PHYSICS
vessel whose tensor had been cleared re-saved differently after a reload,
breaking Phase 5 acceptance (a). Decision 8 now reads: *a vessel with no
inertia tensor has no attitude at all — identity pose, zero spin* — enforced by
a single private `Vessel.Admissible` that every write path routes through.

*The cost, stated plainly:* clearing a tensor now snaps the stored pose to
identity as well as the spin. Nothing can observe the difference through
`ParentRelativeAttitude`, which already reported identity, so this removes
hidden state rather than visible behaviour. The alternative — preserving the
pose and teaching `ParentRelativeAttitude` to report it — would mean a
point-mass vessel has an orientation, which is what decision 8 exists to deny.

**16.2 — `SetAttitude` is honoured on a LANDED vessel.** As shipped it
succeeded and did nothing: it wrote the PHYSICS-side fields, which the LANDED
read path never consults, so a rocket on the pad could not be pointed and
takeoff carried the touchdown pose regardless. Since §7 calls this API "the only
way a game can point a craft somewhere without torquing it there", the fix is to
honour it, not to refuse it. On a LANDED vessel it now converts the requested
parent-relative pose into the body-fixed frame at the current tick — exactly the
conversion touchdown performs — so the repointed craft keeps turning with the
ground and stays exact under any warp.

*The cost, stated plainly:* a non-zero angular velocity is now REFUSED on a
landed vessel (`InvalidOperationException`) rather than accepted and ignored. A
landed vessel's ω is the parent's, analytically; accepting a value that the next
read overwrites is the silent-no-op bug in miniature. A game that wants a
spinning craft takes off first.

**16.3 — `SaveGame.Load` makes the refusals the chokepoint makes.** Not a
decision change: deserialization is an entry path, and Invariant 7 already says
entry paths do not get to bypass the chokepoint's rules. Load now rejects a
vessel that mounts thrusters with no inertia tensor, one that commands both
legacy thrust and mounted thrusters (decision 2), and a thruster that fails
`Thruster.Validate`. Illegal *attitude* on a tensor-less vessel is normalised
instead of refused, matching what the live chokepoint does when it clears a
tensor (16.1).
