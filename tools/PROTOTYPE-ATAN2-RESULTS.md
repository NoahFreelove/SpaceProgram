# B3 prototype — atan2-form elements derivation, measured vs arccos

Phase 13b, Task 15. Decision input for architect decision B3
(`docs/PROPOSAL-PHASE-13B-INTERFACE-ADDENDUM.md` §3.1, ratified
"prototype-then-rule"). **Tools-only — no engine code was changed.**
Companion script: `tools/prototype_atan2_elements.py` (run it directly for
the full annotated dump; a captured run is also pasted at the bottom of that
file).

## What this is

`OrbitalMechanics.FromStateVectors` (`src/Engine.Sim/OrbitalMechanics.cs:140-247`)
recovers true anomaly and argument of periapsis via `Math.Acos(...)`, clamped
to [-1, 1]. `acos`'s derivative diverges as its argument approaches ±1, so an
input state that lands exactly at an apsis (periapsis or apoapsis — where
`r·v = 0` by definition) amplifies ordinary floating-point rounding noise
into an O(√ε) angular error instead of the O(ε) floor everywhere else. PART
2 of the script implements a standard atan2-based reformulation (Vallado's
`rv2coe` family) of the two affected computations — true anomaly and
argument of periapsis — leaving inclination, RAAN, and everything else in
the function byte-for-byte the same code path. This document reports what
was measured, not a recommendation to ship it.

## Fidelity gate (required before any measurement was trusted)

The arccos Python port must bit-reproduce the engine's own output before
anything downstream counts. Engine-side values were captured with a
temporary xUnit scratch test (`tests/Engine.Sim.Tests/ScratchB3Prototype.cs`
— **not part of this commit, deleted afterward**) that called
`OrbitalMechanics.FromStateVectors` directly and printed every field with
`"R"` (round-trip-exact) formatting; `dotnet test
tests/Engine.Sim.Tests/Engine.Sim.Tests.csproj --filter
FullyQualifiedName~ScratchB3Prototype --logger "console;verbosity=detailed"`,
CPython 3.14, Linux x86-64, 2026-08-05. Comparison is
`struct.pack('<d', x)` equality (the house bit-check pattern), field by
field (a, e, i, Ω, ω, M₀, epoch, μ).

**3 required, covering distinct regimes — all bit-equal:**

| # | Regime | Source |
|---|--------|--------|
| 1 | Moderate ellipse, inclined | `tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs`, `Elliptic_MatchesSciPyReference_1e9Relative`, ~line 167-173 (`r0=(6.8e6, 5.0e5, 2.0e5)`, `v0=(-5.0e2, 7.6e3, 1.0e3)`) |
| 2 | Circular, equatorial, retrograde | same file, `RoundTrip_CircularEquatorialRetrograde`, ~line 260-276 (`position=(0,0,1e7)`, `velocity=(-v,0,0)`, `v=√(μ/1e7)`) |
| 3 | Hyperbolic flyby | same file, `Acceptance_HyperbolicFlyby_MatchesSciPyReference_1e9Relative`, ~line 135-150 (`r0=(7.0e6, 2.0e6, -1.5e6)`, `v0=(3.0e3, 10.5e3, 3.5e3)`) |

All 8 fields bit-equal on all 3 (`a`, `e`, `i`, `Ω`, `ω`, `M₀`, `epoch`, `μ`).
`μ = 3.986004418e14` (Earth) throughout. **FIDELITY GATE: PASS.**

**4 more pins, checked as an extra confidence margin (not required for the
gate, but reused by the migration-cost survey below, so verified first):**
the §B3 circular-apsidal fixture itself (via the real `SetMass` path — see
next section), `CircularEquatorial_RoundTrips_WithPinnedConventions`
(prograde), `RoundTrip_EllipticEquatorialRetrograde`, and one row of
`Acceptance_RoundTrip_ElementsStateElements_1e12Relative(e=0.0001, a=1.2e7)`
at `t=953`. All 4 also bit-equal.

One correction made along the way, left in the script's docstring as a
cautionary note: the first attempt at reproducing the §B3 fixture by hand
(rather than through the real `BodyStateController.SetMass` call) used
`world.Clock.Advance(100)` as "100 seconds" and got a continuity error of
~5e-16 — nowhere near the documented ~1.5e-8. `SimClock.Advance` takes
**ticks**, not seconds (`dt=0.02s` in that fixture ⟹ `t=2.0s`, not `t=100s`);
re-running through the actual `SetMass` call path reproduced the documented
figure exactly (see below). Flagging this because it's exactly the kind of
mistake this task's own "reconstruct the case, don't guess" instruction
exists to catch.

