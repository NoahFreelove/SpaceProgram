# Performance and spectacle — Phase 13 follow-up

Added 2026-09-29 at Noah's request. This is an execution supplement to
[Phase 13 §18](PROPOSAL-PHASE-13-PLANETARY-EVENTS.md#18-implementation-order),
not a replacement for the existing design or completed implementation
plans. Checked tasks below have execution evidence or an explicit measured
decision to defer conditional work; unchecked tasks remain open. Reasonable acceptance assumptions
are made explicit below; no historical acceptance is inferred.

The objective is large, consequential events on modest hardware: a few
massive fragments, bounded collision debris, and substantially denser
cosmetic effects. Player decisions and persistent aftermath supply the
gameplay value. The engine reports events; the demo/game layer owns
evacuation, interception, rescue, and return objectives.

## Execution order

### 1. Close 13b and establish measurements

- [x] Reconcile the implemented 13b code and subsequent review fixes
  against existing acceptance pins; record remaining gaps without
  treating stale plan checkboxes as evidence of missing implementation.
- [x] Create repeatable seeded Release scenarios using the existing
  demos and headless loop. Avoid new benchmark dependencies by default.
- [x] Capture a steady orbit, maximum-cap 2,048-particle ring traversal,
  disruption burst, meteor shower, low-altitude crater/terrain sweep,
  long-lived aftermath, and mid-event save/reload. Exercise rails and
  physics at requested 1×, 100×, and 10⁶× where relevant, recording the
  effective clamp and achieved sim-seconds per wall-second separately.
- [x] Instrument CPU simulation/render preparation, delayed GPU timing
  results, allocations/GC, terrain patches built, collision candidates,
  integrated particles, and event scheduling work. Avoid a synchronous
  GPU readback in each frame just to collect profiling data.
- [x] Publish baseline results with reproduction commands and rank
  actual hotspots. Separate cold shader/mesh setup from warmed runs;
  retain the cold-event spikes in the report.

### 2. Reduce measured CPU work

- [x] Keep unaffected bodies and distant debris on existing analytic
  paths; reuse exact-tick encounter prediction to bound active work.
  Preserve conservative broadphase and swept collision detection.
- [x] Audit cache dependencies and invalidation counts around body
  transactions, terrain, and orbit displays. Avoid rebuilding unaffected
  data; retain physics/render agreement on the shared surface function.
- [x] Profile the existing terrain amplitude bounds and per-frame patch
  budget before extending them. If mesh preparation dominates, prepare
  immutable jobs on CPU workers, reject stale generations, and upload
  within a bounded render-thread budget using cached geometry meanwhile.
- [x] Remove measured hot-path allocations or redundant evaluations;
  consider contiguous data/SIMD only where reference comparisons justify
  the arithmetic changes. Do not trade away existing numerical pins.
- [x] Review whether parallel prediction work is justified. The final bounded
  scan reduces warm bulk commits to 8.6–10.1 ms; defer workers. If needed later,
  compute independent candidates in
  workers and commit them in stable order. Never let worker completion
  order or measured frame time alter authoritative state.
- [x] Reduce interactive cold save/load costs and add detailed hitch tracing.
  Persistence preparation moves serializer/JIT setup to reported startup work;
  final headless first reload is 10.5–12.2 ms. Total preparation CPU work is not
  reduced. Keep the raw maxima/counts and authored hitch traces.
- [x] Prepare Phase13d persistence before interactive play while reporting its
  startup cost separately. Preserve the live world and check continuation.
- [ ] Capture and investigate the expanded >50 ms hitch traces on a working
  graphical session at final user acceptance. The
  new GC, reload and callback breakdown compiles; this session's display access
  prevented graphical measurement. Headless preparation evidence is below.
- [x] Audit conservative SOI prediction pruning for large body transactions.
  Radially disjoint bounded rails ellipses skip scanning; retained scans reuse
  fixed orbit calculations and evaluate positions only. Coverage/order pins
  and byte-identical before/after saves pass (see the SOI report below).
- [x] Further reduce bulk transaction prediction cost. Speed-bounded sample
  rejection reduces the 32-body/16-vessel case to 8.6–10.1 ms warm,
  33.1–40.1 ms cold in final captures, retaining the original sample grid,
  deterministic completion, candidate coverage and event ordering.

### 3. Recover useful warp after debris disperses

- [x] Specify a conservative band rebuild from current authoritative
  particle states, including particles integrating through an atmosphere
  or changing orbital parent. Decide deterministic rebuild triggers and
  how saved bounds/scheduling remain equivalent through reload.
- [x] Keep old conservative bounds active until a complete replacement
  is ready at a deterministic simulation boundary. Re-predict crossings
  whenever installing new bounds; account for queued events and vessels
  already inside a hazard. Budget maintenance without partial unsafe
  bounds or wall-clock-dependent commit timing.
- [x] Pin a field that safely releases its old broad clamp, a surviving
  hazard that must retain it, expansion after mutation, empty fields,
  and replay/save-load equivalence. Retain widen-only behavior if these
  requirements cannot be satisfied. This is a deliberate follow-up to
  the documented 13b policy, not a claim that current bounds are wrong.

### 4. Make one disruption scenario compelling

- [x] Extend Demo.Phase13b with a readable warning/countdown, an escape
  opportunity, disruption, ring passage, meteor shower, and a persistent
  destination/reason to return. Use existing vessel/demo capabilities;
  a mission framework, economy, and part catalogue are outside this task.
- [x] Add cosmetic dust, streaks, flashes, and expanding shells using
  current instancing and analytic shaders first. Physical fragments and
  conspicuous collision hazards remain linked to authoritative objects.
- [x] Review whether particle updates or submission justify OpenGL compute.
  Existing graphical measurements do not establish that bottleneck; defer
  the prototype. If needed later, prototype OpenGL
  compute for visual particles/culling. Send compact event inputs and
  camera-relative data; keep outputs on the GPU with correct barriers.
  Retain a lower-density instanced/analytic quality path. No CUDA,
  new graphics API, GPU authority, or simulation readback dependency.
- [x] Bound particle count, lifetime, screen coverage, and transparent
  overdraw. Scale cosmetic quality independently of collision objects;
  test camera motion and origin changes for discontinuities.

### 5. Carry the budgets into 13c and 13d

- [x] Prototype 13c n-body integration on the CPU outside Engine.Sim;
  measure 32-body windows, close approaches, and debris integration
  separately. Existing force-cost estimates are not acceptance evidence.
- [x] Review block timesteps and parallel force evaluation against measured
  costs. Final sparse 32-body calls reach p95 6.83 ms at requested 10⁶×,
  and integrated 2,048-particle ticks reach p95 5.14 ms; defer both. Introduce
  them only if profiling warrants them. A quantized step ladder alone is not proof
  of determinism: pin force ordering, boundary events, and save/reload.
- [x] Reuse visual effects for the collision demo. Preserve rails for
  unaffected systems and surface effective warp restrictions clearly.
- [x] In 13d, demonstrate authored asteroid interception and an intruder
  escape scenario within the fixed event vocabulary. Keep black-hole
  physics within the scoped approximation; any visual lensing requiring
  a new rendering pipeline gets its own scoped design first.
- [x] Repeat the scene matrix after authoring integration, including
  validation failures, aftermath, and repeated events within engine caps.

## Acceptance

**Provisional performance target:** 1080p low visual quality, 60 FPS
target (16.7 ms/frame), on a recorded modest reference machine, with a
30 FPS quality mode for slower hardware. This is a planning assumption,
not an achieved result or a minimum-spec claim. Start with available
hardware, record CPU/GPU/RAM/OS/driver/runtime, then confirm a modest
reference machine before claiming the target is met. Lower quality
changes presentation only.

- Capture at least 60 seconds per scenario after warmup, three runs with
  fixed seed/inputs/camera path; capture first-event startup separately.
  Report p50/p95/p99 and worst frame time, CPU/GPU breakdown, allocation
  rate, GC pauses, effective warp, and achieved simulation throughput.
- Initial steady-play gates: p95 frame time ≤16.7 ms and p99 ≤33.3 ms
  on the 60 FPS reference profile. Report every event-time frame >50 ms
  as a hitch to resolve or explicitly document before acceptance. These
  gates are targets to measure, not permission to skip physics work.
- When simulation cannot keep up, expose the throughput/warp limitation;
  never increase physical timesteps, drop collision work, or change
  seeded outcomes based on hardware load. Keep presentation responsive.
- Automated correctness covers graphics-independent outcomes, event
  ordering, collision coverage, numerical accuracy, and byte-identical
  save/reload under the existing contracts. CPU scheduling must not
  change results. Cosmetic GPU particles need not replay bit-for-bit.
- Visual acceptance covers readable hazards, stable terrain, convincing
  scale, responsive escape controls, and a persistent aftermath worth
  revisiting. Record this evidence separately from automated checks.

Deliver each implemented slice with measured before/after results,
appropriate regression coverage, and architecture/numerical notes where
behavior changes. Do not start speculative optimization branches for
hotspots that have not appeared in the measurements.

## Execution evidence — 2026-09-30

**Correctness:** `dotnet test SpaceProgram.slnx -c Release` reports 1,011
passed, three skipped reference generators, zero failures. New regression
coverage exercises safe band shrink, retained live hazards, integrated and
empty fields, exact-tick crossing re-prediction, countdown reload, visual
quality independence, and burn release. Fixed-input ring, meteor, and
aftermath saves were byte-identical before/after scratch reuse. See
[the acceptance record](REVIEW-QUEUE.md) and PRECISION §49–§50.

**Measured CPU improvement:** three 60-second headless ring captures
reduced allocation from 98.5–101.3 MB/s to 20.9–21.2 MB/s (approximately
79%). Simulation-call p95 moved from 1.50–1.62 ms to 1.44–1.50 ms.
These are unpaced benchmark rates, not allocations during ordinary 60 FPS
play. The change reuses callback-free broadphase scratch without changing
candidate ordering or arithmetic. Raw data:
[before](performance/13b-ring-before.json),
[after](performance/13b-ring-after.json).

**Rendering decision:** terrain investigation found render submission
around 1.5 ms median while GPU elapsed time was around 24 ms in the
initial native-resolution capture. GPU elapsed can include waiting for
CPU submission, so this is not an exclusive-GPU attribution. Reducing
terrain selection alone was insufficient. Low/off now use a single-sample
scene at 2/3 output dimensions; high retains native resolution and 4x
MSAA. Screen labels and UI use output dimensions at every quality.
No compute shader, worker pool, SIMD force rewrite, or GPU simulation was
justified by these measurements.

**Cache audit:** crater mesh invalidation already compares crater values,
including eviction at the fixed cap, and invalidates only overlapping
patches. Amplitude bounds rebuild on body-controller generation changes;
this is conservative but also reacts to unrelated body/debris mutations.
That remains a possible refinement if captures identify repeated rebuilds
as a hotspot. Existing mesh preparation limits new non-root patches to
eight per frame, with up to six mandatory root patches in addition.
Selection/build timings and maximum patch counts are now recorded.
Per-cache invalidation counters and worker preparation remain open.

**Warp recovery:** `BodyStateController.RebuildDebrisBands()` is explicit,
deterministic maintenance, exposed as K in the demo. It scans at most the
existing 2,048-particle population and installs each complete conservative
replacement before re-predicting crossings. Fields containing integrated
particles retain their old hull; empty fields retain serialized bounds.
There is no timer, camera, frame-time, or load-dependent shrink. Bounds
remain part of save v8 and ordinary subsequent mutations still widen them.

**Scenario:** X schedules disruption 1,500 ticks ahead (30 simulated
seconds); F/G command prograde/retrograde burns and release restores
managed coast. Countdown metadata survives demo saves without changing
the engine save schema. The ring and crater aftermath provide survey and
return destinations; B launches the existing impactor/meteor scenario.
Cosmetic dust is capped at 512/2,048 particles with a 120-second lifetime,
and streaks at 8/32 authoritative integrated particles. The burst flash is
short-lived and capped in screen size. Visual quality never changes
physical populations. Terrain/disruption snapshots and all quality
transitions were inspected without OpenGL errors; extended subjective
playtesting and origin-change visual acceptance remain open.

### Reproduction and measurement limits

```sh
python3 tools/capture_phase13b.py --window
python3 tools/capture_phase13b.py --window --resume
dotnet run --project demos/Demo.Phase13b -c Release -- --benchmark ring 60 3 100 /tmp/ring.json
dotnet run --project demos/Demo.Phase13b -c Release -- --snapshot disruption /tmp/disruption.png
dotnet run --project tools/Prototype.NBody -c Release -- /tmp/nbody-prototype.json
```

The graphical matrix has eleven scene/warp conditions and takes about
33 minutes. Captures are sequential, VSync is disabled, and the harness
uses scripted inputs. Histogram percentiles are upper bin bounds with
2% relative bin width; sample counts and maxima are exact. GPU queries use
an eight-slot delayed ring and skip unavailable results without waiting.
Snapshot mode deliberately reads pixels and changes quality; it is a
visual check, not performance evidence.

Hardware: i7-11700K, approximately 32 GB available memory, Ubuntu 26.04,
.NET 10.0.12. The actual capture renderer is **Mesa Intel Graphics (RKL
GT1), OpenGL 4.6 Mesa 26.0.3**, despite a discrete GPU being installed.
Final window reports record physical framebuffer 1920×1080 and scene
1280×720. Earlier `13b-terrain-low.json` predates physical-size reporting:
desktop scaling made its requested 1920×1080 window a 2880×1620
framebuffer. It must not be presented as a comparable physical-1080p
result. Older reports use `setupMs` for scenario setup; newer reports
separate `initializationMs` (including renderer initialization) from
`scenarioSetupMs`. Mesh/first-event work remains visible in measured
intervals; this is not a perfectly separated cold/warm renderer benchmark.

The full matrix completed: eleven conditions, three 60-second runs each,
with physical framebuffer size checked in every report. Raw captures live
under `docs/performance/final/`. All conditions meet the provisional p95
and p99 gates on this machine at the stated low setting. This is not a
minimum-spec guarantee. Twelve frames exceeded 50 ms across the matrix;
their causes are unresolved. The harness records counts and worst time,
not individual hitch traces, so further tracing is required before claiming
the startup/hitch work complete. These outliers are retained, not discarded.
The fixed-cap ring case has 2,048 particles but does not force all particles
into integration.

| Scene | Requested warp | p95 range, ms | Worst run p99, ms | Worst frame, ms | Frames >50 ms |
| --- | ---: | ---: | ---: | ---: | ---: |
| Orbit | 1 | 0.84–0.88 | 3.44 | 44.06 | 0 |
| Orbit | 100 | 0.88–0.95 | 3.44 | 43.35 | 0 |
| Orbit | 1,000,000 | 0.79–0.91 | 3.44 | 47.78 | 0 |
| Ring | 1 | 1.65–1.75 | 3.51 | 42.59 | 0 |
| Ring | 100 | 2.09–2.09 | 3.79 | 60.35 | 2 |
| Ring | 1,000,000 | 2.05–2.05 | 3.95 | 60.92 | 1 |
| Disruption | 1 | 1.11–1.13 | 3.44 | 46.05 | 0 |
| Meteor | 100 | 1.23–1.23 | 3.58 | 53.12 | 1 |
| Terrain | 1 | 5.87–8.55 | 10.84 | 71.10 | 3 |
| Aftermath | 1,000,000 | 2.82–3.37 | 5.53 | 69.23 | 2 |
| Reload | 100 | 2.55–3.65 | 5.75 | 72.01 | 3 |

The high-warp ring and aftermath fixtures retain an active hazard and
correctly apply a 100× cap. The explicit stale-band recovery regression
tests the separate case where it is safe to release a clamp. The first
disruption call costs 40.74 ms in the cold run versus 6.02–7.05 ms later;
it is included in the reported frame interval. Meteor scenario preparation
costs 108.52 ms cold versus approximately 16.6 ms later and is reported
separately from frame times, since preparation advances to the impact.

### Next phase boundary

The standalone CPU n-body prototype passes analytic circular, eccentric,
and hyperbolic comparisons, including e=0.99 and e=1.01 approaches at
100 km periapsis, plus bit-identical request-partition and
checkpoint continuation checks. Its sparse 32-body case advances 100,000
simulated seconds in roughly 0.1 seconds on this machine; that excludes
contact, debris coupling, external attractors, and vessel/SOI handoffs.
It is not evidence that a collision window can sustain the same warp.
Raw results are in [13c-prototype.json](performance/13c-prototype.json).

Noah approved the concrete public interfaces in
[Phase 13 §23](PROPOSAL-PHASE-13-PLANETARY-EVENTS.md#23-phase-13c-interface-proposal--2026-09-30),
including one active window first, on 2026-09-30. Production integration
is underway. Phase
13d remains after production 13c, its collision demo, and acceptance pins.
Neither the proposal nor the prototype marks either phase complete.

13c implementation now includes the adaptive kernel, continuous contact,
Hill handoffs, full-field vessel/debris coupling, atomic demotion, save v9,
and the runnable collision demo. Correctness covers an independent vessel
RK4 reference, fractional prediction, unpromoted-contact refusal, pending
contact reload, 2,048-particle continuation, and collision energy/partition
equivalence. Save v8 is rejected under the approved no-migration policy.
The 13b captures above remain evidence from the pre-13c build.

`dotnet run -c Release --project demos/Demo.Phase13c -- --verify
docs/performance/13c-integrated.json` records the production CPU cases.
The final collision reaches contact at tick 3,701 with energy drift
1.47e-14 (gate 1e-8). Its first cold call is approximately 32 ms; this
short capture mixes JIT/setup and simulation and is not a frame benchmark.
At 2,048 integrated particles, reusable staging reduces warm allocation
from 1,186,920 to 7,600 bytes/tick (99.4%). Warm p95 is 3.82 ms/tick versus
4.24 ms before; the allocation reduction is the robust result, not a
large CPU-speed claim. The debris stress fixture is unchanged; the final
collision approaches from the sunlit side for readable crater inspection,
whereas the before-staging report's collision approached from the far side.
Do not compare those two collision timings as an optimization result.

The 32-body integrated sparse runs (64 calls each) measure p95 calls of
0.078 ms at requested 1×, 0.644 ms at 100×, and 8.27 ms at 10⁶×. The
last is deterministically clamped by adaptive step size: 77,987.84 simulated
seconds in 0.321 wall seconds, not a sustained million-fold promise.
External rails gravity/contact guards are included. The separate debris
case uses two promoted bodies and no vessel, isolating force/integration
work from vessel collision candidates. No evidence currently justifies
parallel force summation, block timesteps, or GPU authoritative physics.

Approach and aftermath snapshots were inspected at physical 2400×1350,
scene 1600×900, Mesa Intel RKL GT1. Both report no GL errors. Snapshot
readback is not performance evidence. Demo cosmetics are bounded at 512
dust points, a two-second flash, and a 120-second lifetime; they reconstruct
from saved impact time and do not affect simulation. The crater and surviving
vessel persist through reload. Noah's interactive acceptance remains open;
the earlier 13b twelve-frame hitch investigation also remains open.

### Physical impact hazards follow-up (2026-09-30)

- [x] Spawn 64 seeded physical rocks at the impact site, reserving merger
  mass and applying recoil through the existing transaction API.
- [x] Keep cyan hazard markers and low-poly rocks independent of cosmetic
  density, brightness and effect toggles; no debris–debris collisions.
- [x] Exercise swept ship contacts with H (explicit demo intercept), surface
  consumption, mass/momentum accounting and exact save/load continuation.
- [x] Preserve readable bounded work: post-impact demo stays at 1× while
  hazards remain; pause and report on a ship hit. Damage policy is game-owned.

Evidence: full Release suite 1,064 passed / three skipped; live GL `hazards`
snapshot retains physical markers with effects disabled, no GL errors.
`docs/performance/phase13c-hazards.json` captures this run. The 64-rock warm
sample is mainly rails/free-flight (p95 0.0025 ms/tick here), not proof of
near-ship collision performance or a frame-rate guarantee. The pre-existing
2,048 integrated-particle stress sample remains a separate measurement.


## Phase 13d implementation and regression evidence — 2026-09-30

Noah approved the concrete interfaces and save v10. The fixed vocabulary,
latched triggers, transactional effects, single-window lifecycle, disk-to-moon
consumption and tidal diagnostics are implemented. Demo.Phase13d loads JSON,
keeps the current world on failed reload, stages an asteroid intercept and
provides a prograde escape burn during the Newtonian intruder encounter.
The physical capture radius is independent of its screen marker. Craters and
the intruder persist. Authoring/controls: [EVENT-AUTHORING.md](EVENT-AUTHORING.md).

`phase13d-events.json` checks exact pending/running/resolved save continuation
and identical final save hashes at requested warp 1, 100 and 1,000,000. The
staged interception approaches within 0.209 m. The warm 512-tick window sample
records p95 0.0103 ms and maximum 0.7407 ms; the cold maximum is 91.4361 ms
(one sample above 50 ms). A final verification repeat is also retained in
`phase13d-events-final.json`: cold maximum 187.7886 ms. This includes a first
event/preflight cost and is
not a graphical frame-rate guarantee. No work is discarded to hide that spike.
Low/high snapshots at 200 seconds produce identical authoritative saves and
GL NoError. Full Release verification: 1,104 passed, three evidence generators
skipped. Interactive acceptance remains open.

The eleven existing graphical scene/warp combinations were rerun against
this integration: `docs/performance/phase13d-regression/`, 10 seconds × one
run each, 1920×1080 output / 1280×720 scene, Intel i7-11700K and Mesa Intel
RKL GT1. These are regression captures, not the full 60-second × three-run
performance acceptance matrix. Some early captures overlapped build/headless
verification work; do not use them for isolated before/after speed claims.
Recorded frame maxima range 73.261–120.799 ms; all >50 ms spikes remain in
raw reports, including reload/aftermath. The original hitches and full-length
performance gate are still open. No GPU physics or additional dependencies
were introduced. Reproduce the short run with:

```sh
xvfb-run -a python3 tools/capture_phase13b.py --window --seconds 10 --runs 1 --output docs/performance/phase13d-regression
```

The subsequent full-length measurement pass is recorded below. Interactive
acceptance and the remaining hitch investigations stay separate from the
steady frame-time gates.

## Performance cleanup evidence — 2026-10-01

The [detailed report](performance/2026-10-01-REPORT.md) retains the full
eleven-condition baseline (33 isolated 60-second runs), targeted after captures
for orbit/ring, and three 60-second runs of repeated authored encounters with
mid-window reload and aftermath. All steady p95/p99 gates pass on the recorded
development machine. This is not a minimum-spec certification or a claim that
all hitches are resolved: the baseline has 41 frames over 50 ms, and targeted
after captures retain nine, including the first save/load verification call.
Invalid authoring reload is measured separately with live-world preservation.

Cold intruder startup improves from 88–116 ms to 31–42 ms across three fresh
processes by restoring the preflight snapshot without an outer JSON round trip.
One global prediction pass reduces the synthetic 32-body/16-vessel transaction
from about 36 s to 1.2 s. Terrain bounds skip unrelated generation changes while
retaining same-count crater eviction and reload invalidation. Orbit translation
scratch reduces bytes/render by 87% in orbit and 44% in the ring scene.

Terrain selection/build measurements do not justify worker preparation; the
existing patch budget remains. No GPU physics, parallel force summation,
block timesteps or compute-particle rewrite is warranted by this evidence.
Their tasks remain conditional. The remaining hitch/large-transaction work is
explicitly listed in execution step 2 above.

Release verification: 1,115 passed, three reference generators skipped. Pending,
running and resolved typed snapshots match JSON restoration and continuation;
event and bulk-transaction save hashes match before/after. Ring, meteor and
aftermath fixed-input replays are byte-identical to the retained baseline.
The failure-path capture also exposed and fixed an uncaught demo reload
InvalidDataException, with a regression covering diagnostics and resume.

## SOI prediction follow-up — 2026-10-01

The [SOI report](performance/2026-10-01-SOI-REPORT.md) records nine bulk commits
per build, with median time reduced from 1,328 ms to 381 ms. Conservative radial
rejection and prepared position evaluation preserve scan spacing and exact
position arithmetic. Promoted children continue to use live integrated states.
All transaction saves and authored event boundaries/final saves match the
preceding build. Release verification: 1,129 passed, three skipped.

Cold save/load was investigated first. Generated JSON metadata reduced allocation
but did not reliably reduce cold latency, so that prototype was discarded.
The report retains those measurements. Hitch work and the remaining large-commit
cost stay open; no new graphical or minimum-hardware acceptance is claimed.

## First reload preparation — 2026-10-01

The [reload report](performance/2026-10-01-RELOAD-REPORT.md) measures first
mid-encounter save/load/verification at 104–108 ms without preparation and
15–22 ms with it. The demo pays 129–143 ms at startup to validate a persistence
round trip without advancing or replacing the live world. This is a scheduling
tradeoff, not reduced total CPU work. Captured saves and continuation match.

All 1,130 tests pass through the existing xUnit runtime using the new in-process
runner, with three skipped generators. VSTest sockets and graphical display
access were unavailable in this restricted session. The expanded graphical
trace still needs a real capture; no new frame-rate or hardware acceptance is
claimed. Remaining bulk transaction cost is unchanged by this slice.

### Final CPU work and acceptance handoff — 2026-10-01

The [final performance report](performance/2026-10-01-FINAL-PERFORMANCE-REPORT.md)
records conservative speed-bounded SOI sample rejection. The original repeated
time-addition grid is preserved; active n-body children and ill-conditioned
inputs retain the preceding evaluations. Nine bulk commits per build retain
identical saves. Median falls from 294.70 ms to 9.38 ms; final warm commits are
8.6–10.1 ms and cold commits 33.1–40.1 ms. Ten additional original-scan/fallback
cases pass; the complete Release suite is 1,140 passed, three skipped.

The final CPU matrix completes all eleven conditions at three 60-second runs
each, with zero simulation calls above 50 ms. Authored boundaries, warp-varied
outcomes and 18 reload continuations remain identical. The dedicated collision
capture retains its 47.45 ms maximum rather than hiding the cold/event cost.
Raw reports, assembly hashes and the complete CPU table are linked in the report.
Conditional GPU compute, terrain workers, parallel prediction/forces and block
timesteps are reviewed and deferred on measured costs.

Final graphical tracing now covers the older scene matrix as well as authored
encounters. Both wrappers count omitted hitch details and retain overlapping
GC/callback costs. This session cannot open a display, so the only remaining
execution checkbox is final graphical hitch capture/investigation. Run
`python3 tools/capture_performance_final.py --window --output /tmp/space-final-window`
on a working display, then perform the visual acceptance checklist in the report.
The final performance/minimum-spec targets still require recorded modest hardware
and user acceptance; the CPU evidence does not claim those targets are met.


### Following milestone — 2026-10-02

Noah authorized the [unified flight sandbox and sized-parts foundation](PLAN-FLIGHT-SANDBOX-AND-PARTS.md).
That plan carries forward the one-body-per-connected-craft performance policy.
Its implementation does not close the outstanding graphical/hardware evidence
requirements above or alter the decision to defer GPU physics work.
