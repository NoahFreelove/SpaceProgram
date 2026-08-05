#!/usr/bin/env python3
"""Phase 13b Task 15 (B3 prototype, decision input only -- NO engine change).

Design record: docs/PROPOSAL-PHASE-13B-INTERFACE-ADDENDUM.md §3.1 (decision
B3) and §44's "circular child" note in PRECISION.md. Architect ratified 13b
scope as "prototype-then-rule": ship an atan2-form `FromStateVectors`
evaluated OUTSIDE Engine.Sim, measure it against the engine's current
arccos-based derivation, and hand the measured results back as a queue-entry
decision (adopt engine-side, bit-breaking for existing elements pins and
requiring its own ratification + pin regeneration -- or document-and-accept).
No silent adoption; this file changes nothing under src/.

stdlib ONLY (this project's standing stdlib-only-reference-scripts rule) --
no numpy, no SciPy. This project's naive_sum()-instead-of-builtin-sum()
convention (see tools/gen_disruption_reference.py for the discovery story --
CPython's sum() over floats uses compensated/Neumaier summation, not the
plain left-to-right fold Engine.Sim's C# loops use) does not apply to this
file: every accumulation here is a fixed 2- or 3-term expression written
directly, not a variable-length reduction over a list, so plain Python `+`
already matches the engine bit-for-bit (see the NOTE just above the Vec3
helpers, below, for the full argument). Constants below are printed with
repr() so they paste back in exactly.

--------------------------------------------------------------------------
PART 1 -- transcription (arccos form), operation-for-operation from
src/Engine.Sim/OrbitalMechanics.cs:140-247 (`FromStateVectors`), plus its
callees WorldToOrbital/OrbitalToWorld (same file, lines ~256-258),
PerifocalBasis (lines ~113-131) and ToStateVectors (lines ~30-71, both the
elliptic AND hyperbolic branches -- the hyperbolic branch is new versus
tools/gen_disruption_reference.py, which only needed elliptic), and
KeplerSolver.SolveEccentricAnomaly / SolveHyperbolicAnomaly
(src/Engine.Sim/KeplerSolver.cs). `math.remainder` is Python 3.7+'s IEEE-754
remainder, matching C#'s Math.IEEERemainder (Wrap2Pi's own primitive).

PART 2 -- the atan2 form. NOT a transcription of anything in the engine --
a standard well-conditioned reformulation of the SAME two computations the
brief calls out, which resolves to THREE call sites that actually change
arithmetic (see below):
  - true anomaly nu, general (non-circular) case: universal r/v/h/mu form
    (Vallado's rv2coe family),
    nu = atan2(dot(r,v)*h/(mu*r), h^2/(mu*r) - 1). Valid for ANY e > 0
    (elliptic or hyperbolic, equatorial or inclined) with NO dependence on
    the eccentricity-vector DIRECTION at all -- only its magnitude enters,
    via `a`/`energy` upstream, and the sign of dot(r,v) falls out of the
    formula instead of needing a separate flip check. THIS site runs on
    every non-circular fixture, so it is the one responsible for the M0
    bit-changes the migration survey finds on the moderate-ellipse,
    hyperbolic-flyby, §B3, and near-circular fixtures below -- even away
    from the apsidal degeneracy it was designed to fix.
  - argument of periapsis omega: node-vector atan2,
    omega = atan2(dot(cross(nodeDir, eDir), hHat), dot(nodeDir, eDir)).
    This is the general form; substituting the engine's own equatorial
    convention (nodeDir = (1,0,0) always) reduces it EXACTLY to the
    engine's existing equatorial branch (already atan2 in the arccos code:
    atan2(+-eVec.y, eVec.x) keyed on h.z sign) -- so THIS site only
    actually changes arithmetic on the INCLINED omega branch (acos-based
    today); the equatorial branch is unchanged in substance. Inclination
    and RAAN are UNCHANGED in both forms (RAAN is already atan2 in the
    engine; inclination's acos was not in the brief's scope and is not
    touched here).
  - circular branch's true anomaly (measured from the node, since there is
    no periapsis to measure from): same node-vector atan2 trick,
    nu = atan2(dot(cross(nodeDir, r), hHat), dot(nodeDir, r)), replacing
    the acos + ad hoc `pastHalfOrbit` sign-flip check.

Both forms share the SAME argument validation, SAME circular/equatorial
threshold conventions, SAME downstream mean-anomaly recovery (elliptic
atan2-half-angle / hyperbolic atanh) -- only the three call sites above
differ. That keeps the comparison apples-to-apples: the measured deltas
below are attributable to THIS conditioning choice alone, not to some other
structural difference.

PART 3 -- fidelity gate: the arccos port must bit-reproduce 3 engine-pinned
element sets before anything downstream is trusted (house pattern:
struct.pack('<d', x) comparison). See FIDELITY_GATE_FIXTURES below for
sources; engine-side "R" (round-trip exact) values were captured via a
TEMPORARY xUnit scratch test (tests/Engine.Sim.Tests/ScratchB3Prototype.cs,
deleted before this commit -- not part of it) that called
OrbitalMechanics.FromStateVectors directly, mirroring this project's
standing bit-parity-self-check convention (see gen_disruption_reference.py).

PART 4 -- measurement: the SetMass-style round trip (state = ToStateVectors
(elements, t); elements' = FromStateVectors(state, mu', t); continuity error
= relative |ToStateVectors(elements', t) - state|), for both forms, on:
  - the actual §B3 circular-apsidal fixture (MuCascadeTests.cs'
    ShallowMoonSystemJson, SetMass_AllowsChildPeriapsisAboveParentSurface's
    own mu 1.0e16 -> 1.05e16), reproduced via the REAL SetMass path (not a
    hand-rolled guess -- see the note at CIRCULAR_APSIDAL_CASE below on why
    the first hand-rolled attempt at this file's own history undershot by
    8 orders of magnitude: SimClock.Advance() takes TICKS, not seconds).
  - a parameterized e-grid {0, 1e-12, 1e-6, 0.1, 0.9, 0.999}, each sampled
    apsidal (M0=0, exact periapsis) and non-apsidal (M0=1.0), same 5% mu
    bump as the real §B3 fixture for comparability.

PART 5 -- migration-cost survey: run the atan2 form on 7 existing engine
pins (the 3 fidelity fixtures + the §B3 SetMass fixture + 3 more probing
distinct branches) and report which fields would change bits if adopted.
"""

