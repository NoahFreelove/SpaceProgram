#!/usr/bin/env python3
"""Phase 13a reference values: Crater/CraterProfile.Evaluate (spec addendum
A3, PRECISION §43). stdlib only (math module; no numpy, no SciPy — neither
is installed, and this project's standing rule is stdlib-only reference
scripts). Operation order MUST match Engine.Sim.CraterProfile.Evaluate
exactly:
    theta = atan2(|u x v|, u . v)            # Vec3d.Cross(...).Length, Vec3d.Dot(...)
    x = theta * bodyRadiusMeters / crater.RadiusMeters
    x >= 1.0                 -> 0.0
    x < RimCrestFraction (c) -> t = x/c;       s = t*t*(3-2*t); -D + (D+H)*s
    else                     -> t = (x-c)/(1-c); s = t*t*(3-2*t); H*(1-s)

BIT-PARITY TRAP (do not "fix" this away): CraterProfile.Evaluate computes
theta from the INPUT direction vectors, not from an angle passed in. To keep
Python and C# looking at the exact same doubles, this script does NOT feed
its own construction angle into the profile. Instead, for each nominal x it:
  1. builds an angle theta_c = x * RadiusMeters / bodyRadius purely to
     CONSTRUCT a direction vector (cos theta_c, sin theta_c, 0) rotated away
     from the crater center (1, 0, 0) in the XY plane;
  2. re-derives theta from that constructed direction via the SAME
     cross/dot/atan2 arithmetic Evaluate uses, exactly as C# will when given
     the same pasted (x, y, z) components;
  3. evaluates the piecewise profile from that RE-DERIVED x, never from the
     nominal x used to build the vector.
This matters because cos/sin/atan2 do not perfectly round-trip an angle bit
-for-bit, so the re-derived x is occasionally 1 ULP away from the nominal x
(see the "recomputed x" comments below) — the expected value pasted into the
C# test must be computed from that SAME re-derived x, not the nominal one,
or the two languages diverge in the last bit. Verified empirically on this
machine: CPython's math.{cos,sin,atan2,sqrt} and .NET's Math.{Cos,Sin,Atan2,
Sqrt} both resolve to the system libm on Linux, so the full pipeline
(direction components -> theta -> x -> smoothstep) reproduces bit-for-bit
between the two languages for every row below.

Reference crater (spec addendum A3 example): RadiusMeters=40000,
DepthMeters=8000, RimHeightMeters=2000, on a body of radius 6.371e6 m
(Earth-like, reused from the Phase 12 atmosphere reference cases).
"""
import math

R = 40000.0            # Crater.RadiusMeters
D = 8000.0             # Crater.DepthMeters
H = 2000.0             # Crater.RimHeightMeters
BODY_RADIUS = 6.371e6  # bodyRadiusMeters
RIM_CREST_FRACTION = 0.6

CENTER = (1.0, 0.0, 0.0)   # Crater.BodyFixedDirection


def cross(a, b):
    """Vec3d.Cross: right-handed, operand order and term order as coded."""
    return (a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0])


def dot(a, b):
    """Vec3d.Dot."""
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def length(v):
    """Vec3d.Length: one sqrt of the summed squares, X then Y then Z."""
    return math.sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2])


def evaluate(direction, radius_meters=R, depth_meters=D, rim_height_meters=H,
             body_radius_meters=BODY_RADIUS, center=CENTER):
    """CraterProfile.Evaluate, operation-for-operation."""
    theta = math.atan2(length(cross(center, direction)), dot(center, direction))
    x = theta * body_radius_meters / radius_meters
    if x >= 1.0:
        return x, 0.0
    c = RIM_CREST_FRACTION
    if x < c:
        t = x / c
        s = t * t * (3.0 - 2.0 * t)
        return x, -depth_meters + (depth_meters + rim_height_meters) * s
    else:
        t = (x - c) / (1.0 - c)
        s = t * t * (3.0 - 2.0 * t)
        return x, rim_height_meters * (1.0 - s)


# Normalized radial samples spanning bowl -> crest -> rim -> beyond. x is
# used ONLY to build a rotated direction vector (step 1 above); the profile
# is evaluated from theta RE-DERIVED from that vector's components (step 2),
# per the bit-parity trap.
NOMINAL_XS = [0.0, 0.15, 0.3, 0.45, 0.6, 0.75, 0.9, 0.999999, 1.0, 1.25]

print("# Theory rows: (dirX, dirY, dirZ, expected) -- paste into CraterProfileTests")
for xn in NOMINAL_XS:
    theta_c = xn * R / BODY_RADIUS
    direction = (math.cos(theta_c), math.sin(theta_c), 0.0)
    x_recomputed, result = evaluate(direction)
    print(f"({direction[0]!r}, {direction[1]!r}, {direction[2]!r}, {result!r}),"
          f"  # nominal x={xn}, recomputed x={x_recomputed!r}")

print()
print("# Antipode (direction = -center): theta = atan2(0, -1) = pi, x >> 1 -> 0.0")
_, antipode_result = evaluate((-1.0, 0.0, 0.0))
print(f"antipode result={antipode_result!r}")

# ---------------------------------------------------------------------------
# Captured output -- python3 tools/gen_crater_reference.py
# (paste-in step; regenerate this block if the tables/samples above change)
# ---------------------------------------------------------------------------
# Theory rows: (dirX, dirY, dirZ, expected) -- paste into CraterProfileTests
# (1.0, 0.0, 0.0, -8000.0),  # nominal x=0.0, recomputed x=0.0
# (0.9999995565371305, 0.0009417672442433268, 0.0, -6437.5),  # nominal x=0.15, recomputed x=0.15000000000000002
# (0.9999982261489153, 0.0018835336532090445, 0.0, -2999.999999999999),  # nominal x=0.3, recomputed x=0.30000000000000004
# (0.9999960088365345, 0.0028252983916202848, 0.0, 437.5),  # nominal x=0.45, recomputed x=0.45
# (0.9999929046019544, 0.0037670606242016613, 0.0, 2000.0),  # nominal x=0.6, recomputed x=0.6
# (0.9999889134479285, 0.00470881951568001, 0.0, 1367.187499999999),  # nominal x=0.75, recomputed x=0.7500000000000001
# (0.9999840353779966, 0.00565057423078513, 0.0, 312.49999999999955),  # nominal x=0.9, recomputed x=0.9
# (0.9999802906418392, 0.006278401696511592, 0.0, 3.750000310276391e-08),  # nominal x=0.999999, recomputed x=0.999999
# (0.9999802906024206, 0.00627840797483707, 0.0, 0.0),  # nominal x=1.0, recomputed x=1.0
# (0.9999692041231857, 0.007847980965991628, 0.0, 0.0),  # nominal x=1.25, recomputed x=1.2500000000000002
#
# Antipode (direction = -center): theta = atan2(0, -1) = pi, x >> 1 -> 0.0
# antipode result=0.0
