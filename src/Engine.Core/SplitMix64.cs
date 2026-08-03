namespace Engine.Core;

/// <summary>
/// Deterministic 64-bit pseudorandom stream (Steele, Lea &amp; Flood's
/// splitmix64): add/multiply/xor/shift only, bit-identical on every
/// platform and .NET build (spec §0.4; ratified addendum B11). This is the
/// engine's ONLY source of randomness — everything that needs a random
/// draw (debris spawning, Phase 13b Task 4; the disruption planner, Task 5)
/// seeds one of these explicitly from data. There is no
/// <see cref="System.Random"/>, no <c>Guid</c>, and no wall-clock anywhere
/// in Engine.Sim. PRECISION §46.
/// </summary>
/// <remarks>
/// <para>
/// <b>Copy-semantics hazard — read before storing one of these anywhere.</b>
/// <see cref="SplitMix64"/> is a MUTABLE STRUCT: its entire state is the
/// single <see cref="ulong"/> counter that <see cref="NextUInt64"/> advances
/// in place. Passing a <see cref="SplitMix64"/> BY VALUE — as a method
/// argument, out of a property getter, captured in a closure, taken from a
/// collection indexer — copies that state and FORKS the stream from that
/// point on. Drawing from the copy never advances the original, and the two
/// will silently diverge while looking like "the same" generator to any
/// caller not watching closely. Callers that need to keep drawing from one
/// logical stream across multiple calls must hold the instance in a field
/// (not re-fetch it from a property each time) or thread it through
/// explicitly by <c>ref</c>. This is why the type has no static shared
/// instance and no thread-local default — every owner of a stream must be
/// deliberate about who holds the authoritative copy.
/// </para>
/// <para>
/// Algorithm, bit-for-bit (all arithmetic is <see cref="ulong"/> and wraps
/// silently on overflow — C#'s default <c>unchecked</c> behavior, which is
/// REQUIRED here, not incidentally tolerated):
/// <code>
/// state += 0x9E3779B97F4A7C15;
/// z = state;
/// z = (z ^ (z &gt;&gt; 30)) * 0xBF58476D1CE4E5B9;
/// z = (z ^ (z &gt;&gt; 27)) * 0x94D049BB133111EB;
/// return z ^ (z &gt;&gt; 31);
/// </code>
/// A seed of exactly zero is NOT a degenerate case: the first addition
/// moves the internal state off zero before any mixing happens, so
/// <c>new SplitMix64(0).NextUInt64()</c> produces a normal-looking 64-bit
/// value (verified against the public splitmix64 seed-0 reference vector;
/// see <c>tools/gen_splitmix64_reference.py</c>), never a fixed point or a
/// short cycle.
/// </para>
/// </remarks>
public struct SplitMix64
{
    private ulong _state;

    /// <summary>
    /// Starts a new stream from an explicit seed. Every <see cref="ulong"/>
    /// value, including 0, produces a valid, non-degenerate stream — see
    /// the type-level remarks.
    /// </summary>
    /// <param name="seed">The stream's initial state.</param>
    public SplitMix64(ulong seed)
    {
        _state = seed;
    }

    /// <summary>
    /// Advances the stream by one step and returns the next raw 64-bit
    /// value. Mutates this instance in place — see the copy-semantics
    /// hazard in the type-level remarks before storing or passing a
    /// <see cref="SplitMix64"/> by value.
    /// </summary>
    public ulong NextUInt64()
    {
        _state += 0x9E3779B97F4A7C15UL;
        ulong z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>
    /// Next value in [0, 1), constructed as
    /// <c>(NextUInt64() &gt;&gt; 11) * (1.0 / 9007199254740992.0)</c>. This
    /// is EXACT floating-point arithmetic, not an approximation: the
    /// right-shifted value is an integer in [0, 2^53), representable
    /// exactly in a double's 53-bit mantissa, and 1.0 / 9007199254740992.0
    /// is exactly 2^-53 with no rounding in the division itself. The
    /// product of an exact integer-valued double and an exact power-of-two
    /// double is exact per IEEE 754 — bit-identical across every conforming
    /// implementation, including CPython's stdlib-only reference generator.
    /// </summary>
    public double NextUnitDouble() => (NextUInt64() >> 11) * (1.0 / 9007199254740992.0);

    /// <summary>
    /// Next value in [min, max): <c>min + NextUnitDouble() * (max - min)</c>.
    /// Only <see cref="NextUnitDouble"/>'s own construction is proven exact;
    /// this composition is ordinary (rounded) floating-point arithmetic for
    /// arbitrary bounds. Callers needing exactness at specific bounds should
    /// verify against reference values, as the Task 1 test suite does for
    /// its own pinned range.
    /// </summary>
    /// <param name="min">Inclusive lower bound.</param>
    /// <param name="max">Exclusive upper bound.</param>
    public double NextInRange(double min, double max) => min + NextUnitDouble() * (max - min);
}
