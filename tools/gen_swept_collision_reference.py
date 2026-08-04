#!/usr/bin/env python3
"""Phase 13b Task 10 reference values: the swept debris narrowphase and the
hit impulse (design record docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md §9.5;
addendum B14/B17/B18; spec pins (i) and (j); PRECISION §46). stdlib only
(this project's standing stdlib-only-reference-scripts rule) -- no numpy, no
SciPy, neither is installed.

WHAT IS PINNED HERE

  1. The segment-segment closest approach itself:

         dp(t) = dp0 + t*dd,  dp0 = p_v0 - p_d0,
                              dd  = (p_v1 - p_v0) - (p_d1 - p_d0)
         t*    = clamp(-(dp0 . dd) / (dd . dd), 0, 1)      [dd.dd == 0 -> 0]
         hit  <=> |dp(t*)| < R_vessel + R_particle

     for a ~12 km/s intercept over ONE 0.02 s RK4 substep -- the regime spec
     §9.5 exists for. The same block prints the DISCRETE (endpoint-only)
     distances for the identical geometry, which is pin (i)'s whole point:
     they are ~120 m against a ~2.45 m contact radius, so a discrete test
     misses a hit that passes within 0.89 m.

  2. The impulse, spec §9.5 steps 1-2 / addendum B14:

         dv     = m_d * v_rel / m_v                         (linear)
         domega = I^-1 (r x (m_d * v_rel))                  (angular)

     with r the closest-approach point taken from the vessel's centre of
     mass. Both are pinned to full repr() precision; the C# side must match
     to 1e-12 relative (pin (j)).

  3. The documented degenerate case: parallel motion (dd . dd == 0), where
     t* is 0 by definition and the distance is |dp0|.

FRAME. Everything here is one frame with an IDENTITY vessel orientation, so
r and m_d*v_rel are already body-frame quantities. That is deliberate: this
generator pins the ARITHMETIC, and the body-frame rotation the engine applies
for a non-identity pose is pinned separately, end to end, by
DebrisCollisionTests' integration cases (which recompute the closed form from
the DebrisImpact event args and a live non-identity orientation). Splitting it
that way keeps a quaternion implementation out of a reference generator whose
job is the collision closed form.

NAIVE SUMMATION. CPython 3.12+'s builtin sum() uses compensated (Neumaier)
summation for float sequences, NOT the naive sequential fold Engine.Sim's C#
expressions perform. Every accumulation below goes through the explicit
naive_sum() helper instead of sum(), and every dot/cross/solve is transcribed
in the SAME association order as its Engine.Core counterpart
(Vec3d.Dot/Cross, InertiaTensor.Solve) so the values are bit-reproducible
against the engine, not merely close. See tools/gen_disruption_reference.py's
own docstring for the incident that made this a house rule.
"""

import math


def naive_sum(values):
    """Plain left-to-right sequential fold: s = 0.0; for v in values: s += v.
    DELIBERATELY NOT Python's builtin sum() -- see the module docstring."""
    total = 0.0
    for v in values:
        total += v
    return total


# ---------------------------------------------------------------------------
# Engine.Core.Vec3d, transcribed operation-for-operation
# ---------------------------------------------------------------------------

def sub(a, b):
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def add(a, b):
    return (a[0] + b[0], a[1] + b[1], a[2] + b[2])


def scale(v, s):
    return (v[0] * s, v[1] * s, v[2] * s)


def dot(a, b):
    # Vec3d.Dot: a.X * b.X + a.Y * b.Y + a.Z * b.Z, left to right.
    return naive_sum([a[0] * b[0], a[1] * b[1], a[2] * b[2]])


def cross(a, b):
    # Vec3d.Cross, verbatim.
    return (a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0])


def length(v):
    # Vec3d.Length = sqrt(LengthSquared), and LengthSquared sums left to right.
    return math.sqrt(dot(v, v))


# ---------------------------------------------------------------------------
# Engine.Core.InertiaTensor.Solve, transcribed verbatim (negative-product
# storage convention: the matrix is [[Ixx, -Ixy, -Ixz], [-Ixy, Iyy, -Iyz],
# [-Ixz, -Iyz, Izz]]), including the cofactor expansion and its association.
# ---------------------------------------------------------------------------

def solve(tensor, v):
    ixx, iyy, izz, ixy, ixz, iyz = tensor
    a, b, c = ixx, -ixy, -ixz
    d, e, f = -ixy, iyy, -iyz
    g, h, i = -ixz, -iyz, izz

    c00 = e * i - f * h
    c01 = c * h - b * i
    c02 = b * f - c * e
    det = a * c00 + d * c01 + g * c02
    if not (det > 0.0) or not math.isfinite(det):
        raise ValueError("singular inertia tensor (determinant %r)" % det)

    c10 = f * g - d * i
    c11 = a * i - c * g
    c12 = c * d - a * f
    c20 = d * h - e * g
    c21 = b * g - a * h
    c22 = a * e - b * d

    return ((c00 * v[0] + c01 * v[1] + c02 * v[2]) / det,
            (c10 * v[0] + c11 * v[1] + c12 * v[2]) / det,
            (c20 * v[0] + c21 * v[1] + c22 * v[2]) / det)


