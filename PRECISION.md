# PRECISION.md — numerical decisions log

Running log of every numerical decision and why (contract Invariant 11).
Newest entries appended per phase; sections are numbered for stable
cross-references from code comments.

## Phase 0 (2026-07-11)

### §1 Camera-relative conversion error budget

`CameraRelative.ToRenderPosition` subtracts in doubles, narrows to float last.
Error budget for the Phase 0 acceptance case (camera and point at magnitude
~1e9 m, ≤5 m apart):

- Double spacing at 1e9 m is 2⁻⁵² · 2³⁰ ≈ 2.4e-7 m. When both operands are
  within 2× of each other the subtraction itself is EXACT (Sterbenz lemma);
  the only double-side error is the ≤half-ULP rounding already present in the
  stored positions (≤1.2e-7 m).
- Float spacing at a 1–5 m result is 1.2e-7 – 4.8e-7 m. Narrowing adds ≤half
  a float ULP.
- Total: ≤1 FP32 ULP vs the true offset — asserted by
  `CameraRelativeTests.Acceptance_At1e9_NonAxisAligned_WithinOneUlp`; on the
  integer grid the result is bit-exact (also asserted, at 1e9 and 1e11).

Reference resolution table (double spacing at distance d):
1e6 m → 1.2e-10 m · 1e9 m → 2.4e-7 m · 1e11 m → 1.5e-5 m · 1e12 m → 2.4e-4 m.
All comfortably sub-millimeter at full system scale; float would give 64 m
granularity at 1e9 m (demonstrated by `NarrowingBeforeSubtracting_DestroysTheOffset`).

### §2 Tick-based simulation time

`SimClock`: `t = epochSeconds + tickCount · fixedDt`, `long tickCount`,
recomputed on demand — never accumulated (Invariant 5). Rationale: `t += dt`
injects one rounding error per tick (drift grows with tick count and is
warp-dependent); `tickCount · dt` has exactly one rounding regardless of how
time was reached, so per-tick advancement and a single bulk warp land on
bit-identical seconds. Demonstrated by
`SimClockTests.NaiveAccumulation_Drifts_TickBasedTimeDoesNot`; the 100-year
acceptance test mixes 1e6 single ticks with a bulk advance of the remaining
~1.58e11 ticks. Range: long ticks at dt = 0.02 cover ±5.8 billion years.
Products `tickCount · dt` stay well inside double's 2⁵³ exact-integer range
for any plausible mission time.

### §3 Fixed-step accumulator (render pacing only)

`FixedStepDriver` keeps a wall-clock residual in [0, dt) via repeated
subtraction. This residual is render pacing state (tick scheduling + alpha),
NOT simulation time — rounding here can never contaminate the timeline (§2).
Spiral-of-death cap: max 8 ticks/frame (160 ms of catch-up at dt = 0.02);
backlog beyond the cap is dropped a whole dt at a time and surfaced via
`DroppedSeconds`. Dropping (vs replaying) means a long stall slides the sim
relative to wall clock instead of freezing the app; determinism is unaffected
because sim time only ever advances in whole ticks.

### §4 Quaternion conventions and Slerp fallback

Hamilton convention: `(a*b)` applies `b` first; `v' = q·v·q*`. Matches the
orbital-mechanics literature; the operator-order difference vs
`System.Numerics.Quaternion` is absorbed at the `CameraRelative` chokepoint
(components pass through unchanged — a single rotation's action is
convention-independent). `Slerp` falls back to normalized lerp when
|dot| > 1 − 1e-10 (angle < ~1.4e-5 rad), where sin(θ) loses precision; below
the threshold nlerp and slerp agree to ~1e-15.

### §5 Normalization by division

`Vec3d.Normalized`/`QuatD.Normalized` divide each component by the length
instead of multiplying by its reciprocal: one correctly rounded operation per
component instead of two roundings. Concretely, `(3,4,0).Normalized()` yields
exactly `(0.6, 0.8, 0)` by division but `(0.6000000000000001, 0.8, 0)` via
reciprocal. Zero-length input produces NaNs deliberately (loud, deterministic,
never silently "fixed").

### §6 Matrix conventions (see also §7)

`Mat4d` is row-major, row-vector (`v' = v·M`, translation in row 4), mirroring
`System.Numerics.Matrix4x4` so no transposes hide at the double/float
boundary. Inversion is the standard adjugate/cofactor algorithm (ported from
System.Numerics to doubles); singularity test is `det == 0.0` exactly —
near-singular matrices invert to large values rather than failing, which is
the honest floating-point answer. `TransformPoint` assumes affine matrices
(no w-divide); projection matrices are float-side (Phase 1) and never enter
Mat4d.

## Phase 1 (2026-07-11)

### §7 Reversed-Z, FP32 depth, infinite far plane (Invariant 4)

Projection (row-vector): M11 = 1/(tan(fov/2)·aspect), M22 = 1/tan(fov/2),
M33 = 0, M34 = −1, M43 = near, M44 = 0. With [0,1] clip depth
(glClipControl ZERO_TO_ONE), GREATER depth testing, and depth cleared to 0:
depth = near/viewDistance — exactly 1.0 at the near plane, monotonically
falling toward 0 at infinity (test-pinned in RenderMathTests). Why: FP32 has
quasi-logarithmic density near 0, so reversed-Z spends float precision on
FAR geometry where the raw hyperbolic depth curve has almost none; near
geometry keeps abundant precision from the depth curve itself. This is what
lets one projection span a 0.05 m near plane and planets at 1e12 m with no
far plane at all. The offscreen framebuffer uses GL_DEPTH_COMPONENT32F
because default framebuffers only guarantee ~24-bit fixed-point depth.

### §8 Skybox depth

Stars write NDC depth exactly 0.0 — bit-identical to the reversed-Z clear
value — and draw last with GEQUAL + depth writes off: they pass only where
no geometry wrote depth. No epsilon, no far-plane fudge; "infinitely far"
is exact by construction.

### §9 Automated jitter proxy (THE architecture test)

Visual acceptance stays with the architect, but the failure mode is pinned
numerically in RenderMathTests: model matrices for a 1 m cube are bit-exact
on the integer grid at 1e8 and 1e11 m, and a 256-step camera orbit at 5 m
around the 1e11 cube matches all-double truth within 2 float ULPs per
component (~2e-6 m). Visible jitter at 5 m viewing distance would need
errors ~3 orders of magnitude larger, so any regression that could produce
it fails these tests first.

## Phase 2 (2026-07-11)

### §10 Kepler solver convergence

Elliptic: Newton on f(E) = E − e·sinE − M with Danby's initial guess
E₀ = M + 0.85·e·sign(sin M), M pre-reduced to [−π, π] (IEEERemainder; only
trig of E is consumed, so the branch is free). f′ = 1 − e·cosE ≥ 1 − e > 0.
Hyperbolic: Newton on f(H) = e·sinhH − H − M with H₀ = asinh(M/e);
f′ = e·coshH − 1 ≥ e − 1 > 0. Both stop when |ΔE| ≤ 1e-13·max(1, |E|),
cap 64 iterations, and THROW on non-convergence instead of returning
garbage (deterministic loudness). Residuals verified < 1e-12 across
e ∈ {0, 1e-4, …, 0.99} and {1.0001, …, 10} over wide anomaly ranges.
Supported domain excludes the parabolic band |e − 1| < 1e-9.

*(Amended 2026-12-22.)* Between that band and |e − 1| ≈ 1e-3 the loops above
could still give up: hyperbolic, because f′(H₀) ≈ e − 1 throws the first step
tens of radians out and Newton returns only one radian per iteration; both
regimes at tiny M, because E − e·sinE cancels to a step noise above 1e-13.
Where they give up, and only there, a second Newton runs on
f = d·sinE + (E − sinE) − M with d = |1 − e|, the bracket by series below
1 rad, started from the root of the cubic d·E + E³/6 = M. Every input that
converged before returns the same bits. Swept at |e − 1| ∈ [1e-9, 1],
M ∈ [1e-16, 100]: no failure, anomaly error below 1e-12.

### §11 Orbital frame mapping, singular conventions, conditioning

The classical element formulas run in the textbook Z-up frame; the world is
Y-up. Boundary mapping (both directions, orthonormal, right-handed):
orbital (x, y, z) → world (x, z, −y). Consequences, pinned by test:
ecliptic = world X–Z plane, node line measured from +X, prograde i=0 orbits
have h along +Y and move toward −Z at a +X periapsis.
Degenerate-geometry conventions in FromStateVectors: e ≤ 1e-12 → circular,
ω := 0, ν measured from the node; |n| ≤ 1e-12·|h| → equatorial, Ω := 0,
node := +x̂ (retrograde-equatorial i≈π shares this convention; revisit only
if a mission design ever lives there). Radial trajectories (h = 0) throw.
Conditioning note: as e→0 the periapsis direction physically fades, so ω
and M₀ are individually amplified by ~1/e while ω+M stays well-conditioned;
the acceptance round-trip therefore asserts ω and M₀ separately for
e ≥ 0.1 and the sum at e = 1e-4 — plus full state reproduction at 1e-12
for every case, which is the conditioning-free ground truth.

### §12 Rails evaluation and warp

Rails propagation is a pure function (elements, t) → state; elements are
never rewritten, so 100 years at 1e6x is bit-identical by construction
(acceptance a). Warp multiplies ticks per fixed step (integer, Invariant 5);
render-time smoothness comes from evaluating the analytic solution at
t = tickSeconds + alpha·warp·dt — interpolation IS evaluation, no lerp.
M(t) = M₀ + n·(t − t₀) is one fused expression; at 100 years the wrap
precision loss is ~|M|·2⁻⁵² ≈ 1e-13 rad for a 1-year orbit, inside the
acceptance budget.

### §13 Reference-value provenance

Embedded constants in OrbitalMechanicsTests come from
tools/make_reference_values.py: SciPy 1.18.0 solve_ivp DOP853,
rtol=1e-13, atol=1e-6, μ=3.986004418e14, run 2026-07-11 (Python 3.14.4).
Both a hyperbolic flyby (3 epochs to t=20,000 s) and a bound ellipse
(3 epochs including t=86,400 s ≈ 15 revolutions, catching mean-motion and
timing errors short arcs cannot).

## Phase 3 (2026-07-11)

### §14 Orbit-line sampling

Uniform-in-eccentric-anomaly sampling. Why not the alternatives: uniform
TIME/mean anomaly starves the periapsis of vertices by a factor (1−e) —
at e = 0.95 that is 20× fewer, visibly polygonal exactly where the player
zooms in; uniform TRUE anomaly starves the apoapsis instead. Uniform E
gives chord length ΔE·√(a²sin²E + b²cos²E) ∈ [ΔE·b, ΔE·a] — bounded within
a factor √((1+e)/(1−e)) across the whole ellipse — and its periapsis-region
sample share exceeds the period share by ~1/(1−e) (test-pinned at 5×
minimum). Sagitta budget at e = 0.95, 1024 points: chord at periapsis
L ≈ ΔE·b ≈ 2.5e5 m, local curvature radius ρ = p ≈ 1.27e7 m, sagitta
L²/8ρ ≈ 6e2 m ≈ 1e-4 of a periapsis-scale viewport — subpixel at 1080p.
A geometric truth worth remembering: an ellipse curves IDENTICALLY at
periapsis and apoapsis (ρ = b²/a at both vertices) — "density at periapsis"
only makes sense relative to time-uniform sampling, and the first version
of the density test encoded that misconception until the numbers refused.
Points are sampled ONCE per orbit (elements immutable on rails), cached
parent-relative, and shifted by the parent's live absolute position each
frame; camera-relative conversion happens per point per frame in doubles
(Invariant 2 — this is where the contract said it "earns its keep").
Hyperbolic arcs sample uniform H over ±acosh((1 − maxRadius/a)/e).

### §15 Orbit-line depth and screen projection

Orbit polylines depth-TEST but never depth-WRITE: they hide correctly
behind planets without z-fighting them or occluding each other by draw
order. Labels/markers project via the pure TryProjectToNdc (w ≤ 1e-9
rejected — points behind the camera must not produce mirrored labels);
pixel mapping y-flips NDC (screen origin top-left).

### §11a Amendment (2026-07-11, adversarial review wf_b247eb41-ec7)

The original §11 equatorial conventions silently assumed PROGRADE motion:
recovered ν (circular) and ω (elliptic) were measured CCW from +x̂
regardless of orbit direction, mirroring retrograde-equatorial (i ≈ π)
states across the reference axis — a 2×periapsis position error on
round-trip. Fixed: equatorial angle recovery now measures along the motion
(CCW when h_z > 0, CW when h_z < 0), regression-pinned by the two
RoundTrip_*EquatorialRetrograde tests. Independently, CelestialBody now
requires finite μ and radius — System.Text.Json parses `1e400` to
+Infinity without throwing, which previously flowed silently into
MeanMotion = ∞ → NaN state vectors.

## Phase 4 (2026-07-11)

### §16 RK4 physics, warp limit, energy budget, floating origin

Integrator: classical RK4 over the 7-dim state (r, v, m), parent-relative;
gravity −μr/|r|³ + thrust (T/m)·t̂ with t̂ and T held constant per substep
(commands change at tick boundaries only — determinism). Mass flow
ṁ = −T/vₑ; a step that would deplete the whole vessel throws (fuel
accounting is game-side, later).
Measured accuracy (test-pinned): 4th-order convergence; Tsiolkovsky Δv to
1e-9 over a 200 s gravity-free burn; rails→physics→rails element
round-trip ≤ 1e-9 after 600 s of LEO integration at dt = 0.02; energy
drift of an unpowered LEO orbit over 3600 s < 1e-10 relative — that is the
documented acceptance (c) threshold.
Warp limit: physics warp ≤ 4x, enforced by the chokepoint (each warp
multiple is one full RK4 substep of dt per tick — 4 substeps/tick at
50 Hz is the accepted budget; beyond that, rails). Rails warp is unlimited
and unaffected. *(Amended 2026-07-15: cap raised to 100x — §30.)*
Floating origin (flagged for ratification, REVIEW-QUEUE): the contract
lists floating-origin rebasing for physics mode; in this architecture the
mechanism already exists structurally. Physics state is parent-relative
DOUBLES — at Luna-SOI scale (6.6e7 m) double spacing is 7.5e-9 m, at the
edge of any plausible SOI (1e9 m) it is 1.2e-7 m — and rendering is
camera-relative (§1). The rebase event is SOI reparenting itself: state is
re-expressed relative to the nearest dominant body exactly when the old
origin grows distant. The rebase "threshold" is therefore the Laplace SOI
radius a·(μ/μp)^(2/5). No additional origin-shift machinery is warranted
by any Phase 4 acceptance number; adding one would be Invariant 10 bait.

### §17 SOI handoff conservation

Handoffs re-express the vessel's ABSOLUTE state (composed up the old chain)
relative to the new parent: two chain compositions and one subtraction, all
doubles. Measured conservation (test-pinned): ≤ 1e-9 relative in absolute
position and velocity — acceptance (b). Rails handoffs additionally pass
through FromStateVectors, whose round-trip fidelity is §11/§11a territory.
Detection is tick-granular by design in Phase 4 (a 1e6x tick lands INSIDE
the sphere and hands off there); exact-tick boundary events are Phase 5's
step-splitting problem, per the contract.

## Phase 5 (2026-07-11)

### §18 Event scheduling and step splitting

Events are keyed by INTEGER tick (SimTime) — "fires at the exact tick" is
a hard guarantee, not a tolerance, because tick arithmetic is exact (§2).
Advance splits every clock jump at the next pending event tick: a 1e6x
warp step lands ON each event tick, fires, and continues (acceptance c,
test-pinned with a warp-misaligned tick and multiple events inside one
jump). Same-tick events fire in scheduling order — deterministic.
Rails SOI transitions are themselves scheduled events, computed by
TrajectoryPredictor: exit times solved ANALYTICALLY from r(E) = r_SOI
(elliptic outbound branch, period-wrapped; hyperbolic via acosh), child
entries found by a coarse scan whose step is SOI/(2·(v_vessel,max +
v_child,max)) — a sphere cannot be stepped over — then integer bisection
to THE first tick strictly inside. Because the controller schedules the
same predictor's tick, "predicted entry tick == actual handoff tick" holds
exactly (test-pinned via the reparent epoch stamp).

### §19 Save round-trip exactness

System.Text.Json already writes doubles in shortest-round-trip form (the
post-.NET-Core-3.0 equivalent of "R" — this satisfies the contract's
converter-strategy requirement without a custom converter; queued for
ratification). Byte identity of save→load→save comes from: shortest-
round-trip doubles, fixed DTO property order, ordered collections
(registration/child order), and NewLine pinned to '\n'. Pinned by tests
with non-representable elements (a = 6.771e6 + 1/3), 17-digit masses, and
a physics vessel mid-burn. Engine-internal SOI events are deliberately NOT
serialized: they re-predict deterministically from loaded state onto
identical ticks (Invariant 6). User events hold Actions and are game-side
persistence, later.

### §20 Maneuver frame and prediction fidelity

PNR frame: prograde = v̂, normal = ĥ, radial = v̂×ĥ (right-handed,
orthonormal; exactly radial only for circular orbits — the KSP-style
convention). Prediction applies Δv with the SAME code path the scheduled
execution runs at the SAME tick, so acceptance (b)'s 1e-6 bound is met
with ~9 orders of margin; the honest error source is neither prediction
nor execution but patched-conics itself vs real n-body — which is the
game's chosen physics, not an error.

## UAT-1 fix (2026-07-12)

### §21 Local-arc splice — the drawn orbit line at close zoom

UAT-1: at vessel-scale zoom the object sat ~612 m off its orbit polyline.
Not a precision bug — the object rides the true conic; a 1024-vertex
uniform-E loop's chord midpoint is a·ΔE²/8 away (the §14 sagitta budget:
611.8 m predicted, 611.778 m measured at the e = 0.95 periapsis — the
bound |P''(E)| ≤ a is tight at the vertices, where cos E = ±1).

Fix (ratified direction (a), REVIEW-QUEUE 2026-07-12): when the camera is
close, `OrbitSampler.SamplePositionsWithLocalArc` returns the cached loop
with the four vertices around the object's current eccentric anomaly
replaced by a denser uniform-E arc that passes EXACTLY through the conic
point at that anomaly (the focus anomaly is emitted verbatim, so the
object — whose render position solves the same Kepler equation and
evaluates the same perifocal formula — sits on a vertex to FP64 ULPs).
Arc step from the sagitta bound: h = √(8·s_max/a), s_max the caller's
budget in meters. The arc spans the focus's loop segment plus one full
segment each side, so splice junctions land on loop-vertex anomalies and
sit ≥ one full chord (~250 km at the acceptance periapsis) from the
object. Near the engage threshold the junctions CAN be on-screen
(adversarial review wf_935f51ef-064 checked the arithmetic: at Eccentra's
~2.5e6 m engage distance the junction is ~2.5e5 m out on a ~1.5e6 m
half-screen) — but right there the cached loop's residual error is ≤ ¼ px
by construction, so the drawn line is never worse than the pre-fix loop
anywhere and strictly better inside the arc; zooming deeper pushes the
junctions off-screen while the ¼-px budget keeps shrinking with distance.

Demo policy: quarter-pixel budget, s_max = 0.25·d·fov_y/height (d = map
camera distance). The arc engages only when the cached loop's own worst
sagitta a·ΔE²/8 exceeds that budget, so the handoff error is ≤ ¼ px by
construction (no pop-in) and the zoomed-out path keeps the immutable
cached shape (§14 unchanged). While engaged, the focused orbit resamples
per frame at render-time anomaly (interpolation included), everything in
parent-relative doubles (Invariants 2, 3); cost at the deepest legit zoom
is a few thousand conic evaluations for one orbit.

Backstop: 16384 vertices per arc half. It binds only when the implied
camera distance is under ~1 km against an AU-scale orbit's line; the
focus vertex stays exact there and the capped-step sagitta lives
mid-chord, ~half a megameter of arc away — off-screen. Rejected
alternative (b), screen-space adaptive subdivision of visible segments:
needs camera/projection state inside the sampler (breaks Engine.Sim
headlessness) or a render-side resampler duplicating conic math; (a)
stays sim-side, pure, and test-pinned. Elliptic-only by scope (Invariant
10) — hyperbolic legs draw open arcs whose uniform-H sampling has the
same defect in principle; noted in REVIEW-QUEUE for Phase 6 candidacy.

## Phase 7 (2026-07-12)

### §22 Atmosphere model and drag

Exponential density ρ(h) = ρ₀·e^(−h/H), exactly zero at/above TopAltitude
(hard boundary — it doubles as the rails legality line, §24). Below h=0
the profile continues; the surface, not the model, stops vessels. Drag
enters the RK4 derivative as a = −½·ρ(h)·|v_rel|·v_rel·CdA/m per stage
with v_rel = v − ω×r (co-rotating air) — integration stays in the
INERTIAL parent frame, so no Coriolis/centrifugal terms exist anywhere.
Verified against SciPy solve_ivp DOP853 rtol=1e-13 on a 60 s rotating-
body reentry to 1e-6 relative (test-embedded reference), and against the
closed-form terminal velocity to 1e-6. The heat-flux readout is a
Sutton–Graves-shaped proxy (√ρ·v³, arbitrary consistent units): the
engine reports it; burning up is a game rule.

### §23 Body rotation

θ(t) = θ₀ + 2π(t−t₀)/T — one multiply-add, never accumulated (the
Invariant 5 pattern applied to spin), unwrapped, consumers take trig.
Negative T spins retrograde; tilt is a free unit axis; tidal locking is
DATA (T_rot = T_orbit), not simulation. Surface velocity ω×r; equatorial
speed pinned at 2πR/T to 1e-12. No precession, no J2 — out of scope by
the approved design record.

### §24 Forced rails→physics at atmosphere entry

Rails cannot represent drag, so an orbit dipping below R+TopAltitude
gets an exact-tick entry event: the analytic INBOUND crossing (the
mirror of §18's outbound SOI-exit solve — E = −E* for elliptic, H = −H*
for hyperbolic) seeds the same first-tick-strictly-inside bisection, and
the controller schedules whichever of {SOI transition, atmosphere entry}
comes first. The rule is uniform — a zero-DragArea vessel switches too,
so a later DragArea change can never make an in-atmosphere rails state
retroactively wrong. PHYSICS→RAILS throws inside the atmosphere.
Consequence for Advance: an event can flip a vessel to physics MID-warp,
so the warp clamp is re-evaluated after every event batch and Advance
now returns ticks actually advanced (≤ requested). Note: Demo.Phase3's
e=0.95 acceptance orbit dips to 129 km inside Terra's new 140 km
atmosphere — that demo has no mode controller (pure rails
visualization), so nothing forces it; controller-managed demos keep
their orbits above the top.

### §25 Touchdown and LANDED

The surface is the analytic sphere at Radius. Touchdown detection is per
RK4 substep (r ≤ Radius after the step); the crossing substep's state is
snapped RADIALLY to the sphere (the snap is ≤ one substep of travel,
~160 m at 8 km/s; documented, not hidden) and converted to body-fixed
coordinates at the touchdown tick's time. LANDED state is analytic:
position = R(θ(t))·p_fixed, velocity = ω×r — valid at any warp,
bit-stable across 100×1e6-tick warps (test-pinned), byte-identical
through save schema v2. The recorded TouchdownSpeed is the air-relative
speed at the snap; the engine keeps every landing and raises Touchdown —
crash rules are game-side. Takeoff re-enters physics with exactly the
rotated surface point and ω×r (rotation assist for free).

## Phase 6 (2026-07-13)

### §26 MSAA and line anti-aliasing

