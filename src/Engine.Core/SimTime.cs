using System;
using System.Globalization;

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
/// (<see cref="SimClock"/>). This prevents two subsystems from ever
/// disagreeing about what a tick is worth.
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
    public static readonly SimTime Zero = new(0L);

    /// <summary>This timestamp offset by a signed number of ticks.</summary>
    public SimTime AddTicks(long ticks) => new(Ticks + ticks);

    /// <summary>Signed tick delta: <c>a - b</c> is positive when a is later.</summary>
    public static long operator -(SimTime a, SimTime b) => a.Ticks - b.Ticks;

    public static SimTime operator +(SimTime t, long ticks) => new(t.Ticks + ticks);
    public static SimTime operator -(SimTime t, long ticks) => new(t.Ticks - ticks);

    public static bool operator <(SimTime a, SimTime b) => a.Ticks < b.Ticks;
    public static bool operator <=(SimTime a, SimTime b) => a.Ticks <= b.Ticks;
    public static bool operator >(SimTime a, SimTime b) => a.Ticks > b.Ticks;
    public static bool operator >=(SimTime a, SimTime b) => a.Ticks >= b.Ticks;

    public int CompareTo(SimTime other) => Ticks.CompareTo(other.Ticks);

    /// <summary>Invariant-culture tick count, e.g. "SimTime(157788000000)".</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"SimTime({Ticks})");
}
