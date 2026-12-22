# Final CPU performance work — 2026-10-01

Large body transactions now take **8.6–10.1 ms warm**, with first commits
at **33.1–40.1 ms**, versus **279–359 ms** immediately before this change.
Median across nine commits falls from **294.70 ms to 9.38 ms (96.8% less)**.
This completes the measured bulk-prediction optimization on this machine.
Final graphical hitch attribution, visual acceptance and modest-hardware
certification remain for the end-of-work acceptance pass.

## Implementation and correctness

The child-SOI scan reuses its existing maximum orbital speeds to exclude
future samples while relative separation cannot shrink enough to reach the
child. The original time grid is preserved by performing every repeated
addition; only position calculations known to be unnecessary are omitted.
No jump by a multiple of the step, changed timestep, parallel force ordering,
save-format change or public API change is involved. PRECISION §57 records
the rounding allowances and the restricted domain. Active n-body children,
open/near-parabolic conics, extreme scales and large or cancelling phase
inputs retain the preceding scan path.

Ten additional test cases compare frozen original scans, late entries,
almost-tangent boundaries and fallback cases. The Release suite passes
**1,140 tests, three reference generators skipped, zero failed** through
xUnit's in-process executor because VSTest's local socket is unavailable.
Audio tests use OpenAL Soft's null output backend. The full solution builds;
existing XML-documentation/analyzer warnings are recorded in the build log.

## Transaction measurements

Fixture: atomically add 32 bodies around the root with 16 registered vessels,
including broad eccentric orbits. Three fresh processes per variant, each
with three sequential worlds. First-world JIT costs remain included. Baseline
was captured before implementation; final runs were made after build/tests,
with no competing agent builds/tests or forced GC. Timings are headless CPU
commit durations, excluding disk, rendering and save hashing.

| Process | Before, ms | Final, ms |
| --- | --- | --- |
| 1 | 354.76 / 304.99 / 294.70 | 37.45 / 8.65 / 8.58 |
| 2 | 358.66 / 283.03 / 279.34 | 33.10 / 8.98 / 9.38 |
| 3 | 335.65 / 281.62 / 283.03 | 40.09 / 10.06 / 8.76 |

All 18 saves retain SHA-256
`4093CAD2297692C5704F1930229DFDE1BEE08795E69CCAC0D23F9D18E2D72C8B`,
with two pending events. The optimization avoids CPU work; it does not claim
allocation reduction. The earlier SOI report's slower median came from
separate runs; this table uses the fresh baseline captured for this slice.

## Final event, reload and integration checks

Three fresh authored-event processes, three worlds each, retain ticks
500, 2059, 3000 and 18000 and final SHA-256
`94DACFB66149D0AC70A16E5803EED1B76A11491E94A8538D401C90D2963078DD`.
First-world maximum simulation ticks are **36.9–40.0 ms**; no tick exceeds
50 ms in these nine worlds. This is not a graphical-frame claim.

The production n-body collision still contacts at tick **3701**, with maximum
energy drift **1.47e-14** against the 1e-8 gate. Save/reload continuation
matches exactly. Collision-call p95 is **4.58 ms**, with maximum **47.45 ms**;
the maximum is retained and can still exceed a frame budget once rendering
is added. The 2,048 integrated-particle case has warm p95 **5.14 ms**
per tick and **7,600 bytes/tick**. Sparse 32-body window call p95 is
**0.063 / 0.514 / 6.83 ms** for requested 1× / 100× / 10⁶×. Requested warp
remains subject to physical clamps. These sparse windows are not a promise
about 32 simultaneous close contacts or unlimited populations.

Authored-event verification retains identical final saves at requested
1×/100×/10⁶× and a **0.209 m** closest interception. Its warm window p95 is
**0.0133 ms/tick**. Rejected event authoring preserves the live world.
First prepared reload work is **10.5–12.2 ms**, versus **70.9–87.5 ms cold**,
with **90.8–110.1 ms** preparation reported separately. This is the existing
startup scheduling tradeoff; total CPU work is not reduced by preparation.
All 18 reload worlds preserve saved state and continuation.

Hardware: Intel i7-11700K, roughly 32 GB RAM, Ubuntu 26.04, .NET 10.0.12.
No GPU timing or minimum-spec claim is made by these headless captures.

## Conditional work and final acceptance

