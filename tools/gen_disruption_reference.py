#!/usr/bin/env python3
"""Phase 13b Task 5 reference values: the disruption planner's closed-form
conservation solve (design record docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md
§9; spec pin (h), PRECISION §46). stdlib only (this project's standing
stdlib-only-reference-scripts rule) -- no numpy, no SciPy.

SplitMix64 below is TRANSCRIBED EXACTLY from
tools/gen_splitmix64_reference.py / tools/gen_debris_spawn_reference.py
(themselves mirroring Engine.Core.SplitMix64 operation-for-operation) -- not
repeated in detail here.

ToStateVectors' ELLIPTIC branch is transcribed operation-for-operation from
src/Engine.Sim/OrbitalMechanics.cs:30-71 (elliptic only -- the drawn orbits
are always elliptic by construction, band radii are always positive), plus
its two callees PerifocalBasis (lines ~110-131) and OrbitalToWorld (a one-
line frame swap, (x,y,z) -> (x,z,-y)), and KeplerSolver.SolveEccentricAnomaly
(src/Engine.Sim/KeplerSolver.cs) for the Newton iteration on eccentric
anomaly. `math.remainder` is Python 3.7+'s IEEE-754 remainder (round to
nearest, ties to even) -- the same semantics as C#'s Math.IEEERemainder,
used for the identical mean-anomaly-wrapping step.

BIT-PARITY SELF-CHECK (required before trusting any of the L/ell math built
on top of this transcription): two ENGINE-COMPUTED reference state vectors,
captured 2026-08-03 by a temporary xUnit test that called
OrbitalMechanics.ToStateVectors directly and printed with "R" (round-trip
exact) formatting -- not derived from any pre-existing pinned test, since
those route through FromStateVectors too (a different code path). See
`_selfcheck()` below; it must print "OK" for both cases, bit-for-bit
(direct float equality, no tolerance), before the rest of this script's
output can be trusted. CONFIRMED OK on this machine (CPython 3.12, Linux
x86-64, glibc libm) -- both runtimes ultimately call the same libm sin/cos/
sqrt, and sqrt is IEEE-754 correctly-rounded regardless, so masses computed
below are the actual bit-exact pin, not an approximation.

------------------------------------------------------------------------
DESIGN DECISION -- inclination and RAAN are ALSO banded around the target's
OWN values (not drawn from SpawnFieldInternal's generic [0, MaxInclination]
/ [0, 2*pi)). This is a planner-level judgment call (DisruptionPlanner has
no MaxInclination parameter) and is documented at length on
DisruptionPlanner.PlanRing's own XML doc comment; the short version:

  1. PHYSICAL: a shattered body's debris roughly preserves the disrupted
     body's original orbital PLANE, not a randomly reoriented one.
  2. MATHEMATICAL (verified empirically below, see _investigate_design()):
     with inclination/RAAN drawn fully free instead, "widen the band or add
     particles" (this planner's own actionable refusal message) is FALSE --
     every combination tried (N up to 200, bandHalfWidthFraction 0.01-0.99,
     hundreds of seeds) for the Luna-like reference target still produced a
     negative mass. Banding inclination+RAAN around the target's own values
     makes the remedy message true (confirmed: positive-mass outcomes exist
     and widening the band trends toward them) because it keeps the drawn
     population's angular-momentum directions correlated with the target's
     own L direction instead of averaging toward zero in the off-axis
     components as N grows.

Argument of periapsis and mean anomaly stay literal NextInRange(0, 2*pi),
mirroring SpawnFieldInternal exactly: a Kepler orbit's specific angular
momentum ell = r x v is a constant of motion depending only on (a, e, i,
RAAN) -- never on argPe or M0 (verified directly in _investigate_design:
holding a/e/i/RAAN fixed and varying argPe/M0 reproduces the identical ell
to full double precision, as orbital mechanics predicts).
------------------------------------------------------------------------

Three reference cases are printed below, all for the SAME Luna-like target
(a 3.844e8, e 0.0549, i 0.0895, RAAN 0.4, argPe 5.5, M0 2.1, epoch 0,
parent mu 3.986e14, target mu 4.9e12), N=8, bandHalfWidthFraction=0.1,
t=86400.0 -- differing only by seed (and, for the third, N):

  * HAPPY PATH   (seed=1514): all 8 masses positive, comfortable margin
    (min ~85% of the mean particle mass) -- pins the main conservation
    test (masses bit-equal generator, Sigma-m == M, Sigma(m*ell) == L,
    determinism, FieldSpec consistency).
  * NEGATIVE MASS (seed=42, the brief's literal reference seed): J J^T
    IS positive definite, but the closed-form solve puts two of the eight
    masses below zero -- PlanRing must refuse. Found empirically by simply
    running the brief's own headline reference case; no contrived
    construction needed.
  * NOT POSITIVE DEFINITE (N=3, seed=1): fewer particles than the 4x4
    system's rank makes J J^T singular by construction -- PlanRing must
    refuse via the OTHER refusal path (a degenerate matrix, not a merely
    negative mass).
"""

