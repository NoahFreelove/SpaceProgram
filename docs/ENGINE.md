# SpaceProgram

A purpose-built engine for a Kerbal Space Program–inspired space game,
with real-scale distances, player-built vessels, and data-authored solar
systems. The repository currently contains engine libraries and phase
demos, plus a unified flight sandbox and an initial sized-parts catalog.
An axial two-stage builder with two/four side boosters and staging is available;
functional landing gear, hard-landing damage, pressure-dependent engines and a first orbital-return mission are available. Career progression remains future work.

## Run

Requires the .NET 10 SDK. The language version is pinned to C# 13.
Interactive demos require a graphical session and OpenGL 4.6.

```sh
dotnet build SpaceProgram.slnx
dotnet test SpaceProgram.slnx
dotnet run --project demos/Demo.Sandbox -c Release
```

The sandbox joins orbit, surface launch, landing practice, map view, saves and
an authored asteroid event. M toggles map, W/S changes throttle, X cuts thrust,
`,` / `.` changes warp, `/` resets 1×, Space pauses, and F5/F9 saves/loads.
Use Assembly / new flight to choose one or two stages, sizes, engines and tanks.
Choose Side boosters to add a symmetric set. G separates that set first, then
the axial booster; raise throttle after staging to resume the remaining engines. Save/load
blueprints independently of flight saves. Right-drag rotates
the camera; wheel zooms. [Roadmap, controls and acceptance](docs/PLAN-FLIGHT-SANDBOX-AND-PARTS.md).
Choose **First Flight launcher preset** then **Start First Flight mission** for
an orbital-return challenge. L deploys gear; the HUD provides eastward pitch,
fuel-consuming landing assist, objectives and a saved debrief.
For a headless functional check including a complete mission, add `-- --verify`
to the run command (`-- --verify-mission` prints the mission flight transitions).

Useful entry points:

- `Demo.Sandbox`: unified flight sandbox, axial construction, staging, five size classes and modeled parts.

- `Demo.Phase13b`: moon disruption, debris rings, vessel hits, meteor showers.
- `Demo.Phase13c`: integrated planetary collision while Ranger orbits the survivor; F5/F9 save/load.
- `Demo.Phase11`: JSON system authoring; R reloads, B selects the broken example.
- `Demo.Phase10`: attitude dynamics and thrusters.
- `Demo.Phase8`: vessel lifecycle and staging scenarios.
- `Demo.Phase4`: burns, simulation-mode transitions, and audio.

## Architecture

| Project | Responsibility |
| --- | --- |
| `Game.Craft` | Attachment trees, engine feeds, fuel state and separation plans (Core only) |
| `Engine.Core` | Double-precision math, mass properties, tick-based time, seeded randomness |
| `Engine.Sim` | Orbits, vessel physics, atmospheres, terrain, body transactions, debris, saves |
| `Engine.Rendering` | OpenGL renderer, camera-relative coordinates, terrain LOD, textures, ImGui |
| `Engine.Platform` | Window/input loop, fixed-step driver, cameras, audio, headless loop |
| `demos/Demo.Common` | Shared demo presentation and orbit context |
| `tests/` | Four xUnit projects; numerical reference generators also live in `tools/` |

The three higher-level engine libraries each reference Core. Simulation
has no rendering or platform dependency. World state uses doubles and
parent-relative coordinates; conversion to rendering coordinates happens
after subtracting the camera position. Simulation uses fixed ticks and
seeded randomness for reproducibility.

`SimulationModeController` owns vessel transitions between analytic
Kepler rails, integrated RK4 physics, and landed state.
`BodyStateController` owns public body/debris changes, with structural
changes staged through `BodyTransaction`. Game code consumes engine
events and decides gameplay consequences.

Existing modularity includes JSON system definitions, vessel lifecycle
operations, multipart mass/inertia calculations, and thrusters. The
existing design permits declarative event authoring in a later phase;
it excludes embedded scripting and executable plugin assemblies.

## Development state

