# Radial craft headless check — 2026-10-03

Command: `dotnet demos/Demo.Sandbox/bin/Release/net10.0/Demo.Sandbox.dll --verify`
Release, default sandbox 0.02 s engine tick. Each sample follows 100 warmup ticks,
then measures 500 fueled ticks (10 simulated seconds), excluding setup and mesh
uploads. The craft has 19 parts, 18,208 model triangles, one connected vessel;
four radial cuts and a later axial cut leave six vessels. Save continuations and
both staging operations passed. Each sample starts a fresh surface flight.

| Sample | 500-tick batch ms | ms/tick |
| --- | ---: | ---: |
| 1 | 63.0138 | 0.1260 |
| 2 | 62.5677 | 0.1251 |
| 3 | 83.2971 | 0.1666 |

This is a small implementation smoke measurement, not the previous performance
matrix and not a minimum-spec claim. No graphics/context or GPU timing is included.
The final sandbox check reported verified=true, launch altitude 1997.8165578312473 m,
touchdown speed 93.14793055272506 m/s, event time 600 s and one crater in its separate
baseline scenario. Timing is environment-sensitive; rerun with `--verify`.