import math
import struct

MU_EARTH = 3.986004418e14
TWO_PI = 2.0 * math.pi
CIRCULAR_THRESHOLD = 1e-12
EQUATORIAL_THRESHOLD = 1e-12
MAX_ITERATIONS = 64
STEP_TOLERANCE = 1e-13


# NOTE on this project's naive_sum() convention (see tools/gen_disruption_
# reference.py): it exists because CPython's builtin sum() uses compensated
# (Neumaier) summation over floats, not the plain left-to-right fold
# Engine.Sim's C# `foreach`/`for` loops use, so a variable-length reduction
# over a LIST must go through an explicit naive_sum() to match the engine
# bit-for-bit. It does not apply here: every accumulation in this file is a
# fixed 2- or 3-term expression written directly (e.g. `x*x + y*y + z*z`,
# `a - b*c`), which Python evaluates left-to-right with no compensation --
# identical to C#'s own fixed-arity `+`/`-` -- so there is no list-reduction
# call site that would need the helper.


def bits_equal(a, b):
    """struct.pack('<d', x) comparison -- the house bit-equality check."""
    return struct.pack('<d', a) == struct.pack('<d', b)


# ---------------------------------------------------------------------------
# Vec3 helpers -- plain tuples (x, y, z), transcribing Engine.Core.Vec3d's
# operations exactly (src/Engine.Core/Vec3d.cs): left-to-right float ops,
# no compensation, so Python's natural `a*a+b*b+c*c` already matches C#'s.
# ---------------------------------------------------------------------------

def v_add(a, b): return (a[0] + b[0], a[1] + b[1], a[2] + b[2])
def v_sub(a, b): return (a[0] - b[0], a[1] - b[1], a[2] - b[2])
def v_scale(a, s): return (a[0] * s, a[1] * s, a[2] * s)
def v_div(a, s): return (a[0] / s, a[1] / s, a[2] / s)
def v_dot(a, b): return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
def v_length_sq(a): return a[0] * a[0] + a[1] * a[1] + a[2] * a[2]
def v_length(a): return math.sqrt(v_length_sq(a))


def v_cross(a, b):
    return (
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    )


def world_to_orbital(w):
    """OrbitalMechanics.WorldToOrbital: (w.X, -w.Z, w.Y)."""
    return (w[0], -w[2], w[1])


def orbital_to_world(x, y, z):
    """OrbitalMechanics.OrbitalToWorld: (x, z, -y)."""
    return (x, z, -y)


def wrap_2pi(angle_radians):
    """OrbitalMechanics.Wrap2Pi, transcribed via math.remainder (IEEE-754
    remainder, matching C#'s Math.IEEERemainder)."""
    wrapped = math.remainder(angle_radians, TWO_PI)
    return wrapped + TWO_PI if wrapped < 0.0 else wrapped


# ---------------------------------------------------------------------------
# KeplerSolver, transcribed operation-for-operation (src/Engine.Sim/KeplerSolver.cs).
# solve_eccentric_anomaly matches tools/gen_disruption_reference.py's own
# (already bit-parity-verified) copy.
# ---------------------------------------------------------------------------

def solve_eccentric_anomaly(mean_anomaly_radians, eccentricity):
    m = math.remainder(mean_anomaly_radians, TWO_PI)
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


def solve_hyperbolic_anomaly(mean_anomaly_radians, eccentricity):
    e = eccentricity
    anomaly = math.asinh(mean_anomaly_radians / e)
    for _ in range(MAX_ITERATIONS):
        f = e * math.sinh(anomaly) - anomaly - mean_anomaly_radians
        f_prime = e * math.cosh(anomaly) - 1.0
        step = f / f_prime
        anomaly -= step
        if abs(step) <= STEP_TOLERANCE * max(1.0, abs(anomaly)):
            return anomaly
    raise ValueError(f"Kepler (hyperbolic) failed to converge: M={mean_anomaly_radians}, e={eccentricity}.")


# ---------------------------------------------------------------------------
# PerifocalBasis + ToStateVectors, transcribed (OrbitalMechanics.cs:30-131).
# elements tuple layout everywhere in this file:
#   (a, e, i, raan, argPe, M0, epoch, mu)
# ---------------------------------------------------------------------------

def perifocal_basis(inclination, raan, arg_pe):
    cos_raan, sin_raan = math.cos(raan), math.sin(raan)
    cos_inc, sin_inc = math.cos(inclination), math.sin(inclination)
    cos_arg, sin_arg = math.cos(arg_pe), math.sin(arg_pe)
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


def mean_anomaly_at(m0, mean_motion, epoch, t):
    return m0 + mean_motion * (t - epoch)


def to_state_vectors(elements, t):
    """OrbitalMechanics.ToStateVectors, both regimes, transcribed."""
    a, e, i, raan, arg_pe, m0, epoch, mu = elements
    mean_motion = math.sqrt(mu / abs(a * a * a))
    mean_anomaly = mean_anomaly_at(m0, mean_motion, epoch, t)

    if e < 1.0:
        ecc = solve_eccentric_anomaly(mean_anomaly, e)
        cos_e, sin_e = math.cos(ecc), math.sin(ecc)
        r = a * (1.0 - e * cos_e)
        k = math.sqrt(mu * a) / r
        root_one_minus_e_sq = math.sqrt(1.0 - e * e)
        x_peri = a * (cos_e - e)
        y_peri = a * root_one_minus_e_sq * sin_e
        vx_peri = -k * sin_e
        vy_peri = k * root_one_minus_e_sq * cos_e
    else:
        hyp = solve_hyperbolic_anomaly(mean_anomaly, e)
        cosh_h, sinh_h = math.cosh(hyp), math.sinh(hyp)
        r = a * (1.0 - e * cosh_h)
        k = math.sqrt(-mu * a) / r
        root_e_sq_minus_one = math.sqrt(e * e - 1.0)
        x_peri = a * (cosh_h - e)
        y_peri = -a * root_e_sq_minus_one * sinh_h
        vx_peri = -k * sinh_h
        vy_peri = k * root_e_sq_minus_one * cosh_h

    p, q = perifocal_basis(i, raan, arg_pe)
    pos = orbital_to_world(
        x_peri * p[0] + y_peri * q[0], x_peri * p[1] + y_peri * q[1], x_peri * p[2] + y_peri * q[2])
    vel = orbital_to_world(
        vx_peri * p[0] + vy_peri * q[0], vx_peri * p[1] + vy_peri * q[1], vx_peri * p[2] + vy_peri * q[2])
    return pos, vel