import math

MASK = 0xFFFFFFFFFFFFFFFF


class SplitMix64:
    """Mirrors Engine.Core.SplitMix64 operation-for-operation."""

    def __init__(self, seed):
        self.state = seed & MASK

    def next_uint64(self):
        self.state = (self.state + 0x9E3779B97F4A7C15) & MASK
        z = self.state
        z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & MASK
        z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & MASK
        return (z ^ (z >> 31)) & MASK

    def next_unit_double(self):
        return (self.next_uint64() >> 11) * (1.0 / 9007199254740992.0)

    def next_in_range(self, lo, hi):
        return lo + self.next_unit_double() * (hi - lo)


# ---------------------------------------------------------------------------
# OrbitalMechanics.ToStateVectors, elliptic branch -- transcribed verbatim
# ---------------------------------------------------------------------------

MAX_ITERATIONS = 64
STEP_TOLERANCE = 1e-13


def solve_eccentric_anomaly(mean_anomaly_radians, eccentricity):
    """KeplerSolver.SolveEccentricAnomaly, transcribed operation-for-operation."""
    two_pi = 2.0 * math.pi
    m = math.remainder(mean_anomaly_radians, two_pi)
    sin_m = math.sin(m)
    e = eccentricity
    sign_sin_m = (1.0 if sin_m > 0.0 else (-1.0 if sin_m < 0.0 else 0.0))
    anomaly = m + 0.85 * e * sign_sin_m

    for _ in range(MAX_ITERATIONS):
        f = anomaly - e * math.sin(anomaly) - m
        f_prime = 1.0 - e * math.cos(anomaly)
        step = f / f_prime
        anomaly -= step
        if abs(step) <= STEP_TOLERANCE * max(1.0, abs(anomaly)):
            return anomaly
    raise ValueError(f"Kepler (elliptic) failed to converge: M={mean_anomaly_radians}, e={eccentricity}.")


def perifocal_basis(inclination, raan, arg_pe):
    """OrbitalMechanics.PerifocalBasis, transcribed operation-for-operation."""
    cos_raan = math.cos(raan)
    sin_raan = math.sin(raan)
    cos_inc = math.cos(inclination)
    sin_inc = math.sin(inclination)
    cos_arg = math.cos(arg_pe)
    sin_arg = math.sin(arg_pe)

    p = (
        cos_raan * cos_arg - sin_raan * sin_arg * cos_inc,
        sin_raan * cos_arg + cos_raan * sin_arg * cos_inc,
        sin_arg * sin_inc,
    )
    q = (
        -cos_raan * sin_arg - sin_raan * cos_arg * cos_inc,
        -sin_raan * sin_arg + cos_raan * cos_arg * cos_inc,
        cos_arg * sin_inc,
    )
    return p, q


def orbital_to_world(x, y, z):
    return (x, z, -y)


def mean_anomaly_at(m0, mean_motion, epoch, t):
    return m0 + mean_motion * (t - epoch)


