# PROPOSAL — Atmospheres & Landing (new engine scope, awaiting ruling)

Drafted 2026-07-12 from Noah's ask: atmospheric resistance ("burning up",
hard to leave), huge gas-giant atmospheres, and landing on the starting
planet. None of this is in the contracted Phase 0–6 plan, so nothing gets
built until Noah rules on this proposal (Invariant 10 + interface-first
workflow). Proposed slot: **Phase 7**, after an intentionally small
Phase 6.

## A. Atmosphere model (Engine.Sim, headless)

```csharp
/// <summary>Per-body atmosphere, loaded from the system JSON. Exponential
/// density profile: rho(h) = SeaLevelDensity * exp(-h / ScaleHeight),
/// treated as zero above TopAltitude.</summary>
public readonly record struct AtmosphereModel(
    double SeaLevelDensity,   // kg/m^3 at h = 0 (body radius)
    double ScaleHeight,       // meters
    double TopAltitude,       // meters; rails permitted only above this
    string Composition);      // opaque tag for game-side display; the
                              // engine does no chemistry

public sealed partial class CelestialBody
{
    public AtmosphereModel? Atmosphere { get; }   // null = airless
    public double AtmosphericDensityAt(double altitudeMeters);
}
```

Gas giants: `radius` in JSON stays the renderable "surface" (1-bar
reference); there is no landable surface — game-side rules decide what
happens deep inside (the engine just reports density; it never destroys
vessels).

## B. Drag (PHYSICS mode only)

- `Vessel` gains `DragArea` (Cd·A product, m², game-supplied).
- RK4 acceleration adds `−0.5 · rho · |v| · v · DragArea / mass` —
  velocity-dependent, which RK4 already handles; mass depletion composes.
- **v1 simplification: static atmosphere** (air does not co-rotate,
  because bodies do not rotate in this engine yet). Honest consequence:
  no rotation-assisted launches, no re-entry heating asymmetry. Body
  rotation (spin axis, sidereal day, co-rotating drag, moving launch
  sites) is a separate, larger amendment — flagged as open question 2.
- Heating stays game-side; the engine exposes per-tick `DynamicPressure`
  (½ρv²) and a Sutton-Graves-style heat-flux proxy (∝ √ρ·v³) on the
  physics state so the game can implement burning up.

## C. Rails interaction (the architectural core)

Analytic Kepler propagation cannot represent drag, so:
- A rails orbit dipping below `TopAltitude` gets an exact-tick
  **atmosphere-entry event** from the Phase 5 predictor/scheduler (same
  machinery as SOI events); the Invariant-7 chokepoint force-switches the
  vessel to PHYSICS at that tick.
- PHYSICS→RAILS is rejected while inside an atmosphere.
- The physics warp clamp (4×) applies throughout — matches the "hard to
  leave" feel Noah wants without new warp rules.

## D. Landing (surface = the sphere, v1)

- Terrain v1 is the analytic sphere at `CelestialBody.Radius` — no
  terrain meshes (stays out of scope permanently unless re-contracted).
- The chokepoint gains a third mode: **LANDED** — parent-relative
  position frozen, zero body-relative velocity, valid at any warp
  (analytic, like rails), byte-identical through save/load (Phase 5
  schema gets a version bump).
- Touchdown: in PHYSICS, `r ≤ Radius + ε` with impact speed below a
  threshold → chokepoint switches to LANDED; above threshold the engine
  emits an impact event and the game decides destruction.
- Takeoff: LANDED + thrust command → PHYSICS via the chokepoint.
- Terra (radius 6.371e6 m) is real-scale and landable under this model.

## E. Acceptance sketch (contract-style, all headless-numeric)

(a) terminal velocity matches √(2mg/(ρ·CdA)) to 1e-6 relative;
(b) drag-decayed orbit matches an embedded SciPy reference integration
    to 1e-6 relative after N orbits;
(c) the forced rails→physics transition fires at the exact predicted
    tick (reuses the Phase 5 exact-tick test pattern);
(d) touchdown → LANDED → 100 years of max warp → takeoff reproduces the
    landed position bit-identically;
(e) save→load→save stays byte-identical with one LANDED vessel and one
    mid-reentry vessel.
Demo.Phase7: deorbit burn from LEO, glowing-numbers reentry readout
(q, heat proxy), touchdown, long warp while landed, takeoff.

## Open questions for Noah

1. Exponential density acceptable for v1? (Layered profiles are a later
   amendment if the game needs them.)
2. Body rotation: defer (v1 above) or fold in now? Deferring keeps this
   phase small; folding in makes launches/landings physical but touches
   time, frames, and every demo.
3. Phase ordering: Phase 7 after a small Phase 6, or does this jump the
   queue?
4. Landing-speed threshold: engine constant or per-vessel game input?
5. `Composition` as an opaque display string — enough, or does the game
   need per-gas data the engine should carry?

Explicitly out of scope for this proposal: lift/torque from vessel
shape, thermal simulation, terrain meshes, visual atmosphere rendering
(haze could be a later Phase 6-style QoL item).
