# PROPOSAL — Phase 13: planetary events, debris & bounded n-body

Written 2026-08-02. Scope ruled by Noah the same day.

**Status of the veto window: N/A — this document is the architect's own
specification, not a contractor proposal.** Sections 0 and 1 are RULED
and carry explicit authority to override prior decisions. Sections 3
onward are the intended design; the contractor may propose changes to
implementation detail but not to the rulings in §0, §1, or §22 without
asking.

*Ratified 2026-08-02, in-session, architect confirmed: the §0.5
amendment text is copied into CLAUDE.md verbatim. The §0.1 decision box
was struck by architect ruling the same day — see the amendment note in
§0.1.*

> **Contractor: read this section before anything else.**
> This document deliberately conflicts with several standing items in
> CLAUDE.md, including one permanent out-of-scope item. Those conflicts
> are intentional and authorized in §0. You are instructed **not** to
> stop-and-flag on the specific items enumerated there. You *are* still
> instructed to stop-and-flag on anything not enumerated. When §0 is
> ratified into CLAUDE.md, the amendment text in §0.5 is copied there
> verbatim.

---

## 0. Architect's amendment to CLAUDE.md — RULED

CLAUDE.md states that its invariants "override anything else, including
later prompts," and instructs the contractor to stop and flag rather than
comply silently. This section is the architect exercising the amendment
power that implies. Each item below is an explicit, scoped override.

### 0.1 Scope amendment — modding surface

CLAUDE.md's permanent out-of-scope list contains:

> - Scripting language or plugin system

**This is amended, narrowly.** The following is now IN scope:

- **Declarative event definitions in JSON**, loaded alongside
  `system.json`, using a **fixed, engine-defined vocabulary** of
  triggers, predicates, and effects (§14).
- A JSON file may name bodies, numbers, and vocabulary keywords. It may
  not express control flow, arithmetic, variable binding, or user-defined
  functions.

The following remains **permanently out of scope** and the amendment does
not touch it:

- Any embedded interpreter (Lua, JS, Python, Roslyn scripting).
- Loading user assemblies, plugin DLLs, or reflection over user types.
- A predicate *expression language* — no nesting, no boolean composition
  beyond an implicit AND across a fixed predicate list, no operators the
  author writes.

The distinguishing test the contractor should apply: **if implementing a
new modder capability requires writing a parser for anything other than
JSON, stop and flag.** The vocabulary grows by adding named keywords to a
table, never by adding grammar.

*Amendment 2026-08-02 (architect ruling, in-session): the decision box
that stood here was struck. Noah intends to revisit predicate
expressiveness before 13d's design begins; until that discussion
happens, the out-of-scope list above stands as written and no
expression grammar is authorized.*

### 0.2 Invariant amendments

| # | Invariant | Status |
|---|-----------|--------|
| 1 | Doubles for the world; no `float` in Engine.Sim | **REAFFIRMED, unchanged.** See §0.3. |
| 2 | Camera-relative rendering | Unchanged. |
| 3 | Parent-relative state storage | **AMENDED** — see below. |
| 4 | Reversed-Z depth | Unchanged. |
| 5 | Time never naively accumulated | Unchanged. |
| 6 | Deterministic, headless simulation | **REAFFIRMED AND STRENGTHENED.** See §0.4. |
| 7 | Two simulation modes, one chokepoint | **EXTENDED** — see below. |
| 8 | SI units | Unchanged. |
| 9 | Public API stability | **AMENDED** — `CelestialBody`'s immutability may be broken; see §5. |
| 10 | No speculative features | Unchanged — every sub-phase in §18 ships a demo. |
| 11 | Every phase ships demo + tests + PRECISION entry | Unchanged. |

**Invariant 3 — amended.** Bodies and debris promoted into an integrated
n-body window store **root-frame absolute state** for the duration of the
window, because an integrated body has no meaningful parent. Every such
object is in exactly one regime at any tick, the regime is part of the
object's state, it is serialized, and the transition in both directions
goes through the chokepoint in §5. Objects on rails are unchanged: still
parent-relative, still composed on demand.

**Invariant 7 — extended.** There is now a second chokepoint.
`SimulationModeController` remains the sole mutator of vessel state.
`BodyStateController` (§5) becomes the sole mutator of celestial-body and
debris state. The two are separate types with a defined call direction:
`BodyStateController` may call into `SimulationModeController` (a body
event can reparent a vessel); the reverse is forbidden. No cycles.

*Amendment 2026-08-03 (architect-approved, 13b addendum B7): "sole
mutator of debris state" reads "sole PUBLIC mutator" — per-substep
debris integration and hit consumption delegate to
`SimulationModeController` through internal mutators, mirroring how
`Vessel`'s internal mutators are SMC-only. Required to honor §9.4–§9.5's
per-RK4-substep cadence without SMC ever calling BSC; no cycle exists.*

**Invariant 9 — amended.** `CelestialBody`'s get-only properties may
become `private set` with internal mutators. This is a completed-phase
API change, explicitly approved, and the *only* one authorized. Every
other completed-phase interface still requires asking.

### 0.3 On precision — RULED, do not revisit

The question of using fp32 (or fp16) for "distant" or "less important"
event physics was raised and is **refused**. Recorded here so it is not
re-litigated:

- The speedup is ~1.2–2× at best and only via hand-written SIMD; scalar
  fp32 and fp64 have identical throughput on x86-64. At ~20 bodies the
  working set is in L1, so narrower types buy no bandwidth.
- `System.Half` has no arithmetic hardware path in mainstream x86 and its
  max finite value is 65504 — it cannot represent 100 km, let alone
  10¹¹ m. It is slower *and* out of range.
- The error lands backwards. Gravity needs `r_i - r_j`, a difference of
  large nearby numbers; fp32 ULP at 10¹¹ m is ~6 km. And distant means
  high warp means the *most* substeps, so fp32 would apply the worst
  precision where the most error accumulates.
- Invariant 1's audit is `grep float src/Engine.Sim` returning nothing.
  One legitimate `float` in Sim and the audit stops being a test.

**The precision-vs-cost dial is step size and block timesteps (§7.4),
not datatype width.** fp32 is correct and expected on the far side of
`CameraRelative`, for cosmetic dust only (§9.7).

### 0.4 On determinism — RULED, strengthened

The simulation stays **bit-deterministic**. Chaotic and unpredictable is
not the same as non-reproducible, and the distinction is load-bearing:
byte-identical saves, the bugs-become-tests workflow, and every
acceptance pin in the repo depend on replay.

All randomness comes from an explicit seeded stream:

- One `ulong` master seed per save, stored in the save file.
- Per-event substreams derived deterministically as
  `SplitMix64(masterSeed ^ eventId ^ tick)` — an event's randomness never
  depends on how many other events fired first.
- No `System.Random` without an explicit seed. No `Guid.NewGuid`, no
  wall-clock, no unordered dictionary iteration feeding sim state.
- Parallelism, if introduced, must produce identical results to the
  serial path or not be introduced.

### 0.5 Amendment text for CLAUDE.md

When ratified, append to CLAUDE.md verbatim:

