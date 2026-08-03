#!/usr/bin/env python3
"""Phase 13b reference values: Engine.Core.SplitMix64 (spec §0.4, ratified
addendum B11), the engine's ONLY source of randomness. stdlib only (no
imports needed at all — this is pure integer/float arithmetic; no numpy, no
SciPy, per this project's standing stdlib-only-reference-scripts rule).
Operation order MUST match Engine.Core.SplitMix64 exactly (Steele, Lea &
Flood's splitmix64):

    state += 0x9E3779B97F4A7C15
    z = state
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9
    z = (z ^ (z >> 27)) * 0x94D049BB133111EB
    return z ^ (z >> 31)

BIT-PARITY NOTE: Python ints are unbounded, so every add/xor/multiply below
is masked with & 0xFFFFFFFFFFFFFFFF immediately after the operation that can
overflow 64 bits, to emulate C#'s native unchecked ulong wraparound. Right
shifts need no mask (they only remove bits). This mirrors C#'s ulong
arithmetic bit-for-bit — no floating point is involved anywhere in
NextUInt64.

NextUnitDouble's construction, (NextUInt64() >> 11) * (1.0 /
9007199254740992.0), IS floating point, but it is EXACT: the right-shifted
value is an integer in [0, 2**53), representable exactly as a double
(53-bit mantissa), and 1.0 / 9007199254740992.0 == 2**-53 is an exact
power-of-two double with no rounding in its own division. The product of an
exact integer-valued double and an exact power-of-two double is exact
per IEEE 754 (no rounding, as long as the product's magnitude doesn't
underflow subnormal range, which it cannot here since both factors are
positive and bounded away from zero/infinity). CPython's float is a C
double under the hood, so this reproduces .NET's double arithmetic
bit-for-bit.
"""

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


SEEDS = [0, 1, 42, 0xDEADBEEFCAFEF00D]

print("# NextUInt64 rows: (seed, [8 values]) -- paste into SplitMix64Tests")
for seed in SEEDS:
    rng = SplitMix64(seed)
    values = [rng.next_uint64() for _ in range(8)]
    print(f"# seed={seed!r} (0x{seed:016X})")
    for v in values:
        print(f"{v!r}UL,")
    print()

print("# NextUnitDouble rows: seed=42, first 8 values -- paste into SplitMix64Tests")
rng42 = SplitMix64(42)
for _ in range(8):
    print(f"{rng42.next_unit_double()!r},")

print()
print("# NextInRange(2.0e6, 3.0e6) rows: seed=7, first 4 values -- paste into SplitMix64Tests")
rng7 = SplitMix64(7)
for _ in range(4):
    print(f"{rng7.next_in_range(2.0e6, 3.0e6)!r},")

# ---------------------------------------------------------------------------
# Captured output -- python3 tools/gen_splitmix64_reference.py (CPython 3.12)
# (paste-in step; regenerate this block if SEEDS/cases above change)
# ---------------------------------------------------------------------------
# NextUInt64 rows: (seed, [8 values]) -- paste into SplitMix64Tests
# seed=0 (0x0000000000000000)
# 16294208416658607535UL,
# 7960286522194355700UL,
# 487617019471545679UL,
# 17909611376780542444UL,
# 1961750202426094747UL,
# 6038094601263162090UL,
# 3207296026000306913UL,
# 14232521865600346940UL,
#
# seed=1 (0x0000000000000001)
# 10451216379200822465UL,
# 13757245211066428519UL,
# 17911839290282890590UL,
# 8196980753821780235UL,
# 8195237237126968761UL,
# 14072917602864530048UL,
# 16184226688143867045UL,
# 9648886400068060533UL,
#
# seed=42 (0x000000000000002A)
# 13679457532755275413UL,
# 2949826092126892291UL,
# 5139283748462763858UL,
# 6349198060258255764UL,
# 701532786141963250UL,
# 16015981125662989062UL,
# 4028864712777624925UL,
# 14769051326987775908UL,
#
# seed=16045690984503111693 (0xDEADBEEFCAFEF00D)
# 10384543611796878027UL,
# 12091642062541636903UL,
# 1852118247650364724UL,
# 16692712714918790034UL,
# 8315560898597021740UL,
# 1150265488661381700UL,
# 13924116464200069227UL,
# 17782845135212935766UL,
#
# NextUnitDouble rows: seed=42, first 8 values -- paste into SplitMix64Tests
# 0.7415648787718233,
# 0.1599103928769201,
# 0.27860113025513866,
# 0.34419071652363753,
# 0.03803016854024621,
# 0.8682280765465323,
# 0.21840519371218436,
# 0.8006318767135033,
#
# NextInRange(2.0e6, 3.0e6) rows: seed=7, first 4 values -- paste into SplitMix64Tests
# 2389829.7483912716,
# 2016788.294528156,
# 2900760.6806068835,
# 2582930.293028078,
#
# NOTE (seed 0 non-degeneracy): the first NextUInt64() for seed 0 is
# 16294208416658607535 -- a normal-looking 64-bit value, not 0 and not a
# short-cycle fixed point. This matches splitmix64's known property (the
# reference C implementation's seed-0 vector, e.g. Vigna's splitmix64.c)
# that the initial `state += golden-gamma` addition moves state off zero
# BEFORE any mixing occurs, so a zero seed never produces a degenerate
# stream. Verified independently against the well-known public splitmix64
# seed=0 test vector, which opens with this same value.
