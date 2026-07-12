# Phase 7 — Atmospheres, Body Rotation & Landing (APPROVED 2026-07-12)

v2. Noah approved the direction and delegated the design ("fold in body
rotation, strike a balance between realism and performance, choose what
you think is best"). This document is now the phase's design record; the
contract's phase plan gains a Phase 7 entry pointing here. Phase 6 (QoL
menu in REVIEW-QUEUE) stays parked until Noah scopes it.

## Rulings on v1's open questions

1. **Exponential density: yes** — ρ(h) = ρ₀·e^(−h/H), zero above
   `TopAltitude`. Layered profiles are a future amendment if the game
   ever needs them.
2. **Body rotation: folded in** (Noah's call; design below).
3. **Ordering: implemented now as Phase 7**; phases are labels, not
   chronology — Phase 6 remains Noah-scoped.
4. **Landing threshold: removed from the engine.** Touchdown always
   produces LANDED plus a recorded `TouchdownSpeed` and a controller
   event; whether that speed destroys the vessel is a game rule. The
   engine stays policy-free (it "never destroys vessels", v1 §A).
5. **Composition: opaque display string.** The engine does no chemistry.

## Body rotation (realism/performance balance)

IN — everything analytic, near-zero runtime cost:
- `BodyRotation(SiderealPeriodSeconds, AngleAtEpochRadians, SpinAxis,
  EpochSeconds)`: spin angle θ(t) = θ₀ + 2π·(t−t₀)/T — one multiply-add,
  never accumulated (Invariant 5 discipline), warp-proof, deterministic.
- Spin axis from JSON (unit vector, world frame; default +Y = ecliptic
  normal). Obliquity is free at runtime. Negative period = retrograde
  (Venus-like). Tidally locked moons: set T_rot = T_orbit in DATA, no
  locking simulation.
- **Co-rotating atmosphere**: wind velocity = ω × r (one cross product
  per RK4 stage); drag uses air-relative velocity. Reentry decelerates
  against the wind; launches inherit rotation help.
- **LANDED vessels ride the spin**: body-fixed position stored; parent-
  relative state = R(θ(t))·p_fixed with velocity ω × r — analytic at any
  warp. Takeoff inherits surface velocity exactly.
- Rendering: planet meshes may spin (model matrix) — visual only.

OUT (complexity or perf without gameplay value at this stage):
- No precession/nutation/wobble; no J2 or non-spherical gravity.
- **No rotating-frame integration**: RK4 stays in the inertial parent
  frame; rotation enters ONLY through the wind term and the LANDED /
  takeoff conversions. No Coriolis/centrifugal terms exist to get wrong,
  and per-tick cost is unchanged to first order.

## Interfaces (implemented this phase)

```csharp
// Engine.Sim — new
public readonly record struct BodyRotation(
    double SiderealPeriodSeconds,   // != 0; negative = retrograde
    double AngleAtEpochRadians,
    Vec3d SpinAxis,                 // unit, world frame
    double EpochSeconds)
{
    public double AngleAt(double t);              // θ₀ + 2π(t−t₀)/T
    public QuatD OrientationAt(double t);         // axis–angle
    public Vec3d AngularVelocity { get; }         // (2π/T)·axis, rad/s
    public Vec3d SurfaceVelocityAt(in Vec3d parentRelative); // ω × r
    public Vec3d ToBodyFixed(in Vec3d parentRelative, double t);
    public Vec3d ToParentRelative(in Vec3d bodyFixed, double t);
}

public readonly record struct AtmosphereModel(
    double SeaLevelDensity, double ScaleHeight,
    double TopAltitude, string Composition)
{
    public double DensityAt(double altitudeMeters);   // 0 above top
}

public static class AtmospherePhysics   // pure, stateless readouts
{
    public static Vec3d AirRelativeVelocity(in Vec3d position, in Vec3d velocity, in Vec3d angularVelocity);
    public static double DynamicPressure(double density, double airSpeed);      // ½ρv²
    public static double HeatFluxProxy(double density, double airSpeed);        // √ρ·v³ (Sutton–Graves-shaped)
}

// CelestialBody — new optional config (JSON: "rotation", "atmosphere")
public BodyRotation? Rotation { get; }
public AtmosphereModel? Atmosphere { get; }

// Vessel — new
public double DragArea { get; set; }        // Cd·A, m²; 0 = dragless
public VesselMode Mode;                     // gains Landed
public Vec3d LandedBodyFixedPosition { get; }
public double TouchdownSpeed { get; }       // |v_air-rel| at last touchdown

// PhysicsIntegrator — additive overload; Phase 4 signature untouched
public readonly record struct DragEnvironment(
    AtmosphereModel Atmosphere, double BodyRadius,
    Vec3d AngularVelocity, double DragArea);
public static PhysicsState Step(..., in DragEnvironment? drag, double dt);

// SimulationModeController — new chokepoint behavior
public event Action<Vessel>? Touchdown;     // inspect vessel.TouchdownSpeed
// rails orbits crossing R+TopAltitude get an exact-tick atmosphere-entry
// event (TrajectoryPredictor inbound-crossing solve, same machinery as
// SOI exits) that force-switches to PHYSICS; PHYSICS→RAILS throws inside
// an atmosphere; touchdown (r ≤ R) snaps to the surface and enters
// LANDED; SwitchToPhysics from LANDED = takeoff with surface velocity.
```

JSON schema additions per body (both optional):
`"rotation": { "period":, "epochAngle":, "axis": [x,y,z] }`,
`"atmosphere": { "seaLevelDensity":, "scaleHeight":, "topAltitude":, "composition": "..." }`.

Save schema v2: LANDED vessels round-trip body-fixed position and
touchdown speed byte-identically.

## Acceptance (headless-numeric)

(a) terminal velocity matches √(2mg/(ρ·CdA)) to 1e-6 relative;
(b) drag-decayed orbit matches an embedded offline reference integration
    to 1e-6 relative (source noted in the test);
(c) forced rails→physics fires at the exact predicted atmosphere-entry
    tick under 1e6× warp;
(d) touchdown → LANDED → long warp → takeoff reproduces the body-fixed
    position bit-identically and inherits ω × r exactly;
(e) save→load→save byte-identical with one LANDED and one mid-reentry
    vessel;
(f) equatorial surface speed = 2πR/T to 1e-12 relative; zero drag when
    flying exactly with the wind (v_air-rel = 0), test-pinned.

Demo.Phase7: deorbit burn from LEO around rotating Terra, reentry
readout (altitude, air-relative speed, q, heat proxy), touchdown →
LANDED, warp a year, take off again.

Out of scope (unchanged from v1): lift/torque from vessel shape, thermal
simulation, terrain meshes, visual atmosphere rendering.
