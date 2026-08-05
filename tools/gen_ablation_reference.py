#!/usr/bin/env python3
"""Phase 13b Task 11 (design record §9.6, addendum B19) reference values:
the DEBRIS ABLATION mass-decay curve, and the burn-up / surface-impact ticks
that fall out of it.

stdlib only (house rule -- no SciPy/numpy on this machine). This is an
independent reimplementation of the same ODE in a different language and code
path, transcribing Engine.Sim.PhysicsIntegrator's RK4 (gravity + co-rotating
drag, zero thrust so dm/dt from Tsiolkovsky is exactly 0) and Task 11's
per-substep ablation recurrence in the engine's own association order, so the
constants below are reproducible against Engine.Sim to ~1e-12 relative rather
than merely close.

WHY 1e-12 RELATIVE AND NOT BIT-EXACT. Every pinned value here is the end of a
few-thousand-substep INTEGRATION: each RK4 stage evaluates exp() (the density
profile) and sqrt() (three vector lengths), and the ablation step adds cbrt().
Those are libm calls, correctly-rounded-ish but not contractually identical
between CPython's libm and the CLR's; a sub-ULP disagreement in any one of
them is amplified by the recurrence. The single-substep pins (Task 10's swept
collision reference) can be bit-exact because nothing accumulates; a decay
curve cannot. 1e-12 relative is ~4 orders of magnitude tighter than any
plausible modelling error and ~4 orders looser than the accumulated ULP noise.

CPython 3.12+ NOTE (house pattern, shared with gen_disruption_reference.py and
gen_swept_collision_reference.py): the builtin sum() is Neumaier-compensated
for floats, which silently makes Python MORE accurate than the C# it is meant
to mirror. Every accumulation below goes through the explicit naive_sum()
helper instead.

Scenario (must match DebrisAblationTests.cs exactly):
  Terra, verbatim from demos/Demo.Phase11/system.json:
    mu = 3.986004418e14, R = 6.371e6
    atmosphere rho0 = 1.225, H = 8500, top = 1.4e5
    rotation period = 86164.0905 s about +Y (omega = 2*pi/P)
  particle: m0 = 1000 kg, r0 = 1.0 m, DragArea = 2.0 m^2
  entry state at the atmosphere top, speed EXACTLY 7800 m/s (the 3-4-5
  triple scaled by 600: 3000^2 + 7200^2 = 7800^2 exactly in doubles):
    position = (R + 1.4e5, 0, 0)
    velocity = (-3000, 0, -7200)
  dt = 0.02 s

Run: python3 tools/gen_ablation_reference.py
Output is pasted into DebrisAblationTests.cs with this file as provenance.
"""
import math

MU = 3.986004418e14
R = 6.371e6
RHO0, H, TOP = 1.225, 8500.0, 1.4e5
PERIOD = 86164.0905
OMEGA = (0.0, 2.0 * math.pi / PERIOD, 0.0)   # +Y spin axis
DT = 0.02

# Task 11's ratified gameplay constants (SimulationModeController).
ABLATION_COEFFICIENT = 1.0e-9
MIN_PARTICLE_MASS_KG = 0.1

# The particle under test.
MASS0 = 1000.0
RADIUS0 = 1.0
DRAG_AREA = 2.0

MAX_STEPS = 20000
SAMPLE_EVERY = 200
SAMPLE_COUNT = 10


def naive_sum(values):
    """Left-to-right float accumulation -- CPython 3.12+'s builtin sum() is
    Neumaier-compensated for floats and would NOT match C#'s a + b + c."""
    total = 0.0
    for v in values:
        total += v
    return total


def cross(a, b):
    """Vec3d.Cross, component order verbatim."""
    return (a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0])


def length(a):
    """Vec3d.Length == Math.Sqrt(X*X + Y*Y + Z*Z), left-to-right."""
    return math.sqrt(naive_sum([a[0] * a[0], a[1] * a[1], a[2] * a[2]]))