```
## Amendment 2026-08-02 — Phase 13 (planetary events)

- Out-of-scope "Scripting language or plugin system" is narrowed:
  declarative JSON event definitions over a fixed engine-defined
  vocabulary are IN scope. Embedded interpreters, plugin assemblies,
  and author-written expressions remain permanently OUT.
- Invariant 3 carves out root-frame storage for objects inside an
  n-body window (design record: docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md §0.2).
- Invariant 7 gains a second chokepoint, BodyStateController, for
  celestial-body and debris state. Call direction is one-way:
  BodyStateController -> SimulationModeController.
- Invariant 9 is amended once, for CelestialBody's immutability only.
- Invariant 1 is REAFFIRMED: no float in Engine.Sim, no fp32/fp16
  physics anywhere in the sim, at any distance. See §0.3.
- Invariant 6 is REAFFIRMED and strengthened: all randomness from a
  saved seed stream. See §0.4.
```

---

## 1. What we are building — scope ruling

Three **staged set pieces**, authored deliberately, watched from a
vessel. Not an emergent sandbox.

1. **Impact** — an asteroid strikes a planet. Crater, atmospheric
   change, debris thrown up, possibly a new moon or ring.
2. **Disruption** — a moon or planet breaks apart, from an impact or
   from an authored event. Fragments shear into a ring over a few
   orbits; large fragments may become bodies.
3. **Intruder** — a new massive body (a black hole, a rogue planet)
   appears or arrives and perturbs the system.

The player's existing verbs — build a vessel, launch, orbit, transfer,
land — all keep working during and after these. That is the whole point:
the drama is the *background* to normal play, not a separate mode.

**Explicitly NOT in scope, by architect ruling:**

- Emergent multi-body chaos. Thirty simultaneous collisions is not a
  supported configuration and the engine may refuse it (§7.5 caps).
- Permanent whole-system n-body. Windows only (§7.1). If a modder wants
  permanent n-body it must be opted into explicitly with a documented
  warp ceiling (§7.6) — and that is deferred, not built this phase.
- General relativity. Newtonian everywhere, including near black holes
  (§11).
- Debris–debris collision (§9.4). Debris hits vessels and bodies only.
- Real accretion simulation. Moon formation is resolved analytically
  (§10).

---

## 2. The engine/game boundary

Unchanged in character from Phase 7 and 8: **the engine reports physics,
the game decides consequences.**

The engine owns: mass, momentum, angular momentum, geometry, impact
speeds, heat flux, orbital resolution, and the debris population.

The game owns: whether a vessel is destroyed by a debris strike, whether
a crew dies, whether a landed base survives its planet losing its
atmosphere, what a "kill" looks like. The engine raises events with the
numbers attached and never applies a destruction rule.

One deliberate exception, because it is physics rather than policy: on a
debris–vessel hit the engine **does** apply the momentum and angular
impulse (§9.5). It does not remove the vessel.

---

## 3. The event lifecycle

Every planetary event is three acts. This shape is non-negotiable — it is
what makes chaotic content testable.

```
  TRIGGER            WINDOW                    RESOLUTION        RAILS
  (exact tick)       (integrated, warp-        (exact tick,      (analytic,
                      clamped, chaotic,         atomic, the       full warp
                      thrown away)              ONLY authoritative restored)
                                                output)
     |                   |                          |               |
     v                   v                          v               v
  schedule ---------> promote bodies ---------> transaction ---> demote to rails
  via SimEvent        to root frame            on StarSystem      re-derive elements
  Scheduler           adaptive stepping        (§8)               invalidate caches
```

**Only the resolution transaction is authoritative.** Everything that
happens inside the window is spectacle. This means:

- The window's numerical detail can change between engine versions
  without breaking saves, as long as the transaction is pinned.
- Tests pin the transaction (masses, elements, debris count, seed), not
  the intermediate trajectories.
- A save taken *mid-window* stores the full integrated state and is
  exact; a save taken after resolution stores only rails state and is
  small.

Precedent: this is the same move the engine already made in Phase 4
(rails↔physics) and Phase 7 (rails forbidden in atmosphere, force-switch
at an exact tick, warp re-clamped after events fire mid-`Advance`). The
contractor should read `SimulationModeController.Advance` before
designing the window driver, and mirror its structure.

---

## 4. What already exists that this builds on

Do not rebuild these. Named here so the contractor reuses them:

| Need | Existing machinery |
|------|--------------------|
| Impactor flying in | `Vessel` in PHYSICS mode — RK4, drag, mass |
| Entry heating | `AtmospherePhysics` heat-flux proxy, peak tracking (§29) |
| Impact detection | Touchdown against `CelestialBody.SurfaceRadiusAt` |
| Exact-tick events | `SimEventScheduler` (Phase 5), split-at-event `Advance` |
| Close-approach prediction | `TrajectoryPredictor` scan+bisect |
| Elements ↔ state | `OrbitalMechanics.To/FromStateVectors` |
| Mode transitions | `SimulationModeController` (Invariant 7) |
| Warp clamping | `MaxPhysicsWarpFactor`, `ClampWarp`, `PhysicsChunkTicks` |
| Terrain as one function | `SurfaceRadiusAt` / `TerrainModel.HeightAt` (§33) |
| LOD by distance | `LodSphereGeometry` error metric + hysteresis |
| Author validation | `StarSystemValidator` + rule ids (Phase 11) |
| Save versioning | `SaveGame`, currently schema v4 |

An asteroid on a collision course **is a `Vessel` with a large mass and
no thrusters.** You can fly one into Terra today and get a correctly
integrated entry with peak-q readouts. Phase 13a's job is only the other
half: what the impact does to the planet.

---

## 5. Mutable bodies — the `BodyStateController` chokepoint

### 5.1 The change

`CelestialBody`'s properties become `private set` with `internal`
mutators, exactly as `Vessel` did in Phase 4. `BodyStateController` is
the only public path.

```csharp
namespace Engine.Sim;

/// <summary>Invariant 7's second chokepoint: the ONLY mutator of
/// celestial-body and debris state. Owns the system generation counter
/// (§13) and the resolution transaction (§8).</summary>
public sealed class BodyStateController
{
    public BodyStateController(StarSystem system, SimClock clock,
                               SimulationModeController vessels, ulong masterSeed);

    /// <summary>Monotonic; bumped by every mutation. Derived caches key
    /// on this (§13).</summary>
    public long Generation { get; }

    // --- Tier 1: property mutation, orbit untouched (§6) ---
    public void AddCrater(CelestialBody body, in Crater crater);
    public void SetAtmosphere(CelestialBody body, AtmosphereModel? atmosphere);

    // --- Mass, and the cascade it forces (§8.2) ---
    public void SetMass(CelestialBody body, double gravitationalParameter);

    // --- Structural (§8) ---
    public BodyTransaction BeginTransaction();
    public void Commit(BodyTransaction transaction);

    // --- n-body window (§7) ---
    public NBodyWindow PromoteToNBody(IReadOnlyList<CelestialBody> bodies,
                                      NBodyWindowOptions options);
    public void ResolveWindow(NBodyWindow window);

    // --- Events the game listens to ---
    public event Action<BodyImpactEventArgs>? BodyImpact;
    public event Action<BodyDestroyedEventArgs>? BodyDestroyed;
    public event Action<BodyCreatedEventArgs>? BodyCreated;
    public event Action<VesselOrphanedEventArgs>? VesselOrphaned;
}
```

### 5.2 The μ cascade — the landmine, and its fix

`OrbitalElements` carries the parent's μ, and `CelestialBody`'s
constructor throws if a child's orbit μ does not match its parent's. So
**changing a body's mass invalidates every child's elements by
construction.**

That is physically correct — the children's orbits genuinely change — but
it means "mass changed" is never a local edit. It is a subtree rebuild.
The recipe, which the contractor must use everywhere mass changes:

> **State vectors are the invariant; elements are derived.**
>
> 1. Capture every affected child's parent-relative position and velocity
>    at the transaction tick (physically continuous through the event).
> 2. Apply the new μ.
> 3. Re-derive each child's elements with `FromStateVectors` under the
>    new μ.
> 4. Recompute `SoiRadius` for every affected body and check for
>    reparenting (§8.3).

`SoiRadius` becomes a computed property or is recomputed on generation
bump — it may no longer be a constructor-time readonly.

---

## 6. Tier 1 — craters, and why they are the cheapest win

Phase 9b ruled that ONE function is the surface everywhere: rendering,
touchdown, and future pad logic all read `SurfaceRadiusAt` (§33). That
makes an impact crater **a term added to a height function**, not a mesh
edit.

```csharp
/// <summary>An analytic crater term composed onto a body's height
/// function. Deterministic and pure; the drawn ground and the physics
/// ground read the same composition by construction.</summary>
public readonly record struct Crater(
    Vec3d BodyFixedDirection,   // unit, center of the crater
    double RadiusMeters,        // rim-to-rim / 2, along the surface
    double DepthMeters,         // floor below the undisturbed datum
    double RimHeightMeters);    // raised rim above the datum
```

`CelestialBody` gains an ordered `IReadOnlyList<Crater> Craters`, and:

```
HeightAt(dir) = TerrainModel.HeightAt(dir) + Σ CraterProfile(craters[i], dir)
```

The profile is a smooth radial function of the angle between `dir` and
the crater center — a depressed bowl with a raised rim, going exactly to
zero at `RadiusMeters` so composition is local and order-independent
outside overlap. Inside overlap, order matters and the list order is the
composition order; that ordering is part of the save.

Why this is the best-value item in the phase:

- **Free LOD.** The existing `LodSphereGeometry` error metric already
  scales detail by distance. A crater is just more height variation.
- **Free consistency.** Cannot desync render from physics; there is only
  one function.
- **Trivially serializable.** A list of four-double records.
- **Cheap invalidation.** Bump `Generation`, rebuild the affected LOD
  patches only (the crater has a bounded angular extent — the patches it
  touches are computable).

Cost control: a hard cap on craters per body (`MaxCratersPerBody`,
default 64), because `HeightAt` is called per LOD vertex and per
touchdown test. Beyond the cap, the oldest craters are **baked** — no,
they are not; baking would need a mutable heightfield and that breaks the
pure-function property. Beyond the cap, the smallest crater is dropped,
deterministically. Document this in PRECISION.

---

## 7. The n-body window

### 7.1 Scope, not warp, is the knob

The intuition that n-body forces low warp is only half right. Direct-sum
gravity over ~20 bodies is 190 pairs, roughly 5 µs per substep in C#
doubles. Against a 20 ms frame, allocating 2 ms gives ~10,000 substeps
per wall second. Warp *W* needs `W / h` substeps per wall second, so:

```
W_max ≈ 10,000 × h
```

At h = 60 s that is warp 600,000. **N-body over planets is not
CPU-bound.** It is bound by how small `h` must be, and `h` is set by the
shortest dynamical timescale *in the integrated set*.

So the mode toggle is not "restrict warp during events." It is **which
bodies are promoted**, and the warp ceiling falls out:

| Promoted set | Typical `h` | Warp ceiling |
|---|---|---|
| Two planets on intercept, moons left on rails | minutes | ~1e6 |
| A planet's subtree including a close moon | tens of seconds | 1e4–1e5 |
| Contact, disruption, dense debris | < 1 s | ~1× |

The third row is a feature. With adaptive stepping, **time naturally
slows as the collision closes and speeds back up as debris disperses.**
That is the cinematic pacing you would otherwise hand-author. Do not
fight it; surface it in the UI as "the sim is dense here."

### 7.2 Integrator — RULED

**Windows use adaptive RK4 with embedded error control (RKF45 or
equivalent), not a symplectic integrator.**

The reasoning, which the contractor should not silently overturn:
symplectic integrators exist to bound energy drift over *thousands to
millions* of orbital periods. Phase 13 windows are short — minutes to a
few hundred days of sim time, tens of orbits at most. Over that span an
adaptive RK4 with a tight tolerance has negligible drift, and it reuses
the integrator competence already in `PhysicsIntegrator`.

A symplectic (leapfrog / WHFast-class) integrator becomes required only
if permanent n-body is ever authorized (§7.6). Deferred, explicitly.

Error control: step accepted when the embedded estimate is below
`AbsTol + RelTol·|state|`, with `RelTol` default 1e-10. Step-size
selection must be **deterministic** — the same fixed doubling/halving
ladder, never a floating-point-derived continuous factor, so replays are
bit-identical.

### 7.3 Vessels during a window

Vessels mostly come along for free, which is the pleasant surprise.
Invariant 3 says a vessel composes absolute state from its parent. If the
parent's absolute position comes from an integrator table instead of a
Kepler evaluation, **the vessel does not care.**

The one genuine seam is `SoiRadius`, computed from semi-major axis, and
`a` is undefined for an integrated body. During a window, SOI radius for
a promoted body is computed from the **instantaneous Hill radius**:

```
r_Hill ≈ d · (μ / (3·μ_dominant))^(1/3)
```

where `d` is the current separation from the dominant attractor. This is
an approximation and differs from the Laplace value used on rails, which
means **a vessel can be reparented on window entry and reparented back on
exit.** That must be smooth and it must be tested (§19c). Document the
discontinuity in PRECISION.

### 7.4 Block timesteps

The distance-based cost knob, and the correct answer to "can we do less
work for far-away things."

Each integrated object gets its own timestep quantized to a power of two
of the base step. A tight colliding pair steps every tick; a distant
promoted planet steps every 256. Power-of-two quantization means
everything re-synchronizes at regular boundaries, so **determinism
survives intact** — which a continuous per-object step size would not
guarantee.

Implement in 13c only if measurement shows it is needed. Measure first;
the §7.1 numbers suggest a 20-body window does not need it.

### 7.5 Caps — the engine refuses chaos

Authored, not emergent, means the engine may say no. Validation errors
(Phase 11 rule ids, so tooling can match on them):

- `nbody-set-too-large` — more than `MaxNBodyBodies` (default 32)
  promoted at once.
- `nbody-nested-window` — a second window opening while one is active,
  unless the sets are disjoint.
- `nbody-window-too-long` — a window exceeding `MaxWindowSimSeconds`
  (default 1e8 s ≈ 3 years) without resolving. Forces resolution.

### 7.6 Permanent n-body — deferred, but design for it

A modder may legitimately want mutual planetary perturbations forever.
That is a permanently reduced warp ceiling and it must be **named in the
JSON, not discovered**:

```jsonc
"simulation": { "permanentNBody": true, "maxWarp": 10000 }
```

Not built this phase. Mentioned so the window API is not shaped in a way
that makes it impossible later.

---

## 8. Resolution transactions

### 8.1 Shape

```csharp
/// <summary>An atomic set of structural changes to a StarSystem, applied
/// at one exact tick. The ONLY authoritative output of an event.</summary>
public sealed class BodyTransaction
{
    public void RemoveBody(CelestialBody body);
    public CelestialBody AddBody(BodySpec spec);          // parent, μ, radius, state vectors
    public void SetState(CelestialBody body, in OrbitalState parentRelative);
    public void SetMass(CelestialBody body, double gravitationalParameter);
    public void AddCrater(CelestialBody body, in Crater crater);
    public void SetAtmosphere(CelestialBody body, AtmosphereModel? atmosphere);
    public void SpawnDebris(DebrisFieldSpec spec);
}
```