## Measurement: SetMass-style round-trip continuity error

Recipe (mirrors `BodyStateController.SetMass`'s own cascade):
`state = ToStateVectors(elements, t)` under the OLD μ; `elements' =
FromStateVectors(state, μ', t)` under the NEW μ; continuity error is the
relative discontinuity of `ToStateVectors(elements', t)` against the
original `state` (position and velocity separately).

### The §B3 circular-apsidal case (real fixture, real `SetMass` path)

`MuCascadeTests.cs`'s `ShallowMoonSystemJson` (`P`: μ 1.0e16 → 1.05e16;
`Moon`: a=2.0e6 m, e=0, at `t=2.0s` after `Clock.Advance(100)` ticks at
`dt=0.02`) — `SetMass_AllowsChildPeriapsisAboveParentSurface`'s own
legal-case μ, the one PRECISION §44 calls "measured on a circular fixture:
1.6e-8 rad ... ≈3 cm ... 1.5e-8 relative, eight orders outside the bound."

| form   | position error (rel) | velocity error (rel) |
|--------|-----------------------|-----------------------|
| arccos | 1.4901e-08            | 1.5646e-08            |
| atan2  | 4.0979e-16            | 4.6017e-16            |

The arccos figure matches the documented ~1.5e-8 / ~1.6e-8 almost exactly.
atan2 sits at the machine floor — **~8 orders of magnitude better on the
exact case this prototype exists to quantify.**

### Eccentricity grid: e ∈ {0, 1e-12, 1e-6, 0.1, 0.9, 0.999}, apsidal / non-apsidal (synthetic sweep, not an engine pin)

**Provenance, stated up front as it is for the §B3 row above:** unlike
every other fixture in this document, this grid is a **constructed sweep**,
not sourced from an existing engine-pinned test. `a=1.0e7 m`, `i=0.3`,
`Ω=0.4`, `ω=0.6`, `μ: 1.0e12 → 1.05e12` (same 5% bump as the real §B3
fixture) are hand-chosen so eccentricity is the only thing varying across
the grid; no repo test constructs this exact fixture. "Apsidal" = `M₀=0`
(exact periapsis, `r·v=0` by construction); "non-apsidal" = `M₀=1.0`. This
is sufficient for a CONDITIONING comparison specifically (as opposed to a
fidelity claim) because both forms run through the transcriptions the
fidelity gate above already verified bit-for-bit against the real engine —
`to_state_vectors` and the shared upstream half of `FromStateVectors` (r,
v, h, e, a, energy) are the same, gate-checked code for every row here, so
the ONLY thing that can differ between arccos and atan2 on a synthetic
input is the same ν/ω arithmetic already isolated and verified on real
engine pins elsewhere in this document. The synthetic sweep exists only to
reach eccentricity values (1e-12, 1e-6, 0.999) and an apsidal/non-apsidal
split that no single existing test happens to provide together.

