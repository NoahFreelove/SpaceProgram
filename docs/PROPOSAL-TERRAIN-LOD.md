# Near-Surface Visuals & Analytic Terrain — LOD sphere + optional heightfield (PROPOSAL v1)

Status: **BOTH STAGES SHIPPED AND PASSED. Stage 1 = Phase 9 (rounds
1 & 2 UAT PASS, Noah, 2026-07-16); stage 2 = Phase 9b incl. the
sea-level addendum (UAT PASS, Noah, 2026-07-16) — all queued decisions
ratified, see REVIEW-QUEUE.** Original proposal text below
(review-corrected revision).
Adversarially reviewed before reaching Noah (wf_38cbf671-bbe, 55
agents): 26 raw findings, 9 distinct confirmed — all corrected in this
revision and marked *(review-corrected)* where substantive; outcome
logged in REVIEW-QUEUE.

## Why now

This is the last Noah-originated open question on the queue: the
Phase 7 UAT observation logged as "near-surface terrain/LOD visuals"
(REVIEW-QUEUE, Phase 6 deferral list). The other open question from
that pair — the 4x physics warp cap — shipped as Phase 6 round 2.

The evidence that the current rendering is at its limit is already in
the tree, as a workaround: every body is one fixed-tessellation
UV-sphere, and Demo.Phase7 had to quadruple it after a UAT failure —

- 64×32 faces sag up to **~7.7 km** below the analytic sphere (the
  mid-edge sagitta; face centers dip up to ~2× that), so a LANDED
  vessel (exactly ON the analytic surface) visibly floated (Noah's
  UAT). 256×128 brings the mid-edge sag to ~500 m and the demo hides
  the last meters with a cosmetic "ground ring" (Phase7App.cs ~113).
  Demo.Phase8 inherited the same 256×128 workaround.
- The sag scales with body radius and NOTHING fixes it globally: a
  tessellation with sub-meter mid-edge sag at R=6.371e6 needs ~5,600
  segments — ~16 million vertices *(review-corrected from a ~10×
  overstatement)* — absurd from orbit, while 256×128 is already wrong
  at both ends: chunky silhouette up close, wasted vertices from far.

A fixed-tessellation sphere cannot serve a game whose camera runs from
5 m to 1e11 m (the Phase 1 architecture test's own range). The fix is
the standard one: **level-of-detail patches that converge to the
analytic surface exactly where the camera looks**. Terrain HEIGHT is
then a strictly additive option on top of the same machinery — which
is why both live in one proposal but are gated separately.

## What already exists and is NOT touched

- The Invariant-2 camera-relative chokepoint — patches reuse it
  unchanged (per-patch double origin through THE function; vertex
  floats are patch-LOCAL offsets, never world-space).
- Reversed-Z / FP32 / infinite-far depth (Invariant 4) — untouched.
- `BodyRotation.ToBodyFixed/ToParentRelative` — stage 2's height
  lookups and the render-side patch composition both ride the existing
  body-fixed frame math (one NEW composition site render-side — see
  the rotation bullet in stage 1; *review-corrected*: the draft
  claimed "no new frame math", which understated stage 2).
- `Vessel.LandedBodyFixedPosition` is already a full Vec3d — a LANDED
  vessel on a mountain needs zero schema or API change.
- Touchdown snapping, forced atmosphere entry, LANDED analytic
  propagation (Phase 7) — stage 1 touches none of it; stage 2 changes
  exactly one line-class: the surface radius used by touchdown.
- The sun, skybox, orbit lines, ImGui overlay — untouched.

## Stage 1 (Phase 9): chunked LOD sphere — rendering only

A cubed-sphere quadtree per body, in Engine.Rendering:

- 6 root patches (cube faces projected to the sphere); each patch a
  fixed (N+1)×(N+1) vertex grid (N = 16 proposed). Split when a
  patch's projected screen-space geometric error exceeds ~1 px;
  merge with hysteresis. Patch budget hard-capped (documented).
- **Precision layout (the part that must be exact):** every patch
  carries a double-precision origin (its center on the analytic
  sphere) and its vertices as FLOAT OFFSETS from that origin, both in
  the BODY-FIXED frame — offsets are bounded by the patch size, so
  FP32 is exact to ULP at every LOD. Per frame, per patch: the origin
  rotates by the body's analytic spin R(θ(t)) (the existing
  `BodyRotation.ToParentRelative`, in doubles), composes with the
  body's world position (doubles), and goes through the single
  Invariant-2 conversion function; the model matrix carries the spin
  quaternion so the float offsets rotate on the GPU (orthonormal
  rotation of a patch-local offset costs ~1 offset ULP). For stage 1's
  featureless sphere the rotation is unobservable (the geometry is
  rotation-invariant), but the composition is wired from the start —
  *(review-corrected: the draft omitted the rotation term entirely;
  built that way, stage-2 mountains would sit inertially frozen while
  the LANDED vessel rides the spin at ω×r ≈ 465 m/s on Terra's
  equator)*. No world-space float ever exists.
