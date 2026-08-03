using Xunit;

namespace Engine.Core.Tests;

/// Phase 13b (spec §0.4, ratified addendum B11): pins Engine.Core.SplitMix64
/// against tools/gen_splitmix64_reference.py's captured stdlib-Python output
/// (CPython 3.12, no imports, pure int/float arithmetic). All ulong values
/// are asserted for exact equality; all doubles too, per the brief: the
/// (NextUInt64() >> 11) * (1.0 / 9007199254740992.0) construction is exact
/// arithmetic (53-bit integer times an exact power of two) and Python
/// reproduces the .NET double bit-for-bit.
public class SplitMix64Tests
{
    // Reference: tools/gen_splitmix64_reference.py (CPython 3.12, stdlib
    // only), 2026-08-03. Seed 0's first value (16294208416658607535) is also
    // the well-known public splitmix64 seed=0 reference vector's first
    // output (e.g. Vigna's splitmix64.c) -- corroborates the generator
    // independently of this repo.
    [Fact]
    public void NextUInt64_Seed0_MatchesReference()
    {
        var rng = new SplitMix64(0);
        Assert.Equal(16294208416658607535UL, rng.NextUInt64());
        Assert.Equal(7960286522194355700UL, rng.NextUInt64());
        Assert.Equal(487617019471545679UL, rng.NextUInt64());
        Assert.Equal(17909611376780542444UL, rng.NextUInt64());
        Assert.Equal(1961750202426094747UL, rng.NextUInt64());
        Assert.Equal(6038094601263162090UL, rng.NextUInt64());
        Assert.Equal(3207296026000306913UL, rng.NextUInt64());
        Assert.Equal(14232521865600346940UL, rng.NextUInt64());
    }

    [Fact]
    public void NextUInt64_Seed1_MatchesReference()
    {
        var rng = new SplitMix64(1);
        Assert.Equal(10451216379200822465UL, rng.NextUInt64());
        Assert.Equal(13757245211066428519UL, rng.NextUInt64());
        Assert.Equal(17911839290282890590UL, rng.NextUInt64());
        Assert.Equal(8196980753821780235UL, rng.NextUInt64());
        Assert.Equal(8195237237126968761UL, rng.NextUInt64());
        Assert.Equal(14072917602864530048UL, rng.NextUInt64());
        Assert.Equal(16184226688143867045UL, rng.NextUInt64());
        Assert.Equal(9648886400068060533UL, rng.NextUInt64());
    }

    [Fact]
    public void NextUInt64_Seed42_MatchesReference()
    {
        var rng = new SplitMix64(42);
        Assert.Equal(13679457532755275413UL, rng.NextUInt64());
        Assert.Equal(2949826092126892291UL, rng.NextUInt64());
        Assert.Equal(5139283748462763858UL, rng.NextUInt64());
        Assert.Equal(6349198060258255764UL, rng.NextUInt64());
        Assert.Equal(701532786141963250UL, rng.NextUInt64());
        Assert.Equal(16015981125662989062UL, rng.NextUInt64());
        Assert.Equal(4028864712777624925UL, rng.NextUInt64());
        Assert.Equal(14769051326987775908UL, rng.NextUInt64());
    }

    [Fact]
    public void NextUInt64_SeedDeadbeefCafef00d_MatchesReference()
    {
        var rng = new SplitMix64(0xDEADBEEFCAFEF00DUL);
        Assert.Equal(10384543611796878027UL, rng.NextUInt64());
        Assert.Equal(12091642062541636903UL, rng.NextUInt64());
        Assert.Equal(1852118247650364724UL, rng.NextUInt64());
        Assert.Equal(16692712714918790034UL, rng.NextUInt64());
        Assert.Equal(8315560898597021740UL, rng.NextUInt64());
        Assert.Equal(1150265488661381700UL, rng.NextUInt64());
        Assert.Equal(13924116464200069227UL, rng.NextUInt64());
        Assert.Equal(17782845135212935766UL, rng.NextUInt64());
    }

