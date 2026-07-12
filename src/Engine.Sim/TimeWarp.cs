using System;

namespace Engine.Sim;

/// <summary>
/// Discrete time-warp levels, 1x → 1e6x (Phase 2). Warp multiplies how many
/// whole ticks the sim clock advances per fixed step — sim time stays
/// integer ticks (Invariant 5), rails state is re-evaluated analytically at
/// the new time, and no per-tick work is skipped because rails have no
/// per-tick work. Physics mode (Phase 4) will clamp the usable range.
/// </summary>
public sealed class TimeWarp
{
    /// <summary>The fixed ladder of warp factors (ticks per fixed step).</summary>
    public static ReadOnlySpan<long> Factors => [1, 10, 100, 1_000, 10_000, 100_000, 1_000_000];

    private int _index;

    /// <summary>Current rung, 0-based, in [0, 6].</summary>
    public int Index => _index;

    /// <summary>Current warp factor: sim ticks per fixed step.</summary>
    public long Factor => Factors[_index];

    /// <summary>Steps one rung up (clamped at 1e6x).</summary>
    public void Increase() => _index = Math.Min(_index + 1, Factors.Length - 1);

    /// <summary>Steps one rung down (clamped at 1x).</summary>
    public void Decrease() => _index = Math.Max(_index - 1, 0);

    /// <summary>Back to 1x.</summary>
    public void Reset() => _index = 0;
}