- Crack handling: neighbor-LOD difference unconstrained; each patch
  drops a short SKIRT (edge vertices duplicated and pushed radially
  inward past the max neighbor error). Skirts are the simple,
  adjacency-free choice; index-stitched seams are the alternative if
  skirt silhouettes ever show (open question 4).
- Max depth: a BUDGET choice, not a precision limit *(review-
  corrected: the draft's "0.1 mm ULP cap" rule was wrong by 2¹⁰ and
  backwards — float-offset quantization is patchScale·2⁻²⁴ and only
  SHRINKS with depth, so precision never binds)*. Proposed cap:
  depth 20 — Terra patches ~6 m, grid cells ~0.4 m, offset
  quantization ~0.4 µm — enough for a 1 m cube to sit on convincing
  ground; the exact cap and its per-body scaling go in the PRECISION
  entry.
- The UV-sphere generator stays (small bodies, the sun, tests);
  demos adopt the LOD sphere per body. Demo.Phase7's 256×128
  workaround and ground ring are then deleted.
- Shading: existing Lambert, existing single directional light.
  NO textures, NO normal maps, NO new shader features (contract:
  rendering stays deliberately simple). Per-planet textures remain a
  separate Phase 6 candidate — out of scope here.

Nothing in Engine.Sim changes in stage 1. `float` stays out of Sim.

## Stage 2 (Phase 9b, separately gated): analytic heightfield

Only if Noah wants gameplay terrain. **This amends a ratified Phase 7
decision** ("Surface = the analytic sphere (no terrain meshes)") and is
flagged as such — it does not proceed on the standing delegation.

The amendment keeps the decision's SPIRIT: the surface stays analytic
— a pure deterministic function, no meshes stored, no assets — it just
stops being the constant-radius special case:

```csharp
// Engine.Sim — new value type, JSON-loaded like AtmosphereModel.
/// <summary>Analytic terrain for one body (Phase 9b): height above the
/// datum sphere as a PURE function of body-fixed direction. No meshes,
/// no assets, no mutable state; h ≡ 0 (Terrain = null) reproduces the
/// Phase 7 sphere bit-exactly.</summary>
public readonly record struct TerrainModel(
    int Seed, double AmplitudeMeters, double FeatureScale, int Octaves)
{
    /// <summary>Height in meters, |h| ≤ AmplitudeMeters. Deterministic:
    /// equal inputs give bit-equal outputs (hash-gradient noise over the
    /// cubed sphere; no trig in the evaluation path).</summary>
    public double HeightAt(in Vec3d bodyFixedDirection);
}

// CelestialBody gains:
public TerrainModel? Terrain { get; }                    // null = sphere
public double SurfaceRadiusAt(in Vec3d bodyFixedDir) =>
    Radius + (Terrain?.HeightAt(bodyFixedDir) ?? 0.0);
```

Consumers of the ONE new function:

1. **Touchdown** (SimulationModeController.StepBy): the per-substep
   crossing check compares |r| against `SurfaceRadiusAt(bodyFixedDir)`
   instead of `Radius`; the snap is radial to that same value. LANDED,
   takeoff (ω×r), and VESSEL-state save/load: unchanged — body-fixed
   position already carries the full vector. (Body-CONFIG serialization
   is the schema-v4 cost listed below — *review-corrected*: the draft
   said "save/load: unchanged" without that qualifier.)
2. **Rendering** (stage 1 patches): vertices displace by h, evaluated
   in doubles on the CPU at patch build. Physics and visuals evaluate
   the SAME function — a landed vessel sits ON the rendered ground by
   construction, to conversion ULPs.

Decisions that keep every Phase 7 number intact:

- **Sea-level datum**: the atmosphere keeps its Radius-based datum —
  ρ(altitude above the sphere), atmosphere top stays the analytic
  sphere R + top. This is the physical convention (mountain tops get
  thinner air for free via r − R) AND it preserves the exact-tick
  forced-entry solve untouched (a rippled atmosphere top would need a
  numeric crossing solver). Every §22–§25 reference value stands.
- Dynamic pressure, heat flux, drag: unchanged (they key off density
  and velocity, datum above).
- **Determinism**: HeightAt uses integer-hash gradient noise with
  polynomial smoothing — add/mul only, no library transcendentals in
  the loop — evaluated in doubles. Same determinism scope as the rest
  of the engine (Invariant 6: same inputs → bit-identical outputs).
- **Cost**: one fBm evaluation is O(100 ns) (same order as an RK4
  substep's drag exp). The touchdown crossing check costs ONE HeightAt
  per substep per physics vessel — it replaces the |r| ≤ Radius
  comparison outright, on airless and atmospheric bodies alike
  *(review-corrected: the draft's "only below atmosphere-top" aside
  misread as a gate that would break airless terrain landings)*. At
  the 100x cap that is ≤ 100 evals/frame/vessel — noise against the
  §30 headroom measurement (~60 µs of 20 ms used, worst case).
- **Amplitude validation**: on a body WITH an atmosphere, TerrainModel
  requires AmplitudeMeters < Atmosphere.TopAltitude (ctor/JSON
  validation), preserving the Phase 7 property that rails never meets
  the surface — forced entry always fires first. On airless bodies
  the pre-existing rails-tunneling caveat (below) now covers
  mountains too. *(Review addition — the property was unguarded data.)*
- **Save schema v4 + system JSON schema**: body configuration is
  serialized (BodyDto carries Rotation and Atmosphere), so Terrain
  joins BodyDto and the StarSystem JSON schema in lockstep: save
  schema bumps to v4, v3 rejected without migration — the same
  convention and the same cost category Phase 8 surfaced for the peak
  readouts. *(Review addition — the draft omitted this cost; it
  belongs on the table for the 9b ruling.)*
- **Renderer wiring**: Engine.Rendering references only Engine.Core
  and stays Sim-free; the demo/game layer hands the LOD sphere a
  height callback (the body's SurfaceRadiusAt), same layering as
  every other Sim→Rendering handoff in the demos.

## 9b addendum — sea level (Noah, 2026-07-16, "in future")

Requested alongside re-affirming topology: "can we also add sea level
to some planets". Slots into 9b's machinery with no new concepts:

- Per-body `SeaLevelAltitude` (JSON, optional; joins TerrainModel in
  the schema-v4 bump already costed). The ocean IS the datum sphere
  rendered at R + seaLevel — a second LOD-sphere draw with a water
  material, h ≡ 0 by definition (no wave geometry — game-side visual
  candy later if ever).
- Physics: touchdown crossing/snap uses
  max(SurfaceRadiusAt(dir), R + seaLevel) — splashdown is just
  touchdown at the water radius; LANDED-on-water rides the spin like
  any LANDED state. Whether landing on water differs from land is a
  game rule reading Terrain.HeightAt(dir) < seaLevel.
- Atmosphere datum unchanged (sea level and the ρ₀ datum coincide
  when seaLevel = 0; a nonzero seaLevel shifts only where splashdown
  happens, never any §22–§25 number).
- Forced-entry, SOI, rails: untouched (the water sphere is inside the
  atmosphere top by the amplitude validation).

Decision points for the 9b ruling round: whether LANDED records
water-vs-land (proposed: no — game reads h vs seaLevel itself), and
whether the water material gets transparency (proposed: opaque tinted
Lambert; transparency is new render state — flag if wanted).

## What this deliberately does NOT do (both stages)

- No terrain ASSETS: no heightmap import, no glTF terrain, no editor
  (contract: no asset pipeline). Procedural, JSON-parameterized only.
- No collision meshes, no physics beyond the radial touchdown check —
  a vessel cannot bump into a cliff sideways; slopes do not exist for
  physics (touchdown is radial, exactly as ratified in Phase 7).
- No biomes, craters-as-content, oceans, or landing-site flattening —
  game-side concerns; the engine exposes `SurfaceRadiusAt` publicly so
  the game can implement pads/masks later WITHOUT an engine change
  (open question 5 rules on whether that public exposure is wanted).
- No LOD for vessels or non-body meshes; no impostors/billboards.
- Rails orbits intersecting an AIRLESS body's surface tunnel through
  today (no event exists; only atmosphere entry is predicted). Terrain
  does not change that pre-existing behavior — fixing it would be a
  separate proposal (surface-impact prediction), noted, not smuggled.

## Acceptance criteria (test-pinned where headless)

Stage 1:
- (a) THE architecture test, grounded: camera 5 m above the rendered
  surface of a body at 1e8 m and at 1e11 m from origin — a LANDED 1 m
  cube sits ON the rendered ground with zero visible jitter or
  z-fighting (visual: Noah's UAT). Headless pins, each on the quantity
  it can actually bound *(review-corrected: the draft demanded "≤ 1
  FP32 ULP at camera distance" of the LOD geometry, which its own 1 px
  split budget misses by orders of magnitude — the ULP language
  belongs to the Phase 0 point-conversion acceptance only)*:
  patch vertices equal the analytic surface to ≤ 1e-9 relative in
  doubles; float-offset quantization ≤ patchScale·2⁻²³; the
  vessel-to-drawn-ground gap is bounded by the documented split budget
  (≤ 1 px projected at the current camera); and the patch-ORIGIN
  conversion stays exact to 1 FP32 ULP exactly as in Phase 0.
- (b) Patch vertices equal the analytic sphere to ≤ 1e-9 relative in
  DOUBLE precision at every depth (before float-offset conversion).
- (c) Silhouette/screen-space error ≤ 1 px at every altitude from
  touchdown to full-system zoom (the split criterion, pinned on the
  error metric itself headlessly; visually at UAT).
- (d) Patch budget respected with hysteresis. Headless, two pins
  *(review-corrected: determinism alone cannot detect a deterministic
  oscillator)*: a MONOTONE zoom sweep never both splits and merges the
  same patch (the hysteresis property itself), and the same camera
  path twice gives identical patch sets (selection determinism).
- (e) All Phase 1–8 demos still green; the 256×128 workarounds in
  Demo.Phase7 AND Demo.Phase8, and Phase 7's ground ring, deleted —
  replaced by the LOD sphere.

Stage 2 (additionally):
- (f) HeightAt bit-deterministic across runs and save/load; h ≡ 0
  body reproduces every Phase 7 acceptance value bit-exactly.
- (g) Touchdown on a terrain body lands at |r| = SurfaceRadiusAt(dir)
  to 1e-9 relative; LANDED stays bit-exact through 1e6x warp and
  takeoff inherits ω×r (the existing Phase 7 pins, re-run on terrain).
- (h) Forced-entry tick, terminal velocity, drag-decay references:
  bit-identical to Phase 7 values on terrain bodies (sea-level datum
  pinned — terrain must not perturb any atmospheric number).
- (i) Physics/visual agreement, pinned on what each layer guarantees
  *(review-corrected: the draft claimed the DRAWN ground matches to
  double ULPs, which triangle interpolation cannot deliver)*: patch
  VERTEX heights equal SurfaceRadiusAt bit-exactly before float
  conversion (same function, headless), and the drawn ground between
  vertices deviates by no more than the stage-1 split budget — so a
  landed vessel sits within the same ≤ 1 px bound as acceptance (a).

## Open questions for Noah (rulings needed before implementation)

1. **Approve stage 1 (LOD sphere, rendering-only) as Phase 9?** It is
   contract-safe (no Sim change, no ratified-decision amendment) and
   kills the logged irritation plus two demo workarounds.
2. **Is gameplay terrain (stage 2 / Phase 9b) wanted — now, later, or
   never?** It amends the ratified "surface = analytic sphere"
   decision, so it needs your explicit yes even under the delegation.
   "Later" parks the design here as the record.
3. If 9b: per-body amplitude policy is JSON data — proposed defaults
   Terra ~6 km, Luna ~4 km, airless small bodies free (atmospheric
   bodies validated to amplitude < atmosphere top) — the sea-level
   atmosphere datum above, and the save-schema cost: **v4, v3 rejected
   without migration** (same convention as v2→v3). Veto point.
4. Skirts vs index-stitched seams for crack handling: skirts proposed
   (simple, adjacency-free); stitching only if UAT shows skirt
   artifacts. Delegate-able.
5. Should `SurfaceRadiusAt` be public API (game-side pads/site logic
   builds on it) or engine-internal until the game needs it?
   Proposed: public — it is the honest surface of record, and hiding
   it invites game-side reimplementation drift.