**Measured caveat, stated rather than hidden:** for `e=0`, radial velocity
is exactly zero everywhere on the orbit (not only at a distinguished
periapsis point — there isn't one), so *every* sample is apsidal by
construction; two `M₀` values are still shown to demonstrate the point,
not because they represent a genuine apsidal/non-apsidal split. For
`e ≤ 1e-6`, radial velocity is `O(e)` **everywhere**, so even the
`M₀=1.0` "non-apsidal" sample measures as apsidal by a `10⁻⁶`-relative
threshold (`|r·v|/(|r||v|)`) — flagged in the table rather than silently
labeled non-apsidal. Genuine apsidal/non-apsidal separation only becomes
meaningful from `e=0.1` upward in this grid.

| e | sample | r·v /(\|r\|\|v\|) | form | pos err (rel) | vel err (rel) |
|---|--------|---|--------|---------------|---------------|
| 0 | apsidal (M₀=0) | -1.5e-16 | arccos | 3.49e-16 | 2.88e-16 |
| 0 | apsidal (M₀=0) | -1.5e-16 | atan2 | 2.61e-15 | 2.61e-15 |
| 0 | apsidal (M₀=1.0) | 7.5e-17 | arccos | **2.11e-08** | **2.21e-08** |
| 0 | apsidal (M₀=1.0) | 7.5e-17 | atan2 | 6.84e-16 | 5.13e-16 |
| 1e-12 | apsidal | 0.0 | arccos | 2.98e-16 | 4.04e-16 |
| 1e-12 | apsidal | 0.0 | atan2 | 3.90e-16 | 5.56e-16 |
| 1e-12 | non-apsidal¹ | 8.4e-13 | arccos | **1.68e-11** | **1.77e-11** |
| 1e-12 | non-apsidal¹ | 8.4e-13 | atan2 | 6.86e-16 | 5.92e-16 |
| 1e-06 | apsidal | -7.5e-17 | arccos | 3.12e-16 | 2.42e-16 |
| 1e-06 | apsidal | -7.5e-17 | atan2 | 1.36e-15 | 1.22e-15 |
| 1e-06 | non-apsidal¹ | 8.4e-07 | arccos | 1.88e-14 | 1.98e-14 |
| 1e-06 | non-apsidal¹ | 8.4e-07 | atan2 | 3.64e-16 | 3.62e-16 |
| 0.1 | apsidal | -7.6e-17 | arccos | 6.67e-16 | 5.93e-16 |
| 0.1 | apsidal | -7.6e-17 | atan2 | 1.49e-15 | 1.47e-15 |
| 0.1 | non-apsidal | 8.9e-02 | arccos | 3.65e-16 | 2.70e-16 |
| 0.1 | non-apsidal | 8.9e-02 | atan2 | 8.63e-16 | 8.90e-16 |
| 0.9 | apsidal | 0.0 | arccos | 2.25e-15 | 1.12e-15 |
| 0.9 | apsidal | 0.0 | atan2 | 2.25e-15 | 1.12e-15 |
| 0.9 | non-apsidal | 8.9e-01 | arccos | 1.75e-16 | 2.41e-16 |
| 0.9 | non-apsidal | 8.9e-01 | atan2 | 1.05e-16 | 1.87e-16 |
| 0.999 | apsidal | 5.3e-17 | arccos | 1.87e-16 | 2.82e-16 |
| 0.999 | apsidal | 5.3e-17 | atan2 | 2.74e-16 | 2.82e-16 |
| 0.999 | non-apsidal | 9.99e-01 | arccos | 4.82e-14 | 7.83e-14 |
| 0.999 | non-apsidal | 9.99e-01 | atan2 | 2.62e-14 | 4.28e-14 |

¹ measures as apsidal by the `1e-6` threshold despite the `M₀=1.0` label —
see the caveat above. Bold = the row exceeds `1e-10` relative, i.e. a real
(not floor-noise) conditioning failure.

**Reading the grid, including the one place atan2 does not win:**

- Every arccos row that goes noticeably above the ~1e-15 floor (both `e=0`
  rows sharing the apsidal condition, and the `e≤1e-6` "non-apsidal" rows
  that turned out to measure as apsidal) is fixed by atan2 to the floor —
  2 to 8 orders of magnitude improvement, exactly where the apsidal
  condition (`r·v≈0`) actually occurs.
- At `e=0.1, 0.9`, genuinely non-apsidal, **and** at `e=0.9, 0.999` apsidal
  (a real periapsis of a well-formed eccentric orbit, not the circular
  degeneracy), both forms already sit at the machine floor — consistent
  with PRECISION §44's own moderate-eccentricity envelope table (e=0.9:
  ~1e-15/1e-16 there too). Sampling AT the periapsis of a genuinely
  eccentric orbit is not itself a problem for either form; only the
  apsis-of-a-near-circular-orbit case is.
- **One row where atan2 does not win, investigated rather than dropped:**
  at `e=0` (`M₀=0`) and `e=0.1` apsidal, atan2's error (2.6e-15, 1.5e-15) is
  about 4-10x *higher* than arccos's (3.5e-16, 6.7e-16) — still 3+ orders of
  magnitude inside any plausible continuity bound, and dwarfed by the ~1e-8
  failures atan2 fixes elsewhere in the same grid. This reads as ordinary
  floor-level rounding-path noise (the two formulas take different
  arithmetic routes to the same angle; whichever one happens to land
  exactly on a representable value at the last bit "wins" that particular
  row by chance) rather than a systematic regression: atan2 never produces
  a large (>1e-10) error anywhere in the grid, while arccos produces one at
  3 of the 12 rows.