No current evidence justifies GPU-authoritative physics, parallel force
evaluation, block timesteps, GPU cosmetic-particle compute or terrain worker
jobs. Existing graphical evidence places ordinary GPU p95 around 1 ms;
terrain selection/build CPU costs were already bounded and inexpensive.
The final CPU checks keep force/debris work within the recorded development
machine's available budget. These conditional tasks are reviewed and deferred;
reopen them when a measured game scene exceeds its budget. Cosmetic quality
controls and authoritative object caps remain the scaling mechanism.

This session still cannot open a GLFW display, including an Xvfb/X11 attempt.
The failed attempt is retained. Consequently, old graphical hitches are
**not declared resolved**, and the expanded reload/GC/callback tracing still
needs its first graphical validation. Historical maxima remain in their raw
reports. Initialization and first-event costs are retained, not discarded as
warmup outliers. User visual acceptance remains separate from unit tests.

Final captures are orchestrated by `tools/capture_performance_final.py`.
It runs sequentially, saves failure logs, records assembly hashes, refuses
to overwrite evidence and leaves an incomplete manifest if a capture fails.
The CPU matrix completed eleven conditions, each three 60-second runs, with
**zero simulation calls above 50 ms**. Its largest call is 31.16 ms during
disruption. Largest p95 is 2.22 ms in the ring at requested 100×. All capture
commands succeeded and the binary hashes matched before the tracing rebuild.
The [complete matrix table](2026-10-01-final-cpu/matrix-summary.md) retains
every worst call and effective warp. Headless terrain measurements cover
simulation state only; terrain meshing/rendering requires the graphical pass.

```sh
# Interactive visual acceptance
dotnet run --project demos/Demo.Phase13d -c Release
dotnet run --project demos/Demo.Phase13c -c Release

# Final graphical matrix, including cold/prepared authored reloads (~39 min)
python3 tools/capture_performance_final.py --window --output /tmp/space-final-window
python3 tools/summarize_performance.py /tmp/space-final-window/matrix
python3 tools/summarize_performance.py /tmp/space-final-window

# Repeat final CPU captures (~33 min), using a fresh output directory
python3 tools/capture_performance_final.py --output /tmp/space-final-cpu
python3 tools/summarize_performance.py /tmp/space-final-cpu/matrix --headless
```

For a quick functional capture, add `--seconds 2 --runs 1`; that does not
count as performance acceptance. Restore existing packages first if needed;
the capture script's build uses `--no-restore`. Keep other builds/tests closed
during measurements. The graphical summary excludes headless reports and the
CPU summary labels simulation calls explicitly.

The Phase13b graphical wrapper now also retains up to 128 detailed >50 ms
frame traces, with simulation/render/update callback times, approximate
allocation, overlapping GC pauses and debris-work counts. Omitted details
are counted explicitly. This diagnostic addition was authored while the CPU
matrix ran and compiled afterward; the matrix's recorded binaries remain
its source of truth. The final solution build has zero warnings/errors and
all 1,140 tests pass again. A [post-tracing smoke suite](2026-10-01-tracing-smoke/manifest.json)
passes all eleven two-second conditions and the fixed event/reload/transaction
checks; these short timings are not acceptance evidence. All final binary
hashes match, and Engine.Sim is byte-identical to the full CPU matrix. Neither
graphical wrapper has been validated on a working display in this session.

For visual acceptance, exercise low/high quality, partial sun eclipse,
impact-facing glare falloff, camera/origin motion, encounter warp clamps,
slash-to-1×, mid-event F5/F9, and persistent aftermath. Inspect authored
`hitches` for reload, GC and callback costs; reload is included in simulation
time and GC can overlap callbacks. Investigate remaining >50 ms frames before
claiming acceptance. Confirm the target on a recorded modest reference machine.

Evidence: [final CPU manifest](2026-10-01-final-cpu/manifest.json),
[baseline transactions](2026-10-01-bounded-scan/transactions-before-1.json),
[final transactions](2026-10-01-final-cpu/transactions-1.json),
[collision](2026-10-01-final-cpu/verify-13c.json),
[authored events](2026-10-01-final-cpu/verify-13d.json),
[tests](2026-10-01-bounded-scan/tests.txt),
[display failure](2026-10-01-bounded-scan/graphical-attempt.txt).
All process repeats are retained in the linked directories. Preliminary
bounded-scan measurements and an interrupted capture before tightening the
phase guard are retained separately; they are not final acceptance evidence.