Orbit polylines aliased at close zoom (Noah's re-UAT observation). Fix:
the offscreen FBO's color and depth renderbuffers are 4×-multisampled
(clamped to GL_MAX_SAMPLES); the existing EndFrame blit to the default
framebuffer is the resolve. Invariant 4 is untouched: depth stays
per-sample D32F reversed-Z inside the FBO and is never resolved or read.
GL_LINE_SMOOTH was rejected — legacy, driver-dependent, and its blending
depends on draw order. Cost: 4× renderbuffer memory, one resolve blit;
no shader or pipeline changes. Not headless-testable (pure GL
rasterization behavior) — pinned by Noah's visual UAT instead; the §9
jitter proxies are unaffected because RenderMath never changed.

### §27 Hyperbolic local arcs

The §21 splice, extended to open flyby strips: uniform-H arc through the
exact focus anomaly, spanning the focus's strip segment ± one segment,
CLAMPED at the strip ends (no wraparound exists on an open conic); a
focus beyond ±H_max returns the strip unchanged (the vessel is past the
drawn clip radius). Step from s ≤ M·h²/8 with M = |P″(H)| at the span's
outermost |H|: |P″(H)|² = a²cosh²H + a²(e²−1)sinh²H GROWS with |H| —
evaluating the bound at the outer edge keeps it honest everywhere on the
span (the ellipse's |P″| ≤ a shortcut does not transfer). Same 16384
per-half allocation backstop, same quarter-pixel engage policy
(Demo.Phase4 wires both regimes).

## Phase 8 (2026-07-13)

### §28 Momentum-conserving separation

Separate applies the caller's relative separation velocity Δv (debris
minus remainder) as a mass-weighted split: v_d = v + Δv·(m_r/m),
v_r = v − Δv·(m_d/m), so m_d·v_d + m_r·v_r = m·v exactly in real
arithmetic and to FP64 rounding in practice (test-pinned at 1e-12
relative; measured ~1e-16). m_r = m − m_d is bit-exact by construction;
positions stay coincident at the split tick (a meters-scale offset would
be arbitrary engine policy — the Δv separates the trajectories from the
next tick). The debris's placeholder rails elements are deterministic
(a = |r|, e = 0, angles 0, epoch = now, μ of parent), never read in
PHYSICS mode, and round-trip through saves byte-identically; the debris
enters PHYSICS BEFORE registration so no transition event is ever
predicted from the placeholder.

### §29 Peak readouts: discretization convention and save v3

PeakDynamicPressure / PeakHeatFluxProxy are a DISCRETE maximum over
post-substep states: sampled after every RK4 substep while inside an
atmosphere (DragArea-independent, mirroring the uniform forced-entry
rule), excluding a touchdown-crossing substep (its state is below the
analytic surface, where the exponential profile would extrapolate
non-physically). The discrete max undershoots the continuous maximum by
O((dt_sub/τ)²) — ≈ 4e-7 relative for LEO-entry timescales at dt = 0.02
— which is accepted and documented rather than hidden: the readout
feeds game-side thresholds, and the same convention is what warp cannot
skip (physics warp multiplies substeps, not substep length). Because
the quantity is convention-bound, the acceptance (f) reference is a
pure-python fixed-step RK4 with the SAME dt and sampling points
(tools/make_maxq_reference.py) — an adaptive solve_ivp reference would
pin the wrong (continuous) quantity. Argmax stability: the reference
peak's discrete neighbors sit ~1e-6 relative below it while
cross-implementation trajectory divergence is ~1e-12, so both
implementations select the same substep. Peaks are zeroed on
EnterPhysics, frozen on mode exit, and persist through saves: schema v3
appends the two fields; v2 is rejected without migration (same
rationale as v1→v2 — no shipped saves exist).

### §30 Physics warp cap raised 4x → 100x (Phase 6 round 2)

Phase 8 turned the 4x cap into a logged irritation: ANY vessel in
PHYSICS clamps GLOBAL warp, so a reentering booster held the whole sim
at 4x for a multi-minute descent (flagged in the Phase 8 proposal's
"gameplay consequence" section and at UAT). This section amends the
Phase 4 decision "physics warp limit = 4x" (§16).

Why raising the cap is accuracy-free BY CONSTRUCTION: physics warp
multiplies SUBSTEPS, never substep length. dt stays 0.02 s at any warp,
so every §16 accuracy number (4th-order convergence, 1e-10/h energy
drift, 1e-9 round-trips) is per-sim-second and warp-independent. The cap
was only ever a per-frame CPU budget — and the Phase 4 "4 substeps/tick"
budget predates any measurement. Measured now (Release, this machine,
worst case: in-atmosphere, drag + thrust + peak sampling live):
Advance(100) with 4 physics vessels ≈ 60 µs of the 20 ms frame (~0.3%;
~150 ns marginal per substep per vessel, the rest per-chunk overhead).
CPU allows far more than 100x.

What DOES degrade with warp, and how it's handled:
1. SOI safety-net cadence. The per-chunk safety net ran once per
   Advance — at warp W a physics vessel could integrate up to W·dt in
   the wrong gravity field before reparenting. Fixed structurally:
   while any vessel is integrating, Advance splits its clock jumps into
   chunks of ≤ 4 ticks (PhysicsChunkTicks = the ORIGINAL cap), so the
   cadence at 100x is bit-identical to the ratified 4x behavior.
   Test-pinned: Advance(100) ≡ repeated Advance(4) bit-exactly ACROSS a
   live Luna SOI handoff, and ≡ repeated Advance(1) with drag, thrust,
   and peak sampling live (no crossing). Scope of the bit-identity
   claim, precisely: warps on the SAME 4-tick chunk grid are
   bit-identical always; warps on different grids (e.g. 1 vs 100) are
   bit-identical only over windows without an SOI crossing, because
   detection timing is quantized to the chunk grid and warp 1 samples
   between grid points (review wf_fb5afbc0-9f1 wording correction).
   The chunk cap is red-checked: removing it fails the handoff pin
   (mutant killed 2026-07-15).
   Rails-only advances are untouched — still one analytic jump, so
   1e6x rails warp never iterates.
2. Command latching — for POLLING control only. A per-frame autopilot
   (the style every demo and test uses) updates between Advance calls,
   so its effective interval is warp·dt: 0.08 s at 4x, 2 s at 100x.
   This — not CPU — is the honest reason the cap stops at 100x. It is
   not a hard engine limit: Scheduler.Schedule is public and Advance
   splits chunks at event ticks, so a game can already command
   exact-tick thrust changes at ANY warp via scheduled callbacks
   (review wf_fb5afbc0-9f1 correction — the first draft of this entry
   overstated the latch as unconditional).
3. Depletion-throw semantics at warp > 4 (corrected by review
   wf_fb5afbc0-9f1 — the first draft claimed atomicity "improved",
   which was false). Advance commits each ≤4-tick chunk as it
   completes; it must, because exact-tick events fire on committed
   state mid-call. A throw therefore discards ONLY the failing chunk:
   at 100x, up to 96 ticks of that call stand committed, and the
   committed prefix is bit-identical to a clean run of the same tick
   count (test-pinned, PhysicsWarpCapTests). Per-call "throw ⇒ nothing
   happened" was NEVER unconditional — pre-change, a scheduled event
   splitting the window already produced a partial commit — but the old
   4x cap made the no-event case fully atomic per call, and at 100x it
   is not. Callers needing the committed count diff SimClock.TickCount
   around the call; the clock and every vessel remain mutually
   consistent (per-chunk staging is unchanged). The warp-1 atomicity
   pin (single chunk, review wf_54df589b-40a) still holds and stays.

100 sits exactly on the TimeWarp ladder (1, 10, 100, …, 1e6), so the
warp UI can request the cap directly instead of always displaying a
clamped value (test-pinned). At 50 fps the cap runs sim time at 100x
real time: the Demo.Phase7/8 steep reentries (~3-7 sim-minutes) now
take a few wall-seconds instead of 1-2 minutes.

### §31 Chunked LOD sphere: precision layout, error metric, hysteresis (Phase 9)

Bodies render as cubed-sphere quadtree patches (6 root faces, 17×17
vertex grids, LodSphereGeometry). The precision layout is the point:

**Per-patch double origin + patch-local float offsets, body-fixed.**
Every vertex is computed on the analytic sphere in doubles; what is
stored is its float OFFSET from the patch-center point (also exact
doubles). Offsets are bounded by the patch size, so float quantization
is ≈ patchScale·2⁻²³ and SHRINKS with subdivision — ~0.9 m at the root
(Terra), sub-µm at depth 20. Precision therefore never limits depth;
the depth cap (20) and patch budget (640) are BUDGET choices with
graceful degradation (splitting just stops — §21 stance). Per frame the
origin rotates by the body's analytic spin R(θ(t)) and composes with
the body's world position in doubles, entering FP32 only through the
Invariant-2 chokepoint; offsets rotate on the GPU via the model
matrix's spin quaternion (~1 offset-ULP cost). Narrowing runs through
CameraRelative.ToRenderDirection — no world-space float ever exists.
Test-pinned: reconstructed vertices sit on the analytic sphere to the
quantization bound at depths 0/4/12/20; quantization monotonically
shrinks with depth.

**Error metric (conservative, pinned as a bound).** Cell angular size
along an axis is ≤ du = 2·2⁻ᵈ/N (d atan(u)/du ≤ 1), diagonal ≤ √2×;
worst cell sagitta s(d) = R(1 − cos(β/2)). Projected error = s(d) /
max(1 m, |cam − patchCenter| − boundRadius(d) − s(d)) · pixelsPerRadian
with boundRadius in CHORD form 2R·sin(a/2) (the draft's R·sin(a) fell
149 km short at depth 0 — review wf_e321b7ba). Scope, honestly: the
1 m distance floor means the ≤ 1 px property holds for viewing
distances ≥ ~1 m; below that the true error of the terminal cell grows
as 1/h (≈ 2 px at 0.2 m). Demo cameras floor at 2 m; revisit only if a
game camera ever hugs the ground closer. The test suite measures
actual mid-edge deviation and asserts the metric bounds it. Split when
the bound exceeds 1.0 px; a split patch merges only below 0.45 px —
hysteresis pinned DIRECTLY (a patch split at ~1.3 px stays split when
the error falls to ~0.7 px, while a fresh selection at the same camera
leaves it a leaf; both hysteresis-deleting mutants killed), plus the
monotone-zoom and bit-determinism sweeps. Split state survives horizon
culling (a body spinning under a fixed camera cannot discard held
splits). Selection refines greedily, largest error first, and the
patch budget is a HARD cap (the draft's depth-first budget check
overshot by pending siblings, up to ~40% — caught by the review,
repinned at cube-corner cameras where the old test never looked).

**Skirts.** Each patch edge drops a ring pushed radially inward by
16× the cell sagitta of a patch NINE levels coarser (+1 mm floor) —
covering neighbors up to TEN LOD levels coarser with 4× margin. The
review measured real selection producing edge deltas of 4 at default
config and 9 under extreme budget starvation, so the draft's 2-level
skirt was too shallow (wf_e321b7ba); the deeper wall hides inside the
sphere, costing triangles, never artifacts. Skirt walls are emitted
double-sided: 2×4·N hidden quads per patch beat per-edge winding
bookkeeping (pinned combinatorially — every skirt triangle's reversed
twin exists; an orientation-vs-radial test is exactly degenerate here
because cube-face grid lines are great circles, so skirt walls lie in
planes through the origin). Equal-depth seams also NEED the skirts:
edge vertices are bit-identical in doubles across every seam (face
edges, same-face neighbors, parent/child T-junctions — the parameter
arithmetic is dyadic-exact) but each side narrows against its own
patch origin, leaving ~patchScale·2⁻²⁴ float divergence (~3 cm at
depth 3). Skirts, not vertex identity, close every seam — do not
"optimize them away at equal depth".

**What "the cube sits ON the ground" now means** (review wf_38cbf671
wording): patch vertices equal the analytic surface to the float
quantization bound; between vertices the drawn ground deviates by at
most the split budget (≤ 1 px projected); the patch-origin conversion
is exact to 1 FP32 ULP exactly as in Phase 0. Demo.Phase7's 256×128
UV-sphere workaround and cosmetic ground ring are deleted — the drawn
ground IS the surface a LANDED vessel stands on, within those bounds.

### §32 Procedural surface pattern & camera up-alignment (Phase 9 UAT round 2)

Noah's Phase 9 UAT feedback: the flat-Lambert planet gives no
perspective cues, and the camera should hold LOCAL vertical near the
surface but universal +Y when orbiting.

**Surface pattern** (the UAT-promoted procedural cousin of the
contract's "per-planet textures" candidate — no assets, no pipeline):
the fragment shader reads the RAW vertex normal — which for both the
LOD sphere and the UV-sphere is exactly the body-fixed unit direction,
so the pattern spins WITH the body — scales it by the body radius
(Material.SurfacePatternScale), and applies a cascaded 3D checker:
cell size auto-selects from the screen-space footprint (fwidth), two
adjacent power-of-two scales blended, targeting ~12 px cells at every
altitude. Modulation ±(strength/2)·albedo, default strength 0.35.
Chosen over lat/long graticules (pole pinching) and image textures
(assets). Shader-side only; not headless-testable (same stance as
MSAA §26) — the visual half is Noah's UAT.

**Camera up** — MapCamera gains UpVector (default world +Y): the
orbit frame is pre-rotated by QuatD.FromToRotation(+Y, UpVector),
minimal-rotation construction (new Engine.Core API, test-pinned incl.
antiparallel). The default composes with the identity alignment, which
is arithmetically exact — the ratified Phase 3 orientation is
BIT-preserved (test-pinned). Demos blend UpVector from radial to +Y by
(focus altitude + zoom distance) over [atmosphere top, 4×top] (Phase
7/8) or [100 km, 1 Mm] (Phase 9); the minimal-rotation alignment can
accumulate twist across large excursions — accepted for demo QoL,
noted for any future game camera.

### §33 Analytic terrain, sea level, displaced LOD patches (Phase 9b)

**Height function.** Fractal value noise over a 3D integer lattice,
sampled AT the body-fixed unit direction — the field is seamless over
the sphere (no cube-face or pole artifacts) and pure: SplitMix-style
integer hashing, quintic C² fade, trilinear blending; no library
transcendentals, bit-deterministic (Invariant 6). |h| ≤ amplitude is a
hard bound, not a statistic: every octave interpolates lattice values
in [−1, 1] with convex weights, and the octave sum is normalized by
its own weight total. Math.Floor + int cast gives true floors for
negative coordinates; (uint) wrapping keeps the hash bijective; and
Validate rejects FeatureScale/Octaves combinations whose finest lattice
coordinate reaches 2²⁴ — the double→int conversion SATURATES silently
on .NET, which would collapse the finest octave to a smooth two-corner
field (review wf_5fa90467; the shipped configs sit ~5 orders below the
floor). The review also formally verified the amplitude bound (quintic
monotone on [0,1], trilinear = convex combination, octave sum
normalized exactly) and the lattice range being exactly [−1, 1−2⁻⁵²]
with zero rounding.

**Surface of record.** SurfaceRadiusAt(dir) = max(R + h(dir),
R + seaLevel) — public API (ruled 2026-07-16). Touchdown's per-substep
crossing and its snap both evaluate it at the substep's own tick time
(body-fixed via the analytic spin); sphere-only bodies keep the
Phase 7 code path via HasElevatedSurface and are BIT-identical (whole
prior suite green unchanged). Splashdown is touchdown at the water
radius; water-vs-land is a game read of h(dir) vs seaLevel (LANDED
records nothing new — addendum decision as proposed). Amplitude and
sea level are validated below the atmosphere top, so rails always
meets the forced-entry event before any surface exists to hit; the
atmosphere keeps its sea-level (datum-sphere) density profile — no
§22–§25 number moves.

**Rendering.** Patches displace to the SAME function (vertex = dir ·
(R + h(dir)), pinned bit-level pre-narrowing), so the drawn mountains
are the physics mountains. Normals come from grid central differences
in doubles (zero extra height samples; patch-edge columns use
one-sided differences — a lighting-only seam approximation). Skirts
deepen by 2× amplitude to swallow relief unsampled by coarser
neighbors; the selection metric subtracts amplitude from its distance
term, and the horizon cull widens by √(2A/R) so limb peaks that peek
over the datum horizon are never culled (review wf_5fa90467 — the
split metric had the amplitude term, the cull did not). The §31
error metric still bounds the DATUM-sphere deviation; terrain detail
finer than the local cell resolves with depth and is judged visually
(same stance as §26 MSAA).

Acceptance (h) is pinned directly: identical reentry segments on a
terrain body and its terrain-stripped twin are BIT-identical (states,
peaks, forced-entry tick) — terrain cannot perturb an atmospheric
number without failing it. Touchdown's crossing check (not just the
snap) is pinned by an anti-tunneling assert (the tunnel-then-snap
mutant is killed). Accepted consequences, on the record: valleys below
the datum see denser-than-ρ₀ air (the ratified sea-level datum working
as designed), and patch-edge terrain normals use one-sided differences
(a lighting-only seam approximation).

**Save v4.** Body config now carries terrain + seaLevel; the save's
system block round-trips through the StarSystem JSON schema, so the
DTO field names mirror it. v3 rejected without migration
(pre-ratified with the 9b data package).

### §34 Analytic anti-aliased orbit lines (Phase 6 round 3)

**Decision.** DrawPolyline no longer rasterizes 1 px GL line strips.
Each segment is one instance of a screen-facing quad: the vertex
shader projects both endpoints, offsets the four corners ±(core +
falloff) pixels along the screen-space normal, and the fragment shader
fades alpha with smoothstep over |across-distance| ∈ [core, core +
falloff]. Weight: core 0.75 px, falloff 1.0 px — reads at the old 1 px
weight but resolves cleanly at every angle. Motivation: Noah's round-1
verdict ("msaa is better still not perfect"); 4× MSAA gives a 1 px
line exactly four coverage levels per pixel, a hard ceiling this
technique does not have. MSAA stays at 4× for mesh silhouettes.

**Precision path unchanged.** Endpoints are packed camera-relative by
LineSegmentPacker (every point through the Invariant-2 chokepoint;
zero-length segments skipped — the shader cannot orient a quad for
them). The expansion happens in clip/screen space from those floats,
so line vertices inherit exactly the Phase 0 error bounds.

**Near-plane handling.** Screen-space expansion divides by w BEFORE
hardware clipping, so a behind-the-camera endpoint would flip the
projected direction and smear the quad. The segment is clipped to
w = 1e-4 in homogeneous clip space first (linear interpolation of the
clip-space endpoints); both-behind segments emit a zero-area quad.
This matters: at close zoom the camera sits inside the orbit ellipse
and half the loop is behind it.

**Joins and caps.** Quads get square caps (extended half a width along
the segment) so adjacent segments overlap at joins instead of gapping.
No miters: the ¼-pixel chord budget (§21/§27) bounds the screen-space
turn angle between adjacent segments wherever the line is locally
magnified, so the overlap never reads as a lump; at wide zoom a 512-
point conic's turn angle is ≤ ~0.7° and equally invisible. vAcross is
interpolated noperspective (it is a screen-space quantity; perspective
correction would bow the falloff on foreshortened segments).

**Blending.** Alpha blend (SrcAlpha/OneMinusSrcAlpha) only during the
line draw; depth still read-not-written (lines hide behind planets),
culling off for the quads (winding follows the projected direction).
Lines draw in demo call order after opaque bodies, which is the
correct order for blending against them.

### §35 glTF loading: convention identity and the double bake (Phase 6 round 4)

**Decision: no basis change, no unit change.** glTF 2.0 is right-handed,
+Y up, meters, CCW front faces — all four are ALREADY the engine's
render conventions (§11 maps orbital→world once, on the sim side; render
space was Y-up from Phase 1). The loader therefore performs zero axis or
unit conversion, which means zero conversion rounding: at an identity
node transform the bake is a VERBATIM copy — positions, normals, UVs,
and indices reach `MeshData` bit-exact. Normals earn this via an
explicit identity fast path that skips renormalization (review
wf_74e407e9: renormalizing a unit-in-float normal shifts it ~1 ULP);
pinned bitwise with a searched-for normal that renormalization
provably moves.

**Node transforms bake in double, round once.** glTF stores node
matrices/TRS as float32. Each node's `LocalMatrix` is widened
elementwise to `Mat4d`, composed child-first down the hierarchy in
double, and applied to positions in double; the single float32 rounding
happens at the output vertex array. Rationale: at typical vessel scale
(meters) any one float compose is harmless, but hierarchy depth
multiplies intermediate roundings — doing it in double makes the bake
error exactly one rounding regardless of depth. The irreducible input
error (source data is float32) is untouched. Honesty scope: the
child-first composition ORDER is test-pinned (nested non-commuting
fixture); the double-vs-float compose itself is implementation
rationale, not output-observable at these scales — documented, not
pinned.

**Normals: inverse-transpose, renormalized, in double.** Under
non-uniform scale the normal matrix is (M⁻¹)ᵀ; inversion, transform,
and normalization all run in double before the float rounding.
Zero-length results (authored degenerate normals against a collapsing
scale) fall back to +Y rather than NaN. Pinned with a tilted-plane +
non-uniform-scale fixture the plain world matrix demonstrably fails
(the fixture asserts its own discriminating power — review
wf_74e407e9 found the first fixture was vacuous here: axis-aligned
normals transform identically either way).

**Mirrors: determinant decides winding.** det(M) is computed in double;
det < 0 flips each triangle's index order so CCW-front survives
mirroring (backface culling is ON engine-wide). det == 0 (zero scale)
skips the part with a `Skipped` note — the geometry is authored
invisible and an inverse-transpose does not exist.

**Generated flat normals come from TRANSFORMED geometry.** When NORMAL
is absent, vertices are duplicated per triangle and given the geometric
face normal computed in double from the post-bake, post-winding-flip
positions — so mirrored and non-uniformly-scaled parts are
automatically consistent with their drawn winding. Zero-area triangles
get +Y (they cannot be lit; they rasterize to nothing).

**Strip/fan decode is delegated.** SharpGLTF's `GetTriangleIndices()`
decodes TRIANGLE_STRIP/FAN (including the strip's per-triangle winding
alternation) and synthesizes sequential indices for unindexed lists;
all three behaviors — strip, fan, and unindexed — are pinned by tests
so a dependency regression would surface as a red suite, not a visual
mystery (the fan pin was added by review wf_74e407e9; the first draft
claimed coverage it did not have).

## §36 — Image textures: UV convention, equirect patch mapping, color space (Phase 6 round 5)

**One UV convention, chosen at the last cheap moment.** No shader had
ever read `aUv` — the channel existed since Phase 1 but was semantically
virgin, so round 5 fixed its meaning engine-wide with zero rendered
output changing anywhere. The convention is the glTF/image convention:
**v = 0 samples row 0 of the decoded image = the image TOP**; decoded
pixels upload verbatim (no vertical flip anywhere in the pipeline).
Chosen so `GltfMeshLoader` keeps its ratified zero-conversion property —
authored glTF UVs stay bitwise verbatim through the identity fast path.
The alternative (GL-folklore bottom-left origin) would have forced a
v-flip at the glTF boundary and broken the §35 verbatim pins.

**East-positive longitude.** A prograde body spins +about +Y, so
ω × r at the +X meridian points toward −Z: east is −Z there, and
equirect u = atan2(−z, x)/2π with the +X meridian at u = 0, increasing
eastward. v = colatitude/π (0 at the +Y pole — image top = north, the
way maps are drawn). `MeshGenerators.UvSphere` was amended to this
mapping (its documented Phase 1 mapping was never sampled; geometry
untouched, so winding/normal pins held). Demo.Phase9's graticule makes
the convention visually falsifiable: the 90°-EAST green meridian must
lead the red prime meridian across the sky under prograde spin.

**LOD patches: per-patch dateline unwrap.** Patch vertices get equirect
UVs computed in double from the body-fixed PRE-displacement sphere
direction (terrain never moves texture coordinates — pinned bitwise
with terrain on/off). Each patch unwraps u around its own center
(u −= floor(u − u_center + 0.5)), so u is continuous WITHIN every patch
— it may leave [0,1] and GL_REPEAT resolves the excursion. Consequence:
for every patch that does NOT surround a pole, there is no seam column
and no derivative discontinuity, so hardware mip selection never
produces the classic equirect dateline artifact; the "no u jump"
property is pinned for a dateline-crossing patch and its scope is
honest by construction *(review wf_6e7139d4: the first draft claimed
continuity "anywhere")*. A patch that SURROUNDS a pole spans all 360°
of longitude, so after unwrapping around its center it still contains
exactly one adjacent-vertex u jump of ~1.0 along the meridian opposite
the center — a separate phenomenon from the pinch (the u-derivative
blow-up as sin(colat) → 0), and both are confined to pole-containing
patches. Pinned as reality (the wrap seam is asserted to EXIST there);
accepted and documented — the sample art paints uniform polar caps
over both effects. Float u at depth is a
non-issue: a 4k texture texel spans ~9.8 km on Terra while a depth-20
patch spans ~6 m — the whole patch samples one texel long before float
quantization (~6e-8 in u) could matter.

**Color space: none, deliberately.** The pipeline has no gamma step
(ratified: Lambert 0.03 + 0.97·n·l, no post-processing) and flat colors
were always authored-space; texels follow the same rule —
`color = BaseColor × texel` with both as authored, `Rgba8` internal
format, no sRGB conversion on sample or output. Authored-sRGB art
renders exactly as consistently as every flat color has since Phase 1.
If the engine ever gains an sRGB-correct path it is a one-line internal
format change plus an output encode — flagged as out of scope.

**Sampling state is a constant, not a knob** (Invariant 10): mipmapped
trilinear (GenerateMipmap), REPEAT both axes, anisotropy
min(driver max, 8) — anisotropy is core in GL 4.6, and grazing planet
surfaces are the engine's common case. glTF sampler wrap modes other
than REPEAT are noted via `Skipped` and sampled REPEAT anyway;
KHR_texture_transform likewise noted and ignored; baseColorTexture on
TEXCOORD ≠ 0 drops the texture (factor kept) with a note.

**Decode boundary.** StbImageSharp (the contract's image dependency,
first used this round) normalizes every source to RGBA8; alpha-less
sources get A = 255. Orientation is pinned against EXTERNALLY authored
fixtures (Python stdlib PNGs, a PIL JPEG) — not against our own writer,
which would have been blind to a mutual flip. `PngWriter` (the write
inverse; stored-deflate blocks, zero dependencies) is DEMO-SIDE per the
ratified proposal — a linked source file under demos/Demo.Common,
compiled into the demos and the rendering tests, never into the engine
assembly *(review wf_6e7139d4 moved it out of Engine.Rendering, where
the first draft had left it)*. Its output round-trips bitwise through
the stb decode, and — because stb validates neither chunk CRCs nor the
zlib Adler-32 — the SUITE verifies both computationally (CRCs
recomputed per chunk; IDAT inflated through .NET ZLibStream, which
enforces the Adler trailer; both checks mutation-verified). PIL
acceptance was additionally confirmed offline during development.

## §37 — Audio: listener-relative placement, doppler, WAV decode (Phase 6 round 6)

**The listener sits at the origin. Permanently.** OpenAL takes `float[3]`
positions, so this subsystem hits the exact problem Invariant 2 exists
for, without ever touching the GPU: at 1e11 m the float ULP is ~8 km, so
a listener and a source 5 m apart would land on the same coordinate and
the sound would collapse onto the ear. The fix is the same fix and, more
importantly, the same *function*: `AudioSystem.Update()` places every
source at `CameraRelative.ToRenderPosition(sourceWorld, listenerWorld)`
and leaves AL's listener at (0,0,0). No new double→float crossing was
introduced for audio.

Because a source's AL position depends on the *listener's* world
position, moving the listener invalidates every source; that is why
placement lives in a once-per-frame `Update()` and not in the property
setters. Measured: at 1e9 m a 5 m offset is bitwise exact; at 1e11 m it
is accurate to ~15 µm (one double ULP at 1e11 = 1.5e-5 m, coarser than a
float ULP at 5 m, so exactness is lost there and the honest bound is
quoted instead). Both are pinned, alongside the contrast case — narrow
first, subtract second, and the offset reads exactly 0.

**Velocities are relative too, and all of the relative motion is carried
on the source.** AL's doppler ratio is `(c − f·v_listener) / (c +
f·v_source)`; feeding it absolute heliocentric velocities (~3e4 m/s)
drives both terms past their clamps. `AudioScene.RelativeVelocity`
differences in double and hands AL a listener at rest. This is exact
when the listener is the frame's rest observer — which is the frame we
choose — and it is the only quantity that is physical anyway.

**Doppler ships OFF (factor 0).** At an orbital 7.8 km/s with c = 343
m/s a receding source lands at pitch 0.042 and an approaching one makes
the denominator negative (AL clamps). Sound in vacuum is a game fiction;
the engine ships the two knobs (`DopplerFactor`, `SpeedOfSound`) and a
neutral default rather than a wrong one. Demo.Phase4 demonstrates the
knobs by raising c to 8 km/s.

**Distance model** is one global choice (Invariant 10): inverse-distance-
clamped, per-source reference/max/rolloff in METRES (Invariant 8),
defaults 10 m / 1e9 m / 1. Gain and pitch are dimensionless and float
throughout — they never enter world space, so Invariant 1 does not reach
them; everything measured in metres or m/s is double up to the AL call.

**Audio is wall-clock presentation.** It is never scaled by sim time or
by warp, and the engine never rescales pitch when warp changes. Ducking
at warp is game policy applied through `MasterGain` (Demo.Phase4 mutes
above 1x). Nothing in Engine.Sim knows audio exists — the project cannot
reference Engine.Platform.

**A missing device is not an error.** `AudioSystem.Create()` returns a
silent no-op system with an `UnavailableReason` rather than throwing, so
no caller needs a try/catch or an availability check around playback;
`CreateSilent` is the same state on purpose (`--no-audio`, tests). Every
unit test runs on a silent system: the suite never opens the machine's
audio device, and device-side behaviour is stated as UAT rather than
faked.

**Stereo cannot be spatialized** — an OpenAL fact, not our choice. A
positional source given a stereo sound throws, naming `ToMono()`, rather
than silently ignoring its own position. `SoundData.ToMono` averages as
`(L + R) / 2` summed in int and truncated toward zero; the sum of two
shorts cannot overflow an int and the halving cannot leave short range,
so it needs no clamp (the asymmetric extreme 32767 + −32768 → 0 is
pinned).

**WAV decode boundary.** Hand-rolled RIFF walking (no dependency; the
accepted subset is a few dozen lines): PCM 8-bit unsigned — rebased
`(s − 128) << 8`, the one place a naive cast leaves a DC offset on every
sample — PCM 16-bit signed, IEEE float32, and `WAVE_FORMAT_EXTENSIBLE`
unwrapped via its SubFormat GUID. Float converts as clamp to [−1, 1],
×32767, **round half away from zero** (0.5 → 16384), NaN → silence.
Anything else (ADPCM, µ-law, 24-bit, >2 channels) raises
`InvalidDataException` naming what was found; a silent wrong-sounding
conversion would be worse than a refusal. Unknown chunks are skipped
with the RIFF odd-size pad rule; the RIFF size field is ignored in
favour of the actual buffer length, because streamed writers leave it
wrong. Fixtures are externally authored (Python stdlib `wave`) and, for
the EXTENSIBLE+float32+stereo case, taken from **OpenAL Soft's own
wave-writer output** — a file Python's `wave` module refuses to read.
`WavWriter` (the write inverse) is DEMO-SIDE beside `PngWriter` per
round 5's ruling, and its header is verified field-by-field rather than
only round-tripped through our own reader.

### §37 addendum — what review wf_185bdc54 changed (2026-07-24)

Three defects existed only on real hardware, which is exactly why the
"the suite never opens the device" decision above was too convenient:

- **Retriggering a one-shot threw.** OpenAL rejects `AL_BUFFER` on a
  source that is PLAYING or PAUSED, so `Play()` on a still-sounding
  source raised `AL_INVALID_OPERATION` — the demo's second transition
  beep would have taken the app down. `Play` now stops the voice first
  (`alSourceStop` is legal from every state).
- **Post-dispose calls SEGFAULTED the process.** A source outliving its
  system called into a destroyed context. Every AL call in the assembly
  now goes through `AudioSystem.ActiveAl`, which is null once disposed —
  a crash no `try`/`catch` could see, in a class whose contract is that
  audio failures never take the application down.
- **AL's error slot is sticky**, so an error left by the deliberately
  unchecked per-frame property pushes was reported against whichever
  checked call came next. `ClearAlError()` drains before any operation
  whose failure we intend to attribute.

`AudioDeviceTests` therefore opens the machine's device (muted) and pins
all three; on a machine without one they pass trivially, which the file
says out loud. All three fixes are mutation-verified — including the
post-dispose one, whose mutant crashes the test host.

**The placement path is now observable without hardware.**
`AudioSource.LastPlacement` / `LastVelocity` record what was handed to
the device, and `Update()` computes them with or without a device, so
acceptance (a) runs through the production route. Before this, replacing
`PushPlacement`'s body with the narrow-then-subtract catastrophe — or
with nothing — left the whole suite green.

**WAV chunk walking is bounded.** A chunk declaring 0xFFFFFFF0 bytes
made the advance (computed in `int`) go negative and the loop ran
forever. Every chunk is now bounds-checked against what remains, the
advance is computed in `long` and must move strictly forward, and an
out-of-range sample rate raises `InvalidDataException` rather than
escaping as `OverflowException`. Seven refusal paths that could be
deleted with the suite still green are pinned.

**Two claims withdrawn, not quietly fixed.** (1) NaN → silence is
explicit in the code but NOT observable: .NET's float→short conversion
already saturates NaN to 0. (2) `AwayFromZero` cannot be distinguished
from `ToEven` for this conversion — a float32 is m·2^e, so 32767·value
is an exact midpoint only at ±0.5, and ±16383.5 rounds to ±16384 either
way. What is pinned is nearest-vs-truncation. Both are documentary
choices, and the tests say so.

**`AudioScene.ListenerOrientation`** normalizes `up` before the
Gram–Schmidt step (the degeneracy test is now scale-free, where an
absolute 1e-12 floor discarded valid sub-picometre vectors) and routes
non-finite input into the same deterministic substitution, instead of
handing the device a NaN basis.

**Demo lesson worth keeping.** Parking the listener at a fixed
HELIOCENTRIC point while feeding AL PARENT-RELATIVE velocities made
distance and doppler disagree by Terra's 30 km/s orbital motion — the
capture harness measured the mismatch before the review reported it. The
park point is now stored parent-relative and recomposed each frame
(Invariant 3's discipline, applied game-side): measured doppler then
matched AL's own formula to within 0.7% across the fly-away.

## §38 — Automatic mode switching: thresholds, hysteresis, authority (Phase 6 round 7)

**The boundary already existed.** Phase 7 forces RAILS → PHYSICS at the
exact tick a rails orbit crosses a body's atmosphere top, because rails
cannot represent drag. Round 7 keeps that rule (it is not optional) and
generalizes the *radius* it solves against, so an airless body has a
boundary too. `TrajectoryPredictor.NextRadiusCrossing` is the old
`NextAtmosphereEntry` with the radius lifted into a parameter; the FP
guards bought by review wf_c4f034e1-cf8 are unchanged, and the old entry
point delegates.

**Where the threshold comes from**, in order: an explicit
`physicsAltitude` in the system JSON; else the atmosphere top; else
`0.02 × radius`. The fraction is a game-feel choice, not physics, and it
is scale-free so it means the same thing for a 10 km asteroid and a
70 000 km gas giant. In the demo system it gives Terra 140 km (its air),
Luna 34.7 km and Hermia 48.8 km — landing-approach heights. Altitudes
are measured from `Radius`, the datum the atmosphere already uses;
`SeaLevelAltitude` is Phase 9b's *ocean* surface and deliberately not the
reference here.

**Hysteresis.** Enter at `Radius + physicsAltitude`, return to rails at
`Radius + physicsAltitude × 1.1`. A single threshold makes a grazing
orbit flip modes every few ticks. The 10% margin is a constant, not a
knob (Invariant 10).

**Thrust implies physics.** A RAILS vessel commanded to thrust switches
on that tick. Rails is an analytic conic; a burn cannot be expressed in
it. This is the trigger that actually removes the keypress — the altitude
rule alone still leaves you pressing P to burn from a 400 km orbit. The
inverse holds: when thrust returns to zero and the vessel is clear of the
band, the engine hands it back to rails, and warp is available again.

**Mode authority — the design correction.** The first draft returned
EVERY coasting physics vessel to rails as soon as it was clear. That
broke six existing tests and would have made `SwitchToPhysics` useless:
you would call it and get yanked back a tick later. The fix is to record
*who owns the mode*. An explicit `SwitchToPhysics` clears
`Vessel.ModeIsEngineManaged` — the caller asked for physics, so automatic
switching will not take it away; `SwitchToRails` hands ownership back.
Engine-initiated entries (threshold crossing, thrust) stay engine-managed
and return on their own. With that rule in place all 155 pre-existing sim
tests passed — 154 of them literally unchanged, which is the strongest
evidence the semantics are right. *(The 155th was edited: the save-schema
test hard-codes the version string and had to move v4→v5. Review
wf_a03022bb caught the original wording here claiming "unchanged" of all
155.)*

Authority is **saved** (schema v5; older versions rejected without
migration, the standing rule). Without it, a reload would hand a
deliberately-flown vessel back to automatic switching and the trajectory
would diverge from the pre-save run — exactly what Phase 5 exists to
prevent.

**Manual rails inside the band is refused, not remembered.** With the
policy on, a manual `SwitchToRails` below the threshold would be undone
at the next tick. Remembering that the caller asked would mean more
saved state; refusing by name costs nothing, cannot diverge across a
reload, and reads the same way as Phase 7's existing refusal inside an
atmosphere. `AutoModeSwitching = false` is the documented override.

**Exactness.** Entry is an exact-tick scheduled event, so 1e6× warp
cannot step over it — pinned not by comparing entry ticks (the tick a
call *ends* on depends on `Advance`'s remainder re-clamp) but by the
stronger property: the trajectory 500 ticks after the crossing is
**bit-identical** at 1× and at 1e6×. Exit is detected at the integration
substep that satisfies the condition and the conic is recovered from
THAT state with THAT epoch, so the exit is independent of how many ticks
the surrounding chunk happened to cover. Element recovery can throw in
the parabolic band; the vessel simply stays in PHYSICS and is retried
next chunk — automatic switching must never be able to crash a running
simulation.

**Consequence to know.** Forced entry applies to every registered vessel,
not a focused one (Phase 7's existing uniform rule), so a background
vessel whose periapsis dips into the band puts the whole simulation under
the 100× physics warp cap until it leaves. The escape hatch is the
existing `Remove()`.

### §38 addendum — what review wf_a03022bb changed (2026-07-25)

12 findings verified, 12 confirmed, 0 refuted (15 more were logged below
the verification cap and worked through by hand). Five were real defects
in the shipped round:

- **The thrust trigger smuggled vessels past the warp cap.** `Advance`
  clamps and chunks BEFORE stepping, so a trigger living inside `StepBy`
  was invisible to both: one `Advance(1_000_000)` integrated a million RK4
  substeps in a single call and burned a 2000 kg vessel down to 0.09 kg
  before throwing. The scan now runs at the top of `Advance`, before the
  clamp.
- **A failed exit stranded the vessel in the past.** The conic was
  recovered AFTER the substep loop had already broken, so a throw (the
  parabolic band, or a radial state with h = 0) left the vessel holding a
  state from an earlier tick while the clock ran on. Recovery is now
  attempted before the exit is committed to; failure simply means no exit
  this substep.
- **The policy was load-time, not live.** Toggling `AutoModeSwitching`
  left already-armed forced entries to fire anyway. The setter now
  re-predicts every rails vessel's transition.
- **The save dropped two things**: an explicit `physicsAltitude` (so every
  mode boundary in a reloaded world moved) and the policy itself. Both are
  saved now — the body block carries the RESOLVED threshold, so a later
  change to the default rule cannot silently move an old save's
  boundaries.
- **`BisectFirstTickInside`'s seed-correction walk was unbounded.** A dip
  shallower than the sampling interval has no tick inside it; measured, a
  100 nm dip scanned 3.36 million ticks (1 s) before a tick landed inside
  19 orbits later. Round 7 made that reachable on every body. The walk is
  now bounded and returns null instead.

Two thresholds that could never mean anything are now refused at load
rather than silently ignored: below the atmosphere top (Phase 7 forces
physics first, so a lower value can never fire) and beyond the SOI
(nothing could ever return to rails).

Five acceptance pins were too weak to fail and were rewritten: LANDED
(mode reads "Landed" even while a vessel takes off and re-lands every
tick — mass, touchdown speed and the Touchdown event are the real
observables); the thrust tick (mode alone is satisfied by a trigger that
drops a tick of burn — one tick of propellant, ṁ·dt, is the observable);
the hysteresis band (a 14 cm margin passed the count-based test); the
entry tick (it asked the predictor where the crossing was and then checked
the controller agreed — now the property is physical and never consults
the predictor); and the re-arm after an exit (every test watched a single
pass, so "the feature works exactly once" was invisible). Ten mutants
killed, every restore verified.

**Known and accepted:** `Separate()` debris is engine-managed, so it
returns to rails on its own once clear — which is what keeps warp
available after a staging event, but it does differ from Phase 8's
"spawns a PHYSICS vessel" reading. Flagged in the queue.

## §39 — Attitude dynamics: Euler integration, tensor inversion, normalization (Phase 10)

Design record: `docs/PROPOSAL-PHASE-10-ATTITUDE.md` (all eleven decisions
ratified 2026-07-25). Every number below was measured on this machine by
`AttitudeEvidence` (a skipped generator in the Sim tests, flipped to `[Fact]`
to regenerate), not estimated.

**One integrator, not two.** Orientation and body-frame angular velocity ride
the SAME RK4 as position/velocity/mass. There is no second timestep, no
sub-stepping for rotation, and no way for the two halves to land on different
ticks. The Phase 4/7 overloads forward into that shared core with no rigid
body attached; `LegacyIntegratorGoldenTests` pins their output to the BIT
using constants captured from the build at commit `832e4a8`, before
`PhysicsIntegrator.cs` was touched. Comparing the old path against the new one
would have been circular, which is why the pin is a golden value instead.

**Euler's equations in the body frame,** `ω̇ = I⁻¹(τ − ω × Iω)`, with the
tensor constant because the body frame is where it is constant. Quaternion
kinematics `q̇ = ½·q⊗(ω, 0)` — the pure quaternion multiplies on the RIGHT
because ω is body-frame; with a world-frame ω it would multiply on the left,
and the two are not interchangeable. Pinned by
`QuatDTests.Derivative_UsesBodyFrameOmega_RightMultiplication`, which asserts
the left-multiplied form is NOT equal.

**Measured conservation, torque-free asymmetric body** (I = diag(1000, 2000,
3000) kg·m², ω₀ = (0.3, 0.7, 0.1) rad/s, dt = 0.02, one simulated hour,
driven through the real controller):

| quantity | value at 1 h | relative drift |
|---|---|---|
| ‖L‖ | 1462.8738834580993 | 2.561e-10 |
| E_rot | 549.9999997337951 | 4.840e-10 |

The offline stdlib-Python RK4 in `tools/make_attitude_reference.py` drifts
**2.561e-10 and 4.840e-10** over the same hour — the same figures to four
significant digits, which is the honest statement of the bound: this
integrator conserves as well as RK4 at this step size can, and no better.
The acceptance threshold is therefore **1e-9 relative over one hour at
dt = 0.02**, a factor of ~2 above the floor rather than an arbitrary round
number. Both quantities drift secularly, as RK4 must; there is no symplectic
structure here and none is claimed.

**Dzhanibekov as a discriminator, and its limit.** Spin about the intermediate
axis flips at t = 2.076 s and again at 6.227 s (dt = 0.001), matching the
offline reference to 2 ms. Mutation testing found that the TIMING alone does
not pin the sign of `ω × (I·ω)`: the flip is time-symmetric, so a flipped sign
still flips, on the same schedule. What discriminates is the handedness — ω at
the first flip is (5.000243940404453, −0.007780517249195184,
−2.88674785087253), and that is now pinned too. Stated because a test that
looks decisive and is not is worse than no test.

**Tensor inversion by closed-form cofactors.** `InertiaTensor.Solve` forms the
adjugate and divides once by the determinant: branch-free and pivot-free once
entered, so it is bit-reproducible (Invariant 6). An LDLᵀ with pivoting would
branch on data and is rejected for that reason alone. `Determinant` is computed
by the SAME cofactor expansion, so `IsInvertible` can never accept a tensor
that `Solve` then throws on. Cost is ~30 flops per RK4 stage per vessel —
negligible against the gravity and drag terms, and it buys not having to cache
an inverse that would then have to be invalidated.

**Semi-definite at construction, definite at the chokepoint.** A point mass has
zero inertia about the axis through it, and a rod of point masses has zero
about the rod; both are legitimate composition intermediates, so
`InertiaTensor` admits them with a scale-relative tolerance of **1e-12** on the
principal minors (composition sums round, and an exactly-singular tensor can
land a few ULP negative — rejecting that would make the parallel-axis theorem
unusable). Strict invertibility is demanded exactly once, in
`SimulationModeController.SetMassProperties`, where the game hands over a
vessel's aggregate. The triangle inequality on the principal moments is
documented but NOT enforced (ratified decision 10).

**Quaternion normalization once per COMPLETED step,** never per stage:
per-stage normalization would distort the derivative estimates it is meant to
protect. Measured worst `|‖q‖ − 1|` over a simulated hour of asymmetric
tumbling: **2.220446049250313e-16** — one ULP, not a drift budget. The
acceptance threshold is 1e-12, which is slack by four orders of magnitude and
would catch a normalization that was removed or moved.

**Torque geometry is exact where it can be.** A thruster mounted AT the centre
of mass has a bit-exactly zero arm, so its torque is bit-exactly `Vec3d.Zero` —
measured: ω = (0, 0, 0) and 0° turned after a 10 s burn. The same engine
mounted 1.2 m off-axis gives ω = (0, 14.999999999999872, 0) rad/s and 22.82°
turned, on identical mass and identical propellant spend (1899.9999999999773 kg
both times). That pair of lines is the phase in one measurement.

**LANDED attitude is analytic, like LANDED position.** The pose is frozen into
the body-fixed frame at touchdown and composed with the parent's spin on read,
so it costs one quaternion multiply and is exact at any warp. Measured: the
frozen pose is bit-identical after 20 × `Advance(1_000_000)` at 1e6× warp, and
the quarter-sidereal-day pose matches the analytic quarter turn with
`|dot| − 1 = −1.11e-16`. Takeoff inherits ω_world =
(−3.39e-21, 7.292115857915991e-05, 3.39e-21) against a parent spin of
(0, 7.292115857915991e-05, 0) — exact in the spin component, with the two
zeros carrying the rounding of the body-frame round trip.

**Aerodynamic torque, and what it is not.** Drag acts at
`Vessel.CenterOfPressure` when set, giving `(cop − com) × F_drag`; the
acceleration expression is untouched from Phase 7 to the bit, and the force is
recomputed separately for the torque so it cannot perturb it. `DragArea` stays
the scalar Cd·A, so drag MAGNITUDE does not vary with attitude — a capsule
feels the same drag broadside as nose-on. Measured, released 119.84° off
retrograde: a centre of pressure 4 m downwind swings to **0.53°** and back to
120.27°; 4 m upwind stays in **[119.68°, 179.95°]**, running away to the
opposite equilibrium. There is no damping term, so the stable case oscillates
forever rather than settling — a ratified consequence of decision 3, not an
oversight. A game that wants settling adds rate damping through
`ControlTorque`.

**Depletion never scales the tensor** (ratified decision 1). Measured cost,
stated plainly: a vessel burning 2000 → 1360 kg keeps the tensor it was given,
so it stays harder to rotate than it should be until the game recomposes. The
engine cannot know how the tanks drain, and a uniform scale would hold the
centre of mass still, which is precisely the effect a builder wants to feel.

**Determinism and saves.** Two identical scripted runs (throttle steps,
periodic control torque, 800 ticks) agree exactly, and save → load → save is
byte-identical at 3074 bytes on schema v6. Attitude is written in every mode:
rails freezes it, and a frozen value is still state. v5 is rejected without
migration — the standing rule.

**Warp.** Attitude advances only in PHYSICS, already capped at 100× (§30).
Substep length is unchanged, so accuracy per sim-second stays
warp-independent. Nothing new.

---

## §40 — Adversarial review of Phase 10: what the numbers actually pinned

The Phase 10 review (3 opus finders — contract / numerics / test-honesty — plus
one high-effort sonnet refuter per finding, each worktree-isolated, the refuter
instructed to *refute* and to default to refuted when uncertain) returned 11 raw
findings, 11 after dedup, of which **9 survived refutation and 2 were killed**.
Nothing was dropped by the fan-out cap (11 ≤ 12). The nine collapse to seven
distinct defects: findings 3 and 4 are one root cause reported from the source
side and the test side.

Four of the seven were **missing pins, not wrong numbers** — the implementation
was already correct and stayed byte-for-byte unchanged. That distinction is the
point of this entry: §39 claimed coverage that the tests did not actually
deliver, and a claim of coverage is a numerical decision like any other.

**Tensor invertibility now requires FINITE minors, not merely positive ones.**
`IsInvertible` tested `Ixx > 0 ∧ minor2 > 0 ∧ det > 0`. For a tensor with
components near `double.MaxValue` the cofactor determinant overflows to `+∞`,
which passes `> 0`; `Solve` separately refuses a non-finite determinant. So the
chokepoint accepted a tensor the integrator then threw on, mid-`Advance`, from
an exception whose XML doc says "unreachable from the integrator" — flatly
contradicting §39's claim that "`IsInvertible` can never accept a tensor that
`Solve` then throws on". The predicate now checks `double.IsFinite` on all
three minors. Threshold unchanged otherwise; `DefinitenessTolerance` is
untouched. The §39 claim is now true, and asserted as an implication over a
theory of four tensors (overflowing, underflowing, ordinary, singular) rather
than case by case.

**`InertiaTensor.Rotated` computes R·I·Rᵀ, and now nothing else passes.** Every
test of `Rotated` used a rotation about a principal axis. For those, R·I·Rᵀ and
Rᵀ·I·R differ *only* in the sign of the products of inertia — and no test
asserted a product's sign. Swapping the two rotations (a one-token slip) left
all 494 tests green while a part mounted at any angle that is not a multiple of
90° acquired a mirror-image tensor: `diag(100,200,300)` turned 45° about Z gives
`Ixy = +50` correctly and `−50` transposed, so a builder's off-angle booster
would have cross-coupled the wrong way. This is exactly the handedness class
the Dzhanibekov pin exists to catch (§39) — but that pin only ever covered the
*vessel* tensor, never the part-level rotation that produces it.

Pinned now on a **general axis** — 0.7 rad about (1,2,3) — so the transposition
is visible in all six components rather than in a sign:

| component | R·I·Rᵀ (correct) | Rᵀ·I·R (the slip) |
|---|---|---|
| Ixx | 154.4859710076236 | 147.5451436110055 |
| Iyy | 170.24679214552992 | 184.1284469387661 |
| Izz | 275.26723684684646 | 268.32640945022837 |
| Ixy | 45.817463857111036 | −29.723878048273654 |
| Ixz | −59.13565958934531 | 57.78139354327649 |
| Iyz | −9.6314688900842 | −44.06635272070321 |

Both columns are printed by `tools/make_attitude_reference.py` (stdlib Python —
this machine has no SciPy), which builds R by Rodrigues and multiplies the
matrices out independently of the C#. The generator gained a *mounted*-part case
too — rotate, then parallel-axis shift — which is the composed act
`MassProperties.Part` performs and the one a builder actually calls. Tolerance
1e-12 on the rotation, 1e-11 on the mounted case (the parallel-axis shift adds
one more rounding).

**The LANDED pose freeze is a change of frame, and that is now measured.** The
freeze stores `R(t_td)⁻¹ · q_td`. Dropping the `.Conjugate()` left all 494 tests
green because none of the three (j) tests compared the landed pose against the
pose the vessel actually *had* at touchdown — and the headline "bit-exact under
1e6× warp" assertion was on a field nothing in the warp path can write, so it
could not fail. The error is unbounded in touchdown time: at t = 407.44 s Terra
has turned 0.0297 rad, so the reported pose jumped 2× that (3.4°) at the
touchdown tick; a landing a quarter sidereal day in would jump 180°. Pinned by
continuity across the touchdown tick to 1e-5 rad, which is four orders of
magnitude below the 0.0594 rad the mutation produces and three above the
≤1.5e-6 rad the pose legitimately co-rotates between the sub-tick touchdown
instant and the end of that tick.

**Torque arms are measured from the centre of mass, and both arms now say so.**
Every centre-of-pressure test set `com` to exactly `Vec3d.Zero`, so `cop − com`
could be replaced by `cop` with all 223 Sim tests green — a 20% low restoring
moment on the phase's own reference stack (arm 2.0 m instead of 2.5 m), which
changes the weathervaning period and the trim attitude of every off-centre
reentry. Pinned by an invariance rather than a magnitude: two vessels with the
same arm `(cop − com)` but different absolute geometry fly **bit-identically**,
and a different arm does not — so the equality is a measurement, not a
tautology. The thruster arm had the mirror-image gap: the (d) zero-torque case
mounted the thruster at the centre of mass but thrusted *along the mount
vector*, so the torque was zero even about the body origin. It now thrusts
along −X from a mount at (0,0,1.5), where ignoring the centre of mass yields
−7500 ŷ.

**One rule for a tensor-less vessel, in one place.** Three paths disagreed:
`SetRigidPropertiesInternal` zeroed the spin but kept the pose, `EnterPhysics`
forced identity, and `ParentRelativeAttitude` reported identity regardless. The
gap was observable through the save file, which wrote the raw field: a PHYSICS
vessel whose tensor had been cleared re-saved 4 bytes different at the
`Orientation` block, breaking Phase 5 acceptance (a). Decision 8 now reads *no
rotational inertia ⇒ no attitude at all* — identity pose, zero spin — enforced
by a single private `Vessel.Admissible` that every write path routes through.
An illegal hand-edited save is normalised rather than refused, matching what
the live chokepoint does when it clears a tensor.

**What the two refuted findings were, and why they died.** (1) "Acceptance (b)
is blind to the orientation half" — true that the Euler-equation tests cannot
see a quaternion convention inversion, but `QuatDTests.Derivative_UsesBodyFrame`
`Omega_RightMultiplication` is a purpose-built pin that fails immediately under
that exact mutation; the finder had only run the Sim project. (2)
"`PreviousOrientation` / `InterpolatedAttitude` are entirely unpinned" —
factually true and reproduced, but structurally identical to the
`PreviousPhysicsPosition` / `InterpolatedPhysicsPosition` pair that has shipped
unpinned since an earlier phase. Established precedent for render-only
interpolation over already-tested primitives, not a Phase 10 regression.

---

## §41 — Phase 11: validation strictness

**No epsilon slop, anywhere.** Every predicate in `StarSystemValidator` is an
exact double comparison against the same bound the corresponding constructor
already enforces — `mu > 0.0`, `radius > 0.0`, the same eccentricity-vs-`a`
sign rule. Design record §5 rules this out as a choice, not a default: a
tolerance window would let a file validate clean and still throw inside
`CelestialBody`'s constructor, which breaks the validator's whole reason for
existing — aggregate every issue, once, before construction. The property
that actually matters is validate-clean ⟹ construct-clean, and it only holds
if both paths compare the identical number the identical way; a fuzzy match
on one side and an exact one on the other would reopen exactly the gap
Phase 11 exists to close.

**`periapsis-below-surface` is `≤`; `child-outside-soi` is `>`.** Both are
boundary comparisons and they are opposite on purpose (ratified decision 6).
A periapsis exactly on the parent's surface (`a(1−e) == radius`) is already
physically wrong — the orbit grazes the ground — so the comparison is
inclusive and the file is rejected. An apoapsis exactly on the parent's
Laplace SOI (`a(1+e) == soi`) is not: the SOI boundary is itself an
idealization of a three-body problem, not a physical wall, so an exact touch
is left alone by the strict `>` and instead falls to `soi-exceeds-parent` —
a warning that fires on a wider, softer condition (the child's own SOI, not
just its apoapsis, reaching the parent's boundary). Making the ERROR
inclusive here instead would turn one ULP of floating-point noise into the
difference between "loads" and "refused" — an error/legal coin-flip at
exactly the value a well-formed system is likeliest to produce (a moon's SOI
sized to just fit). `Validator_SoiThreshold_IsBitIdenticalToCelestialBody`
pins the knife edge directly: apoapsis at the real `SoiRadius` — no error,
only the warning; one `BitIncrement` above it — the error fires.

**The parabolic band is the existing one, not a new tolerance.**
`orbit-domain` rejects `|e − 1| < 1e-9`, the same excluded band
`OrbitalElements.Validate` already enforces (§11). Phase 11 does not invent
a second "basically parabolic" threshold; it reuses the one the Kepler
solver already cannot converge near, so a file that validates as elliptic or
hyperbolic is one the solver can actually resolve.

**`sibling-soi-overlap` is deliberately over-eager.** The check reduces each
child to a radial annulus, `[periapsis − ownSoi, apoapsis + ownSoi]`, and
warns on any pair of siblings whose annuli intersect — ignoring phase (where
each body actually sits at a given time) and mutual inclination entirely.
Two moons on inclined, out-of-phase orbits whose spheres of influence never
actually come near each other in three dimensions can still trip this
warning if their radial bands overlap on paper. That is accepted, not a
defect: patched conics has no representation for two truly overlapping
spheres of influence, so a lint should over-warn on geometry that is
probably fine rather than stay silent on geometry that will misbehave later.
It is a WARNING, never an ERROR, so the conservative bias costs the author a
glance, not a rejected file — the right trade for an authoring lint (design
record §5).

**The SOI number is one number, pinned to the bit.** `LaplaceSoiRadius`
moved out of the `CelestialBody` constructor into one `internal static`
(`CelestialBody.cs`) that the constructor and `StarSystemValidator` both
call — one implementation called twice, not two implementations kept in
sync by convention. Acceptance pin (f) — design record §10 — proves this
rather than assuming it: `Validator_SoiThreshold_IsBitIdenticalToCelestialBody`
loads a real system, reads its `CelestialBody.SoiRadius`, then validates a
synthetic moon whose apoapsis sits at exactly that value (clean — the
knife-edge case above) and at `Math.BitIncrement(soi)`, one ULP above it
(the error fires). A tolerance-based comparison could only ever show "close
enough"; the bit-increment step can only pass if the two call sites compute
the literal same double from the same formula.

**Implementation-time ruling: a malformed rotation axis is an ERROR, not a
silent default.** The design record's `rotation-invalid` row covers a
non-unit axis but is silent on what happens when `axis` is present with the
wrong number of components. The constructor path already has an answer:
`StarSystem.Build` reads `r.Axis is { Length: 3 } axis ? … : Vec3d.UnitY` —
anything that isn't exactly three components, 2 or 4 or empty, silently
becomes +Y with no complaint. The validator does not mirror that leniency.
`rot.Axis is not null` with a length other than 3 is `rotation-invalid`,
naming the actual component count and pointing at the fix — the message
reads "…it needs exactly 3 (or omit for +Y)". This is a deliberate
divergence from "mirror the constructor bound exactly": there is no
constructor *bound* to mirror here, only constructor *behavior*, and that
behavior is precisely the kind of silent normalization ratified decision 9
already forbids for a non-unit axis. The same principle extends to a
malformed one — the validator reports, the author decides, full stop. Recorded
here as an honest implementation-time ruling: the design record's rule table
does not carry this case, and the choice was made while writing the code,
not while writing the proposal.

**Amendment (adversarial review wf_84063d2e, 2026-08-02): one field, one
`physics-altitude-invalid` line.** The rule's three clauses (non-finite/≤ 0,
below the atmosphere top, exit radius ≥ SOI) now sit together at the end of
the per-body walk — §5 table order — and are mutually exclusive. Before, the
SOI clause was emitted early (above atmosphere/rotation/terrain/sea-level, so
the report could list it out of document order) and independently, so a
single `physicsAltitude` that was both under the air top and past the SOI
produced two lines where `CelestialBody`'s constructor throws exactly one.
The surviving clause is the one the constructor picks: it tests the
atmosphere top first, and the validator now mirrors that order too, not just
the bounds.

**Amendment (adversarial review wf_84063d2e, 2026-08-02): `body-null`.** A
JSON `null` inside a `children[]` array deserializes to a null DTO — System
.Text.Json ignores the non-nullable element annotation — so the walk used to
dereference it and `Validate` threw `NullReferenceException`, violating the
never-throws guarantee; it is now the ERROR rule `body-null` at the parent's
path + `/(null)`, reported without recursing into the null, so `Validate`
returns normally and `LoadFromJson` refuses the file with the documented
`InvalidDataException` like every other content error.

---

## §42 — Physical-atmosphere derivation (Phase 12)

Design record: `docs/PROPOSAL-PHASE-12-PHYSICAL-ATMOSPHERES.md`, ratified in
full 2026-08-02. `AtmosphereDerivation` (internal static, Engine.Sim) is the
one implementation the loader and the validator both call — the
`LaplaceSoiRadius` pattern applied to a second quantity.

**R_gas = 8.314462618 J/(mol·K) is exact, not measured.** It is the CODATA
2018 value, and it stopped being an empirical constant with the 2019 SI
redefinition: the kilogram, ampere, kelvin, and mole are now fixed via exact
defining constants (including the Boltzmann constant and the Avogadro
constant), and R = N_A·k_B follows as a product of two exact numbers. No
other physical constant enters the derivation.

**The derivation and its stated assumptions.** Mean molar mass
M = Σ(fᵢ·Mᵢ)/Σfᵢ; surface gravity g = μ/R² (Newtonian, evaluated at the
body's own radius — no altitude dependence, matching Phase 7's constant-g
exponential model); scale height H = R_gas·T/(M·g); sea-level density
ρ₀ = P₀·M/(R_gas·T). The temperature T is a single isothermal value — this
is not a simplification made for convenience, it is the exact regime in
which a single scale height is self-consistent at all. A lapsed or layered
atmosphere has no single H, and Phase 7 ratified the single-exponential
model; Phase 12 derives that model's two parameters, it does not extend it
(design record §9).

**Op order is fixed to match the committed generator, and turned out not to
need the ≤2-ULP contingency the design record allowed for.** The C# op
order — `g = mu/(radius*radius)`, `H = GasConstant*temperature/
(meanMolarMass*g)`, `rho0 = surfacePressure*meanMolarMass/
(GasConstant*temperature)`, and `MeanMolarMass`'s sequential document-order
sums `Σ(fᵢ·Mᵢ)` and `Σfᵢ` — was written to mirror
`tools/gen_atmosphere_reference.py` term-for-term, not just formula-for-
formula. `AtmosphereDerivationTests` asserts all four reference cases
(earth-like, Venus-like, gas-giant H₂/He, single-species trace-N₂) with a
plain `Assert.Equal(double, double)` — bit-exact, no tolerance — against the
generator's own `repr()` doubles for meanM, ρ₀, and H, and every one passed
on the first attempt. **Stated plainly: same op order, correctly-rounded
IEEE-754 ops on both sides, means bit-exact was the expected outcome, and
the contingency was never invoked.** `Loader_PhysicalForm_DerivesBitEqualToDerivationCall`
extends the same guarantee to the loader path via `BitConverter
.DoubleToInt64Bits` equality.

**Exactly what "bit-identical wherever consumed" is pinned by, and where**
*(tightened 2026-08-02, adversarial review wf_42fa8434 finding C1: the
earlier wording — "a proven property, not an aspiration" — claimed for both
consumers what only one of them had. There are two consumers, and their
pins are not equally strong.)*

- **Loader path: bit-pinned.** `Loader_PhysicalForm_DerivesBitEqualToDerivation
  Call` compares `StarSystem.LoadFromJson`'s stored ρ₀/H against a direct
  `AtmosphereDerivation` call under `BitConverter.DoubleToInt64Bits`.
- **Validator path: message-pinned.** `StarSystemValidator` duplicates the
  same step-4 orchestration, and its derived ρ₀/H are locals — they never
  leave the method except inside the `atmosphere-invalid` message, and that
  rule only asks "finite and > 0". So any arithmetic error there that left
  both values finite and positive was invisible: swapping `dto.Mu` and
  `dto.Radius` in its derivation call (g = μ/R² ≈ 9.82 → R/μ² ≈ 4e-23) kept
  the whole solution green. `Validator_PhysicalForm_DerivedMessageIsBitEqual
  ToTheDerivationCall` now pins the message against the decimal strings of
  the very numbers this same function returns — argument order included —
  and `Validator_ExplicitMolarMass_BeatsPreset_InTheDerivedMessage` pins its
  molar-mass resolution order (author-supplied value first, preset second)
  the same way. This is a decimal-string pin, not a bit pin, because the
  round-trip `"R"`-shortest rendering in the message is the entire
  observable surface the validator offers. The orchestration duplication
  itself stays parked: it is now pinned on both sides, so it is safe, but
  it is still duplicated.

**The 1e-9 fraction-sum band: why a band, and why reject instead of
renormalize.** Author-typed fractions like 0.78/0.21/0.01 are decimal
literals; their binary doubles do not sum to exactly 1.0, so an exact
`sum == 1.0` comparison would reject well-formed files on FP noise the
author never introduced. But silently rescaling the fractions to force the
sum to 1.0 would violate the no-silent-normalization principle Phase 11
ratified as decision 9 (a malformed rotation axis is reported, not
defaulted; the same stance applies here) — an author who mistyped a
fraction deserves an error naming the actual sum, not a quietly "corrected"
atmosphere. `species-sum` is therefore `Math.Abs(sum - 1.0) > 1e-9`: outside
the band, ERROR, naming the sum; inside it, fractions are used exactly
as-given (never rescaled), which is why `AtmosphereDerivation.MeanMolarMass`
divides by Σfᵢ rather than assuming it is 1 — a sum of 0.999999999 or
1.000000001 still needs the honest weighted mean.

**Implementation-time finding: the exact literal `1e-9` boundary is a
proven equivalent mutant, and the reason is a Sterbenz argument, not
non-coverage.** Mutating `> 1e-9` to `>= 1e-9` in `StarSystemValidator`
left every targeted test green — not because no test exercises the
boundary, but because no achievable `sum` can make `Math.Abs(sum - 1.0)`
bit-exactly equal to the literal double `1e-9` in the first place, so `>`
and `>=` decide identically for every reachable input:

- For any double `sum` in `[1.0, 2.0)`, Sterbenz's lemma guarantees
  `sum - 1.0` is computed exactly (no rounding) — the result lands on the
  grid spaced `2^-52 ≈ 2.2204460492503131e-16` apart (the ULP-at-1 grid;
  `sum` values just below 1.0 land on the finer `2^-53` grid one tick
  down, by the same argument mirrored below 1.0).
- `1e-9 / 2^-52 ≈ 4,503,599.627…` is not an integer: the literal double
  `1e-9` is not a multiple of that grid spacing, so it sits strictly
  between two representable values **on the above-1.0 grid**
  (`9.99999860695766e-10` below, `1.000000082740371e-09` above) and is
  never itself a reachable `|sum - 1.0|`. The largest legal sum above 1.0
  is therefore `1.0000000009999999`, and the first illegal one is
  `1.000000001`.
- **The below-1.0 side has its own, different numbers** *(corrected
  2026-08-02, adversarial review wf_42fa8434, dropped finding D2: the pair
  printed above is the above-1.0 pair, and an auditor checking the lower
  edge against it was being handed a value that is not reachable there at
  all.)* `1e-9 / 2^-53 ≈ 9,007,199.25…` is likewise not an integer, so the
  argument holds on that grid too, but the achievable edges are
  `9.999999717180685e-10` (sum `0.999999999`, legal) and
  `1.000000082740371e-09` (sum `0.9999999989999999`, illegal). Both sides
  are now pinned, by `Validate_SpeciesSumBoundary_ExactlyAtBand_IsLegal_
  OneUlpOver_IsSpeciesSum` above 1.0 and `Validate_SpeciesSumBoundary_
  BelowOne_ExactlyAtBand_IsLegal_OneUlpUnder_IsSpeciesSum` below it — the
  latter added in the same review, because with every fixture at 1.0 or
  1.1 the `Math.Abs` could be dropped from the rule entirely with the
  whole solution green, which would have accepted a mixture summing to 0.9
  and derived a silently thin atmosphere from it.
- Therefore `> 1e-9` and `>= 1e-9` are extensionally identical over every
  double `sum` that can actually arise from summing fractions — the
  textbook definition of an equivalent mutant, here proven rather than
  merely observed to survive.

This is documented, not waived: the mutation-kill evidence for that line
substitutes the threshold itself (`1e-9` → `2e-9`), which the existing
boundary fact kills cleanly, confirming the comparison is live even though
the `>`/`>=` mutant on the unreachable literal is not killable by
construction. The correct test construction for the real boundary is a
`Math.BitDecrement`/`Math.BitIncrement` grid search — starting from
`1.0 + 1e-9` and walking down to the largest achievable sum still inside
the band, then one bit-increment past it — the same knife-edge idiom
`Validator_SoiThreshold_IsBitIdenticalToCelestialBody` used for the SOI
boundary in Phase 11 (§41). See `Validate_SpeciesSumBoundary_ExactlyAtBand_
IsLegal_OneUlpOver_IsSpeciesSum` in
`tests/Engine.Sim.Tests/SystemValidationTests.cs`. Naive decimal
arithmetic does NOT construct this boundary correctly: `0.5 + (0.5 +
1e-9)` looks, in decimal, like it should sit exactly at the band edge, but
the double sum is `1.000000082740371e-09` away from 1.0 — already past
the band, on the illegal side — because `0.5 + 1e-9` itself rounds before
the second addition. A fact built from that expression would silently pin
the wrong side of the line.

**Preset table provenance and the author-wins rule.** The eleven molar
masses in `AtmosphereDerivation.PresetMolarMasses` are the IUPAC 2021
standard atomic weights, **derived** (not restated) by the committed
reference generator: `tools/gen_atmosphere_reference.py` carries the
element table — conventional atomic weights for the six elements whose
standard weight is an interval (H 1.008, C 12.011, N 14.007, O 15.999,
S 32.06, Ar 39.948), published values for He and Ne — sums each formula in
exact decimal, and rounds to 3 decimals in g/mol; its footer prints all
eleven and `PresetTable_EveryValueMatchesTheOfflineGenerator` pins them.
*Amended 2026-08-02 (adversarial review wf_42fa8434, finding C7): SO2 was
0.064066, which is unreachable from that table — S 32.06 + 2 × O 15.999 =
64.058 g/mol — and was corrected to 0.064058; it was the only one of the
eleven that failed to reproduce, and the provenance was circular (the
script hard-coded the same finished numbers the C# table held, so nothing
in the repo could check anything, which is exactly how that one value
drifted). No shipped system definition uses SO2.* Lookup is exact-name,
case-sensitive
(`StringComparer.Ordinal`) — `"n2"` is not `"N2"`. An author-supplied
`molarMass` always wins, preset name or not: the table is a fallback for
"nothing heavy," never an override.

**Decision-11 consequence, stated plainly: species are absent after
save/load, by design.** Save schema stays v6. `AtmosphereModel`'s four
resolved fields (`seaLevelDensity`, `scaleHeight`, `topAltitude`,
`composition`) are sim/system state and round-trip bit-identically, exactly
like every other body field. `CelestialBody.AtmosphereSpecies` is not:
species triples are system-definition data, the same category as μ and
radius, not sim state, and the save format was never extended to carry
them. `SaveLoad_PhysicalFormBody_ResolvedFieldsRoundTrip_SpeciesNullByDesign`
pins this directly — a physical-form body's `AtmosphereSpecies` is
non-null before a save/load cycle and `null` after, on the same object
whose derived atmosphere fields are bit-identical. This is not a gap to
close; a reload reconstructs a `StarSystem` from the save's resolved
fields alone, with no system-definition JSON in hand to re-derive species
from, so `null` is the only honest value it could produce.

**The derived-values flow-through reuses the existing bound, by rule.**
Physical-form inputs that individually pass `species-invalid`,
`species-sum`, and `atmosphere-physical-invalid` are not automatically
safe: an author can still write a `surfacePressure`/`temperature`/species
combination whose derived ρ₀ or H is non-finite or non-positive (e.g. a
temperature so high, or a mean molar mass so small, that the derived
numbers leave the physically sane range). Rather than adding a fifth rule,
this case falls through to the **existing** `atmosphere-invalid` bounds
check the legacy form has always used — one bounds rule for both authoring
forms, per cascade suppression (a body with a species or sum error never
reaches this check at all). The message names the derived numbers
explicitly, with the word "derived" attached to each one
(`"atmosphere (derived: seaLevelDensity … kg/m³, derived: scaleHeight … m,
topAltitude … m) — every field must be finite and > 0"`), so a physical-form
author sees the physics-space number their inputs produced, not a
legacy-form field name they never wrote. All three sub-predicates of that
bounds check (ρ₀, H, topAltitude) are individually pinned as of the
wf_42fa8434 review — before it, only ρ₀ was, and a physical-form atmosphere
with **no `topAltitude` at all** was silently accepted by the mutant that
dropped its clause.

