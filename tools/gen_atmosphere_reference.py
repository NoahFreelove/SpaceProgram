#!/usr/bin/env python3
"""Phase 12 reference values: exponential-profile derivation via the ideal
gas law. stdlib only. R_gas = 8.314462618 J/(mol K) (CODATA 2018, exact).
Operation order MUST match Engine.Sim.AtmosphereDerivation exactly:
meanM = sum(f*M sequentially, document order) / sum(f sequentially);
g = mu / (R*R); H = RGAS*T / (meanM*g); rho0 = P0*meanM / (RGAS*T).

The eleven preset molar masses are DERIVED here, not restated: ATOMIC_WEIGHTS
below is the source table (IUPAC 2021 standard atomic weights), FORMULAS the
stoichiometry, and each preset is the exact decimal sum rounded to 3 decimals
in g/mol, then expressed in kg/mol. Before the wf_42fa8434 adversarial review
this script hard-coded the same finished numbers the C# table holds, with the
same one-line IUPAC claim above them — a circular provenance in which nothing
could check anything, and under which SO2 had silently drifted to a value
(0.064066) from superseded weights. Derive, don't restate."""
from decimal import Decimal

RGAS = 8.314462618

# g/mol, IUPAC 2021 standard atomic weights. For the elements whose standard
# atomic weight is an INTERVAL (H, C, N, O, S, Ar) this is CIAAW's conventional
# atomic-weight value — the single number recommended for material of
# unspecified origin, which is what an authored planet is. He and Ne have
# single values and are used as published.
ATOMIC_WEIGHTS = {
    "H": Decimal("1.008"),        # interval [1.00784, 1.00811], conventional 1.008
    "He": Decimal("4.002602"),    # 4.002602(2)
    "C": Decimal("12.011"),       # interval [12.0096, 12.0116], conventional 12.011
    "N": Decimal("14.007"),       # interval [14.00643, 14.00728], conventional 14.007
    "O": Decimal("15.999"),       # interval [15.99903, 15.99977], conventional 15.999
    "Ne": Decimal("20.1797"),     # 20.1797(6)
    "S": Decimal("32.06"),        # interval [32.059, 32.076], conventional 32.06
    "Ar": Decimal("39.948"),      # interval [39.792, 39.963], conventional 39.948
}

FORMULAS = {  # the eleven ratified gases, design record §6, table order
    "H2": {"H": 2}, "He": {"He": 1}, "CH4": {"C": 1, "H": 4}, "NH3": {"N": 1, "H": 3},
    "H2O": {"H": 2, "O": 1}, "Ne": {"Ne": 1}, "N2": {"N": 2}, "O2": {"O": 2},
    "Ar": {"Ar": 1}, "CO2": {"C": 1, "O": 2}, "SO2": {"S": 1, "O": 2},
}


def preset_kg_per_mol(formula):
    """Exact decimal sum of the atomic weights, rounded to 3 decimals in
    g/mol (the table's stated precision), expressed in kg/mol. The decimal
    string is the literal that goes into the C# table, so the double the
    engine holds is the one parsed from THIS number, not a divided-by-1000
    approximation of it."""
    grams = sum((ATOMIC_WEIGHTS[e] * n for e, n in formula.items()), Decimal(0))
    return f"{grams.quantize(Decimal('0.001')) / 1000:.6f}"


PRESET_STRINGS = {name: preset_kg_per_mol(f) for name, f in FORMULAS.items()}
PRESETS = {name: float(s) for name, s in PRESET_STRINGS.items()}  # kg/mol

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

for name, s in PRESET_STRINGS.items():
    print(f"preset {name}: {s} kg/mol")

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
# (paste-in step; regenerate this block if the tables above change)
# ---------------------------------------------------------------------------
# preset H2: 0.002016 kg/mol
# preset He: 0.004003 kg/mol
# preset CH4: 0.016043 kg/mol
# preset NH3: 0.017031 kg/mol
# preset H2O: 0.018015 kg/mol
# preset Ne: 0.020180 kg/mol
# preset N2: 0.028014 kg/mol
# preset O2: 0.031998 kg/mol
# preset Ar: 0.039948 kg/mol
# preset CO2: 0.044009 kg/mol
# preset SO2: 0.064058 kg/mol
# earth-like: meanM=0.028969980000000003 g=9.820250487063928 H=8416.972570227574 rho0=1.2258522682283353
# venus-like: meanM=0.043449175 g=8.870043896045404 H=15899.899133549352 rho0=65.2330506628095
# gas-giant: meanM=0.0022147 g=25.920264322253384 H=23898.123309558832 rho0=0.16143465740486948
# trace-n2: meanM=0.028014 g=0.6168306717443941 H=101044.43380830543 rho0=4.813299648898608e-06