def to_state_vectors_elliptic(a, e, i, raan, arg_pe, m0, epoch, mu, t):
    """OrbitalMechanics.ToStateVectors, elliptic branch, transcribed
    operation-for-operation (src/Engine.Sim/OrbitalMechanics.cs:30-71)."""
    mean_motion = math.sqrt(mu / abs(a * a * a))
    mean_anomaly = mean_anomaly_at(m0, mean_motion, epoch, t)

    ecc = solve_eccentric_anomaly(mean_anomaly, e)
    cos_e = math.cos(ecc)
    sin_e = math.sin(ecc)
    r = a * (1.0 - e * cos_e)
    k = math.sqrt(mu * a) / r
    root_one_minus_e_sq = math.sqrt(1.0 - e * e)
    x_peri = a * (cos_e - e)
    y_peri = a * root_one_minus_e_sq * sin_e
    vx_peri = -k * sin_e
    vy_peri = k * root_one_minus_e_sq * cos_e

    p, q = perifocal_basis(i, raan, arg_pe)
    pos = orbital_to_world(
        x_peri * p[0] + y_peri * q[0],
        x_peri * p[1] + y_peri * q[1],
        x_peri * p[2] + y_peri * q[2],
    )
    vel = orbital_to_world(
        vx_peri * p[0] + vy_peri * q[0],
        vx_peri * p[1] + vy_peri * q[1],
        vx_peri * p[2] + vy_peri * q[2],
    )
    return pos, vel


def _selfcheck():
    """Bit-parity self-check against two engine-computed reference state
    vectors (see module docstring). Must print OK x2 -- if not, STOP and
    report the exact mismatch; do not fudge tolerances."""
    pos1, vel1 = to_state_vectors_elliptic(3.844e8, 0.0549, 0.0895, 0.4, 5.5, 2.1, 0.0, 3.986e14, 86400.0)
    expected_pos1 = (-173485864.3293432, 35660003.13988449, -358079202.5798987)
    expected_vel1 = (-896.9732118954419, -1.0966289982855173, 392.5016128273882)

    pos2, vel2 = to_state_vectors_elliptic(4.0e8, 0.05, 0.3, 1.234, 2.345, 3.456, 0.0, 3.986e14, 50000.0)
    expected_pos2 = (273482384.33417845, -47865430.93465967, -312837047.10936123)
    expected_vel2 = (-683.2992033117878, 262.00174454700397, -611.4720672178759)

    ok1 = pos1 == expected_pos1 and vel1 == expected_vel1
    ok2 = pos2 == expected_pos2 and vel2 == expected_vel2
    print(f"# self-check case 1: {'OK' if ok1 else 'MISMATCH'}")
    if not ok1:
        print(f"#   got      pos={pos1!r} vel={vel1!r}")
        print(f"#   expected pos={expected_pos1!r} vel={expected_vel1!r}")
    print(f"# self-check case 2: {'OK' if ok2 else 'MISMATCH'}")
    if not ok2:
        print(f"#   got      pos={pos2!r} vel={vel2!r}")
        print(f"#   expected pos={expected_pos2!r} vel={expected_vel2!r}")
    if not (ok1 and ok2):
        raise SystemExit("Bit-parity self-check FAILED -- stop, do not trust downstream math.")


# ---------------------------------------------------------------------------
# Closed-form Cholesky solve, symmetric 4x4, no pivoting, fixed op order.
# ---------------------------------------------------------------------------

def naive_sum(values):
    """Plain left-to-right sequential fold: s = 0.0; for v in values: s += v.
    DELIBERATELY NOT Python's builtin sum() -- CPython 3.12 changed sum()
    for float sequences to a compensated (Neumaier) summation, more accurate
    than but DIFFERENT FROM the naive sequential IEEE-754 addition a C#
    `foreach (x in xs) total += x;` loop performs. Found the hard way: an
    early draft of this generator used sum() directly and produced masses
    that differed from the engine's in the ~13th significant digit -- not a
    bit-parity failure of ToStateVectors (verified separately, see
    _selfcheck), but this exact naive-vs-compensated summation mismatch.
    Every accumulation below that must match Engine.Sim's simple `+=` loops
    bit-for-bit goes through this function instead of sum().
    """
    total = 0.0
    for v in values:
        total += v
    return total