**Parked, known, and shared with the legacy form: a degenerate-but-positive
scale height.** That bounds check rejects non-finite and non-positive H; it
does not reject an H so small that `AtmosphereModel.DensityAt` returns
`+Infinity` below the datum — `exp(−alt/H)` overflows once `H < 1/709.78 ≈
1.4e-3 m` and the altitude is negative, which PHYSICS mode can reach because
`PhysicsIntegrator` passes `r − BodyRadius` straight through (Phase 9b
terrain puts vessels under the datum sphere). This is **not** new in Phase 12
and **not** specific to the derived path: an author could always write
`"scaleHeight": 5e-324` directly in the legacy form, and the derived path
reuses that same bound by rule. Reaching it from physical inputs requires
T < 4.6e-8 K, g > 6.1e7 m/s², or M > 1.7e5 kg/mol — no plausible planet.
Documented as a known property of the Phase 7 atmosphere model's domain,
deliberately not changed here: tightening it changes the LEGACY bound, which
is Phase 7 API and needs a ruling (adversarial review wf_42fa8434, dropped
finding D3).

---

## §43 — Impact craters: profile, cap, and scaling (Phase 13a)

Design record: `docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md` §6, pinned by
`docs/PROPOSAL-PHASE-13A-INTERFACE-ADDENDUM.md` decisions A3–A6 and A11,
ratified 2026-08-02. `CraterProfile.Evaluate` (public, `Engine.Sim`) is the
one place crater height is computed; `CelestialBody.SurfaceRadiusAt` sums
it in for the physics surface, and `Engine.Rendering` never references
`Engine.Sim` (that boundary stays intact, Task 9) — instead the game-side
caller passes `d => body.SurfaceRadiusAt(d) - body.Radius` as
`LodSphereGeometry`'s generic `heightFunction` delegate, so the drawn
terrain samples the SAME composed surface indirectly, through the one
function that reads `Evaluate`, rather than through a second
implementation that could drift out of sync with it.