`Commit` validates the whole transaction (reusing Phase 11's validator on
the *resulting* hierarchy), applies it, bumps `Generation`, fires events,
and re-runs every affected prediction. If validation fails, **nothing is
applied** and the commit throws — this is why it is a transaction and not
a sequence of setters.

### 8.2 The commit recipe

Order matters and this order is normative:

1. Capture parent-relative state vectors for every affected body and
   vessel at the transaction tick.
2. Apply mass changes, removals, additions.
3. Recompute `SoiRadius` for every body whose μ, parent μ, or `a`
   changed.
4. Re-derive elements from the captured state vectors under the new μ
   values (`FromStateVectors`).
5. Reparent bodies whose SOI membership changed (§8.3).
6. Reparent or orphan vessels (§12).
7. Bump `Generation`; invalidate caches (§13).
8. Cancel and re-predict every scheduled SOI event touching an affected
   body — `TrajectoryPredictor`'s existing predictions all assumed bodies
   do not move.
9. Fire `BodyDestroyed` / `BodyCreated` / `VesselOrphaned` events.

### 8.3 Body reparenting

New. Vessels have `UpdateSoiParent`; bodies never needed it. Now a moon
whose primary lost mass may leave its SOI, or a fragment may fall into
one. Same predicate as vessels, applied to the body hierarchy, with the
extra constraint that the result must remain a tree — a cycle is a
`nbody-hierarchy-cycle` error and fails the transaction.

---

## 9. Debris — the detailed design

Debris **really exists**. It is simulated, deterministic, saved, and it
can hit your ship. It is not a shader.

### 9.1 Three tiers

| Tier | Count | Gravitates? | Feels gravity? | Hits vessels? | Hits bodies? | Saved? |
|------|-------|-------------|----------------|---------------|--------------|--------|
| **Fragment** | ≤ 8 | yes | yes | yes | yes | yes |
| **Debris particle** | ≤ 2048 | **no** | yes | **yes** | yes | yes |
| **Visual dust** | any | no | no (render-side) | no | no | no |

**Fragments** are candidate bodies — a shattered moon's largest pieces.
They gravitate, they are in the n-body window, and at resolution a
fragment above a mass threshold becomes a real `CelestialBody`.

**Debris particles** are the tier you asked for. They are **test
particles**: they feel gravity from massive bodies but exert none. This
is the single decision that makes thousands of them affordable — cost
drops from O(N²) to O(N·M) with M the handful of massive bodies. At
N = 2048 and M = 20 that is ~41k force evaluations per substep, which is
comfortably affordable, and it is why §1 rules out debris–debris
collision: without mutual gravity, mutual collision would be
inconsistent physics anyway.

**Visual dust** is the only fp32 thing in this document and it lives past
`CameraRelative`, render-side, reseeded from sim state, never read back.

### 9.2 The decision that makes it cheap: debris goes on rails

Once a window resolves, each surviving debris particle is on a Kepler
orbit around some parent. **Give debris the same RAILS/PHYSICS duality
vessels have.** On rails a particle costs nothing per warp step — it is
an analytic evaluation, done only when someone needs its position.

```csharp
public sealed class DebrisParticle
{
    public int Id { get; }
    public CelestialBody Parent { get; private set; }
    public DebrisMode Mode { get; private set; }        // Rails | Physics
    public OrbitalElements Orbit { get; private set; }  // valid in Rails
    public Vec3d PhysicsPosition { get; private set; }
    public Vec3d PhysicsVelocity { get; private set; }
    public Vec3d PreviousPhysicsPosition { get; private set; }
    public double MassKg { get; private set; }
    public double RadiusMeters { get; private set; }    // collision + ablation
    public double DragArea { get; private set; }
}
```

**Lazy evaluation is mandatory.** A rails particle's position is computed
only when (a) it is inside the camera's render volume, or (b) it is a
collision candidate for a vessel. There is no global per-tick debris
update. A 2048-particle ring that nobody is near costs approximately
zero.

### 9.3 Debris fields and the warp rule

Particles are owned by a `DebrisField` — a population sharing a parent, a
spawn event, and a seed.

```csharp
public sealed class DebrisField
{
    public int Id { get; }
    public CelestialBody Parent { get; }
    public ulong Seed { get; }
    public double MinRadius { get; }        // periapsis over the population
    public double MaxRadius { get; }        // apoapsis over the population
    public double MaxInclination { get; }
    public IReadOnlyList<DebrisParticle> Particles { get; }
}
```

The band `[MinRadius, MaxRadius]` is the broadphase, and it gives us a
warp rule that mirrors Phase 7's atmosphere rule exactly:

> **A vessel whose orbit intersects an active debris band may not warp
> above `MaxDebrisWarpFactor` (default 100, the existing physics cap).**

This reuses machinery that already exists and is already tested:
`ClampWarp`, the "rails forbidden below a boundary" precedent, and the
re-clamp-after-events behavior in `Advance`. It is honest to the player
("you are flying through a debris field, you cannot warp"), and it is
what makes collision checking tractable — checks only ever run when warp
is already low.

### 9.4 Broadphase — three cheap filters before any position is computed

For each vessel, per tick:

1. **Band test.** Vessel radius range vs field band. Almost always
   rejects the entire field in one comparison.
2. **Per-particle radial interval overlap.** A rails particle can only
   reach the vessel if `[r_peri, r_apo]` intervals overlap. Precomputed
   per particle, stored, invalidated on orbit change. Keep particles
   sorted by periapsis so this is a range scan, not a linear pass.
3. **Bubble promotion.** Surviving candidates within `BubbleRadius`
   (default 50 km) of the vessel are promoted to PHYSICS and integrated
   alongside it. Everything else stays on rails, untouched.

Only bubble-promoted particles are narrowphase-tested. In practice that
is single digits to low hundreds.

### 9.5 Narrowphase — swept, because discrete tunnels

Relative velocities are kilometres per second. At dt = 0.02 s a particle
moves tens of metres per tick and a vessel is metres across, so a
discrete overlap test misses almost every real hit. **Use a swept test,
per RK4 substep, not per tick** — same cadence as the Phase 8 peak-q
tracking (§29), for the same reason.

Both objects already store previous position (`Vessel.PreviousPhysicsPosition`
exists; `DebrisParticle` mirrors it). Segment–segment closest approach:

```
Δp(t) = (p_v0 - p_d0) + t·((p_v1 - p_v0) - (p_d1 - p_d0)),  t ∈ [0,1]
```

Minimise `|Δp(t)|²` — a scalar quadratic, closed form, clamp `t*` to
[0,1]. Hit iff `|Δp(t*)| < R_vessel + R_particle`. Deterministic, no
iteration, no tolerance drift.

On a hit the engine:

1. Applies the linear impulse to the vessel through
   `SimulationModeController`: `Δv = m_d · v_rel / m_v`.
2. Applies the angular impulse using the Phase 10 inertia tensor and the
   impact offset from the centre of mass — `Δω = I⁻¹ (r × p)`. A
   glancing hit sets you tumbling, which is correct and is most of the
   drama.
3. Removes the particle.
4. Raises `DebrisImpact` with impact speed, relative velocity, particle
   mass, and the impact point in vessel body coordinates.

The engine **does not destroy the vessel.** That is a game rule reading
the reported numbers, consistent with the Phase 7 and Phase 8 policy-free
rulings.

### 9.6 Debris vs celestial bodies

Reuse touchdown wholesale. A particle whose radius drops below
`SurfaceRadiusAt(dir)` has impacted.

