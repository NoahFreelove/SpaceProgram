# ARCHITECTURE-NOTES

One short entry per phase (contract: 5–15 lines) — what exists and the
decisions Noah most needs to understand when debugging later.

## Phase 0 — Skeleton & math foundation (2026-07-11)

Four src projects with reference-enforced boundaries (Engine.Sim references
only Engine.Core — headless-ness is structural, not policy), Demo.Phase0, and
two test projects (62 tests, both acceptance tests included).

The two decisions that matter:
1. **All double→float conversion is one file**: `Engine.Core/CameraRelative.cs`.
   It is also the only Core file referencing System.Numerics, so
   `grep float src/Engine.Core src/Engine.Sim` is the audit for Invariant 1/2.
2. **Time is integer ticks everywhere** (`SimClock`/`SimTime` in Core); seconds
   are derived per call, never stored. The loop's `FixedStepDriver` residual is
   render pacing only and cannot touch the timeline. Warp later = big
   `Advance(n)`, same code path the acceptance test already exercises.

Loop contract: `WindowLoop` (Silk.NET, owns wall clock) and `HeadlessLoop`
(ticks only, no FrameUpdate/Render) drive the same `IEngineApp`; sim state
diverging between them is by definition a determinism bug. Convention traps:
QuatD composes Hamilton-style (right-to-left) while Mat4d composes
left-to-right (row-vector) — use `CreateTRS` instead of hand-composing.
Toolchain: net10.0 / C# 13 (amendment noted in CLAUDE.md).

## Phase 1 — Renderer core (2026-07-11)

ForwardRenderer (the only renderer, deliberately concrete): BeginFrame(frame)
→ Draw(mesh, material, worldTransform) × N → EndFrame() → ImGui overlay.
Callers submit world-space doubles; ALL narrowing happens inside via
CameraRelative + RenderMath. Two shaders total (unlit, Lambert), one sun
light whose direction is computed per object from the sun's world position.

What to know when debugging:
1. Rendering happens in an offscreen FBO (RGBA8 + D32F) blitted to the window
   at EndFrame — Invariant 4's FP32 depth is impossible on default
   framebuffers. Reversed-Z state (clip control, GREATER, clear-to-0) is set
   once in the constructor and re-asserted each BeginFrame because ImGui
   mutates GL state.
2. The view matrix is rotation-only; the camera is always the render-space
   origin. If something jitters, suspect a stray world→float conversion
   outside CameraRelative — RenderMathTests §9 proxies should catch it first.
3. Meshes are unit-scale local geometry (unit sphere/cube) sized by
   WorldTransform.UniformScale at draw time; near-surface planet flight will
   eventually need more than float vertices (documented, deferred).
Demo.Phase1: O toggles the acceptance auto-orbit (5 m circle around either
cube); 1/2 teleport between the 1e8 and 1e11 cubes.

## Phase 2 — Kepler on rails (2026-07-11)

Engine.Sim exists (references Engine.Core only — grep for 'float' in it must
return nothing, verified). OrbitalElements (a,e,i,Ω,ω,M₀+epoch,μ) is the
rails representation; OrbitalMechanics.ToStateVectors/FromStateVectors are
the two conversion directions; KeplerSolver handles both regimes and throws
on non-convergence. CelestialBody/StarSystem load the hierarchy from JSON
(SI+radians, μ inherited from the parent — single source of truth); Vessel
is a point on rails whose Orbit deliberately has no public setter (Phase 4's
mode chokepoint becomes the only mutator).

The two decisions that matter:
1. Elements are IMMUTABLE and propagation is evaluation, not integration —
   that's why warp is trivially safe and acceptance (a) is structural.
2. The orbital math runs in textbook Z-up and crosses into our Y-up world at
   exactly one mapping (PRECISION.md §11). If a plane/direction ever looks
   mirrored, that mapping — not the physics — is the suspect.
Warp semantics: FixedTick advances the clock by warp-many ticks (integer),
queued in REVIEW-QUEUE.md since IEngineApp's Phase 0 doc said "exactly 1".
Demo.Phase2: , . / warp controls, V/body buttons to focus-follow, live
element readout is FromStateVectors dogfooding every frame.

## Phase 3 — Orbit visualization & map view (2026-07-11)

OrbitSampler (Engine.Sim) samples orbits uniform-in-E as parent-relative
points, cached once per orbit since rails elements never change; only the
parent's absolute position is added per frame. ForwardRenderer grew
DrawPolyline (world doubles in, camera-relative conversion inside, depth
test-not-write) and TryProjectToScreen (valid BeginFrame→next BeginFrame,
including the ImGui pass where labels/Ap/Pe markers draw). MapCamera
(Engine.Platform) orbits a per-frame FocusPoint, zoom 10 m ↔ 1e13 m.

Debug pointers: if an orbit line wobbles at zoom extremes, the culprit
hierarchy is (1) a stray world→single-precision conversion outside
CameraRelative, (2) sagitta budget §14, in that order. If labels mirror to
the opposite side of the screen, TryProjectToNdc's w-guard broke. The
e=0.95 acceptance orbit is Demo.Phase3's "Eccentra"; Tab cycles focus.

UAT-1 addendum (2026-07-12): the cached loop alone leaves the focused
object up to a·ΔE²/8 off its line at close zoom (612 m at the acceptance
periapsis). SamplePositionsWithLocalArc splices a per-frame dense arc
through the object's exact anomaly; Demo.Phase3 engages it for the focused
orbit past a quarter-pixel sagitta budget (PRECISION.md §21). If a focused
object ever floats off its line again, check the engage threshold in
QuarterPixelSagittaBudget before suspecting the sampler.

UAT-2/3 addendum (2026-07-12): two coordinate spaces exist on scaled
displays — ImGui works in WINDOW units, the renderer in FRAMEBUFFER
pixels (1.5× apart on the measured desktop). Anything placed on an ImGui
draw list from a projection must go through
ImGuiOverlay.FramebufferToOverlay; ImGuiOverlay.BeginFrame also overrides
ImGui's DisplayFramebufferScale each frame because Silk's controller
integer-divides it (scissor bug — content above a Y vanishes). If overlay
text ever clips or labels drift again, check display scaling first.

## Phase 4 — Physics mode & mode transitions (2026-07-11)

