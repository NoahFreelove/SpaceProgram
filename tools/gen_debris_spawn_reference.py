#!/usr/bin/env python3
"""Phase 13b Task 4 reference values: debris spawn (design record
docs/PROPOSAL-PHASE-13B-INTERFACE-ADDENDUM.md §5.2; spec
docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md §9.2-9.3, §9.7). stdlib only, no
imports beyond math (this project's standing stdlib-only-reference-scripts
rule) -- no numpy, no SciPy.

SplitMix64 below is TRANSCRIBED EXACTLY from
tools/gen_splitmix64_reference.py (itself mirroring Engine.Core.SplitMix64
operation-for-operation) -- see that file's docstring for the full
bit-parity argument (masked ulong arithmetic, the NextUnitDouble exactness
proof); not repeated here.

The spawn loop mirrors BodyStateController.SpawnFieldInternal
(src/Engine.Sim/BodyStateController.cs) operation-for-operation. DRAW ORDER
IS NORMATIVE -- six SplitMix64 draws per particle, in this exact order:

    1. periapsis  = NextInRange(MinPeriapsis, MaxApoapsis)
    2. apoapsis   = NextInRange(MinPeriapsis, MaxApoapsis)
       (swap periapsis/apoapsis if periapsis > apoapsis)
    3. inclination = NextInRange(0, MaxInclination)
    4. raan        = NextInRange(0, 2*pi)
    5. argPe       = NextInRange(0, 2*pi)
    6. meanAnomaly = NextInRange(0, 2*pi)

Then a = (peri + apo) / 2, e = (apo - peri) / (apo + peri). Mass, radius,
drag area, epoch, and mu are NOT drawn -- they are uniform/fixed per the
spec and do not consume the stream, so they are omitted here; the pinned
values are exactly the six orbital elements above, per particle.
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


def spawn_field(seed, n, min_peri, max_apo, max_incl):
    """Returns a list of n tuples (a, e, i, raan, argPe, meanAnomaly),
    exactly mirroring BodyStateController.SpawnFieldInternal's per-particle
    draw loop."""
    rng = SplitMix64(seed)
    particles = []
    for _ in range(n):
        peri = rng.next_in_range(min_peri, max_apo)
        apo = rng.next_in_range(min_peri, max_apo)
        if peri > apo:
            peri, apo = apo, peri
        a = (peri + apo) / 2.0
        e = (apo - peri) / (apo + peri)
        incl = rng.next_in_range(0.0, max_incl)
        raan = rng.next_in_range(0.0, 2.0 * math.pi)
        arg_pe = rng.next_in_range(0.0, 2.0 * math.pi)
        mean_anomaly = rng.next_in_range(0.0, 2.0 * math.pi)
        particles.append((a, e, incl, raan, arg_pe, mean_anomaly))
    return particles


# Reference field pinned by the Task 4 brief.
SEED = 42
N = 8
MIN_PERIAPSIS = 2.0e6
MAX_APOAPSIS = 3.0e6
MAX_INCLINATION = 0.3
PARENT_MU = 1.0e12  # not drawn from the stream; documented for the fixture
                     # the C# test builds around this reference field.

print(f"# Reference field: seed={SEED}, N={N}, MinPeriapsis={MIN_PERIAPSIS!r}, "
      f"MaxApoapsis={MAX_APOAPSIS!r}, MaxInclination={MAX_INCLINATION!r}, "
      f"parent mu={PARENT_MU!r}")
print("# Per particle: (a, e, i, raan, argPe, meanAnomaly), repr() -- paste into DebrisSpawnTests")
for idx, (a, e, incl, raan, arg_pe, mean_anomaly) in enumerate(
        spawn_field(SEED, N, MIN_PERIAPSIS, MAX_APOAPSIS, MAX_INCLINATION)):
    print(f"# particle {idx}")
    print(f"{a!r},")
    print(f"{e!r},")
    print(f"{incl!r},")
    print(f"{raan!r},")
    print(f"{arg_pe!r},")
    print(f"{mean_anomaly!r},")

# ---------------------------------------------------------------------------
# Captured output -- python3 tools/gen_debris_spawn_reference.py (CPython 3.12)
# (paste-in step; regenerate this block if SEED/N/bounds above change)
# ---------------------------------------------------------------------------
# Reference field: seed=42, N=8, MinPeriapsis=2000000.0, MaxApoapsis=3000000.0,
# MaxInclination=0.3, parent mu=1000000000000.0
# Per particle: (a, e, i, raan, argPe, meanAnomaly), repr()
# particle 0
# 2450737.635824372,
# 0.11866926867086852,
# 0.0835803390765416,
# 2.1626140529289333,
# 0.23895059620163833,
# 5.455237893837965,
# particle 1
# 2509518.5352128437,
# 0.11600366262127203,
# 0.10197931167510617,
# 3.886037432082936,
# 1.2874361789722493,
# 3.0975424087836387,
# particle 2
# 2516704.7079626946,
# 0.0013146523030998088,
# 0.19954782323991033,
# 1.2782204897196825,
# 0.6507761158223494,
# 3.113309888610527,
# particle 3
# 2391187.013877291,
# 0.12452365992123199,
# 0.28719757129847523,
# 0.4590103686649803,
# 3.7687569878833482,
# 3.8944378531882413,
# particle 4
# 2175864.0955246314,
# 0.04674156105164196,
# 0.2225937917612448,
# 4.935438662703401,
# 5.918303931387301,
# 4.361646335547657,
# particle 5
# 2815212.374969038,
# 0.008988347502119546,
# 0.194128387681388,
# 4.914432903866772,
# 4.005713879305309,
# 2.387754104268029,
# particle 6
# 2164538.91131037,
# 0.046898633502281746,
# 0.22836153604460777,
# 0.577845497142852,
# 3.3316849881031847,
# 0.9993714736742303,
# particle 7
# 2523923.7771169622,
# 0.09939259950153423,
# 0.200488392775679,
# 2.019361027022781,
# 0.5308146618555334,
# 0.8953658428678418,