    [Fact]
    public void NextUnitDouble_Seed42_MatchesReference_ExactEquality()
    {
        var rng = new SplitMix64(42);
        Assert.Equal(0.7415648787718233, rng.NextUnitDouble());
        Assert.Equal(0.1599103928769201, rng.NextUnitDouble());
        Assert.Equal(0.27860113025513866, rng.NextUnitDouble());
        Assert.Equal(0.34419071652363753, rng.NextUnitDouble());
        Assert.Equal(0.03803016854024621, rng.NextUnitDouble());
        Assert.Equal(0.8682280765465323, rng.NextUnitDouble());
        Assert.Equal(0.21840519371218436, rng.NextUnitDouble());
        Assert.Equal(0.8006318767135033, rng.NextUnitDouble());
    }

    [Fact]
    public void NextUnitDouble_IsWithinUnitRange()
    {
        // Sanity bound (not from the generator): every draw must land in
        // [0, 1) -- the >> 11 shift guarantees the numerator is < 2^53, so
        // the product is strictly < 1.0, and never negative.
        var rng = new SplitMix64(12345);
        for (int i = 0; i < 100; i++)
        {
            double v = rng.NextUnitDouble();
            Assert.True(v >= 0.0 && v < 1.0, $"draw {i} out of range: {v}");
        }
    }

    [Fact]
    public void NextInRange_Seed7_2eMillionTo3eMillion_MatchesReference()
    {
        var rng = new SplitMix64(7);
        Assert.Equal(2389829.7483912716, rng.NextInRange(2.0e6, 3.0e6));
        Assert.Equal(2016788.294528156, rng.NextInRange(2.0e6, 3.0e6));
        Assert.Equal(2900760.6806068835, rng.NextInRange(2.0e6, 3.0e6));
        Assert.Equal(2582930.293028078, rng.NextInRange(2.0e6, 3.0e6));
    }

    [Fact]
    public void Seed0_ProducesNonDegenerateStream()
    {
        // The zero seed is not special-cased: splitmix64's first addition
        // (state += golden-gamma) moves the state off zero before any
        // mixing, so seed 0 must not produce an all-zero or short-cycle
        // stream. Pins that property directly, independent of the exact
        // reference values above.
        var rng = new SplitMix64(0);
        ulong first = rng.NextUInt64();
        Assert.NotEqual(0UL, first);
        for (int i = 0; i < 7; i++)
        {
            ulong next = rng.NextUInt64();
            Assert.NotEqual(0UL, next);
            Assert.NotEqual(first, next);
        }
    }

    [Fact]
    public void DifferentSeeds_ProduceDifferentStreams()
    {
        var a = new SplitMix64(1);
        var b = new SplitMix64(2);
        Assert.NotEqual(a.NextUInt64(), b.NextUInt64());
    }

    [Fact]
    public void PassedByValue_ForksTheStream()
    {
        // Documents the copy-semantics hazard called out on the type's XML
        // docs: SplitMix64 is a mutable struct, so passing it by value to a
        // method copies its state. Calling NextUInt64() on the copy does
        // NOT advance the caller's original -- the two streams fork.
        var original = new SplitMix64(99);
        ulong originalFirstDraw = original.NextUInt64();

        var copy = original; // value-type copy -- same state as `original`
                              // right after its first draw
        ulong fromCopy = copy.NextUInt64();
        ulong fromOriginalAgain = original.NextUInt64();

        // The copy's next draw and the original's next draw are computed
        // from the SAME pre-copy state, so they must be identical to each
        // other -- proving `original` was NOT advanced by drawing from
        // `copy` (a shared, non-forking stream would instead make them
        // differ, since the copy's draw would have consumed the value the
        // original's second draw expects).
        Assert.Equal(fromCopy, fromOriginalAgain);
    }
}