- `e=0.999` non-apsidal is elevated for **both** forms (4.8e-14 arccos,
  2.6e-14 atan2) — smaller than the ~1e-8 apsidal failures, but atan2 does
  not erase it. This is the OTHER conditioning weakness PRECISION §44
  documents (velocity error climbing toward `e→1` because the
  eccentric-anomaly recovery `2·atan2(√(1-e)·sin(ν/2), √(1+e)·cos(ν/2))`
  goes through a division that turns singular near parabolic) — code this
  prototype deliberately left untouched in both forms (out of scope: the
  brief calls out ν and ω only). **atan2 fixes the apsidal/circular
  degeneracy; it does not fix the separate near-parabolic
  eccentric-anomaly singularity.**

## Migration cost: which existing pins would change bits

Ran `from_state_vectors_atan2` on the same 7 engine-pinned fixtures used
above (the 3 required fidelity-gate pins + the 4 extra) and compared
field-by-field against the engine's actual (arccos) output.

| Fixture | Fields that would change bits | Largest relative delta |
|---|---|---|
| Moderate ellipse, inclined | `M₀` | 3.3e-16 |
| Circular equatorial retrograde | *(none)* | — |
| Hyperbolic flyby | `M₀` | 5.6e-17 |
| §B3 circular-apsidal (SetMass) | `M₀` | 5.2e-09 |
| Circular equatorial prograde | *(none)* | — |
| Elliptic equatorial retrograde | *(none)* | — |
| Near-circular non-apsidal (e=1e-4) | `M₀` | 1.2e-12 |

**4 of 7 surveyed pins would change bits; in every case the only field that
moves is `M₀` (mean anomaly), and only because true anomaly is computed by
a different but mathematically equivalent formula upstream of it** — `a`,
`e`, `i`, `Ω`, `ω`, `epoch`, and `μ` are bit-identical on all 7. The
deltas range from 3.3e-16 (last-ulp noise, moderate ellipse) up to 5.2e-9
(the §B3 apsidal case — expected, since that is precisely the row where the
two forms diverge in substance, not just rounding). Any xUnit test that
asserts an exact (`Assert.Equal`/bit-comparison) `MeanAnomalyAtEpoch` after
a `FromStateVectors` call — as opposed to the relative-tolerance
`AssertAngle`/`AssertRelative` helpers `OrbitalMechanicsTests.cs` already
uses for exactly this reason — would need its pinned constant regenerated.
This is a narrower migration surface than "every elements pin in the
suite," but it is real and not zero: `MuCascadeTests.cs`'s
`AssertBitEqual(OrbitalElements, ...)` helper (used across the `SetMass`
test suite) compares every field including `M0` bit-for-bit, so any
`SetMass` test whose fixture re-derives elements through the general
(non-circular) branch would need its expected constants regenerated if
atan2 were adopted engine-side.

## Recommendation (decision input, not advocacy)

The measurements support what B3 already suspected: the arccos form's
conditioning failure is real, large (up to 8 orders of magnitude off the
documented 1e-12 continuity bound), and concentrated exactly where
PRECISION §44 said it would be — states at or near an apsis of a
near-circular orbit, which is the common case for an authored system (a
circular moon is the natural default, and any `SetMass`-style μ change on
its parent forces the re-derivation through that exact degeneracy). The
atan2 reformulation removes that specific failure at the cost of touching
only two computations (true anomaly and argument of periapsis) and leaves
a second, unrelated conditioning weakness (near-parabolic eccentric-anomaly
recovery as `e→1`) completely unaddressed — so it is a partial, not
complete, fix for "elements re-derivation is ill-conditioned in general."
The migration cost is real but narrow: only the mean-anomaly field of
existing pins would change bits, no other field, and the affected pins are
identifiable and enumerable (any bit-exact `M0`/`MeanAnomalyAtEpoch`
assertion after a `FromStateVectors` call, most concentrated in
`MuCascadeTests.cs`'s `AssertBitEqual(OrbitalElements, ...)` helper). Both
paths remain open and neither is free: **document-and-accept** costs
nothing today but leaves the ~1.5e-8 circular-apsidal ceiling as a
permanent, known gap in acceptance pin (c)'s continuity claim; **adopt
engine-side** costs a ratified interface change (Invariant 9), regenerating
every bit-exact mean-anomaly pin the change touches, and re-verifying the
now-untouched near-parabolic weakness is still bounded the same way it is
today — in exchange for closing the one gap this prototype was built to
quantify.