**Profile: piecewise smoothstep, C¹, exactly zero at and beyond the rim
(decision A3).** With `θ = Atan2(‖u×v‖, u·v)` between the sample direction
and the crater center — the cross/dot form, not `Acos(u·v)`, because `Acos`
loses precision fast as its argument approaches ±1 while cross-product
magnitude stays well-conditioned at small angles, and craters are evaluated
almost everywhere near their own center — arc distance `s = θ·R_body`,
normalized `x = s / RadiusMeters`, smoothstep `S(t) = t²(3−2t)`, and rim-crest
constant `c = RimCrestFraction = 0.6`:

```
x ∈ [0, c):  f(x) = −Depth + (Depth + Rim)·S(x/c)      // bowl → crest
x ∈ [c, 1):  f(x) = Rim·(1 − S((x−c)/(1−c)))           // crest → datum
x ≥ 1:       f(x) = 0                                   // exactly zero
```

`S(0) = 0`, `S(1) = 1`, `S′(0) = S′(1) = 0` for both branches, so the
composite is zero-slope at the center, at the crest, and at the rim edge —
C¹ everywhere including the two piece boundaries and the outer edge, which
is what makes composing several craters (below) and displacing an LOD
patch's vertices from the same function (Task 9) both well-behaved rather
than visibly kinked. `RimCrestFraction` is a named constant, not a magic
`0.6` repeated at each call site, because it is read on both sides of the
piecewise split.

**Reference generator and the bit-parity trap.** `tools/gen_crater_reference.py`
(stdlib `math` only — no NumPy/SciPy, per the project's standing stdlib-only
rule) reproduces `Evaluate` operation-for-operation against a reference
crater (R=40 000 m, D=8 000 m, H=2 000 m, on a 6.371e6 m body) and is pinned
by `CraterProfileTests.Profile_MatchesReference` (10 rows spanning bowl,
crest, rim, and beyond) plus `Center_IsMinusDepth`, `Crest_IsRimHeight`,
`AtAndBeyondRim_IsExactlyZero`, and `Antipode_IsZero`. The trap the
generator's header comment names explicitly: `Evaluate` computes `θ` from
the input DIRECTION VECTOR, not from an angle handed in, and `cos`/`sin`/
`atan2` do not perfectly round-trip an angle bit-for-bit — so the script
never feeds its "nominal" x-fraction into the profile directly. Instead it
builds a direction from that nominal angle, then RE-DERIVES θ (and hence x)
from that direction's own components via the identical cross/dot/atan2
arithmetic .NET will run, and evaluates from the re-derived x. Skipping this
step would paste in expected values that are correct for the nominal angle
but up to 1 ULP off from what `Evaluate` actually returns when handed the
constructed direction — a plausible-looking test that fails by exactly one
bit. CPython's `math.{cos,sin,atan2,sqrt}` and .NET's `Math.{Cos,Sin,Atan2,
Sqrt}` were verified empirically to resolve to the same system libm on this
machine (Linux), so the full pipeline reproduces bit-for-bit across the two
languages once that care is taken.

**Composition: additive, in insertion order; order matters only where it
provably changes the rounding.** `SurfaceRadiusAt` sums every crater's
`Evaluate` contribution onto `Radius + Terrain` in `Craters` list order
(insertion order — the same order `AddCraterInternal` appends in and the
save format preserves, §45). Two-crater overlap cannot by itself discriminate
summation order (IEEE-754 addition of exactly two operands is commutative:
`(R+a)+b` bit-equals `(R+b)+a`), which is why
`TwoOverlappingCraters_BothContribute` only proves both craters contribute,
not that order is honored. `CraterOrder_IsPinnedByInsertionOrder_NotJustSum`
is the order-sensitive pin: three fully-overlapping craters with
magnitude-disparate depths are chosen so that three-term left-to-right
addition — NOT associative in general, unlike the two-term case — produces
a DIFFERENT final bit pattern for the insertion order (`((R+e0)+e1)+e2`)
than for the reverse (`((R+e2)+e1)+e0`): bits `4690794733599741974` forward
vs. `4690794733599741973` reversed, one ULP apart, confirmed independently
in CPython and in a throwaway .NET 10 console program on the same left-to-
right double additions. The test re-proves this discrimination live on
every run, so a future edit to the fixture constants that accidentally lost
the discriminating property would fail loudly at that assertion rather than
have the real pin silently pass for the wrong reason. The sea-level clamp
(where present) applies AFTER crater composition, not before (decision A5):
`Math.Max(solid, Radius + sea)` where `solid` already includes every
crater's term, so a bowl dug below sea level floods to the sea-level radius
exactly, and a rim raised above it is unaffected by the clamp
(`SurfaceRadiusAt_SeaLevelClampsAfterCraters`).

**Cap: 64 per body, drop the smallest, ties oldest-first (decision A4).**
`CelestialBody.MaxCratersPerBody = 64`. `AddCraterInternal` always appends
first, then — only if the count now exceeds the cap — does a single
strict left-to-right scan for the smallest `RadiusMeters` and removes
exactly that one, preserving the relative order of everything else. "Ties
oldest-first" falls out of using strict `<` (not `<=`) as the scan's update
rule: the first-seen crater at a given minimum radius stays the drop
candidate unless a LATER one is STRICTLY smaller, so among equal-smallest
craters the earliest-inserted is always the one removed.
`CraterCap_DropsSmallestRadius_TiesOldestFirst` pins the cap boundary
(exactly 64 survive a 65th add), the general case (a large add evicts the
current smallest, survivor order intact), and the tie case directly (two
equal-radius craters at the cap; the earlier-inserted one is gone, the
later-inserted survives).

**Chokepoint validation bands (`BodyStateController.AddCrater`).** Direction
unit-length is checked as `|‖d‖² − 1| ≤ 1e-12` — the same spirit as the
Phase 12 species-sum band (§42) — computed on `BodyFixedDirection.
LengthSquared` rather than `Length` to avoid a needless `Sqrt`. The check
must lead with `!IsFinite`: `Math.Abs(NaN − 1.0)` is `NaN`, and `NaN >
1e-12` is `false` (every NaN comparison is `false`), so a bare
`Math.Abs(lenSq - 1.0) > 1e-12` band check fails OPEN on a NaN component —
a defect an adversarial review caught (task review finding 1) before it
shipped, closed by making the guard `!double.IsFinite(lenSq) ||
Math.Abs(lenSq - 1.0) > 1e-12`, mirroring the shape the sibling radius/
depth/rim checks already used. `AddCrater_Validates_Refuses_Atomically`
pins both non-finite shapes (`NaN` and `+Infinity`) alongside the ordinary
out-of-band case; `AddCrater_UnitDirectionBand_AcceptsWithinBandRefusesOutside`
pins the numeric edge (exactly unit length accepted; `|‖d‖²−1| = 1e-6`,
six orders outside the band, refused). Radius must additionally stay
strictly below `π·body.Radius` — the hemisphere arc — because a crater
whose arc-radius reaches or exceeds that distance would place every
direction on the body inside it: there is no "outside the crater" left for
the antipode to be, and the profile's own `x ≥ 1 ⟹ 0` branch would never
fire for any input.

**`CraterScaling.FromImpact`: gravity-regime physics, and the K correction
(decision A11).** `R = K·(E/g)^(1/4)` with `E = ½mv²`; `DepthMeters = R ×
DepthToRadiusRatio` (0.2, i.e. `R/5`); `RimHeightMeters = Depth ×
RimToDepthRatio` (0.25, i.e. `depth/4`). Order-of-magnitude legibility
physics, not a research code — the exponent and the depth/rim ratios are
the spec's own shape (§14); the coefficient `K` is the one free constant,
and it was gotten wrong once and corrected in-repo, worth recording exactly
because a stale value (`1.0e-2`) still appears verbatim in `task-4-brief.md`
(historical; not amended) and would mislead a reader who greps the plan
instead of the ratified addendum:

- **`K = 1.0e-2`** (the task-4 plan's literal, now superseded): for the
  spec §14 reference impactor (`m = 2.5e15 kg`, `v = 18 000 m/s`,
  `g = 9.81 m/s²`), `E = 4.05e23 J` and `R = 4507.6 m` — call it 4.5 km.
  Ratified addendum A11 requires this exact reference impactor to land in
  the **"tens-of-km class"**; 4.5 km is a full order of magnitude short.
  This was an authoring error in the plan against the ratified addendum
  text, not a correct-but-surprising physical result — flagged by the
  implementer rather than silently "fixed" into either direction.
- **`K = 1.0e-1`** (ratified, shipped): same reference impactor,
  `R = 45 076.1 m` ≈ 45 km — satisfies A11's "tens-of-km class" with
  margin. Controller adjudication 2026-08-03: the ratified addendum
  outranks a contractor plan artifact, so `K = 1.0e-1` ships as
  `CraterScaling.RadiusCoefficient`, and the plan's `1.0e-2` line is left
  as-is (historical record of the error, not silently corrected after the
  fact).

`tools/gen_crater_reference.py`'s scaling section derives all three shipped
test rows (the reference impactor plus two more regimes, one for a smaller/
faster impactor and one at Mars-like surface gravity) from `K = 1.0e-1` in
exact stdlib arithmetic; `CraterScalingTests.FromImpact_MatchesReference`
pins `RadiusMeters`/`DepthMeters`/`RimHeightMeters` bit-exact against the
generator's captured output, and `Direction_IsPassedThrough` confirms the
direction argument is opaque to the scaling arithmetic. CPython's `**` and
.NET's `Math.Pow` were verified to resolve to the same libm `pow` on this
machine, the same empirical basis §43's profile section already relies on,
so the rows reproduce bit-for-bit rather than merely "close."

**Acceptance (b) is now automated ACROSS the boundary, not asserted
against itself (adversarial find `wf_0b509b36-4f3`).** The claim "the
drawn ground IS the physics ground" spans `Engine.Sim` and
`Engine.Rendering`, and until this fix no test project could see both
sides of it. The only automated pin,
`LodCraterInvalidationTests.PatchWithCraterHeightFunctionVerticesSitOnThe
ComposedSurface`, fed a TEST-LOCAL crater delegate into
`LodSphereGeometry` and then compared the resulting vertices against that
same delegate — an identity by construction, with nothing from
`Engine.Sim` on either side. It was demonstrated unable to fail: with
`CraterProfile.Evaluate` mutated to `return 0.0`, it still passed.

Fixed by adding a **TEST-ONLY** `ProjectReference` from
`Engine.Sim.Tests` to `Engine.Rendering` and writing
`CraterRenderPhysicsAgreementTests` there.

**Controller ruling: this does not weaken the headless invariant.** The
invariant constrains `src/Engine.Sim`, which still references only
`Engine.Core` — the production assembly is unchanged and cannot be
changed by a line in a test project's `.csproj`. A test assembly
referencing both halves is the only way to test a boundary AT the
boundary. (Recorded as a queue-entry decision.)

The new tests drive the real `LodSphereGeometry.BuildPatch` from a
`heightFunction` closing over the real `CelestialBody.SurfaceRadiusAt` of
a body whose crater arrived through the real
`BodyStateController.AddCrater`:

- `PatchVertices_MatchSurfaceRadiusAt_AcrossDepths` at depths 4, 8, 12 and
  20 (patches ≈170 km, ≈10.7 km, ≈666 m and ≈2.6 m across, all containing
  the crater center): every grid vertex's reconstructed radius equals
  `SurfaceRadiusAt(vertexDirection)` within the float-offset quantization
  bound — the same double-stage reconstruction and the same
  `maxOffset·2⁻²³·4 + 1e-9·R` constant as
  `LodSphereTests.HeightFunction_DisplacesVertices_ToTheSurfaceExactly`
  (§31). Plus a NON-TRIVIALITY assertion — the drawn floor reaches at
  least 90% of the crater depth (50% at depth 4, whose 10.7 km cells
  straddle rather than land on the minimum) and, at depth 4, some vertex
  rises above the datum for the rim. Without it the mutant would pass:
  both sides would agree on a perfect sphere.
- `LandedVessel_SitsOnTheDrawnSurface_WithinOneMillimetre`: land through
  the real touchdown path, excavate under the vessel through the real
  chokepoint (which re-seats it, see the entry below), then intersect a
  ray from the body centre along the vessel's own body-fixed direction
  against the REAL triangles of the depth-20 patch, and require agreement
  to the ratified **1 mm**. The tessellation sag at that depth measures
  ≈2.5e-7 m, so the pin measures agreement rather than triangle count.

Mutation evidence: with `CraterProfile.Evaluate` returning `0.0`, all
five new tests fail and the old identity test still passes — which is the
finding, stated as a measurement.

**A note on the ray solve.** Textbook Möller–Trumbore carries the ray
origin (1.7e6 m away) into the barycentric arithmetic and, against
triangle edges of ≈0.21 m, the cancellation destroys the answer — the
first version reported "no triangle along that direction" for a direction
that provably passes through one. The shipped helper solves for a
DISPLACEMENT from the near vertex instead (`w = ‖a‖·direction − a`, two
large nearly-parallel terms cancelling to ≈0.02 m), so every quantity in
the solve is patch-scale. Same reason Invariant 2 subtracts the camera
position before anything reaches float, one scale down.

**`AddCrater` re-seats LANDED vessels (adversarial find
`wf_0b509b36-4f3`).** `SurfaceRadiusAt` is THE surface — the renderer's
`heightFunction` and the touchdown snap both read it — so appending a
crater moves the ground out from under anything already standing on that
body. The demo made the omission visible: its Bolide lands, its own impact
excavates a ≈6 km-deep crater, and the vessel is left hovering ≈6 km above
its own crater floor, which is a straight violation of ratified acceptance
(b) ("landed vessel on the drawn surface within 1 mm"). Fixed with a new
`SimulationModeController.ReseatLandedVessels(CelestialBody)` —
**Invariant 9 additive**, the second such addition on that class after
`RepredictForBodyChange`, and recorded as a queue-entry decision.
`BodyStateController.AddCrater` calls it after the crater mutation and
BEFORE `Generation++`, so anything keyed on the generation counter (LOD
caches, demo display state) reads a body and its landed vessels that
already agree. Direction is BSC → SMC, the one permitted direction.

The re-seat preserves the body-fixed DIRECTION fed into it, plus
`TouchdownSpeed` and `LandedBodyFixedOrientation` (touchdown history is not
re-litigated by a later terrain edit), and rewrites only the radius, via
the EXISTING `Vessel.EnterLanded` writer — no new `Vessel` mutator, and no
partial write.

**Ruling: unconditional, not "only where the surface moved".** A skip
predicate ("leave a vessel alone if it is already seated") was implemented
first and rejected on measurement: a seat stored as `direction × radius`
does not renormalize back to the same `direction` bit-for-bit — measured
1-ulp drift on the small components — so `ReseatLandedVessels` called twice
over an unchanged surface would return 1 rather than 0, and "skip if
already seated" would fire or not fire on last-ulp luck. Doing the same
deterministic thing on every call is the better property. The cost is that
a vessel far from a new crater is re-seated onto the unchanged surface
under it: measured **2.3e-10 m** of movement, against the ≈6 km the vessel
at the impact point drops, and its direction rotates by <1e-15 rad. Pinned
by `AddCrater_ReseatsTheLandedVesselOntoTheNewSurface` (exact-seat
construction, `TouchdownSpeed`/orientation preserved),
`AddCrater_DoesNotDisturbLandedVesselsOutsideTheCrater` (a second lander
90° away, with the surface radius under it asserted bit-unchanged),
`ReseatLandedVessels_IgnoresOtherBodiesAndNonLandedVessels` (parent
filtering, rails vessels skipped, null guard), and an extension to
`Touchdown_HandlerMayAddCraterInline_WithoutThrowing_GenerationBumps` —
the re-seat works from INSIDE a touchdown handler, on the very vessel whose
landing triggered the crater.

**Why the seat is pinned as a construction, not as a length.** The exact
pin is `LandedBodyFixedPosition == direction × SurfaceRadiusAt(direction)`,
bit-for-bit. It is deliberately NOT `LandedBodyFixedPosition.Length ==
SurfaceRadiusAt(direction)`: `‖Normalized()‖` is `1 − 1ulp` for almost
every direction, so the product's length is one ulp under the radius by
construction and a length-equality pin would be asserting a property FP64
cannot deliver. The physical pin (`Length` equals the surface radius to
1e-6 m) sits alongside it.

**`SetAtmosphere` re-predicts, exactly like `SetMass` (adversarial find
`wf_0b509b36-4f3`).** A rails vessel's armed forced-entry tick is a pure
function of its parent's `AtmosphereTopRadius` (`ForcedEntryRadius` →
`TrajectoryPredictor.NextRadiusCrossing`), so replacing a body's
atmosphere invalidates every registered vessel's prediction just as surely
as a μ change does. `BodyStateController.SetAtmosphere` originally omitted
the `SimulationModeController.RepredictForBodyChange(body)` call `SetMass`
makes, with three consequences: adding air to an airless body left already
registered vessels with NO armed entry (with `AutoModeSwitching` off,
nothing else can arm one — they fly through the new atmosphere on rails
indefinitely); removing air left a STALE event armed at a radius that no
longer means anything; and `SaveGame.Load`, which re-predicts on
registration, repaired both silently — so the same save file flew one way
live and another way reloaded, which is an **Invariant 6 break**, not a
cosmetic gap. Fixed by making the call in `SetMass`'s exact position
(after the mutation, after `Generation++`, direction BSC → SMC). Pinned by
`SetAtmosphere_AddingAir_ArmsForcedEntry_AndTheVesselEnters`,
`SetAtmosphere_RemovingAir_CancelsTheStaleForcedEntry`, and
`SetAtmosphere_LiveAndReloaded_AgreeOnPendingEventsAndMode` — the third
comparing pending-event count AND post-`Advance` mode across the live and
reloaded worlds, which is the divergence stated as an assertion.

---

## §44 — The μ cascade: `BodyStateController.SetMass` (Phase 13a)

Design record: spec §5.2/§8.2, pinned by addendum §3.6 (decision A10).
`SetMass` is the one path that changes a body's `GravitationalParameter`
after construction, and mass is never a local edit: `OrbitalElements`
carries the PARENT's μ, so a body's own mass change invalidates every
direct child's elements by construction, and every registered vessel
orbiting the body or a moved sphere by consequence.

**State vectors are the invariant; elements are derived.** The whole
recipe reads one clock tick ONCE (`_clock.CurrentSeconds`, captured before
anything is inspected), then in order: (1) capture the parent-relative
state vector of every direct child and every registered vessel whose SOI
parent is the body being changed, all at that one instant — nothing
mutates yet; (2) evaluate the full refusal predicate (below) against those
captured states and the recomputed spheres — still nothing mutates; (3)
apply μ′, then re-derive each child's elements from ITS OWN captured state
vector under the new μ (`OrbitalMechanics.FromStateVectors`), then every
affected `SoiRadius` through `CelestialBody.LaplaceSoiRadius` — the single
implementation the constructor and `StarSystemValidator` already shared
(§41), now called from a third site so acceptance (d) is bit-exact by
construction rather than by convention; (4) hand rails vessels' re-derived
elements to `SimulationModeController.SetRailsOrbit` — the vessel
chokepoint, never touched directly (Invariant 7 extended, no cycles
between the two chokepoints) — while PHYSICS vessels are left alone (their
state vectors already ARE the authoritative state) and LANDED vessels are
body-fixed and μ-blind by construction; (5) bump `Generation` and call
`SimulationModeController.RepredictForBodyChange` (direction BSC → SMC, the
one permitted call direction). Because every re-derivation reads from a
state vector captured in step 1, not from the OLD elements, the recipe
never composes rounding error through an intermediate elements
representation — it goes state → new elements once, not state → old
elements → new elements.

**The refusal predicate: EIGHT checks, all evaluated before the first
mutator call.** `SetMass` throws `InvalidOperationException` (never
`ArgumentException` — the μ value itself was already valid; what is
refused is its CONSEQUENCE). Checks 1–7 refuse anything that would change
an SOI MEMBERSHIP — 13a re-derives orbits, it does not restructure the
hierarchy, and body reparenting is spec §8.3 / Phase 13b. Check 8 is not a
membership change at all; it refuses the OTHER way the cascade can inflict
permanent damage, and is documented under its own heading below:

1. **Child stranding.** Each direct child's re-derived apoapsis must stay
   strictly inside the body's recomputed sphere (`apoapsis < newSoiRadius`).
   A hyperbolic child's apoapsis is `+∞` by definition, so this refuses
   unconditionally — correct, since bodies are permanent hierarchy members
   and an unbounded child orbit can never be "inside" anything.
2. **Grandchild stranding.** Each grandchild's (untouched) apoapsis must
   stay strictly inside its own parent's RECOMPUTED sphere — the child's
   mu did not change, only the sphere it sits in, and a grandchild left
   outside it is stranded permanently (nothing ever reparents a body).
3. **Vessel-around-body stranding.** Every rails/physics vessel whose SOI
   parent is the body must have its bound (re-derived apoapsis for rails,
   current radius for physics/hyperbolic) stay strictly inside the body's
   recomputed sphere.
4. **Vessel-around-body captured by a child's grown sphere.** Lowering μ
   raises the `μ_child / μ_body` ratio, which GROWS the child's Laplace
   sphere; a vessel that safely orbited the body outside a child's OLD
   sphere can end up inside its NEW one. Checked as `‖vesselPos −
   childPos‖ ≥ childSoi` for every (vessel, child) pair, both positions
   captured at the same tick in the same body-relative frame — the exact
   snapshot `SimulationModeController.UpdateSoiParent` would test at the
   very next `Advance` before silently reparenting the vessel.
5. **Vessel-around-a-child stranding.** A vessel orbiting a direct child
   must stay strictly inside THAT child's recomputed sphere (the child's
   sphere can shrink even though its own μ didn't change, because the
   ratio it is computed from did).
6. **Vessel-around-parent captured by the body's grown sphere.** The
   mirror of (4) in the other direction: a vessel orbiting the body's
   PARENT must stay at or beyond the body's own recomputed sphere.
7. **Constructor semantics, re-run.** `RequireConstructorSemantics` re-runs,
   against the recomputed sphere, the SAME checks the constructor would
   have applied had the body been built this way from the start: the THREE
   atmosphere-shape checks bundled behind `ValidateAtmosphereCandidateInternal`
   — terrain amplitude vs. atmosphere top, sea level vs. atmosphere top
   (both in `ValidateAtmosphereSurfaceAgainst`), and `PhysicsAltitude` vs.
   atmosphere top (`ValidateAtmospherePhysicsAltitudeAgainst`) — provably
   μ-invariant, since none of terrain amplitude, sea level, `PhysicsAltitude`,
   or atmosphere top reads μ/elements/SoiRadius, but re-run anyway so "the
   constructor's verdict still holds" is a checked fact, not an argument —
   and `PhysicsExitRadius < soiRadius` — which IS μ-sensitive, since a
   shrinking sphere can swallow the physics-exit radius and strand a
   vessel in PHYSICS at the warp cap forever with no way back to rails.

   **Ruling: check 7's SOI clause is applied UNCONDITIONALLY, stricter than
   the constructor's own explicit-`physicsAltitude`-only gate.** The
   constructor only raises this error when `physicsAltitude` was
   EXPLICITLY authored (a derived default is assumed never large enough
   to trigger it). `SetMass` cannot make that distinction: by the time a
   body exists, it no longer remembers whether its `PhysicsAltitude` came
   from JSON or from `DefaultPhysicsAltitudeFraction × radius`, and a
   derived value is exactly as unreachable behind a collapsed sphere as an
   authored one. Controller ruling: apply the check unconditionally. Loud,
   deterministic over-refusal (a body-mutation that theoretically could
   not strand anyone gets refused anyway, in the vanishingly rare case a
   derived default sits close enough to a shrunk sphere) beats a silent,
   permanent stranding the constructor would have caught if only the body
   had been born this way.

