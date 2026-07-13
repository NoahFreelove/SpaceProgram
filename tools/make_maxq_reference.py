#!/usr/bin/env python3
"""Generates the embedded max-q / peak-heat reference for Phase 8
acceptance (f) — Engine.Sim.Tests VesselLifecycleTests. Pure stdlib
(no SciPy): the engine's peak readouts are a DISCRETE max over RK4
substep samples, so the reference must share the same dt and sampling
convention; this is an independent reimplementation of the same ODE
(different language and code path), fixed-step RK4, dt = 0.02 s,
q/heat sampled at every post-step state above the surface.

Scenario (must match the C# test exactly):
  mu = 3.986004418e14, R = 6.371e6
  atmosphere rho0 = 1.225, H = 8500, top = 1.4e5   (Homeworld N2/O2)
  rotation period = 86164.0905 s about +Y  (omega = 2*pi/P)
  vessel CdA = 10, m = 1000, no thrust
  y0: r = (R + 1.2e5, 0, 0), v = (-1500, 300, -7500)

Run: python3 tools/make_maxq_reference.py
Output is pasted into VesselLifecycleTests.cs with this file as provenance.
"""
import math

MU = 3.986004418e14
R = 6.371e6
RHO0, H, TOP = 1.225, 8500.0, 1.4e5
PERIOD = 86164.0905
OMEGA = (0.0, 2.0 * math.pi / PERIOD, 0.0)   # +Y spin axis
CDA, MASS = 10.0, 1000.0
DT = 0.02
MAX_STEPS = 20000


def cross(a, b):
    return (a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0])


def density(h):
    return 0.0 if h >= TOP else RHO0 * math.exp(-h / H)


def deriv(r, v):
    rn = math.sqrt(r[0] * r[0] + r[1] * r[1] + r[2] * r[2])
    k = -MU / (rn * rn * rn)
    a = [k * r[0], k * r[1], k * r[2]]
    rho = density(rn - R)
    if rho > 0.0:
        w = cross(OMEGA, r)
        vr = (v[0] - w[0], v[1] - w[1], v[2] - w[2])
        s = math.sqrt(vr[0] * vr[0] + vr[1] * vr[1] + vr[2] * vr[2])
        c = -0.5 * rho * s * CDA / MASS
        a[0] += c * vr[0]
        a[1] += c * vr[1]
        a[2] += c * vr[2]
    return v, tuple(a)


def rk4(r, v):
    dp1, dv1 = deriv(r, v)
    r2 = tuple(r[i] + dp1[i] * (DT * 0.5) for i in range(3))
    v2 = tuple(v[i] + dv1[i] * (DT * 0.5) for i in range(3))
    dp2, dv2 = deriv(r2, v2)
    r3 = tuple(r[i] + dp2[i] * (DT * 0.5) for i in range(3))
    v3 = tuple(v[i] + dv2[i] * (DT * 0.5) for i in range(3))
    dp3, dv3 = deriv(r3, v3)
    r4 = tuple(r[i] + dp3[i] * DT for i in range(3))
    v4 = tuple(v[i] + dv3[i] * DT for i in range(3))
    dp4, dv4 = deriv(r4, v4)
    sixth = DT / 6.0
    return (tuple(r[i] + (dp1[i] + 2.0 * dp2[i] + 2.0 * dp3[i] + dp4[i]) * sixth
                  for i in range(3)),
            tuple(v[i] + (dv1[i] + 2.0 * dv2[i] + 2.0 * dv3[i] + dv4[i]) * sixth
                  for i in range(3)))


r = (R + 1.2e5, 0.0, 0.0)
v = (-1500.0, 300.0, -7500.0)
qs = []
max_q, max_q_step, max_q_alt = 0.0, -1, 0.0
max_heat = 0.0
final_step = 0
for step in range(1, MAX_STEPS + 1):
    r, v = rk4(r, v)
    rn = math.sqrt(r[0] * r[0] + r[1] * r[1] + r[2] * r[2])
    if rn <= R:
        print(f"// TOUCHDOWN at step {step} — shorten the run")
        break
    final_step = step
    rho = density(rn - R)
    q = heat = 0.0
    if rho > 0.0:
        w = cross(OMEGA, r)
        vr = (v[0] - w[0], v[1] - w[1], v[2] - w[2])
        s = math.sqrt(vr[0] * vr[0] + vr[1] * vr[1] + vr[2] * vr[2])
        q = 0.5 * rho * s * s
        heat = math.sqrt(rho) * s * s * s
    qs.append(q)
    if q > max_q:
        max_q, max_q_step, max_q_alt = q, step, rn - R
    if heat > max_heat:
        max_heat = heat

print(f"// steps run: {final_step} (dt = {DT}) — no touchdown" if final_step == MAX_STEPS
      else f"// steps run: {final_step}")
print(f"// max q     = {max_q!r} Pa at step {max_q_step} "
      f"(t = {max_q_step * DT:.2f} s), altitude = {max_q_alt!r} m")
print(f"// neighbors: q[{max_q_step - 1}] = {qs[max_q_step - 2]!r}, "
      f"q[{max_q_step + 1}] = {qs[max_q_step]!r}")
print(f"// peak heat = {max_heat!r} (sqrt(rho)*v^3 proxy units)")
alt_final = math.sqrt(sum(c * c for c in r)) - R
print(f"// state at step {final_step}: altitude = {alt_final!r} m, "
      f"speed = {math.sqrt(sum(c * c for c in v))!r} m/s")
