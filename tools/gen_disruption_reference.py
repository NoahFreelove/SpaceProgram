#!/usr/bin/env python3
"""Phase 13b Task 5 reference values: the disruption planner's closed-form
conservation solve (design record docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md
§9; spec pin (h), PRECISION §46). stdlib only (this project's standing
stdlib-only-reference-scripts rule) -- no numpy, no SciPy.

FIX ROUND 1 (post-review): this version replaces the original generator
after four findings -- one Critical, three Important:

  CRITICAL: particleCount < 4 was accepted and could return a plan
  violating pin (h) by up to 2.4e-1 relative (roundoff lets J J^T's tiny
  pivots slip past a naive "> 0" gate for a system that is singular BY
  CONSTRUCTION when N < 4). Fixed: DisruptionPlanner.PlanRing now rejects
  particleCount < 4 as an argument error, and this generator mirrors that.

  IMPORTANT: this file's own "Captured output" block had gone stale
  (pre-dated a naive_sum() fix, see below) -- contradicted both the live
  script and the pinned tests. Regenerated at the bottom, LAST, after every
  other fix below, since each one changes the reference numbers.

  IMPORTANT: inclination/RAAN banding is now ADDITIVE around the target's
  own values, with range hygiene, not multiplicative. The original
  multiplicative i0*(1+-f) / raan0*(1+-f) design (1) makes an EQUATORIAL
  target (i0=0 -- the spec's own headline ring case) refuse for every seed,
  since a multiplicative band around zero never leaves zero; (2) breaks
  Omega-origin invariance, since Omega and Omega+2*pi multiply to unrelated
  bands; (3) can draw an inclination above pi or push the population's
  apoapsis past the parent's SOI, both states Task 4's own spawn validation
  refuses on. See plan_ring()'s docstring for the fix.

  IMPORTANT (honesty): the refusal message previously suggested "wider band
  or more particles" as if that reliably fixes a negative-mass refusal --
  a claim FIX ROUND 2 found to be false and corrected below.

FIX ROUND 2 (post-review, re-review): two new findings plus a controller
adjudication of the equatorial case flagged in round 1's report:

  ADJUDICATION -- the round-1 equatorial workaround (bandHalfWidthFraction
  ~= 0.9, framed as "the physics requires a wide band here") was WRONG. The
  reviewer proved the real cause: at i0=0 there is no ascending node, so
  Omega is not merely small there, it is PHYSICALLY MEANINGLESS -- banding
  a meaningless coordinate around a value that means nothing manufactures
  an artificial one-sided tilt fan (every particle's off-axis contribution
  pushed the same direction). Fix: when the inclination band's lower edge
  touches the pole -- exactly i0 <= deltaI, a plain double comparison, no
  epsilon -- Omega is now drawn uniformly over the FULL [0, 2*pi) instead
  of the banded range. This alone restores the CONVENTIONAL
  bandHalfWidthFraction=0.1 as workable for an i=0 target (40 of the first
  500 seeds succeed; seed=35 is the first). No solver change needed. The
  round-1 f=0.9 test/reference case is DROPPED (not kept as a second case):
  now that the actual fix works at the conventional band, keeping a
  "wide band also works" case adds nothing and risks reviving the
  wide-band-workaround narrative review just rejected.

  NEW FINDING (Important): the "refuses across every bandHalfWidthFraction
  from 0.01 to 0.99" claim about seed=42 (the negative-mass reference) was
  simply FALSE. Re-swept against the FINAL code (0.01-0.99, step 0.01, 99
  values, INCLUDING the degenerate-pole rule above -- which also fires for
  THIS target once deltaI = f*0.25 exceeds i0 = 0.0895, i.e. roughly
  f > 0.358, so this is not a "never pole-degenerate" case as an earlier
  draft of this note claimed): 21 succeed, forming the CONTIGUOUS band
  [0.15, 0.35]. (An earlier measurement against round-1-only behavior,
  before the degenerate-pole rule existed, found 41 successes extending to
  f=0.55 -- the reviewer's own independent count matched that number
  exactly, but the pole rule legitimately changes the outcome for f > 0.358
  at this seed, since it is a separately-justified, correct rule in its own
  right, not a regression.) The honest claim is narrower: widening the band
  is not a RELIABLE fix (78 of 99 values still fail), not that it NEVER
  works.

  NEW FINDING (Important): the "the Omega band lacks a sign change"
  explanation for why some bandHalfWidthFraction values fail was itself
  wrong -- e.g. at f=0.5, deltaOmega = 0.5*pi ~= 90 degrees, comfortably
  spanning both signs of sin/cos already. Re-classified every one of the
  78 failures (of the 99-value sweep above) via a from-scratch linear-
  feasibility check (does ANY positive-mass point exist satisfying the
  same 4 linear constraints, not just the closed-form minimum-norm one --
  equivalent to asking whether the target specific angular momentum lies
  in the convex hull of the drawn population's own; see lp_feasible() and
  _draw_ells_and_target()/_min_norm_masses() below, a minimal two-phase-
  simplex solver written because no numpy/scipy is available in this
  environment). FIRST ATTEMPT at this check was itself numerically broken:
  feeding the LP the raw (M ~ 1e22, L ~ 1e33) scale directly alongside ell
  components ~1e10-1e11 produced a phase-1 objective of about -2e18 --
  IMPOSSIBLE for a sum of non-negative artificial variables, i.e. the
  ~20-order-of-magnitude spread wrecked the tableau arithmetic. Fixed by
  normalizing to a per-unit-mass target (weights summing to 1, target
  specific angular momentum L/M) before solving -- same spirit as this
  method's own Jacobi equilibration. Result with the fixed check: two
  DISTINCT mechanisms, and they do NOT split cleanly by band width -- 9
  values (f in [0.01, 0.09], a clean contiguous band immediately below the
  success band) are genuinely INFEASIBLE (no positive-mass solution exists
  at all), and 69 values (everything else -- f in [0.10, 0.14] union
  [0.36, 0.99]) ARE feasible -- a positive solution exists -- but the
  specific minimum-norm point this method returns isn't it.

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
exact) formatting. Must print OK x2 -- confirmed OK on this machine (CPython
3.12, Linux x86-64, glibc libm).

NAIVE SUMMATION -- also required, and easy to miss: CPython 3.12's builtin
sum() uses compensated (Neumaier) summation for float sequences, NOT the
naive sequential fold Engine.Sim's C# `foreach` loops use. Found the hard
way in the original version of this file: the 8-particle happy-path masses
disagreed with the engine at the ~13th significant digit despite the
ToStateVectors self-check passing 2/2. Every accumulation that must match
the engine bit-for-bit goes through the explicit naive_sum() helper below
instead of sum().

FULL BIT-PARITY, this round -- every reference case below (happy path,
negative-mass refusal, not-positive-definite refusal, the equatorial
success case, and the SOI/Omega-invariance structural checks) was verified
against the live C# engine via a temporary xUnit scratch test before being
pinned into DisruptionPlannerTests.cs. All matched bit-for-bit.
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


def naive_sum(values):
    """Plain left-to-right sequential fold: s = 0.0; for v in values: s += v.
    DELIBERATELY NOT Python's builtin sum() -- see the module docstring's
    "NAIVE SUMMATION" section. Every accumulation that must match Engine.Sim's
    simple `+=` loops bit-for-bit goes through this function instead."""
    total = 0.0
    for v in values:
        total += v
    return total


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


def normalize_angle_to_two_pi(x):
    """OrbitalMechanics-adjacent helper (DisruptionPlanner.NormalizeAngleToTwoPi),
    transcribed operation-for-operation: x - 2*pi*floor(x/(2*pi)). See that
    method's own doc comment for the exactness caveat (an addition of 2*pi
    is not universally invertible in IEEE-754 -- verified: 1.0, 3.0, pi, and
    5.5 all round-trip through "+2*pi then reduce"; 0.4 does not)."""
    two_pi = 2.0 * math.pi
    return x - two_pi * math.floor(x / two_pi)


# ---------------------------------------------------------------------------
# Jacobi-equilibrated closed-form Cholesky solve, symmetric 4x4, no
# pivoting, fixed op order (DisruptionPlanner.SolveSymmetric4x4Equilibrated).
# ---------------------------------------------------------------------------

def cholesky_solve_4x4_equilibrated(a, rhs):
    """Solves A x = rhs for symmetric positive-definite 4x4 `a`. Equilibrates
    first (scales row/col k by 1/sqrt(a[k][k]), a congruence transform that
    preserves positive-definiteness while collapsing the scale disparity a
    near-equatorial population's tiny off-axis rows have against the
    dominant "N particles" / in-plane rows), THEN Cholesky-decomposes the
    equilibrated system, forward/back-substitutes, and unscales. Raises
    ValueError (mirroring the C# InvalidOperationException) if any diagonal
    (including the initial equilibration divisors) is not positive."""
    def require_positive(value, where):
        if not (value > 0.0):
            raise ValueError(f"J J^T is not positive definite ({where} = {value!r}).")
        return value

    d = [1.0 / math.sqrt(require_positive(a[k][k], f"diagonal[{k}]")) for k in range(4)]
    ae = [[a[i][j] * d[i] * d[j] for j in range(4)] for i in range(4)]
    be = [rhs[i] * d[i] for i in range(4)]

    l = [[0.0] * 4 for _ in range(4)]
    l[0][0] = math.sqrt(require_positive(ae[0][0], "L00^2"))
    l[1][0] = ae[1][0] / l[0][0]
    l[1][1] = math.sqrt(require_positive(ae[1][1] - l[1][0] * l[1][0], "L11^2"))
    l[2][0] = ae[2][0] / l[0][0]
    l[2][1] = (ae[2][1] - l[2][0] * l[1][0]) / l[1][1]
    l[2][2] = math.sqrt(require_positive(ae[2][2] - l[2][0] * l[2][0] - l[2][1] * l[2][1], "L22^2"))
    l[3][0] = ae[3][0] / l[0][0]
    l[3][1] = (ae[3][1] - l[3][0] * l[1][0]) / l[1][1]
    l[3][2] = (ae[3][2] - l[3][0] * l[2][0] - l[3][1] * l[2][1]) / l[2][2]
    l[3][3] = math.sqrt(require_positive(
        ae[3][3] - l[3][0] * l[3][0] - l[3][1] * l[3][1] - l[3][2] * l[3][2], "L33^2"))

    y = [0.0] * 4
    y[0] = be[0] / l[0][0]
    y[1] = (be[1] - l[1][0] * y[0]) / l[1][1]
    y[2] = (be[2] - l[2][0] * y[0] - l[2][1] * y[1]) / l[2][2]
    y[3] = (be[3] - l[3][0] * y[0] - l[3][1] * y[1] - l[3][2] * y[2]) / l[3][3]

    xt = [0.0] * 4
    xt[3] = y[3] / l[3][3]
    xt[2] = (y[2] - l[3][2] * xt[3]) / l[2][2]
    xt[1] = (y[1] - l[2][1] * xt[2] - l[3][1] * xt[3]) / l[1][1]
    xt[0] = (y[0] - l[1][0] * xt[1] - l[2][0] * xt[2] - l[3][0] * xt[3]) / l[0][0]

    return [xt[k] * d[k] for k in range(4)]


# ---------------------------------------------------------------------------
# Investigative only -- NOT part of the planner's own math, not transcribed
# from any C# code. A minimal two-phase-simplex LP feasibility check, used
# only to classify WHY a given (seed, bandHalfWidthFraction) combination
# fails: is there NO positive-mass solution at all ("infeasible"), or does
# one exist but the closed-form minimum-norm point isn't it
# ("min-norm-not-positive despite feasibility")? Written from scratch
# because no numpy/scipy is available in this environment (fix round 2,
# NEW FINDING 2's re-sweep). Answers exactly: does there exist w >= 0 with
# A w = b? (Here A's rows are [1...1; ellx; elly; ellz] and b = (M, Lx, Ly,
# Lz) -- the same J/b as the real solve -- so feasibility here is exactly
# "does a positive mass assignment exist", independent of which particular
# point the minimum-norm solve happens to pick.)
# ---------------------------------------------------------------------------

def lp_feasible(a_rows, b_vec, tol=1e-9):
    """Two-phase simplex, Phase 1 only (minimize sum of artificials).
    Returns (feasible: bool, phase1_objective: float)."""
    m = len(a_rows)
    n = len(a_rows[0])
    a_rows = [row[:] for row in a_rows]
    b_vec = b_vec[:]
    for i in range(m):
        if b_vec[i] < 0:
            a_rows[i] = [-x for x in a_rows[i]]
            b_vec[i] = -b_vec[i]

    num_cols = n + m
    tableau = [a_rows[i][:] + [1.0 if j == i else 0.0 for j in range(m)] + [b_vec[i]]
               for i in range(m)]
    cost = [0.0] * n + [1.0] * m
    obj = [0.0] * (num_cols + 1)
    for j in range(num_cols):
        obj[j] = cost[j] - naive_sum(tableau[i][j] for i in range(m))
    obj[num_cols] = -naive_sum(b_vec)

    for _ in range(1000):
        entering, best = None, -tol
        for j in range(num_cols):
            if obj[j] < best:
                best, entering = obj[j], j
        if entering is None:
            break
        leaving_row, best_ratio = None, None
        for i in range(m):
            if tableau[i][entering] > tol:
                ratio = tableau[i][num_cols] / tableau[i][entering]
                if best_ratio is None or ratio < best_ratio - 1e-12:
                    best_ratio, leaving_row = ratio, i
        if leaving_row is None:
            break
        pivot = tableau[leaving_row][entering]
        tableau[leaving_row] = [x / pivot for x in tableau[leaving_row]]
        for i in range(m):
            if i != leaving_row and abs(tableau[i][entering]) > 1e-15:
                factor = tableau[i][entering]
                tableau[i] = [tableau[i][j] - factor * tableau[leaving_row][j]
                              for j in range(num_cols + 1)]
        factor = obj[entering]
        obj = [obj[j] - factor * tableau[leaving_row][j] for j in range(num_cols + 1)]

    phase1_obj = -obj[num_cols]
    return phase1_obj < 1e-7, phase1_obj


# ---------------------------------------------------------------------------
# The planner itself -- mirrors DisruptionPlanner.PlanRing operation-for-
# operation, including the additive-banding-around-target fix and Omega
# canonicalization.
# ---------------------------------------------------------------------------

G = 6.674e-11  # gameplay-standard CODATA-2018-truncated value (PRECISION §46)
INCLINATION_HALFWIDTH_RADIANS_PER_UNIT_BAND = 0.25
RAAN_HALFWIDTH_RADIANS_PER_UNIT_BAND = math.pi
MINIMUM_PARTICLE_COUNT = 4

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

# Earth's own SOI around a Sun-like parent (real-ish values; only used so
# the SOI-refusal check has something finite to compare against, matching
# the C# tests' 3-level Sun->Earth->Luna hierarchy).
MU_SUN = 1.327e20
A_EARTH_REAL = 1.496e11
EARTH_SOI_REAL = A_EARTH_REAL * (PARENT_MU / MU_SUN) ** 0.4


def _draw_ells_and_target(target_a, target_e, target_i, target_raan, target_arg_pe, target_m0,
                           parent_mu, target_mu, seed, n, band_half_width_fraction, t):
    """The draw half of PlanRing: target mass/L plus the N drawn orbits and
    their ell vectors. Split out from plan_ring() so the fix round 2
    investigative sweep (which needs the raw ells/M/L to run its OWN
    feasibility check, not just the mass solve) can reuse the identical
    draw logic rather than a second, driftable copy of it."""
    # Canonicalize Omega BEFORE any trig -- both for the target's own state
    # (hence L) and for the band center below. See
    # DisruptionPlanner.PlanRing's own doc comment ("Canonicalize Ω BEFORE
    # it is ever fed to trig") for why this must happen for the WHOLE plan
    # to be Omega-origin invariant, not just the drawn population.
    canonical_raan = normalize_angle_to_two_pi(target_raan)

    target_pos, target_vel = to_state_vectors_elliptic(
        target_a, target_e, target_i, canonical_raan, target_arg_pe, target_m0,
        0.0, parent_mu, t)
    r_t = math.sqrt(naive_sum(c * c for c in target_pos))
    mass_total = target_mu / G

    rx, ry, rz = target_pos
    vx, vy, vz = target_vel
    lx = ry * vz - rz * vy
    ly = rz * vx - rx * vz
    lz = rx * vy - ry * vx
    big_l = (mass_total * lx, mass_total * ly, mass_total * lz)

    f = band_half_width_fraction
    band_lo, band_hi = r_t * (1.0 - f), r_t * (1.0 + f)

    delta_i = f * INCLINATION_HALFWIDTH_RADIANS_PER_UNIT_BAND
    # Clamp BOTH ends with the same monotonic clamp (fix round 2 fold-in):
    # an authoring error putting target_i outside [0, pi] cannot invert
    # these bounds, since clamp() preserves order between two inputs that
    # were already ordered.
    incl_lo = max(0.0, min(math.pi, target_i - delta_i))
    incl_hi = max(0.0, min(math.pi, target_i + delta_i))

    # Degenerate-pole rule (fix round 2 adjudication): an exactly equatorial
    # (or near-equatorial-enough-to-touch-the-pole-band) target has no
    # ascending node -- Omega is physically meaningless there, not merely
    # small. Banding a meaningless coordinate manufactures an artificial
    # one-sided tilt fan. Exact boundary test, no epsilon.
    inclination_touches_degenerate_pole = target_i <= delta_i

    delta_raan = f * RAAN_HALFWIDTH_RADIANS_PER_UNIT_BAND
    raan_lo = canonical_raan - delta_raan
    raan_hi = canonical_raan + delta_raan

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
        if inclination_touches_degenerate_pole:
            raan = rng.next_in_range(0.0, 2.0 * math.pi)
        else:
            raan = normalize_angle_to_two_pi(rng.next_in_range(raan_lo, raan_hi))
        arg_pe = rng.next_in_range(0.0, 2.0 * math.pi)
        m0 = rng.next_in_range(0.0, 2.0 * math.pi)
        orbits.append((a, e, incl, raan, arg_pe, m0))

        pos, vel = to_state_vectors_elliptic(a, e, incl, raan, arg_pe, m0, t, parent_mu, t)
        ex = pos[1] * vel[2] - pos[2] * vel[1]
        ey = pos[2] * vel[0] - pos[0] * vel[2]
        ez = pos[0] * vel[1] - pos[1] * vel[0]
        ells.append((ex, ey, ez))

    return mass_total, big_l, ells, orbits


def _min_norm_masses(mass_total, big_l, ells, n):
    """The solve half of PlanRing: builds J J^T / rhs from ells and solves
    for the minimum-norm masses. Returns None if J J^T is not positive
    definite (mirrors the C# InvalidOperationException as a sentinel here,
    since this helper is also used by the investigative sweep which wants
    to keep going rather than raise)."""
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
    try:
        lam = cholesky_solve_4x4_equilibrated(a_mat, rhs)
    except ValueError:
        return None
    return [m_bar + lam[0] + lam[1] * ex + lam[2] * ey + lam[3] * ez for (ex, ey, ez) in ells]


def plan_ring(target_a, target_e, target_i, target_raan, target_arg_pe, target_m0,
              parent_mu, target_mu, parent_soi, seed, n, band_half_width_fraction, t):
    if n < MINIMUM_PARTICLE_COUNT:
        raise ValueError(
            f"particleCount must be >= {MINIMUM_PARTICLE_COUNT}, was {n}")

    mass_total, big_l, ells, orbits = _draw_ells_and_target(
        target_a, target_e, target_i, target_raan, target_arg_pe, target_m0,
        parent_mu, target_mu, seed, n, band_half_width_fraction, t)

    masses = _min_norm_masses(mass_total, big_l, ells, n)
    if masses is None:
        raise ValueError("J J^T is not positive definite.")

    negative_index = next((idx for idx, m in enumerate(masses) if not (m > 0.0)), None)
    if negative_index is not None:
        raise ValueError(
            f"non-positive mass at particle {negative_index}: {masses[negative_index]!r}")

    min_peri = min(o[0] * (1.0 - o[1]) for o in orbits)
    max_apo = max(o[0] * (1.0 + o[1]) for o in orbits)
    max_incl = max(o[2] for o in orbits)

    if max_apo >= parent_soi:
        raise ValueError(f"max apoapsis {max_apo!r} >= parent SOI {parent_soi!r}")

    m_bar = mass_total / n
    achieved_mass = naive_sum(masses)
    achieved_l = tuple(naive_sum(m * v[k] for m, v in zip(masses, ells)) for k in range(3))
    mean_radius = (m_bar / (4.0 / 3.0 * math.pi * 3000.0)) ** (1.0 / 3.0)
    drag_area = math.pi * mean_radius * mean_radius

    return dict(
        orbits=orbits, masses=masses, mass_total=mass_total, big_l=big_l,
        achieved_mass=achieved_mass, achieved_l=achieved_l,
        min_peri=min_peri, max_apo=max_apo, max_incl=max_incl,
        mean_radius=mean_radius, drag_area=drag_area,
    )


def _report(label, res):
    print(f"# === {label} ===")
    print(f"# M = {res['mass_total']!r}")
    print(f"# L = ({res['big_l'][0]!r}, {res['big_l'][1]!r}, {res['big_l'][2]!r})")
    print("# orbits (a, e, i, raan, argPe, M0):")
    for idx, o in enumerate(res["orbits"]):
        print(f"#  particle {idx}: {o!r}")
    print("# masses, repr() -- paste into DisruptionPlannerTests:")
    for m in res["masses"]:
        print(f"{m!r},")
    print(f"# achieved sum(m)     = {res['achieved_mass']!r}")
    print(f"# achieved sum(m*ell) = ({res['achieved_l'][0]!r}, "
          f"{res['achieved_l'][1]!r}, {res['achieved_l'][2]!r})")
    rel_m = abs(res["achieved_mass"] - res["mass_total"]) / res["mass_total"]
    l_mag = math.sqrt(naive_sum(c * c for c in res["big_l"]))
    diff_mag = math.sqrt(naive_sum((a - b) ** 2 for a, b in zip(res["achieved_l"], res["big_l"])))
    rel_l = diff_mag / l_mag if l_mag > 0.0 else float("nan")
    print(f"# relative mass error = {rel_m!r}")
    print(f"# relative L error    = {rel_l!r}")
    print(f"# min periapsis (drawn) = {res['min_peri']!r}")
    print(f"# max apoapsis (drawn)  = {res['max_apo']!r}")
    print(f"# max inclination (drawn) = {res['max_incl']!r}")
    print(f"# mean particle radius = {res['mean_radius']!r}")
    print(f"# drag area = {res['drag_area']!r}")
    print(f"# all positive: {all(m > 0 for m in res['masses'])}")
    print()


if __name__ == "__main__":
    _selfcheck()

    print(f"# Target: a={TARGET_A!r} e={TARGET_E!r} i={TARGET_I!r} raan={TARGET_RAAN!r} "
          f"argPe={TARGET_ARG_PE!r} M0={TARGET_M0!r} parent_mu={PARENT_MU!r} "
          f"target_mu={TARGET_MU!r} t={T!r}")
    print(f"# Earth SOI (real Sun-Earth orbit, a={A_EARTH_REAL!r}): {EARTH_SOI_REAL!r}")
    print()

    happy = plan_ring(TARGET_A, TARGET_E, TARGET_I, TARGET_RAAN, TARGET_ARG_PE, TARGET_M0,
                       PARENT_MU, TARGET_MU, EARTH_SOI_REAL, seed=1142, n=8,
                       band_half_width_fraction=0.1, t=T)
    _report("HAPPY PATH: seed=1142, N=8, bandHalfWidthFraction=0.1", happy)

    print("# === NEGATIVE-MASS REFUSAL: seed=42 (brief's literal reference), N=8, "
          "bandHalfWidthFraction=0.1 ===")
    try:
        plan_ring(TARGET_A, TARGET_E, TARGET_I, TARGET_RAAN, TARGET_ARG_PE, TARGET_M0,
                  PARENT_MU, TARGET_MU, EARTH_SOI_REAL, seed=42, n=8,
                  band_half_width_fraction=0.1, t=T)
        print("# did NOT refuse (unexpected)")
    except ValueError as ex:
        print(f"# refused as expected: {ex}")
    print()

    print("# === NOT-POSITIVE-DEFINITE REFUSAL: seed=1, N=4, bandHalfWidthFraction=1e-10 ===")
    try:
        plan_ring(TARGET_A, TARGET_E, TARGET_I, TARGET_RAAN, TARGET_ARG_PE, TARGET_M0,
                  PARENT_MU, TARGET_MU, EARTH_SOI_REAL, seed=1, n=4,
                  band_half_width_fraction=1e-10, t=T)
        print("# did NOT refuse (unexpected)")
    except ValueError as ex:
        print(f"# refused as expected: {ex}")
    print()

    print("# === PARTICLE-COUNT-BELOW-MINIMUM REFUSAL: N=3 ===")
    try:
        plan_ring(TARGET_A, TARGET_E, TARGET_I, TARGET_RAAN, TARGET_ARG_PE, TARGET_M0,
                  PARENT_MU, TARGET_MU, EARTH_SOI_REAL, seed=1, n=3,
                  band_half_width_fraction=0.1, t=T)
        print("# did NOT refuse (unexpected)")
    except ValueError as ex:
        print(f"# refused as expected: {ex}")
    print()

    print("# === EQUATORIAL (i=0) headline case, fix round 2: N=8, bandHalfWidthFraction=0.1 "
          "(the CONVENTIONAL band -- degenerate-pole rule, not a wide band) ===")
    first_success = None
    success_count = 0
    for seed in range(500):
        try:
            plan_ring(TARGET_A, TARGET_E, 0.0, TARGET_RAAN, TARGET_ARG_PE, TARGET_M0,
                      PARENT_MU, TARGET_MU, EARTH_SOI_REAL, seed=seed, n=8,
                      band_half_width_fraction=0.1, t=T)
            success_count += 1
            if first_success is None:
                first_success = seed
        except ValueError:
            pass
    print(f"# sweep seed 0..499: first success = {first_success}, "
          f"{success_count}/500 succeed")
    equatorial = plan_ring(TARGET_A, TARGET_E, 0.0, TARGET_RAAN, TARGET_ARG_PE, TARGET_M0,
                            PARENT_MU, TARGET_MU, EARTH_SOI_REAL, seed=first_success, n=8,
                            band_half_width_fraction=0.1, t=T)
    _report(f"EQUATORIAL (i=0) headline case: seed={first_success} (first success), "
            "N=8, bandHalfWidthFraction=0.1", equatorial)

    print("# === NEW FINDING re-sweep: seed=42, N=8, bandHalfWidthFraction 0.01-0.99 "
          "(step 0.01) -- how many succeed, and WHY do the rest fail? ===")
    f_successes = []
    f_infeasible = []
    f_feasible_but_minnorm_fails = []
    f_not_pd = []
    for i in range(1, 100):
        fv = i / 100.0
        M, big_l, ells, _orbits = _draw_ells_and_target(
            TARGET_A, TARGET_E, TARGET_I, TARGET_RAAN, TARGET_ARG_PE, TARGET_M0,
            PARENT_MU, TARGET_MU, seed=42, n=8, band_half_width_fraction=fv, t=T)
        masses = _min_norm_masses(M, big_l, ells, 8)
        if masses is None:
            f_not_pd.append(fv)
            continue
        if all(m > 0.0 for m in masses):
            f_successes.append(fv)
            continue
        # NORMALIZED formulation, not the raw (M, L) scale: weights w_i =
        # m_i/M sum to 1, target is specific angular momentum L/M. Mixing
        # M~1e22 and L~1e33 directly with ell components ~1e10-1e11 in the
        # same simplex tableau was tried first and gave a phase-1 objective
        # of about -2e18 -- IMPOSSIBLE for a sum of non-negative
        # artificial variables, i.e. numerically broken from the ~20-order-
        # of-magnitude spread. Normalizing first keeps every coefficient
        # within a tight, comparable range and gives a residual with a
        # clean order-of-magnitude gap between "genuinely infeasible"
        # (~1e-3 to 1e-2) and "feasible, numerical noise around zero"
        # (~1e-4 to 1e-6) -- see the fix round 2 report for the full
        # before/after comparison.
        ell_target = tuple(c / M for c in big_l)
        a_rows = [[1.0] * 8, [e[0] for e in ells], [e[1] for e in ells], [e[2] for e in ells]]
        _, resid = lp_feasible(a_rows, [1.0, ell_target[0], ell_target[1], ell_target[2]])
        (f_infeasible if resid >= 1e-3 else f_feasible_but_minnorm_fails).append(fv)

    print(f"# {len(f_successes)}/99 succeed: band = "
          f"[{min(f_successes)!r}, {max(f_successes)!r}]")
    print(f"# {len(f_infeasible)} genuinely INFEASIBLE (no positive-mass solution exists)")
    print(f"# {len(f_feasible_but_minnorm_fails)} FEASIBLE but the minimum-norm point isn't "
          f"positive: {f_feasible_but_minnorm_fails!r}")
    print(f"# {len(f_not_pd)} not-positive-definite (J J^T itself degenerate)")

    print("# === SOI REFUSAL: same seed/params as HAPPY PATH (max apoapsis 414889865.6 m) "
          "but a parent SOI of 4.08e8 m (< that apoapsis, > Luna's own 4.055e8 m apoapsis) ===")
    try:
        plan_ring(TARGET_A, TARGET_E, TARGET_I, TARGET_RAAN, TARGET_ARG_PE, TARGET_M0,
                  PARENT_MU, TARGET_MU, parent_soi=4.08e8, seed=1142, n=8,
                  band_half_width_fraction=0.1, t=T)
        print("# did NOT refuse (unexpected)")
    except ValueError as ex:
        print(f"# refused as expected: {ex}")
    print()

    print("# === OMEGA-ORIGIN INVARIANCE: raan=1.0 vs raan=1.0+2*pi, seed=1142, N=8, f=0.1 ===")
    plan_a = plan_ring(TARGET_A, TARGET_E, TARGET_I, 1.0, TARGET_ARG_PE, TARGET_M0,
                        PARENT_MU, TARGET_MU, EARTH_SOI_REAL, seed=1142, n=8,
                        band_half_width_fraction=0.1, t=T)
    plan_b = plan_ring(TARGET_A, TARGET_E, TARGET_I, 1.0 + 2.0 * math.pi, TARGET_ARG_PE, TARGET_M0,
                        PARENT_MU, TARGET_MU, EARTH_SOI_REAL, seed=1142, n=8,
                        band_half_width_fraction=0.1, t=T)
    print(f"# masses equal: {plan_a['masses'] == plan_b['masses']}")
    print(f"# orbits equal: {plan_a['orbits'] == plan_b['orbits']}")

# ---------------------------------------------------------------------------
# Captured output -- python3 tools/gen_disruption_reference.py (CPython 3.12)
# Linux x86-64, 2026-08-03 (fix round 2). Self-check OK x2 (bit-parity
# confirmed before trusting anything below). Every case cross-checked
# against the live C# engine (temporary xUnit scratch test) and matched
# bit-for-bit before being pinned into DisruptionPlannerTests.cs.
# ---------------------------------------------------------------------------
# self-check case 1: OK
# self-check case 2: OK
# Target: a=384400000.0 e=0.0549 i=0.0895 raan=0.4 argPe=5.5 M0=2.1 parent_mu=398600000000000.0 target_mu=4900000000000.0 t=86400.0
# Earth SOI (real Sun-Earth orbit, a=149600000000.0): 924694218.1735944
#
# === HAPPY PATH: seed=1142, N=8, bandHalfWidthFraction=0.1 ===
# M = 7.3419238837279e+22
# L = (9.9879009098219e+32, 2.8580709868370517e+34, 2.3623607161039792e+33)
# orbits (a, e, i, raan, argPe, M0):
#  particle 0: (377260649.7024535, 0.0310900240243166, 0.08583061820565906, 0.46239676558081505, 2.1488456884161025, 1.3820594905815624)
#  particle 1: (411132732.54883385, 0.009138491697827452, 0.08756744904238548, 0.26365125442673454, 5.135536651239598, 4.0984126359764)
#  particle 2: (367186123.5971154, 0.013931741363776319, 0.07595937624541592, 0.5013206123799699, 4.439388448793189, 5.24118907058444)
#  particle 3: (393838848.15206254, 0.036346285924269, 0.09683013169800753, 0.5039786005238296, 0.9418026483290035, 0.02916208387795061)
#  particle 4: (368444760.5043245, 0.011529124068212873, 0.10674308821028888, 0.19307531212262546, 5.622760956217555, 3.531927708020834)
#  particle 5: (398107101.70174265, 0.04134140814095693, 0.07068800798349895, 0.2537830771397807, 4.455008962623901, 1.106501313014267)
#  particle 6: (377166145.3384023, 0.02724216979197592, 0.10683242550974456, 0.669237742480764, 3.914655615412713, 1.2787623551926464)
#  particle 7: (391361452.7731186, 0.02652400664021563, 0.10126183108787609, 0.14380448631708498, 1.2757962944106507, 6.2725520850551115)
# masses, repr() -- paste into DisruptionPlannerTests:
#   1.0359928755999363e+22,
#   7.080240094162973e+21,
#   1.1594695224062974e+22,
#   9.102457785381056e+21,
#   8.46047561302618e+21,
#   8.850506057974403e+21,
#   1.0961517101828192e+22,
#   7.009418204843774e+21,
# achieved sum(m)     = 7.34192388372789e+22
# achieved sum(m*ell) = (9.987900909821882e+32, 2.8580709868370535e+34, 2.3623607161039798e+33)
# relative mass error = 1.2568189136979592e-15
# relative L error    = 6.459743467412576e-16
# min periapsis (drawn) = 362070581.4907928
# max apoapsis (drawn)  = 414889865.61193645
# max inclination (drawn) = 0.10683242550974456
# mean particle radius = 900540.693081047
# drag area = 2547748515189.5034
# all positive: True
#
# === NEGATIVE-MASS REFUSAL: seed=42 (brief's literal reference), N=8, bandHalfWidthFraction=0.1 ===
# refused as expected: non-positive mass at particle 3: -2.1596176146170548e+21
#
# === NOT-POSITIVE-DEFINITE REFUSAL: seed=1, N=4, bandHalfWidthFraction=1e-10 ===
# refused as expected: J J^T is not positive definite.
#
# === PARTICLE-COUNT-BELOW-MINIMUM REFUSAL: N=3 ===
# refused as expected: particleCount must be >= 4, was 3
#
# === EQUATORIAL (i=0) headline case, fix round 2: N=8, bandHalfWidthFraction=0.1 (the CONVENTIONAL band -- degenerate-pole rule, not a wide band) ===
# sweep seed 0..499: first success = 35, 40/500 succeed
# === EQUATORIAL (i=0) headline case: seed=35 (first success), N=8, bandHalfWidthFraction=0.1 ===
# M = 7.3419238837279e+22
# L = (0.0, 2.8695562485841033e+34, 0.0)
# orbits (a, e, i, raan, argPe, M0):
#  particle 0: (395727602.5955217, 0.030437163565539452, 0.02005602321294266, 2.2881512455311137, 4.759762280121398, 1.5037859959897266)
#  particle 1: (379593487.396874, 0.04670974002209301, 0.020857699608571985, 3.869319175026279, 2.4759926028842827, 5.628519558155765)
#  particle 2: (418315437.84203637, 0.017499936031917646, 0.012705923535470216, 5.772100416239114, 3.1662046247603164, 2.175042988628454)
#  particle 3: (399702225.406873, 0.01695455884049797, 0.002987072419315351, 5.727814386022743, 4.286164224556759, 3.51171838070942)
#  particle 4: (366170656.77170634, 0.017854570340021306, 1.4331369663003747e-05, 6.076632488530192, 3.3048258787132774, 1.1533622231273613)
#  particle 5: (378665948.3530039, 0.012251161946131186, 0.0009054755006250026, 0.04463662156169366, 0.4047809030808271, 2.705938983386276)
#  particle 6: (419406059.42395544, 0.008629045123259876, 0.006814435065641339, 0.5790842689295945, 3.2744536982667753, 2.244964013805134)
#  particle 7: (381802288.4969244, 0.053654464334480935, 0.005213626413844508, 1.6807052880894249, 2.6235080191870153, 0.06704639930619354)
# masses, repr() -- paste into DisruptionPlannerTests:
#   2.42976664942637e+21,
#   5.202238992171e+21,
#   5.812292373459488e+21,
#   8.11023708980182e+21,
#   1.9512344357789615e+22,
#   1.5185838161365268e+22,
#   3.1572625955313743e+21,
#   1.4009258617733814e+22,
# achieved sum(m)     = 7.341923883727875e+22
# achieved sum(m*ell) = (-4.053239664633446e+16, 2.869556248584088e+34, 7.571676873516646e+17)
# relative mass error = 3.3134316815673467e-15
# relative L error    = 5.3035213243682175e-15
# min periapsis (drawn) = 359632837.0239241
# max apoapsis (drawn)  = 425635931.24543566
# max inclination (drawn) = 0.020857699608571985
# mean particle radius = 900540.693081047
# drag area = 2547748515189.5034
# all positive: True
#
# === NEW FINDING re-sweep: seed=42, N=8, bandHalfWidthFraction 0.01-0.99 (step 0.01) -- how many succeed, and WHY do the rest fail? ===
# 21/99 succeed: band = [0.15, 0.35]
# 9 genuinely INFEASIBLE (no positive-mass solution exists)
# 69 FEASIBLE but the minimum-norm point isn't positive: [0.1, 0.11, 0.12, 0.13, 0.14, 0.36, 0.37, 0.38, 0.39, 0.4, 0.41, 0.42, 0.43, 0.44, 0.45, 0.46, 0.47, 0.48, 0.49, 0.5, 0.51, 0.52, 0.53, 0.54, 0.55, 0.56, 0.57, 0.58, 0.59, 0.6, 0.61, 0.62, 0.63, 0.64, 0.65, 0.66, 0.67, 0.68, 0.69, 0.7, 0.71, 0.72, 0.73, 0.74, 0.75, 0.76, 0.77, 0.78, 0.79, 0.8, 0.81, 0.82, 0.83, 0.84, 0.85, 0.86, 0.87, 0.88, 0.89, 0.9, 0.91, 0.92, 0.93, 0.94, 0.95, 0.96, 0.97, 0.98, 0.99]
# 0 not-positive-definite (J J^T itself degenerate)
# === SOI REFUSAL: same seed/params as HAPPY PATH (max apoapsis 414889865.6 m) but a parent SOI of 4.08e8 m (< that apoapsis, > Luna's own 4.055e8 m apoapsis) ===
# refused as expected: max apoapsis 414889865.61193645 >= parent SOI 408000000.0
#
# === OMEGA-ORIGIN INVARIANCE: raan=1.0 vs raan=1.0+2*pi, seed=1142, N=8, f=0.1 ===
# masses equal: True
# orbits equal: True
#