# ---------------------------------------------------------------------------
# FromStateVectors -- ARCCOS form, transcribed operation-for-operation from
# src/Engine.Sim/OrbitalMechanics.cs:140-247.
# ---------------------------------------------------------------------------

def from_state_vectors_arccos(position, velocity, gravitational_parameter, time_seconds):
    if gravitational_parameter <= 0.0 or not math.isfinite(gravitational_parameter):
        raise ValueError("gravitationalParameter out of range")

    mu = gravitational_parameter
    r = world_to_orbital(position)
    v = world_to_orbital(velocity)
    r_mag = v_length(r)
    if r_mag <= 0.0:
        raise ValueError("Position at the parent's center.")

    h = v_cross(r, v)
    h_mag = v_length(h)
    if h_mag <= 0.0:
        raise ValueError("Radial trajectory (h = 0) has no orbital plane.")

    e_vec = v_sub(v_div(v_cross(v, h), mu), v_div(r, r_mag))
    e = v_length(e_vec)
    energy = v_length_sq(v) / 2.0 - mu / r_mag
    if abs(e - 1.0) < 1e-9:
        raise ValueError(f"State is in the unsupported parabolic band (e = {e}).")
    a = -mu / (2.0 * energy)

    inclination = math.acos(max(-1.0, min(1.0, h[2] / h_mag)))
    node = (-h[1], h[0], 0.0)
    node_mag = v_length(node)
    equatorial = node_mag <= EQUATORIAL_THRESHOLD * h_mag
    circular = e <= CIRCULAR_THRESHOLD

    if equatorial:
        raan = 0.0
        node_dir = (1.0, 0.0, 0.0)
    else:
        raan = wrap_2pi(math.atan2(node[1], node[0]))
        node_dir = v_div(node, node_mag)

    if circular:
        arg_pe = 0.0
        cos_nu = max(-1.0, min(1.0, v_dot(node_dir, r) / r_mag))
        true_anomaly = math.acos(cos_nu)
        past_half_orbit = (r[1] < 0.0 if h[2] >= 0.0 else r[1] > 0.0) if equatorial else r[2] < 0.0
        if past_half_orbit:
            true_anomaly = TWO_PI - true_anomaly
    else:
        e_dir = v_div(e_vec, e)
        if equatorial:
            arg_pe = wrap_2pi(math.atan2(e_vec[1], e_vec[0]) if h[2] >= 0.0
                               else math.atan2(-e_vec[1], e_vec[0]))
        else:
            arg_pe = math.acos(max(-1.0, min(1.0, v_dot(node_dir, e_dir))))
            if e_vec[2] < 0.0:
                arg_pe = TWO_PI - arg_pe
        true_anomaly = math.acos(max(-1.0, min(1.0, v_dot(e_dir, r) / r_mag)))
        if v_dot(r, v) < 0.0:
            true_anomaly = TWO_PI - true_anomaly

    if e < 1.0:
        half = true_anomaly / 2.0
        ecc = 2.0 * math.atan2(math.sqrt(1.0 - e) * math.sin(half), math.sqrt(1.0 + e) * math.cos(half))
        mean_anomaly = ecc - e * math.sin(ecc)
    else:
        nu = true_anomaly - TWO_PI if true_anomaly > math.pi else true_anomaly
        hyp = 2.0 * math.atanh(math.sqrt((e - 1.0) / (e + 1.0)) * math.tan(nu / 2.0))
        mean_anomaly = e * math.sinh(hyp) - hyp

    return (a, e, inclination, raan, arg_pe, mean_anomaly, time_seconds, mu)


# ---------------------------------------------------------------------------
# FromStateVectors -- ATAN2 form. Prototype only; see PART 2 of the module
# docstring for the derivation of each replaced call site.
# ---------------------------------------------------------------------------

def from_state_vectors_atan2(position, velocity, gravitational_parameter, time_seconds):
    if gravitational_parameter <= 0.0 or not math.isfinite(gravitational_parameter):
        raise ValueError("gravitationalParameter out of range")

    mu = gravitational_parameter
    r = world_to_orbital(position)
    v = world_to_orbital(velocity)
    r_mag = v_length(r)
    if r_mag <= 0.0:
        raise ValueError("Position at the parent's center.")

    h = v_cross(r, v)
    h_mag = v_length(h)
    if h_mag <= 0.0:
        raise ValueError("Radial trajectory (h = 0) has no orbital plane.")

    e_vec = v_sub(v_div(v_cross(v, h), mu), v_div(r, r_mag))
    e = v_length(e_vec)
    energy = v_length_sq(v) / 2.0 - mu / r_mag
    if abs(e - 1.0) < 1e-9:
        raise ValueError(f"State is in the unsupported parabolic band (e = {e}).")
    a = -mu / (2.0 * energy)

    # Inclination and RAAN UNCHANGED -- out of the brief's scope (RAAN is
    # already atan2 in the engine; inclination's acos was not flagged).
    inclination = math.acos(max(-1.0, min(1.0, h[2] / h_mag)))
    node = (-h[1], h[0], 0.0)
    node_mag = v_length(node)
    equatorial = node_mag <= EQUATORIAL_THRESHOLD * h_mag
    circular = e <= CIRCULAR_THRESHOLD
    h_hat = v_div(h, h_mag)

    if equatorial:
        raan = 0.0
        node_dir = (1.0, 0.0, 0.0)
    else:
        raan = wrap_2pi(math.atan2(node[1], node[0]))
        node_dir = v_div(node, node_mag)

    if circular:
        arg_pe = 0.0
        # True anomaly measured from the node (no periapsis exists),
        # atan2 form -- replaces acos(dot(nodeDir,r)/rMag) + the ad hoc
        # pastHalfOrbit sign flip with a single, directly-signed call.
        cos_nu_s = v_dot(node_dir, r)
        sin_nu_s = v_dot(v_cross(node_dir, r), h_hat)
        true_anomaly = wrap_2pi(math.atan2(sin_nu_s, cos_nu_s))
    else:
        e_dir = v_div(e_vec, e)
        # Argument of periapsis: node-vector atan2, unified for BOTH the
        # equatorial and inclined cases (substituting nodeDir=(1,0,0) for
        # the equatorial case reduces this exactly to the engine's own
        # existing atan2(+-eVec.y, eVec.x) branch -- see module docstring).
        cos_omega = v_dot(node_dir, e_dir)
        sin_omega = v_dot(v_cross(node_dir, e_dir), h_hat)
        arg_pe = wrap_2pi(math.atan2(sin_omega, cos_omega))
        # True anomaly: universal r/v/h/mu form, no eDir dependence at all.
        p_semilatus = h_mag * h_mag / mu
        cos_nu_s = p_semilatus / r_mag - 1.0
        sin_nu_s = v_dot(r, v) * p_semilatus / (r_mag * h_mag)
        true_anomaly = wrap_2pi(math.atan2(sin_nu_s, cos_nu_s))

    if e < 1.0:
        half = true_anomaly / 2.0
        ecc = 2.0 * math.atan2(math.sqrt(1.0 - e) * math.sin(half), math.sqrt(1.0 + e) * math.cos(half))
        mean_anomaly = ecc - e * math.sin(ecc)
    else:
        nu = true_anomaly - TWO_PI if true_anomaly > math.pi else true_anomaly
        hyp = 2.0 * math.atanh(math.sqrt((e - 1.0) / (e + 1.0)) * math.tan(nu / 2.0))
        mean_anomaly = e * math.sinh(hyp) - hyp

    return (a, e, inclination, raan, arg_pe, mean_anomaly, time_seconds, mu)


