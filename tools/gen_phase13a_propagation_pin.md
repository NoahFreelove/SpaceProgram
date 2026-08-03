# Phase 13a propagation pin — provenance

Generator: `Engine.Sim.Tests.Phase13aPropagationPinTests.Generate`
(`tests/Engine.Sim.Tests/Phase13aPropagationPinTests.cs`) — the house
"skipped-generator" pattern (`AttitudeEvidence.Generate`,
`LegacyIntegratorGoldenTests.Capture`): a `[Fact(Skip = "...")]` temporarily
flipped to `[Fact]`, run once, and read from the assertion-failure text.

- **Source commit:** `fc13a9c` (`git rev-parse --short HEAD`, pre-13a main —
  no `src/` changes have landed since; this is unmutated `CelestialBody`
  propagation).
- **Date:** 2026-08-02.
- **System file:** `demos/Demo.Phase11/system.json`, resolved via the
  Content-link the test project already uses
  (`AppContext.BaseDirectory/testdata/phase11-system.json`, same path
  `SystemValidationTests` reads).
- **Clock:** `SimClock(fixedDeltaTime: 0.02)` — the dt convention every
  other `Engine.Sim.Tests` test uses.
- **Time:** advanced by exactly `157_788_000_000` ticks
  (`3155760000.0 s / 0.02 s`, an exact integer — `ticks * dt` reproduces
  `3155760000.0` to the bit), i.e. 100 years of sim time, reached via
  `SimClock.Advance(ticks)`, never `t += dt` (Invariant 5).
- **Evaluation:** `CelestialBody.AbsoluteState(timeSeconds)` — the existing
  parent-chain composition helper (Invariant 3) — for every body in
  `StarSystem.Bodies`, at `clock.CurrentSeconds`. No new composition logic
  was written for this pin.
- **Formatting:** each `double` printed via `double.ToString("R",
  CultureInfo.InvariantCulture)`, pasted verbatim as C# double literals into
  `UnmutatedSystem_100YearPropagation_BitIdenticalToPhase12`, compared via
  `BitConverter.DoubleToInt64Bits` (exact bits, no tolerance).

## Command used

```
dotnet test tests/Engine.Sim.Tests --filter "FullyQualifiedName~Phase13aPropagationPinTests.Generate"
```

## Captured output (commit fc13a9c, dt=0.02, t=3155760000 s)

```
=== Phase 13a propagation pin — measured on this machine ===
ticks = 157788000000, dt = 0.02, t = 3155760000
Helios: P=(0, 0, 0) V=(0, 0, 0)
Hermia: P=(37282463811.708496, -7650637614.332462, 51733368054.17964) V=(29813.049897534405, -215.656763712484, -30856.54571741518)
Venera: P=(-18521774237.108784, 2604851919.896756, -72025701854.28255) V=(-41010.87257616186, 2066.6653304183587, 10543.881563917912)
Terra: P=(-24602058007.2019, 0, -145031894334.23483) V=(-29854.123821906058, 0, 5093.350282610124)
Luna: P=(-24310122528.753265, -33074633.46026846, -145255338401.3503) V=(-30529.16656639339, 7.4715651161006775, 4276.6069495072825)
Selene: P=(-24547783089.36369, -31470063.58028205, -144929066653.51413) V=(-28298.58243708255, -290.33143935888864, 4203.116426092699)
Ares: P=(89557051654.9382, 2148068810.259923, -207675785335.67755) V=(-21328.382577022767, 768.8164728381709, -11654.644997125404)
Zeus: P=(-766068019661.7704, 18350440264.2177, 281695497761.3489) V=(4351.752656059602, -48.90023696691765, 11649.445414235208)
Io-like: P=(-766233001107.918, 18350090330.911373, 282084312441.17804) V=(20307.513801092264, -54.92957487925628, 18348.707952476652)
```

To regenerate: flip `Generate` from `[Fact(Skip = "...")]` to `[Fact]`, run
the filter above, copy the failure-message constants into
`UnmutatedSystem_100YearPropagation_BitIdenticalToPhase12`, then flip
`Generate` back to skipped.