# ---------------------------------------------------------------------------
# The narrowphase closed form (design record §9.5)
# ---------------------------------------------------------------------------

def closest_approach_fraction(relative_start, relative_motion):
    """t*, clamped to [0, 1]. dd . dd == 0 (parallel motion, or no relative
    motion at all) is THE documented degenerate case: the separation is
    constant across the substep, so every t is equally close and 0 is
    returned."""
    dd = dot(relative_motion, relative_motion)
    if dd == 0.0:
        return 0.0
    t = -dot(relative_start, relative_motion) / dd
    return 0.0 if t < 0.0 else (1.0 if t > 1.0 else t)


def swept(vessel_start, vessel_end, particle_start, particle_end):
    """(t*, separation vector at t*) for one substep window [t, t+h]."""
    relative_start = sub(vessel_start, particle_start)
    relative_motion = sub(sub(vessel_end, vessel_start),
                          sub(particle_end, particle_start))
    fraction = closest_approach_fraction(relative_start, relative_motion)
    return fraction, add(relative_start, scale(relative_motion, fraction))


# ---------------------------------------------------------------------------
# THE REFERENCE INTERCEPT (pin (i)): ~12 km/s closing speed, one 0.02 s
# substep, a 0.89 m miss distance against a 2.45 m contact radius.
#
# Constructed rather than guessed: the vessel's segment starts at the origin,
# the relative displacement over the substep is dd = (240, 24, -12) m, and the
# particle is placed so that dp0 = -0.5*dd + n with n perpendicular to dd
# (n = 0.4*(0, 1, 2), and (0,1,2).(20,2,-1) == 0). That makes t* = 0.5 and the
# miss distance exactly |n|, both by construction, so a wrong sign or a
# transposed term in the C# cannot accidentally land on the same numbers.
#
# The particle radius is deliberately SMALL (0.5 m -- a bolt, not one of the
# ~1e5 m boulders a small-N lunar disruption legitimately produces). Anything
# larger and the swept-vs-discrete distinction this pin exists to demonstrate
# stops being physically meaningful: a 200 km particle overlaps the vessel at
# both endpoints too.
# ---------------------------------------------------------------------------

SUBSTEP_SECONDS = 0.02

VESSEL_START = (0.0, 0.0, 0.0)
VESSEL_VELOCITY = (7000.0, 200.0, -100.0)
PARTICLE_START = (120.0, 11.6, -6.8)
PARTICLE_VELOCITY = (-5000.0, -1000.0, 500.0)

VESSEL_MASS_KG = 2500.0
PARTICLE_MASS_KG = 12.0

# Vessel.CollisionRadius (addendum B18) = sqrt(DragArea / pi).
VESSEL_DRAG_AREA = 12.0
PARTICLE_RADIUS_M = 0.5

# Body-frame inertia about the centre of mass, deliberately NOT diagonal so
# the cofactor solve's off-diagonal terms are exercised (a diagonal tensor
# would hide a transposed product of inertia).
INERTIA = (1200.0, 2500.0, 3100.0, 150.0, -80.0, 60.0)   # Ixx Iyy Izz Ixy Ixz Iyz