ELEMENT_FIELD_NAMES = ("a", "e", "i", "raan", "argPe", "M0", "epoch", "mu")


# ---------------------------------------------------------------------------
# PART 3 -- FIDELITY GATE. Engine "R"-format values captured 2026-08-05 via a
# temporary xUnit scratch test (tests/Engine.Sim.Tests/ScratchB3Prototype.cs,
# NOT part of this commit) calling OrbitalMechanics.FromStateVectors directly
# on the exact inputs cited. dotnet test tests/Engine.Sim.Tests, filter
# ScratchB3Prototype, --logger "console;verbosity=detailed"; CPython 3.14,
# Linux x86-64.
# ---------------------------------------------------------------------------

FIDELITY_GATE_FIXTURES = [
    dict(
        label="moderate ellipse, inclined",
        source="tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, "
               "Elliptic_MatchesSciPyReference_1e9Relative (~line 167-173)",
        position=(6.8e6, 5.0e5, 2.0e5), velocity=(-5.0e2, 7.6e3, 1.0e3),
        mu=MU_EARTH, t=0.0,
        expected=(6889107.790654341, 0.015099917777681389, 1.702868564624031,
                  6.263546007008008, 5.485027835545801, 0.8492119804578047, 0.0, MU_EARTH),
    ),
    dict(
        label="circular equatorial retrograde",
        source="tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, "
               "RoundTrip_CircularEquatorialRetrograde (~line 260-276)",
        position=(0.0, 0.0, 1.0e7), velocity=(-math.sqrt(MU_EARTH / 1.0e7), 0.0, 0.0),
        mu=MU_EARTH, t=0.0,
        expected=(10000000.0, 0.0, 3.141592653589793, 0.0, 0.0,
                  1.5707963267948966, 0.0, MU_EARTH),
    ),
    dict(
        label="hyperbolic flyby",
        source="tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, "
               "Acceptance_HyperbolicFlyby_MatchesSciPyReference_1e9Relative (~line 135-150)",
        position=(7.0e6, 2.0e6, -1.5e6), velocity=(3.0e3, 10.5e3, 3.5e3),
        mu=MU_EARTH, t=0.0,
        expected=(-16437856.343341257, 1.3793949080121328, 1.9574322427209752,
                  0.32508017583239457, 5.8142908044082375, 0.13054341731300312, 0.0, MU_EARTH),
    ),
]

# 4 more pins for the migration-cost survey (PART 5) -- not needed for the
# fidelity gate (which only requires 3), but run through both forms so the
# "which pins would change bits" list is more than 3 rows deep.
MIGRATION_SURVEY_EXTRA_FIXTURES = [
    dict(
        label="B3 circular-apsidal (SetMass mu cascade, real path)",
        source="tests/Engine.Sim.Tests/MuCascadeTests.cs, ShallowMoonSystemJson + "
               "SetMass_AllowsChildPeriapsisAboveParentSurface's own mu (1.0e16 -> 1.05e16); "
               "captured state via the REAL BodyStateController.SetMass path, t=2.0s "
               "(SimClock.Advance(100) is TICKS at dt=0.02, not seconds)",
        position=(1995002.082986142, 0.0, -141303.53456638707),
        velocity=(-4995.834374876001, 0.0, -70533.97506803944),
        mu=1.05e16, t=2.0,
        expected=(1909090.9090909087, 0.047619047619047644, 0.0, 0.0,
                  3.2123033317084477, 3.141592637217111, 2.0, 1.05e16),
    ),
    dict(
        # NOTE: the input state below is the ACTUAL input fed to
        # FromStateVectors (a second "inputPos"/"inputVel" print was added
        # to the scratch harness after the first pass through this fixture
        # used "reproPos"/"reproVel" -- the OUTPUT round-trip reproduction --
        # by mistake, which differs from the true input at the ~1e-16
        # relative level and produced 3 spurious "a"/"e" MISMATCH rows in
        # an early run of this survey. Fixed before this file was committed;
        # see the results doc's fidelity-gate section for the full story.
        label="circular equatorial PROGRADE",
        source="tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, "
               "CircularEquatorial_RoundTrips_WithPinnedConventions (~line 236-253)",
        position=(2139990.6289966987, 0.0, -7708465.483337544),
        velocity=(-6801.455163539976, 0.0, -1888.1903726466244),
        mu=MU_EARTH, t=0.0,
        expected=(8000000.0, 5.551115123125783e-17, 0.0, 0.0, 0.0,
                  1.2999999999999998, 0.0, MU_EARTH),
    ),
    dict(
        label="elliptic equatorial retrograde",
        source="tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, "
               "RoundTrip_EllipticEquatorialRetrograde (~line 278-292)",
        position=(3.0616169978683833e-10, 6.123233995736767e-10, 5000000.0),
        velocity=(-10935.270117377073, 8.200139167293073e-29, 6.695921773528767e-13),
        mu=MU_EARTH, t=0.0,
        expected=(9999999.999999994, 0.4999999999999998, 3.141592653589793, 0.0,
                  1.5707963267948966, 6.283185307179586, 0.0, MU_EARTH),
    ),
    dict(
        label="near-circular non-apsidal (e=1e-4)",
        source="tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, "
               "Acceptance_RoundTrip_ElementsStateElements_1e12Relative(0.0001, 1.2e7), t=953",
        position=(-3179844.2215340845, -667552.3435608267, 11551251.26628057),
        velocity=(4924.665011686026, -2744.591999746842, 1197.6056124062625),
        mu=MU_EARTH, t=953.0,
        expected=(11999999.999999994, 9.999999999982611e-05, 0.4999999999999999, 1.2,
                  2.0999999999992367, 1.1577094925185998, 953.0, MU_EARTH),
    ),
]


