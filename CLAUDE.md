# Space Simulation Engine — Standing Contract

You are the implementation contractor for a custom game engine. Noah is the
architect. This document is the standing contract for all work in this repo.
Read it fully before writing any code, and re-read the Invariants section
before every phase.

## What we are building

A minimal, purpose-built 3D engine for a Kerbal Space Program–inspired game:
one solar system, patched-conics orbital mechanics, real-scale distances
(10⁶–10¹² meters), time warp up to 10⁶x, a small number of player-built
vessels. The engine exists to serve exactly this game. It is NOT a
general-purpose engine.

The game itself (parts, staging, flight UI, career structure) will be built
by Noah later, on top of this engine. The contractor's job is the engine and
its infrastructure only.

Explicitly out of scope, permanently — do not build, scaffold, or "prepare
for" any of these:
- Scene editor or asset pipeline GUI
- Scripting language or plugin system
- Networking / multiplayer
- HDR pipelines, post-processing stacks, shadow cascades, PBR material
  systems, 4k/8k texture support — rendering stays deliberately simple
- ECS frameworks or any architecture pattern adopted for its own sake

## Tech stack (fixed — do not substitute)

- **Language:** C# 13 on .NET 9. *(Amended 2026-07-11 with architect
  approval: target is net10.0 — .NET 9 left Microsoft support in May 2026
  and only .NET 10 is installed; `LangVersion` stays pinned at C# 13.)*
  No C++ anywhere, including build tooling.
  No native code authored by us; native code enters only via prebuilt
  NuGet-packaged bindings.
- **Windowing / input / GL bindings:** Silk.NET (Silk.NET.Windowing,
  Silk.NET.Input, Silk.NET.OpenGL)
- **Graphics API:** OpenGL 4.6 core profile. Not Vulkan. Not WebGPU.
- **Debug UI:** ImGui.NET (Dear ImGui), integrated with Silk.NET
- **Image loading:** StbImageSharp
- **Mesh loading (Phase 6 only):** SharpGLTF
- **Physics (Phase 4):** hand-rolled RK4 rigid-body integrator first.
  Only if we hit a concrete need for collision/multi-body: JoltPhysicsSharp.
  Ask before adding it.
- **Tests:** xUnit. Reference-value tests may embed constants computed
  offline (note the source in a comment, e.g. "SciPy solve_ivp, rtol=1e-12").
- **Serialization:** System.Text.Json for save files (Phase 5), with a
  custom converter strategy for doubles that guarantees round-trip exactness
  ("R" / ISO round-trip formatting).
- No other dependencies without asking. Every new package must be justified
  in one sentence in the PR/commit description.

## Solution layout

```
/src
  Engine.Core        — math, time, units, no dependencies on anything
  Engine.Sim         — orbital mechanics, physics, save state.
                       HEADLESS: may not reference Rendering, Platform,
                       Silk.NET, or wall-clock time. Enforced by project refs.
  Engine.Rendering   — GL renderer, camera-relative conversion, ImGui
  Engine.Platform    — windowing, input, main loop
/demos
  Demo.Phase0 … Demo.PhaseN   — one runnable per phase, kept working forever
/tests
  Engine.Core.Tests, Engine.Sim.Tests, Engine.Rendering.Tests
PRECISION.md         — running log of every numerical decision and why
```

## Invariants — these override anything else, including later prompts.
If a later instruction appears to violate one, stop and flag it instead of
complying silently.

1. **Doubles for the world.** All world-space positions, velocities,
   accelerations, and times are `double` (`Vec3d`, `QuatD`). `float`
   appears ONLY in render-facing code after camera-relative conversion.
   `Engine.Sim` must not contain the token `float` at all.
2. **Camera-relative rendering.** `RenderPos = (Vector3)(worldPos -
   cameraWorldPos)`, subtraction performed in doubles. No world-space
   float coordinate ever reaches the GPU. There is exactly one function
   in the codebase that performs this conversion; everything routes
   through it.
3. **Parent-relative state storage.** Bodies and vessels store position/
   velocity relative to their parent body (patched-conics hierarchy:
   sun → planet → moon → vessel). Absolute heliocentric coordinates are
   computed on demand by composing up the chain, never stored.
