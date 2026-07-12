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
