# Phase 13b — Transactions, Disruption & Debris Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Atomic structural transactions on the star system (remove/add/reparent bodies), a real simulated debris tier (spawned by disruptions, on rails until needed, swept-collided against vessels per RK4 substep, ablating in atmospheres), the band warp rule, orphaning, save v8 — demonstrated by shattering Luna into a ring, flying through it, and getting hit.

**Architecture:** Ratified design: spec §8/§9/§12 + `docs/PROPOSAL-PHASE-13B-INTERFACE-ADDENDUM.md` (B1–B19, RATIFIED 2026-08-03; B7's debris-authority split is the load-bearing one — BSC is sole PUBLIC/structural authority, SMC gets per-substep integration + hit consumption via internal mutators, the Vessel precedent). Read the addendum §4–§5 before any task.

**Tech Stack:** C# 13 / net10.0, xUnit, stdlib-Python reference generators, System.Text.Json round-trip doubles.

## Global Constraints

- Engine.Sim: no `float` token (a NEW guard test lands in Task 2 — from then on it enforces this). No InternalsVisibleTo — tests use reflection (house pattern: SystemValidationTests.cs) or public/chokepoint paths.
- Determinism: the ONLY randomness is `Engine.Core.SplitMix64` streams from explicit seeds (Task 1). No `System.Random`, no Guid, no hash-iteration feeding sim state (dictionary walks must be over deterministically ordered snapshots).
- Exact-double asserts unless a pin states a relative bound. Reference constants only from committed `tools/` generators with provenance comments.
- Every refusal path is atomic (nothing mutated, no Generation bump) and tested with the house Snapshot/AssertUnchanged pattern (MuCascadeTests.cs:278-300).
- Baseline 742 passed + 3 skipped at `088a3b5` stays green after every task. Conventional commits; main green; commit per task.
- Public surface is EXACTLY addendum §5 + B-decisions. Unlisted details → numbered post-ratification decisions in your task report for the queue entry.
- Key recon facts (verified 2026-08-03, cite before re-deriving): one substep = one tick of `dt = _clock.FixedDeltaTime`, chunked ≤ `PhysicsChunkTicks = 4` (SimulationModeController.cs:143); `Vessel.PreviousPhysicsPosition` is CHUNK-grained, NOT substep-grained (Vessel.cs:459-465) — per-substep sweeps must track their own previous position locally like the peak-q loop does (SimulationModeController.cs:361-380); `ClampWarp` at :172-175 with re-clamp call sites in `Advance` :212/:242; `StarSystem._byName` (StarSystem.cs:40) and `CelestialBody._children`/get-only `Parent` (CelestialBody.cs:16,110,199) have NO mutators today; `AtmospherePhysics` is pure (AtmospherePhysics.cs, 33 lines); LANDED ω×r conversion precedent is `Vessel.LandedState` (Vessel.cs:333-337) + `ParentRelativeAttitude`; the only instanced GL path is `DrawPolyline` (ForwardRenderer.cs:465-530).

---

### Task 1: `Engine.Core.SplitMix64` + reference generator (B11)

**Files:**
- Create: `src/Engine.Core/SplitMix64.cs`
- Create: `tools/gen_splitmix64_reference.py`
- Test: `tests/Engine.Core.Tests/SplitMix64Tests.cs`

**Interfaces — Produces (later tasks call exactly):**
```csharp
/// <summary>Deterministic 64-bit stream (Steele et al. splitmix64):
/// add/mul/xor/shift only, bit-identical on every platform (spec §0.4).
/// PRECISION §46.</summary>
public struct SplitMix64
{
    public SplitMix64(ulong seed);
    public ulong NextUInt64();                    // state += 0x9E3779B97F4A7C15; z=state; z=(z^(z>>30))*0xBF58476D1CE4E5B9; z=(z^(z>>27))*0x94D049BB133111EB; return z^(z>>31);
    public double NextUnitDouble();               // (NextUInt64() >> 11) * (1.0 / 9007199254740992.0)  — [0,1), 53-bit
    public double NextInRange(double min, double max);  // min + NextUnitDouble() * (max - min)
}
```

- [ ] Step 1: generator — stdlib Python implementing the identical algorithm (masking to 64 bits), printing repr() of: first 8 NextUInt64 values for seeds {0, 1, 42, 0xDEADBEEFCAFEF00D}; first 8 NextUnitDouble for seed 42; NextInRange(2.0e6, 3.0e6) first 4 for seed 7.
- [ ] Step 2: failing tests with pasted constants (exact ulong equality; exact double equality — the >>11 * 2^-53 construction is exact arithmetic, Python reproduces it bit-for-bit).
- [ ] Step 3: implement; Step 4: GREEN + full suite; Step 5: commit `feat(core): SplitMix64 deterministic stream, reference-pinned (13b B11)`.

---

### Task 2: Hygiene bundle — guard test, B4 bounds, B6 trio

**Files:**
- Create: `tests/Engine.Sim.Tests/InvariantGuardTests.cs`
- Modify: `src/Engine.Sim/BodyStateController.cs`, `src/Engine.Sim/SaveGame.cs`, `src/Engine.Sim/Crater.cs` (shared predicate home)
- Test: extend `tests/Engine.Sim.Tests/BodyStateControllerTests.cs`, `MuCascadeTests.cs`, `Phase5Tests.cs`

**Interfaces — Produces:**
- `internal static class CraterValidation { internal static string? FirstViolation(in Crater c, double bodyRadius, double physicsAltitude, double terrainAmplitude); }` — returns null or the violated-rule description; BOTH `BodyStateController.AddCrater` and `SaveGame.ValidateCrater` call it (message wrappers keep their existing exception types and text SHAPE; existing pinned messages must not change — check the pins first and keep the exact strings by parameterizing the helper's return into them).
- New B4 checks inside it: `DepthMeters < bodyRadius`; `RimHeightMeters + terrainAmplitude < physicsAltitude` — actionable messages naming the bound.
- `internal bool Owns(StarSystem system)` on BodyStateController; `SaveGame.Save` throws `ArgumentException` on mismatch.
- `SetMass` additionally re-derives PHYSICS and LANDED vessels' display `Orbit` under μ' (via the existing internal vessel mutators SMC exposes — find how `SetRailsOrbit` writes elements and mirror WITHOUT changing mode; add `internal void RefreshDisplayOrbitInternal(in OrbitalElements)` on Vessel if no existing internal fits — flag in report).
- Guard test: walk up from `AppContext.BaseDirectory` to the repo root (the demos' `ResolvePath` pattern, Phase13aApp.cs:212-229), enumerate `src/Engine.Sim/**/*.cs`, assert regex `\bfloat\b` finds nothing.

- [ ] Steps: failing tests for each item (B4: over-deep + over-tall crater refused atomically at BOTH AddCrater and load; Owns: foreign controller refused; Orbit refresh: PHYSICS vessel's `Orbit.GravitationalParameter` == μ' after SetMass AND save/load Period no longer jumps — extend the ledgered repro; guard: passes) → implement → full suite → commit `feat(sim),test: 13b hygiene — crater bounds shared predicate, save ownership, display-orbit refresh, float guard (B4/B6)`.

---

### Task 3: Reparent/add/remove internal plumbing (B10)

**Files:**
- Modify: `src/Engine.Sim/CelestialBody.cs`, `src/Engine.Sim/StarSystem.cs`
- Test: `tests/Engine.Sim.Tests/HierarchyPlumbingTests.cs`

**Interfaces — Produces (dumb, chokepoint-trusting, mirroring 13a's mutator group and its doc comment):**
```csharp
// CelestialBody
public CelestialBody? Parent { get; private set; }          // was get-only
internal void SetParentInternal(CelestialBody? newParent);   // fixes _children on BOTH sides, order-preserving append
internal void DetachChildInternal(CelestialBody child);      // list remove, preserves order
// StarSystem
internal void AddBodyInternal(CelestialBody body);           // _byName add; throws on duplicate name
internal void RemoveBodyInternal(CelestialBody body);        // _byName remove; body must have no children (caller guarantees)
```

- [ ] Steps: reflection-based failing tests (parent swap updates both child lists and Parent; name registry add/remove; duplicate-name throw; order preservation pinned) → implement (NOTE: `Bodies` is a live dictionary-values view — enumeration order of `_byName.Values` must never feed sim state; the transaction task snapshots deterministically by pre-order tree walk, never by dictionary order — put that warning in the mutators' doc comment) → full suite (653-era pins + validator corpus untouched: these are internals, nothing calls them yet) → commit `feat(sim): hierarchy plumbing internals — reparent, add, remove (13b B10)`.

---

### Task 4: Debris data model + seeded spawn + caps (B12, spec §9.2–§9.3)

**Files:**
- Create: `src/Engine.Sim/Debris.cs` (DebrisMode, DebrisParticle, DebrisField, DebrisFieldSpec)
- Modify: `src/Engine.Sim/BodyStateController.cs` (`DebrisFields` list + internal spawn entry used by Task 6's Commit)
- Create: `tools/gen_debris_spawn_reference.py`
- Test: `tests/Engine.Sim.Tests/DebrisSpawnTests.cs`

**Interfaces — Produces:** addendum §5.2's shapes verbatim; particles all `{ get; private set; }` + internal mutators (`StepPhysicsInternal(pos, vel, prevPos)`, `PromoteToPhysicsInternal(state)`, `DemoteToRailsInternal(elements)`, `AblateInternal(newMass)`, `MarkConsumedInternal()` — B7's SMC-facing set) and `internal DebrisField SpawnFieldInternal(in DebrisFieldSpec spec)` on BodyStateController (public spawn arrives only via Task 6's transaction, B8).

Spawn algorithm (deterministic, pin in PRECISION §46): one `SplitMix64(spec.Seed)` stream, per particle i in order: a = NextInRange(peri..apo band midpoints per the spec's Min/Max — draw periapsis and apoapsis independently in-band then derive a,e), inclination = NextInRange(0, MaxInclination), Ω/ω/M₀ = NextInRange(0, 2π) each; mass = TotalMassKg/ParticleCount (uniform — conservation correction happens in Task 5's planner, not here); radius = MeanParticleRadius (uniform in 13b; distribution knobs are speculative — Invariant 10). Field band `[MinRadius, MaxRadius]` computed FROM the drawn population (min periapsis, max apoapsis) — the broadphase reads truth, not the spec's request.

Caps: system-wide count via `MaxDebrisParticles = 2048`; overflow culling lowest-mass-first, ties by ascending id, deterministic (B12), pinned by a test that spawns 2 fields totalling 2400 and asserts exactly which 352 died.

- [ ] Steps: generator (spawn a reference field seed=42, N=8, print every particle's six elements repr()) → failing tests (bit-equality of all 8×6 elements vs generator; same-seed-same-population across two BSC instances; cap culling pin; lazy rails evaluation — `OrbitalMechanics.ToStateVectors(particle.Orbit, t)` on demand, no per-tick cost pin via a Generation-style counter test is NOT required, keep it simple) → implement → full suite → commit `feat(sim): debris data model + seeded deterministic spawn + caps (13b B12)`.

---

### Task 5: Disruption planner — conservation closed-form (pin h)

**Files:**
- Create: `src/Engine.Sim/DisruptionPlanner.cs`
- Create: `tools/gen_disruption_reference.py`
- Test: `tests/Engine.Sim.Tests/DisruptionPlannerTests.cs`

**Interfaces — Produces:**
```csharp
/// <summary>Plans a mass- and angular-momentum-conserving debris ring for
/// a disrupted body: draws N orbits from the seed, then solves the unique
/// minimum-norm per-particle mass assignment matching Σm = M and
/// Σ mᵢ·ℓᵢ = L (4 linear constraints via symmetric 4×4 Lagrange system;
/// closed form, deterministic). PRECISION §46.</summary>
public static class DisruptionPlanner
{
    public static DisruptionPlan PlanRing(CelestialBody target, int particleCount,
        ulong seed, double bandHalfWidthFraction, double timeSeconds);
}
public sealed record DisruptionPlan(DebrisFieldSpec FieldSpec,
    IReadOnlyList<double> ParticleMasses,     // the conservation-corrected masses
    IReadOnlyList<OrbitalElements> ParticleOrbits,
    double PlannedTotalMass, Vec3d PlannedAngularMomentum);
```
Math to pin: target's mass M (from μ/G — G = 6.674e-11 documented, or keep μ-weighted L to avoid G entirely: conserve μ-mass-weighted momentum? NO — use mass from μ/G with G pinned in PRECISION; simpler and honest). ℓᵢ = rᵢ×vᵢ per drawn orbit at spawn time; solve masses m = m̄ + Jᵀλ where J = [1; ℓx; ℓy; ℓz] rows, λ from (JJᵀ)λ = (targets − J m̄), 4×4 symmetric solve (closed-form Cholesky or cofactor — pick one, document). Refuse (throw) if any resulting mass ≤ 0 (band too narrow to conserve) — actionable message suggesting a wider band; deterministic.

- [ ] Steps: generator (reference plan for a Luna-like target: seed 42, N=8, print masses + achieved Σm, ΣL repr()) → failing tests (masses bit-equal generator; Σmᵢ == M to 1e-12 rel; |Σmᵢℓᵢ − L|/|L| < 1e-10 — pin (h)'s bound with margin; negative-mass refusal case) → implement → full suite → commit `feat(sim): DisruptionPlanner — closed-form conservation of mass and angular momentum (13b, pin h)`.

---

### Task 6: `BodyTransaction` + `Commit` + transaction events (B8, B9)

**Files:**
- Create: `src/Engine.Sim/BodyTransaction.cs`
- Modify: `src/Engine.Sim/BodyStateController.cs` (BeginTransaction/Commit, events BodyDestroyed/BodyCreated, event-args records)
- Test: `tests/Engine.Sim.Tests/BodyTransactionTests.cs`

Staged model: the transaction records operations; NOTHING mutates until Commit. Commit (spec §8.2's nine steps, order normative): (1) capture parent-relative states of every affected body/vessel at the tick; (2) build the RESULT hierarchy in staging (using Task 3 internals on a working description, not the live tree); (3–4) recompute SOI + re-derive elements under new μ (reuse the existing eight-check cascade machinery — extract `SetMass`'s predicate into a shared internal that both the single-mutation path and Commit call; message pins stay byte-identical); (5) §8.3 body reparenting by SOI membership with the tree/cycle refusal (`nbody-hierarchy-cycle` id); (6) orphan/reparent vessels (Task 7's entry); (7) validate the RESULT with the Phase 11 validator (serialize staging → `StarSystem.Validate`; any Error refuses) plus B4/eight-check refusals; (8) apply atomically via internals, bump Generation ONCE; (9) `RepredictForBodyChange` for every affected body + fire events (deterministic order: removals pre-order, additions pre-order, then orphanings by vessel registration order).

Atomicity implementation note: validate-then-apply — every possible refusal computed against staging BEFORE the first internal mutator call (the 13a discipline, one level up). `SpawnDebris` staged specs spawn via Task 4's internal on apply.

- [ ] Steps: failing tests — (g) atomicity: a commit failing EACH refusal class (validator error in result; cycle; conservation-planner refusal is Task 5's, not here; membership) leaves the system bit-identical (Snapshot/AssertUnchanged); remove-Luna+spawn-ring commit succeeds, Luna gone from `Bodies`/indexer, field live, events fired in pinned order with pinned args; AddBody fragment on rails becomes a real child with validator-clean elements; RemoveBody with children refuses (children must be removed/reparented in the same transaction) → implement → full suite → commit `feat(sim): BodyTransaction — staged nine-step atomic commit, transaction events (13b B8/B9)`.

---

### Task 7: Orphaning (B13, spec §12, pin k)

**Files:**
- Modify: `src/Engine.Sim/SimulationModeController.cs` (`internal void OrphanVessel(Vessel, string cause)`), `src/Engine.Sim/BodyStateController.cs` (VesselOrphaned event + args)
- Test: `tests/Engine.Sim.Tests/OrphaningTests.cs`

Recipe (spec §12, reusing recon'd paths): LANDED → absolute state via the `LandedState` ω×r branch + `ParentRelativeAttitude` (Vessel.cs:333-337, :380-388); RAILS/PHYSICS → parent-relative state composed to absolute; find the new SOI parent by walking the POST-transaction hierarchy (the same predicate `UpdateSoiParent` uses); `EnterPhysics(state, attitude)` relative to the new parent; `VesselOrphaned(vessel, oldBodyName, cause, state)` raised by BSC post-commit.

- [ ] Steps: failing tests — LANDED vessel on removed body ends PHYSICS with absolute state continuous to 1e-9 INCLUDING the ω×r term (pin k — compare absolute pos/vel just before commit vs just after); orbiting vessel of a removed body reparented to grandparent with continuous state; event args pinned → implement → full suite → commit `feat(sim): vessel orphaning through the chokepoint (13b B13, pin k)`.

---

### Task 8: Band warp rule (B16, spec §9.3, pin l)

**Files:**
- Modify: `src/Engine.Sim/SimulationModeController.cs`
- Test: `tests/Engine.Sim.Tests/DebrisWarpRuleTests.cs`

`public const long MaxDebrisWarpFactor = 100;`. `ClampWarp` gains: any registered RAILS vessel whose `[r_peri, r_apo]` (hyperbolic: current radius) overlaps any active field's `[MinRadius, MaxRadius]` around the same parent → clamp. SMC needs read access to fields WITHOUT calling BSC (one-way rule): BSC hands SMC the live field list at construction? No — BSC is constructed AFTER SMC. Solution (flag as post-ratification decision): `internal void AttachDebrisSource(Func<IReadOnlyList<DebrisField>> source)` on SMC, called once by BSC's ctor (BSC→SMC direction ✓); ClampWarp reads through it (null-safe: no source, no rule). Exact-tick (pin l): when a rails vessel's orbit will ENTER a band it is not yet inside, schedule a crossing event at the `NextRadiusCrossing` tick (existing predictor) whose action is a no-op registration guard + re-clamp happens naturally in `Advance`'s loop; cancel/re-arm on orbit change via the existing `RescheduleTransition` hook points.

- [ ] Steps: failing tests — vessel crossing into a band has warp clamped at the EXACT crossing tick (mirror the Phase 7 forced-entry pin shape: advance at 1e6× across the boundary, assert the clamp applies from precisely the crossing tick); vessel with no overlap unclamped; field around a DIFFERENT parent ignored → implement → full suite → commit `feat(sim): debris band warp rule — exact-tick clamp through ClampWarp (13b B16, pin l)`.

---

### Task 9: Broadphase + bubble promotion (spec §9.4)

**Files:**
- Modify: `src/Engine.Sim/SimulationModeController.cs` (the per-chunk debris pass), `src/Engine.Sim/Debris.cs` (cached intervals)
- Test: `tests/Engine.Sim.Tests/DebrisBroadphaseTests.cs`

Per PHYSICS vessel per `StepBy` call (chunk cadence, before the substep loop): (1) band test per field (one comparison); (2) surviving fields: per-particle radial-interval overlap against the vessel's current radius ± chunk travel bound (precomputed `[r_peri, r_apo]` per rails particle, stored on the particle, sorted-by-periapsis index per field, invalidated on orbit change); (3) survivors within `BubbleRadius = 5.0e4` m of the vessel (rails position evaluated lazily NOW — the only time rails particles cost anything) promote to PHYSICS via internal mutators; particles leaving the bubble + not near any vessel demote to RAILS (`FromStateVectors` under parent μ). Promotion/demotion order: field id then particle id (deterministic). PHYSICS particles integrate in the substep loop alongside the vessel: gravity from parent only (test particles, spec §9.1) + drag if in atmosphere — reuse `PhysicsIntegrator.Step` with a point-mass state (no attitude).

- [ ] Steps: failing tests — a particle 40 km from the vessel's path promotes, integrates, demotes with rails elements matching `FromStateVectors` of its exit state bit-exactly; a field banded away from the vessel costs zero evaluations (pin via a counting hook on a test-only derived... NO — keep honest: assert `Mode` stays Rails and `Orbit` unchanged bit-exact for every particle of a distant field after 10k ticks); sorted-interval index returns exactly the expected candidate set for a constructed fixture → implement → full suite → commit `feat(sim): debris broadphase + bubble promotion, lazy rails evaluation (13b, spec §9.4)`.

---

### Task 10: Swept narrowphase + impulse + DebrisImpact (B14, B17, B18, pins i, j)

**Files:**
- Modify: `src/Engine.Sim/SimulationModeController.cs`, `src/Engine.Sim/Vessel.cs` (CollisionRadius + internal angular-impulse mutator), `src/Engine.Sim/Debris.cs`
- Create: `tools/gen_swept_collision_reference.py`
- Test: `tests/Engine.Sim.Tests/DebrisCollisionTests.cs`

Inside the substep loop at the peak-q position (SimulationModeController.cs:361-380 precedent), for each bubble particle: segment–segment closest approach between the vessel's substep segment (locally tracked previous → current, NOT `Vessel.PreviousPhysicsPosition` — it is chunk-grained, recon) and the particle's substep segment. Closed form: `Δp(t) = Δp₀ + t·Δd`, minimize |Δp(t)|², `t* = clamp(−Δp₀·Δd / Δd·Δd, 0, 1)` (Δd·Δd == 0 → t* = 0, the documented degenerate case); hit iff `|Δp(t*)| < vessel.CollisionRadius + particle.RadiusMeters`.

`public double CollisionRadius { get; }` on Vessel (B18): ctor-derived `sqrt(DragArea/π)` default, settable via the existing mass-properties chokepoint path (find `SetMassProperties` and extend its signature? NO — completed API; add an optional authored value through `MassProperties`? Flag whichever is least invasive as a post-ratification decision; simplest legal: derive-only in 13b, no setter).

On hit (order pinned): linear `Δv = m_d·v_rel/m_v` applied to the vessel; angular `Δω = I⁻¹(r × (m_d·v_rel))` with `r` = closest-approach point − vessel COM rotated into the body frame (Inertia null → skip); particle `MarkConsumedInternal` (removed from field at end of chunk, deterministically); `DebrisImpact` queued (Touchdown pattern — same post-step drain), args: vessel, particle id, field id, impact speed, relative velocity, particle mass, impact point in vessel body coordinates.

- [ ] Steps: generator (closed-form t*, hit distance, Δv, Δω for a 12 km/s reference intercept, repr()) → failing tests — (i) the 12 km/s intercept hits at the correct substep AND a discrete (endpoint-only) test provably misses it (implement the discrete check inside the test to demonstrate, per the spec's regression-pin wording); (j) post-hit linear AND angular momentum match the closed form to 1e-12 (BitConverter-free relative compare); degenerate parallel-motion case returns t*=0 and correct distance; consumed particle gone from the field and the save (Task 12 extends) → implement → full suite → commit `feat(sim): swept debris collision + linear/angular impulse + DebrisImpact (13b B14/B17/B18, pins i/j)`.

---

### Task 11: Ablation + rails forced entry + body impact (B19, spec §9.6)

**Files:**
- Modify: `src/Engine.Sim/SimulationModeController.cs` (particle atmosphere pass in the substep loop), `src/Engine.Sim/Debris.cs`, `src/Engine.Sim/BodyStateController.cs` (crater-from-debris internal path)
- Create: `tools/gen_ablation_reference.py`
- Test: `tests/Engine.Sim.Tests/DebrisAblationTests.cs`

PHYSICS particles in atmosphere: per substep, `dm = −AblationCoefficient · (π·R²) · HeatFluxProxy(ρ, v_air) · dt` (`AblationCoefficient = 1.0e-9` documented gameplay constant — generator-pinned decay curve); below `MinParticleMassKg = 0.1` → removed (burned). Radius shrinks with mass^(1/3) (constant density; document). Surface crossing (touchdown test against `SurfaceRadiusAt`): particles above `CraterMassThresholdKg = 1e9` add a crater via the internal path (CraterScaling from impact speed; B4 bounds apply — an over-bound crater from debris is CLAMPED to the bounds, not refused, flag as post-ratification decision with rationale: mid-step refusal has no caller to hear it); others removed silently. RAILS particles whose periapsis < atmosphere-top/surface radius: forced-entry crossing event per particle (NextRadiusCrossing on its elements), scheduled lazily at spawn/demote, promoting to PHYSICS at the exact tick — the meteor-shower path. Cap scheduling: only particles with sub-boundary periapsis get events (count pinned in tests).

- [ ] Steps: generator (mass-decay reference: ρ profile of the Phase 11 Terra atmosphere, entry at 7.8 km/s, print mass(t) repr() at 10 fixed ticks) → failing tests — decay curve bit-vs-generator… use 1e-12 relative (integration accumulates; document); burn-up removal at the exact substep the threshold crosses; meteor shower: a ring particle with periapsis 5 km inside the atmosphere top promotes at the exact predicted tick under 1e6× warp (the Phase 7 pin shape); debris crater added only above threshold → implement → full suite → commit `feat(sim): debris ablation, exact-tick forced entry, debris craters (13b B19)`.

---

### Task 12: Save v8 (B1, pins m, n)

**Files:**
- Modify: `src/Engine.Sim/SaveGame.cs`
- Test: extend `tests/Engine.Sim.Tests/Phase5Tests.cs`

Version literal 8 (`// v8 (Phase 13b): debris fields (v7: craters+generation+seed)`), reject `!= 8`. `SaveDto` gains `List<DebrisFieldDto>? DebrisFields` (top-level, sibling of Vessels — recon slot). `DebrisFieldDto(int Id, string Parent, ulong Seed, double MinRadius, double MaxRadius, double MaxInclination, List<DebrisParticleDto> Particles)`; `DebrisParticleDto(int Id, string Parent, string Mode, OrbitDto? Orbit, VecDto? Position, VecDto? Velocity, VecDto? PreviousPosition, double MassKg, double RadiusMeters, double DragArea)` — §9.7 "save explicitly" as ruled. Load validates each particle (finite, positive mass/radius — the crater/thruster precedent) and rebuilds through internal mutators in saved order. Post-transaction hierarchies round-trip through the existing BodyDto tree (recon: `BodyDto.From` walks the live tree).

- [ ] Steps: failing tests — (m) byte-identical round trip with a 2048-particle field + craters + a committed transaction (Luna removed); (n) same-seed spawn → save → load → bit-identical particle populations (walk every particle, BitConverter each double); v7 rejected with the house message; hand-corrupted NaN-mass particle rejected on load → implement → full suite → commit `feat(sim): save v8 — explicit debris persistence; v7 rejected (13b B1, pins m/n)`.

---

### Task 13: Rendering — per-patch amplitude, build budget, instanced particles (B5)

**Files:**
- Modify: `src/Engine.Rendering/LodSphere.cs`, `src/Engine.Rendering/LodSphereRenderer.cs`, `src/Engine.Rendering/ForwardRenderer.cs`
- Create: `src/Engine.Rendering/ParticlePacker.cs` (mirroring LineSegmentPacker)
- Test: `tests/Engine.Rendering.Tests/DebrisRenderingTests.cs` + extend `LodCraterInvalidationTests.cs`

**Interfaces — Produces:**
- `LodSphereGeometry` ctor gains `Func<LodPatchId, double>? amplitudeProvider = null`; the three read sites (ProjectedErrorPixels :241-250, horizon :172-173, skirt :454) use `provider?.Invoke(id) ?? _heightAmplitude`.
- `LodSphereRenderer` ctor gains `int patchBuildBudgetPerFrame = 8`; `Draw` builds at most that many missing patches per call, rendering the nearest cached ANCESTOR patch for the rest (fallback lookup by walking `LodPatchId` parents; pure render-side).
- `public unsafe void DrawParticles(ReadOnlySpan<Vector3> cameraRelativePositions, float sizePixels, Vector4 color)` on ForwardRenderer — one `DrawArraysInstanced` quad-per-particle, the DrawPolyline pattern (:465-530).

- [ ] Steps: failing tests — amplitude provider: a patch far from all craters gets the terrain-only bound and (computed via the public error metric if exposed, else the predicate + a build-depth observation) subdivides shallower than the crater patch at equal distance; budget: first Draw builds ≤ 8, second Draw completes the set (observe via the patch cache count — add `internal int CachedPatchCount` if nothing observable exists, flag it); packer unit tests headless (buffer layout pinned); DrawParticles itself is GL-bound — pack-layer tests only, GL half closes at demo/UAT (the 13a precedent, state it in the report) → implement → full suite → commit `feat(rendering): per-patch LOD amplitude, patch-build budget, instanced particle draw (13b B5)`.

---

### Task 14: Demo.Phase13b

**Files:**
- Create: `demos/Demo.Phase13b/` (csproj copying Demo.Phase13a's shape, Program.cs, Phase13bApp.cs); Modify: `SpaceProgram.slnx`

Scenario (addendum §8): load the shared source-tree system.json; player in Luna-crossing Terra orbit. Key `X`: `BeginTransaction` → `DisruptionPlanner.PlanRing(Luna, 1200, seed 0x13B_0000)` → `RemoveBody(Luna)` + `SpawnDebris(plan)` → `Commit` — ring forms; panel shows conservation numbers (planned vs achieved Σm, ΣL from the plan record). Impactor scenario key `B`: Bolide impact commit spawns ejecta field at the impact site + removes the impactor vessel (`Touchdown` handler drives the transaction — Noah's note 3). Fly through the ring: warp clamps (panel names the band + rule); bubble count on panel; a hit tumbles the player (`DebrisImpact` args displayed); ring particles dipping into the atmosphere burn (meteor-shower counter). Rendering: `DrawParticles` for rails particles (positions via lazy evaluation ONLY for particles inside the camera frustum band — simple radial cull, document), bubble/physics particles drawn slightly larger; per-patch amplitude provider wired from crater predicate. Keys follow the Phase13a switch shape; panel follows the house style with the acceptance line and real keys.

- [ ] Steps: scaffold + slnx → implement → `dotnet build` + full suite (unchanged counts) → brief windowed launch if display available (capture stdout resolved-path line; honestly report if headless) → commit `feat(demo): Demo.Phase13b — shatter Luna, ring flythrough, debris hit, meteor shower`.

---

### Task 15: B3 prototype — atan2-form derivation, measured (outside the engine)

**Files:**
- Create: `tools/prototype_atan2_elements.py` (stdlib) + `tools/PROTOTYPE-ATAN2-RESULTS.md`

Implement `FromStateVectors` twice in Python: (1) the engine's current arccos-based derivation (transcribe from src/Engine.Sim/OrbitalMechanics.cs:140-247 operation-for-operation — verify by reproducing 3 existing engine-pinned element sets bit-for-bit first); (2) the atan2 form (ν from atan2(r·v̂ scaled forms), ω via node-vector atan2 — standard well-conditioned formulation). Measure both on: the 13a adversarial circular-apsidal case (~1.5e-8), e ∈ {0, 1e-12, 1e-6, 0.1, 0.9, 0.999}, apsidal and non-apsidal samples; report continuity error of the SetMass-style round trip for each. Deliverable is the RESULTS doc: a table + a one-paragraph recommendation, explicitly listing which existing engine pins would change bits if adopted. NO engine code changes — this feeds Noah's queue-entry decision (B3).

- [ ] Steps: transcription fidelity check (bit-reproduce 3 pinned cases) → implement both → measure → write results doc → commit `tools(prototype): atan2-form elements derivation measured vs arccos (13b B3 — decision input, no engine change)`.

---

### Task 16: PRECISION §46–§48, ARCHITECTURE-NOTES, acceptance sweep

**Files:** `PRECISION.md` (§46 debris: SplitMix64, spawn, broadphase intervals, swept quadratic + degenerates, impulse, ablation constants, conservation solve; §47 transactions: nine-step recipe, staging atomicity, reparenting, orphaning ω×r; §48 save v8 + determinism-across-reload), `ARCHITECTURE-NOTES.md` tail, no new tests.

- [ ] Steps: write entries (house voice, provenance) → sweep: full `dotnet test` recorded; guard test green; `grep -rn "\bfloat\b" src/Engine.Sim/` empty; Demo.Phase11 + Demo.Phase13a still run; pin checklist (g)–(n),(x),(y) → named tests verified to exist → commit `docs(precision,architecture): Phase 13b entries §46–§48; acceptance sweep recorded`.

---

## Self-review record

- Coverage: addendum §3.1→T15; §3.2→T2; §3.3→T13; §3.4→T2; §4/B7→T9/T10/T11 (internal mutator split); §5.1→T3/T6; §5.2→T4 (+T5 conservation); §5.3→T7/T10; §5.4→T8; §5.5→T9/T10; §5.6→T11; §5.7→T12; §8 demo→T14; pins: g→T6, h→T5, i/j→T10, k→T7, l→T8, m/n→T12, x/y→T16 (+T2 guard).
- Order/dependencies: T1→T4/T5 (streams); T3→T6; T4/T5→T6; T6→T7 (commit calls orphan; implement orphan first? T7 after T6 works because T6 stubs step 6 as "no vessels affected" fixtures until T7 lands — NO. Reorder: implement T7's SMC entry BEFORE T6's commit wiring? Simplest: T6 ships with orphaning integrated by depending on T7 — swap execution order to T5, T7, T6. Executor note: run tasks in order 1,2,3,4,5,7,6,8,9,10,11,12,13,14,15,16.
- Type-consistency: SplitMix64/DebrisFieldSpec/DisruptionPlan/CollisionRadius names match across tasks.
- Known unknowns delegated with pointers: Vessel display-orbit internal (T2), CollisionRadius authoring path (T10), CachedPatchCount observability (T13) — each flagged for the queue entry.