8. **Child periapsis at or below the parent's surface.** Each direct
   child's re-derived PERIAPSIS must stay strictly ABOVE the mutated body's
   own `Radius` (`periapsis > body.Radius`, written `!(periapsis >
   body.Radius)` so a NaN refuses). Checks 1–7 all watch the OUTER end of
   the re-derived conic; this one watches the inner end, and it exists
   because raising μ tightens every direct child's orbit at the same time
   as it grows the sphere they live in — so a μ that comfortably passes
   check 1 can still bury a moon's periapsis inside its primary.

   **Why it is an ERROR and not a warning:** the resulting state is
   precisely `StarSystemValidator`'s `periapsis-below-surface` ERROR
   (§41), inclusive at equality (`periapsis <= parentRadius`) — and this
   check mirrors that inclusivity exactly, refusing at `periapsis ==
   body.Radius` rather than only below it. Because `SaveGame.Load` runs
   the validator and throws on any ERROR, accepting such a μ produces a
   save file that WRITES happily and can never be read back: the mission
   is destroyed at the next load, with nothing in the live session to
   warn anyone. That is worse than the membership changes above (which
   at least stay loadable), which is why the refusal is unconditional.

   **CHILDREN ONLY — vessels are deliberately excluded.** A vessel's
   periapsis dipping under the surface is normal and supported: it is
   what automatic mode switching (§38) and Phase 7 touchdown exist to
   handle, and no validator rule forbids it. Only BODIES are permanent,
   never-reparented hierarchy members whose sub-surface periapsis the
   validator calls an error.

   **Adversarial find `wf_0b509b36-4f3`.** The original seven checks
   shipped without it; the reviewer's repro was Root(μ 1e20, R 5e8) ←
   P(μ 1e16, R 1e6, a 1e10, e 0) ← Moon(μ 1e12, R 1e4, a 2e6, e 0), where
   `SetMass(P, 1.6e16)` was ACCEPTED and re-derived the moon onto
   a′ = 1.454545…e6 m, e′ = 0.375 — periapsis 909090.909… m, 91 km inside
   P's 1000 km surface. Save succeeded; load threw. Pinned red-first by
   `SetMass_RefusesChildPeriapsisBelowParentSurface_Atomically` (that exact
   repro, plus full Snapshot/AssertUnchanged atomicity) and
   `SetMass_AllowsChildPeriapsisAboveParentSurface` (the same fixture at
   1.05·μ, periapsis 1.818181…e6 m — accepted, so the check refuses a
   hazard rather than every μ that reshapes a child's orbit).

Evidence: `SetMass_RefusesMembershipChange_Atomically` (check 1),
`SetMass_RefusesStrandingGrandchildBody` (check 2),
`SetMass_RefusesVesselMembershipChange` and
`SetMass_RefusesPhysicsVesselMembershipChange` (check 3's rails- and
physics-mode variants — two tests, because a PHYSICS vessel's state
vectors are the invariant and never re-derived, so it needs its own
fixture to prove the membership bound is still enforced on that path),
`SetMass_RefusesCaptureByAChildsGrownSphere` (check 4),
`SetMass_RefusesStrandingVesselAroundAChild` (check 5),
`SetMass_RefusesSilentCapture_OfVesselAroundParent` (check 6), and
`SetMass_RefusesPhysicsAltitudeBeyondSoi_LikeTheConstructor` (check 7), and
`SetMass_RefusesChildPeriapsisBelowParentSurface_Atomically` (check 8) —
**nine refusal tests over the eight checks**, each asserting the system is
left bit-identical (μ, every child's elements and SOI, every vessel's orbit,
`Generation`) on refusal, which is the 13b transaction pin (g) applied
early to the one 13a mutator that can refuse. A tenth,
`SetMass_AllowsChildPeriapsisAboveParentSurface`, pins the other side of
check 8: a legal μ on the same fixture is still accepted.

**Continuity: 1e-12 relative, at the mutation tick — for re-derived
e ≲ 0.9. NOT unconditional (adversarial find `wf_0b509b36-4f3`).** The
paragraph below and the two after it were written as an unqualified claim.
Measurement says otherwise, and the honest scoping is stated here first so
nothing downstream reads the unqualified version.

Fixture: `Root(μ 1e20) ← P(μ 1e16, R 1e4, a 2e10) ← Moon(μ 1e12, R 1e3,
a 2e8, e 0.3)`, sampled at a deliberately NON-apsidal tick, with μ′ solved
in closed form to land the re-derived eccentricity on an exact target
(`MuForRederivedEccentricity`, from the vis-viva/angular-momentum pair).
Relative errors, **parent-relative frame** (see the framing note below):

| re-derived e | position    | velocity    |
|--------------|-------------|-------------|
| 0.5          | 4.40e-16    | 7.29e-16    |
| 0.9          | 5.08e-16    | 2.86e-15    |
| 0.99         | 9.33e-14    | 8.71e-12    |
| 0.999        | 1.33e-13    | 1.24e-10    |
| 0.9999       | refused by check 8 (periapsis 8560.7 m < P's 1e4 m surface) |

**The law, as measured.** Up to e ≈ 0.9 both legs sit at the machine floor
(a few ulp) and the 1e-12 bound has ~350× margin on velocity even in this
strict frame. Past that the VELOCITY leg climbs steeply — the
state → elements → state round trip recovers the anomaly through a division
that goes singular as e → 1 — while the POSITION leg plateaus near 1e-13
and never approaches the bound. The growth is not a clean `1/(1−e)`: from
e = 0.9 to 0.99 velocity moves ×3000, from 0.99 to 0.999 only ×14, i.e. a
floor-dominated regime handing over to a singular one rather than one power
law throughout. Stating it as a single exponent would be a tidier claim
than the numbers support.

**Framing note: parent-relative is the honest frame.** The table is
parent-relative because that is where the re-derivation happens. Quoting
the same error against the ABSOLUTE state — which is how acceptance (c) is
worded — divides it by the parent's own orbital radius, so on THIS fixture
(parent at 2e10 m, child at 2e8 m) the absolute figures are 100× smaller:
2.87e-16 at e = 0.9, 9.17e-13 at e = 0.99, 1.30e-11 at e = 0.999. The
absolute reading therefore appears to hold at e = 0.99 and fail at
e = 0.999 — but only because of where this fixture's parent happens to
orbit. **A bound whose crossing point moves with the parent's semi-major
axis is not a bound.** The parent-relative statement is fixture-independent
and strictly stronger, so it is the one documented.

**Why this is a documentation defect and not a correctness one.** Reaching
e ≳ 0.9999 on a real child body requires collapsing its periapsis into its
primary, which check 8 above now refuses outright — the last table row is
that refusal, not a measurement. The reachable envelope on any body with a
real surface is therefore well inside the regime where the claim holds.

**A SECOND, unrelated regime: the circular child.** An exactly circular
child (e = 0) re-derives onto an APSIS by construction — raising μ makes
its current point the apoapsis, lowering μ the periapsis — and recovering
the mean anomaly there goes through `arccos(±1)`, which loses half the
mantissa (δ(cos E) = ε ⇒ δE = √(2ε)). Measured on a circular fixture:
1.6e-8 rad of anomaly error, i.e. ≈3 cm of along-track offset on a 2e6 m
orbit — 1.5e-8 relative, eight orders outside the bound, at an eccentricity
where the table above reads 1e-16. This has nothing to do with the
eccentricity law; it is the apsidal degeneracy of the elements
representation itself, and it is why
`SetMass_AllowsChildPeriapsisAboveParentSurface` (check 8's legal-case
companion, whose fixture is circular) deliberately does not assert
continuity.

Evidence: `SetMass_ContinuityEnvelope_HoldsWithMargin_UpToModerate
Eccentricity` (e = 0.9, pinned an order above the measurements so it fails
on regressions rather than ulp wobble),
`SetMass_ContinuityEnvelope_DegradesAtNearParabolicRederivation` (e = 0.99
and 0.999, bracketed on BOTH sides — the lower bounds are what make it a
pin rather than a tautology, failing if the round trip is improved without
this section being updated), and
`SetMass_CheckEightCapsHowFarTheEnvelopeCanBePushed` (the refusal at
e = 0.9999).

**Pending: the architect's ruling on acceptance (c)'s own wording.**
Acceptance (c) says "1e-12 relative" with no eccentricity qualifier. The
contractor has scoped the ENGINE's documented contract to match
measurement; whether the ACCEPTANCE TEXT should be reworded, tightened to
an explicit e-range, or left as-is with this section as its gloss is an
architect decision. Queued, not assumed.

**Continuity: 1e-12 relative, at the mutation tick.** Because every
re-derivation starts from a captured state vector rather than from the OLD
elements evaluated at a new μ, the ABSOLUTE position and velocity of every
affected child and vessel is unchanged to `1e-12 × ‖before‖` — the orbit's
analytic description moves, the physical trajectory at that instant does
not. `SetMass_RederivesChildElements_AbsoluteStateContinuous` pins this
across two moons and a rails vessel simultaneously (and confirms a body's
OWN absolute state — governed by its PARENT's unchanged μ — is bit-identical,
not merely continuous, since nothing about its own orbit was touched);
`SetMass_CapturesEveryStateAtOneTick` confirms every re-derived element
set shares the identical epoch — one clock read for the whole cascade, not
one per subject, which is what makes the continuity pin meaningful (a
per-subject clock read would let the cascade drift across however many
ticks the loop took to run).

**Measured margin: the 1e-12 pin has three-to-four orders of headroom, not
a knife edge — ON THE MODERATE-ECCENTRICITY FIXTURES BELOW.** (Read the
envelope section above first: this measurement was taken on fixtures whose
re-derived eccentricities are all well under 0.9, so it characterises the
regime where the bound holds, not the whole domain.) `1e-12` is a
documented BOUND, not the value the recipe
actually produces — the state-vector-invariant construction (above) means
the only error source is `FromStateVectors`/`OrbitalMechanics` round-trip
arithmetic on an already-continuous state, which is inherently close to
machine epsilon, not close to the pin. Instrumented run at commit
`1e9ea71` (`AssertContinuous` temporarily modified to log every relative
error instead of only bounding it, then reverted — no diagnostic code
shipped): across all four `AssertContinuous` call sites in
`SetMass_RederivesChildElements_AbsoluteStateContinuous` (MoonA, MoonB,
Orbiter) and `SetMass_RootBody_KeepsInfiniteSoi_AndCascadesOneLevel` (P),
measured relative errors were `0.0` (position, three of four subjects —
`FromStateVectors` round-trips their captured position bit-exactly),
`5.212e-17` (P's position, the one non-zero case), and velocity relative
errors ranging `1.571e-17` to `4.485e-16` — worst observed value
**4.485e-16** (P's velocity, root-μ cascade), which is `1e-12 / 4.485e-16
≈ 2230×`, roughly **3.3 orders of magnitude inside the pin**. This
reconciles with Task 6's report, which independently estimated "~1e-15":
same order of magnitude as this run's worst case (4.5e-16 rounds to the
same neighborhood as 1e-15 within a factor of ~2), the difference being
which specific fixture/subject each measurement happened to catch as
worst-case rather than a real discrepancy in the underlying arithmetic.
Either number supports the same conclusion: the pin is a documented safety
margin, not a tight bound the recipe is fighting to stay under.

**SoiRadius recomputation is bit-exact by construction, not by convention
(acceptance d).** Every recomputed sphere — the body's own and each direct
child's — is produced by the SAME `CelestialBody.LaplaceSoiRadius` the
constructor and the Phase 11 validator already call (§41); `SetMass` is a
third call site, not a second implementation.
`SetMass_SoiRadius_BitEqualsLaplace` proves it the same way
`Validator_SoiThreshold_IsBitIdenticalToCelestialBody` proved the Phase 11
case: read the actual `CelestialBody.SoiRadius` after `SetMass`, compute
`LaplaceSoiRadius` independently via reflection from the same inputs, and
assert bit equality — a tolerance-based comparison could only show "close
enough," bit equality can only pass if both call sites compute the literal
same double.

**Scope, one level deep — stated so it is auditable (Invariant 10).**
Re-derivation touches exactly two sets of spheres: the mutated body's own,
and its direct children's — because those are the only two whose radius
formula reads the changed μ (`LaplaceSoiRadius(a, μ_this, μ_parent)`: the
body's sphere reads its OWN new μ; each direct child's sphere reads the
body's new μ as `μ_parent`). A grandchild's sphere reads its own μ and its
parent's (the direct child's) μ — neither of which changed — so it is
untouched; only its parent's sphere moving around it puts it at risk of
stranding, which is exactly check 2 above.
`SetMass_RootBody_KeepsInfiniteSoi_AndCascadesOneLevel` pins both halves at
once: the root's own `SoiRadius` stays `+∞` (no Laplace radius exists for a
parentless body) while its child re-derives normally, and the GRANDchild
one level further down is bit-identical — proving the cascade stops at
depth one rather than merely "usually stopping there."

**The one deliberate exclusion: sibling-into-B is overlap, not membership
(carried to 13b §8.3).** A SIBLING body ending up geometrically inside the
mutated body's grown sphere is just as snapshot-decidable as the vessel
capture checks above, but it is not refused, because it is not a
MEMBERSHIP change under the addendum's own definition: bodies are never
reparented by anything in 13a, so a sibling keeps orbiting the same parent
under the same elements regardless of whose sphere geometrically overlaps
whose. What that state actually is, is sphere OVERLAP — the same
warning-class condition Phase 11's validator already reports as
`soi-exceeds-parent` (§41), never an error. It becomes a real decision only
once 13b introduces body reparenting (§8.3), which is where the rule for it
belongs; ruling this a refusal now would invent an enforcement the engine
has no mechanism to act on.

---

## §45 — Save v7: craters, generation, master seed (Phase 13a)

Design record: addendum §3.8 (decision A1). Additions over v6, bodies-only
per spec §18: top-level `Generation` (long) and `MasterSeed` (ulong); a
per-body ordered `Craters[]`. `AtmosphereModel`'s resolved fields and
`CelestialBody.AtmosphereSpecies`'s save behavior are unchanged from Phase
12 (below).

**`MasterSeed` is a bare JSON integer, and that is what makes it round-trip
exactly.** `BodyStateController.MasterSeed` is `ulong` — up to
`18,446,744,073,709,551,615`, more than `long.MaxValue` — and
`System.Text.Json` serializes an unsigned 64-bit integer as a JSON integer
literal, not through a `double` and not in scientific notation, so no value
in its full range loses precision on either side of the round trip (unlike
an author-typed decimal fraction hitting the species-sum band, §42, this is
an exact-integer path with no rounding step to reason about at all).
`SaveV7_RoundTrip_ByteIdentical` and `SaveV7_RestoresCraterOrder_
GenerationAndSeed` both seed the world with `0xDEADBEEFCAFEF00DUL` —
`16,045,690,984,503,111,693`, whose top bit is set, i.e. strictly greater
than `long.MaxValue` — specifically so a regression that routed the value
through a signed type or a floating intermediate would be caught: either
would silently corrupt this exact fixture instead of merely failing to
cover the boundary.

**Craters are saved in order and reapplied through the SAME structural
path that enforces the cap, never through the chokepoint that would
double-count `Generation`.** `BodyDto.Craters` is a `List<CraterDto>?`
(null when a body has none, matching the existing `null`-for-absent
convention every other optional `BodyDto` field already uses) written in
`CelestialBody.Craters`' own order — insertion order, the same order
composition reads (§43) — via the existing `VecDto` for the direction, so
no parallel vector shape was invented. On load, `SaveGame.ApplyCraters`
walks the same DTO tree `StarSystem.LoadFromJson` just built the body
hierarchy from and calls `CelestialBody.AddCraterInternal` directly, in
sequence — NEVER `BodyStateController.AddCrater`, whose `Generation` bump
would double-count against the value `RestoreGenerationInternal` restores
separately from the save's own top-level field. `Generation` is therefore
persisted, not recomputed: it exists precisely so a caller can detect
"did anything change" across a load, and recomputing it from the loaded
crater/atmosphere/mass state would defeat that purpose even where it
happened to agree.

**Craters are still validated on load — the thruster precedent, applied a
second time.** Even though `AddCraterInternal` skips the chokepoint's own
validation (by design, to avoid the `Generation` double-count above),
`SaveGame.ValidateCrater` re-runs the identical five checks
`BodyStateController.AddCrater` would have made — unit-direction band
(`|‖d‖²−1| ≤ 1e-12`), radius finite/positive/below `π·radius`, depth and
rim height finite and non-negative — against every crater BEFORE
`AddCraterInternal` ever sees it. This mirrors the existing thruster
re-validation `Load` already performs (adversarial review finding 6, Phase
10): `Load` is an entry path like any other and must not assume its input
is `Save`'s own well-formed output, because it consumes arbitrary JSON,
including hand-edited saves. Left unchecked here, a zero-direction/
zero-radius crater divides `0/0` in `CraterProfile.Evaluate` and poisons
`SurfaceRadiusAt` with `NaN` for every direction on the body, silently —
found and closed in fix round 1 (finding 2) before it shipped.
`Load_RejectsAnInvalidCrater_LikeAddCraterWould` pins the refusal;
`ValidateCrater`'s five checks currently duplicate `AddCrater`'s verbatim
across the two files, which is a known, deferred duplication risk (worth
extracting to one shared helper before either drifts) rather than a
correctness gap today.

**Version rejection: no migration, ever — the precedent chain now spans
seven versions.** `SaveDto.Version` is a bare literal checked for exact
equality; any other value throws `InvalidDataException` immediately, before
any body or vessel is touched. This is not a new policy for v7 — it is the
same rule, restated at every bump since the format's first revision,
because no shipped saves have ever existed to migrate:

| Version | Introduced | What it added |
|---|---|---|
| v1 | Phase 5 | first save format (bodies, vessels, modes, clock) |
| v2 | Phase 7 | rotation/atmosphere config, LANDED vessels, `DragArea` |
| v3 | Phase 8 | peak dynamic pressure / heat-flux readouts |
| v4 | Phase 9b | analytic terrain, sea level |
| v5 | round 7 | mode authority (`ModeIsEngineManaged`) |
| v6 | Phase 10 | attitude state, rigid properties, thrusters |
| v7 | Phase 13a | craters, `Generation`, `MasterSeed` |

Every row rejects the one immediately before it with no migration path —
`SaveV6_Rejected` pins v7's instance of the rule directly (a v7 save with
its `"Version": 7` literal text-replaced to `6` throws
`"Unsupported save version 6."`), the same shape `Phase5Tests` already
pinned for v2 and v3's own predecessors. The addendum's staleness
correction (A1) is worth restating here because it is easy to get wrong
from stale docs alone: the original spec was written against v4-as-current
and proposed v5 for this phase's additions, but the repo had already
reached v6 (Phase 10's attitude package) by the time 13a started, so this
phase's bump is v6 → v7, not v4 → v5 — the same SUBSTANCE the spec asked
for (reject the prior version, no migration), landing on the correct
CURRENT number instead of the stale one.

**`AtmosphereSpecies` stays null after load — unchanged from Phase 12,
restated because craters make the "system-definition data vs. sim state"
line load-bearing again.** Craters and runtime-mutated μ/atmosphere are
SIM state — they round-trip because something happened to them at
runtime — while `AtmosphereSpecies` remains system-DEFINITION data
describing how a body was AUTHORED (Phase 12 decision 11, §42): the save
format was never extended to carry species triples, and a reload
reconstructs a `StarSystem` from the save's resolved fields alone, with no
`system.json` in hand to re-derive species from. Phase 13a does not revisit
this: `SetAtmosphereInternal` already nulls `AtmosphereSpecies` the moment
an atmosphere is runtime-replaced (addendum A8), so by the time a save
happens the field is either already null (runtime-changed atmosphere) or
about to become null on the next load regardless (author-derived
atmosphere, same as every Phase 12 save).

**Byte-identical round trip extends to craters and a bumped generation.**
`SaveV7_RoundTrip_ByteIdentical` performs three crater adds, one atmosphere
replacement, and one mass change (`Generation` reaches 5), then asserts
`Save → Load → Save` produces byte-identical UTF-8 output — the same
acceptance bar Phase 5 set (§19) and every subsequent schema bump has
preserved, now proven against a save exercising every Phase 13a addition
at once rather than a craters-only or generation-only fixture.

---

## §46 — Debris: SplitMix64, seeded spawn, broadphase, swept collision, ablation, conservation (Phase 13b)

Design record: spec §9, addendum §5.2/§5.5/§5.6, decisions B11/B12/B17/B18/B19.
`Engine.Core.SplitMix64` (Task 1) is the engine's ONLY source of randomness
(Invariant 6, spec §0.4): no `System.Random`, no `Guid`, no wall clock
anywhere in `Engine.Sim`.

**SplitMix64: canonical constants, bit-pinned.** `src/Engine.Core/SplitMix64.cs:72-76`
runs Steele/Lea/Flood's public splitmix64 constants verbatim —
`state += 0x9E3779B97F4A7C15`; `z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9`;
`z = (z ^ (z >> 27)) * 0x94D049BB133111EB`; `return z ^ (z >> 31)` — with
all-`unchecked` wraparound arithmetic (required, not incidentally
tolerated). Seed 0 is not degenerate: the first addition moves state off
zero before any mixing runs (`SplitMix64Tests.Seed0_ProducesNonDegenerateStream`);
the seed-0 stream's first draw, `16294208416658607535`, matches the public
splitmix64 reference vector (Vigna's `splitmix64.c`), corroborating the
transcription independently of this repo. `NextUnitDouble` =
`(NextUInt64() >> 11) · 2⁻⁵³` is EXACT floating-point arithmetic — an
exact 53-bit integer times an exact power of two, not an approximation —
bit-identical across CPython and .NET (`tools/gen_splitmix64_reference.py`,
a stdlib masked-arithmetic transcription; `SplitMix64Tests` pins 8 raw
draws for 4 seeds including `0xDEADBEEFCAFEF00D`, 8 `NextUnitDouble` draws,
and 4 `NextInRange` draws, all bit-exact). `NextInRange` is ordinary
rounded arithmetic on top of the exact unit draw — not itself claimed
exact at arbitrary bounds.

**Seeded spawn streams: six draws per particle, one fixed order.**
`BodyStateController.SpawnFieldInternal` (Task 4) and
`DisruptionPlanner.PlanRing` (Task 5) both draw, per particle, from ONE
`SplitMix64(spec.Seed)` stream, in this exact order: periapsis, apoapsis
(swapped if drawn out of order), inclination, Ω, ω, M₀. Reference
generators `tools/gen_debris_spawn_reference.py` and
`tools/gen_disruption_reference.py` transcribe the identical draw order
and are pinned bit-exact (`DebrisSpawnTests`' seed=42/N=8 reference row;
`DisruptionPlannerTests.PlanRing_HappyPathReference_MassesMatchGeneratorBitExact`).
The one deviation for `PlanRing`: inclination and Ω are banded around the
disrupted body's OWN values rather than drawn from `[0, MaxInclination]`/
`[0, 2π)` — see the conservation-solve entry below.

**Broadphase: two nested filters, both widen-only (design record §9.4).**
Filter 1 (field-level): a vessel's orbital radial interval overlaps the
field's `[MinRadius, MaxRadius]` band. Filter 2 (particle-level): a
per-particle cached `[CachedPeriapsisRadius, CachedApoapsisRadius]`
interval (open apoapsis = `+∞` for hyperbolic particles — the correct
over-approximation), refreshed only by the two writers of a particle's
`Orbit` (the constructor and `DemoteToRailsInternal`, reachable only
through `DebrisField.RewriteRailsOrbitInternal`/`PromoteParticleInternal`,
so staleness is prevented by construction rather than by caller
discipline). Both bands WIDEN, never narrow: `DebrisField.MinRadius`/
`MaxRadius`/`MaxInclination` (private setter since Task 9, `Debris.cs:453-673`)
and `MaxParticleRadiusInternal` (Task 9 fix round 1 — a monotone hull over
every live particle's `RadiusMeters`, `Debris.cs:642-673`). The hull
closes a real gap: `HugeParticleOutsideTheTravelSlack_IsStillPromoted`
(Task 9 fix round 1) pins a 3.9e5 m particle whose SURFACE reaches a
vessel while its CENTRE sits outside both the travel-slack window and the
unwidened band — reachable through the shipped planner, since
`MeanParticleRadius` is authored and unbounded (a lunar-mass N=8 ring
plans ~900 km particles, per Task 5's own heads-up). The superset proof:
if the bubble test (`centre distance < BubbleRadius + R_p`) would promote,
then `||x_v|−|x_p|| ≤ |x_v−x_p| < BubbleRadius + R_p ≤` the widened
window's half-width, so the particle's cached interval lies inside the
window and the field's band lies inside its own outer test.
`BubbleRadius = 5.0e4` m (`SimulationModeController.cs:201`); demotion
hysteresis only fires beyond `2.0 × (BubbleRadius + R_p)` — scaling the
SAME quantity, not `2·BubbleRadius + R`, so demote-radius exceeds
promote-radius for any particle size (mutation-killed both directions,
`DebrisBroadphaseTests`).

Widening is a one-way ratchet with a real, demonstrated gameplay cost,
recorded honestly rather than hidden: a demoted particle's re-derived
orbit can only WIDEN a field's live band, never narrow it back, so a
single meteor shower whose ejecta scatters wide can permanently clamp warp
to `MaxDebrisWarpFactor` for every rails vessel sharing that band —
observed directly in Demo.Phase13b (Task 14: one ejecta field widened to
cover Terra's entire SOI after a shower, clamping warp to 100x for every
Terra-orbiting vessel from then on). This is the correct behavior of a
sound safety filter, not a defect; see the ARCHITECTURE-NOTES Phase 13b
entry.

**Swept segment–segment quadratic (design record §9.5, pin i).**
`SimulationModeController.SweptClosestApproachFraction`
(`SimulationModeController.cs:1719-1727`): with `Δp(t) = Δp₀ + t·Δd` over
one substep, minimizing `|Δp(t)|²` gives the closed form

```
t* = clamp(−Δp₀·Δd / Δd·Δd, 0, 1)
```

`Δd·Δd == 0` is the documented degenerate case — parallel motion, or zero
relative motion — and `t*` returns exactly `0.0` rather than dividing:
every `t` is equally close when the separation is constant, so `0.0` is
the honest answer, and returning it (instead of a `NaN`) keeps the hit
predicate sound — a `NaN` comparison is always `false`, which would
silently read as "no hit," the exact failure mode this test exists to
prevent. The test is `== 0.0`, not a tolerance: any nonzero denominator,
however small, is real relative motion, and the clamp already absorbs the
huge (but finite) `t*` a tiny denominator produces. `TrySweptContact`
compares `|separation(t*)|² < (R_v+R_p)²` — squared on both sides, one
fewer `sqrt` on the reject path, which is every non-hit bubble particle on
every substep.

Reference generator `tools/gen_swept_collision_reference.py` (stdlib
CPython) builds a CONSTRUCTED geometry (`Δp₀ = −0.5·Δd + n`, `n ⊥ Δd`, so
`t* = 0.5` and the miss distance is exactly `|n|` by construction — a sign
or transposition error cannot land on the same numbers by luck). Measured
headline case (pin i): relative velocity `(−12000, −1200, 600)` m/s
(closing speed ≈12074.8 m/s — the "12 km/s" the acceptance mapping
names), contact radius 2.4544 m, `t* = 0.5`, swept distance 0.894 m ⟹
HIT; the SAME geometry's discrete endpoint-only test reports ≈120.75 m at
both `t=0` and `t=1` — 49.2× the contact radius — ⟹ MISS.
`DebrisCollisionTests.SweptIntercept_IsAHit_WhereTheDiscreteEndpointTestMisses`
and `InterceptUnderAdvance_FiresAtTheInterceptTick_WhereNoTickBoundarySampleCouldSee`
(the end-to-end pin: closest approach constructed to land mid-substep, at
tick 7 exactly, every tick-boundary control-world distance over 40× the
contact radius). Why swept at all: relative speeds here are km/s against
a metres-scale vessel over a 0.02 s substep, so a discrete boundary-sample
test misses almost every real hit — the tunnelling this replaces.

**Linear + angular impulse, substep in-flight mass (design record §9.5
steps 1–2, pin j).** `ImpulseDeltaV(v_rel, m_d, m_v) = v_rel · (m_d/m_v)`
(`SimulationModeController.cs:1763-1765`) and
`ImpulseDeltaOmegaBody(I, r, p) = I⁻¹(r × p)` (`:1772-1774`), applied to
the vessel's IN-FLIGHT substep state, not a chunk-boundary snapshot:
`v_rel` is the particle's velocity minus the vessel's at the substep's
END (the same instant the impulse lands on), `m_v` is the vessel's own
substep-END mass (post mass-flow, not the chunk-start `Vessel.MassKg`),
and `m_d` is the particle's substep-END ABLATED mass
(`debrisPath[start+1].Mass`, not the chunk-start `particle.MassKg` a
stale read would give — a particle half burned away carries half the
momentum). The angular arm is the closest-approach point minus the
vessel's centre of mass (`PhysicsPosition` IS the COM), rotated into the
BODY frame the tensor and `AngularVelocityBody` live in; a vessel with
`Inertia == null` takes the linear term only (Phase 10 decision 8: no
tensor means no attitude at all, so there is no arm to rotate). Reference:
`tools/gen_swept_collision_reference.py`'s `dv`/`domega` rows, matched to
1e-12 relative by `LinearImpulse_MatchesTheReferenceClosedForm`/
`AngularImpulse_MatchesTheReferenceClosedForm`/
`DebrisImpact_AppliesLinearAndAngularImpulseMatchingTheClosedForm` (pin
j). A first draft of the angular pin derived its own expectation from the
event's OWN reported impact point, which made a body-frame rotation bug
SELF-CONSISTENT (sabotage-verified: skipping the rotation into the body
frame still passed 12/12 tests); the test now derives its expectation
independently from the control world's own trajectory, and the identical
sabotage then fails at 0.55 relative error.

**Ablation (design record §9.6, addendum B19).** Constants,
`SimulationModeController.cs:268-297`: `AblationCoefficient = 1.0e-9`,
`MinParticleMassKg = 0.1` (strict `<`; exactly-at survives),
`CraterMassThresholdKg = 1.0e9` (strict `>`; exactly-at leaves no mark).
Per substep, sampled at the boundary (the peak-q cadence):
`dm = AblationCoefficient · (π·R²) · HeatFluxProxy(ρ, v_air) · dt`;
`m′ = max(m − dm, 0)`; `R′ = R · ∛(m′/m)` (constant density). Area is the
particle's geometric cross-section, deliberately NOT `DragArea` — the
same DragArea-independent rule Phase 7 established for forced entry and
peak-q sampling (`Ablation_IsIndependentOfDragArea`). The (mass, radius)
pair commits TOGETHER through `DebrisParticle.AblatedRadius`/
`AblateInternal(mass, radius)` — the reason the decay curve is bit-identical
across chunk lengths (`AblationDecayCurve_IsBitIdentical_AcrossChunkLengths`,
warp 1 vs warp 4 over 2000 substeps): committing mass and re-deriving
radius separately at the next chunk boundary would put a second `cbrt`
wherever `Advance` happened to split, and the curve would depend on warp.

Reference: `tools/gen_ablation_reference.py` (CPython 3.14.4, stdlib,
explicit `naive_sum`, captured 2026-08-04). **Tolerance is 1e-12
relative, not bit-exact, and deliberately so**
(`DebrisAblationTests.cs:16-35`): every pinned number is the end of a
200–2000-substep integration whose every RK4 stage calls `exp`/`sqrt`
plus one `cbrt` per substep, and CPython/the CLR are not contractually
obliged to round those identically — a sub-ULP disagreement compounds
through the recurrence. Task 10's single-substep collision pins are
bit-exact precisely because nothing accumulates there; a decay curve
cannot be. `AblationDecayCurve_MatchesTheOfflineReference_AtTenFixedTicks`
matched the reference to 1e-12 on the FIRST run — evidence the
transcription is faithful, not fitted to pass.

**Conservation solve: 4×4 Cholesky, Jacobi equilibration, the degenerate
pole, minimum norm (design record §9, pin h).**
`DisruptionPlanner.PlanRing` (`DisruptionPlanner.cs`) solves the
minimum-norm mass correction `m = m̄ + Jᵀλ` (`m̄ᵢ = M/N`, `J` the 4×N
matrix of rows `[1…1; ℓx; ℓy; ℓz]`) via the symmetric 4×4 system
`(JJᵀ)λ = b − Jm̄`, closed-form, no pivoting, fixed operation order
(deterministic, Invariant 6). Solved UNEQUILIBRATED, the system's
condition number measured κ ≈ 6.7e26 for a near-equatorial population;
Jacobi equilibration (scale row/column k by `1/√diagₖ` — a congruence
transform, preserves positive-definiteness exactly) brings it to
κ ≈ 5.4e4 — the scale gap between the dominant "N particles"/in-plane
rows and a near-equatorial population's tiny off-axis rows is what let
roundoff in a genuinely tiny (but mathematically positive) pivot
masquerade as solvable for N<4 draws, before `MinimumParticleCount = 4`
was enforced as up-front argument validation
(`DisruptionPlanner.cs:105-118`, `PlanRing_ParticleCountLessThanFour_ThrowsArgumentException`).

Minimum-norm rationale: `m = m̄ + Jᵀλ` is the SMALLEST perturbation, in
the least-squares sense, of the uniform mass assignment that satisfies
the four conservation constraints exactly — the linear system leaves an
(N−4)-dimensional family of solutions free, and there is no principled
reason to prefer any member of it over the Lagrange-multiplier
construction's own minimum-norm point.

The degenerate-pole Ω rule (fix round 2 adjudication, replacing an
earlier "widen the band" workaround): inclination and Ω are banded
ADDITIVELY around the disrupted body's own values (`Δi = f · 0.25` rad,
`ΔΩ = f · π` rad, `f = bandHalfWidthFraction`) rather than
`SpawnFieldInternal`'s generic `[0, MaxInclination]`/`[0, 2π)` draw — a
MULTIPLICATIVE band around an equatorial target's zero inclination never
leaves zero, and free draws fail almost universally for any
small-inclination target (verified: N up to 200, f = 0.01–0.99, hundreds
of seeds, always a negative mass). But banding Ω around a value that is
PHYSICALLY MEANINGLESS at the pole (no ascending node exists for an
equatorial orbit) manufactures an artificial one-sided tilt fan. Fix:
when the inclination band's lower edge touches the pole (`i₀ ≤ Δi`, an
exact double comparison, no epsilon), Ω is drawn over the FULL `[0, 2π)`
instead of the banded range — no solver change, and it restores the
conventional `bandHalfWidthFraction = 0.1` for the spec's own headline
i=0 ring case. Measured: first success from a deterministic seed-0-upward
sweep at seed=35 (40 of the first 500 seeds succeed), relative L residual
5.30e-15 and relative mass residual 3.31e-15 — roughly 1.9×10⁴× margin
inside pin (h)'s 1e-10 bound
(`DisruptionPlannerTests.PlanRing_EquatorialTarget_SucceedsAndConserves_HeadlineRingCase`).

What would invalidate any of this: a change to SplitMix64's constants or
draw order breaks every downstream bit-pin at once, by design — it is the
one seam every deterministic population depends on; a change to the
widen-only band discipline reopens the dropped-collision-candidate hole
Task 9's fix closed; a change to the ablation area rule (π·R² vs
`DragArea`) would need `Ablation_IsIndependentOfDragArea` repinned.

---

## §47 — Transactions: the nine-step commit, staged atomicity, reparenting, orphaning (Phase 13b)

Design record: spec §8, addendum §5.1/§5.3, decisions B8–B10/B13.
`BodyStateController.BeginTransaction()`/`Commit(BodyTransaction)`
(`BodyStateController.cs:1504` onward) is Invariant 7's second chokepoint
extended to structural change: add/remove/reparent/debris-spawn exist
ONLY inside a transaction; single-mutation methods (`SetMass`,
`AddCrater`, `SetAtmosphere`) remain valid for non-structural edits and
are REUSED, not duplicated, inside `Commit` itself.

**The commit recipe: spec §8.2's nine steps, in normative order**
(`Commit`'s own XML doc, `BodyStateController.cs:1506-1509`).
Validate-then-apply, never apply-then-roll-back — every check below runs
against a STAGED description of the result (`StagedHierarchy`) before the
first internal mutator is ever called, which is what makes acceptance (g)
true BY CONSTRUCTION rather than by careful undo code: (1) one clock read
for the whole commit; (2) staged mass changes through `SetMass`'s own
eight-check predicate, captured against the pre-transaction hierarchy;
(3–5) `StagedHierarchy.Build` — removals, additions, spheres recomputed,
elements re-derived, §8.3's SOI-membership reparenting resolved (a cycle
is the spec's `nbody-hierarchy-cycle` refusal); crater/atmosphere/
debris-spec predicates re-run against the staged result; the plan-epoch
equality checked; the whole staged hierarchy serialized and handed to the
Phase 11 validator (any Error refuses; warnings never have); (6) vessel
orphaning DECIDED, not yet applied — a vessel whose parent LEAVES THE
SYSTEM only, since a merely-reparented parent needs nothing (Invariant
3); (7) `Generation` bumped ONCE; (8)
`SimulationModeController.RepredictForBodyChange` runs for every affected
body; (9) events fire — `BodyDestroyed` (pre-transaction pre-order), then
`BodyCreated` (RESULT-tree pre-order, not staging order — two additions
under different parents can differ), then `VesselOrphaned` (vessel
registration order). The apply order inside steps 3–6: mass cascades →
craters (each followed by the same `ReseatLandedVessels` `AddCrater`
performs) → atmospheres → removals (DEEPEST FIRST, via
`CelestialBody.DetachChildInternal` — never `SetParentInternal(null)`,
pin (k), below) → additions → the surviving tree's reparent/element/
sphere writes → debris spawns → vessel orphaning.

Pin (g) — atomicity — is exercised by one test per refusal class in
`BodyTransactionTests.cs`, each asserting the FULL tree (μ, radius, SOI,
elements, parentage, child order, crater count, atmosphere presence,
`DebrisFields`/particle counts, `Generation`) unchanged:
`Commit_ResultFailsThePhase11Validator_RefusesAtomically`,
`Commit_ResultHierarchyContainsACycle_RefusesWithTheRuledErrorId`,
`Commit_PlanEpochDoesNotMatchTheCommitTick_RefusesAtomically`,
`Commit_StagedMassChangeTripsTheEightChecks_RefusesAtomically`,
`Commit_RemoveBodyWhoseChildrenSurvive_RefusesAtomically`,
`Commit_RemovingABodyThatAnExistingDebrisFieldOrbits_RefusesAtomically`,
`Commit_StagedStateShrinksASphereOutFromUnderARailsVessel_RefusesAtomically`,
`Commit_TwoStagedMassChangesEachOverestimateTheResultSphere_RefusesAtomically`,
plus the one-shot/empty/foreign-controller refusals.

**Staging atomicity: TWO membership predicates, layered — a review-caught
unsafe gap, fixed structurally.** The per-capture eight checks (§44)
alone are NOT sufficient, and were unsafe rather than merely
conservative (Task 6 review finding 1): they fire only for a staged MASS
change, so a staged `SetState` that shrinks a sphere trips nothing
(repro: `SetState(luna, vel×0.85)` shrinks Luna's sphere
6.617e7→5.18e7 m past a rails vessel at 5.8e7 m apoapsis, committed
cleanly, pre-fix); and two staged mass changes on a parent/child pair
each capture against the OTHER'S LIVE μ, so both OVERESTIMATE the
resulting sphere (repro: Terra×4/Luna×0.5, true result sphere ≈1.65e7 m,
both eight-check passes computed ≈5.0e7/2.2e7 m and passed, stranding a
vessel at 1.9e7 m). Fixed by `ValidateVesselMembershipAgainstResult`, run
ONCE against the finished RESULT tree (still entirely inside the
validate phase — atomicity unchanged): for every registered vessel, the
post-commit parent's staged `SoiRadius` and the vessel's bound under the
RESULT μ, checked both ways ("leaving" and "capture by a result child"),
LANDED vessels skipped (body-fixed, μ- and sphere-blind), vessels whose
parent is being removed skipped (step 6 orphans them deliberately). The
two layers are kept deliberately distinct — their refusal texts name
different things ("RESULTING hierarchy" vs "recomputed sphere of
influence"), so a test can pin which layer caught it — and
mutation-killed: disabling the new predicate lets both repros commit
cleanly (`Assert.Throws` reports "no exception was thrown").

**Reparenting (§8.3): one pass, against a frozen snapshot, in RESULT
pre-order.** `StagedHierarchy.RecomputeSoiMembership`
(`BodyTransaction.cs:690-786`) composes every staged body's absolute
position/velocity up the staged chain ONCE, then applies the SAME
predicate `SimulationModeController.UpdateSoiParent` applies to vessels —
leave a sphere you are outside of, descend into a sibling sphere you are
inside of, repeat until stable (capped at `MaxSoiHops = 16`) — with a
body's OWN descendants excluded from the descend scan ("your moon
swallowed you" is the cycle §8.3 forbids, not a reparent one). A body
whose own sphere subsequently moves is NOT re-litigated against its
descendants in the same pass (Invariant 10, one pass only); this cannot
silently produce a broken hierarchy, because any descendant left outside
its parent's recomputed sphere is the Phase 11 validator's
`child-outside-soi` ERROR on the result, refusing the whole commit a few
lines later. A genuine cycle in the proposed reparenting is refused
BEFORE anything rewires (`RefuseCycles`, walking each proposal's forward
chain for a return to itself) with the spec's own `nbody-hierarchy-cycle`
id (`Commit_ResultHierarchyContainsACycle_RefusesWithTheRuledErrorId`). A
reparented body's absolute state is unchanged by construction — only
re-expressed against the new parent, elements re-derived via `Rederive`,
sphere recomputed via `LaplaceSoiRadius` — the same "physically nothing
moved" discipline `SimulationModeController.Reparent` already applies to
vessels.

**Removal must go through `DetachChildInternal`, never
`SetParentInternal(null)` — pin (k)'s coupling.** `DetachChildInternal`
removes a body from its parent's child LIST only, leaving the removed
body's OWN `Parent` pointer intact; `SetParentInternal(null)` severs both
directions (also nulls the removed body's own `Parent` — "a body
becoming rootless"). `OrphanVessel`'s absolute-state composition walks
the OLD parent's live object chain — including a body already detached
from ITS OWN parent's child list, which composes correctly
(`OrphanVessel_OldParentDetachedFromParentsChildrenList_StillComposesCorrectly`,
continuity to 1e-9) — but breaks if the old parent was severed via
`SetParentInternal(null)` instead
(`OrphanVessel_OldParentFullySeveredViaSetParentInternal_BreaksCompositionAsDocumented`,
pinned as an explicit, ASSERTED mismatch, not omitted):
`CelestialBody.AbsoluteState` treats a null `Parent` as the root and
returns zero, so the removed body's pre-severance contribution is
unrecoverable. `Commit`'s removal step is therefore adversarially pinned
to use `DetachChildInternal` — mutating it to `SetParentInternal(null)`
fails the headline orphaning test.

**Orphaning: ω×r inheritance through the EXISTING vessel mutators, no new
one added to `Vessel`.** `SimulationModeController.OrphanVessel(vessel,
newParent, cause)` (internal, called only from `Commit` step 6): (1)
captures `vessel.ParentRelativeAttitude(t)` BEFORE any mutation — the
LANDED co-rotating pose needs the OLD `Parent`/`Mode`, and this ordering
is load-bearing, not cosmetic (Task 7 fix round 1: every original fixture
had `Inertia == null`, which short-circuits `ParentRelativeAttitude` to
`Identity` regardless of ordering, so the bug was UNPINNED until a
fixture with a real inertia tensor and a rotating parent was added —
reordering the capture to after the mutation then fails with
`Expected: (0.00137, 0.00108, 0), Actual: (0, 0, 0)`, the co-rotating
ω×r term silently dropped); (2) composes the vessel's absolute state via
the OLD parent OBJECT chain (the same private `AbsoluteState` helper an
ordinary live SOI handoff already trusts — never a registry lookup); (3)
subtracts the new parent's absolute state; (4) `vessel.EnterPhysics(state,
attitude)` then `vessel.ReparentPhysics(newParent, ...)` — two EXISTING
mutators, nothing new added to `Vessel`; (5) `SetModeAuthority(true)`
(engine-managed — it was force-moved) and `RescheduleTransition`.
Continuity pinned to 1e-9 across all three pre-orphan modes
(`OrphanVessel_LandedOnRotatingMoon_AbsoluteStateContinuousIncludingOmegaCrossR`,
`OrphanVessel_RailsVesselAroundMoon_AbsoluteStateContinuous`,
`OrphanVessel_PhysicsVesselAroundMoon_AbsoluteStateContinuous`) — pin
(k). `TouchdownSpeed` survives the transition (`EnterPhysics`'s own
documented semantics: peaks zeroed, `TouchdownSpeed` is not a peak).

---

## §48 — Save v8: explicit debris persistence, the counter that must not be `max+1`, the options split, forced-entry re-arm (Phase 13b)

Design record: addendum §5.7/B1, spec §9.7, pins (m)/(n). v8 adds
`List<DebrisFieldDto>? DebrisFields` (sibling of `Vessels`, null — not
empty — when the controller holds no fields) and `int NextDebrisFieldId`
at the top level (`SaveGame.cs`). v7 is rejected with no migration, the
same rule restated at every bump since the format's first revision (§45's
version table gains one row: v8 | Phase 13b | debris fields, explicit id
counter).

**Persistence is explicit, never re-derived.** Every authoritative
particle is saved — id, parent, mode, `Orbit` (RAILS) XOR `Position`/
`Velocity`/`PreviousPosition` (PHYSICS), mass, radius, drag area —
through DTOs matching the addendum's shapes verbatim. Load rebuilds every
field strictly through `DebrisField`'s/`DebrisParticle`'s own
RESTORE-ONLY internal constructors (B7: BSC is the sole PUBLIC mutator,
but the restore path is internal plumbing, not a spawn) — never through
`BodyStateController`'s public spawn API, which would re-draw from a seed
rather than restore what was saved. Validation mirrors the crater/
thruster precedent (`Load` is an entry path like any other, must not
assume its input is `Save`'s own well-formed output): finite/positive
mass, finite/non-negative radius and drag area, a finite band, exactly
one of `Orbit`/the three PHYSICS vectors present per `Mode`, a particle's
parent must equal its field's parent, and the resolved parent must exist
in the loaded tree.

**Why the field-id counter is persisted explicitly rather than derived as
`max(saved ids)+1` — the cap-cull hole.** `_nextDebrisFieldId` is a
top-level saved integer (`NextDebrisFieldId`), not recomputed on load.
Proof it must be:
`SaveV8_NextDebrisFieldId_SurvivesAFieldFullyCulledBeforeSave` spawns
field 0 (2048 heavy particles, fills the system-wide cap) then field 1
(50 light particles) — cap culling removes every one of field 1's
particles (all lighter), so field 1 is FULLY CULLED AND REMOVED FROM THE
REGISTRY before the save ever runs, leaving only field 0 (id 0) in the
saved data. `max(saved ids)+1` would derive `1` — colliding with the id
field 1's own spawn already consumed and retired, corrupting the next
spawn's identity. The explicit counter lands on `2`, the correct next
id, and the test asserts exactly that rather than the derived (wrong)
value. `SaveV8_RestoresNextDebrisFieldId_PostLoadSpawnNeverCollidesWithSavedIds`
is the literal, simpler companion (two surviving fields; a post-load
spawn's id is asserted greater than every saved id). Load-time validation
additionally rejects `NextDebrisFieldId <= max(saved field ids)` (fix
round 1 fold-in) — closing the case where a hand-edited save simply
OMITS the property (`System.Text.Json` defaults a missing constructor
`int` to `0` rather than throwing, which would otherwise silently
re-issue a live id a saved field already holds) — plus duplicate field/
particle ids.

**The read/write JSON options split — restoring NaN rejection on
write.** `Options` (strict, default `NumberHandling`) serves both
`Serialize` call sites; a separate `ReadOptions` (identical, plus
`NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals`)
serves `Load`'s one `Deserialize` call only. This split is itself a
review-caught fix (Task 12 fix round 1, Important):
`AllowNamedFloatingPointLiterals` was added so `Load` could reach the
finite-value check on a hand-corrupted quoted `"NaN"` mass, rather than
fail earlier with an opaque `JsonException` — but sharing one options
instance between read and write silently RELAXED THE WRITE SIDE too, so
a world holding a NaN double (previously a hard `ArgumentException` at
`Save` time — Invariant 6/save-exactness territory since Phase 5) would
instead write `"NaN"` and succeed. `Save_StillThrows_WhenAWorldHoldsANaNDouble`
pins the restored write-side refusal (a vessel's unvalidated
`ThrustDirection` set to `NaN` in one component); sabotage-verified by
temporarily pointing `Save`'s serialize call at `ReadOptions` — the pin
then fails with "no exception was thrown", confirming it catches the
exact regression.

**Forced-entry re-arm on load — Invariant 6, live ≡ reloaded.**
Per-particle rails forced-entry events (§46/Task 11) are pure functions
of a particle's conic and its parent's `DebrisPhysicsFloor`/
`DebrisEntryRadius` — nothing about them is itself saved; they must be
RE-ARMED from restored state, exactly like every other re-predicted
event since Phase 5 (§18's "engine-internal events are deliberately NOT
serialized" rule, extended to debris).
`BodyStateController.RestoreDebrisInternal` calls
`SimulationModeController.RepredictDebrisEntries()` AND
`RepredictDebrisBands()` immediately after wiring the restored field list
in, and — critically — BEFORE `Load`'s vessel-registration loop runs,
because `Register → RescheduleTransition → RescheduleDebrisCrossing`
reads the live field set through the `AttachDebrisSource` closure AT
REGISTRATION TIME: registering a rails vessel against an empty registry
silently drops its debris-band-crossing prediction. This ordering
dependency was originally unpinned (Task 12 fix round 1, Important — the
shipped carry-3 test used zero vessels, and the existing consumption
tests used a PHYSICS vessel, for which `RescheduleDebrisCrossing`
early-returns) and only the `RepredictDebrisBands()` call inside
`RestoreDebrisInternal` makes the ordering INDEPENDENT (rather than
resting solely on `Load`'s statement order):
`SaveV8_ForcedEntry_RearmsAtIdenticalTick_AndPromotesAtSameTickInBothWorlds`
(per-particle entries: live vs. reloaded `Scheduler.NextEventTime`
bit-identical tick, both worlds warped across it and promoting at the
same tick) and
`SaveV8_RailsVesselDebrisBandCrossing_RearmsAtIdenticalTick_LiveVsReloaded`
(the vessel-side half, a hyperbolic flyby — the only regime where a band
crossing is a genuine future event rather than a static fact —
sabotage-verified by moving the restore call after vessel-loading and,
separately, by removing the `RepredictDebrisBands()` call: both
independently fail with a scheduled tick that does not match).

**v7 rejected, no migration — the eighth row in the precedent chain.**
`SaveDto.Version` is checked for exact equality against `8`; any other
value throws `InvalidDataException` before any body or vessel is
touched, the same rule restated at every bump since v1 (no shipped saves
have ever existed to migrate). `SaveV7_Rejected` pins v8's instance
directly.

**Byte-identical round trip extends to a 2048-particle field, craters,
and a committed transaction (pins m, n).**
`Acceptance_M_ByteIdentical_2048ParticleFieldPlusCratersPlusCommittedTransactionRemovingLuna`
exercises the cap boundary, crater persistence, and a structural `Commit`
(Luna removed) in one save;
`Acceptance_N_SameSeedSpawn_SaveLoad_BitIdenticalParticlePopulations` pins
same-seed determinism surviving a save/load round trip, not merely a
live re-run.

## §49 — Phase 13b performance follow-up (2026-09-30)

No force arithmetic or integration cadence changed. Broadphase reach and
candidate lists now reuse storage; their clearing, sorting, deduplication,
and commit order are unchanged. Fixed-input ring, meteor, and aftermath
runs (500 calls at requested warp 100) produced byte-identical engine
saves before/after this allocation change. Diagnostic work counts are
integers excluded from saves and never consulted by simulation logic.

Explicit `BodyStateController.RebuildDebrisBands` computes the exact
radial/inclination hull of a nonempty, entirely RAILS population, retaining
the existing SOI cap on apoapsis. No epsilon or normalization is introduced.
If any particle is integrated or consumed-but-not-compacted, the field is
left unchanged: stale conics cannot justify tightening its bounds. A
nonfinite or inverted radial interval is also left unchanged. Successful
maintenance bumps Generation once and re-predicts vessel band crossings.
Old conservative bounds remain active throughout the scan; no partial
bounds are installed. This is a deterministic caller operation between
advances or from settled callbacks, not periodic wall-clock maintenance.
Tests pin safe clamp release, retained hazards, a PHYSICS field, an empty
field, exact-tick hyperbolic entry after rebuilding, and replay/save-load.

Render quality leaves double world coordinates and D32F reversed-Z intact.
Low/off mode renders the scene at 2/3 output width and height with a
single-sample target; high uses native size and 4x MSAA. Single-sample
storage permits direct scaled color blitting; scaled multisample targets
are rejected. World labels project into OUTPUT pixels, not scene pixels.
GL readback is used only in explicit snapshot mode, not performance runs.
Performance percentiles use bounded logarithmic histograms: reported
percentiles are bin upper bounds (2% relative bin width), maxima/counts
are exact. Setup, frame, simulation-call, render-CPU, and GPU-query times
are distinct. A GPU elapsed query spans command submission and may
include GPU idle time; it is not proof of exclusive shader execution cost.

## §50 — External n-body prototype, not engine physics (2026-09-30)

`tools/Prototype.NBody` prototypes Dormand–Prince 5(4) with dyadic steps,
relative tolerance 1e-10, position absolute tolerance 1e-3 m, and velocity
absolute tolerance 1e-6 m/s. Coefficients were transcribed from the
[Dormand–Prince tableau in Drake's documentation](https://drake.mit.edu/doxygen_cxx/classdrake_1_1systems_1_1_runge_kutta5_integrator.html).
The quartic continuous extension uses the rational coefficients recorded
in [SciPy's RK45 source](https://github.com/scipy/scipy/blob/main/scipy/integrate/_ivp/rk.py),
with no SciPy runtime or new dependency. Pair forces are summed in fixed
ascending body order. Time is integer ticks multiplied by 0.02 s.

Accepted integration intervals are independent of caller request sizes:
queries inside an accepted interval use continuous output rather than
forcing a shorter integration step. One large advance and individual-tick
advances are bit-identical on the circular, eccentric, and hyperbolic
fixtures. Checkpoints retain accepted endpoints, coefficients, next step,
and requested tick; byte-identical reload and continuation are checked.
The two-body reference is the independent analytic Kepler solution with
mu equal to the sum of the bodies' gravitational parameters. The 32-body
fixture measures a sparse, non-colliding system, not a worst-case collision.
The extended e=0.99 and e=1.01 fixtures both pass within 100 km at
periapsis. Measured relative position errors are 1.37e-9 and 1.40e-11;
relative energy errors are 1.04e-9 and 7.15e-10, respectively. Both retain
bit-identical request-partition and checkpoint continuation. These are
barycentric fixtures; translated encounter accuracy remains a production
integration acceptance requirement.

This prototype is deliberately not connected to CelestialBody or saves.
It does not yet implement finite-radius contact, rails attractors outside
the promoted set, body transactions, debris coupling, Hill SOI transitions,
or vessel continuity. Its minimum step is one simulation tick and it
refuses if that cannot meet tolerance; sub-tick contact handling remains
an engine-integration decision. Results: `docs/performance/13c-prototype.json`.

## §51 — Analytic disk resolution (Phase 13c, 2026-09-30)

`MoonFormation.Resolve` computes the circular radius from specific angular
momentum and the fluid Roche limit using coefficient 2.44. Parent density
uses the existing pinned `DisruptionPlanner.GravitationalConstant` value,
6.674e-11; it does not silently introduce a second gravitational constant.
No epsilon is added to either boundary: radius >= SOI means escape;
otherwise radius <= Roche means ring, and the remaining interval means
moon. The function returns a calculation and never mutates bodies or
debris. Positive finite mass, density, momentum magnitude, and finite
positive derived radii are required. Twelve tests cover known radii,
momentum direction, invalid inputs, and exactly representable boundary
fixtures (Roche equality stays a ring; SOI equality escapes).

## §52 — Production n-body windows (Phase 13c, 2026-09-30)

The approved §23 interface permits one window of 1–32 non-root bodies for
at most 1e8 seconds. The root remains a fixed external attractor. Production
uses Dormand–Prince 5(4), with the prototype's Shampine quartic dense output,
stable hierarchy/pair order, and a dyadic step ladder. Defaults are relative
tolerance 1e-10, absolute position 1e-3 m, and absolute velocity 1e-6 m/s.
Unlike the prototype, the minimum step is dt/1024; integer subdivisions
prevent accumulated time error. Initial step is 4096 ticks, maximum is
1,048,576 ticks. A normalized error >1 halves the step; error <1/64 doubles
it. Failure at the minimum or after 65,536 attempts is explicit. Integration
uses a linearly moving local origin and caps relative scaling by nearest
pair separation/speed, preserving close encounters at large root offsets.

Unpromoted bodies retain their prescribed conics. Their gravity enters each
RK stage, with a promoted ancestor's stage state composed into descendants.
There is no reciprocal response from an external rails body; total energy
need not be conserved with moving prescribed attractors. The acceptance
collision uses two promoted bodies and only a fixed star externally. It
measures G times mechanical energy (kinetic, mutual potential, and stellar
potential), excluding the intentionally inelastic merger. Maximum measured
relative drift is **1.47e-14**, below the **1e-8** acceptance threshold.
Contact occurs at tick **3701**, dt=.02 s. Analytic two-body comparisons
cover eccentricities 0, .7, .99, 1.01, 1.5; translation by 1e12 m preserves
relative position within 1 mm. A separate vessel test compares full-field
motion to an independent root-frame RK4, within 1 mm and 1e-6 m/s.

Participant contact uses the dense relative quartic: extrema of squared
distance are isolated recursively, then the first radius crossing is
bisected 64 times. The radius envelope is twice the absolute position
tolerance. The earliest pair wins, stable hierarchy order breaking ties;
the window stops there, holds all states at physical contact, and reports
at the enclosing integer tick. Resolution is game-owned. The saved
reported flag prevents a second notification; further advance refuses
until resolution. Other simultaneous pairs are not separately resolved by
the engine. An unpromoted body's contact is an explicit scope refusal,
using conservative speed bounds and interval subdivision to avoid endpoint
tunneling; the failed candidate never publishes. Authors must promote all
massive collision participants. Contact with the fixed root is unsupported.

The solver retains its accepted interval and dense coefficients; caller
chunking does not select integration steps. Future and fractional queries
run on private prediction scratch. Past queries inside a window are only
supported within the retained interval; pre-promotion queries use original
rails. Demo rendering samples committed time, avoiding a query past a
resolved collision. Save v9 persists interval endpoints, dense coefficients,
step, contact state/notification, origins, options, membership, and identity.
Malformed spans/arrays/timelines are rejected. v8 is rejected, not migrated.

All non-landed vessels use full-field RK4 during a window, in their existing
parent-relative frame with parent acceleration subtracted. Manual rails
entry is refused. Affected rails debris and all integrated debris use
authoritative root-frame state; their public relative vectors are derived
caches. Three shared gravity frames serve the tick's RK stages. Save v9
stores and validates root state and relative cache together. Promotion,
resolution, and Hill↔Laplace membership preserve absolute state; only
survivors are re-derived as valid conics. Landed vessels stay attached and
the existing orphan policy handles removed parents. Body transactions and
mass changes are frozen during a window except through ResolveWindow,
because the external force model is a snapshot. Removing a debris-owning
body remains forbidden by the existing transaction contract. Window orphan
handoffs capture the vessel's old root state and its new parent's staged
root state before mutation: a merger may move the surviving ancestor.
The regression removes a moon under a lander while translating its planet
1 km and changing its velocity, preserving the lander's absolute position
within 1 mm and velocity within 1e-6 m/s. Ordinary rails orphaning retains
its prior composition semantics and regression pins.

Vessel/debris coupling uses one-tick chunks. Warp is bounded by the solver's
next step times 16, the existing physics-vessel limit, and
max(1,100/(1+integratedParticles/32)) with integer division. Thus the maximum
particle workload clamps to 1× regardless of hardware. Timing cannot change
accuracy, populations, or result order. Deep solver continuation copies
remain a measured allocation cost; debris staging buffers now retain their
capacity and are consumed before post-commit callbacks. At 2,048 integrated
particles, warm allocation fell from 1,186,920 to 7,600 bytes/tick (99.4%);
warm p95 was 3.82 ms/tick in the final short headless capture. These are
microbenchmarks on the documented i7-11700K, not minimum-spec frame rates.
Raw captures: docs/performance/13c-integrated*.json.

## Phase13c impact hazard demo — 2026-09-30

The authored merger reserves debris mu=2 (exactly representable at survivor
mu≈1.01e14), split equally across 64 particles; mass=mu/G uses the existing
G constant. Density 3000 kg/m³ defines collision radii (~33 m). Seed 0x13CE1EC7
fixes local launch directions and speeds. Outbound elliptic states start at
radius+2500 m, radial speeds 35–41.5 km/s and lateral speeds 3–6.5 km/s under
the post-merger mu; this is authored ejecta, not a fracture solver. The existing
plan payload commits explicit conics at the exact impact tick. Survivor
position/velocity subtract sum(mu_i*r_i)/totalMu and sum(mu_i*v_i)/totalMu,
preserving combined barycentre and linear momentum to floating-point accuracy.
The inelastic merger still does not model internal/spin energy or momentum.
Debris mode retries occur at controller chunk boundaries, so the demo requests
one tick per post-impact advance while fragments remain. Regression coverage
checks exact total mu, relative root momentum error <1e-14, outbound launch,
byte-identical reload continuation, ship hits, and eventual surface consumption.


## §53 — Authored event boundaries and save v10 (Phase 13d, 2026-09-30)

The approved fixed JSON vocabulary is double-precision CPU simulation.
Absolute times map with `ceil((seconds-epoch)/dt)`; delays separately map
with `ceil(delay/dt)`. Each prerequisite latches its first satisfying tick.
Same-tick dependency closure is bounded by the event population and applies
in document order. Definitions cap at 256 events, eight triggers and 32
immediate/resolution effects. These caps are deterministic, never frame-driven.

Rails proximity uses midpoint interval bounds with periapsis speed bounds
summed through the parent chains. Windows use their existing dense predictor;
a conservative acceleration envelope based on summed surface separations
bounds speed over the candidate interval. Search is chronological, maximum
65,536 subdivisions per pair and depth 60. Unresolved grazing/work exhaustion
refuses the advance explicitly; smaller intervals may resolve it. Integrated
vessel checks use the relative straight segment between settled fixed-tick
endpoints and therefore approximate curvature within that tick. Armed events
with integrated vessels restrict scenario chunks to one tick. No threshold
query is silently dropped to meet a wall-clock budget.

Body effects commit together. Intruder/window installation preflights a saved
clone before publishing, and defers body notifications until ownership and
Running state exist. The clone has a measurable one-time allocation/latency
cost; no inaccurate fast path was substituted. Terminal states publish before
callbacks, so observer exceptions cannot replay effects. A refused window
resolution stays failed and owned; game policy must resolve it before advance.

Disruption within a window derives the target's current osculating orbit
before invoking the existing conservation planner. Fragment offsets remove
the mass-weighted centre and inherit source velocity. Offset scale is
max(4*radius, 2*source SOI); normal hierarchy validation still applies.
Remaining mass and
angular momentum scale the planned ring. Invalid seeded plans still refuse.
Moon resolution uses surviving particle mass and angular momentum, consumes
the source field only for Moon, and leaves Ring/Escape particles unchanged.
The deterministic orbital phase uses the projected barycentre with an
orthogonal-axis fallback below `mass*1e-6` metres-kilograms.

Default debris seeds hash the saved master seed with event-ID UTF-16 code
units using unsigned wraparound multiply 1099511628211; explicit seeds win.
Impactors keep authored collision radius separate from drag area. Their
latitude/longitude convert degrees to radians once at spawn. Black holes
use Newtonian forces with authored radius or `2*(mu/c)/c`, c=299792458 m/s.
Tidal diagnostics evaluate `mu/r/r/r*2`, refusing nonfinite results. There
is no relativistic trajectory, damage policy, pairwise debris gravity or
GPU-authoritative physics in this phase.

Save v10 embeds canonical definitions, original hierarchy for validation,
latched ticks, lifecycle states, stable field IDs and owning window IDs.
Body output bindings are authored names in the saved hierarchy. The explicit
impactor radius is saved independently of drag. Pending predictions are
recomputed from these identities and current clock, not serialized delegates.
v9 is rejected. Tests cover exact reload, conservation, swept proximity,
refusal atomicity and forged lifecycle/output ownership. Demo evidence checks
identical final saves at requested 1/100/1,000,000 warp; graphical snapshots
also save authoritative state for low/high quality comparison.


Phase13d fuel cutoff (2026-10-01): demo-side dry mass is 500 kg out of the
initial 1000 kg. At 10 kN and exhaust velocity 3000 m/s, each 0.02 s tick
consumes 1/15 kg. Before advancing a burning ship, the demo bounds requested
ticks by floor((mass-dryMass)/fuelPerTick). It stops when less than one whole
tick remains; no partial step, mass replenishment or increased dt is used.
At most one tick's fuel can remain unused through rounding. The reserve is
constant demo policy, so saved mass/thrust fully determines reload behavior.

## §54 — Event preflight and derived caches (2026-10-01)

Event preflight now captures the same v10 DTO used by Save and restores it
directly through Load's validation/reconstruction path. It still creates an
independent world, including ordered craters, debris, solver checkpoint and
event latches. The body-tree JSON validation remains; only the outer save
document's text round trip is removed. Public save format and interfaces are
unchanged. Pending, running and resolved clone tests compare serialized state
and continuation against JSON restore, then mutate the clone to check isolation.

A body transaction invokes the existing global vessel re-prediction once if
its affected-body set is nonempty. That method already visits every vessel in
registration order, after the entire staged hierarchy is installed. Repeating
it per body merely cancelled and re-armed the same predictions without advancing
time. Debris band and entry re-prediction retain their original position/order.

The demo's terrain amplitude grid retains the same conservative sums and cap
geometry. Global generation changes check ordered crater values before rebuilding;
body replacement and explicit invalidation still rebuild. Radius and base terrain
are immutable on each body instance. Same-count crater eviction is covered.
The orbit cache includes its hyperbolic SOI clipping radius, and line translation
reuses a buffer while preserving every double operation and camera-relative
conversion. No timestep, force ordering, tolerance or collision work changes.

## §55 — Conservative SOI scan pruning and prepared positions (2026-10-01)

The child-entry scan rejects two bounded rails ellipses only when their radial
intervals are separated by more than the child's SOI plus
`1e-12 * (aVessel + aChild + childSoi)`. By the reverse triangle inequality,
the distance between positions cannot be smaller than the gap between those
intervals. The allowance is scaled by semimajor axes, not periapsis: nearly
parabolic ellipses can have small periapsis and much larger coordinate rounding.
It covers the bounded arithmetic and trigonometric-basis rounding in position
evaluation; a near-tangent pair always keeps the original scan. Nonfinite sums,
scales outside [1e-100, 1e100], open conics and promoted children use the original
candidate path. The scale limits avoid relying on this bound around underflow
or overflow; they do not reject otherwise supported simulation inputs.

For retained candidates, a local immutable evaluator hoists validation, orbital
basis, mean motion and eccentricity shape factor out of the sampling loop. It
computes position with the same expression order as full state propagation;
velocities are not needed for each distance test. Scan start, end, spacing,
strict inside comparison, child ordering and tick bisection are unchanged.
Promoted children continue to query their actual n-body state. Evaluators are
local to each scan, so transactions/reparenting cannot leave stale cached conics.

Tests compare prepared positions bit-for-bit across scales, orientations and
elliptic/hyperbolic eccentricities, including the existing solver's convergence
refusals near e=1. Frozen original scans retain identical coarse hit times over
seeded encounters. Separate checks retain tangencies, near-boundary rounding,
eccentric overlap and live promoted states. No public API or save schema changes.

## §56 — Demo persistence preparation (2026-10-01)

Demo.Phase13d performs one Save→Load→Save equality check during initialization,
using its initial world and an independent restored copy. It neither advances
nor replaces the live world. Serializer/JIT initialization moves to startup;
simulation arithmetic, scheduler ordering and save v10 remain unchanged.
Preparation is idempotent per app instance and does not replay authored events.
The new regression pins world identity, bytes, pending scheduling and encounter
continuation. Headless cold/prepared captures retain identical tick-3500 and
tick-19000 saves. Timing and GC diagnostics remain entirely outside Engine.Sim.

## §57 — Speed-bounded SOI sample rejection (2026-10-01)

After an outside sample at time t₀ with separation d₀, relative separation
can decrease by at most `(vMaxVessel + vMaxChild) * (t - t₀)`. Each maximum
speed uses the existing periapsis vis-viva expression. A later original sample
is omitted only when this travel bound, inflated by `1 + 1e-12`, plus
`1e-9 * (aVessel + aChild + childSoi)` remains strictly below `d₀ - childSoi`.
This bound skips position calculations, not scan times: every repeated
`t + step` operation still occurs, preserving the original double grid.
The next sample that cannot be excluded is evaluated normally. Strict inside
tests, child order and integer transition-tick bisection are unchanged.

The additional rejection applies only to rails ellipses with e ≤ 0.9,
finite endpoints and summed scale in [1e-100, 1e100]. Each conic's epoch mean
anomaly and mean-motion-times-offset at both endpoints must have magnitude
≤10,000. Bounding the summands separately avoids huge cancelling phase inputs.
Within these limits, the coordinate allowance exceeds phase-evaluation,
Kepler convergence and distance rounding; it is deliberately larger than the
whole-conic radial rejection allowance. Nonfinite speeds/travel comparisons
cannot reject a sample. Promoted children, open or nearly parabolic conics,
extreme scales and large phases retain the preceding scan path.

Regression coverage compares the frozen full-state scan over 720 seeded
phase/orientation cases, e=0/0.6/0.9, almost-tangent thresholds and delayed
entries over two periods on nonbinary grids. It also covers fallback domains,
promoted bodies and huge cancelling phase inputs. The final authored scenario
checks exact continuation and identical outcomes at requested 1×/100×/10⁶×.
No authoritative arithmetic, timestep, force summation or public API changes.


## §58 — Flight sandbox and catalog aggregation (2026-10-02)

The sandbox uses the unchanged 0.02 s engine tick, doubles and SI units. Its
smaller authored Terra (600 km radius, mu=3.5316e12) provides roughly 9.81 m/s²
surface gravity; this is scenario data, not a change to gravity or global scale.
Surface starts settle through actual contact integration; launch inherits
analytic body rotation. Displayed terrain altitude queries body-fixed direction.

Burn guidance samples the requested prograde/radial/normal direction once per
sandbox FixedTick, before the engine's warp-limited Advance. Identical command
and Advance sequences must replay exactly; different warp partitions during
assisted burns are not claimed to produce identical guidance trajectories.
Fuel per engine tick is thrust/exhaustVelocity * fixedDt. Advance is bounded by
the whole ticks available above aggregate dry mass; less than one tick's fuel
is retained and the engine cuts off. No engine mass integrator is replaced.

Parts are summed in stack order, never hash iteration order. Positive finite
mass, fuel and engine data, port compatibility and aggregate finiteness are
validated before constructing a craft. The initial single-engine/single-fuel
stack maps onto existing Vessel mass and exhaust velocity; it has no per-part
contacts, pressure curves, mass tensor aggregation or staged fuel flow yet.
Embedded immutable definitions preserve loaded craft specifications. Engine
save v10 is unchanged; the sandbox's versioned envelope additionally checks
craft dry/wet mass bounds and exhaust velocity against the saved vessel.
Orbit lines remain render-only and all world-to-GPU conversion uses the existing
CameraRelative path (inside ForwardRenderer for polylines).


## §59 — Sandbox zero-relief geometry (2026-10-03)

An exactly zero terrain/sea/crater amplitude selects undisplaced sphere geometry,
with no height delegate. Otherwise the bound is terrain amplitude plus absolute
sea-level altitude plus the sum of crater depth and rim height, a conservative
bound for SurfaceRadiusAt. No invented epsilon relief or simulation changes.


## §60 — Axial craft composition and staging (2026-10-03)

Part envelopes use catalog diameter and shared height ratios in meters. Mass
and fuel use doubles; cylinder inertia is m(3r²+h²)/12 about transverse axes and
mr²/2 axially. Stable-order MassProperties.Combine adds parallel-axis terms.
Preserve Vessel's integrated mass bits when installing the recomputed COM/tensor.
Fuel depletion holds upper-stage capacity in reserve and drains active tanks
bottom-first. Less than one whole physics tick's fuel remains at cutoff.

Separation uses the existing controller's 2 m/s relative, mass-weighted impulse
and coincident-position policy. Dropped dry mass includes the separator and all
unused booster fuel. Save validation allows 1e-9 of initial connected wet mass
at dry/wet endpoints to accommodate subtraction rounding; it does not replenish
fuel. Sandbox v2 migration leaves engine v10 unchanged. Geometry/COM are shared,
but surface clearance is cosmetic until finite-size contact is approved.

Procedural meshes use local-meter render data (+Y stack axis) with double world
placement and the existing camera-relative conversion. All 39 definitions have
fewer than 4,000 triangles per model and checked nondegenerate CCW faces. None
of this geometry changes simulation precision or creates independent part bodies.


## §61 — Explicit engine feeds and radial frames (2026-10-03)

Fuel is stored per tank in stable blueprint order. Each fixed 0.02 s burn plan
uses its engine's T/ve, caps the final throttle to available fuel and drains only
that feed in authored order. Core/side engines may differ in ve. Guidance and
resource commits occur every actual physics tick, independent of requested warp
batch size. Coast retains analytic/batched stepping. Same input schedule at 1×
and 100× now produces identical sandbox saves in the regression scenario.

Compare planned fuel mass against engine-integrated mass at each tick. A residual
above 1e-9 times initial component wet mass is refused. Smaller rounding residuals
are applied to the first eligible active nonempty tank that remains in bounds;
empty engines are never refilled. If no tank qualifies, retain engine mass bits
and validate the same bound on load. Aggregate COM/inertia fold resolved local
poses in stable order, with the existing cylinder approximation.

Radial directions are exact cardinal vectors. Side envelopes are validated against
core and other branches; mounting brackets intentionally intersect their sockets.
The grouped 2 m/s outward targets are mapped to successive Separate relative
velocities using each current remainder mass and velocity. The mass-weighted core
reaction is retained, including axial cuts; no fake position offsets are applied.
Detached radial local frames rotate with their original socket, including the
inherited angular velocity expressed in the new frame. Existing coincident-center
and point-contact limitations remain explicit.

## §62 — Finite craft footprints and landing policy (2026-10-04)

Ground samples are local double-precision positions relative to the assembly
origin. Transform `q * (sample - COM) + parentRelativePosition`; terrain is queried
in the body's rotating frame at the exact substep time. At most 1024 samples,
each within 10 km of the origin, are copied on entry. Empty samples preserve
legacy point arithmetic. A conservative radius plus terrain/sea/crater bounds
skips the footprint loop away from the ground. With automatic mode switching enabled, the same envelope extends rails-entry and exit radii when it exceeds the body physics altitude; changing the footprint or a rails COM reschedules entry. Craft hulls use eight box corners
per part; deployed gear adds four sole-center samples at y=-1.4d and radius=.82d.
This bounds cost independently of rendered triangle count; it is an approximation
rather than a continuous mesh/suspension solver.

Contact snaps the COM along its radial line with at most 12 surface-clearance
iterations (stop within 1e-8 m). The same seating handles deployment, changed
landed COM/attitude and crater edits. Touchdown speed includes the selected
contact arm's angular velocity and subtracts co-rotating ground velocity. The
pose freezes as before. Engine v11 persists samples; v10 has empty samples, and
sandbox v1–v3 migration supplies the assembled footprint. No renderer lift remains.
Game damage uses total contact speed: supported upright (cos tilt >= .85, feet
below hull) safe <=8 m/s, damaged <=20, otherwise wrecked; unsupported limits are
2 and 6 m/s. No mass disappears on damage. Damaged engines/staging are disabled.

## §63 — Engine pressure curves and mission guidance (2026-10-04)

Pressure proxy is density / 1.225 kg/m³ for the existing isothermal atmosphere;
this is not a new thermodynamic solver. Clamp interpolation to [0,1] atm. Effective
thrust and exhaust each interpolate linearly between vacuum values and authored
sea-level factors; fuel debit remains effective T/ve times throttle times 0.02 s.
Current curves use equal factors, preserving mass flow while changing thrust/Isp.
Absent fields default to 1 for old blueprints/saves. Starter/vacuum/heavy factors
are .88/.45/.95. Aggregate engine exhaust is never substituted for individual feeds.

Landing assist commands real force against air-relative velocity. Its descent
envelope is min(180 m/s, max(1, .55 sqrt(2 max(.1,a-g) clearance)), max(1,.25
clearance)), with .8/s velocity feedback and radial gravity compensation. Clearance
uses conservative COM altitude minus craft height. Guidance updates every powered
fixed tick, locks requested warp to 1 and consumes finite propellant. It is an
assist, not a guaranteed recovery controller. The first mission uses integer tick
coast duration (30 s), periapsis >=80 km, apoapsis <=200 km, persistent asteroid
crater arrival, and intact Terra touchdown. Mission result is historical after
completion. UI pitch is degrees only at the input boundary; direction math uses
radians and double vectors. Sandbox v4 saves all controls/progress/damage.

## §64 — Attitude-dependent aerodynamics (2026-12-22)

`Vessel.Aerodynamics` (an `AerodynamicShape`) is optional and evaluated in every
RK4 stage. The alternative, a force computed by the game at the tick boundary and
held, applies the restoring moment on average half a tick late. For an undamped
mode of frequency w that adds energy at rate w²·dt/2: harmless for a large stack,
divergent for a 20 kg probe with fins (w about 45 rad/s, so 20/s). Inside RK4 the
same mode is stable to w·dt = 2.8. The game caps lift slopes so w·dt stays below 1.

Null keeps the scalar DragArea path to the bit (`LegacyIntegratorGoldenTests`).
Save schema stays v11: the field is omitted when null and absent means null.

`SimulationModeController.ShiftTrackedPoint` moves a PHYSICS vessel's tracked point
by a body-fixed offset (position by R·o, velocity by ω×R·o) so that each piece of a
separated craft is integrated about its own centre of mass. Both interpolation ends
move together. Momentum over the pieces is conserved to 1e-14 relative.

## §70 — Shaped terrain (2026-12-22)

`TerrainModel.Shape` replaces the plain fractal for bodies that author one. A model
without a shape takes the original code path untouched: its recorded bit patterns in
TerrainShapeTests match those taken before this change.

- Only + - * / sqrt floor on the evaluation path. These are correctly rounded by
  IEEE 754, so the ground is the same bits on every machine. Library sin/cos/pow are
  used only when a shape is prepared, and their results are rounded to 2^-40
  (`Stable`) so a last-bit difference between math libraries cannot reach the terrain.
  No fused multiply-add: the JIT does not contract by itself, and none is requested.
- Gradient noise on a hashed 3D lattice, evaluated at direction times radius/scale.
  Validation refuses lattice coordinates above 1e9: at 0.25 m on a 600 km body the
  fraction still carries more than 20 bits.
- The amplitude is a hard bound. Above 80% of it, height is compressed by
  knee + room*x/(room+x), which is C1 and never reaches the bound. LOD culling,
  physics altitude and crater validation rely on the bound, so it is not a clamp of
  something larger than it claims.
- Plateaus are applied last and return the authored height exactly inside the radius,
  so pads are level to the bit.
- Golden bit patterns pin one shaped world. Changing them strands landed saves.
- Cost per call (i7-11700K, one thread, full detail): Terra 395 ns, Veil 510, Forge 466,
  Murk 479, Dray 740, Rime 789, Hush 833, Anvil 835, Rust 859, Waif 889, Pebble 917,
  Morsel 975, Luna 1162, Cinder 1251. Octaves smaller than the requested detail are
  skipped, which is what the LOD uses.

## §71 — Planet LOD with real relief (2026-12-22)

Patch error was the sagitta of a smooth sphere, so relief never refined a patch. With
`terrainRoughness` > 0 the error is sagitta plus terrain error. The whole-body estimate
(`EstimateRoughness`) is the 90th percentile, over 600 edges of 100 m, 600 m and 3 km, of
how far the middle of a straight edge misses the ground, per metre of edge. It gives way
to what each patch measured when it was built, or to the nearest built ancestor's
measurement halved per level. A floor of 15% of the estimate keeps flat-looking patches
under test, since an island can hide between samples. Cells under 3 m are taken to
converge quadratically. 0 keeps the old behaviour exactly.

Distances use the ground height at the patch centre instead of subtracting the whole
body's amplitude. Vertex normals sample one ring outside the patch, so borders match in
the lighting. Skirts are the smaller of the old bound (which includes twice the amplitude)
and sagitta + 2 m + 6 cells; that assumes neighbours are rarely more than three levels
apart. PlanetSurfaceTests checks every seam at five views, and that the drawn ground
within 12 m of a lander is less than 0.3 m from `HeightAt` at five sites. Finest cells
near the ground are 0.76 m (Luna) and 1.14 m (Terra).

## §72 — Encounters, comets and disrupted moons (2026-12-22)

- Sphere of influence of a body that orbits the root with eccentricity >= 0.95 uses the
  periapsis distance in place of the semi-major axis. The Laplace radius assumes the
  distance to the parent is about a. For the Visitor (a 1.2e11 m, periapsis 1.5e9 m) it
  would be 5.9e8 m, and any body transaction near Terra would have made Terra its moon;
  the rule gives 7.4e6 m. Moons are excluded, because a mass change can legitimately
  leave a moon near-parabolic and shrinking its sphere would refuse the change.
- `EncounterApproach` places the intruder on a two-body orbit through the aim point and
  evaluates it back to now. Aim error before n-body gravity is below 0.1% of a 1000 km
  miss distance. The moon's phase is found by stepping 1/48 of its period and bisecting
  60 times.
- `ImpactApproach` runs an impact backwards. Planet rotation during the fall is exact:
  the whole arc turns rigidly, so flight time is solved once for an impact "now" and the
  geometry is rebuilt at the true impact time. Tested misses are under 150 m, which is
  terrain height above the datum divided by the slope of the path (likely, not isolated).
- Proximity triggers inside an n-body window bound the path by acceleration
  (|v|h + A h^2/2 about each interval's midpoint) instead of a speed bound taken over the
  whole window. Same first tick; advancing through the Visitor's window fell from 60 s to 1.3 s.
- A time query at a window's deadline may convert to a hair more than the deadline tick
  when the epoch is 1e9 ticks away. Up to 1e-3 tick over is treated as the deadline.
- `settled` disruption centres the ring on L^2/mu and tilts particles evenly about the
  moon's own plane. The original band around the current distance has no positive-mass
  solution for Luna after the Visitor has bent its orbit (0 of 24 start dates, with the
  set's own seed and band); the settled form solves all 80 dates tried.

## §73 — Encounters on open and very long orbits (2026-12-22)

- The §18 scan ran to an infinite horizon for a craft escaping the root, so it never
  returned: a fly-by of Goliath that threw a craft out of the system froze the map, and
  the controller with it. Orbits with e > 0.9 that reach beyond a child's apoapsis plus its
  sphere of influence are now scanned only while inside that radius, whose crossing times
  are analytic. The first tick inside is still found by the same bisection. Orbits with
  e <= 0.9 keep the original unbroken grid and are bit-identical.
- A child on an open orbit, or inside an n-body window, has no such radius. An endless
  search for one stops after 1e9 s, by which time an intruder has left.

## §74 — Encounters with nobody at the controls (2026-12-22)

- Inside an n-body window the controller advanced one tick at a time, and prepared gravity
  frames for the integrator, whenever the world held any vessel at all. Both now depend on a
  vessel or debris particle actually being integrated. A LANDED vessel is analytic in its
  body's frame and takes no force from the window; its state and the bodies' are bit-identical
  either way (NBodyWindowTests.ALandedVesselDoesNotChangeHowAnEncounterIsStepped).
- When the campaign lets time pass at the office, craft on RAILS sit an encounter out: they are
  taken from the saved world before the window opens and put back on the same elements when it
  closes, or dropped with a parent that did not survive. This is an approximation, and only
  used with no session open: their orbits miss the tide of a body at half of Terra's mass
  passing 12 Mm away. In flight every craft is integrated through the window as before. A day
  and a half of encounter costs about a second instead of twenty.
- The same holds when the wait begins inside the window. A craft left in PHYSICS there is set
  aside on its osculating conic if that stays inside the parent's sphere of influence and above
  its physics altitude, is put back at the present point of it, and returns to RAILS through
  SwitchToRails once the window has closed. All others are integrated.
- The force model remembers the parent-relative states of the rails bodies for the last four
  instants. One tick used to solve Kepler's equation for the whole system six times (a Hill
  radius for each promoted body, three gravity frames) for two new instants. States are pure
  functions of time, so nothing changes in the last bit: saves after the Visitor's passage with
  0, 2 and 3 other craft hash the same before and after.

## §75 — Transfer planning (2026-12-22)

- Windows come from a grid over departure and flight time (Lambert, universal variables),
  refined at the best cell; burns are then solved against the simulation's own patched-conic
  prediction, so an accepted plan arrives where the map says it will. Tested by flying it:
  tests/Game.Tests/TransferPlannerTests.cs and CampaignVoyageTests.cs.
- With a deadline (`arriveBy`) cells that arrive later are not considered. Bodies on open orbits
  need one: the best transfer to them without it is usually after they have left.

## §76 — Trips planned in the background (2026-12-22)

- The search runs on `StarSystem.Copy()`, taken on the simulation's own thread, and on a clock
  copied by tick count. Nothing is shared with the running simulation, so it cannot read half
  an update and cannot change a result. A body inside an n-body window would be copied on its
  stored orbit, which is not where it is going, so no trip is planned while a window is open.
- The calendar covers four synodic periods at 120 dates each and 61 flight times, then refines
  each dip. Whole plans took 27 ms (Luna) to 313 ms on the development machine; starting one and
  collecting the answer held a frame up by 0.07 ms at most over the 143 frames of a 244 ms search.
- Budgets foretold before departure against those flown by the autopilot on the panel's own
  suggestions, there and back: Pebble 2732 and 2624 m/s, Dray 2795 and 2717, Forge 4536 and
  4409 (tests/Game.Tests/TripFlightTests.cs).
- `Correct` used to look for the arrival no nearer than a fiftieth of a turn ahead, and no
  further than one turn of the craft or of the target, whichever is shorter. A correction four
  days before Rust was therefore priced at 432 m/s; with the floor gone, those from 30 to 2.5
  days out stay under 1.5 m/s (tests/Game.Tests/TransferPlannerTests.cs). From near Goliath's
  orbit inward to Terra it offered 6021 m/s, because the far-off arrival was never looked at;
  the search now covers the fall to the lowest point of a long orbit.
- From a moon to another planet the burn is solved through both spheres of influence at once.
  Going by way of a low orbit round Goliath meant 1736 m/s there just to stop.

## §77 — Two craft that touch and join (2026-12-22)

**Stored as one craft.** A docked group is one `Vessel`, one `FlightCraft` and one part tree: the
guest's tree is turned round so that it hangs from the host's port, and its poses, stages and
stores are carried over. Everything that already works on a craft (mass, inertia, fuel, staging,
rails, warp, landing) then works on a pair without knowing about it, and two bodies held together
by a spring at 50 ticks a second would not have. What is lost by merging is kept in a list of
joints, `CraftBlueprint.Docks`: both ports, the guest's old root, both names. Undocking cuts the
tree there and gives each half its old root and name back.

- **Old saves.** The list is optional and only written when something is docked. A save from
  before docking has no such field. Checked against commit ad47654, the last without docking: the
  same flight saved by both builds is the same bytes, and a flight and a career saved by the old
  one load, fly on and resume here. The same goes for `VesselRecord.DockedTo` in the career, which lets the books
  keep a line, a price and a crew for each craft of a group the world knows by a single name.
- **Conservation.** `SimulationModeController.Join` puts the pair at the common centre of mass
  with the summed momentum, and finds the spin from the total angular momentum about that point,
  the orbital part of both included. Tolerance 1e-9 relative (tests/Engine.Sim.Tests/VesselPairTests.cs).
  In flight, per kilogram of the pair: pulling in and locking changed momentum by 8.3e-14 m/s and
  angular momentum by 6.3e-13 m2/s at most, undocking by 9.1e-14 and 2.5e-13 (DockingFlightTests).
  Kinetic energy is not kept: the magnets are dampers, and a latch is an inelastic hit.
- **Magnets.** A critically damped spring at 2.5 rad/s, stepped implicitly on the mass and inertia
  the pair shows in that direction, so it is stable for any two masses. They take hold within the
  port's reach, 10 degrees and its capture speed; the ports lock at 1 cm, 0.5 degrees and 4 cm/s.
  From a metre away at 0.25 m/s that takes 4.8 to 5.2 s. The last centimetre is a jump of position,
  which moves nothing else: both halves are placed about the unchanged centre of mass.
- **Collisions.** Hulls are cylinders for the stack and boxes for what sits on its side, with
  points on their edges. The path of the last tick is searched in steps of 5 cm, at most 128, so up
  to 320 m/s nothing thinner than 5 cm is skipped, and above that the steps grow (400 m/s: 6 cm).
  Impulses are solved in eight rounds over all contacts, with 0.15 of the speed given back above
  0.5 m/s and friction 0.3. Damage goes through the rule for the ground, each craft at its share
  of the closing speed as seen from the middle of the two.
- **Warp.** Craft that could touch are both integrated tick by tick. How long they surely cannot
  is bounded from distance, closing speed and the tide between them, halved, and warp steps down
  1000, 100, 10 as that runs out. Above 100x their orbits are searched instead (§81). Debris never
  touches debris, and stages that have just parted ignore each other until 20 m apart.

## §78 — Meeting another craft (2026-12-22)

- Lambert's problem with whole turns in between has two answers, on either side of the shortest
  possible time. That time is found by golden section (36 rounds) and each answer by bisection to
  1e-13; checked by flying the result through `OrbitalMechanics` (MeetingPlannerTests).
- Straight legs are tried over one lap of the two craft, legs of one to ten turns over the next
  orbit. The three offers are the soonest within 1.08, 1.7 and 3 times the cheapest, so a pilot
  chooses between time and fuel, not between dates. Planes are matched first above 0.003 rad.
- The aim is not the other craft but a point beside it: the reach of both hulls and 30 m, at least
  50 m. Eleven starting orbits, flown with burns that are half a per cent off, all ended 25 to
  120 m away at under 0.4 m/s. Answers took 80 to 520 ms in the background.
- Flown from the pad by the panel's own suggestions (MeetingFlightTests): 66 m/s for the meeting,
  stopped 48 m away, docked 139 s later with 11.6 kg of gas.

## §79 — Meeting something that comes by once (2026-12-22)

- The Visitor falls in on an orbit of e = 0.9875 and is on that conic, exactly, until the n-body window opens
  at 115,000 km from Terra. `Passage.NextMeeting` finds the first moment its path is inside another world's
  sphere of influence by steps of 0.3 of the remaining distance at the present closing speed (at least 60 s):
  day 837.0, some 30 minutes after the window. Dates on offer arrive a day (21,600 s) before that, or
  before the job is due if that is sooner, so no course is ever planned through the window.
- Cost is the departure alone. Stopping would take the full 10 to 19 km/s of the pass; it used to be priced at 84,886 km/s,
  because a "low orbit" of a body 0.09 mm across was taken at its word.
- The cheapest way to be there is to stand still just outside Terra's reach until it comes, with 100 to 250 m/s left
  over after escaping. Aiming such a departure does not converge (twelve laps tried), so offers leave
  with at least a fifth of the escape speed. That costs 57 m/s more than the unusable optimum.
- Flown from low orbit by the panel's suggestions alone, starting on days 5, 225, 500, 700 and 810: past it at 2,670 to
  2,960 km (2,967 asked), 1,004 to 1,804 m/s spent, each within 5 % of what was foretold (PassingTripTests, CampaignFinaleMeetTests).

## §80 — Low orbits that meet nothing stay on RAILS (2026-12-22)

Amends §38, where altitude alone decided: below a body's physics altitude a craft was integrated, whatever its orbit.
Over an airless world that never ended. A craft parked 9 km above Luna (physics altitude 12 km) held everybody's time at 100x for as long as it circled.

- **The rule.** A coasting craft needs integrating only if its orbit comes down to `CelestialBody.ClearRadius` somewhere: the top of the air, or the
  highest ground there could be (terrain amplitude, which is a hard bound, plus every crater's rim), plus the craft's own reach where it has contact points.
  §48's rule for debris, now for vessels as well. An orbit that does come down is still picked up at the physics altitude, on the same tick as before.
- **Hysteresis.** Rails to physics at the floor, back at the floor plus 1 m. The recovered conic is good to about a millimetre at these radii, so it cannot flip.
  Leaving above `PhysicsExitRadius` works as before for orbits that will come down again.
- **What moves the floor.** A new crater raises it by its rim, so both crater paths re-arm the craft circling there; a loaded save arms from the same numbers.
- For Luna the floor is 7,000 m against 12,000 m, the highest of 100,000 sampled points being 2,850 m. The bound is generous and costs only
  that an orbit between the real summits and the bound is integrated, as all of them were.
- 900 days with two craft at 9 km: same periapsis to the metre, no limit on warp (`LowOrbitTests`). Older saves come home in the first tick they coast.

## §81 — Craft that cross each other's path at high warp (2026-12-22)

Looking along a straight line for at most 100 s missed whatever crossed faster than about 500 m/s above 1000x, where a tick is 20 s to 20,000 s.

- **Search.** `Crossing.Next` walks both conics from now to the end of the coming tick plus 70 s and never steps further than the two surely need to
  close the gap. Three bounds hold, and the longest counts: the gap over the sum of both speeds at periapsis; the gap under the present closing speed
  and both pulls at periapsis, mu/rp^2 each; and, closer than 0.2 rp, growth under the tide alone, at most 2 mu/r^3 per metre between them.
- **Reach** is both hulls' reach plus 1 m. Orbits whose radii do not overlap are dismissed at once. After 5,000 steps the two count as close.
- **What follows.** Crossing at more than 30 m/s: the clock slows so as to stop 60 to 65 s before, at 1x, and says who, when and how fast, once for each
  crossing. Slower ones go on as in §77. Debris above 10x stays out of it, as do worlds that pull each other about (n-body windows).
- 300 random pairs made to meet up to 20,000 s ahead: all found, none late. 24 near misses against a scan every 0.01 s: same answer, moments within 0.02 s.
  About 20 us for each other craft in a tick of 20,000 s (`CrossingTests`).

## §82 — The scan for entries keeps its speed bound on comets and open orbits (2026-12-22)

§18's scan leaves out samples that a bound on both speeds proves empty, but only up to e = 0.9. The Visitor (e = 0.9875) and craft leaving the Sun for good
were above that, so one probe on a solar orbit took four million position solves (720 ms) each time a world was opened: on a launch, on a load, and ten seconds after coming home.

- The bound, both speeds at periapsis, holds on any conic. What grows with eccentricity is rounding: an error in the mean anomaly reaches the position times up to
  1 / |1 - e|. The allowance of 1e-9 of the size is multiplied by 0.1 / |1 - e| where that is more than 1, against a worst case of 3e-12 / |1 - e| at 10^4 radians.
- Within 0.01 of a parabola, for a child beyond e = 0.99, and in n-body windows every sample is still taken. For an open orbit the size is its distance at the ends of the pass.
- Grid and answers are the same to the bit (`EccentricAndOpenScansMatchOriginal`, 420 pairs against every sample). A world of day 4,848 with 53 craft opens in 47 ms, was 941.

## §83 — Guide marks for the first orbit and for landings (2026-12-22)

`FlightSession.Guide` says where the nose and the throttle belong. It reads the flight and changes nothing in it, so a flight and its save are the same with the marks on or off.

- **Up.** Straight to 500 m, then 90 - 87 sqrt(h / 0.64 of the air's depth) degrees, never flatter than 3, within 1,500 Pa / q (at most 20 degrees) of the wind above 3 kPa.
  Above 35 % of the air up to 32 degrees are added while the highest point is less than 45 s away. Engine off at 1.15 of the air's depth; on again
  0.55 of the burn before the top, with up to 0.35 of nose down while the far side climbs past 1.2; off at 1.5 km above the air.
- **Up through thick air** (denser at the datum than Terra's; 2026-12-23). The rule above broke or stranded every craft that was tried on Veil and Murk. There the turn starts at half the height at which the
  air is as thin as Terra's plus 2.4 scale heights and ends at 0.95 of the air's depth, and the throttle holds the dynamic pressure under 1,800 Pa per m/s² of gravity, or less for
  slender craft. By the marks alone 19 of the 20 ready-made craft that can leave these two worlds do; Charabanc on Veil has 30 m/s to spare at best and does not.
- **Up, no air** (2026-12-23). "High enough" is 0.8 of the lowest comfortable orbit. Straight up to 100 m or until the climbing speed is reached, which is 0.15 to 0.5 of the orbital speed,
  more on small worlds because their hills are high for their size. Then the nose leans so far that thrust carries what weight the speed does not, with 8 s to correct the climb. The throttle
  makes the burn last 25 s at least. Engine off at 1.15, and round at the top as above. Three craft on ten worlds, 25 to 1,140 m/s of orbital speed: 1.15 to 1.55 times that speed spent.
- **Down, no air.** Against the motion over the ground, from the moment `BrakingBurn` gives; from 100 m, or once slower than 8 m/s, down at 1.2 m/s + 0.1 per metre, with
  the sideways slide taken off over 6 s. Four times the two seconds a heavy lander takes to turn: at 4 s it swung past upright and landed at 7 to 10 m/s.
- **Braking prediction, corrected.** Its step was a sixtieth of the burn throughout. For a weak engine gravity gained more than the 1.5 m/s that count as stopped in one such step,
  so the simulated craft hung there until its tank was dry and the answer was "brake now" from 18 km up. The step now shrinks to an eighth of the time left, 0.05 s at least.
  It also burns on through later stages (1.5 s between them), looks at the ground under the braking path and not only where the fall would have ended,
  and keeps 45 m in hand instead of 8, less only below 22 m/s (2 m per m/s). In proportion to speed all the way (0.15 s), craft reached the last 100 m too fast and landed at 6 m/s.
- **One voice.** The landing prediction lets the craft fall, so on a good descent it used to raise a red "Brake now" beside "Down at 8 m/s". `ComesDownWell` (engine running, a stop
  still possible, less than full throttle needed) silences it, with the marks on or off.
- **Flown by the marks alone, read 0.4 s late** (`GuideTests`): Postcard, Perch, Mosquito, First Light and Lunar Ferry reach orbits of 72 to 79 by 97 to 126 km;
  Mosquito, Lunar Ferry and Omnibus at four places on Luna each, Percheron and Sandpiper at one, touch down at 1.3 to 2.1 m/s for 596 to 622 m/s.

## §84 — A tilted body is tilted, and not only turned about a tilted axis (2026-12-22)

`BodyRotation.OrientationAt` was a turn about `SpinAxis` alone. That leaves the body-fixed +Y, which terrain, ice, bands,
rings and latitude take for the pole, circling the real one: the pole of Rust read latitude 72, that of Sable latitude 8,
and flying by the compass (which used the axis) did not follow the meridians of the map. The orientation is now
spin ⊗ tilt, with the tilt the smallest rotation from +Y to the axis. Longitude zero is where that rotation leaves +Z.

- Upright bodies (Terra, Luna and all others without an `axis`) take the old expression and keep their exact bits.
- ω, surface velocity, drag and contact never used the body-fixed pole and are unchanged.
- Older saves: whatever is stored body-fixed (landed craft, craters, sites) stays on the same piece of ground and moves with
  it. Only a craft in flight low over a tilted world finds other ground below it than when it was saved.

## §85 — A picture shows one moment between two ticks (2026-12-22)

The client drew the craft, the bodies and the camera at the last tick, but its particles at `(alpha - 1)·dt` before it. In
low orbit that put the sparks of a separation up to 45 m beside the craft, in another place each frame, and everything
else moved in steps of 20 ms whatever the screen could show. All drawing now takes one time, `FlightView.TimeAt`.

- On rails and landed the state is analytic and is evaluated at that time. In PHYSICS it is `x + v·lead` and a turn by
  `ω·lead`. At the start of a tick that misses the end of the last one by `a·dt²/2`: 6 mm at 3 g and 1x.
- `Vessel.InterpolatedPhysicsPosition` is not used: a vessel that has just been made (staging, undocking) has no previous
  position yet, and would stand still for one tick at orbital speed.
- The lead is zero while paused, above 4x warp, during an n-body window (whose places between ticks need an integration
  each), on the map and while an event is watched. The picture is then that of the tick, for everything in it.
- Presentation only: nothing here is read by the simulation, and captures (alpha 1) are unchanged.

## §86 — Two suns that go round each other (2026-12-23)

A body may be a **barycentre**: a point that has no mass of its own and holds the relative orbit of its first two children (`PairOrbit`).
With m1, m2 the two gravitational parameters and M their sum, member k follows the relative ellipse scaled by `other / M`, the first one
half a turn ahead in its argument of periapsis.

- **The elements' mu.** Mean motion is `sqrt(mu / a^3)`. For both to keep the period of the pair, `mu_k = other^3 / M^2`. That is the
  mass which, standing in the point, would hold this ellipse; it is not the mu of the parent (M), and `CelestialBody` lets a member of a
  pair, and only that, differ. State vectors, periods and speeds then come out of the ordinary conversions. The mu is derived again on
  every load from the one stored orbit, so nothing can drift apart. All other children of a barycentre feel M.
- **Checked** against a separate Forest-Ruth n-body run in the tests (`Newton`, 6,000 steps for 0.77 turns): after nine turns at 4e9 m
  separation both suns are within 40 m of their rails, for mass ratios from 1 : 1 to 20 : 1 and e up to 0.6. The centre of mass moves less than 1e-5 m.
- **Spheres.** With s = m_light / M, q and Q the least and greatest separation, the heavier one's sphere is `(q + Q s) / 2`: half way
  between where the point can be at most (`Q s`) and where the other can be at least (`q`). The lighter one gets that times
  `(m_light / m_heavy)^0.4`. So the point always lies inside the heavier sphere and neither holds the other sun. The two overlap a
  little; the scan takes the first child that contains the craft and leaves only when outside, so nothing flickers. This
  needs `e <= (0.8 - s) / (1 + s)`, which leaves a tenth of the separation on both sides; more is refused (`pair-invalid`).
- **What an empty point leaves out.** A pair pulls a third body as if it were one mass, up to (separation / distance)^2. A world at six separations
  strays up to 7 % from its circle in the n-body run over fifty turns and does not wander off. Rails do not show that. Closer than the empirical limit
  of Holman and Wiegert (1999, eq. 3), about 2.4 separations on a circle, a real planet would be thrown out: the loader warns (`pair-unstable`).
- Events that change masses or open n-body windows refuse a system that has a pair (`pair-in-system`).
- **Every shipped system but `sol` is run by itself** (`FarSystemsTests`): all bodies pull at each other for twenty turns of the outermost world, 1.2e9 s. In
  the Kitchen the worlds stay within 1.8 % of their rails' distances, Biscuit and Ladle within 0.5 % over 5,120 and 2,706 turns. Moons lie inside 0.4 of the Hill radius,
  worlds of one of two suns inside Holman and Wiegert's limit (eq. 1).

### From one sun of a pair to the other

`TransferPlanner.Crossing` cannot take the orbit through both worlds, as between planets: the two stand opposite each other for good, and that orbit
leads through the point between them. Their spheres also cover most of the way. The path is therefore put together from the climb to the edge of the first sphere (straight up,
integrated in 32 steps), a Lambert arc from edge to edge about the point with M, always the short way round, and the fall inside the second.

- The three depend on one speed. Repeating them converges only when each change is divided by `1 + L/D`, with L the way inside a sphere and D the
  way outside, since a little more speed shortens L's time and with it the speed that D asks for. It ends when the change is below 0.02 m/s, after 4 to 11 rounds.
- This is a first guess like every window. The burn is then corrected against `TrajectoryPredictor` (`Homing`), as for planets.
- Checked by flying it: Elevenses to Leftovers with the Sandpiper took 6,896 m/s, and the map had said 6,866.

## §87 — How far apart suns may be (2026-12-23)

Positions are composed from the root in doubles and pass the one conversion (§1, invariant 2). What counts is the spacing of doubles there.

| distance from the root | spacing | on a craft 5 m away, 1080 lines at 60 degrees |
| --- | --- | --- |
| 1.3e11 m, the size of `sol` | 0.015 mm | 0.003 pixels |
| 1.2e12 m, a second sun | 0.24 mm | 0.03 pixels |
| 8.8e12 m = 2^43 | 1 mm at the step above it | 0.2 pixels |
| 1e14 m | 16 mm | 3 pixels: shakes |

- Flight, contact, power and docking are computed relative to the parent and do not see this at all; only pictures do.
- The cube of Phase 1 is repeated at the farthest sun of a pair at 1.2e12 m (`ACubeFiveMetresAwayStandsStillAtTheFarthestSun`): camera and cube each composed
  from the root, against the same offset taken directly. Largest error over 20,000 steps of a flight: 0.13 mm, a fortieth of a pixel.
  Composing relative to the nearest common parent would remove even that, and would change every caller of the conversion. It is not needed below 2^43 m,
  so the loader warns there (`far-from-root`) rather than the engine getting a second path.
- The other sun of the Kitchen is 4e11 m away (spacing 0.06 mm), not 1.2e12 m, because of the time a flight takes: about `pi sqrt(a^3 / 8M)`, 1.2e8 s from low
  orbit to low orbit in the test, two minutes at 1e6x. True light years (1e16 m, spacing 2 m) stay light on the sky.

## §88 — Starting a sandbox flight on any world (2026-12-23)

`StartPlan` and `StartSpots` turn a choice into a place, a time and a motion. There is no randomness in them, and the save holds
the settled start (spot, height, pad), not the wish, so a later change of these rules does not move a flight that exists.

- **Good ground.** At most 4.5 degrees across 3, 5 and 8 m, and 7 degrees across 40 m. Ground that fails is replaced by the flattest
  spot on the nearest ring that has one. Rings start at 15 m and widen by a quarter, so the answer is near, but not the nearest to the metre.
- **Pad on another world.** The ground is levelled by one more plateau in the terrain of that flight (13 m, blended over 22 m), at the
  height it has there anyway. The simulation and the picture read the same terrain. A pad of the system file is left as it is.
- **Coming down.** The height is the lowest from which a craft that does nothing falls for 60 s without air, or 45 s in air. Without
  air it starts with eight seconds of falling and as much sideways. In air it starts at no more than 80 % of its steady
  fall and 3 kPa of dynamic pressure. The estimate steps 0.1 s with explicit Euler; it only chooses a start, the flight is integrated as ever.
- **Time of day.** The clock starts at the tick at which the sun is high enough, found in 288 steps of a solar day. Time is still
  epoch plus ticks: nothing is added up. Worlds that do not turn start at zero.
- **Reaching orbit through air.** `Climb` flies the craft up on paper: two dimensions in the plane of the orbit, 0.25 s steps (1 s while coasting),
  with thrust and mass by stage, the flight's drag, lift and heating formulas, and the turning ground. The nose is one angle that the stick pulls one way and
  the air the other. Its own inertia is left out, so a craft that tumbles after staging is a matter of up to 500 m/s; everything else agrees within 250. It tries 36 ways
  up, 48 where the ground air is denser than Terra's, and keeps the best. Against the tests' pilot (`ClimbTests`) the answer is the same for all 21 ready-made craft on Veil and on Murk, and
  for four each on Terra and Rust. Rejected craft were also flown by that pilot along 36 to 48 other ways each, and none got there. Known miss: Firefly on Rust, 288 m/s to
  spare on paper, never settles in flight; below 300 m/s the screen says "only just". It takes 0.1 to 1 s, on another thread, and changes no flight.
  The formula it replaces said 4,200 m/s for Veil and 2,850 for Murk and passed nearly everything. Worlds without air keep the formula.

## §89 — Suns and galaxies by distance (2026-12-23)

Light only: nothing here is read by the simulation, and every length stays a double until the one conversion.

- **A sun is one drawing at every distance.** `StarAt` turns its angle, the size of a pixel and its temperature into a drawn size, a brightness and a share of
  "close". The drawn radius never falls below 1.4 pixels; below that the brightness falls instead, with the power 1.24 of the distance and not 2, or no sun
  could be found on the map. Surface detail comes in with the size of its features in pixels. Neighbouring frames 1.26 times apart were compared from 1.2 to 30,000 radii for the
  Sun and from 1.3 to 6,000 for Pilot Light: no step. `StarLooksTests` holds the curve to that for seven temperatures. The Sun seen from
  Terra has the size and brightness it had before (0.0173 rad, 150).
- **The light on worlds does not pass through this.** It comes from `luminosity` and distance as before, so exposure on the ground is unchanged.
- **Galaxies are in light years**, relative to the system one is in. Eye and middle are subtracted in doubles and divided by the galaxy's radius before
  they become floats, so what the shader sees is of order 1. A light year is 9.46e15 m, where doubles are 2 m apart; that is why no body is ever placed by it.
- **The camera of a map that is pulled out stops at 1e15 m.** Squares of larger lengths approach what a float can hold (3.4e38). Beyond, the suns shrink by the same
  factor as the distance would grow, which is the same picture, and the way that is left goes to the galaxies as light years (`SceneView.Pulled`).
  Orbits, craft and paths are not drawn beyond 3e13 m, where the largest system there is would be a few pixels.
- **The painted sky gives way to the galaxies themselves** between 2 and 60 light years, along a smooth curve in the logarithm of the distance. Mean brightness of frames 2.3 times
  apart from 5e16 to 9e19 m: .0297, .0276, .0262, .0251, .0229, .0200, .0214, .0378, .0680, .0757. It falls gently while one leaves the disc and rises where the bright middle comes into view. No step.
- **`sol` keeps its sky.** Its painted galaxy and its 16,000 stars are the same numbers as before, in the same order (`TheNightOverTerraIsTheOneItAlwaysWas`); the Kitchen is one star more.
  `SkyPlace.Usual` is chosen so that the middle of the Milky Way lies where that painting has it.
- **Cost.** GPU per frame at the median, before and after, back to back at full speed: launch 4.03 and 4.03 ms, luna-low 1.75 and 1.74, terra-low 4.11 and 4.13. The map among the galaxies 1.1, at the
  95th of a hundred 3.0; close to a sun 0.5.

## §90 — What an impact does to craft (2026-12-23)

`BlastPhysics` holds the physics and `FlightSession.Blast` deals it out; both the rules and the picture use the same arrival times.

- **Source.** Collins, Melosh and Marcus, "Earth Impact Effects Program", Meteoritics and Planetary Science 40 (2005) 817, checked against the paper:
  heat (34, 35) with a luminous part of 3e-3 and a fireball at 3000 K; magnitude and its loss with distance (40, 41); depth of the thrown rock (47); pressure
  of the front (54, 57) with p_x = 75 kPa at r_x = 290 m for a kiloton. What an intensity means in ground speed: Wald and others, Earthquake Spectra 15 (1999) 557.
- **Thinner air** is not in that paper. Sachs's scaling is used: the pressure goes with that of the air, distances with the cube root of energy over pressure. No air, no front.
- **Energy** comes from the crater, with the quarter-power law that dug it turned round, so a crater from a file and one from a rock weigh the same.
- **What breaks.** There is one damage model. A front of 7 kPa counts as a knock of 1 m/s, so that a tank gives way at 35 kPa; the paper's table puts the collapse of buildings at 23 to 43 kPa.
  Heat goes into the same skin temperatures as in the air, stones break the part they hit by its impact rating, and rock deeper than 10 cm buries.
- **Chance.** Which part a stone hits is drawn from the master seed, the tick of the impact and the name of the craft. Nothing is drawn from a clock or a shared stream, so a save in the middle gives the same hits.
- **Where it ends**, for the 800 m crater of First Light and a lander of 20 parts: on Terra nothing is left within 8 km, parts break to 10 km, beyond 12 km it is a fright. On Rust stones reach 25 km, on Luna 12 km.
  At the Cape, 56 km from that crater, the front has 2.4 kPa and breaks nothing.

## §91 — Two worlds that touch (2026-12-23)

`GiantImpact` says who keeps what, `BodyStateController.Collisions` turns that into bodies and pieces, `CollisionCourse` finds the push that brings two worlds together.

- **Sources**, each checked against the paper. Leinhardt and Stewart, ApJ 745 (2012) 79: size of the largest rest (5, 44), share of the smaller world that takes part (11, 12), corrections for angle and
  ratio of masses (15, 23), strength against gravity (28) with c* = 1.9 and mu-bar = 0.36 for planets, the graze seen from the smaller world (46 to 52), merging speed (53).
  Genda, Kokubo and Ida, ApJ 744 (2012) 137, equation 16: the speed above which a graze goes on. Canup, Icarus 196 (2008) 518: mass of the disk, good to a factor of two.
  Lock and others, JGR Planets 123 (2018) 910, section 2.3: a molten world shines at about 2300 K.
- **A printing error.** The preprint of Genda gives its measure of unequal masses to the first power. That contradicts the speeds in the same paper: for a ratio of 1:2 at 30 degrees they measured 1.43 escape speeds,
  the formula as printed says 1.54, with the square 1.43. The square is used, and `GiantImpactTests` holds it to their numbers.
- **Against Leinhardt's Table 1** the share that takes part agrees to rounding, the energy that scatters half within a factor of 1 to 3, worst for small bodies at a flat angle. That is the spread the paper gives itself.
- **Density.** Worlds here are ten times as dense as real ones. The laws use density only through a reference radius, so that is taken at a real density. Ratios of mass and radius and the speed in escape speeds decide, and a collision looks as it would at full size.
- **Conserved.** Mass, centre of mass and momentum of the two worlds and all pieces, on the very tick: mass to 4e-15, centre to 3e-9 of the distance at contact, momentum to 3e-12 of the speed. Limits in the tests are 1e-13 and 1e-6 or tighter.
  Pieces are drawn in opposite pairs for this. **Energy** can only be lost: what is missing afterwards is the heat, and is never below zero. **Angular momentum** goes into the ring, into the way two worlds part, and for the rest
  into spin. Where the ground is new, all of it is there again, to 1e-6 (tested). Ground that stays keeps its poles, so only what turns about them is handed on: 0.002 % is missing for Rust after Pebble,
  12 % for Dray after a graze. No world may spin faster than half the speed at which its equator would lift, and what is above that is dropped. None of the three shipped collisions comes near that:
  Terra turns in 13,558 s then and might in 3,108 s. If both worlds break up there is nobody left to spin, so the pieces turn about the middle
  like one body while they fly out, at the rate that makes up for it (their tensor of inertia, solved exactly): 0.0000 % is missing.
- **The first version was wrong here**: it added the ring to a spin that already had everything (1 % too much for Luna), left the spin alone where the ground stayed (three quarters missing for Dray), and tilted the ground
  by 1.1 degrees in one tick when the axis changed, 12.7 km at the launch site. A new axis now starts out with the ground as nearly as it lay as it can, and the difference is taken out of the places of whatever stands on it.
- **Where pieces go.** Round the body the two went round. If those ways would leave its sphere or come down on it, round the next one further in; at last round the star, where there is always room. Until 2026-12-23 such a collision was refused
  and the two passed through each other. The planet's own pull on pieces that leave it for good is left out, which matters for the slowest of them only.
- **Pieces.** At most 640 unless an event asks for another number, never more than the engine's 2048. A piece stands for a cloud of rocks and is drawn no wider than 0.4 % of the larger world. Pieces that go round a star are marked
  as scattered: they do not hold passing craft to 100x, as a ring does, because hundreds of them over ten thousand million metres are nothing to fly round.
- **New ground.** If the heat would melt more than 100 m of rock (1.5 MJ/kg) all over, nothing of the old surface is left: other terrain, no sea, no named places. The air stays, which is kind. Otherwise there is a basin, no deeper than 3 % of the radius.
- **Cooling.** A crust of 20 m that radiates: T = 2300 K (1 + t/τ)^(-1/3), τ = 3.5e4 s. 1500 K after four days of Terra, a dull red 1000 K after eighteen, dark after eight weeks. Rock really does it over ages, under a lid; days is what one can stay for.
- **Aiming.** A moon onto its planet is solved in closed form. Two moons start from Lambert's problem and are then rehearsed eight times in the n-body solver, correcting where they pass each other. The angle comes out within 0.01 of the sine asked for, the time within 1 %.
- **Aiming ahead.** That takes 1.7 s for two planets, and was done twice: once for the trial every event gets, once for real. A course is a pure function of the system, the tick and the text of the event, so it is worked out once, on another
  thread, from a copy of the system written out as text, as soon as its date is known. It is used only if all three are the same when the event fires, and worked out on the spot from the same copy otherwise. The bits are the same either way
  (tested, also with a world that changes in between). With a date the event now fires in 1.5 ms.
- **When.** Contact ends the step of the window on its own tick, at any warp. `NextCollision` runs a copy of the solver ahead, 20,000 s a tick and up to a month, and is therefore right to the tick as well; the clock returns to 1x ninety seconds before.
- **After a graze** the two stay in a window until they have parted, and so does a world that is left on a way into its planet. While a window has a body, the orbit written down with it is the one before the collision, since the format holds no other; the window knows the truth.
- **What is seen is not simulated.** The simulation puts everything in its last place on one tick. For the eye, the smaller world goes under in some minutes, the front runs round at 5.5 km/s, the old heights sink to one level and the new ones rise from it in
  900 s. All of that is computed from the record of the collision and the clock, never from the picture before, so a loaded flight shows the same. Somebody on the ground is held to the ground that is drawn; what kills is what the simulation says.
- **The sea in between.** In the simulation the sea is gone at contact. The picture keeps the old one until the fire is there, up to 343 s later on Terra, and hulls, foam, spray and the camera go by the sea that is drawn. Waves lie down in the last second before the
  fire comes in sight, so it always runs over a flat sea, which is painted on the ground. A hull is lost when the drawn fire reaches it: the front runs over the old ground, with the old radius. Reckoned with the new one it came 1.5 s late.
- **Angles near the camera.** The height of heaving ground depends on the angle to the place of the hit, and `acos` on a graphics card is only good to about 1e-4 rad. On the steepest part of the wave that is several metres, more than a hull stands out of the water. The angle
  from the camera's own foot is therefore worked out in doubles, and the card adds only the difference from there. Ground, sea, trees and stones share the one function (`heave.glsl`).
- **Panels.** The distance at which a solar panel gives its rated power was read from the home world's present orbit, which a collision changes. It now comes from the system file.

## §92 — Three new systems, their skies and finer shores (2026-12-23)

Light only, except for the ground recipes, which are data of the new worlds. Nothing of `sol` changed: its heights are held to the bit by `Heights_match_recorded_bits`.

- **Shorelines come from a map, not from the mesh.** A tile has 32 cells a side and its maps two texels for each. The waterline was where the flat triangles met the sea, so coasts were made of straight
  pieces five to ten pixels long on every world. A tile now carries its height above the sea in 16 bits, as a share of a range of one and a half texels (8 to 4,000 m), which resolves
  0.2 mm to 12 cm. Outside that range only the sign is used and the height of the mesh counts. It is a picture: craft, water and landing ask the simulation for the height, as before.
- **A tile reads only itself.** With several samples a pixel, the middle of a pixel on the rim can lie outside the tile, where the shared sheet holds another one. The position is clamped. That took away the dotted
  seams that could be seen on slopes, and with it a few pixels in the pictures of `sol` (mean difference 0.02 of 255 or less).
- **Giants and rings are averaged over a pixel.** The winds stretch the noise of a giant so far that a pixel could cover seven of its texels, and the gaps of a ring are finer than that. Both flickered as rows of dots when seen from a moon.
  The step of the noise and of the ring's profile now follows the reach of a pixel; from close by it is the sharpest one, as before.
- **Stars follow the light of the painted sky.** 96 × 192 patches of equal area are summed up once, and each star looks up its patch in the sum. Trying and rejecting took 320 ms near the middle of a galaxy; this takes 35 to 51 ms with
  the painting, spread over several frames in the start list. The last four skies are kept. The stars over `sol` are still the old ones, in the old order.
- **The night sky lights the ground** by its mean brightness over that of the usual sky (.063), limited to 0.3 to 40 times. Near the middle of the galaxy that is about 12 times, above its rim 0.8.
- **Red suns.** The colour of a sun's light is the ratio of two black bodies to a power: .75 down to 4,200 K as before, rising to 1.6 at 3,100 K. Seen through air the disc has a radiance of at least 15,
  or it would be darker than the sky before it. While it is up and in the picture, exposure is held to 0.15 of its limit in space, because a bright red turns yellow on a screen.
- **The new worlds stay where they are.** `FarSystemsTests` run all three systems through the n-body solver for twenty turns of the outermost world, and hold the locked moons and Teatime to their sun or planet for 3e9 s.

## §93 — Swimming, new dunes under old saves, and the light of the night in clouds (2026-12-23)

- **Water.** The engine knows a sea as a surface that holds a craft up at the lowest of its points. That stays. A craft in the water is given one single point, on its own waterline, straight below or above its centre of mass,
  so the hull sinks in by its draught and the seat is as exact as on land (1e-8 m). The point is saved with the craft like any other. Risen clear of the water by 2 cm, it gets its feet back.
- **The waterline** is where the water pushed aside weighs as much as the craft: tanks, cabins and boosters are cut into slices of seven cells each, and forty halvings find the level. Density 1,025 kg/m³ on every world.
  Engines, trusses and broken parts let the water in and count a tenth to a fifth of their size, a cabin 1.9 times, for its air bags. Our parts are heavier than real ones: **what could not swim is held up all the same**, with a fifth of it out of the water. Nobody sinks.
- **Rolling.** The push of the water acts at the middle of what is under it, with 60 % of extra inertia for the water that swings along and a time constant of 1.8 s. The weight of a cabin counts from below its middle,
  as its machinery lies in the floor. A nudge of 0.03 rad/s, always the same way, brings down what only stands by luck. At rest below 0.004 rad/s, after 4 s at the earliest and 40 s at the latest; from then on nothing moves, and time may run. There are no waves in the simulation.
- **Shallows.** A hull does not go below the bottom under its middle, but it does not run aground with one end either.
- **Ice.** Where the picture shows a frozen sea (`freezesBelow` under the `climate`), a craft stands as on land. Picture and simulation ask the same function, `Climate.Warmth`; the ragged edge of the ice, a few degrees wide, is only painted.
- **New dunes.** The dune fields of Rust, Murk and Terra got the recipe with natural outlines (§92), and Terra's lie in its dry north. Measured at three million points a world, the ground moves by up to 55 m on Rust, 68 m on Terra and 127 m on Murk,
  on 57, 5 and 26 % of their surface; land and sea change places on 0.03 % of Terra and 0.12 % of Murk. Launch sites do not move by a bit, and of the named places only the Tangle on Rust (28 m) and the Hook on Terra (0.6 m) do.
  **A save carries its ground with it.** On loading, a world whose saved ground is today's in everything but the dunes gets the new ones. What stands there is seated anew and turned with the slope under it, then settles by the usual rules.
  The save keeps its old ground, and is asked again next time, if somebody flies lower than 5 km over it, or if anybody would fall over, lean more than 20° or change between land and water. The tests use saves written by the game before the change.
- **Night in the clouds.** Clouds are reckoned in sunlight and multiplied by it at the end. Moonlight and starlight went in without being divided by it first, and came out eight times too bright. By day it was little: the clouds over the pad are now darker by at most 7 of 255.

## §94 — At rest on something that is not the ground (2026-12-23)

- **A craft that lies on another one is LANDED where it is**, not set down on the terrain below it (`SimulationModeController.SettleOn`). Its place is body-fixed like
  any other landed one, so it is the same number after any warp. It falls again, in PHYSICS, on the tick on which something it lies on takes off, is removed, is turned, or moves by
  more than 1 mm; reseating on unchanged ground moves a craft by 1e-10 m. When a crater lowers the ground, it goes down by exactly as much as what is below it.
- **When it lies still is a rule of the game.** Hulls that touch are pushed apart once a tick, so a craft at rest keeps moving at the scale of what gravity
  gives it in one tick: 0.0008 m/s on Terra. Slower than 0.05 m/s and 0.02 rad/s is slow. That says little on a small world, where one that is tipping over is slow too, so
  lying still means at most 0.1 s of the local pull in speed and 0.04 s/m times the pull in turning, for 100 ticks. If the centre of mass is beside all contacts
  it takes 500 ticks. One that is slow for 3,000 ticks rests in any case, as on the ground.
- **Hulls that touch are solved together.** Each contact keeps the sum of what it has pushed, and in 12 rounds each corrects that sum up or down as the others take over
  (never below zero, friction never above its share). Contacts up to 1 cm apart are in it as well, allowed to close by just that gap within the tick. Before, only
  touching corners counted and none could take a push back: a capsule with a flat shield rocked on a flat roof from edge to edge for ever.
- **Wheels let go of a craft that leans on another one**, unless somebody has a hand on the stick or an engine runs. Holding its attitude it stood on an edge for ever.
- **Measured** with 320 craft dropped on others, up to 3 m off centre and up to 69° tilted, on Luna, Rust, Terra and Pebble: all came to rest, on average after 2 to 5 s (Pebble 25 to 30 s),
  the last one after 60 s. Of 160 capsules on a flat cabin 81 stayed on top; of 160 landers on a lander none did, they slide off its round shoulders.
- **In water** (§93) each hull floats on its own waterline and knows nothing of the others, so two that surface in the same place would lie in each other: by up to 1.2 m, measured. One that
  has not settled gives way at 1.5 m/s in the direction in which the axes of the two hulls are nearest, and does not settle before they are clear or its 40 s are over. If the axes cross, one goes one way and
  the other the other. Resting on a hull that swims is as above, once that hull has settled. It does not sink deeper under the load. Of 76 capsules dropped on hulls and on their own stage in the sea, all settled, none overlapped, and saves came back the same.
- **On new ground** under an old save (§93), craft on the ground are seated first and turned with it; what lies on them keeps its place on their hull, to the last bit of a rotation, and is let down with them. If that
  would make somebody fall over, or a craft lies across several hulls that moved differently, the old ground stays; spent stages simply fall.
- **The green ring** needs a level place that is dry in the middle and at six points 15 m around it, and not a frozen sea.

## §95 — Looking for the tick at which something begins (2026-12-23)

- **Back in strides that double.** `TrajectoryPredictor` finds an entry roughly and then steps back to its first tick. It did so by 256 ticks at a time. The rough hit can be late by a good part of the time a craft takes through
  the sphere, and the reach of a pair of suns is weeks wide: 347,667 looks for a hint 90 million ticks late, each of them Kepler's equation twice, some hundred times for one trip. A plan for a craft from outside did not come back within minutes.
  The strides now double (`TickSearch`), so a hint of any age costs fewer than 100 looks, and a plan from outside takes some 25 ms. The answer is the same tick as before; only where the first tick of all is already inside, it is 0 and no longer 1.
- **A path from outside** (`OpenPath`) is written down as place and velocity at a distance, from the direction and speed it had between the stars. Its speed, lowest point and direction come out right to 1e-9.

## §96 — A career in two systems: two clocks (2026-12-23)

- **No clock runs across the gap.** A ship that leaves for the Kitchen is under way for three million years, 2.9e13 s. A double resolves 4 ms there, and at 7 km/s a craft would shake by nearly thirty metres. So the other system keeps
  its own clock (`CareerPlace`), which goes by its own epoch, and the years between are a number in a text. The time at home does not move while somebody flies there, and theirs does not while somebody flies at home.
- **The first world of a place begins on the day of arrival.** Its worlds are on rails, so their places follow from the time alone and the clock is simply set. They are, bit for bit, where they would be if time had run.
- **What crosses is the craft and nothing else:** its entry in the save, with a new parent and a new path from `OpenPath`. Mass, fuel and parts are the same to the bit. A path of 1.1e11 m comes back from its elements to 1e-9.
- **Saves.** A career that never left home is written as before, byte for byte, and an older game reads it. One that has is format 2 (4 on the outside), which an older game turns away with a word about a newer version. `CampaignPlacesTests` hold twelve
  careers from before the change to that: every act, all three endings, clumsy ones, on the pad and in flight. Beforehand the same twelve and two more were played on for 120 days with the old and the new game, with a launch and three craft taken up again; the 132 states were identical.
- **A path that closes on paper.** Far out in a wide sphere of influence a slow craft has e < 1 and its highest point outside the sphere. It goes past and does not come down. Ending the flight there used to count it as falling, and lost; now it counts as on its way, like one with e ≥ 1.

## §97 — Waves (2026-12-23)

- **The simulation has no waves.** For it a sea is flat and a craft at rest in it does not move. `SeaSwell` belongs to the picture: hull and water ask the same object, and the hull is drawn beside its place by what the water does there (`SeaRide`).
  Nothing goes back. A test flies the same flight twice, once drawn and once not, and compares the saves.
- **A phase is worked out, never added up.** Each of the 192 waves has its phase from the time in doubles, `ω t + φ₀` modulo a turn, so there is nothing to start over. After 100 years `ω t` of the shortest wave is about 7e10 rad and is known to 2e-5.
- **A place is exact however far from the middle.** The waves come in four squares that repeat, with sides of 4096 m divided by 13, 61, 293 and 1361 (315, 67, 14 and 3 m). A wave fits into its square a whole number of times. The card is told where the point below the camera
  lies in each square, worked out in doubles, and adds only metres from there. A float is then good to a fraction of a millimetre. Added up in single precision as the card does it, the water is within 1 mm of what the hull is told.
- **Squares are counted modulo 13.** From further off the same square is laid over itself, turned by the angle of the triangle 5, 12, 13, so that its repeats do not show. Both meet again after 13 squares and no sooner, so positions are kept modulo 13 sides and not one; with one the turned half would jump whenever the camera crossed a side.
- **Laid out on a cube.** East and north of the squares are the axes of the side of a cube the place is on. Where two sides meet, the two seas are blended over 500 m. The surface has no step there, but its waves are lower by up to 30 %.
- **What a pixel cannot show becomes roughness.** The mean square slope that each halving of the texture loses is known for every group and goes into the width of the glitter. That is why the sea keeps one look from 2 m to orbit.
- **Steps of the picture.** Waves stand up fully below 500 m and lie down until 2,200 m; the mesh around the camera ends at 2,600 m of height, where it is flat anyway. Its corners are raised by the sagitta of their edges, `l² / 8R`, or the sea floor would show through along the horizon.
- **When waves lie down.** With time warp (none left at 50×), where the water is shallower than they are high, and towards ice. A wave that turns by more than about a radian from one picture to the next is left out, as it would only flicker.
- **Hulls that touch move as one body.** Closer than 0.4 m they share one motion, beyond 3.5 m each has its own. Three pieces of a rocket side by side, moved by up to 0.7 m, do not get deeper into each other than the simulation has them; without it they did by 0.2 m.

## §98 — A pass that is meant for something (2026-12-23)

- **One search for being turned and for being caught.** A craft leaves a world as fast as it came, against that world, and only in another direction. So of all the speeds with which it could leave the Sun towards a star, only the one that
  fits is left (`Swing.Throw`: 24 steps of speed, then 50 halvings), and that gives the turn, the side and the height. For a craft that wants to be kept (`Hold`) 36 sides and five heights are tried, and the best one is refined until a step is a thousandth.
- **The answer is flown and corrected.** The turn at a point leaves out what the Sun does meanwhile. So the push is predicted through the real handover, and what is missing at the far end is added to what is asked for, until the way out is right to 2e-4 rad (0.01°) or
  the lowest point to 2 km. Twelve rounds at most; three or four are usual.
- **Good enough is not the same as possible.** What counts for having left is 2 to 5 km/s and one degree. The planner calls a pass good only within 0.3° and with 60 m/s in hand at both ends, so that it does not leave a craft at the edge.
- **Kept, but where?** A pass that keeps the craft can still leave it on an orbit from which nothing is near. `Swing.Miss` counts how far that orbit stays from the way of the next world, in m/s. Up to 1,200 worse than the best counts as good; that came to 268 instead of
  214 m/s in one case and would allow about 500. The pass at 9,000 km above Tureen instead of 720 counted 3,841 and cost 1,882 m/s afterwards.
- **The same every time.** All of it is a function of the copied flight. There is no clock in it, no thread order and no chance, and the year of arrival (`Welcome.Find`) is a function of speed and direction. `SwingTests` ask twice and compare to the last bit.
  A plan to another star takes 70 to 100 ms off the main thread, a correction 5 to 15, the year of arrival 190 to 320.
- **Which year it is over there is chosen.** Nobody could say it to a year after three million. The first 120 years of Tureen's are looked through for one in which Elevenses is where the way from Tureen leads.
- **The bell comes down in the morning.** The height of a dive leaves its side open. At another star it goes round to where the pair in the middle stands as near as can be to 55° high (180 sides tried), which costs nothing so far out.
- **The other half comes 720 s later.** The ship is steered over the air and that much behind the bell, which is on the ground 395 to 440 s after its lowest point. It took 83 m/s, a day before.
