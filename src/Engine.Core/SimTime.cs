// Phase 0 API proposal — signatures only, deliberately not compilable.
// Implementation begins after architect approval (workflow contract: interface first).

using System;

namespace Engine.Core;

/// <summary>
/// A timestamp on the simulation timeline, stored as an integer tick count
/// (Invariant 5). This is the ONLY representation in which sim time is stored
/// or passed between systems; seconds are derived on demand via
/// <see cref="SimClock.ToSeconds"/> and never stored.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately carries no seconds conversion of its own: converting requires
/// the fixed timestep, and that constant lives in exactly one place
/// (<see cref="SimClock"/>). This prevents two subsystems from ever disagreeing
/// about what a tick is worth.
/// </para>
/// <para>
/// At dt = 0.02 s, <see cref="long"/> ticks cover ±5.8 billion years — range
/// is not a concern. Tick arithmetic is exact integer arithmetic, which is
/// what makes the Phase 5 event scheduler's "fires at the exact tick"
/// guarantee possible.
/// </para>
/// </remarks>
public readonly record struct SimTime(long Ticks) : IComparable<SimTime>
{
    /// <summary>Tick zero — the simulation epoch.</summary>
    public static readonly SimTime Zero;

    /// <summary>This timestamp offset by a signed number of ticks.</summary>
    public SimTime AddTicks(long ticks);

    /// <summary>Signed tick delta: <c>a - b</c> is positive when a is later.</summary>
    public static long operator -(SimTime a, SimTime b);

    public static SimTime operator +(SimTime t, long ticks);
    public static SimTime operator -(SimTime t, long ticks);

    public static bool operator <(SimTime a, SimTime b);
    public static bool operator <=(SimTime a, SimTime b);
    public static bool operator >(SimTime a, SimTime b);
    public static bool operator >=(SimTime a, SimTime b);

    public int CompareTo(SimTime other);

    /// <summary>Invariant-culture tick count, e.g. "SimTime(157788000000)".</summary>
    public override string ToString();
}
