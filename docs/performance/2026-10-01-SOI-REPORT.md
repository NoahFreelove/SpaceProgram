# SOI prediction follow-up — 2026-10-01

The 32-body/16-vessel transaction now takes **293–606 ms**, versus
**1,228–1,420 ms** on the retained `91c3acc` build. Across nine commits per
variant, median time falls from **1,328 ms to 381 ms (71% less)**. This remains
too expensive for a single interactive frame. No parallel physics, larger
timesteps, public API changes or save-format changes were introduced.

## What changed

Child SOI prediction first checks whether the two complete orbital radial
ranges are separated by more than the child SOI plus a rounding allowance.
Clearly disjoint bounded rails ellipses skip the scan. Tangencies, open conics,
promoted bodies and extreme numeric scales retain it. The argument and guard
are recorded in PRECISION §55.

Retained scans reuse a local prepared position evaluator. Orbital basis, mean
motion, validation and shape factors are fixed for each conic; the scan no
longer repeats them or calculates unused velocities at every sample. Position
expressions, Kepler solvers, sampling grid, child ordering and tick bisection
are unchanged. Active n-body children still use live window states. This does
not change or claim to repair the existing coarse-scan sampling limitations.

## Measurements and equivalence

Same development hardware as the preceding report: Intel i7-11700K, roughly
32 GB RAM, Ubuntu 26.04, .NET 10.0.12. These are headless CPU captures; no GPU or
frame-rate claim. No agent build/test ran alongside the final measurements.
Three fresh processes per transaction variant each construct three worlds.
First-world JIT costs remain included; no forced garbage collection or timing
outlier removal. Repeats after the initial pair were before/after alternated.

| Capture | Before, ms | After, ms |
| --- | --- | --- |
| Process 1, three worlds | 1327.85 / 1283.19 / 1228.24 | 605.96 / 473.87 / 381.08 |
| Process 2, three worlds | 1420.26 / 1333.08 / 1283.80 | 385.71 / 294.80 / 293.19 |
| Process 3, three worlds | 1393.83 / 1402.16 / 1319.50 | 380.93 / 295.03 / 299.05 |

The fixture is unchanged: 32 new bodies with μ=1e16, 16 registered vessels,
and the same broad eccentric vessel orbits. Allocation is essentially unchanged
(roughly 107 KB warm, 141 KB first commit). The improvement is CPU work avoided.
All 18 final saves retain SHA-256
`4093CAD2297692C5704F1930229DFDE1BEE08795E69CCAC0D23F9D18E2D72C8B`,
with two pending events in each run. Save equality alone does not compare future
event times; the scan regression and authored continuation provide that check.

Three authored worlds before and after preserve every recorded boundary and
final save hash `94DACFB66149D0AC70A16E5803EED1B76A11491E94A8538D401C90D2963078DD`.
Boundaries remain ticks 500, 2059, 3000 and 18000. Cold maxima in these fresh
captures are 55.53 ms before and 57.54 ms after, both at the first encounter:
this optimization is not evidence that cold-event hitches are solved.

Raw captures and assembly hashes: [comparison](2026-10-01-soi/comparison.json),
[transactions before](2026-10-01-soi/transactions-before.json),
[transactions after](2026-10-01-soi/transactions-after.json),
[events before](2026-10-01-soi/events-before.json),
[events after](2026-10-01-soi/events-after.json).
Transaction repeats use `-2` and `-3` filename suffixes in the same directory.
The graphical matrix was not repeated for this headless-only change.

## Cold serialization investigation

The earlier first-reload hitch motivated two private SaveGame source-generation
experiments before the SOI work. Both used nested System.Text.Json contexts for
the existing save DTO graph, separate strict write/permissive read options, and
the same body-tree validation. One generated metadata only; the other also
generated serialization code. Each used three fresh processes, three sequential
worlds each, with the existing `--profile-preflight` component harness.

| First call in each process | Original | Metadata only | Metadata + writer |
| --- | --- | --- | --- |
| Save range, ms | 75.10–119.60 | 92.28–112.27 | 116.31–159.47 |
| Load range, ms | 44.90–89.09 | 22.28–25.48 | 30.57–43.31 |

Generated metadata reduced first-save allocations from about 1.5 MB to 0.36 MB,
but did not reliably reduce the cold save/reload latency. The prototypes were
discarded; production SaveGame is unchanged. These exploratory, sequential
captures do not establish a universal ranking of serialization strategies.
Raw results are retained under `2026-10-01-save/`: `before-*`, `metadata-*`,
and `generated-*`. The source-generation experiments are not shipping code.
Cold serialization and unexplained graphical hitches remain open roadmap work.

## Verification and reproduction

Release suite: **1,129 passed, three reference generators skipped, zero failed**.
Fourteen new cases cover bit-identical prepared positions, original-scan
equivalence with real hits and rejects, tangent/rounding guards, eccentric
shells and promoted-body fallback. Existing exact-tick SOI handoffs, transactions,
n-body integration, save/load and debris regressions remain green. Some supported
near-parabolic inputs hit the pre-existing Kepler convergence refusal; the new
position path preserves the exception type/message rather than changing it.

```sh
dotnet test SpaceProgram.slnx -c Release
dotnet build demos/Demo.Phase13d -c Release
# Run captures sequentially, with no competing builds/tests.
dotnet demos/Demo.Phase13d/bin/Release/net10.0/Demo.Phase13d.dll --profile-transactions /tmp/transactions.json
dotnet demos/Demo.Phase13d/bin/Release/net10.0/Demo.Phase13d.dll --profile-events /tmp/events.json
dotnet demos/Demo.Phase13d/bin/Release/net10.0/Demo.Phase13d.dll --profile-preflight /tmp/preflight.json
```

The next performance work is still cold save/load and hitch attribution, plus
further bounded prediction work for bulk transactions. No new evidence here
justifies GPU-authoritative simulation or parallel force evaluation.
