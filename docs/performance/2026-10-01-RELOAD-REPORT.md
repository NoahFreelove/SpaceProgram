# First reload preparation — 2026-10-01

Demo.Phase13d now checks an initial save/load round trip before interactive
simulation starts. In the final headless captures, first mid-encounter
save/load/verification falls from **104–108 ms to 15–22 ms**. Preparation costs
**129–143 ms at startup**. This moves one-time serializer/JIT work out of play;
it is not a reduction in total startup-plus-reload CPU work.

## Behavior and scope

Preparation serializes the initial world, restores an independent copy, and
checks byte equality on re-save. It never advances simulation, replaces the live
world, writes a file, or preplays an encounter. It runs once per app instance,
before renderer initialization and the first tick. Resetting the scenario does
not repeat preparation. Engine.Sim, the public APIs and save schema v10 are
unchanged; the earlier generated-serializer experiment remains discarded.

Only initial-world serialization paths are prepared. Data first introduced by
an encounter can still require initialization, so reload is not promised to be
free of all cold work. This slice applies to Demo.Phase13d; it does not silently
change startup behavior in every historical demo.

## Captures

Intel i7-11700K, approximately 32 GB RAM, Ubuntu 26.04, .NET 10.0.12. Each
variant uses three fresh processes with three sequential worlds per process.
Cold and prepared processes alternate, with no agent builds/tests running
alongside captures. Both variants run the same final binary. They differ only
in whether the initial preparation method is called.

The fixture advances one tick at a time to tick 3500 (70 simulated seconds),
while the authored n-body window is active. Save, load and verification re-save
are measured separately; the table sums those three intervals. World creation,
disk I/O and rendering are excluded. Each original/restored pair then advances
to tick 19000 and must save identically. First-use work is retained, and no
timing sample is removed.

| First world in fresh process | Cold reload, ms | Prepared reload, ms | Preparation, ms |
| --- | ---: | ---: | ---: |
| 1 | 108.19 | 21.63 | 137.33 |
| 2 | 103.97 | 22.01 | 128.50 |
| 3 | 105.51 | 14.63 | 143.18 |

Median first reload work falls from 105.51 ms to 21.63 ms, approximately 80%.
This is a CPU component measurement, not a frame-rate claim or F9 disk-latency
measurement. All 18 worlds have the same tick-3500 save hash
`F4251E945A65D65298B8B9DEB6BF2EF633DF916784C03BFF636EF0D954E58145`
and final hash
`94DACFB66149D0AC70A16E5803EED1B76A11491E94A8538D401C90D2963078DD`.
The final hash also matches the preceding SOI report.

Raw reports: [comparison and binary hashes](2026-10-01-reload/comparison.json),
[cold process 1](2026-10-01-reload/cold-1.json),
[prepared process 1](2026-10-01-reload/prepared-1.json). Processes 2 and 3 use
the corresponding `-2` and `-3` filenames in the same directory. Each report
includes the two subsequent warm worlds and allocation counts.

## Hitch tracing and remaining acceptance

The graphical harness now records first reload duration, a reload distribution,
and startup preparation time separately from total initialization. Hitch records
also include frame-update CPU time, complete preceding render-callback time,
reload time, GC pause/collection deltas and approximate allocations. The remaining
frame interval is explicitly unattributed: window-loop work, buffer presentation,
scheduling or other gaps need further evidence. GC pauses may overlap measured
callbacks; reload time is already included in simulation-call time. These are
not additive timing buckets. The existing 128-record cap and omitted count remain.

Graphical capture could not connect to either the Wayland or Xvfb/X11 display in
this restricted session. The [final attempt](2026-10-01-reload/graphical-attempt.txt)
is retained. New frame-level tracing is compiled but has no fresh graphical
capture yet. The previous graphical gates are not a validation of this change,
and the remaining >50 ms frame investigation stays open.

## Correctness verification

**1,130 passed, three reference generators skipped, zero failed.** VSTest's
local TCP listener was denied by the sandbox, so the existing xUnit packages ran
all four assemblies through their in-process discovery/execution APIs instead.
The small [runner](../../tools/TestRunner.InProcess/README.md) adds no packages,
does not filter tests, and fails on an empty assembly or infrastructure error.
OpenAL Soft used its null output backend because the desktop audio server was
inaccessible; these results are not physical-audio acceptance.
[Test output](2026-10-01-reload/tests.txt) records every assembly total.

The new regression checks live-world identity and saved bytes, pending-event
count/tick, preparation idempotence after time advances, and full encounter
continuation through reload against an independently restored reference.

```sh
dotnet build demos/Demo.Phase13d -c Release
dotnet demos/Demo.Phase13d/bin/Release/net10.0/Demo.Phase13d.dll --profile-reload /tmp/cold.json
dotnet demos/Demo.Phase13d/bin/Release/net10.0/Demo.Phase13d.dll --profile-reload-prepared /tmp/prepared.json

# Requires a working graphical session; run sequentially in fresh processes.
dotnet demos/Demo.Phase13d/bin/Release/net10.0/Demo.Phase13d.dll --benchmark-window-cold 60 3 /tmp/window-cold.json
dotnet demos/Demo.Phase13d/bin/Release/net10.0/Demo.Phase13d.dll --benchmark-window 60 3 /tmp/window-prepared.json
```

Normal play uses preparation automatically:
`dotnet run --project demos/Demo.Phase13d -c Release`.