def density_at(altitude):
    """AtmosphereModel.DensityAt."""
    return 0.0 if altitude >= TOP else RHO0 * math.exp(-altitude / H)


def air_relative(position, velocity):
    """AtmospherePhysics.AirRelativeVelocity: v - omega x r."""
    w = cross(OMEGA, position)
    return (velocity[0] - w[0], velocity[1] - w[1], velocity[2] - w[2])


def heat_flux_proxy(density, air_speed):
    """AtmospherePhysics.HeatFluxProxy: sqrt(rho) * v^3, in THAT order."""
    return math.sqrt(density) * air_speed * air_speed * air_speed


def derivative(position, velocity, mass):
    """PhysicsIntegrator.Derivative, point-mass branch (no thrust, no
    attitude): gravity then drag, each in the engine's own association."""
    rn = length(position)
    k = -MU / (rn * rn * rn)
    acceleration = [position[0] * k, position[1] * k, position[2] * k]
    dens = density_at(rn - R)
    if dens > 0.0:
        rel = air_relative(position, velocity)
        # acceleration -= airRelative * (0.5 * density * |airRelative| * A / m)
        c = 0.5 * dens * length(rel) * DRAG_AREA / mass
        acceleration[0] -= rel[0] * c
        acceleration[1] -= rel[1] * c
        acceleration[2] -= rel[2] * c
    return velocity, tuple(acceleration)


def rk4(position, velocity, mass):
    """PhysicsIntegrator.Integrate's translation half. Mass is constant across
    the step (thrust is 0, so the Tsiolkovsky mass derivative is exactly 0 in
    all four stages); ablation is applied AFTER the completed step, which is
    the engine's own ordering."""
    dp1, dv1 = derivative(position, velocity, mass)
    half = DT * 0.5
    p2 = tuple(position[i] + dp1[i] * half for i in range(3))
    v2 = tuple(velocity[i] + dv1[i] * half for i in range(3))
    dp2, dv2 = derivative(p2, v2, mass)
    p3 = tuple(position[i] + dp2[i] * half for i in range(3))
    v3 = tuple(velocity[i] + dv2[i] * half for i in range(3))
    dp3, dv3 = derivative(p3, v3, mass)
    p4 = tuple(position[i] + dp3[i] * DT for i in range(3))
    v4 = tuple(velocity[i] + dv3[i] * DT for i in range(3))
    dp4, dv4 = derivative(p4, v4, mass)
    sixth = DT / 6.0
    return (tuple(position[i] + (dp1[i] + 2.0 * dp2[i] + 2.0 * dp3[i] + dp4[i]) * sixth
                  for i in range(3)),
            tuple(velocity[i] + (dv1[i] + 2.0 * dv2[i] + 2.0 * dv3[i] + dv4[i]) * sixth
                  for i in range(3)))


def ablate(position, velocity, mass, radius):
    """Task 11's per-substep ablation, sampled at the substep BOUNDARY (the
    peak-q cadence): dm = -k * (pi*R^2) * HeatFluxProxy(rho, v_air) * dt, and
    the constant-density radius R' = R * cbrt(m'/m). The (mass, radius) pair
    is the recurrence's whole state, which is what makes the curve
    independent of how the chunking happens to split the run."""
    rn = length(position)
    dens = density_at(rn - R)
    if dens <= 0.0:
        return mass, radius
    speed = length(air_relative(position, velocity))
    flux = heat_flux_proxy(dens, speed)
    area = math.pi * radius * radius
    dm = ABLATION_COEFFICIENT * area * flux * DT
    new_mass = mass - dm
    if new_mass <= 0.0:            # engine clamps identically: a fully
        return 0.0, 0.0            # consumed particle has no radius left
    return new_mass, radius * math.cbrt(new_mass / mass)


