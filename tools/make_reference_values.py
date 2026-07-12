#!/usr/bin/env python3
"""Generates the embedded reference values for Engine.Sim.Tests (Phase 2
acceptance c). Two-body problem integrated with SciPy solve_ivp DOP853,
rtol=1e-13, atol=1e-6. Run: python3 make_reference_values.py
Output is pasted into OrbitalMechanicsTests.cs with this file as provenance.
"""
import numpy as np
from scipy.integrate import solve_ivp

MU = 3.986004418e14  # m^3/s^2

def rhs(t, y):
    r = y[:3]
    rn = np.linalg.norm(r)
    a = -MU * r / rn**3
    return [y[3], y[4], y[5], a[0], a[1], a[2]]

CASES = {
    # name: (r0 [m], v0 [m/s], sample times [s])
    "hyperbolic": ([7.0e6, 2.0e6, -1.5e6], [3.0e3, 10.5e3, 3.5e3], [600.0, 3600.0, 20000.0]),
    "elliptic":   ([6.8e6, 5.0e5, 2.0e5], [-5.0e2, 7.6e3, 1.0e3], [600.0, 3000.0, 86400.0]),
}

for name, (r0, v0, times) in CASES.items():
    y0 = np.array(r0 + v0, dtype=float)
    print(f"// {name}: r0 = {r0}, v0 = {v0}, mu = {MU!r}")
    for tf in times:
        sol = solve_ivp(rhs, (0.0, tf), y0, method="DOP853",
                        rtol=1e-13, atol=1e-6, t_eval=[tf])
        assert sol.success
        y = sol.y[:, -1]
        vals = ", ".join(repr(v) for v in y)
        print(f"// t={tf}: {vals}")
    print()