def run_fidelity_gate():
    print("=" * 78)
    print("PART 3 -- FIDELITY GATE (arccos port vs 3 engine-pinned element sets)")
    print("=" * 78)
    all_ok = True
    for fx in FIDELITY_GATE_FIXTURES:
        got = from_state_vectors_arccos(fx["position"], fx["velocity"], fx["mu"], fx["t"])
        ok = all(bits_equal(g, e) for g, e in zip(got, fx["expected"]))
        all_ok = all_ok and ok
        print(f"\n--- {fx['label']} ---")
        print(f"# source: {fx['source']}")
        for name, g, e in zip(ELEMENT_FIELD_NAMES, got, fx["expected"]):
            mark = "OK" if bits_equal(g, e) else "MISMATCH"
            print(f"  {name:6s} got={g!r:26s} expected={e!r:26s} {mark}")
        print(f"  ==> {'BIT-EQUAL' if ok else 'DIVERGENT -- STOP'}")
    print()
    print(f"FIDELITY GATE: {'PASS -- all 3 bit-equal' if all_ok else 'FAIL'}")
    if not all_ok:
        raise SystemExit("Fidelity gate FAILED -- do not trust downstream measurements.")

    # Extended check (not required for the gate -- only 3 pins are required --
    # but the migration survey below reuses these same 4 extra fixtures'
    # "expected" engine values, so confirm the arccos port also bit-matches
    # them before trusting Part 5's atan2-vs-engine deltas as attributable
    # to the atan2 CHANGE and not to some other transcription slip.)
    print("\n(extended, not required for the gate) arccos port vs 4 more pins:")
    extended_ok = True
    for fx in MIGRATION_SURVEY_EXTRA_FIXTURES:
        got = from_state_vectors_arccos(fx["position"], fx["velocity"], fx["mu"], fx["t"])
        ok = all(bits_equal(g, e) for g, e in zip(got, fx["expected"]))
        extended_ok = extended_ok and ok
        print(f"  {fx['label']}: {'BIT-EQUAL' if ok else 'MISMATCH'}")
    if not extended_ok:
        raise SystemExit("Extended arccos check FAILED against a migration-survey fixture.")
    return all_ok


# ---------------------------------------------------------------------------
# PART 4 -- measurement: the SetMass-style round trip, both forms.
# ---------------------------------------------------------------------------

def continuity_error(elements_old, mu_new, t, form):
    """state = ToStateVectors(elements_old, t); elements' =
    FromStateVectors(state, mu_new, t); returns (posErr, velErr, e_prime,
    trueAnomalyBranch) -- the relative discontinuity of
    ToStateVectors(elements', t) against the ORIGINAL state."""
    pos, vel = to_state_vectors(elements_old, t)
    elements_new = form(pos, vel, mu_new, t)
    pos2, vel2 = to_state_vectors(elements_new, t)
    pos_err = v_length(v_sub(pos2, pos)) / v_length(pos)
    vel_err = v_length(v_sub(vel2, vel)) / v_length(vel)
    return pos_err, vel_err, elements_new[1]


def measure_b3_case():
    """The actual §B3 fixture -- real engine-matched numbers (t=2.0s, mu
    1.0e16 -> 1.05e16), run through BOTH forms starting from the SAME
    captured state (not re-derived from elements, since the true origin
    is a circular orbit whose OWN elements aren't directly at issue here --
    the captured state below is bit-identical to the engine's own
    moon.ParentRelativeState(t) at the mutation tick)."""
    pos = (1995002.082986142, 0.0, -141303.53456638707)
    vel = (-4995.834374876001, 0.0, -70533.97506803944)
    mu_new = 1.05e16
    t = 2.0
    rows = []
    for label, form in (("arccos", from_state_vectors_arccos), ("atan2", from_state_vectors_atan2)):
        elements_new = form(pos, vel, mu_new, t)
        pos2, vel2 = to_state_vectors(elements_new, t)
        pos_err = v_length(v_sub(pos2, pos)) / v_length(pos)
        vel_err = v_length(v_sub(vel2, vel)) / v_length(vel)
        rows.append((label, pos_err, vel_err, elements_new[1]))
    return rows


ECCENTRICITY_GRID = (0.0, 1e-12, 1e-6, 0.1, 0.9, 0.999)


