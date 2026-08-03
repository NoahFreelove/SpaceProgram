# Phase 13a — Mutable Bodies, Craters & Impacts Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bodies become mutable through a second Invariant-7 chokepoint (`BodyStateController`): craters compose onto the analytic surface, `SetMass` runs the μ cascade, everything is generation-counted, saved (v7), and demonstrated by flying an asteroid into Terra.

**Architecture:** Mirror the Phase 4 `Vessel` pattern — `get; private set;` + `internal` mutators on `CelestialBody`, with `BodyStateController` as the only public path. Craters are pure height-function terms (spec §6), never mesh edits. One monotonic `Generation` counter drives all cache invalidation. Design record: `docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md` (RATIFIED) + `docs/PROPOSAL-PHASE-13A-INTERFACE-ADDENDUM.md` (A1–A13, RATIFIED).

**Tech Stack:** C# 13 / net10.0, xUnit, System.Text.Json ("R" round-trip doubles), stdlib-only Python reference generators in `tools/`.

## Global Constraints

- `Engine.Sim` must not contain the token `float` (Invariant 1; enforced by a manual grep audit — keep it clean). *(Amended 2026-08-03 — whole-branch review Task 11's sweep found no automated float-token guard test anywhere in the suite; the enforcement has always been a manual grep, not a test. Correcting the claim above; a source-scan guard test is proposed for Phase 13b.)*
- Engine.Sim is compile-time sealed from tests: NO `InternalsVisibleTo`; tests reach internals only via reflection (pattern: `tests/Engine.Sim.Tests/SystemValidationTests.cs`).
- Exact-double comparisons in tests (`Assert.Equal(expected, actual)` with no tolerance) unless a pin explicitly states a relative bound.
- Reference constants come ONLY from committed stdlib-Python generators (`tools/`), pasted from their `repr()` output with a provenance comment (e.g. `// tools/gen_crater_reference.py, CPython 3.12 stdlib only`). Never hand-typed decimal arithmetic.
- No new NuGet packages. SI units everywhere. Deterministic: no wall-clock, no unseeded RNG (none needed in 13a — `MasterSeed` is stored, never drawn).
- All 653 baseline tests stay green after every task (`dotnet test`, per-project if the solution run flakes).
- Conventional commits; main stays green; commit after every task.
- The 13a public surface is EXACTLY the addendum's §3. Do not add speculative members (Invariant 10). Unlisted details discovered during implementation become numbered post-ratification decisions in the eventual REVIEW-QUEUE entry — note them in your task report.

---

### Task 1: Propagation bit-identity pin (acceptance f) — BEFORE anything mutates

**Files:**
- Create: `tests/Engine.Sim.Tests/Phase13aPropagationPinTests.cs`
- Create: `tools/gen_phase13a_propagation_pin.md` (provenance note, see Step 1)

**Interfaces:**
- Consumes: `StarSystem.LoadFromJsonFile`, `SimClock`, existing Kepler evaluation used by demos (`CelestialBody.Orbit` + the existing absolute-position composition — find the existing helper the demos/tests use to get a body's absolute position at a time; do NOT write a new one).
- Produces: a pin test later tasks must keep green. No code consumed by later tasks.

- [ ] **Step 1: Generate the reference values from CURRENT main (pre-13a)**

Write a temporary xUnit "test" (same trick as the two `[SKIP]` generators already in the suite, e.g. `AttitudeEvidence.Generate`) that loads `demos/Demo.Phase11/system.json`, advances a `SimClock` (dt matching existing tests' convention — check `SimClock` usages in `tests/Engine.Sim.Tests`) to exactly 100 years = `3155760000.0` seconds of sim time (compute the tick count, don't accumulate), evaluates the absolute position and velocity of every body and prints each component via `double.ToString("R")`. Run it once on unmodified main, capture the output, then convert the generator to `Skip = "generator"` like the existing two. Record the source commit (`d360864`) in `tools/gen_phase13a_propagation_pin.md` and in the test's provenance comment.

- [ ] **Step 2: Write the pin test with the captured constants**

```csharp
[Fact]
public void UnmutatedSystem_100YearPropagation_BitIdenticalToPhase12()
{
    var system = StarSystem.LoadFromJsonFile(SystemJsonPath); // resolve like existing tests do
    // ... advance clock to the exact tick, then for each body:
    Assert.Equal(BitConverter.DoubleToInt64Bits(expectedX),
                 BitConverter.DoubleToInt64Bits(actualX));
    // (repeat for all captured components; expected values pasted from Step 1 output)
}
```

- [ ] **Step 3: Run it — must PASS on unmodified code** (it is a pin, not a red test): `dotnet test tests/Engine.Sim.Tests --filter "FullyQualifiedName~Phase13aPropagationPin"`

- [ ] **Step 4: Commit** — `test(sim): pin 100-year propagation bit-identity before 13a mutability lands (acceptance f)`

---

### Task 2: `Crater` record + profile function + reference generator (acceptance a, math half)

**Files:**
- Create: `src/Engine.Sim/Crater.cs`
- Create: `tools/gen_crater_reference.py`
- Test: `tests/Engine.Sim.Tests/CraterProfileTests.cs`

**Interfaces:**
- Consumes: `Engine.Core.Vec3d` (use its EXISTING cross/dot/length members — open `src/Engine.Core/Vec3d.cs` for exact names; add nothing to it).
- Produces (later tasks call these exactly):
  - `public readonly record struct Crater(Vec3d BodyFixedDirection, double RadiusMeters, double DepthMeters, double RimHeightMeters)`
  - `public static class CraterProfile { public const double RimCrestFraction = 0.6; public static double Evaluate(in Crater crater, in Vec3d bodyFixedDirection, double bodyRadiusMeters); }`

- [ ] **Step 1: Write the generator** — `tools/gen_crater_reference.py`, stdlib only, mirroring the house style of `tools/gen_atmosphere_reference.py`. It evaluates the profile below in pure Python floats for the reference crater (RadiusMeters=40000, DepthMeters=8000, RimHeightMeters=2000, body radius 6.371e6) at normalized x ∈ {0.0, 0.15, 0.3, 0.45, 0.6, 0.75, 0.9, 0.999999, 1.0, 1.25} (x converted back to an input direction via θ = x·RadiusMeters/bodyRadius, direction rotated from the crater center in a fixed plane), prints `repr()` of each result in a paste-ready footer.

- [ ] **Step 2: Write failing tests** with the generator's constants:

```csharp
public class CraterProfileTests
{
    // Reference: tools/gen_crater_reference.py (CPython stdlib only), crater
    // R=40000 D=8000 H=2000 on body radius 6.371e6.
    [Theory]
    [InlineData(/* paste (thetaX, thetaY-derived direction components, expected) rows */)]
    public void Profile_MatchesReference(double dirX, double dirY, double dirZ, double expected)
    {
        var crater = new Crater(new Vec3d(1, 0, 0), 40000.0, 8000.0, 2000.0);
        double h = CraterProfile.Evaluate(crater, new Vec3d(dirX, dirY, dirZ), 6.371e6);
        Assert.Equal(expected, h); // exact
    }

    [Fact] public void Center_IsMinusDepth() { /* x=0 → exactly -8000.0 */ }
    [Fact] public void Crest_IsRimHeight() { /* x=0.6 → exactly +2000.0 */ }
    [Fact] public void AtAndBeyondRim_IsExactlyZero() { /* x=1.0 and x=1.25 → 0.0, bit-exact */ }
    [Fact] public void Antipode_IsZero() { /* direction = -center → 0.0 */ }
}
```

- [ ] **Step 3: Run to verify FAIL** (Crater type not defined).

- [ ] **Step 4: Implement** `src/Engine.Sim/Crater.cs`:

```csharp
namespace Engine.Sim;

/// <summary>An analytic crater term composed onto a body's height function
/// (spec §6, addendum A3–A5). Deterministic and pure; the drawn ground and
/// the physics ground read the same composition by construction.</summary>
public readonly record struct Crater(
    Vec3d BodyFixedDirection, double RadiusMeters,
    double DepthMeters, double RimHeightMeters);

/// <summary>Addendum A3: piecewise-smoothstep radial profile, C1 everywhere,
/// exactly zero at and beyond RadiusMeters. PRECISION §43.</summary>
public static class CraterProfile
{
    public const double RimCrestFraction = 0.6;

    public static double Evaluate(in Crater crater, in Vec3d bodyFixedDirection,
                                  double bodyRadiusMeters)
    {
        // θ via Atan2(|u×v|, u·v): numerically stable at small angles (A3).
        double theta = /* Atan2 of cross-length and dot, using Vec3d's members */;
        double x = theta * bodyRadiusMeters / crater.RadiusMeters;
        if (x >= 1.0) return 0.0;
        const double c = RimCrestFraction;
        if (x < c)
        {
            double t = x / c;
            double s = t * t * (3.0 - 2.0 * t);
            return -crater.DepthMeters + (crater.DepthMeters + crater.RimHeightMeters) * s;
        }
        else
        {
            double t = (x - c) / (1.0 - c);
            double s = t * t * (3.0 - 2.0 * t);
            return crater.RimHeightMeters * (1.0 - s);
        }
    }
}
```

The generator (Step 1) must implement EXACTLY this arithmetic, operation-for-operation, so Python's IEEE doubles reproduce C#'s bit-for-bit.

- [ ] **Step 5: Run tests → PASS.** Also run the full Sim project once.
- [ ] **Step 6: Commit** — `feat(sim): Crater record + C1 piecewise-smoothstep profile, reference-pinned (13a A3)`

---

### Task 3: `CelestialBody` mutability retrofit + crater composition (acceptance a, cap rule)

**Files:**
- Modify: `src/Engine.Sim/CelestialBody.cs`
- Test: `tests/Engine.Sim.Tests/CelestialBodyMutabilityTests.cs`

**Interfaces:**
- Consumes: `Crater`, `CraterProfile.Evaluate` (Task 2).
- Produces (later tasks call these exactly):
  - Properties `GravitationalParameter`, `Orbit`, `Atmosphere`, `SoiRadius` become `{ get; private set; }`; new `public IReadOnlyList<Crater> Craters => _craters;`
  - `public const int MaxCratersPerBody = 64;`
  - `internal void SetGravitationalParameterInternal(double mu)`
  - `internal void SetOrbitInternal(in OrbitalElements elements)`
  - `internal void SetAtmosphereInternal(AtmosphereModel? atmosphere)` — dumb setter; ALSO nulls `AtmosphereSpecies` (A8). Make `AtmosphereSpecies` `{ get; private set; }` for this.
  - `internal void SetSoiRadiusInternal(double soiRadius)`
  - `internal void AddCraterInternal(in Crater crater)` — enforces the cap.
  - `SurfaceRadiusAt` gains the crater sum; `HasElevatedSurface` includes `_craters.Count > 0`.
- Mutators are DUMB (no validation) — mirroring `Vessel`'s doc comment at `Vessel.cs:21-28`; the chokepoint validates (Task 5/6). Copy that comment's intent onto the mutator group.

- [ ] **Step 1: Write failing tests.** Internal mutators need reflection (house pattern — see `SystemValidationTests.cs` for the helper style; `in`-parameter methods invoke fine with a boxed struct):

```csharp
public class CelestialBodyMutabilityTests
{
    // Build bodies via StarSystem.LoadFromJson with a minimal inline system —
    // same pattern the validation tests use. No InternalsVisibleTo, ever.

    [Fact] public void SurfaceRadiusAt_ComposesCraterProfile()
    { /* airless body, one crater via reflection AddCraterInternal;
         SurfaceRadiusAt(center) == Radius - 8000.0 exactly;
         SurfaceRadiusAt(direction outside rim) == Radius exactly */ }

    [Fact] public void SurfaceRadiusAt_SeaLevelClampsAfterCraters()
    { /* body with SeaLevelAltitude=0: crater floor floods to Radius (A5) —
         SurfaceRadiusAt(center) == Radius exactly; rim still Radius+rimterm */ }

    [Fact] public void HasElevatedSurface_TrueWithCraters() { /* A6 */ }

    [Fact] public void CraterCap_DropsSmallestRadius_TiesOldestFirst()
    { /* add 64 craters radius 1000..64000, then add radius 500 → the 500 one
         is dropped (it is smallest), count stays 64;
         then add radius 100000 → crater with radius 1000 dropped;
         two equal-smallest → the earlier-inserted one goes (A4) */ }

    [Fact] public void CraterOrder_IsCompositionOrder_InOverlap()
    { /* two overlapping craters; assert sum evaluated in list order —
         compare against manual CraterProfile sum in that order */ }

    [Fact] public void Mutators_AreInternal_NotPublic()
    { /* reflection: assert the five mutators exist, are internal (IsAssembly),
         and no public setter exists on the five properties */ }
}
```

- [ ] **Step 2: Run → FAIL.**
- [ ] **Step 3: Implement.** Property conversion is mechanical (`get;` → `get; private set;`). Crater storage `private readonly List<Crater> _craters = [];`. Composition in `SurfaceRadiusAt` (addendum §3.1 — clamp AFTER the crater sum):

```csharp
public double SurfaceRadiusAt(in Vec3d bodyFixedDirection)
{
    double solid = Radius + (Terrain?.HeightAt(bodyFixedDirection) ?? 0.0);
    for (int i = 0; i < _craters.Count; i++)
        solid += CraterProfile.Evaluate(_craters[i], bodyFixedDirection, Radius);
    return SeaLevelAltitude is { } sea ? Math.Max(solid, Radius + sea) : solid;
}
```

Cap enforcement (A4 — strict `<` keeps the oldest smallest as the drop target; removal preserves remaining order):

```csharp
internal void AddCraterInternal(in Crater crater)
{
    _craters.Add(crater);
    if (_craters.Count <= MaxCratersPerBody) return;
    int drop = 0;
    for (int i = 1; i < _craters.Count; i++)
        if (_craters[i].RadiusMeters < _craters[drop].RadiusMeters) drop = i;
    _craters.RemoveAt(drop);
}
```

- [ ] **Step 4: Run task tests AND the full solution** (`dotnet test`) — the retrofit must not disturb anything. Expected: task tests PASS, 653 baseline PASS, Task 1 pin PASS.
- [ ] **Step 5: Commit** — `feat(sim): CelestialBody mutability retrofit — private setters, internal mutators, crater composition + cap (13a A4–A7)`

---

### Task 4: `CraterScaling` (A11)

**Files:**
- Create: `src/Engine.Sim/CraterScaling.cs`
- Modify: `tools/gen_crater_reference.py` (add a scaling section)
- Test: `tests/Engine.Sim.Tests/CraterScalingTests.cs`

**Interfaces:**
- Consumes: `Crater` (Task 2).
- Produces: `public static class CraterScaling { public static Crater FromImpact(in Vec3d bodyFixedDirection, double impactorMassKg, double impactSpeed, double surfaceGravity); }`

- [ ] **Step 1: Extend the generator**: `E = 0.5*m*v*v`; `R = K * (E/g) ** 0.25` with `K = 1.0e-2` (gives R ≈ 46.6 km for m=2.5e15 kg, v=18000 m/s, g=9.81 — the spec §14 example lands in the tens-of-km class as the addendum requires); `depth = R/5`; `rim = depth/4`. Print `repr()` values for that reference impactor plus two more (m=1e12 v=11000 g=9.81; m=5e14 v=30000 g=3.7).
- [ ] **Step 2: Failing tests** — three `InlineData` rows pasted from the generator, exact equality; plus `Direction_IsPassedThrough`.
- [ ] **Step 3: Implement** exactly the generator's arithmetic:

```csharp
/// <summary>Gravity-regime impact scaling (addendum A11): R = K·(E/g)^(1/4).
/// Order-of-magnitude physics tuned for legibility, not research fidelity —
/// constants + provenance in PRECISION §43. Game decides whether to call it.</summary>
public static class CraterScaling
{
    public const double RadiusCoefficient = 1.0e-2;   // K
    public const double DepthToRadiusRatio = 0.2;     // depth = R/5
    public const double RimToDepthRatio = 0.25;       // rim = depth/4

    public static Crater FromImpact(in Vec3d bodyFixedDirection,
        double impactorMassKg, double impactSpeed, double surfaceGravity)
    {
        double energy = 0.5 * impactorMassKg * impactSpeed * impactSpeed;
        double radius = RadiusCoefficient * Math.Pow(energy / surfaceGravity, 0.25);
        double depth = radius * DepthToRadiusRatio;
        return new Crater(bodyFixedDirection, radius, depth, depth * RimToDepthRatio);
    }
}
```

- [ ] **Step 4: Run → PASS.**
- [ ] **Step 5: Commit** — `feat(sim): CraterScaling gravity-regime helper, reference-pinned (13a A11)`

---

### Task 5: `BodyStateController` — Generation, AddCrater, SetAtmosphere (A8, A9-subset)

**Files:**
- Create: `src/Engine.Sim/BodyStateController.cs`
- Modify: `src/Engine.Sim/CelestialBody.cs` (ONLY if atmosphere-validation extraction is needed — see Step 3)
- Test: `tests/Engine.Sim.Tests/BodyStateControllerTests.cs`

**Interfaces:**
- Consumes: Task 3 mutators; `StarSystem`, `SimClock`, `SimulationModeController` (existing).
- Produces (Tasks 6–10 rely on these exactly):
  - `public sealed class BodyStateController` with ctor `(StarSystem system, SimClock clock, SimulationModeController vessels, ulong masterSeed)` — throws `ArgumentNullException` on null system/clock/vessels.
  - `public long Generation { get; }` (starts 0), `public ulong MasterSeed { get; }`
  - `public void AddCrater(CelestialBody body, in Crater crater)`
  - `public void SetAtmosphere(CelestialBody body, AtmosphereModel? atmosphere)`
  - `internal void RestoreGenerationInternal(long generation)` (for SaveGame, Task 8)

- [ ] **Step 1: Failing tests:**

```csharp
[Fact] public void Generation_StartsAtZero_BumpsPerMutation()
{ /* AddCrater → 1; SetAtmosphere → 2 */ }

[Fact] public void AddCrater_Validates_Refuses_Atomically()
{ /* non-unit direction, non-finite/non-positive radius, negative depth or rim
     → ArgumentException; body.Craters unchanged; Generation unchanged.
     Unit-direction check: |dir·dir − 1| must be exactly 0 after normalizing?
     NO — require the caller to pass a unit vector and validate
     Math.Abs(dir.LengthSquared() - 1.0) <= 1e-12 (documented band, same
     spirit as the species-sum band; note it for the PRECISION entry). */ }

[Fact] public void AddCrater_ForeignBody_Throws()
{ /* a body from a DIFFERENT StarSystem instance → ArgumentException */ }

[Fact] public void SetAtmosphere_NullsSpecies_AndBumps()
{ /* body with Phase 12 species (load the venera-style inline JSON):
     SetAtmosphere(body, new AtmosphereModel(...)) → AtmosphereSpecies null (A8),
     Atmosphere replaced, Generation bumped */ }

[Fact] public void SetAtmosphere_RerunsCtorValidation_RefusesAtomically()
{ /* atmosphere whose TopAltitude violates the ctor's terrain/sea-level/
     physics-altitude checks (CelestialBody.cs:33-43, 98-109) → throws,
     body bit-unchanged (old atmosphere AND species intact), no bump */ }
```

- [ ] **Step 2: Run → FAIL.**
- [ ] **Step 3: Implement.** Chokepoint validates, THEN calls dumb mutators (Vessel precedent). For A8's re-validation: extract the constructor's atmosphere checks (`CelestialBody.cs:33-43` + the physics-altitude-vs-atmosphere-top part of `:98-109`) into a `private static void ValidateAtmosphereAgainst(...)` reused by ctor and by a new internal `CelestialBody.ValidateAtmosphereCandidateInternal(AtmosphereModel? candidate)` the controller calls BEFORE mutating — behavior of the constructor must stay bit-identical (all 653 tests are the oracle; the validator's message pins especially — do not alter any exception message text).
- [ ] **Step 4: Run task tests + full `dotnet test` → all PASS.**
- [ ] **Step 5: Commit** — `feat(sim): BodyStateController chokepoint — Generation, AddCrater, SetAtmosphere (13a A8/A9)`

---

### Task 6: `SetMass` μ cascade + refusal + `RepredictForBodyChange` (acceptance c, d; A10)

**Files:**
- Modify: `src/Engine.Sim/BodyStateController.cs`
- Modify: `src/Engine.Sim/SimulationModeController.cs` (ONE new public method)
- Test: `tests/Engine.Sim.Tests/MuCascadeTests.cs`

**Interfaces:**
- Consumes: `OrbitalMechanics.ToStateVectors`/`FromStateVectors` (existing — check exact signatures in `src/Engine.Sim/OrbitalMechanics.cs`), `CelestialBody.LaplaceSoiRadius` (existing static), Task 3 mutators, `SimulationModeController.SetRailsOrbit` (existing public).
- Produces:
  - `public void SetMass(CelestialBody body, double gravitationalParameter)` on `BodyStateController`.
  - `public void RepredictForBodyChange(CelestialBody body)` on `SimulationModeController` — cancels and reschedules the transition prediction of EVERY registered vessel (the deterministic superset; per-vessel filtering is an optimization 13a does not need). Reuse the existing private cancel-then-recompute path (`RescheduleTransition`, `SimulationModeController.cs:519-554`).

- [ ] **Step 1: Failing tests:**

```csharp
[Fact] public void SetMass_RederivesChildElements_AbsoluteStateContinuous()
{ /* parent with two children + a rails vessel around the parent; capture
     absolute pos/vel of each child & vessel at tick T; SetMass(parent, 1.05·μ);
     re-evaluate at the SAME tick → relative difference < 1e-12 per pin (c).
     Also: each child's Orbit.GravitationalParameter == new μ exactly. */ }

[Fact] public void SetMass_SoiRadius_BitEqualsLaplace()
{ /* pin (d): child.SoiRadius == LaplaceSoiRadius(child.Orbit.SemiMajorAxis,
     child.μ, newParentμ) — BitConverter.DoubleToInt64Bits equality.
     LaplaceSoiRadius internal? → reflection, house pattern. */ }

[Fact] public void SetMass_RefusesMembershipChange_Atomically()
{ /* shrink μ so a child's apoapsis exceeds the recomputed parent SOI →
     InvalidOperationException; EVERYTHING bit-unchanged: parent μ, every
     child's elements & SoiRadius, Generation (13b pin (g) applied early). */ }

[Fact] public void SetMass_RefusesVesselMembershipChange()
{ /* rails vessel near the SOI edge; μ change that would strand it outside →
     refuse, atomic */ }

[Fact] public void SetMass_Bumps_And_Repredicts()
{ /* scheduled SOI-transition event exists for a rails vessel; after SetMass
     the old handle is cancelled and a new one scheduled (observe via
     SimulationModeController.Scheduler's public surface / handle semantics) */ }

[Fact] public void SetMass_LandedVessel_Unaffected()
{ /* LANDED vessel's body-fixed position bit-identical through SetMass */ }
```

- [ ] **Step 2: Run → FAIL.**
- [ ] **Step 3: Implement** the addendum §3.6 recipe VERBATIM — capture → refuse → apply → re-derive → bump → repredict. Refusal predicate (all computed BEFORE any mutation):
  - each direct child's `[r_peri, r_apo]` must stay strictly inside the recomputed parent `SoiRadius` (elliptic children; `r_apo = a(1+e)`);
  - each rails vessel parented to `body`: same interval check; hyperbolic rails vessel: current radius check only;
  - each physics/rails vessel parented to `body`'s PARENT: current distance to `body` must stay ≥ the recomputed `body.SoiRadius` (no silent capture);
  - the constructor's physics-altitude semantic checks (`CelestialBody.cs:98-109`) re-evaluated against the new SOI values for `body` and every child.
  Application order (spec §8.2 subset): `SetGravitationalParameterInternal(body)` → per-child `SetOrbitInternal(FromStateVectors(captured, μ'))` + `SetSoiRadiusInternal(Laplace…)` → `SetSoiRadiusInternal(body, Laplace…)` → rails vessels re-derived via `vessels.SetRailsOrbit(...)` (state vectors captured at the tick, elements under μ') → `Generation++` → `vessels.RepredictForBodyChange(body)`.
- [ ] **Step 4: Run task tests + full `dotnet test` → PASS** (Task 1 pin especially).
- [ ] **Step 5: Commit** — `feat(sim): SetMass mu cascade — state-vectors-invariant re-derivation, atomic refusal, repredict (13a A10, pins c/d)`

---

### Task 7: `Touchdown` event on `SimulationModeController` (A9)

**Files:**
- Modify: `src/Engine.Sim/SimulationModeController.cs`
- Test: `tests/Engine.Sim.Tests/TouchdownEventTests.cs`

**Interfaces:**
- Consumes: the existing touchdown snap path in `StepBy` (`SimulationModeController.cs:~376-381`).
- Produces (Demo task consumes):
  - `public readonly record struct TouchdownEventArgs(Vessel Vessel, CelestialBody Body, Vec3d BodyFixedDirection, double TouchdownSpeed, double VesselMassKg, SimTime Tick);`
  - `public event Action<TouchdownEventArgs>? Touchdown;` — queued during the step, raised AFTER all vessel state is settled at the end of `StepBy` (deterministic order = registration order). This placement means handlers may safely call `BodyStateController` mutators without re-entering a mid-step controller.

- [ ] **Step 1: Failing test** — reuse an existing landing-test setup (search `tests/Engine.Sim.Tests` for tests exercising `EnterLanded`/touchdown, e.g. the Phase 7/9b landing suites, and copy their scaffolding): drop a vessel, step to touchdown, assert exactly one event with the exact `BodyFixedDirection` == `Vessel.LandedBodyFixedPosition` normalized, `TouchdownSpeed` == `Vessel.TouchdownSpeed`, correct tick. Second test: handler calls `bodies.AddCrater(...)` inside the event without throwing, and `Generation` bumps.
- [ ] **Step 2: Run → FAIL.**  **Step 3: Implement** (queue `List<TouchdownEventArgs>` field, drain at end of `StepBy`).  **Step 4: Full `dotnet test` → PASS.**
- [ ] **Step 5: Commit** — `feat(sim): Touchdown event, raised post-step with physics numbers attached (13a A9)`

---

### Task 8: Save v7 (A1; acceptance a save-half, byte-identical round trip)

**Files:**
- Modify: `src/Engine.Sim/SaveGame.cs`
- Test: extend the existing save test file (find it: `grep -l "Unsupported save version" tests/Engine.Sim.Tests` → the SaveGame test suite)

**Interfaces:**
- Consumes: `BodyStateController` (Tasks 5–6), `CelestialBody.Craters`, `RestoreGenerationInternal`.
- Produces: v7 save format. Save/Load gain a `BodyStateController` parameter — follow the EXISTING signature style in `SaveGame.cs` (this is the A1-implied API change; note the exact final signatures in your task report as a post-ratification decision line).

- [ ] **Step 1: Failing tests:**
  - `SaveV7_RoundTrip_ByteIdentical` — system with 3 craters on two bodies (one overlapping pair, order-sensitive), a runtime-changed μ, a replaced atmosphere, Generation=5, MasterSeed=0xDEADBEEFCAFEF00D: save → load → save; `Assert.Equal(bytes1, bytes2)` byte-for-byte.
  - `SaveV7_RestoresCraterOrder_GenerationAndSeed` — loaded system's crater lists in exact order; `Generation == 5`; `MasterSeed` exact.
  - `SaveV6_Rejected` — take an existing v6 fixture (or serialize with version forced via a captured v6 string), expect `InvalidDataException` with message matching the existing `"Unsupported save version {n}."` shape.
- [ ] **Step 2: Run → FAIL.**  **Step 3: Implement:** version literal 6→7 (comment: `// v7 (Phase 13a): craters + generation + masterSeed (v6: attitude)`); `SaveDto` gains `long Generation`, `ulong MasterSeed`; `BodyDto` gains `List<CraterDto>? Craters` with `CraterDto(VecDto Direction, double Radius, double Depth, double RimHeight)` using the existing `VecDto`; load applies craters via `AddCraterInternal` in order and restores Generation/MasterSeed. Rejection: `if (dto.Version != 7) throw ...` (same line, same message shape).
- [ ] **Step 4: Full `dotnet test` → PASS.**  Existing save tests will need the new parameter threaded — mechanical, keep their assertions untouched.
- [ ] **Step 5: Commit** — `feat(sim): save v7 — craters, generation, master seed; v6 rejected, no migration (13a A1)`

---

### Task 9: LOD invalidation surface (acceptance b, e; A12)

**Files:**
- Modify: `src/Engine.Rendering/LodSphere.cs`
- Modify: `src/Engine.Rendering/LodSphereRenderer.cs` (locate it: `grep -rl "LodPatchId" src/Engine.Rendering` — it caches GL buffers per patch id)
- Test: `tests/Engine.Rendering.Tests/LodCraterInvalidationTests.cs`

**Interfaces:**
- Consumes: `LodPatchId`, `LodSphereGeometry` (existing, `LodSphere.cs:10-16, 86-88`).
- Produces (Demo consumes):
  - `public static bool PatchIntersectsCap(in LodPatchId id, in Vec3d capCenterBodyFixed, double capAngularRadius)` on `LodSphereGeometry` — pure predicate: does the patch's angular bounds intersect the spherical cap? Conservative (may return true for near-misses; must NEVER return false for a real intersection — assert this property in tests by sampling patch corner directions).
  - On the renderer: `public int InvalidatePatchesWithin(in Vec3d capCenterBodyFixed, double capAngularRadius)` — drops cached patch buffers whose id satisfies the predicate; returns the count dropped (the count-pin for acceptance (e)).
- NOTE (A12 naming): the addendum sketched `PatchesIntersecting(...) → list`; the predicate + counting-drop form implements the same ask with a testable count. Record as a post-ratification decision line.

- [ ] **Step 1: Failing tests:** (rendering tests run headless against geometry/predicate only — follow the existing `Engine.Rendering.Tests` style, no GL context for the predicate; for the renderer hook, use whatever fake/stub pattern the existing 118 tests use for buffer-cache logic, or test the cache bookkeeping class directly if the renderer separates it.)
  - predicate: a cap centered on a face center at depth 3 intersects exactly the expected ids (enumerate a small fixed set by construction, pin the count);
  - conservativeness: for 200 deterministic sample directions inside the cap (fixed seed-free grid), the patch containing each direction satisfies the predicate;
  - vertices-vs-surface (acceptance b, math half): build a patch mesh via `LodSphereGeometry` with a height function that includes a crater term; every vertex radius equals `radius + heightFunction(dir)` exactly (this pins that LOD vertices sample the composed surface — the same function physics reads).
- [ ] **Step 2: Run → FAIL.**  **Step 3: Implement.**  **Step 4: Full `dotnet test` → PASS.**
- [ ] **Step 5: Commit** — `feat(rendering): crater-scoped LOD patch invalidation — pure cap predicate + counted drop (13a A12, pins b/e)`

---

### Task 10: Demo.Phase13a

**Files:**
- Create: `demos/Demo.Phase13a/Demo.Phase13a.csproj`, `demos/Demo.Phase13a/Program.cs`, `demos/Demo.Phase13a/Phase13aApp.cs`
- Modify: `SpaceProgram.slnx` (add the project — copy the exact XML shape of the Demo.Phase11 entry)

**Interfaces:**
- Consumes: everything above + `Demo.Common` (`FlightOrbitContext`, `SystemDisplay`), Demo.Phase11's app scaffolding (copy its csproj shape and app skeleton — same Silk.NET/ImGui wiring).

- [ ] **Step 1: Scaffold the project** from Demo.Phase11's csproj (same TargetFramework, LangVersion, references + Demo.Common). Add to `SpaceProgram.slnx`. Build.
- [ ] **Step 2: Implement the scenario:** load the source-tree `demos/Demo.Phase11/system.json` (reuse Phase11's source-tree path resolution — print the resolved path); construct `SimClock`, `SimulationModeController`, `BodyStateController` (masterSeed: `0x13A_C0FFEE`); spawn the PLAYER vessel in low Terra orbit AND an impactor vessel (`MassKg = 2.5e15`, no thrusters) on a Terra-intersecting trajectory (set rails elements whose periapsis is below the surface; auto-switching drives entry — the spec §4 "you can fly one into Terra today" path). Subscribe `Touchdown`: if the touching vessel is the impactor, `CraterScaling.FromImpact(...)` → `bodies.AddCrater(Terra, crater)` → `renderer.InvalidatePatchesWithin(...)` — the crater appears where it hit.
- [ ] **Step 3: ImGui panel** (Demo.Phase11 house style): resolved system path, `Generation`, per-body crater count + newest crater dimensions, Terra `SoiRadius` live, impactor state (mode, altitude, speed), touchdown numbers after impact, and the acceptance line: `13a: impact -> crater -> land in it. Keys: [W] warp [T] target view [L] land-assist off/on`. Keep keys consistent with what Demo.Phase11/Phase9b actually use — copy their handler shape.
- [ ] **Step 4: Run it** (`dotnet run --project demos/Demo.Phase13a`), watch impact → crater → fly down and land inside the bowl. Fix what's broken until the loop works.
- [ ] **Step 5: Commit** — `feat(demo): Demo.Phase13a — asteroid impact, crater formation, land in the crater`

---

### Task 11: PRECISION §43–§45, ARCHITECTURE-NOTES, acceptance sweep

**Files:**
- Modify: `PRECISION.md` (append §43, §44, §45 — addendum §6 contents: §43 crater profile/cap/scaling constants + the unit-direction 1e-12 band; §44 μ cascade recipe, refusal predicate, continuity bound, SoiRadius recomputation; §45 save v7 + version-rejection precedent chain)
- Modify: `ARCHITECTURE-NOTES.md` (5–15 line tail entry: the second chokepoint, generation counting, craters-as-height-terms, what is deferred to 13b)
- Test: none new — this task RUNS the sweep

- [ ] **Step 1: Write the three PRECISION entries** (follow §41/§42's voice: decision, why, exact numbers, generator provenance).
- [ ] **Step 2: Write the ARCHITECTURE-NOTES entry.**
- [ ] **Step 3: Acceptance sweep** — run and record actual output for the report:
  - `dotnet test` → expect 653 + all new tests green, 0 failed;
  - `grep -rn "float" src/Engine.Sim/` → empty (pin y);
  - `dotnet run --project demos/Demo.Phase11` still loads (no schema drift);
  - every 13a pin (a)–(f) named to its test in a checklist.
- [ ] **Step 4: Commit** — `docs(precision,architecture): Phase 13a entries §43–§45 + notes; acceptance sweep recorded`

---

## Self-review record

- **Spec coverage:** addendum §3.1→Tasks 2–3; §3.2→3; §3.3→5–6; §3.4→7; §3.5→4; §3.6→6; §3.7→6 (repredict) + 9 (LOD) + 10 (demo re-read on Generation); §3.8→8; §3.9→no-op (asserted by not touching the validator — corpus tests are the guard); §5 pins: (a)→2/3/8, (b)→9/10, (c)(d)→6, (e)→9, (f)→1, (x)(y)→11. Demo→10. PRECISION→11.
- **Type consistency:** `Crater`/`CraterProfile.Evaluate`/`CraterScaling.FromImpact`/`BodyStateController` members/`TouchdownEventArgs`/`RestoreGenerationInternal`/`InvalidatePatchesWithin` names match across tasks.
- **Known unknowns delegated with pointers, not placeholders:** Vec3d member names (Task 2), `OrbitalMechanics` signatures (Task 6), SaveGame API threading (Task 8), renderer cache class (Task 9) — each task names the exact file to read first.