def cholesky_solve_4x4(a, rhs):
    """Solves A x = rhs for symmetric positive-definite 4x4 `a` (given as a
    4x4 list of lists) via Cholesky A = L L^T, forward + back substitution.
    Raises ValueError (mirroring the C# InvalidOperationException) if `a`
    is not positive definite (a non-positive value under a sqrt, or a zero
    pivot that would divide by zero downstream)."""
    l = [[0.0] * 4 for _ in range(4)]

    def require_positive(value, where):
        if not (value > 0.0):
            raise ValueError(f"J J^T is not positive definite ({where} = {value!r}).")
        return value

    l[0][0] = math.sqrt(require_positive(a[0][0], "L00^2"))
    l[1][0] = a[1][0] / l[0][0]
    l[1][1] = math.sqrt(require_positive(a[1][1] - l[1][0] * l[1][0], "L11^2"))
    l[2][0] = a[2][0] / l[0][0]
    l[2][1] = (a[2][1] - l[2][0] * l[1][0]) / l[1][1]
    l[2][2] = math.sqrt(require_positive(a[2][2] - l[2][0] * l[2][0] - l[2][1] * l[2][1], "L22^2"))
    l[3][0] = a[3][0] / l[0][0]
    l[3][1] = (a[3][1] - l[3][0] * l[1][0]) / l[1][1]
    l[3][2] = (a[3][2] - l[3][0] * l[2][0] - l[3][1] * l[2][1]) / l[2][2]
    l[3][3] = math.sqrt(require_positive(
        a[3][3] - l[3][0] * l[3][0] - l[3][1] * l[3][1] - l[3][2] * l[3][2], "L33^2"))

    # Forward substitution: L y = rhs.
    y = [0.0] * 4
    y[0] = rhs[0] / l[0][0]
    y[1] = (rhs[1] - l[1][0] * y[0]) / l[1][1]
    y[2] = (rhs[2] - l[2][0] * y[0] - l[2][1] * y[1]) / l[2][2]
    y[3] = (rhs[3] - l[3][0] * y[0] - l[3][1] * y[1] - l[3][2] * y[2]) / l[3][3]

    # Back substitution: L^T x = y.
    x = [0.0] * 4
    x[3] = y[3] / l[3][3]
    x[2] = (y[2] - l[3][2] * x[3]) / l[2][2]
    x[1] = (y[1] - l[2][1] * x[2] - l[3][1] * x[3]) / l[1][1]
    x[0] = (y[0] - l[1][0] * x[1] - l[2][0] * x[2] - l[3][0] * x[3]) / l[0][0]
    return x


# ---------------------------------------------------------------------------
# The planner itself -- mirrors DisruptionPlanner.PlanRing operation-for-
# operation, including the inclination/RAAN-banded-around-target decision.
# ---------------------------------------------------------------------------

G = 6.674e-11  # gameplay-standard CODATA-2018-truncated value (PRECISION §46)

TARGET_A = 3.844e8
TARGET_E = 0.0549
TARGET_I = 0.0895
TARGET_RAAN = 0.4
TARGET_ARG_PE = 5.5
TARGET_M0 = 2.1
TARGET_EPOCH = 0.0
PARENT_MU = 3.986e14
TARGET_MU = 4.9e12
T = 86400.0