Execution snapshot on 2026-10-01:

- Phases through 13a have recorded acceptance; Phase 6 remains a collection
  of incremental quality-of-life work.
- Phase 13b and its performance follow-up include save schema v8,
  reusable debris broadphase scratch, explicit safe band rebuilding,
  measurement tooling, scalable rendering, and a saved disruption
  countdown with burn controls. See the performance plan for measured
  results and remaining acceptance limits.
- **13c: bounded n-body windows** implements the approved one-window
  interface, adaptive integration, continuous body contact, full-field
  vessel/debris gravity, atomic resolution, and save schema v9 (v8 rejected).
  Its collision demo and automated acceptance pins are implemented;
  interactive acceptance remains for Noah. **13d: event authoring and
  intruders** implements the approved fixed vocabulary, transactional effects,
  deterministic trigger latches and save schema v10 (v9 rejected).
  See [event authoring and controls](docs/EVENT-AUTHORING.md).
- Release tests: **1,140 passed, 3 skipped, 0 failed**. The skips are
  reference/evidence generators. Automated checks and captured visual
  evidence are recorded separately from historical user acceptance.
  The latest run used the [in-process xUnit runner](tools/TestRunner.InProcess/README.md)
  because VSTest sockets were unavailable, with null audio output.
- The [initial performance pass](docs/performance/2026-10-01-REPORT.md)
  removes event preflight serialization, repeated transaction predictions,
  unrelated terrain-bound rebuilds and orbit translation allocations.
  The full baseline and targeted after captures pass steady frame-time targets
  on the recorded development machine; remaining hitches and hardware limits
  are documented.
- The [SOI prediction follow-up](docs/performance/2026-10-01-SOI-REPORT.md)
  cuts median bulk transaction time by 71% with identical saved outcomes and
  event boundaries. The later bounded-scan and startup-preparation passes below
  address its remaining bulk-commit and interactive reload costs.
- The [reload follow-up](docs/performance/2026-10-01-RELOAD-REPORT.md) moves
  persistence initialization to Phase13d startup, reducing measured first
  reload work to 15–22 ms. Fresh graphical hitch validation remains open.
- The [final CPU performance pass](docs/performance/2026-10-01-FINAL-PERFORMANCE-REPORT.md)
  reduces warm large transactions to 8.6–10.1 ms with identical saved outcomes.
  GPU compute and parallel force work remain deferred after profiling.
  Final graphical acceptance uses
  `python3 tools/capture_performance_final.py --window --output /tmp/space-final-window`.
  This runs the scene matrix and cold/prepared authored reloads sequentially,
  recording assembly hashes and failures. Use a fresh output directory.

In Demo.Phase13b, X arms the 30-second disruption countdown, F/G hold
prograde/retrograde thrust, K rebuilds settled debris bounds, and Q cycles
visual quality. Low quality renders the scene at 2/3 output resolution
with native-resolution UI; simulation outcomes do not depend on quality.

Run the repeatable capture matrix with
`python3 tools/capture_phase13b.py --window` (three 60-second runs per
condition). Add `--resume` to retain completed matching reports, or
`--seconds 2 --runs 1 --output /tmp/space-smoke` for a functional smoke
check that does not count as performance acceptance.

Run `dotnet run -c Release --project demos/Demo.Phase13c` for the collision
demo. Space pauses, comma/period change requested warp, T follows Ranger,
R resets, and F5/F9 save/load the full encounter. The scene starts at 1×;
increase warp to reach contact sooner. Its headless correctness/performance
capture is `dotnet run -c Release --project demos/Demo.Phase13c -- --verify
docs/performance/13c-integrated.json`. An active window forces vessel
integration and caps warp deterministically; 2,048 integrated particles
cap at 1×. Graphics never select physics accuracy.

## Design and planning records

