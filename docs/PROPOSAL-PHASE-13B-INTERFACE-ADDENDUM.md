# PROPOSAL — Phase 13b interface addendum (transactions, disruption, debris)

Written 2026-08-03 at commit `de3b70b`. Contractor proposal under the
ratified architect specification `docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md`
("the spec"). Pins what the spec leaves unpinned for sub-phase 13b, carries
the items promised at 13a close (Noah's UAT notes 2–3; the two open
questions; the 13b-considerations ledger), and flags one genuine conflict
inside the ruled text (B7). It does not change any §0/§1/§22 ruling except
where a decision below explicitly asks.

**Status of the veto window: CLOSED — RATIFIED 2026-08-03.** Noah
ratified B1–B19 in-session, explicitly countersigning the conflict
resolutions ("I approve of your conflict resolutions"): B7's
debris-authority split, B3's pin (c) scoping + prototype-then-rule, and
B4's crater bounds. Post-ratification decisions accumulate in the
REVIEW-QUEUE entry.

---

## 1. 13b scope recap (spec §18)

`BodyTransaction`, orphaning, debris fields, the band warp rule, swept
vessel collision, ring formation, ablation. **No n-body window** — a
disruption is triggered directly, not by simulated collision. Fragments
that gravitate (the ≤8 tier) belong to 13c's window; in 13b large
fragments can become ordinary rails bodies via `AddBody` at commit.
Demo: shatter Luna from orbit, watch the ring form, fly through it and
get hit — plus Noah's UAT note 3, carried as a requirement: an impactor
that crashes into a planet breaks apart (ejecta debris at the impact
site, impactor removed).

## 2. Staleness corrections (verified against the repo)

- **Save version**: spec §15's "v5 over v4" is two generations stale;
  the repo is at v7 (13a). 13b bumps **v7 → v8**, rejects v7, no
  migration (§22.16 substance, third application). → B1.
- **PRECISION numbering**: entries start at **§46** (spec §16's
  reservations shift again). → B2.
- **Test baseline**: 742 passed + 3 skipped at `de3b70b`. The
  acceptance floor is 742.

## 3. Carried rulings — proposed, for ratification here

### 3.1 Acceptance pin (c) wording (13a open question 1) — B3

Proposed ruling: pin (c) reads "continuous to 1e-12 relative for
re-derived eccentricity ≤ 0.9; beyond that the measured envelope of
PRECISION §44 governs." The exactly-circular apsidal regime (~1.5e-8,
the COMMON case for authored systems) is NOT accepted as-is: 13b ships
a prototype task — an atan2-form elements derivation evaluated OUTSIDE
`Engine.Sim` against reference values (the §11-style conditioning fix;
arccos(±1) is the culprit) — and its measured results come back as a
queue-entry decision: adopt engine-side (bit-breaking for existing
elements pins, so it would need its own ratification and pin
regeneration) or document-and-accept. No silent adoption.

### 3.2 Crater-vs-body bounds (13a open question 2) — B4

Proposed rule, added to `AddCrater`'s refusal predicate (and load
validation, keeping the two in lockstep via the shared helper of B17):
`DepthMeters < body.Radius`, and `RimHeightMeters + (Terrain?.AmplitudeMeters ?? 0)
< body.PhysicsAltitude` — conservative per-crater bounds in the
check-7 tradition (loud over-refusal; a surface that rails cannot be
forced down onto must not exist). Existing demo craters pass with two
orders of margin.

### 3.3 LOD & rendering engine work debris needs (UAT note 2, engine half) — B5

Three additions to `Engine.Rendering` (Invariant-9 additive asks):
- **Per-patch amplitude bounds**: `LodSphereGeometry` accepts an
  optional `Func<LodPatchId, double>` amplitude provider; the three
  read sites (`ProjectedErrorPixels`, horizon test, skirt depth) use it
  when present, else the scalar. The demo derives per-patch bounds from
  actual crater overlap (the `PatchIntersectsCap` predicate it already
  has).
- **Per-frame patch-build budget**: `LodSphereRenderer` caps new
  `BuildPatch`+upload work per frame (default 8 patches/frame,
  constructor-tunable); uncached selected patches beyond the budget
  render at their parent's cached mesh until built (deterministic
  draw-order; pure render-side, never sim-visible).
- **Instanced particle draw**: `ForwardRenderer.DrawParticles(ReadOnlySpan<Vector3>
  cameraRelativePositions, float sizePixels, Vector4 color)` — one
  instanced draw call following `DrawPolyline`'s proven
  packer/`VertexAttribDivisor` pattern. This is the only way 2048
  particles render without 2048 draw calls. Camera-relative conversion
  happens sim-side through the single Invariant-2 chokepoint before the
  span is built.