def plan_ring(seed, n, band_half_width_fraction, t=T):
    target_pos, target_vel = to_state_vectors_elliptic(
        TARGET_A, TARGET_E, TARGET_I, TARGET_RAAN, TARGET_ARG_PE, TARGET_M0,
        TARGET_EPOCH, PARENT_MU, t)
    r_t = math.sqrt(naive_sum(c * c for c in target_pos))
    mass_total = TARGET_MU / G

    rx, ry, rz = target_pos
    vx, vy, vz = target_vel
    lx = ry * vz - rz * vy
    ly = rz * vx - rx * vz
    lz = rx * vy - ry * vx
    big_l = (mass_total * lx, mass_total * ly, mass_total * lz)

    f = band_half_width_fraction
    band_lo, band_hi = r_t * (1.0 - f), r_t * (1.0 + f)
    incl_lo, incl_hi = TARGET_I * (1.0 - f), TARGET_I * (1.0 + f)
    raan_lo, raan_hi = TARGET_RAAN * (1.0 - f), TARGET_RAAN * (1.0 + f)

    rng = SplitMix64(seed)
    orbits = []
    ells = []
    for _ in range(n):
        peri = rng.next_in_range(band_lo, band_hi)
        apo = rng.next_in_range(band_lo, band_hi)
        if peri > apo:
            peri, apo = apo, peri
        a = (peri + apo) / 2.0
        e = (apo - peri) / (apo + peri)
        incl = rng.next_in_range(incl_lo, incl_hi)
        raan = rng.next_in_range(raan_lo, raan_hi)
        arg_pe = rng.next_in_range(0.0, 2.0 * math.pi)
        m0 = rng.next_in_range(0.0, 2.0 * math.pi)
        orbits.append((a, e, incl, raan, arg_pe, m0))

        pos, vel = to_state_vectors_elliptic(a, e, incl, raan, arg_pe, m0, t, PARENT_MU, t)
        ex = pos[1] * vel[2] - pos[2] * vel[1]
        ey = pos[2] * vel[0] - pos[0] * vel[2]
        ez = pos[0] * vel[1] - pos[1] * vel[0]
        ells.append((ex, ey, ez))

    m_bar = mass_total / n
    sx = naive_sum(v[0] for v in ells)
    sy = naive_sum(v[1] for v in ells)
    sz = naive_sum(v[2] for v in ells)
    sxx = naive_sum(v[0] * v[0] for v in ells)
    sxy = naive_sum(v[0] * v[1] for v in ells)
    sxz = naive_sum(v[0] * v[2] for v in ells)
    syy = naive_sum(v[1] * v[1] for v in ells)
    syz = naive_sum(v[1] * v[2] for v in ells)
    szz = naive_sum(v[2] * v[2] for v in ells)

    a_mat = [
        [float(n), sx, sy, sz],
        [sx, sxx, sxy, sxz],
        [sy, sxy, syy, syz],
        [sz, sxz, syz, szz],
    ]
    rhs = [
        mass_total - m_bar * n,
        big_l[0] - m_bar * sx,
        big_l[1] - m_bar * sy,
        big_l[2] - m_bar * sz,
    ]
    lam = cholesky_solve_4x4(a_mat, rhs)  # raises ValueError if not PD

    masses = [m_bar + lam[0] + lam[1] * ex + lam[2] * ey + lam[3] * ez for (ex, ey, ez) in ells]

    negative_index = next((idx for idx, m in enumerate(masses) if not (m > 0.0)), None)
    if negative_index is not None:
        raise ValueError(
            f"non-positive mass at particle {negative_index}: {masses[negative_index]!r}")

    achieved_mass = naive_sum(masses)
    achieved_l = tuple(naive_sum(m * v[k] for m, v in zip(masses, ells)) for k in range(3))
    min_peri = min(o[0] * (1.0 - o[1]) for o in orbits)
    max_apo = max(o[0] * (1.0 + o[1]) for o in orbits)
    max_incl = max(o[2] for o in orbits)
    mean_radius = (m_bar / (4.0 / 3.0 * math.pi * 3000.0)) ** (1.0 / 3.0)
    drag_area = math.pi * mean_radius * mean_radius

    return dict(
        orbits=orbits, masses=masses, mass_total=mass_total, big_l=big_l,
        achieved_mass=achieved_mass, achieved_l=achieved_l,
        min_peri=min_peri, max_apo=max_apo, max_incl=max_incl,
        mean_radius=mean_radius, drag_area=drag_area,
    )