- **Airless body:** impact. Optionally adds a small `Crater` (§6),
  subject to the per-body crater cap and a minimum-size threshold so a
  ring does not generate 2048 craters. Default: only particles above a
  mass threshold crater; the rest are removed silently.
- **Atmospheric body:** run the existing `AtmospherePhysics` heat-flux
  proxy. Particle mass ablates; below `MinParticleMass` it is removed —
  it burned up. **A newly formed ring decaying into the atmosphere
  produces a meteor shower for free**, which is a genuinely good
  emergent result from machinery that already exists.
- **Escaping the SOI:** reparent if there is a valid new parent,
  otherwise remove.

### 9.7 Population, culling, and saves

- Hard cap `MaxDebrisParticles` (default 2048) per system, not per field.
- Spawn only from events. No continuous generation.
- Culling must be **deterministic**: when a spawn would exceed the cap,
  drop the lowest-mass particles first, ties broken by particle id. Never
  by iteration order of a hash container.
- **Save explicitly.** Every authoritative particle is written to the
  save: id, parent, mode, elements or state, mass, radius, drag area.
  At 2048 particles that is roughly 500 KB of JSON. Accept it. The
  tempting alternative — store the seed and regenerate — is fragile the
  moment a single particle has been perturbed or destroyed, and it
  trades a real Invariant 6 guarantee for file size.
- Visual dust is never saved; it is reseeded from field state on load.

---

## 10. Moon formation — resolved, not simulated

Giant-impact hypothesis, resolved analytically. Do not simulate
accretion; it is chaotic, expensive, and nobody watches it.

For debris of total mass `m` with total angular momentum `L` about the
parent, a circularised orbit satisfies `L = m·√(μa)`, so:

```
a = (L/m)² / μ
```

That is the outcome radius, and it falls out of the window you just
integrated. Then one comparison decides everything, against the Roche
limit:

```
d_Roche ≈ 2.44 · R_parent · (ρ_parent / ρ_debris)^(1/3)
```

| Condition | Outcome |
|---|---|
| `a < d_Roche` | **Ring.** Tidal forces prevent accretion; the debris field persists as a ring. |
| `d_Roche < a < r_SOI` | **Moon.** Debris resolves into a new `CelestialBody` at `a`. |
| `a > r_SOI` | **Escape.** Becomes a body orbiting the grandparent, or is removed. |

This is why Saturn has rings inside its Roche limit and moons outside.
You get that structure from physics rather than authoring it.

Coherence note: debris particles are test particles and do not
self-gravitate, so they *cannot* form a moon by simulation. The
analytical rule is not a shortcut around a capability we have — it is the
only consistent way to resolve it given §9.1, and that is deliberate.

Accretion delay: real disks accrete over years. The transaction is
scheduled at `t_impact + AccretionDelay` (authored, default ~1 year of
sim time). The player warps through it watching a ring, and the moon
appears at the scheduled tick.

---

## 11. Black holes and intruders

A black hole is **a `CelestialBody` with enormous μ and a tiny radius.**
Schwarzschild radius `r_s = 2GM/c²` — about 3 km per solar mass. No new
type, no GR. Newtonian gravity is accurate everywhere a vessel can
survive, and spaghettification is a tidal-gradient number the game
interprets.

The engine reports, per vessel:

```csharp
/// <summary>Tidal acceleration difference across a 1 m radial baseline,
/// m/s². Pure function; game rules decide what is lethal.</summary>
public static double TidalGradient(double mu, double distance)
    => 2.0 * mu / (distance * distance * distance);
```

**The sharp edge:** patched conics assumes the root dominates. A
stellar-mass black hole spawned in your system has an SOI that swallows
planets, or inverts the hierarchy entirely. Two honest options, and the
author picks:

- **`soi` mode** — treat it as a new SOI that things fall into. Cheap,
  crude, patched-conics-native. Fine for a distant menace.
- **`nbody` mode** — promote the affected set into a window and let
  everything genuinely pull. This is what "my ship and the planets are
  affected by this new black hole" actually means.