def measure_eccentricity_grid():
    """Parameterized e-grid, apsidal (M0=0) and non-apsidal (M0=1.0)
    samples, same 5% mu bump as the real §B3 fixture. a/i/raan/argPe/mu
    are fixed across the grid so eccentricity is the only thing varying."""
    a, i, raan, arg_pe, mu_old, epoch = 1.0e7, 0.3, 0.4, 0.6, 1.0e12, 0.0
    mu_new = mu_old * 1.05
    results = []
    for e in ECCENTRICITY_GRID:
        samples = [("apsidal", 0.0)]
        # e=0 is apsidal EVERYWHERE (r perp v holds identically for a
        # circular orbit, regardless of M0) -- see module docstring and
        # PRECISION §44's "circular child" note. Still sample a second M0
        # to confirm rather than assume, but both count as "apsidal".
        samples.append(("non-apsidal" if e > 0.0 else "apsidal (M0=1.0)", 1.0))
        for label, m0 in samples:
            elements_old = (a, e, i, raan, arg_pe, m0, epoch, mu_old)
            pos, vel = to_state_vectors(elements_old, 0.0)
            r_dot_v = v_dot(pos, vel)
            r_mag, v_mag = v_length(pos), v_length(vel)
            apsidal_measured = abs(r_dot_v) <= 1e-6 * r_mag * v_mag
            row = dict(e=e, sample=label, m0=m0, apsidal_measured=apsidal_measured,
                       r_dot_v_over_rv=r_dot_v / (r_mag * v_mag) if r_mag * v_mag > 0 else float("nan"))
            for form_name, form in (("arccos", from_state_vectors_arccos), ("atan2", from_state_vectors_atan2)):
                pos_err, vel_err, e_prime = continuity_error(elements_old, mu_new, 0.0, form)
                row[f"{form_name}_pos_err"] = pos_err
                row[f"{form_name}_vel_err"] = vel_err
                row[f"{form_name}_e_prime"] = e_prime
            results.append(row)
    return results


def run_measurements():
    print()
    print("=" * 78)
    print("PART 4 -- MEASUREMENT: SetMass-style round-trip continuity error")
    print("=" * 78)

    print("\n--- §B3 circular-apsidal case (real engine fixture, t=2.0s, mu 1.0e16->1.05e16) ---")
    for label, pos_err, vel_err, e_prime in measure_b3_case():
        print(f"  {label:8s} e'={e_prime!r:22s} posErr={pos_err!r:24s} velErr={vel_err!r}")

    print("\n--- eccentricity grid (a=1e7, i=0.3, raan=0.4, argPe=0.6, mu 1e12->1.05e12) ---")
    print("NOTE on 'apsidal_measured': for e <= 1e-6, radial velocity is O(e)")
    print("EVERYWHERE on the orbit (not just at the true apsis), so the M0=1.0")
    print("'non-apsidal' sample still reads as apsidal-by-measurement (|r.v|/(|r||v|)")
    print("below 1e-6) at those two rows -- flagged explicitly rather than silently")
    print("labeled 'non-apsidal' when the measured geometry says otherwise.")
    print(f"{'e':>10s} {'sample':>16s} {'r.v/(rv)':>12s} {'apsidal?':>9s} "
          f"{'form':>7s} {'posErr':>13s} {'velErr':>13s} {'e-prime':>16s}")
    grid = measure_eccentricity_grid()
    for row in grid:
        for form_name in ("arccos", "atan2"):
            print(f"{row['e']:>10g} {row['sample']:>16s} {row['r_dot_v_over_rv']:>12.3e} "
                  f"{str(row['apsidal_measured']):>9s} {form_name:>7s} "
                  f"{row[f'{form_name}_pos_err']:>13.3e} {row[f'{form_name}_vel_err']:>13.3e} "
                  f"{row[f'{form_name}_e_prime']:>16.12g}")
    return grid


# ---------------------------------------------------------------------------
# PART 5 -- migration-cost survey.
# ---------------------------------------------------------------------------

def run_migration_survey():
    print()
    print("=" * 78)
    print("PART 5 -- MIGRATION-COST SURVEY (atan2 form vs the same engine pins)")
    print("=" * 78)
    all_fixtures = FIDELITY_GATE_FIXTURES + MIGRATION_SURVEY_EXTRA_FIXTURES
    any_changed = []
    for fx in all_fixtures:
        got = from_state_vectors_atan2(fx["position"], fx["velocity"], fx["mu"], fx["t"])
        changed_fields = [name for name, g, e in zip(ELEMENT_FIELD_NAMES, got, fx["expected"])
                           if not bits_equal(g, e)]
        print(f"\n--- {fx['label']} ---")
        print(f"# source: {fx['source']}")
        for name, g, e in zip(ELEMENT_FIELD_NAMES, got, fx["expected"]):
            same = bits_equal(g, e)
            rel = abs(g - e) / max(1.0, abs(e))
            print(f"  {name:6s} atan2={g!r:26s} engine={e!r:26s} "
                  f"{'SAME' if same else f'DIFFERS (rel {rel:.3e})'}")
        if changed_fields:
            any_changed.append((fx["label"], changed_fields))
            print(f"  ==> WOULD CHANGE BITS: {changed_fields}")
        else:
            print("  ==> bit-identical to the engine's arccos output")

    print("\n--- SUMMARY: pins that would change bits under atan2 adoption ---")
    if not any_changed:
        print("  (none of the 7 surveyed pins changed bits)")
    for label, fields in any_changed:
        print(f"  {label}: {fields}")
    return any_changed


if __name__ == "__main__":
    run_fidelity_gate()
    run_measurements()
    run_migration_survey()


