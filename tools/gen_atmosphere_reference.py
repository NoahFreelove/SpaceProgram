#!/usr/bin/env python3
"""Phase 12 reference values: exponential-profile derivation via the ideal
gas law. stdlib only. R_gas = 8.314462618 J/(mol K) (CODATA 2018, exact).
Operation order MUST match Engine.Sim.AtmosphereDerivation exactly:
meanM = sum(f*M sequentially, document order) / sum(f sequentially);
g = mu / (R*R); H = RGAS*T / (meanM*g); rho0 = P0*meanM / (RGAS*T)."""
RGAS = 8.314462618

PRESETS = {  # kg/mol, IUPAC 2021 standard atomic weights (design record §6)
    "H2": 0.002016, "He": 0.004003, "CH4": 0.016043, "NH3": 0.017031,
    "H2O": 0.018015, "Ne": 0.020180, "N2": 0.028014, "O2": 0.031998,
    "Ar": 0.039948, "CO2": 0.044009, "SO2": 0.064066,
}

CASES = [
    ("earth-like", 101325.0, 288.0, 3.986004418e14, 6.371e6,
     [("N2", 0.78, PRESETS["N2"]), ("O2", 0.21, PRESETS["O2"]), ("Ar", 0.01, PRESETS["Ar"])]),
    ("venus-like", 9.2e6, 737.0, 3.24859e14, 6.0518e6,
     [("CO2", 0.965, PRESETS["CO2"]), ("N2", 0.035, PRESETS["N2"])]),
    ("gas-giant", 1.0e5, 165.0, 1.26686534e17, 6.9911e7,
     [("H2", 0.9, PRESETS["H2"]), ("He", 0.1, PRESETS["He"])]),
    ("trace-n2", 0.3, 210.0, 8.71e11, 1.1883e6,
     [("N2", 1.0, PRESETS["N2"])]),
]

for name, p0, t, mu, radius, species in CASES:
    fm = 0.0
    fs = 0.0
    for _, f, m in species:      # sequential, document order — mirror in C#
        fm += f * m
        fs += f
    mean_m = fm / fs
    g = mu / (radius * radius)
    h = RGAS * t / (mean_m * g)
    rho0 = p0 * mean_m / (RGAS * t)
    print(f"{name}: meanM={mean_m!r} g={g!r} H={h!r} rho0={rho0!r}")

# ---------------------------------------------------------------------------
# Captured output — python3 tools/gen_atmosphere_reference.py
# (paste-in step; regenerate this block if the CASES table above changes)
# ---------------------------------------------------------------------------
# earth-like: meanM=0.028969980000000003 g=9.820250487063928 H=8416.972570227574 rho0=1.2258522682283353
# venus-like: meanM=0.043449175 g=8.870043896045404 H=15899.899133549352 rho0=65.2330506628095
# gas-giant: meanM=0.0022147 g=25.920264322253384 H=23898.123309558832 rho0=0.16143465740486948
# trace-n2: meanM=0.028014 g=0.6168306717443941 H=101044.43380830543 rho0=4.813299648898608e-06