Validate hard at spawn. An intermediate-mass black hole perturbs
beautifully; a stellar-mass one ends the solar system. Warn on
`intruder-mass-exceeds-root` (μ greater than the root's) and error on
anything that would leave no valid hierarchy after resolution.

---

## 12. Vessels — orphaning and the LANDED problem

**The case that needs a policy now:** the player is landed on a body that
stops existing. `LANDED` stores body-fixed position, which is meaningless
without the body.

The chokepoint gains an explicit orphaning operation, run during commit
(§8.2 step 6):

1. Convert body-fixed position and velocity to absolute state at the
   transaction tick (including the body's spin contribution, ω × r).
2. Find the new SOI parent by walking the post-transaction hierarchy.
3. Enter PHYSICS mode with that parent.
4. Raise `VesselOrphaned` with the old body's name, the impact/disruption
   cause, and the resulting state.

The engine reports; the game decides whether that is a death or a very
bad day. Consistent with Phase 7's policy-free ruling.

Same path handles the softer cases: a vessel in orbit around a body whose
mass changed keeps its state vectors and gets new elements; a vessel
whose parent left its grandparent's SOI is reparented with the parent.

---

## 13. Cache invalidation — the actual cost of this phase

The physics is not the expensive part. **The engine caches heavily on the
assumption that bodies never change**, and every one of those caches
becomes a subscriber:

| Cache | Assumption it makes | Fix |
|---|---|---|
| `OrbitSampler` | "cached once per orbit since rails elements never change" | Key cache on `(orbitId, Generation)` |
| `LodSphereGeometry` patches | static height function | Rebuild patches within a crater's angular extent |
| `TrajectoryPredictor` SOI events | bodies stay put | Cancel + re-predict for affected bodies |
| `CelestialBody.SoiRadius` | constructor-time constant | Recompute on generation bump |
| `SimEventScheduler` entries | targets still exist | Registration guard, per the Phase 8 precedent |
| Demo display data | body set is fixed | Re-read on generation change |

**One mechanism: a monotonic `Generation` counter on `BodyStateController`,
bumped by every mutation, with every derived cache keyed on it.** Retrofitting
this touches more files than the physics does. Budget for it accordingly, and
do it in 13a where the blast radius is smallest.

Phase 8's registration-guard precedent applies directly: a scheduled
event whose target body no longer exists must fire as a no-op through an
explicit guard, not be silently cancelled. The Phase 8 note that "the
mode check alone was proven insufficient" is the same class of bug.

---

## 14. The modding surface

Authorized by §0.1. Declarative JSON, fixed vocabulary, no grammar.

A system directory may contain `events.json`:

```jsonc
{
  "events": [
    {
      "id": "luna-impact",
      "trigger": { "type": "atTime", "seconds": 3.15e7 },
      "effects": [
        {
          "type": "spawnImpactor",
          "target": "Terra",
          "massKg": 2.5e15,
          "radiusMeters": 800,
          "approachSpeed": 18000,
          "impactLatitude": 23.5,
          "impactLongitude": 140.0
        }
      ]
    },
    {
      "id": "luna-shatter",
      "trigger": { "type": "onProximity", "bodyA": "Luna", "bodyB": "Wanderer",
                   "distanceMeters": 4.0e7 },
      "effects": [
        { "type": "promoteNBody", "bodies": ["Luna", "Wanderer", "Terra"] },
        { "type": "disrupt", "target": "Luna",
          "fragments": 6, "debrisParticles": 1200, "seed": 42 }
      ]
    }
  ]
}
```

### 14.1 Trigger vocabulary — fixed

| `type` | Parameters | Fires when |
|---|---|---|
| `atTime` | `seconds` | Absolute sim time reached (exact tick) |
| `onProximity` | `bodyA`, `bodyB`, `distanceMeters` | Separation falls below threshold |
| `onImpact` | `target` | Anything impacts the named body |
| `onVesselProximity` | `target`, `distanceMeters` | Any vessel comes within range |
| `afterEvent` | `eventId`, `delaySeconds` | A named event resolved, plus delay |

Multiple triggers on one event are an implicit AND. There is no `or`, no
`not`, no nesting, no arithmetic. **That restriction is the boundary in
§0.1 and it is load-bearing.**

### 14.2 Effect vocabulary — fixed

`spawnImpactor`, `spawnIntruder`, `promoteNBody`, `disrupt`,
`addCrater`, `setAtmosphere`, `spawnDebris`, `formMoon`, `removeBody`.

Each takes named scalar parameters and body names. No expressions.

### 14.3 Validation

Extends Phase 11's rule table with the same actionable-message
discipline and stable kebab-case rule ids: `event-unknown-trigger`,
`event-unknown-body`, `event-unknown-effect`, `event-duplicate-id`,
`event-circular-dependency`, `event-impossible-proximity` (bodies whose
orbits can never come within the threshold — computable analytically and
worth catching, since it is a silently-never-fires bug otherwise).

Aggregate all errors in one report, exactly as `LoadFromJson` does.

---

## 15. Save schema v5

Additions over v4:

- `masterSeed` (ulong) and the per-event substream cursor.
- `generation` (long).
- Per-body: `craters[]`, current μ if changed from file, current parent,
  n-body regime flag.
- `debrisFields[]` with every authoritative particle.
- `nBodyWindow` if one is active mid-save: full root-frame state of every
  promoted object, plus the adaptive stepper's current step index.
- `events[]` runtime state: which have fired, scheduled ticks for pending
  ones.

v4 saves are **rejected, not migrated** — the Phase 8 precedent
(v2 rejected, no migration). Byte-identical round-trip acceptance still
applies and is the hardest test in §19.

---

## 16. PRECISION.md entries

- **§42** Crater composition: profile function, ordering semantics in
  overlap, the deterministic drop rule at the cap.
- **§43** Window integrator: RKF45 tolerances, the deterministic
  step-size ladder, measured energy drift over the acceptance window.
- **§44** Resolution transaction: the state-vectors-are-invariant recipe,
  and the numerical consequence of re-deriving elements under a new μ.
- **§45** Debris: broadphase interval test, the swept quadratic and its
  degenerate cases (parallel motion, zero relative velocity), impulse
  formulation.
- **§46** Roche limit and the `a = (L/m)²/μ` resolution, with the density
  assumption stated.
- **§47** Seeded PRNG: SplitMix64 derivation, why substreams are derived
  from `(eventId, tick)` rather than drawn in sequence.
- **§48** Hill-vs-Laplace SOI discontinuity at window boundaries.

---

## 17. What does NOT change

- Rails propagation for unaffected bodies: bit-identical to today.
- Any existing `system.json` with no `events.json`: loads and simulates
  bit-identically. **All 508+ existing tests stay green.** This is a hard
  requirement, not an aspiration.
- Invariants 1, 2, 4, 5, 8, 10, 11.
- No networking, no scene editor, no embedded interpreter, no GR.
- The rendering stack stays deliberately simple.

---

## 18. Implementation order

Four sub-phases. **Each ships a demo, tests, and a PRECISION entry**
(Invariant 11 unchanged). Do not start the next until Noah's UAT passes.

*Roadmap amendment 2026-09-29, requested by Noah: integrate profiling,
bounded simulation work, and scalable event presentation into the
remaining phases. The execution sequence is now 13b closure → 13b
performance/presentation follow-up → 13c → 13d. This schedules future
work; it does not declare unmeasured performance or historical UAT a
pass. Detailed tasks and provisional acceptance targets are in
[the performance and spectacle plan](PLAN-PERFORMANCE-AND-SPECTACLE.md).
The existing numerical, headless, and deterministic simulation contracts
remain in force.*

### 13a — Mutable bodies, craters, impacts
The cache-invalidation phase wearing a crater costume. `BodyStateController`,
`Generation`, craters, `AddCrater`/`SetAtmosphere`/`SetMass` with the μ
cascade, save v5 (bodies only). Impactor is a heavy `Vessel` using
existing machinery. **No n-body, no debris, no transactions.**
*Demo.Phase13a:* fly an asteroid into Terra, watch the crater appear,
land in it.

### 13b — Transactions, disruption, debris
`BodyTransaction`, orphaning, debris fields, the band warp rule, swept
vessel collision, ring formation, ablation. **No n-body window.** A
disruption is triggered directly rather than by simulated collision.
*Demo.Phase13b:* shatter Luna from orbit, watch the ring form, fly
through it and get hit.

**Build 13b before 13c.** The explosion exercises the entire
architecture — transaction, orphaning, debris, cache invalidation,
vessel reparenting — while letting you defer the integrator completely.
If the transaction and invalidation hold up for a moon shattering, the
collision is that plus an integrator you can prototype separately.

### 13b follow-up — Performance baseline and event presentation

First close the existing implementation against §19(g)–(n), including
its later review fixes. Then use Demo.Phase13b as the first performance
and spectacle scenario: warning/countdown, disruption, ring traversal,
meteor shower, and persistent aftermath. Evacuation and return objectives
belong in the demo/game layer, not engine mission APIs.

- Measure Release CPU/GPU frame times, allocations, terrain builds,
  debris candidates, and high-warp throughput on recorded baseline
  hardware before selecting optimizations. §7.1's timing estimates are
  hypotheses, not benchmark results.
- Extend the existing per-patch terrain bounds, build budget, and
  instanced debris rendering only where measurements show a bottleneck.
  Cache by affected dependencies; bound preparation work per frame.
- Investigate conservative, deterministic debris-band rebuilding to
  recover warp after fields disperse. Preserve the current widen-only
  behavior until coverage, scheduling, and save/reload equivalence are
  demonstrated; shrinking stale bounds without those proofs is unsafe.
- Add scalable cosmetic dust, streaks, and flashes around the bounded
  physical population. Start with existing instancing/analytic shaders;
  use OpenGL compute when measurement justifies it. Visual results stay
  render-side and are never read back as authoritative state.

### 13c — The n-body window
`PromoteToNBody`, adaptive RKF45, Hill-radius SOI, window save/restore,
real collision detection between bodies, moon formation via §10.
Prototype the integrator **outside `Engine.Sim` first**, validated
against reference trajectories, before it touches the engine.
*Demo.Phase13c:* two planets collide while you orbit one of them.

Profile the CPU prototype at the 32-body cap, near contact, and across
requested warp levels. Promote only participating bodies; retain rails
for unaffected bodies. Measure debris force work separately from massive
body pairs. Add block timesteps (§7.4), independent worker calculations,
or data-layout changes only for demonstrated bottlenecks, with stable
result application and unchanged correctness requirements. Frame timing
must never choose authoritative physics accuracy or drop simulation work.

### 13d — Authoring and intruders
`events.json`, trigger/effect vocabulary, validation rules, black holes
and intruders, tidal gradient readout.
*Demo.Phase13d:* an authored scenario file, reload key, deliberately
broken example — matching Demo.Phase11's shape.

Exercise an asteroid interception and a black-hole/intruder encounter
with warnings, escape opportunities, and persistent consequences in the
demo layer. Black holes retain the scoped Newtonian/capture model, not
GR. Reuse bounded simulation populations and scalable visual effects;
validate scenario limits before runtime. Add graphical distortion only
under a separately scoped rendering decision if it needs a new effect
pipeline. Close with the performance scene matrix from the follow-up
plan, including long-lived aftermath and save/reload.

---

## 19. Acceptance criteria

**13a**
- (a) Crater composition is pure: `HeightAt` for the same body and
  direction returns bit-identical values across runs and across
  save/load.
- (b) Rendering and touchdown agree — a vessel landed in a crater sits on
  the drawn surface to within 1 mm at every LOD level.
- (c) μ cascade: changing a parent's μ re-derives every child's elements
  such that each child's absolute state at the transaction tick is
  continuous to 1e-12 relative.
- (d) `SoiRadius` after a mass change equals `LaplaceSoiRadius` with the
  new values, bit-for-bit (extends Phase 11 pin (f)).
- (e) Generation invalidation: mutating a body invalidates exactly the
  affected `OrbitSampler` entries and LOD patches — pinned by count, not
  by "it looks right."
- (f) A system with no events is bit-identical to Phase 12 behaviour over
  100 simulated years.

**13b**
- (g) Transaction atomicity: a commit that fails validation leaves the
  system bit-identical to its pre-commit state.
- (h) Debris conservation: total mass and angular momentum before and
  after a disruption match to 1e-10 relative.
- (i) Swept collision correctness: a particle on a known intercept at
  12 km/s is detected at the correct substep, and a discrete
  (non-swept) test is shown to miss it — the regression pin.
- (j) Impulse: post-hit vessel linear and angular momentum match the
  closed-form transfer to 1e-12.
- (k) Orphaning: a vessel LANDED on a destroyed body ends in PHYSICS with
  absolute state continuous through the transaction to 1e-9, including
  the ω × r contribution.
- (l) Warp rule: a vessel entering a debris band has warp clamped at the
  exact tick, matching Phase 7's forced-entry pin in shape.
- (m) Byte-identical save round-trip with 2048 particles, an active
  field, and craters.
- (n) Determinism: the same seed produces bit-identical debris
  populations across runs, machines, and save/load cycles.

**13c**
- (o) Window energy drift over the acceptance collision is below a
  documented threshold (§43).
- (p) `Advance(n)` ≡ n × `Advance(1)` bit-exactly across a window
  boundary — matching the Phase 6 round-2 pin.
- (q) Promote → resolve → demote with no interaction reproduces the
  original elements to 1e-9 (the rails→physics→rails round trip, at body
  scale).
- (r) A vessel orbiting a promoted body survives promotion and
  demotion with continuous absolute state, including the Hill↔Laplace SOI
  handoff.
- (s) Moon formation: a disk with known `L` and `m` resolves to
  `a = (L/m)²/μ` to 1e-12, and the Roche comparison selects ring vs moon
  at the documented boundary.
- (t) Mid-window save/load is byte-identical and resumes to a
  bit-identical trajectory.

**13d**
- (u) Per-rule pins for every validation rule id in §14.3, aggregated in
  one report.
- (v) An authored scenario file produces a bit-identical outcome across
  runs.
- (w) `event-impossible-proximity` catches a threshold two orbits can
  never reach.

**All sub-phases**
- (x) All 508+ pre-existing tests green.
- (y) `grep float src/Engine.Sim` returns nothing.

**Performance and presentation follow-up (2026-09-29)**
- (perf-a) Publish reproducible Release measurements with hardware,
  resolution, quality, seed, population, warp, and capture duration;
  record CPU/GPU p50/p95/p99 times, maximum frame time, allocations,
  GC pauses, and achieved simulation throughput. Targets and scenarios:
  [performance plan](PLAN-PERFORMANCE-AND-SPECTACLE.md#acceptance).
- (perf-b) Graphics quality and camera visibility do not change physical
  collisions, event outcomes, or saved authoritative state. Cosmetic
  density may scale independently; conspicuous hazardous rocks remain
  tied to physical objects.
- (perf-c) Any debris-band rebuild conservatively covers all applicable
  live particles and retains exact-tick crossing protection. Pin band
  expansion/rebuild, atmosphere entry, mass changes, and save/reload;
  include both a safe clamp release and a real remaining hazard.
- (perf-d) No optimization skips collisions, weakens numerical pins, or
  selects physics based on wall-clock load. Worker results apply in a
  stable order; save/reload and replay checks cover optimized paths.
- (perf-e) Demonstrate the complete disruption/aftermath sequence with
  responsive controls and measured transition spikes. Record visual
  acceptance separately from automated correctness and performance.

---

## 20. Out of scope — permanently, or until asked

- Permanent whole-system n-body (§7.6 — designed for, not built).
- Symplectic integrators (§7.2 — only if permanent n-body arrives).
- General relativity, relativistic velocities, frame dragging.
- Debris–debris collision or debris self-gravity (§9.1).
- Real accretion simulation (§10).
- Tidal heating, tidal locking evolution, orbital decay from tides.
- Atmospheric escape modelling beyond a scalar composition change.
- Binary-star / multi-root systems (still open from Phase 11).
- A scenario *editor* (CLAUDE.md, permanent).
- Any embedded interpreter or plugin assembly loading (§0.1, permanent).
- GPU compute for sim physics. GL 4.6 makes it available and fp32 is
  native there, but GPU floating-point results vary across vendors and
  driver versions — anything on that path can never be authoritative
  under Invariant 6. Cosmetic dust only, never read back.

---

## 21. Risks, honestly stated

1. **Cache invalidation is the real cost, not the physics.** If 13a
   reveals the `Generation` retrofit touching more than ~15 files, stop
   and reassess before 13b.
2. **Save size.** 2048 particles is ~500 KB of JSON. If that becomes
   painful, the answer is a lower cap, not seed-regeneration (§9.7).
3. **The Hill↔Laplace SOI discontinuity** (§7.3) is the most likely
   source of a subtle, hard-to-reproduce vessel bug. Pin (r) exists
   specifically for it.
4. **Two regimes forever.** Every future phase must now work and be
   tested in both rails and n-body regimes. That is a permanent tax, not
   a build cost, and it is the strongest argument for keeping windows
   rare and bounded.
5. **Adaptive stepping and determinism** interact badly if step selection
   is done carelessly. The fixed ladder in §7.2 is not optional.
6. **Scope creep through the vocabulary.** Every new trigger type is a
   small pull toward the scripting language §0.1 forbids. Adding
   keywords is fine; adding grammar is a stop-and-flag.

---

## 22. Decisions — RULED by the architect

Flag before changing any of these.

1. **(RULED)** The scripting amendment is narrow: declarative JSON over a
   fixed vocabulary, no grammar, no interpreter (§0.1).
2. **(RULED)** Determinism is preserved and strengthened. Seeded streams,
   no wall-clock, no unseeded RNG (§0.4).
3. **(RULED)** No fp32 or fp16 in sim physics at any distance. The
   cost dial is step size and block timesteps (§0.3, §7.4).
4. **(RULED)** Events are three-act: only the resolution transaction is
   authoritative (§3).
5. **(RULED)** N-body is windowed, scoped by body set, never global.
   Warp ceiling is a consequence of scope, not a separate setting (§7.1).
6. **(RULED)** Windows use adaptive RK4/RKF45. Symplectic deferred
   (§7.2).
7. **(RULED)** State vectors are the invariant; elements are derived
   (§5.2, §8.2).
8. **(RULED)** Debris particles are test particles — feel gravity, exert
   none, hit vessels and bodies, never each other (§9.1).
9. **(RULED)** Debris goes on rails after resolution and is evaluated
   lazily (§9.2).
10. **(RULED)** Debris collision is swept, per substep, with the band +
    interval + bubble broadphase and the warp clamp (§9.3–9.5).
11. **(RULED)** The engine applies impulse on a debris hit but never
    destroys a vessel (§9.5, §2).
12. **(RULED)** Moon formation is resolved analytically via angular
    momentum and the Roche limit, not simulated (§10).
13. **(RULED)** Black holes are ordinary bodies with large μ and small
    radius. Newtonian, no GR (§11).
14. **(RULED)** Orphaning is an explicit chokepoint operation; the engine
    reports and never kills (§12).
15. **(RULED)** One `Generation` counter is the invalidation mechanism
    (§13).
16. **(RULED)** Save v5 rejects v4 with no migration (§15).
17. **(RULED)** Build order is 13a → 13b → 13c → 13d, and 13b ships
    before the integrator exists (§18).

## 23. Phase 13c interface proposal — 2026-09-30

**Status: approved by Noah, 2026-09-30:** “Approve interfaces; one active
window first.” This approves the interfaces and the narrowing of §7.5
below. The existing §5.1 names
the two window operations but does not define their option/state types,
query semantics, collision payload, or persistence boundary. This section
makes those contracts concrete before engine integration, as required by
CLAUDE.md's interface-first workflow. The standalone prototype is in
`tools/Prototype.NBody`; its measurements are in
`docs/performance/13c-prototype.json`. It is not an engine implementation.

```csharp
namespace Engine.Sim;

/// <summary>SI-unit error bounds and maximum lifetime for one bounded
/// window. Values must be finite and positive; lifetime cannot exceed
/// the engine's 1e8-second cap. Population remains capped at 32.</summary>
public sealed record NBodyWindowOptions(
    double RelativeTolerance = 1e-10,
    double AbsolutePositionToleranceMeters = 1e-3,
    double AbsoluteVelocityToleranceMetersPerSecond = 1e-6,
    double MaxWindowSimSeconds = 1e8);

/// <summary>One body's authoritative root-frame state at a simulation
/// tick. The exception to parent-relative storage is confined to windows.</summary>
public readonly record struct NBodyBodyState(
    CelestialBody Body, OrbitalState RootFrameState);

/// <summary>Read-only handle owned by BodyStateController. Advancing,
/// resolving, membership changes, and restoration are engine operations.</summary>
public sealed class NBodyWindow
{
    public int Id { get; }
    public SimTime StartTick { get; }
    public SimTime CurrentTick { get; }
    public bool IsResolved { get; }
    public NBodyWindowOptions Options { get; }
    public IReadOnlyList<NBodyBodyState> States { get; }
}

/// <summary>Contact reported after a settled step, before a game-owned
/// resolution transaction. Ordered body identities, root-frame state,
/// and relative speed are captured at the reported tick. The engine
/// does not decide which vessels or bodies survive.</summary>
public readonly record struct BodyImpactEventArgs(
    NBodyWindow Window, CelestialBody BodyA, CelestialBody BodyB,
    SimTime Tick, OrbitalState StateA, OrbitalState StateB,
    double RelativeSpeedMetersPerSecond);

// Additions to BodyStateController (the two methods already named in §5.1):
public IReadOnlyList<NBodyWindow> NBodyWindows { get; }
public NBodyWindow PromoteToNBody(
    IReadOnlyList<CelestialBody> bodies, NBodyWindowOptions options);
/// <summary>Resolves without structural changes, re-deriving rails state
/// from the window. Refuses atomically if no valid hierarchy results.</summary>
public void ResolveWindow(NBodyWindow window);
/// <summary>Validates and applies a game-authored collision outcome and
/// window demotion as one operation. A refused transaction leaves the
/// window and system unchanged. The transaction must belong to this owner.</summary>
public void ResolveWindow(NBodyWindow window, BodyTransaction resolution);
public event Action<BodyImpactEventArgs>? BodyImpact;

public enum DiskOutcome { Ring, Moon, Escape }

/// <summary>Pure disk-resolution calculation; no body is created and no
/// debris is removed until the caller commits a validated transaction.</summary>
public readonly record struct DiskResolution(
    DiskOutcome Outcome, double CircularRadiusMeters, double RocheRadiusMeters);

public static class MoonFormation
{
    /// <summary>Computes a=(|L|/m)^2/mu and the fluid Roche radius from
    /// positive finite SI inputs. Equality at Roche remains a ring;
    /// equality at SOI is escape. Invalid inputs are rejected.</summary>
    public static DiskResolution Resolve(
        CelestialBody parent, double diskMassKg, Vec3d angularMomentum,
        double debrisDensityKgPerCubicMeter);
}
```

Implementation decisions accompanying these interfaces:

1. Use Dormand–Prince 5(4) with embedded error control (the equivalent
   adaptive pair permitted by §7.2), deterministic dyadic step selection,
   and continuous output. The prototype verifies that requesting one
   tick at a time does not force a different integration trajectory.
2. Persist the current root-frame states, accepted-step endpoints,
   continuous-output coefficients, step-ladder index, and window identity.
   Save v9 rejects v8 under the existing no-migration policy. A reload
   resumes the accepted interval rather than choosing a fresh step.
3. Keep existing body query signatures. Their implementation dispatches
   through window state while promoted. Rendering/prediction queries
   must be read-only; they cannot advance the authoritative solver.
   Future-time queries, event splitting, and window-boundary cache
   invalidation need explicit regression coverage before integration ships.
4. Preserve parent-relative vessel state through promotion/demotion;
   capture absolute state before changing SOI membership. No camera or
   graphics setting selects a physics regime or timestep.
5. Detect finite-radius contact before an accepted trajectory can cross
   through a body. Report each contact pair once, in stable body order.
   Collision resolution and window timeout must leave a valid hierarchy
   through the existing transaction machinery; a rejected resolution
   must not partially demote a window. The transaction overload makes this
   boundary explicit; ordinary Commit must refuse direct mutation of a
   participating body until its window is resolved through that operation.
6. The first implementation will support **one active window**, with
   concurrent disjoint windows deferred. This is the approved narrowing of
   §7.5: disjoint body lists do not imply
   dynamically independent gravity, and cross-window coupling needs its
   own contract. Population/lifetime validation remains mandatory.
7. Block timesteps, parallel force reduction, and GPU physics are not
   justified by the current sparse 32-body prototype measurements. The
   prototype excludes collision handling, external rails attractors,
   debris coupling, and vessel/SOI handoffs; those costs and correctness
   requirements remain to be measured in the engine.

Implementation order: integrate and test the solver/window bridge,
then SOI and vessel continuity, collision/transaction resolution, disk
resolution, save v9, and Demo.Phase13c. Phase 13d follows only after these
acceptance pins are met. Neither phase is marked implemented by this
proposal or by the prototype results.

Integration acceptance must also translate a close-approach fixture to
large heliocentric offsets. The prototype's componentwise relative error
scale grows with coordinate magnitude; an accurate barycentric fixture
alone does not establish accurate relative motion at 1e12 m. Production
error control must preserve encounter accuracy under that translation,
with an explicit separation/velocity scale or a documented local solver
frame. This is a numerical implementation requirement, not permission to
relax the public SI tolerances or the root-frame storage exception.