SimulationModeController IS Invariant 7: mode switches, SOI handoffs, orbit
replacement (SetRailsOrbit), physics integration, and the warp clamp all
live in it; Vessel's mutators are internal so the compiler enforces the
chokepoint against game code. Per fixed step the app calls
controller.Advance(requestedWarp) — clock advance, RK4 substeps (one per
warp multiple, ≤4x in physics), then SOI checks for every vessel.

The decisions that matter:
1. Physics state is parent-relative doubles; "floating-origin rebasing" IS
   SOI reparenting in this architecture (PRECISION.md §16 makes the case —
   queued for Noah's ratification since the contract names it explicitly).
2. RK4 command inputs (thrust vector) are frozen per tick — determinism
   over micro-accuracy; prograde-following burns update at tick boundaries.
3. SOI detection is tick-granular; Phase 5 owns exact-tick events.
Demo.Phase4: P toggles modes, F burns prograde, L sets a computed
Luna-intercept transfer, warp through SOI entry flips the readout to Luna.

## Phase 5 — Game-facing sim infrastructure (2026-07-11)

SimEventScheduler (exact-tick, priority queue, lazy cancel) is owned by the
mode controller; Advance now splits clock jumps at event ticks so warp can
never skip one. Rails SOI transitions became scheduled events predicted by
TrajectoryPredictor (analytic exits, scan+bisect entries) — the Phase 4
per-chunk check remains as a physics-mode path and safety net. ManeuverNode
(t, Δv in PNR) executes through the chokepoint at its exact tick;
ManeuverPlanner predicts with the identical math. SaveGame round-trips the
whole world byte-identically (§19).

Debug pointers: if an event seems to fire late, check whether something
scheduled it mid-Advance at a past tick (Schedule throws for past — look
for the ArgumentOutOfRange). If save files differ after load, diff them —
the first differing byte names the non-determinism. The scheduler's
PendingCount includes lazily-cancelled entries until they drain past the
queue head; NextEventTime does not.

## Phase 7 — Atmospheres, body rotation & landing (2026-07-12)

Approved scope with design delegated (docs/PROPOSAL-ATMOSPHERES-LANDING.md
is the design record). What exists: per-body exponential AtmosphereModel
and analytic BodyRotation (both optional JSON config), drag in the RK4
against co-rotating air (integration stays inertial — no fictitious
forces), stateless q/heat-proxy readouts (AtmospherePhysics), and a third
chokepoint mode LANDED (body-fixed point riding the spin, analytic at any
warp, exact through save schema v2).

The two decisions to understand:
1. Rails is forbidden inside an atmosphere. The predictor solves the
   analytic inbound crossing and the controller force-switches to PHYSICS
   at that exact tick — which meant Advance had to re-clamp warp after
   events fire mid-call and now returns ticks actually advanced. Callers
   that assumed "return == applied warp" should read it as "ticks moved".
2. The engine is policy-free about landing: every touchdown becomes
   LANDED with the air-relative impact speed recorded and a Touchdown
   event raised. Destruction, max-landing-speed, heat limits — all game
   rules on top of the reported physics.

Debug pointers: a vessel mysteriously in PHYSICS after warp = its orbit
dipped below AtmosphereTopRadius (check the scheduler for "Atmosphere
entry"). A landed vessel drifting = the parent's rotation config changed
(body-fixed position is only meaningful under the rotation it was stored
with). Reentry heating readouts are pure functions — call
AtmospherePhysics with the vessel's own state, never cache.

## Phase 6 — Irritation-driven QoL, round 1 (2026-07-13)

Scoped by delegation to the two logged irritations: 4× MSAA on the
offscreen FBO (Noah's aliasing observation — EndFrame's blit doubles as
the resolve, Invariant 4 untouched, PRECISION §26) and hyperbolic local
arcs (PRECISION §27 — flyby legs now pass through the vessel at any
zoom; Demo.Phase4 wires the quarter-pixel splice in both regimes).
Deferred without Noah: input command queue, Span-reuse overload, glTF/
textures/audio/rebinding, the 4× physics-warp-cap question, and
terrain/LOD. Debug pointer: if lines look aliased again, check
GL_MAX_SAMPLES on the machine (the clamp may have landed at 1); if a
flyby leg misses the vessel at close zoom, the splice's maxRadius must
be THE value the cached strip was sampled with.

## Phase 8 — Vessel lifecycle & mass properties (2026-07-13)

Noah ratified all four proposal rulings directly (approve / peaks in /
policy-free mass / momentum split). What exists: three new chokepoint
operations on SimulationModeController — Separate (PHYSICS-only,
momentum-conserving split that spawns a registered debris vessel),
SetMassProperties (mass + optional vₑ, policy-free: increases allowed
for future refuel), Remove (the inverse of Register; what a burning-up
rule calls) — plus per-substep peak q / heat-flux readouts on Vessel
and save schema v3 carrying them (v2 rejected, no migration).

The two decisions to understand:
1. Removal does NOT cancel the vessel's maneuver events — they fire as
   no-ops via a NEW registration guard in ExecuteManeuver. The mode
   check alone was proven insufficient (a rails-mode removed vessel
   would burn and re-arm a zombie event); the guard is red-checked.
2. Peaks are a discrete max over RK4 substeps (§29): engine-tracked so
   4x warp cannot miss a between-frame maximum; frozen on mode exit
   for post-mortem reads (Demo.Phase8 reads a Removed booster's peaks).

Debug pointers: warp stuck at 4x = some debris vessel is still in
PHYSICS (Remove it or let it land); a maneuver handle Fired but nothing
happened = the vessel was removed (or on physics) at the burn tick —
by design. Demo profile numbers live in TwoStageAscentScenarioTests.

## Phase 6 round 2 — physics warp cap 100x (2026-07-15)

Amends the ratified Phase 4 decision "physics warp = 4x" (flagged in
REVIEW-QUEUE; picked up under the standing delegation after Phase 8
made it an irritation — a reentering booster clamps GLOBAL warp).
MaxPhysicsWarpFactor is now 100, a TimeWarp ladder rung.

The two decisions to understand:
1. Raising the cap is accuracy-free by construction — warp multiplies
   substeps, never substep length — so the cap was only ever a CPU
   budget, now actually measured (§30: ~60 µs of the 20 ms frame,
   worst case, at full cap). The honest bound keeping it at 100x is
   command latching for POLLING autopilots: per-frame steering updates
   every warp·dt = 2 s of sim time at the cap (exact-tick control via
   the public scheduler works at any warp regardless).
2. Advance now splits integrating jumps into ≤ 4-tick chunks
   (PhysicsChunkTicks), so the per-chunk SOI safety net keeps the
   EXACT Phase-4 cadence at any warp — pinned bit-exactly across a
   live Luna handoff (Advance(100) ≡ 25×Advance(4)), red-checked.
   Rails-only advances stay one analytic jump. Consequence, honestly
   stated (§30): a depletion throw mid-call discards only the failing
   chunk — committed ticks stand; "throw ⇒ nothing happened" is
   single-chunk-only.

Debug pointer: the Phase 8 note "warp stuck at 4x" now reads "stuck at
100x" — same cause (a PHYSICS vessel somewhere), same remedies.

## Phase 9 — chunked LOD sphere (2026-07-16)

Approved from docs/PROPOSAL-TERRAIN-LOD.md (stage 1; terrain 9b parked).
What exists: LodSphereGeometry (pure cubed-sphere quadtree — selection,
patch build, error metric, hysteresis, budget/depth caps, horizon cull)
and LodSphereRenderer (mesh lifecycle + draw through the existing
ForwardRenderer). Demo.Phase9 is THE architecture test grounded: a 1 m
cube riding a SPINNING Terra-radius sphere at 5 m camera distance, at
1e8 and 1e11 m from origin. Phase 7/8 demos now draw Terra with it —
the 256×128 UV-sphere workaround and the ground ring are gone.

The two decisions to understand:
1. Patches store float OFFSETS from a double body-fixed origin, so
   float quantization shrinks with depth (§31) — the depth cap is a
   budget knob, not a precision limit. The body's spin enters the
   patch composition in doubles (the review of the proposal caught
   that omission before implementation).
2. Selection is engine-state but render-side: deterministic traversal
   with split/merge hysteresis (1.0/0.45 px), pinned headlessly. The
   renderer stays Sim-free — demos hand it the spin quaternion from
   BodyRotation.OrientationAt.

Debug pointers: patch seams visible = check skirt depth vs neighbor
LOD delta; patch count pegged at budget = zoom demands more than 640
patches (raise budget or accept coarser); cube floating again = the
spin quaternion passed to Draw disagrees with the one moving the cube.

## Phase 9b — terrain, sea level (2026-07-16)

The parked stage 2, started on Noah's round-2 PASS + "sea level and of
course topology". What exists: TerrainModel (deterministic fractal
noise, hard amplitude bound), CelestialBody.Terrain/SeaLevelAltitude +
public SurfaceRadiusAt (max of solid and water), touchdown/snap
against it (sphere-only bodies bit-identical via fast path), save v4,
LOD patches displaced by the same function with grid-difference
normals and amplitude-deepened skirts, and Demo.Phase9b — the Phase 7
flight over a 6 km-amplitude Terra with an ocean.

The two decisions to understand:
1. ONE function is the surface everywhere: rendering, touchdown, and
   the game's future pads/site logic all read SurfaceRadiusAt, so the
   drawn ground can never disagree with the physics ground (§33).
2. Splashdown is not a new mode — it is touchdown at the water radius.
   Water-vs-land is a game rule reading h(dir) vs seaLevel; the engine
   records nothing new on LANDED (addendum decision as proposed).

Debug pointers: vessel floats above/below drawn ground = someone gave
rendering a different height function than the body's (they must share
TerrainModel); terrain on an atmospheric body throwing at load = the
amplitude/sea-level-below-atmosphere-top validation doing its job.

## Phase 6 round 3 — analytic anti-aliased orbit lines (2026-07-16)

Scoped by Noah off the round-1 verdict ("msaa is better still not
perfect... the things the user will care about most are the lines").
What exists: DrawPolyline now renders each segment as an instanced
screen-facing quad with a smoothstep alpha edge (PRECISION §34);
LineSegmentPacker (new, pure, tested) packs camera-relative endpoint
pairs. Public API unchanged — every demo's orbit lines upgrade for
free. Gizmos and stats readouts were already smooth: they are ImGui
drawlist primitives, which anti-alias themselves; the GL polyline was
the last aliased element on screen.

The two decisions to understand:
1. Line smoothness no longer depends on MSAA. The quad's alpha ramp is
   computed analytically per fragment, so there is no sample-count
   ceiling; 4× MSAA stays only for mesh silhouettes (planet limbs).
2. Segments are clipped to w = ε in homogeneous space inside the
   vertex shader — screen-space expansion happens before hardware
   clipping, and at close zoom half the orbit loop is behind the
   camera. Delete that clamp and lines smear across the screen the
   moment the camera enters the ellipse.

## Phase 6 round 4 — glTF mesh loading (2026-07-20)

Scoped by Noah from the contract's Phase 6 candidate list. What exists:
GltfMeshLoader (Engine.Rendering, pure CPU, SharpGLTF.Toolkit 1.0.6) —
`Load(path)` → `LoadedModel` = parts (`MeshData` + flat `Material`) +
honest `Skipped` notes; Demo.Phase6 (sample rocket authored to .glb at
first run, or `-- <path>` loads any user model). No textures, no PBR:
baseColorFactor → Lambert, KHR_materials_unlit → Unlit, everything
else is dropped WITH a note. Numerics: PRECISION.md §35.

The two decisions to understand:
1. Loading is upload-free and headless: the loader only produces the
   Phase-1 `MeshData` CPU type, so every acceptance property is pinned
   in ordinary unit tests (fixtures authored in-test through SharpGLTF's
   writer — the repo carries no binary assets); GL enters only when a
   demo calls the existing CreateMesh.
2. Node transforms BAKE into vertices (composed in double, §35). A
   loaded model is static geometry in model-local space, placed per
   frame by one WorldTransform — same contract as every procedural
   mesh; glTF animation/skinning is explicitly out of engine scope.

Debug pointers: a part missing or oddly shaded on screen but present in
the pane's part list = winding (classic for single-sided user models;
check the pane's skipped notes and §35's mirror rule — note a thin
CLOSED part renders its far surface when inside-out, so the symptom
there is wrong shading, not a hole);
a model loading tiny/huge = the authoring tool exported non-meter units
(glTF says meters; the engine does no unit guessing).

## Phase 6 round 5 — image textures (2026-07-22)

What exists: `TextureData` (CPU RGBA8) + `TextureLoader`
(StbImageSharp decode: PNG/JPEG → RGBA8) + `Texture2D` (GL handle via
`ForwardRenderer.CreateTexture`, fixed sampling state) +
`Material.Albedo` (one optional diffuse map: texel × BaseColor ×
existing lighting; null = bit-identical to before) + `PngWriter` (the
tiny write inverse demos/tests author art with — DEMO-SIDE, a linked
source under demos/Demo.Common, not engine API). `GltfMeshLoader` now
decodes baseColorTexture into `LoadedMeshPart.BaseColorTexture`
(TEXCOORD_0; every other texture channel still drops with a note — no
PBR). LOD patches and UvSphere carry equirect UVs. Numerics: §36.

The two decisions to understand:
1. The engine UV convention is the glTF/image convention (v = 0 =
   image top), fixed this round because NO shader had ever sampled UVs
   — the loader stays a zero-conversion boundary and nothing rendered
   changed. UvSphere's never-sampled Phase 1 UV mapping was amended to
   match (flagged in the queue).
2. Per-planet textures ride system.json as demo-side "texture" fields
   the HEADLESS sim loader provably ignores (test-pinned): one source
   of truth, no schema version, no Sim↔Rendering coupling. Sample art
   generates at first run (repo stays asset-free); drop your own
   equirect PNG on any body's path to re-skin it.

Debug pointers: a texture upside down or mirrored = the source did not
follow §36 (v = 0 = top, u east-positive) — Demo.Phase9's graticule
(red = prime meridian, green = 90°E, cyan = equator) diagnoses this at
a glance; a texture that renders as one flat color = the mesh has no
UVs (the loader zero-fills and notes "UVs missing"); dark-looking art =
the no-gamma stance (§36), same as flat colors always were.

## Phase 6 round 6 — audio playback (2026-07-24)

What exists, all in Engine.Platform (it owns OS resources; Engine.Sim
cannot reference it, so the headless sim is untouched): `SoundData`
(16-bit PCM + `ToMono`) and `WavLoader` (hand-rolled RIFF: PCM u8/s16,
IEEE float32, WAVE_FORMAT_EXTENSIBLE; anything else refused by name);
`AudioSystem` (device lifetime, master gain, doppler/speed-of-sound
knobs, `CreateSound`/`CreateSource`/`SetListener`/`Update`); `Sound`;
`AudioSource` (world-double position/velocity, gain, pitch, looping,
per-source distance parameters in metres); `AudioScene` (the device-free
placement math). `WavWriter` joins `PngWriter` demo-side. Demo.Phase4
plays a throttle-driven rumble, beeps at the mode chokepoint and SOI
handoff, mutes at warp, and can park the listener for an audible
fly-away. Numerics: §37.

The two decisions to understand:
1. **The AL listener is pinned at the origin forever.** OpenAL is
   float-only, so audio hits Invariant 2's problem without touching the
   GPU (at 1e11 m the float ULP is ~8 km). Sources are placed through
   the same `CameraRelative.ToRenderPosition` the renderer uses, and
   velocities are relative for the same reason. Because placement
   depends on the listener, it happens once per frame in `Update()`,
   never in the setters.
2. **A missing audio device is not an error.** `AudioSystem.Create()`
   hands back a silent no-op system with a reason string, so game code
   needs no availability checks — and every unit test runs on that same
   silent path, meaning `dotnet test` never opens the machine's audio
   hardware.

Post-review (wf_185bdc54): `AudioSource.LastPlacement`/`LastVelocity`
expose what actually reached the device, `AudioSystem.ActiveAl` makes
every AL call disposal-safe (post-dispose calls used to segfault), and
`AudioDeviceTests` opens the machine's device — muted — to pin the three
bugs that cannot exist without one. That last part reverses this round's
own "the suite never opens hardware" decision; it is flagged in the
queue.

Debug pointers: silence with a device present = check `MasterGain`
(the demo mutes above 1x warp) and that `Update()` is being called each
frame — a source that never moves is a listener that never moved;
"a positional source needs a mono sound" = OpenAL spatializes mono only,
call `SoundData.ToMono()` before uploading; doppler doing nothing is the
DEFAULT (factor 0 — 343 m/s is degenerate at orbital speed, §37); a WAV
that loads elsewhere but not here = the refusal message names the
format tag or bit depth we do not accept.

## Phase 6 round 7 — automatic mode switching (2026-07-25)

What exists: `CelestialBody.PhysicsAltitude` (JSON `physicsAltitude`, else
the atmosphere top, else 2% of the radius) with `PhysicsEntryRadius` /
`PhysicsExitRadius` straddling it; `TrajectoryPredictor.NextRadiusCrossing`
(the generalized `NextAtmosphereEntry`, which now delegates);
`SimulationModeController.AutoModeSwitching` (default true) driving two
triggers — an exact-tick forced entry when a rails orbit crosses the
threshold, and an immediate entry when a rails vessel is commanded to
thrust — plus the return trip when a managed vessel is clear and coasting;
`Vessel.ModeIsEngineManaged`, saved (schema v5). Demo.Phase4: hold F from
rails and it flies; release and warp is available again. Numerics: §38.

The two decisions to understand:
1. **Mode authority.** An explicit `SwitchToPhysics` means the CALLER owns
   the mode and the engine will not take it back; engine-initiated entries
   stay engine-managed and return on their own. Without this the first
   draft yanked every coasting vessel onto rails and broke six existing
   tests — with it, all 155 passed unchanged.
2. **Thrust implies physics.** The altitude rule alone would still leave
   you pressing P to burn from a high orbit. Commanding thrust on rails is
   asking for something rails cannot do, so the controller switches at that
   tick — and hands the vessel back when the burn ends.

Debug pointers: warp stuck at 100× = some vessel is inside its parent's
physics altitude (the overlay in Demo.Phase4 prints the threshold and the
current altitude); "below X's physics altitude" on `SwitchToRails` = the
policy would undo it, set `AutoModeSwitching = false` to override; a
vessel that will not return to rails by itself = it reads "manual" in the
demo overlay, i.e. someone called `SwitchToPhysics` (press P again); a
save from before this round = v4, rejected without migration.

## Phase 10 — attitude dynamics & multi-part mass properties (2026-07-25)

Vessels rotate. `InertiaTensor` and `MassProperties` (Engine.Core) let the
game compose a part tree into ONE aggregate — mass, body-fixed centre of mass,
tensor about that centre — and hand it over; the engine never learns what a
part is. `Thruster` is a body-fixed (point, direction, newtons, vₑ, throttle),
so where you mount an engine now decides how the craft flies. Euler's equations
and quaternion kinematics ride the EXISTING RK4, so one integrator advances the
whole state and determinism is unchanged.

Two things to understand:

**A null inertia tensor means attitude is not simulated.** That is what makes
"no behaviour change for pre-Phase-10 vessels" structural rather than a test
result — a point-mass vessel never enters the rotational branch, reports the
identity pose in every mode, and cannot be given an attitude by any path. The
rule lives in one private method, `Vessel.Admissible`, that every write path
routes through — separation from a spinning source, save files, and mass-property
changes all obey it. *(Amended after the adversarial review: it used to be
enforced in `EnterPhysics` alone, and `SetRigidPropertiesInternal` kept the pose
while zeroing only the spin. The save file could see that disagreement, so
`save→load→save` was not byte-identical for a vessel whose tensor had been
cleared. PRECISION §40.)* The Phase 4/7 integrator overloads forward into
the shared core and are pinned to the BIT by `LegacyIntegratorGoldenTests`,
whose constants were captured before the file was touched — a self-comparison
would have proved nothing.

**`PhysicsPosition` is the CENTRE OF MASS.** Always was; for a point mass they
coincide, which is why nothing moved. But with a centre-of-mass offset the
body-frame origin — and the mesh — sits at `PhysicsPosition − q·CenterOfMass`,
and placing it is the game's job. Changing the offset moves the model relative
to the trajectory, never the trajectory relative to the world.

Per-mode attitude, all through the Invariant-7 chokepoint: PHYSICS integrates
it, RAILS freezes the pose and preserves ω as a value, LANDED co-rotates
analytically with the parent (bit-exact at 1e6× warp) and takeoff inherits the
parent's ω, the way position already inherits ω × r. Save schema v6.

### Phase 10 addendum — after the adversarial review (2026-07-26)

Nine confirmed findings, seven distinct defects, all closed. Two are worth
carrying forward as understanding rather than as changelog:

**A green suite can be asserting nothing.** Four of the seven defects were
*missing pins* — the implementation was already right and did not change. The
failure mode was always the same shape: a test whose scenario is symmetric under
the very mutation it is supposed to catch. `Rotated` was only ever tested with
principal-axis rotations, where R·I·Rᵀ and Rᵀ·I·R differ solely in a sign no
assertion looked at. The zero-torque test mounted the thruster on the centre of
mass but thrusted *along the mount vector*, so the torque was zero about the body
origin too. Every centre-of-pressure test used `com = 0`, making `cop − com` a
no-op. The lesson is mechanical, not moral: when a test's setup contains a
coincidence (an axis-aligned rotation, a zero offset, a parallel vector), the
coincidence is usually load-bearing, and the mutation that hides behind it is the
one worth writing.

**`SetAttitude` on a landed vessel is the interesting API case.** It wrote the
PHYSICS-side fields, which the LANDED read path never consults — so it succeeded,
returned, and changed nothing observable. A refusal would have been honest; a
silent no-op was not. It now converts the requested pose into the body-fixed
frame at the current tick, exactly as touchdown does, so a craft repointed on the
pad keeps turning with the ground and stays exact under warp. The general rule
this instances: when a type has per-mode storage, every writer owes the same
per-mode conversion the reader performs, or it is writing to a field nobody reads.

## Phase 11 — System authoring (2026-08-02)

Hand-authored systems get real feedback before they load. `StarSystemValidator`
(internal, Engine.Sim) walks the deserialized DTO tree BEFORE any `CelestialBody`
is constructed, aggregating every issue in one pass over the whole file; the
constructor checks are untouched and stay belt-and-braces for direct
construction. Sixteen error rules plus three warnings, each a stable
kebab-case `Rule` id — tests and tooling may match on them, so the id is API
even though the validator type is not. `LoadFromJson` now refuses an
error-laden file, throwing `InvalidDataException` with the aggregated report
text (ratified behavior change to a completed-phase API); `StarSystem.Validate`
exposes the full report, warnings included, for callers that want to inspect
rather than throw. Display fields (`tint`, `texture`) and the flight-side
`FlightOrbitContext` local-visibility rule are Demo.Common, file-linked
sources deliberately outside the engine.

Two things to understand: **cascade suppression** — a graph rule whose inputs
are already reported invalid is skipped for that body, so one mistake produces
one report line, not an avalanche of derived nonsense; and the
**single-SOI-implementation guarantee** — `LaplaceSoiRadius` left the
`CelestialBody` constructor for one `internal static` that the constructor and
the validator both call, so the two can never drift because there is only one
formula. PRECISION §41.

## Phase 12 — Physical atmospheres (2026-08-02)

Composition becomes physically load-bearing. Authors may write either the
Phase 7 legacy form (`seaLevelDensity`/`scaleHeight`, unchanged, valid
forever) or a new physical form (`surfacePressure`, `temperature`,
`species`) in the same `atmosphere` block — never both. `AtmosphereModel`
itself did not change at all (Invariant 9): the loader resolves the same
four stored fields from either form, but not the same way — the legacy
form copies them verbatim; only the physical form derives them, through
one internal static, `AtmosphereDerivation.DeriveExponentialProfile`
(ideal gas law, isothermal), the `LaplaceSoiRadius` pattern applied a
second time so drag, heating, the mode controller, and saves never learn
which form authored a body. The phase's one public addition is
`AtmosphereSpecies` plus a nullable
`CelestialBody.AtmosphereSpecies` list, exposed for the game to read
(display, future resource use) but not consumed by the engine past load
time — and not serialized into saves, since species are system-definition
data, not sim state (ratified decision 11). `StarSystemValidator` gains
four rules on top of Phase 11's machinery: `atmosphere-form-conflict`,
`species-invalid`, `species-sum`, `atmosphere-physical-invalid`, plus a
derived-values flow-through that reuses the existing `atmosphere-invalid`
bounds check rather than adding a fifth rule.

The thing to understand: everything downstream of the loader is
form-blind. `AtmosphereDerivation` is the only code that ever sees
`surfacePressure`/`temperature`/`species`; once it returns
`(SeaLevelDensity, ScaleHeight)`, that body is indistinguishable from one
authored the legacy way, to the bit. PRECISION §42.

## Phase 13a — Mutable bodies, craters, impacts (2026-08-03)

Bodies stop being immutable after construction. `BodyStateController` is
Invariant 7's SECOND chokepoint, mirroring `SimulationModeController`'s
role for vessels: `CelestialBody.SetGravitationalParameterInternal` /
`SetOrbitInternal` / `SetAtmosphereInternal` / `AddCraterInternal` are all
`internal`, reachable only through this one class. The call direction
between the two chokepoints is one-way and enforced by convention, not the
compiler — `BodyStateController` may call `SimulationModeController`
(`SetMass`'s μ cascade re-derives rails vessels and re-predicts through
it), the reverse must never happen — the same no-cycles discipline
Invariant 7 already asked of everything else. `Generation` is a monotonic
counter bumped by every successful mutation and nothing else; it exists so
a cache (an orbit-line renderer, a demo readout, an LOD patch buffer) can
answer "did anything change" by comparing one integer instead of diffing
full body state, and it is saved and restored verbatim rather than
recomputed, because recomputing it from loaded state would defeat the
"did anything change ACROSS A LOAD" question it is asked to answer.

Craters are height terms, not a second surface: `CraterProfile.Evaluate`
composes onto the same `SurfaceRadiusAt` the physics ground and the drawn
LOD terrain both already read, so there is exactly one surface function to
keep in sync, the same discipline Phase 9b's terrain established. Two
consequences the adversarial review had to add. First, a crater moves the
ground out from under anything ALREADY standing on it, so
`AddCrater` calls the new
`SimulationModeController.ReseatLandedVessels` (Invariant 9 additive, the
second such addition on that class after `RepredictForBodyChange`) before
bumping `Generation`. Second, "the drawn ground IS the physics ground" is
a claim across the Sim/Rendering boundary and cannot be tested from either
side alone: `Engine.Sim.Tests` therefore carries a TEST-ONLY
`ProjectReference` to `Engine.Rendering` so
`CraterRenderPhysicsAgreementTests` can drive the real `BuildPatch` from
the real `SurfaceRadiusAt`. `src/Engine.Sim` still references only
`Engine.Core` — the headless invariant constrains the production assembly,
not its test project. Deferred
to 13b, restated so the boundary stays auditable: transactions
(`BeginTransaction`/`Commit`), orphaning, debris, body reparenting (a
sibling sitting inside a grown sphere is overlap, not membership, until
13b makes reparenting real), and every `BodyStateController` event
including `BodyImpact` — 13a's impact reporting rides the vessel
chokepoint's existing `Touchdown` event instead, since in 13a an impactor
is just a heavy `Vessel`. PRECISION §43–§45.

## Phase 13b — Transactions, disruption, debris (2026-08-05)

What exists: `BodyTransaction`/`BodyStateController.Commit` (Invariant 7's
second chokepoint extended to structural change — add/remove/reparent/
debris-spawn exist only inside a transaction, validated against a staged
result tree before the first mutator runs, so a refused commit leaves the
system bit-identical); `DisruptionPlanner` (mass- and angular-momentum-
conserving ring/ejecta planning); the debris data model (`DebrisField`/
`DebrisParticle`, rails↔physics bubble promotion, a swept narrowphase, and
linear+angular impulse on hit); vessel orphaning; the debris band warp
rule; and save v8. PRECISION §46–§48.

Two decisions worth understanding:

1. **The B7 authority split, as built.** Spec §0.2 named
   `BodyStateController` the sole mutator of debris state, but §9.4–9.5
   need per-substep integration and hit consumption inside
   `SimulationModeController.StepBy`'s own substep loop — a cadence only
   SMC has. The `Vessel` precedent resolved it: BSC stays the sole
   PUBLIC and structural authority (spawn, culling, field lifecycle,
   save/restore); SMC gets `internal`-only mutators on
   `DebrisParticle`/`DebrisField` for per-step integration, promotion/
   demotion, ablation, and hit consumption — the same split `Vessel`'s
   own internal mutators have had since Phase 4. SMC never calls BSC's
   public surface; the one-way rule (BSC → SMC) holds exactly as before,
   with `AttachDebrisSource` and the crater-sink delegate as the two new
   seams crossing it in the permitted direction.
2. **Widen-only bands are a permanent, demonstrated gameplay cost, not a
   bug.** Every debris band (`DebrisField.MinRadius`/`MaxRadius`/
   `MaxInclination`/`MaxParticleRadiusInternal`) only ever grows once a
   particle's orbit is rewritten in place — narrowing would risk
   silently dropping a real collision candidate or letting a warp clamp
   fail to engage. The consequence is real: Demo.Phase13b showed a
   meteor shower's ejecta widening a field's band to cover Terra's whole
   SOI, permanently clamping warp to 100x for every Terra-orbiting rails
   vessel afterward. Correct behavior of a sound safety filter — but a
   standing cost worth weighing before any future "shrink the band"
   request.

Debug pointers: a vessel silently stranded or captured after a commit
that changed no mass = check `ValidateVesselMembershipAgainstResult` is
still wired into `Commit` (a `SetState`-only or a two-body mass-change
commit can move a sphere without tripping the per-capture eight checks);
a debris field's warp clamp that never releases = the band widened
permanently at some past demotion or μ-cascade and is doing its job, not
stuck; a reloaded save that flies its debris differently from the live
session = a `RepredictDebrisEntries`/`RepredictDebrisBands` call site is
missing on whichever mutation moved the boundary (μ, atmosphere, crater,
or the load path itself).

## Phase 13b follow-up — measured work and visual quality (2026-09-30)

The real Phase13b demo now has headless replay, sequential performance
captures, delayed OpenGL timer queries, and snapshot modes. Capture work
counts are diagnostic only; no wall-clock or render setting enters Sim.
Broadphase reach/candidate scratch lists are reused within the controller;
three fixed-input scenario replays stayed byte-identical after the change.
`RebuildDebrisBands` is explicit maintenance through BodyStateController:
only entirely rails fields can tighten, and crossings are re-predicted
before returning. This amends the earlier *permanent* widen-only policy;
ordinary mutation still widens, and fields with integrated particles wait.
Phase13b low quality uses a 2/3-size scene target with single-sample D32F;
high quality uses native size and 4x MSAA. UI projection uses output pixels.
The existing three-argument renderer constructor retains its old defaults.
Countdown metadata lives in a demo-owned save extension; engine saves
remain v8. Cosmetic dust/flash/trails never influence collision state.
Phase13c currently has an external solver prototype and an interface
proposal (§23); its engine integration and Phase13d remain unimplemented.
# Phase 13c — bounded n-body encounters (2026-09-30)

The approved one-window API now bridges the adaptive double-precision
solver into BodyStateController and the existing simulation clock.
Participants integrate mutually; external rails attractors are prescribed.
Continuous contact pauses the window for an atomic game-owned transaction.
Vessels use full-field forces in their parent frame; affected debris stores
root-frame state. Shared RK gravity samples and reusable debris staging
keep the 2,048-particle case bounded without GPU physics. Save v9 preserves
the accepted interval and contact state, so partitioning and reload do not
select a new trajectory. The root cannot participate, concurrent windows
are deferred, and unpromoted contact refuses explicitly. Demo.Phase13c
shows a merger, surviving orbiter, persistent crater, and bounded dust.
Automated checks and visual captures exist; Noah's interactive acceptance
is still outstanding. Phase 13d follows its own concrete interface review.

Phase 13c visual acceptance follow-up: labelled Ranger explicitly as a
spacecraft and added original/current orbit overlays with displacement and
apsis readouts. A regression verifies real orbital perturbation and impactor
removal. Impact presentation now uses bounded analytic ejecta, embers,
streaks, a surface ring, and soft circular particle alpha; warp returns to
1× at contact so the effect is readable. Physics and save schema are unchanged.

Phase 13c visual tuning: billboard sizePixels is now measured against the
output viewport, so render-scale reduction does not enlarge particles.
A live-GL output regression verifies footprint and integrated brightness.
Presentation preferences independently control particle/impact, sun glare,
and lens-ghost intensity. Glare uses apparent star size; fixed-count overlay
ghosts use visible sun/impact sources. No engine API or save change.

Camera-glare follow-up: sun and impact halos are now screen overlays after
source visibility checks, so geometry does not clip optical scatter twice.
Angular disk overlap replaces the nine-point sun test (which incorrectly
returned zero for an exposed annulus). Multiple occultors approximate
independent coverage; terrain silhouettes remain outside this approximation.
Impact visibility uses body-sphere ray intersections, with an independent
brightness preference and deterministic 12-second envelope. Interpolated
vertex alpha gives smooth bounded halos without GPU readback, HDR, extra
simulation actors, or a post-processing pipeline.

Glare angle falloff now uses a smooth curve across the view, reaching zero
slightly beyond the screen edge. Impact glare also fades over the final
24 degrees toward the surface horizon. Other intervening bodies cover a
finite flash disk instead of switching a point source on/off. Direct-view
brightness and existing intensity controls are preserved; no temporal lag
or added simulation work is involved.

Phase13c physical impact debris: 64 seeded, localized outward trajectories
reuse the existing explicit-orbit DisruptionPlan payload and transactional
spawn path. Ejecta mu=2 is subtracted from the merged body and its root state
recoils to preserve combined centre of mass and linear momentum. Each rock
uses a density-derived radius, existing swept ship contact and surface removal;
there are no pairwise debris collisions. Always-on cyan markers and low-poly
meshes are separate from cosmetic budgets. Hit counts survive demo saves;
H stages a test intercept and the app pauses on contact without inventing a
damage policy. Post-impact advances use single ticks while debris remains,
avoiding chunk-dependent mode retry timing; broader debris warp changes are
not part of this demo follow-up. All changes use existing engine interfaces.


# Phase 13d — authored encounters (2026-09-30)

Approved event interfaces now connect fixed JSON definitions to the existing
body and vessel controllers. Trigger latches, dependency ordering, outcomes,
field identities and one active window survive save v10. Immediate effects
use one transaction; intruder/window startup preflights a cloned world and
publishes notifications after ownership is established. Removed targets skip;
refused resolutions remain failed for explicit game policy. Disk-to-moon
conversion atomically consumes the source field. Proximity uses bounded
interval search or settled vessel segments; work exhaustion is explicit.
Demo.Phase13d provides file reload, validation failure, staged interception,
Newtonian intruder escape burns, diagnostics and persistent craters. Authoring
reference: docs/EVENT-AUTHORING.md. Automated implementation and captures are
complete; Noah's interactive acceptance and full performance acceptance remain
open. Existing >50 ms frame spikes are retained in the performance evidence.


Phase13d controls follow-up (2026-10-01): `/` now resets requested warp before
advancing; the HUD shows actual tick progress and the current physics limit.
A held burn previously spent the ship's entire mass, triggering a depletion
exception and pausing at about 300 s. The demo now reserves 500 kg dry mass,
clips each burn advance to available whole fuel ticks, and cuts thrust before
exhaustion or on landing. Idle controls no longer normalize zero landed
velocity. Fuel uses existing saved mass; engine interfaces and warp safety
limits are unchanged. Tests drive actual controls through coast, burn,
interception/landing, and mid-burn reload.

# Performance cleanup — 2026-10-01

Preflight shares save DTO capture/restoration without serializing the whole world
to text; public APIs and save v10 stay stable. Atomic body commits now perform
one global vessel prediction pass. Demo terrain bounds use body identity and
ordered crater values, including eviction, to avoid unrelated invalidations.
Orbit clipping tracks parent SOI changes; translation scratch is reused.
Opt-in demo diagnostics record exact event ticks, cold startup, allocation,
transaction cost, invalid authoring reload and repeated graphical encounters.
All wall-clock measurement stays outside Engine.Sim. The full graphical baseline
and focused before/after evidence live under docs/performance/2026-10-01-*.
The validation capture exposed an uncaught InvalidDataException in demo reload;
the handler now preserves the world and displays diagnostics, with a regression
that resumes the same world. Full Release suite: 1,115 passed, three skipped.

# SOI prediction follow-up — 2026-10-01

Child-entry prediction rejects clearly disjoint radial shells for bounded rails
ellipses, with conservative rounding slack. Open conics, near-tangent shells and
promoted children retain scanning. A local immutable position evaluator reuses
the conic basis and shape without changing expression order or the sampling grid;
promoted children still query n-body states. No public API or persistence changes.
The 32-body/16-vessel transaction median falls from 1.33 s to 0.38 s across nine
commits per build, retaining identical saved worlds. It is still a frame hitch.
Fourteen new tests pin position bits, original scan results and rejection guards;
the full Release suite passes 1,129 tests, with three skipped generators.
Cold JSON source-generation experiments did not reliably improve latency and
were discarded. Remaining hitch and bulk-prediction work stays on the roadmap.

# First reload preparation — 2026-10-01

Demo.Phase13d prepares persistence before the first interactive tick by checking
an initial save/load round trip. The restored copy is discarded; the live world
is neither advanced nor replaced. This moves one-time work to startup instead
of making total CPU work disappear. Headless first reload work falls from
104–108 ms to 15–22 ms, with 129–143 ms of reported startup preparation.
The graphical harness separates reload timing, GC overlap and unattributed
frame time; new graphical validation remains blocked by display access here.
VSTest's local socket was also unavailable. An in-process xUnit runner reuses
the existing test packages: 1,130 passed, three skipped, using null audio output.
Engine interfaces, numerical code and save v10 are unchanged.

# Final bounded prediction work — 2026-10-01

SOI scans use the existing periapsis speed maxima to exclude samples that
cannot yet reach a child. Every original time-step addition remains; skipped
samples avoid only the two position evaluations. Restrict the proof to
well-conditioned rails ellipses and bounded phase summands; retain the old
scan for promoted bodies and extreme inputs. No public API or save changes.
The 32-body/16-vessel transaction median drops from 294.70 ms to 9.38 ms,
with matching saved worlds. Ten added cases compare the frozen original scan
and fallback domains; Release tests pass 1,140 with three skipped generators.
The final capture orchestrator runs scenes sequentially, records binary hashes
and retains failures. CPU reports explicitly exclude rendering. Conditional
GPU/parallel work is deferred on measured costs; final graphical hitch tracing,
visual acceptance and modest reference hardware remain acceptance work.

# Flight sandbox and initial parts catalog — 2026-10-02

Demo.Sandbox combines existing mode, landing, event and persistence APIs in one
flight/map application. Commands execute at fixed-tick boundaries; rendering
and map selection do not own simulation. Bad loads never replace the live world.
A game-owned 39-part catalog separates five attachment sizes from engine roles.
Preset stacks aggregate mass/fuel into one Vessel; attached modules have no
independent physics. Catalog-only separators/gear cannot enter runtime stacks.
Sandbox save v1 wraps engine save v10 and embeds active part definitions plus
flight controls. Catalog balance edits therefore apply only to new sessions.
Types remain internal; no completed engine API or engine save format changes.
Construction trees, mass tensors, resource flow and staging are the next slice;
current rendered modules are sized placeholders with assisted burn direction.
Headless launch/landing, fuel cutoff, saves and authored impacts are verified.
Graphical startup cannot reach Wayland here; Noah's visual acceptance is pending.

# Sandbox startup surface fix — 2026-10-03

Noah's first graphical run exposed a zero-bound height function on crater-free
bodies. Surface geometry construction now uses a plain sphere when there is no
relief, and the existing body-generation invalidation restores displaced
geometry after impact. The bound includes base terrain, sea level and craters.
A headless regression first reproduced the exact exception; coverage now builds
initial patches and verifies crater depth through the same factory used by Render.
The sandbox verification command also exercises startup geometry without GL.

# Axial construction, staging and procedural parts — 2026-10-03

Internal CraftLoadout now carries stable part instances and one/two axial stages.
The builder joins compatible ports and adapters, with design save/load separate
from flight state. Upper-stage fuel is reserved while the booster burns.
Connected mass/COM/inertia are composed once per fuel-changing batch or split;
one engine Vessel represents each connected component. Existing Separate owns
spring impulses and vessel registration, including its coincident-center limit.
Sandbox v2 persists both components and migrates v1; engine save v10 is unchanged.
The modeling subagent supplied local-meter, colored low-poly modules, with mesh
bounds/winding tests. Uploads are cached and reused; no per-part physical bodies.
The two-stage launch/separate/ignite/save path is headlessly verified. Finite-size
contacts, branching, multiple engines per stage and gear deployment remain open.

# Radial construction and engine groups — 2026-10-03

Approved Game.Craft references Core only and owns attachment resolution, fuel
feeds, aggregate mass and pure burn/separation plans. Engine interfaces stay fixed.
Two/four identical branches attach through modeled radial separators. Each engine
owns one ordered tank supply; core and side engines use their own exhaust velocity.
The sandbox mounts existing Thrusters and advances fueled simulation one tick at
a time, committing resource state only after advancement and checking mass residuals.
Whole cut plans are compiled before mutation. Sequential separation impulses target
symmetric outward velocities without adding a core kick. Meshes and resolved poses
are cached; a connected rocket remains one Vessel regardless of its part count.
Blueprint v2/sandbox v3 migrate legacy axial state, including detached stages.
Headless launch, grouped cuts, conservation and exact continuation are verified;
rendering and modest-hardware acceptance remain separate from CPU samples.

# Landing, engine curves and first mission — 2026-10-04

The delegated roadmap completion adds a bounded ground footprint to Vessel through
SimulationModeController. Samples follow current COM/attitude, terrain and rotation;
landed reseating shares this path, replacing the sandbox's cosmetic render lift.
One assembled craft is still one rigid body. Game-owned gear deployment and impact
damage persist in sandbox v4; engine v11 reads v10's point-contact state.
Game.Craft plans pressure-adjusted per-engine force and fuel together. The UI adds
pitch guidance, retractable modeled gear, landing assist and a mission launcher.
Saved objectives cover launch, target orbit, coast/asteroid aftermath and safe return.
The headless mission flies those stages with real controls and reloads at each
objective transition. New-flight construction copies its blueprint so flying one
craft cannot consume a later launch's fuel. Conditional RCS/electric modules and
career systems remain outside this completed slice. No graphical validation claimed.