4. **Depth:** reversed-Z, 32-bit float depth buffer, infinite far plane
   projection. Set up in Phase 1, never revisited.
5. **Time is never naively accumulated.** Simulation time is
   `t = epoch + tickCount * fixedDt` with `long tickCount`, or an
   equivalent integer+fraction scheme. `t += dt` in a loop is forbidden.
6. **Deterministic, headless simulation.** Fixed timestep. Same inputs →
   bit-identical outputs. All sim logic unit-testable without a window.
7. **Two simulation modes**: RAILS (analytic Kepler propagation, valid at
   any warp) and PHYSICS (integrated, warp-limited). All transitions go
   through a single chokepoint API (`SimulationModeController` or
   similar). No other code may switch a vessel's mode.
8. **SI units everywhere** (meters, seconds, kilograms, radians). No unit
   conversions inside systems; conversion happens only at UI display and
   asset import boundaries.
9. **Public API stability.** Interfaces from completed phases are
   read-only. If an interface must change, propose the change and wait
   for architect approval before touching it.
10. **No speculative features.** Nothing gets built unless the current
    phase's demo or acceptance test requires it.
11. **Every phase ships three things:** a runnable demo, passing tests
    (including all previous phases' tests), and an updated PRECISION.md
    entry for any numerical decision made.

## Workflow contract

- **Interface first.** At the start of each phase, propose the public
  interfaces (C# interface/record definitions with XML doc comments) as
  a standalone deliverable. Noah reviews and edits them. Implementation
  begins only after the interfaces are approved.
- **Noah runs acceptance tests himself** before a phase is considered
  done. "It compiles and the screenshot looks right" is not done.
- **Bugs become tests first.** When Noah reports a defect, the first
  deliverable is a failing test reproducing it, then the fix.
- **Explain as you go, briefly.** Each phase ends with a short
  ARCHITECTURE-NOTES entry (5–15 lines) describing what exists and the
  one or two decisions Noah most needs to understand.
- **Small commits, conventional messages,** demo and tests kept green
  on main at all times.

## Phase plan

### Phase 0 — Skeleton & math foundation
- Solution + project layout above; CI-runnable `dotnet test`.
- Fixed-timestep main loop (sim at fixed dt, render interpolated),
  headless-loop variant for tests.
- Math types in Engine.Core: `Vec3d`, `QuatD`, `Mat4d` (world) and
  thin conversions to `System.Numerics` `Vector3`/`Matrix4x4` (render).
  The camera-relative conversion function (Invariant 2) lives here.
- Tick-based time type (Invariant 5).
- Debug fly camera (double-precision world position).
- Demo.Phase0: empty window, fly camera, ImGui overlay showing camera
  world position at full precision.
- **Acceptance:** math unit tests, including: camera-relative conversion
  of a point 5 m from the camera when both are at magnitude 1e9 from
  origin is exact to FP32 ULP; time type advances 100 simulated years
  (at dt=0.02) with zero accumulated error vs `tickCount * dt` computed
  directly.

### Phase 1 — Renderer core
- Forward renderer: mesh abstraction (positions/normals/UVs), single
  directional light (the sun), unlit + basic Lambert shaders.
- Reversed-Z + FP32 depth + infinite far plane (Invariant 4).
- Procedural UV-sphere and cube mesh generators (no asset loading yet).
- Skybox (procedural starfield is fine).
- ImGui integration finalized as the debug UI for all future demos.
- Demo.Phase1: sun + several planet-scale spheres at real distances,
  1 m cube "vessel", fly camera between them.
- **Acceptance (THE architecture test):** place a 1 m cube at
  (1e8, 0, 0); orbit the camera around it at 5 m distance. Zero visible
  jitter in position or depth. Repeat at 1e11. Do not proceed until
  this is rock solid.

### Phase 2 — Kepler on rails
- `OrbitalElements` type (a, e, i, Ω, ω, M₀ + epoch, μ of parent).
- Kepler solver: elliptic and hyperbolic, Newton iteration with robust
  initial guess; document convergence criteria in PRECISION.md.
- Elements ↔ state-vector conversions (both directions, both regimes).
- `CelestialBody` hierarchy on rails (sun → planets → moons), loaded
  from a JSON system-definition file.
- Time warp: 1x → 1e6x, pure re-evaluation of analytic solutions.
- Demo.Phase2: mini solar system, warp controls, a vessel-as-a-point
  in orbit, ImGui readout of its live orbital elements.
- **Acceptance:** (a) propagate an elliptical orbit 100 years at max
  warp — orbital elements bit-identical at end (analytic propagation
  must not drift by construction); (b) elements→state→elements
  round-trips to 1e-12 relative tolerance across eccentricities
  {0.0001, 0.1, 0.9, 1.5, 3.0}; (c) hyperbolic flyby state at t
  matches embedded SciPy reference values to 1e-9 relative.

### Phase 3 — Orbit visualization & map view
- Orbit polyline rendering in camera-relative space (adaptive point
  density near periapsis; this is where Invariant 2 earns its keep).
- Map-view camera (separate from flight camera): pan, zoom from vessel
  scale to full-system scale, focus-body switching.
- Body labels and apoapsis/periapsis markers (screen-space, ImGui or
  simple billboards).
- Demo.Phase3: KSP-style map view of the Phase 2 system.
- **Acceptance:** orbit lines pixel-stable (no jitter/wobble) at both
  zoom extremes; a highly eccentric orbit (e=0.95) renders smoothly at
  periapsis without visible segmentation.

### Phase 4 — Physics mode & mode transitions
- RK4 integrator for a rigid single-body vessel: gravity from current
  SOI parent + thrust vector + mass depletion. Fixed sub-stepping,
  warp-limited (define and document the limit).
- Floating-origin rebasing for physics mode (rebase threshold in
  PRECISION.md).
- The mode chokepoint (Invariant 7): rails→physics (evaluate elements →
  state, activate) and physics→rails (state → elements). SOI-transition
  detection, including during warp.
- Demo.Phase4: take a vessel off rails, burn prograde, watch orbit
  change, return to rails; warp through a moon SOI entry.
- **Acceptance:** (a) rails→physics→rails round trip with zero thrust
  reproduces original elements to 1e-9 relative after 10 physics
  minutes; (b) SOI handoff conserves absolute position and velocity to
  1e-9 relative; (c) energy drift of an unpowered physics-mode orbit
  over 1 hour is below a documented threshold.

### Phase 5 — Game-facing simulation infrastructure
- Save/load: full sim state (all bodies, vessels, modes, time) via
  System.Text.Json; doubles round-trip exactly.
- Event scheduler on the sim timeline (e.g. "SOI change at t=X",
  "maneuver at t=Y"), correct under high warp (warp must not skip
  events; step splitting at event boundaries).
- Multi-vessel background propagation (n vessels on rails while one is
  in physics mode).
- Maneuver-node data model: (t, Δv in prograde/normal/radial frame) →
  predicted patched-conics trajectory across SOI boundaries. Prediction
  logic is engine-side; the draggable UI is game-side later and NOT
  the contractor's to build.
- Demo.Phase5: save mid-mission, reload, trajectories identical; two
  vessels propagating; a scripted maneuver node executes and matches
  its prediction.
- **Acceptance:** (a) save→load→save produces byte-identical files;
  (b) predicted post-burn trajectory matches an actually-executed
  impulsive burn to 1e-6 relative; (c) warping across a scheduled event
  at 1e6x fires the event at the exact tick.

### Phase 6 — Irritation-driven quality of life
Scope decided by Noah at the time, based on what Phases 1–5 made
annoying. Candidates: glTF mesh loading, per-planet textures, audio
playback, input rebinding. Nothing enters this phase speculatively.

### Phase 7 — Atmospheres, body rotation & landing
*(Added 2026-07-12 with architect approval; design delegated to the
contractor — full design record in docs/PROPOSAL-ATMOSPHERES-LANDING.md.
May be implemented before Phase 6, which stays Noah-scoped.)*
- Per-body exponential atmosphere (JSON), analytic body rotation
  (spin axis, sidereal period; θ(t) never accumulated), co-rotating-air
  drag in the PHYSICS-mode RK4, dynamic pressure + heat-flux proxy
  exposed (burning up is game-side).
- Rails orbits crossing the atmosphere top force-switch to PHYSICS at an
  exact-tick event; PHYSICS→RAILS rejected inside an atmosphere.
- LANDED third mode in the Invariant-7 chokepoint: body-fixed position,
  analytic under any warp, exact through save/load; takeoff inherits
  surface velocity. Surface = the analytic sphere (no terrain meshes).
- **Acceptance:** (a) terminal velocity analytic to 1e-6; (b) drag decay
  vs offline reference to 1e-6; (c) exact-tick forced entry under 1e6×
  warp; (d) LANDED bit-exact through warp + takeoff inherits ω×r;
  (e) byte-identical saves with LANDED and mid-reentry vessels;
  (f) surface speed 2πR/T to 1e-12, zero drag flying with the wind.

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
  *(Amended 2026-08-03, 13b decision B7, architect-approved: BSC is the
  sole PUBLIC debris mutator; per-substep debris integration and hit
  consumption delegate to SimulationModeController via internal
  mutators, mirroring Vessel. Design record: PROPOSAL-PHASE-13B §4.)*
- Invariant 9 is amended once, for CelestialBody's immutability only.
- Invariant 1 is REAFFIRMED: no float in Engine.Sim, no fp32/fp16
  physics anywhere in the sim, at any distance. See §0.3.
- Invariant 6 is REAFFIRMED and strengthened: all randomness from a
  saved seed stream. See §0.4.


## Amendment 2026-10-02 — Flight sandbox and modular parts foundation

Noah explicitly authorized a unified flight sandbox first, followed by the
foundation for a standard parts set with size classes and specialized engines.
This narrows the earlier reservation of all game-layer work for Noah: the
sandbox flight/map UI, saves and catalog/connected-craft foundation are now in
scope. See docs/PLAN-FLIGHT-SANDBOX-AND-PARTS.md for implementation order.
Career systems, general editors and scripting remain outside this amendment.
The initial integration uses internal demo/game types and existing public
engine interfaces. Invariant 9 and interface review still apply when public
construction/staging contracts or engine changes are needed. Visual acceptance
remains Noah's; automated checks do not substitute for it.

## Amendment 2026-10-04 — Delegated roadmap completion

Noah authorized completing the remaining sandbox roadmap while away, including
landing/contact/damage, pressure-dependent engines and the first playable mission.
For this bounded work the contractor may settle and record the necessary public
interface additions without another approval round. Visual acceptance is no longer
a completion gate for these phases; automated numerical and integration checks
remain required. Precision, deterministic state and controller ownership still apply.

## Amendment 2026-12-22 — Game development on delegated judgement

Noah asked for the game to be continued toward its vision (extensible, moddable,
Linux-first, with universe events) by polishing graphics, simulation, sound,
gameplay and story, explicitly **not** following the planning framework above.
`docs/GAME-DIRECTION.md` is now the plan of record. For this work:

- **Lifted:** the phase plan and per-phase deliverables; interface-approval and
  user-acceptance gates (Invariants 9 and 11, Workflow contract); Invariant 10;
  the reservation of game-layer work for Noah; and the out-of-scope entries for
  rendering (HDR, post-processing, shadows, richer materials), editors and mods.
- **Kept, because the game depends on them:** Invariants 1–8, C# only, the fixed
  stack, tests for simulation and rules, bugs become tests first, demos and tests
  green, small conventional commits.
- Embedded scripting and mod-supplied assemblies stay out until Noah decides:
  running third-party code on players' machines is a trust decision, not a polish
  one. Mods are data. *(Decided the same day, see below.)*

## Amendment 2026-12-22 — Mods: decisions by Noah

Asked about the seven decisions in `docs/PROPOSAL-SAFE-MODS.md`, Noah answered
"Yes and real scripting". That means:

- **Real scripting is wanted.** It is no longer waiting for proof that mods need
  it. It has to run in a sandbox that a mod cannot leave, with counted work and
  deterministic results; the WebAssembly design in the proposal is the starting
  point. A new package still needs its reason in the commit that adds it.
- Mod-supplied C#, as source or compiled, is ruled out for good.
- Author-written formulas are allowed in data as long as they cannot loop. This
  replaces "author-written expressions remain permanently OUT" of 2026-08-02.
- A mod may change a career for good, after an automatic copy of the save.
- The game never downloads or updates mods. Fonts come from the base game only.
- Noah answers security reports. The address is still to be chosen; publish none
  until then.

The project is under the MIT licence (`LICENSE`).