### 3.4 13a considerations closed in 13b — B6

- `SetMass` also refreshes PHYSICS and LANDED vessels' stale `Orbit`
  elements under the new μ (kills the 9% reload `Period` jump;
  documented as display-state, still non-authoritative in PHYSICS).
- `BodyStateController` gains `internal bool Owns(StarSystem)` and
  `SaveGame.Save` refuses a controller/system mismatch.
- `ValidateCrater`/`AddCrater` validation unified into one internal
  static predicate (message text preserved at both call sites).
- New Invariant-1 guard test: a source-scan `[Fact]` walking
  `src/Engine.Sim/*.cs` asserting the token `float` never appears
  (word-boundary match, comments included — the 13a rewording made
  this literally true; the test keeps it true).

## 4. The §0.2 conflict, stated openly — B7

Spec §0.2 (RULED) makes `BodyStateController` "the sole mutator of
celestial-body **and debris** state," with calls one-way BSC → SMC. But
§9.4–§9.5 (also RULED) require bubble-promoted particles to be
"promoted to PHYSICS and **integrated alongside**" the vessel, with the
swept test "per RK4 substep, not per tick" and hit-consequences applied
during stepping. Only `SimulationModeController.StepBy`'s substep loop
has that cadence; SMC cannot call BSC.

**Proposed resolution (the vessel precedent, verbatim):** debris
objects get the same split authority vessels have —
- **Structural authority = BSC** (the only public path): spawn via
  transactions, deterministic culling, field lifecycle, rails↔physics
  promotion policy, save/restore.
- **Per-step physics authority = SMC**: integrating bubble-promoted
  particles, the swept test, applying impulse to the vessel (its own
  domain), and consuming a hit particle — through `internal` mutators
  on `DebrisParticle`/`DebrisField`, exactly as `Vessel`'s internal
  mutators are SMC-only today. SMC never calls BSC's public surface;
  no cycle exists.
The §0.2 sentence would be amended by one clause when ratified:
*"…sole **public** mutator; per-substep debris integration and hit
consumption delegate to SimulationModeController through internal
mutators, mirroring Vessel."*

## 5. Proposed public surface

### 5.1 Transactions (spec §8.1, subsetted only by what 13c owns)

```csharp
public readonly record struct BodySpec(
    string Name, CelestialBody Parent, double GravitationalParameter,
    double Radius, OrbitalState ParentRelativeState,
    AtmosphereModel? Atmosphere = null, BodyRotation? Rotation = null);

public sealed class BodyTransaction   // from BodyStateController.BeginTransaction()
{
    public void RemoveBody(CelestialBody body);
    public CelestialBody AddBody(in BodySpec spec);     // returns the staged body
    public void SetState(CelestialBody body, in OrbitalState parentRelative);
    public void SetMass(CelestialBody body, double gravitationalParameter);
    public void AddCrater(CelestialBody body, in Crater crater);
    public void SetAtmosphere(CelestialBody body, AtmosphereModel? atmosphere);
    public void SpawnDebris(in DebrisFieldSpec spec);
}
```

`Commit(BodyTransaction)` follows spec §8.2's nine steps verbatim,
validates the RESULTING hierarchy with the Phase 11 validator plus the
existing eight-check machinery, applies atomically or throws with
nothing applied (acceptance (g)), performs §8.3 body reparenting (tree
constraint; a cycle refuses with the spec's `nbody-hierarchy-cycle`
id), orphans vessels (§5.3), bumps `Generation` once, re-predicts, and
fires events. Single-mutation methods (`SetMass` etc.) remain valid for
non-structural edits; structural change (add/remove/reparent/debris)
exists ONLY inside a transaction. — B8, B9

New internal plumbing this requires (no public surface):
`CelestialBody.SetParentInternal` + child-list add/remove internals,
`StarSystem.AddBodyInternal/RemoveBodyInternal` (the `_byName` map).
— B10

### 5.2 Debris (spec §9.2–§9.3 verbatim, plus the spawn spec)

```csharp
public enum DebrisMode { Rails, Physics }

public sealed class DebrisParticle   // §9.2's shape, fields as ruled
{ /* Id, Parent, Mode, Orbit, PhysicsPosition/Velocity,
     PreviousPhysicsPosition, MassKg, RadiusMeters, DragArea —
     all { get; private set; } + internal mutators (B7) */ }

public sealed class DebrisField      // §9.3's shape as ruled
{ /* Id, Parent, Seed, MinRadius, MaxRadius, MaxInclination,
     IReadOnlyList<DebrisParticle> Particles */ }

public readonly record struct DebrisFieldSpec(
    CelestialBody Parent, ulong Seed, int ParticleCount,
    double TotalMassKg, double MinPeriapsis, double MaxApoapsis,
    double MaxInclination, double MeanParticleRadius, double DragArea);
```