def report():
    vessel_end = add(VESSEL_START, scale(VESSEL_VELOCITY, SUBSTEP_SECONDS))
    particle_end = add(PARTICLE_START, scale(PARTICLE_VELOCITY, SUBSTEP_SECONDS))
    relative_velocity = sub(PARTICLE_VELOCITY, VESSEL_VELOCITY)

    vessel_radius = math.sqrt(VESSEL_DRAG_AREA / math.pi)
    contact_radius = vessel_radius + PARTICLE_RADIUS_M

    fraction, separation = swept(VESSEL_START, vessel_end,
                                 PARTICLE_START, particle_end)
    distance = length(separation)

    # The discrete (endpoint-only) test pin (i) requires to be shown missing.
    start_distance = length(sub(VESSEL_START, PARTICLE_START))
    end_distance = length(sub(vessel_end, particle_end))

    # Impulse (spec §9.5 steps 1-2). r is the closest-approach point taken
    # FROM the vessel's centre of mass; separation is (vessel - particle), so
    # the arm is its negation.
    delta_v = scale(relative_velocity, PARTICLE_MASS_KG / VESSEL_MASS_KG)
    arm = scale(separation, -1.0)
    linear_impulse = scale(relative_velocity, PARTICLE_MASS_KG)
    angular_impulse = cross(arm, linear_impulse)
    delta_omega = solve(INERTIA, angular_impulse)

    print("=== REFERENCE INTERCEPT (pin (i)/(j)), substep h = %r s ===" % SUBSTEP_SECONDS)
    print("vessel   segment: %r -> %r" % (VESSEL_START, vessel_end))
    print("particle segment: %r -> %r" % (PARTICLE_START, particle_end))
    print("relative velocity   = %r" % (relative_velocity,))
    print("closing speed       = %r m/s" % length(relative_velocity))
    print("vessel CollisionRadius (sqrt(%r/pi)) = %r" % (VESSEL_DRAG_AREA, vessel_radius))
    print("contact radius R_v + R_p             = %r" % contact_radius)
    print("t*                  = %r" % fraction)
    print("separation at t*    = %r" % (separation,))
    print("distance at t*      = %r" % distance)
    print("swept hit           = %r" % (distance < contact_radius))
    print("-- discrete (endpoint-only) test, same geometry --")
    print("distance at t = 0   = %r" % start_distance)
    print("distance at t = 1   = %r" % end_distance)
    print("discrete hit        = %r" % (start_distance < contact_radius or
                                        end_distance < contact_radius))
    print("discrete/contact    = %r x too far at the nearer endpoint"
          % (min(start_distance, end_distance) / contact_radius))
    print("-- impulse (m_v = %r kg, m_d = %r kg) --" % (VESSEL_MASS_KG, PARTICLE_MASS_KG))
    print("dv                  = %r" % (delta_v,))
    print("arm r (COM-relative)= %r" % (arm,))
    print("m_d * v_rel         = %r" % (linear_impulse,))
    print("r x (m_d * v_rel)   = %r" % (angular_impulse,))
    print("domega              = %r" % (delta_omega,))

    # ---- degenerate case: parallel motion, dd . dd == 0 -------------------
    parallel_vessel_end = add(VESSEL_START, scale(VESSEL_VELOCITY, SUBSTEP_SECONDS))
    parallel_particle_start = (10.0, 0.0, 0.0)
    parallel_particle_end = add(parallel_particle_start,
                                scale(VESSEL_VELOCITY, SUBSTEP_SECONDS))
    parallel_fraction, parallel_separation = swept(
        VESSEL_START, parallel_vessel_end,
        parallel_particle_start, parallel_particle_end)
    print()
    print("=== DEGENERATE: parallel motion (dd . dd == 0) ===")
    print("vessel   segment: %r -> %r" % (VESSEL_START, parallel_vessel_end))
    print("particle segment: %r -> %r" % (parallel_particle_start, parallel_particle_end))
    print("t*                  = %r" % parallel_fraction)
    print("separation at t*    = %r" % (parallel_separation,))
    print("distance at t*      = %r" % length(parallel_separation))


if __name__ == "__main__":
    report()

# ---------------------------------------------------------------------------
# Captured output (CPython 3.12, 2026-08-04) -- the numbers pinned into
# tests/Engine.Sim.Tests/DebrisCollisionTests.cs. Regenerate with
# `python3 tools/gen_swept_collision_reference.py` and paste back if anything
# in the scenario above changes.
# ---------------------------------------------------------------------------
# === REFERENCE INTERCEPT (pin (i)/(j)), substep h = 0.02 s ===
# vessel   segment: (0.0, 0.0, 0.0) -> (140.0, 4.0, -2.0)
# particle segment: (120.0, 11.6, -6.8) -> (20.0, -8.4, 3.2)
# relative velocity   = (-12000.0, -1200.0, 600.0)
# closing speed       = 12074.767078498864 m/s
# vessel CollisionRadius (sqrt(12.0/pi)) = 1.9544100476116797
# contact radius R_v + R_p             = 2.4544100476116797
# t*                  = 0.5
# separation at t*    = (0.0, 0.40000000000000036, 0.7999999999999998)
# distance at t*      = 0.8944271909999159
# swept hit           = True
# -- discrete (endpoint-only) test, same geometry --
# distance at t = 0   = 120.75098343284827
# distance at t = 1   = 120.75098343284829
# discrete hit        = False
# discrete/contact    = 49.197559124380135 x too far at the nearer endpoint
# -- impulse (m_v = 2500.0 kg, m_d = 12.0 kg) --
# dv                  = (-57.599999999999994, -5.76, 2.88)
# arm r (COM-relative)= (-0.0, -0.40000000000000036, -0.7999999999999998)
# m_d * v_rel         = (-144000.0, -14400.0, 7200.0)
# r x (m_d * v_rel)   = (-14400.0, 115199.99999999997, -57600.00000000005)
# domega              = (-5.160092364110877, 45.34872011438036, -17.569764323873663)
# 
# === DEGENERATE: parallel motion (dd . dd == 0) ===
# vessel   segment: (0.0, 0.0, 0.0) -> (140.0, 4.0, -2.0)
# particle segment: (10.0, 0.0, 0.0) -> (150.0, 4.0, -2.0)
# t*                  = 0.0
# separation at t*    = (-10.0, 0.0, 0.0)
# distance at t*      = 10.0