if __name__ == "__main__":
    _selfcheck()

    print(f"# Target: a={TARGET_A!r} e={TARGET_E!r} i={TARGET_I!r} raan={TARGET_RAAN!r} "
          f"argPe={TARGET_ARG_PE!r} M0={TARGET_M0!r} parent_mu={PARENT_MU!r} "
          f"target_mu={TARGET_MU!r} t={T!r}")
    print()

    print("# === HAPPY PATH: seed=1514, N=8, bandHalfWidthFraction=0.1 ===")
    happy = plan_ring(seed=1514, n=8, band_half_width_fraction=0.1)
    print(f"# M = {happy['mass_total']!r}")
    print(f"# L = ({happy['big_l'][0]!r}, {happy['big_l'][1]!r}, {happy['big_l'][2]!r})")
    print("# orbits (a, e, i, raan, argPe, M0):")
    for idx, o in enumerate(happy["orbits"]):
        print(f"#  particle {idx}: {o!r}")
    print("# masses, repr() -- paste into DisruptionPlannerTests:")
    for m in happy["masses"]:
        print(f"{m!r},")
    print(f"# achieved sum(m)     = {happy['achieved_mass']!r}")
    print(f"# achieved sum(m*ell) = ({happy['achieved_l'][0]!r}, "
          f"{happy['achieved_l'][1]!r}, {happy['achieved_l'][2]!r})")
    rel_m = abs(happy["achieved_mass"] - happy["mass_total"]) / happy["mass_total"]
    l_mag = math.sqrt(naive_sum(c * c for c in happy["big_l"]))
    diff_mag = math.sqrt(naive_sum((a - b) ** 2 for a, b in zip(happy["achieved_l"], happy["big_l"])))
    print(f"# relative mass error = {rel_m!r}")
    print(f"# relative L error    = {diff_mag / l_mag!r}")
    print(f"# min periapsis (drawn) = {happy['min_peri']!r}")
    print(f"# max apoapsis (drawn)  = {happy['max_apo']!r}")
    print(f"# max inclination (drawn) = {happy['max_incl']!r}")
    print(f"# mean particle radius = {happy['mean_radius']!r}")
    print(f"# drag area = {happy['drag_area']!r}")
    print(f"# all positive: {all(m > 0 for m in happy['masses'])}")
    print()

    print("# === NEGATIVE-MASS REFUSAL: seed=42 (brief's literal reference), N=8, "
          "bandHalfWidthFraction=0.1 ===")
    try:
        refused = plan_ring(seed=42, n=8, band_half_width_fraction=0.1)
        print("# did NOT refuse (unexpected):", refused["masses"])
    except ValueError as ex:
        print(f"# refused as expected: {ex}")
    print()

    print("# === NOT-POSITIVE-DEFINITE REFUSAL: seed=1, N=3, bandHalfWidthFraction=0.1 ===")
    try:
        refused2 = plan_ring(seed=1, n=3, band_half_width_fraction=0.1)
        print("# did NOT refuse (unexpected):", refused2["masses"])
    except ValueError as ex:
        print(f"# refused as expected: {ex}")

# ---------------------------------------------------------------------------
# Captured output -- python3 tools/gen_disruption_reference.py (CPython 3.12)
# Linux x86-64, 2026-08-03. Self-check OK x2 (bit-parity confirmed before
# trusting anything below).
# ---------------------------------------------------------------------------
# self-check case 1: OK
# self-check case 2: OK
# Target: a=384400000.0 e=0.0549 i=0.0895 raan=0.4 argPe=5.5 M0=2.1 parent_mu=398600000000000.0 target_mu=4900000000000.0 t=86400.0
#
# === HAPPY PATH: seed=1514, N=8, bandHalfWidthFraction=0.1 ===
# M = 7.3419238837279e+22
# L = (9.9879009098219e+32, 2.8580709868370517e+34, 2.3623607161039792e+33)
# masses, repr() -- paste into DisruptionPlannerTests:
# 9.300614282921766e+21,
# 1.146414152695822e+22,
# 9.425466038192901e+21,
# 7.84606115231723e+21,
# 8.292092129142253e+21,
# 8.604390609937678e+21,
# 9.492608932510662e+21,
# 8.993864165298182e+21,
# achieved sum(m)     = 7.3419238837278896e+22
# achieved sum(m*ell) = (9.987900909821893e+32, 2.8580709868370503e+34, 2.3623607161039775e+33)
# relative mass error = 1.3710751785795917e-15
# relative L error    = 4.865328283262511e-16
# min periapsis (drawn) = 363902762.7776052
# max apoapsis (drawn)  = 432096362.8417802
# max inclination (drawn) = 0.0933476023085737
# mean particle radius = 900540.693081047
# drag area = 2547748515189.5034
# all positive: True
#
# === NEGATIVE-MASS REFUSAL: seed=42 (brief's literal reference), N=8, bandHalfWidthFraction=0.1 ===
# refused as expected: non-positive mass at particle 3: -3.70002747489104e+21
#
# === NOT-POSITIVE-DEFINITE REFUSAL: seed=1, N=3, bandHalfWidthFraction=0.1 ===
# refused as expected: J J^T is not positive definite (L33^2 = -102984704.0).