`BodyStateController` gains `IReadOnlyList<DebrisField> DebrisFields`.
Spawn distributions are drawn from a **SplitMix64 stream seeded by the
spec's `Seed`** (new `Engine.Core.SplitMix64`, standard constants,
bit-pinned against a stdlib-Python generator). Master-seed-derived
substreams (`masterSeed ^ eventId ^ tick`) arrive with 13d's authored
events; in 13b every spawn seed is explicit. Caps and culling per §9.7
verbatim: `MaxDebrisParticles = 2048` system-wide, drop lowest-mass
first, ties by id, every authoritative particle saved. — B11, B12

### 5.3 Orphaning, impulse, and events

- Orphaning is an `internal` SMC entry (`OrphanVessel`), called from
  `Commit` step 6 — the §12 recipe reusing the existing
  `LandedState`/`ParentRelativeAttitude` ω×r path; raises
  `VesselOrphaned` on BSC. No public method: no game-side caller
  exists. — B13
- Debris hit: linear `Δv = m_d·v_rel/m_v` plus angular
  `Δω = I⁻¹(r × p)` with `r` = closest-approach point minus vessel
  center of mass (body frame); vessels with `Inertia == null` take
  linear only. Engine never destroys the vessel (spec §2/§22.11).
  — B14
- Events: `BodyStateController` gains
  `BodyImpact`/`BodyDestroyed`/`BodyCreated`/`VesselOrphaned`
  (transaction/commit-sourced, fired post-commit in deterministic
  order); `SimulationModeController` gains `DebrisImpact` (stepping-
  sourced, queued and drained post-step exactly like `Touchdown`).
  Args records pinned at plan time in the events' own file. — B15

### 5.4 The band warp rule (spec §9.3)

`public const long MaxDebrisWarpFactor = 100;` on SMC (== the physics
cap, as ruled). `ClampWarp` gains the condition: any registered RAILS
vessel whose orbital radial interval `[r_peri, r_apo]` overlaps an
active field's `[MinRadius, MaxRadius]` around the same parent clamps
to `MaxDebrisWarpFactor`. Exact-tick behavior (acceptance (l)) comes
from a scheduled band-crossing event per affected vessel, predicted
with the EXISTING `TrajectoryPredictor.NextRadiusCrossing`, feeding the
existing re-clamp-after-events loop in `Advance`. `ClampWarp` is a
completed-phase public method whose observable behavior widens — an
Invariant-9 behavioral change, flagged here for ratification. — B16

### 5.5 Broadphase / narrowphase (spec §9.4–§9.5, pinned constants)

Band test → per-particle radial-interval overlap (precomputed, sorted
by periapsis, invalidated on orbit change) → `BubbleRadius = 5.0e4` m
promotion → swept segment–segment closest approach per substep (the
peak-q loop position; closed-form quadratic, `t*` clamped to [0,1],
hit iff distance < `R_vessel + R_particle`; `R_vessel` from a new
`Vessel.CollisionRadius` — authored, default derived from `DragArea`
as `sqrt(DragArea/π)`, flagged as the one new Vessel public member).
Degenerate cases (parallel motion, zero relative velocity) documented
in PRECISION §46. — B17 (constants), B18 (`Vessel.CollisionRadius`)

### 5.6 Atmospheric ablation & body impact (spec §9.6)

PHYSICS-mode particles in atmosphere accrue `HeatFluxProxy`-driven
mass loss: `dm/dt = −AblationCoefficient · A · HeatFluxProxy(ρ, v)`,
`AblationCoefficient` a documented gameplay constant (PRECISION §46,
reference generator); below `MinParticleMassKg = 0.1` the particle is
removed (burned up). Surface impact reuses the touchdown crossing test;
only particles above `CraterMassThresholdKg = 1e9` add a crater
(through the same internal path as load — B4 bounds apply); the rest
are removed silently, per spec. Rails particles whose periapsis enters
an atmosphere get a forced-entry crossing event (the vessel rule's
mirror), promoting to PHYSICS at the exact tick — this is what makes
"a decaying ring is a meteor shower" real. — B19

### 5.7 Save v8