# ---------------------------------------------------------------------------
# Captured output -- python3 tools/prototype_atan2_elements.py (CPython 3.14)
# Linux x86-64, 2026-08-05. Fidelity gate PASS (3 required + 4 extra, all
# bit-equal). Migration-cost summary: 4 of 7 surveyed pins would change bits
# under atan2 adoption, all in the M0 field only (rel 3e-16 to 5e-9).
# ---------------------------------------------------------------------------
# ==============================================================================
# PART 3 -- FIDELITY GATE (arccos port vs 3 engine-pinned element sets)
# ==============================================================================
#
# --- moderate ellipse, inclined ---
# # source: tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, Elliptic_MatchesSciPyReference_1e9Relative (~line 167-173)
#   a      got=6889107.790654341          expected=6889107.790654341          OK
#   e      got=0.015099917777681389       expected=0.015099917777681389       OK
#   i      got=1.702868564624031          expected=1.702868564624031          OK
#   raan   got=6.263546007008008          expected=6.263546007008008          OK
#   argPe  got=5.485027835545801          expected=5.485027835545801          OK
#   M0     got=0.8492119804578047         expected=0.8492119804578047         OK
#   epoch  got=0.0                        expected=0.0                        OK
#   mu     got=398600441800000.0          expected=398600441800000.0          OK
#   ==> BIT-EQUAL
#
# --- circular equatorial retrograde ---
# # source: tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, RoundTrip_CircularEquatorialRetrograde (~line 260-276)
#   a      got=10000000.0                 expected=10000000.0                 OK
#   e      got=0.0                        expected=0.0                        OK
#   i      got=3.141592653589793          expected=3.141592653589793          OK
#   raan   got=0.0                        expected=0.0                        OK
#   argPe  got=0.0                        expected=0.0                        OK
#   M0     got=1.5707963267948966         expected=1.5707963267948966         OK
#   epoch  got=0.0                        expected=0.0                        OK
#   mu     got=398600441800000.0          expected=398600441800000.0          OK
#   ==> BIT-EQUAL
#
# --- hyperbolic flyby ---
# # source: tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, Acceptance_HyperbolicFlyby_MatchesSciPyReference_1e9Relative (~line 135-150)
#   a      got=-16437856.343341257        expected=-16437856.343341257        OK
#   e      got=1.3793949080121328         expected=1.3793949080121328         OK
#   i      got=1.9574322427209752         expected=1.9574322427209752         OK
#   raan   got=0.32508017583239457        expected=0.32508017583239457        OK
#   argPe  got=5.8142908044082375         expected=5.8142908044082375         OK
#   M0     got=0.13054341731300312        expected=0.13054341731300312        OK
#   epoch  got=0.0                        expected=0.0                        OK
#   mu     got=398600441800000.0          expected=398600441800000.0          OK
#   ==> BIT-EQUAL
#
# FIDELITY GATE: PASS -- all 3 bit-equal
#
# (extended, not required for the gate) arccos port vs 4 more pins:
#   B3 circular-apsidal (SetMass mu cascade, real path): BIT-EQUAL
#   circular equatorial PROGRADE: BIT-EQUAL
#   elliptic equatorial retrograde: BIT-EQUAL
#   near-circular non-apsidal (e=1e-4): BIT-EQUAL
#
# ==============================================================================
# PART 4 -- MEASUREMENT: SetMass-style round-trip continuity error
# ==============================================================================
#
# --- §B3 circular-apsidal case (real engine fixture, t=2.0s, mu 1.0e16->1.05e16) ---
#   arccos   e'=0.047619047619047644   posErr=1.4901161494188026e-08   velErr=1.564621955770401e-08
#   atan2    e'=0.047619047619047644   posErr=4.097856534740633e-16    velErr=4.601719643932853e-16
#
# --- eccentricity grid (a=1e7, i=0.3, raan=0.4, argPe=0.6, mu 1e12->1.05e12) ---
# NOTE on 'apsidal_measured': for e <= 1e-6, radial velocity is O(e)
# EVERYWHERE on the orbit (not just at the true apsis), so the M0=1.0
# 'non-apsidal' sample still reads as apsidal-by-measurement (|r.v|/(|r||v|)
# below 1e-6) at those two rows -- flagged explicitly rather than silently
# labeled 'non-apsidal' when the measured geometry says otherwise.
#          e           sample     r.v/(rv)  apsidal?    form        posErr        velErr          e-prime
#          0          apsidal   -1.508e-16      True  arccos     3.485e-16     2.877e-16   0.047619047619
#          0          apsidal   -1.508e-16      True   atan2     2.608e-15     2.606e-15   0.047619047619
#          0 apsidal (M0=1.0)    7.539e-17      True  arccos     2.107e-08     2.213e-08   0.047619047619
#          0 apsidal (M0=1.0)    7.539e-17      True   atan2     6.844e-16     5.134e-16   0.047619047619
#      1e-12          apsidal    0.000e+00      True  arccos     2.982e-16     4.044e-16  0.0476190476181
#      1e-12          apsidal    0.000e+00      True   atan2     3.903e-16     5.559e-16  0.0476190476181
#      1e-12      non-apsidal    8.416e-13      True  arccos     1.683e-11     1.767e-11  0.0476190476185
#      1e-12      non-apsidal    8.416e-13      True   atan2     6.860e-16     5.921e-16  0.0476190476185
#      1e-06          apsidal   -7.539e-17      True  arccos     3.124e-16     2.420e-16  0.0476180952381
#      1e-06          apsidal   -7.539e-17      True   atan2     1.358e-15     1.223e-15  0.0476180952381
#      1e-06      non-apsidal    8.415e-07      True  arccos     1.885e-14     1.977e-14  0.0476185330535
#      1e-06      non-apsidal    8.415e-07      True   atan2     3.637e-16     3.615e-16  0.0476185330535
#        0.1          apsidal   -7.577e-17      True  arccos     6.671e-16     5.932e-16   0.047619047619
#        0.1          apsidal   -7.577e-17      True   atan2     1.491e-15     1.468e-15   0.047619047619
#        0.1      non-apsidal    8.869e-02     False  arccos     3.654e-16     2.698e-16  0.0887598868771
#        0.1      non-apsidal    8.869e-02     False   atan2     8.625e-16     8.899e-16  0.0887598868771
#        0.9          apsidal    0.000e+00      True  arccos     2.246e-15     1.122e-15   0.809523809524
#        0.9          apsidal    0.000e+00      True   atan2     2.246e-15     1.122e-15   0.809523809524
#        0.9      non-apsidal    8.924e-01     False  arccos     1.745e-16     2.414e-16   0.902203046888
#        0.9      non-apsidal    8.924e-01     False   atan2     1.047e-16     1.874e-16   0.902203046888
#      0.999          apsidal    5.270e-17      True  arccos     1.875e-16     2.822e-16   0.903809523809
#      0.999          apsidal    5.270e-17      True   atan2     2.738e-16     2.822e-16   0.903809523809
#      0.999      non-apsidal    9.989e-01     False  arccos     4.818e-14     7.831e-14    0.99902603375
#      0.999      non-apsidal    9.989e-01     False   atan2     2.624e-14     4.280e-14    0.99902603375
#
# ==============================================================================
# PART 5 -- MIGRATION-COST SURVEY (atan2 form vs the same engine pins)
# ==============================================================================
#
# --- moderate ellipse, inclined ---
# # source: tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, Elliptic_MatchesSciPyReference_1e9Relative (~line 167-173)
#   a      atan2=6889107.790654341          engine=6889107.790654341          SAME
#   e      atan2=0.015099917777681389       engine=0.015099917777681389       SAME
#   i      atan2=1.702868564624031          engine=1.702868564624031          SAME
#   raan   atan2=6.263546007008008          engine=6.263546007008008          SAME
#   argPe  atan2=5.485027835545801          engine=5.485027835545801          SAME
#   M0     atan2=0.849211980457805          engine=0.8492119804578047         DIFFERS (rel 3.331e-16)
#   epoch  atan2=0.0                        engine=0.0                        SAME
#   mu     atan2=398600441800000.0          engine=398600441800000.0          SAME
#   ==> WOULD CHANGE BITS: ['M0']
#
# --- circular equatorial retrograde ---
# # source: tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, RoundTrip_CircularEquatorialRetrograde (~line 260-276)
#   a      atan2=10000000.0                 engine=10000000.0                 SAME
#   e      atan2=0.0                        engine=0.0                        SAME
#   i      atan2=3.141592653589793          engine=3.141592653589793          SAME
#   raan   atan2=0.0                        engine=0.0                        SAME
#   argPe  atan2=0.0                        engine=0.0                        SAME
#   M0     atan2=1.5707963267948966         engine=1.5707963267948966         SAME
#   epoch  atan2=0.0                        engine=0.0                        SAME
#   mu     atan2=398600441800000.0          engine=398600441800000.0          SAME
#   ==> bit-identical to the engine's arccos output
#
# --- hyperbolic flyby ---
# # source: tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, Acceptance_HyperbolicFlyby_MatchesSciPyReference_1e9Relative (~line 135-150)
#   a      atan2=-16437856.343341257        engine=-16437856.343341257        SAME
#   e      atan2=1.3793949080121328         engine=1.3793949080121328         SAME
#   i      atan2=1.9574322427209752         engine=1.9574322427209752         SAME
#   raan   atan2=0.32508017583239457        engine=0.32508017583239457        SAME
#   argPe  atan2=5.8142908044082375         engine=5.8142908044082375         SAME
#   M0     atan2=0.13054341731300317        engine=0.13054341731300312        DIFFERS (rel 5.551e-17)
#   epoch  atan2=0.0                        engine=0.0                        SAME
#   mu     atan2=398600441800000.0          engine=398600441800000.0          SAME
#   ==> WOULD CHANGE BITS: ['M0']
#
# --- B3 circular-apsidal (SetMass mu cascade, real path) ---
# # source: tests/Engine.Sim.Tests/MuCascadeTests.cs, ShallowMoonSystemJson + SetMass_AllowsChildPeriapsisAboveParentSurface's own mu (1.0e16 -> 1.05e16); captured state via the REAL BodyStateController.SetMass path, t=2.0s (SimClock.Advance(100) is TICKS at dt=0.02, not seconds)
#   a      atan2=1909090.9090909087         engine=1909090.9090909087         SAME
#   e      atan2=0.047619047619047644       engine=0.047619047619047644       SAME
#   i      atan2=0.0                        engine=0.0                        SAME
#   raan   atan2=0.0                        engine=0.0                        SAME
#   argPe  atan2=3.2123033317084477         engine=3.2123033317084477         SAME
#   M0     atan2=3.141592653589793          engine=3.141592637217111          DIFFERS (rel 5.212e-09)
#   epoch  atan2=2.0                        engine=2.0                        SAME
#   mu     atan2=1.05e+16                   engine=1.05e+16                   SAME
#   ==> WOULD CHANGE BITS: ['M0']
#
# --- circular equatorial PROGRADE ---
# # source: tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, CircularEquatorial_RoundTrips_WithPinnedConventions (~line 236-253)
#   a      atan2=8000000.0                  engine=8000000.0                  SAME
#   e      atan2=5.551115123125783e-17      engine=5.551115123125783e-17      SAME
#   i      atan2=0.0                        engine=0.0                        SAME
#   raan   atan2=0.0                        engine=0.0                        SAME
#   argPe  atan2=0.0                        engine=0.0                        SAME
#   M0     atan2=1.2999999999999998         engine=1.2999999999999998         SAME
#   epoch  atan2=0.0                        engine=0.0                        SAME
#   mu     atan2=398600441800000.0          engine=398600441800000.0          SAME
#   ==> bit-identical to the engine's arccos output
#
# --- elliptic equatorial retrograde ---
# # source: tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, RoundTrip_EllipticEquatorialRetrograde (~line 278-292)
#   a      atan2=9999999.999999994          engine=9999999.999999994          SAME
#   e      atan2=0.4999999999999998         engine=0.4999999999999998         SAME
#   i      atan2=3.141592653589793          engine=3.141592653589793          SAME
#   raan   atan2=0.0                        engine=0.0                        SAME
#   argPe  atan2=1.5707963267948966         engine=1.5707963267948966         SAME
#   M0     atan2=6.283185307179586          engine=6.283185307179586          SAME
#   epoch  atan2=0.0                        engine=0.0                        SAME
#   mu     atan2=398600441800000.0          engine=398600441800000.0          SAME
#   ==> bit-identical to the engine's arccos output
#
# --- near-circular non-apsidal (e=1e-4) ---
# # source: tests/Engine.Sim.Tests/OrbitalMechanicsTests.cs, Acceptance_RoundTrip_ElementsStateElements_1e12Relative(0.0001, 1.2e7), t=953
#   a      atan2=11999999.999999994         engine=11999999.999999994         SAME
#   e      atan2=9.999999999982611e-05      engine=9.999999999982611e-05      SAME
#   i      atan2=0.4999999999999999         engine=0.4999999999999999         SAME
#   raan   atan2=1.2                        engine=1.2                        SAME
#   argPe  atan2=2.0999999999992367         engine=2.0999999999992367         SAME
#   M0     atan2=1.1577094925199594         engine=1.1577094925185998         DIFFERS (rel 1.174e-12)
#   epoch  atan2=953.0                      engine=953.0                      SAME
#   mu     atan2=398600441800000.0          engine=398600441800000.0          SAME
#   ==> WOULD CHANGE BITS: ['M0']
#
# --- SUMMARY: pins that would change bits under atan2 adoption ---
#   moderate ellipse, inclined: ['M0']
#   hyperbolic flyby: ['M0']
#   B3 circular-apsidal (SetMass mu cascade, real path): ['M0']
#   near-circular non-apsidal (e=1e-4): ['M0']
