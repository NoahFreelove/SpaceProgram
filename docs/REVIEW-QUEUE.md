# REVIEW-QUEUE — decisions awaiting the architect

While Noah is AFK the contractor proceeds phase-by-phase without blocking on
per-phase interface approval (authorized 2026-07-11). Every decision that
would normally gate on review is logged here instead. Anything rejected gets
reworked; reported bugs become failing tests first, as always.

## Awaiting Noah

### Phase 1 — visual acceptance (code complete, tests green)
- Run `dotnet run --project demos/Demo.Phase1`. Press **O** for the
  acceptance auto-orbit (5 m circle around a cube), **1**/**2** to switch
  between the 1e8 m and 1e11 m cubes. Watch for position/depth jitter.
- Demo choice to ratify: sun radius shrunk to 5e7 m so the contract's
  (1e8, 0, 0) acceptance point sits outside the sun (real radius 6.96e8
  would swallow it). Real system data arrives via Phase 2 JSON anyway.

### Phase 2 — interfaces implemented without prior review (queued)
Public surface: `OrbitalElements`/`OrbitalState`, `KeplerSolver`,
`OrbitalMechanics`, `CelestialBody`, `StarSystem` (+JSON schema), `Vessel`,
`TimeWarp`. All acceptance tests pass (a: bit-identical after 100 y warp;
b: 1e-12 round-trips at e = 0.0001/0.1/0.9/1.5/3.0; c: SciPy hyperbolic
reference at 1e-9). Decisions to ratify or veto:
1. **Warp semantics**: FixedTick advances the SimClock by warp-many ticks
   (integer ladder 1…1e6). Phase 0's IEngineApp doc said "exactly 1 tick";
   propose amending that sentence to "a whole number of ticks (1 at no warp)".
2. **Frame mapping**: orbital math in textbook Z-up, one boundary mapping
   orbital (x,y,z) → world (x,z,−y); ecliptic = world X–Z plane
   (PRECISION.md §11). Pinned by FrameConvention test.
3. **Parabolic band |e−1| < 1e-9 rejected** (throws) rather than special-cased.
4. **Degenerate conventions**: circular → ω=0; equatorial → Ω=0; documented
   §11. Round-trip at e=1e-4 asserts the well-conditioned ω+M sum rather than
   the individually ill-conditioned angles (state reproduction still 1e-12).
5. **JSON schema**: orbit μ not in the file — inherited from parent body.
   `mu`, `radius` required per body; `raan`/`argPe` property names.
6. **Vessel.Orbit has no setter** until Phase 4's mode chokepoint exists.

### Phase 3 — implemented, visual acceptance queued (with Phase 1's)
- Run `dotnet run --project demos/Demo.Phase3`. Acceptance: (1) focus
  "Eccentra" (e=0.95), zoom to periapsis — smooth curve, no segmentation;
  (2) zoom out to full system, drag the view — orbit lines pixel-stable.
  Tab cycles focus; , . / control warp.
- Decisions to ratify: uniform-E orbit sampling with cached parent-relative
  shapes (PRECISION.md §14 — including an honest correction of my first
  "density" claim); orbit lines depth-test but don't depth-write; MapCamera
  lives in Engine.Platform; labels/Ap-Pe markers are ImGui screen-space
  (per contract).