Additions: top-level `DebrisFields[]` (every authoritative particle:
id, parent, mode, elements or state, mass, radius, drag area — §9.7
"save explicitly" as ruled); the body tree already serializes its
post-transaction hierarchy (recon: `BodyDto.From` walks the live
tree). v7 rejected, no migration. Byte-identical round-trip acceptance
extends to a 2048-particle field (spec pin (m)). — B1

## 6. What 13b explicitly does not ship

The n-body window, Hill-radius SOI, `PromoteToNBody`/`ResolveWindow`
(13c); moon formation §10 (13c); gravitating fragments (13c);
`events.json`, triggers, vocabulary, black holes (13d); debris–debris
collision, permanent n-body, GR (permanent, §20).

## 7. Acceptance mapping (spec §19, 13b rows)

(g) transaction atomicity — failed commit leaves the system
bit-identical; (h) disruption conserves total mass and angular
momentum to 1e-10; (i) swept-vs-discrete regression pin at 12 km/s;
(j) impulse closed-form to 1e-12 (linear AND angular); (k) orphaning
continuity to 1e-9 incl. ω×r; (l) exact-tick warp clamp in Phase 7's
pin shape; (m) byte-identical save with 2048 particles + active field
+ craters; (n) same-seed bit-identical debris populations across runs
and save/load. Plus (x) 742-floor stays green and (y) the new guard
test enforces the float grep.

## 8. Demo.Phase13b

Shatter Luna by key (`X`): a `BeginTransaction`/`Commit` that removes
Luna, spawns its ring field (authored seed), and — Noah's note 3 —
the Bolide-class impactor scenario re-staged so the crashing body's
impact commit spawns ejecta debris at the impact site and removes the
impactor vessel. Fly the player through the ring: warp clamps at the
band (panel shows why), bubble promotion count on the panel, take a
hit (tumble from the angular impulse), watch ring particles that dip
into the atmosphere burn as a meteor shower. Rendering via the new
instanced particle path; visual dust stays render-side and unsaved.

## 9. Decisions for ratify-or-veto

- **B1** Save v8; v7 rejected, no migration; `DebrisFields[]` top-level.
- **B2** PRECISION starts at §46.
- **B3** Pin (c) scoped to e ≤ 0.9 + §44 envelope; atan2-form
  derivation PROTOTYPED outside the engine, adoption decided by you on
  measured results (bit-breaking if adopted — own ratification).
- **B4** Crater bounds: depth < Radius; rim + terrain amplitude <
  PhysicsAltitude; enforced at AddCrater AND load via one shared
  predicate.
- **B5** Rendering additions: per-patch LOD amplitude provider;
  8-patch/frame build budget; instanced `DrawParticles`.
- **B6** 13a considerations closed: SetMass refreshes PHYSICS/LANDED
  display-`Orbit`; Save ownership guard; validation dedup; Invariant-1
  source-scan guard test.
- **B7** Debris authority split (the §0.2 conflict): BSC = sole PUBLIC
  and structural authority; SMC = per-substep integration + hit
  consumption via internal mutators (the Vessel precedent). §0.2
  amended by one clause when ratified.
- **B8** Structural change exists only inside transactions;
  single-mutation methods stay for non-structural edits.
- **B9** Commit = spec §8.2's nine steps + Phase 11 validator on the
  resulting hierarchy; cycles refuse with `nbody-hierarchy-cycle`.
- **B10** Internal reparent/add/remove plumbing on
  CelestialBody/StarSystem (chokepoint-only, mirroring 13a's mutators).
- **B11** `Engine.Core.SplitMix64`, standard constants, bit-pinned by
  stdlib generator; 13b seeds are explicit per spawn; master-seed
  substreams deferred to 13d.
- **B12** Caps as ruled: 2048 system-wide, lowest-mass-first culling,
  ties by id, full explicit save.
- **B13** Orphaning is an internal SMC entry called from Commit; event
  `VesselOrphaned` on BSC; no public method.
- **B14** Impulse: linear + angular with COM offset; null inertia →
  linear only; engine never destroys.
- **B15** Event placement: transaction events on BSC (post-commit),
  `DebrisImpact` on SMC (post-step queue, Touchdown pattern).
- **B16** Band warp rule wired through `ClampWarp` (behavioral change
  to a completed-phase method) + `NextRadiusCrossing` events for
  exact-tick clamps.
- **B17** Broadphase/narrowphase constants: `BubbleRadius` 5.0e4 m;
  swept closed-form with documented degenerate cases.
- **B18** `Vessel.CollisionRadius` (one new public member; default
  `sqrt(DragArea/π)`).
- **B19** Ablation model + `MinParticleMassKg` 0.1 kg +
  `CraterMassThresholdKg` 1e9 kg + rails-particle forced entry
  (meteor-shower path).
