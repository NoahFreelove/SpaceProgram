using System;

namespace Engine.Core;

/// <summary>
/// The simulation timeline: an epoch, a fixed timestep, and a monotonically
/// advancing tick counter. Implements Invariant 5 — time is
/// <c>epoch + tickCount · fixedDt</c>, always recomputed from the integer
/// tick count, never accumulated. There is no <c>t += dt</c> anywhere.
/// </summary>
/// <remarks>
/// <para>
/// One instance per simulation, owned by the sim root (Engine.Sim from
/// Phase 2 on). Everything downstream reads time from here; nothing else may
/// hold a copy of the timestep. Time warp (Phase 2) is <see cref="Advance"/>
/// with a large tick count — the representation is warp-proof by construction.
/// </para>
/// <para>
/// <see cref="CurrentSeconds"/> and <see cref="ToSeconds"/> are derived,
/// display/evaluation-facing values. The Phase 0 acceptance test (100 years at
/// dt = 0.02 with zero error vs <c>tickCount * dt</c>) holds trivially because
/// that product IS the implementation, not something the clock approximates.
/// </para>
/// </remarks>
public sealed class SimClock
{
    /// <summary>Creates a clock at tick zero.</summary>
    /// <param name="fixedDeltaTime">Fixed timestep in seconds. Must be finite
    /// and &gt; 0. Immutable for the life of the clock — a mid-run dt change
    /// would silently rescale the whole timeline.</param>
    /// <param name="epochSeconds">Absolute time of tick zero, in seconds.
    /// Defaults to 0; Phase 2's system-definition JSON may set a nonzero epoch.</param>
    public SimClock(double fixedDeltaTime, double epochSeconds = 0.0)
    {
        if (!double.IsFinite(fixedDeltaTime) || fixedDeltaTime <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(fixedDeltaTime), fixedDeltaTime,
                "Fixed timestep must be finite and > 0.");
        if (!double.IsFinite(epochSeconds))
            throw new ArgumentOutOfRangeException(nameof(epochSeconds), epochSeconds,
                "Epoch must be finite.");

        FixedDeltaTime = fixedDeltaTime;
        EpochSeconds = epochSeconds;
    }

    /// <summary>Fixed timestep in seconds. The single source of truth for dt.</summary>
    public double FixedDeltaTime { get; }

    /// <summary>Absolute time of tick zero, in seconds.</summary>
    public double EpochSeconds { get; }

    /// <summary>Ticks elapsed since the epoch. Never decreases.</summary>
    public long TickCount { get; private set; }

    /// <summary>The current instant as a <see cref="SimTime"/> timestamp.</summary>
    public SimTime Now => new(TickCount);

    /// <summary>
    /// <c>EpochSeconds + TickCount · FixedDeltaTime</c>, computed on demand.
    /// Never stored, never incremented.
    /// </summary>
    public double CurrentSeconds => EpochSeconds + TickCount * FixedDeltaTime;

    /// <summary>
    /// Advances the clock by a non-negative number of whole ticks.
    /// Throws <see cref="ArgumentOutOfRangeException"/> for negative counts —
    /// the sim timeline never runs backward (rewinding is load-a-save,
    /// Phase 5, not clock manipulation).
    /// </summary>
    public void Advance(long ticks = 1)
    {
        if (ticks < 0)
            throw new ArgumentOutOfRangeException(nameof(ticks), ticks,
                "The sim timeline never runs backward.");
        TickCount += ticks;
    }

    /// <summary>
    /// Absolute seconds of an arbitrary timestamp:
    /// <c>EpochSeconds + time.Ticks · FixedDeltaTime</c>. Same expression as
    /// <see cref="CurrentSeconds"/>, so a stored <see cref="SimTime"/> always
    /// converts identically to the live clock reading at that tick.
    /// </summary>
    public double ToSeconds(SimTime time) => EpochSeconds + time.Ticks * FixedDeltaTime;
}
