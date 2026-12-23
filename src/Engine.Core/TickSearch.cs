using System;

namespace Engine.Core;

/// <summary>Finds the exact tick at which something begins, from a rough idea of when.</summary>
public static class TickSearch
{
    /// <summary>The first tick of the stretch that <paramref name="hint"/> lies in or just before.</summary>
    /// <param name="inside">Whether it is so at a tick. Asked as seldom as possible: behind it there is usually Kepler's equation, twice.</param>
    /// <param name="hint">A tick at which it is so already, or one shortly before.</param>
    /// <param name="patience">How many ticks to go on from the hint before giving up.</param>
    /// <returns>Null when it is not so at any tick that near.</returns>
    public static long? FirstInside(Func<long, bool> inside, long hint, long patience)
    {
        ArgumentNullException.ThrowIfNull(inside);
        long hi = hint;
        for (long left = patience; !inside(hi); hi++)
            if (--left < 0) return null;
        // Back in strides that double: the hint may be late by a tick or by a month.
        long lo = hi - 1;
        for (long stride = 256; lo >= 0 && inside(lo); stride *= 2)
        {
            hi = lo;
            lo = Math.Max(-1, lo - stride);
        }
        while (hi - lo > 1)
        {
            long mid = lo + (hi - lo) / 2;
            if (inside(mid)) hi = mid; else lo = mid;
        }
        return hi;
    }
}