- [Standing contract and original phase plan](CLAUDE.md)
- [Architecture history](ARCHITECTURE-NOTES.md)
- [Numerical decisions and evidence](PRECISION.md)
- [Acceptance and decision records](docs/REVIEW-QUEUE.md)
- [Phase 13 design and remaining roadmap](docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md#18-implementation-order)
- [Performance and spectacle plan](docs/PLAN-PERFORMANCE-AND-SPECTACLE.md)
- [Phase 13b interface decisions](docs/PROPOSAL-PHASE-13B-INTERFACE-ADDENDUM.md)
- [Detailed implementation plans](docs/superpowers/plans/)

The older handoffs describe earlier snapshots. Use the latest code,
architecture entries, and review fixes alongside those documents when
resuming development.

Phase 13c visual follow-up: grey shows Ranger’s original orbit, green its
current osculating orbit; the panel reports displacement and apsides. Impact
returns requested warp to 1×. The expanded cosmetic plume uses fixed buffers
and does not add authoritative debris or change collision outcomes.

Expand **Visual settings** in Demo.Phase13c for Low/Balanced/High presets,
sun glare and lens flare, individual impact-effect toggles, particle density,
brightness, orbit lines, scene resolution, and 4× MSAA. Preferences save
automatically to `phase13c-visuals.json` in the working directory, separately
from encounter saves. MSAA uses full resolution; lowering resolution turns
MSAA off. Bloom, atmospheric scattering, and black-hole distortion are not
implemented. Automated snapshot captures use defaults and do not write preferences.

Visual tuning follow-up: particle sizes now use output pixels, fixing the
extra size/brightness at reduced scene resolution. Particle/impact, sun glare,
and lens flare each have a separate 0–6 brightness slider. Existing saved
particle brightness is preserved; new settings default to brighter particles.
Choose **High** to enable flare, then **Look toward sun** to inspect its halo
and ghosts. Visible impact flashes also produce a short-lived lens flare.
These are bounded billboard/overlay effects, without a post-processing stack.

Run the live graphics regression with
`dotnet run -c Release --project demos/Demo.Phase13c -- --check-particles`.
Scripted `--snapshot sun output.png` and `--snapshot impact output.png`
captures enable flare without modifying preferences.

Impact camera glare has its own toggle and **Impact glare brightness** slider
(default 2, range 0–6). It produces a broad halo, white core and horizontal
streak when the impact is visible, independently of particle intensity and
lens ghosts; keep **Impact flash** enabled. It decays over 12 simulated seconds.
Partial eclipses now use continuous apparent-disk overlap instead of nine
samples, and camera glare is composited after source visibility is evaluated.
`--snapshot eclipse output.png` and `--snapshot total-eclipse output.png`
provide repeatable partial/total eclipse views.

Glare angle falloff now uses a smooth curve across the view, reaching zero
slightly beyond the screen edge. Impact glare also fades over the final
24 degrees toward the surface horizon. Other intervening bodies cover a
finite flash disk instead of switching a point source on/off. Direct-view
brightness and existing intensity controls are preserved; no temporal lag
or added simulation work is involved.

The Phase13c impact now ejects **64 physical rocks** from the crater region.
Cyan markers identify hazards and stay enabled at every cosmetic quality;
orange dust/embers remain visual only. Rocks use existing ship collision and
surface-impact handling, without debris–debris collisions or mutual gravity.
Press **H** after impact to reposition Ranger onto a fragment intercept;
the demo pauses on contact and reports hit speed. This demonstrates collision
and impulse, not a ship damage/destruction system. The hazard phase stays at
1× while fragments remain. F5/F9 preserves rocks and hit readouts.
`--snapshot hazards output.png` shows the fragments with cosmetic effects off.


Run the authored asteroid/intruder scenario:

```sh
dotnet run -c Release --project demos/Demo.Phase13d
```

I stages an asteroid interception; W toggles an escape burn. R reloads the
scenario, B demonstrates rejected validation, and F5/F9 save/load. The intruder
begins at 60 seconds; event statuses and gravity diagnostics appear in the UI.
The Phase13c visual-effects demo remains available with its existing controls.