def run(label, mass0, radius0, sample_every, sample_count):
    """One entry, from the atmosphere top at exactly 7800 m/s."""
    global DRAG_AREA
    position = (R + 1.4e5, 0.0, 0.0)
    velocity = (-3000.0, 0.0, -7200.0)
    mass, radius = mass0, radius0
    samples = []
    outcome = ("survived", MAX_STEPS)
    for step in range(1, MAX_STEPS + 1):
        position, velocity = rk4(position, velocity, mass)
        if length(position) <= R:
            outcome = ("impact", step)
            break
        mass, radius = ablate(position, velocity, mass, radius)
        if sample_every and step % sample_every == 0 and len(samples) < sample_count:
            samples.append((step, mass, radius))
        if mass < MIN_PARTICLE_MASS_KG:
            outcome = ("burnup", step)
            break
    print(f"// ---- case '{label}': m0 = {mass0!r} kg, R0 = {radius0!r} m, "
          f"CdA = {DRAG_AREA!r} m^2")
    print(f"//      entry speed = {7800.0!r} m/s (3-4-5 triple x 600, exact)")
    print(f"//      outcome: {outcome[0]} at substep {outcome[1]} "
          f"(t = {outcome[1] * DT!r} s)")
    print(f"//      final mass = {mass!r} kg, final radius = {radius!r} m")
    print(f"//      final altitude = {length(position) - R!r} m, "
          f"speed = {length(velocity)!r} m/s")
    print(f"//      air-relative final speed = "
          f"{length(air_relative(position, velocity))!r} m/s")
    for step, m, rad in samples:
        print(f"//      tick {step}: mass = {m!r} kg, radius = {rad!r} m")


run("decay", MASS0, RADIUS0, SAMPLE_EVERY, SAMPLE_COUNT)
run("burnup", 5.0, 1.0, 0, 0)

# ---------------------------------------------------------------------------
# Captured output — python3 tools/gen_ablation_reference.py (CPython 3.14.4)
# (paste-in step; regenerate this block if anything above changes)
# ---------------------------------------------------------------------------
# ---- case 'decay': m0 = 1000.0 kg, R0 = 1.0 m, CdA = 2.0 m^2
#      entry speed = 7800.0 m/s (3-4-5 triple x 600, exact)
#      outcome: impact at substep 13815 (t = 276.3 s)
#      final mass = 415.8080115868252 kg, final radius = 0.7463873741259797 m
#      final altitude = -0.6307132132351398 m, speed = 468.2667354872394 m/s
#      air-relative final speed = 58.228421175523856 m/s
#      tick 200: mass = 997.8500851470312 kg, radius = 0.99928284753096 m
#      tick 400: mass = 993.4714011189747 kg, radius = 0.9978190472761502 m
#      tick 600: mass = 984.5630193210997 kg, radius = 0.9948276325144084 m
#      tick 800: mass = 966.5107233288622 kg, radius = 0.9887099216060357 m
#      tick 1000: mass = 930.3280197747856 kg, radius = 0.9762147540730035 m
#      tick 1200: mass = 859.9535530734705 kg, radius = 0.9509514210107907 m
#      tick 1400: mass = 734.7820742550754 kg, radius = 0.9023731911077716 m
#      tick 1600: mass = 566.7363686413672 kg, radius = 0.8275489545570991 m
#      tick 1800: mass = 455.2053479580439 kg, radius = 0.7692528582025725 m
#      tick 2000: mass = 424.91458896089654 kg, radius = 0.7517969291917188 m
# ---- case 'burnup': m0 = 5.0 kg, R0 = 1.0 m, CdA = 2.0 m^2
#      entry speed = 7800.0 m/s (3-4-5 triple x 600, exact)
#      outcome: burnup at substep 540 (t = 10.8 s)
#      final mass = 0.09963783130475783 kg, final radius = 0.27111367289969934 m
#      final altitude = 108125.95440272987 m, speed = 6484.532096476825 m/s
#      air-relative final speed = 6050.239591419475 m/s
