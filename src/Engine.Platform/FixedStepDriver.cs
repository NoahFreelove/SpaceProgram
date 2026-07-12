// Phase 0 API proposal — signatures only, deliberately not compilable.
// Implementation begins after architect approval (workflow contract: interface first).

using System;

namespace Engine.Platform;

/// <summary>
/// The pure fixed-timestep accumulator (the "Fix Your Timestep" pattern):
/// given wall-clock frame durations, decides how many whole fixed ticks to
/// run and what interpolation alpha to render with. Contains no windowing,
/// no clocks, no I/O — it is fed frame durations and is therefore fully
/// unit-testable, including its clamping behavior.
/// </summary>
/// <remarks>
/// <para>
/// Invariant 5 note: the residual accumulator here is wall-clock residue
/// (always in [0, dt)), used only to schedule ticks and compute alpha. It is
/// NOT simulation time and never feeds back into it; sim time remains
/// <c>tickCount · dt</c> inside the app's <c>SimClock</c>.
/// </para>
/// <para>
/// Spiral-of-death guard: at most <see cref="MaxTicksPerFrame"/> ticks are
/// issued per frame; wall time beyond the cap is DISCARDED (the sim falls
/// behind wall clock rather than freezing the app). Discards are counted in
/// <see cref="DroppedSeconds"/> so the debug overlay can surface them. The
/// default cap and the discard policy get a PRECISION.md entry at
/// implementation time.
/// </para>
/// </remarks>
public sealed class FixedStepDriver
{
    /// <param name="fixedDeltaTime">Fixed timestep in seconds; finite, &gt; 0.</param>
    /// <param name="maxTicksPerFrame">Tick cap per frame; ≥ 1. Default 8
    /// (160 ms of catch-up per frame at dt = 0.02).</param>
    public FixedStepDriver(double fixedDeltaTime, int maxTicksPerFrame = 8);

    /// <summary>Fixed timestep in seconds.</summary>
    public double FixedDeltaTime { get; }

    /// <summary>Maximum ticks issued per frame before wall time is dropped.</summary>
    public int MaxTicksPerFrame { get; }

    /// <summary>
    /// Interpolation factor in [0, 1) for the frame most recently begun:
    /// residual accumulator ÷ dt. Valid after <see cref="Advance"/>.
    /// </summary>
    public double Alpha { get; }

    /// <summary>Cumulative wall-clock seconds discarded by the tick cap.
    /// Diagnostics only; nonzero values mean the machine can't keep up.</summary>
    public double DroppedSeconds { get; }

    /// <summary>
    /// Feeds one frame's wall-clock duration into the accumulator and returns
    /// the number of fixed ticks the caller must now execute (0 to
    /// <see cref="MaxTicksPerFrame"/>). Negative or non-finite durations
    /// throw; absurdly long frames (breakpoints, laptop sleep) are handled by
    /// the cap, not by the caller.
    /// </summary>
    public int Advance(double frameSeconds);
}
