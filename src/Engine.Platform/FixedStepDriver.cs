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
/// behind wall clock rather than freezing the app). Discards accumulate in
/// <see cref="DroppedSeconds"/> so the debug overlay can surface them.
/// Policy details in PRECISION.md §3.
/// </para>
/// </remarks>
public sealed class FixedStepDriver
{
    private double _accumulator;

    /// <param name="fixedDeltaTime">Fixed timestep in seconds; finite, &gt; 0.</param>
    /// <param name="maxTicksPerFrame">Tick cap per frame; ≥ 1. Default 8
    /// (160 ms of catch-up per frame at dt = 0.02).</param>
    public FixedStepDriver(double fixedDeltaTime, int maxTicksPerFrame = 8)
    {
        if (!double.IsFinite(fixedDeltaTime) || fixedDeltaTime <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(fixedDeltaTime), fixedDeltaTime,
                "Fixed timestep must be finite and > 0.");
        if (maxTicksPerFrame < 1)
            throw new ArgumentOutOfRangeException(nameof(maxTicksPerFrame), maxTicksPerFrame,
                "At least one tick per frame must be allowed.");

        FixedDeltaTime = fixedDeltaTime;
        MaxTicksPerFrame = maxTicksPerFrame;
    }

    /// <summary>Fixed timestep in seconds.</summary>
    public double FixedDeltaTime { get; }

    /// <summary>Maximum ticks issued per frame before wall time is dropped.</summary>
    public int MaxTicksPerFrame { get; }

    /// <summary>
    /// Interpolation factor in [0, 1) for the frame most recently begun:
    /// residual accumulator ÷ dt. Valid after <see cref="Advance"/>.
    /// </summary>
    public double Alpha => _accumulator / FixedDeltaTime;

    /// <summary>Cumulative wall-clock seconds discarded by the tick cap.
    /// Diagnostics only; nonzero values mean the machine can't keep up.</summary>
    public double DroppedSeconds { get; private set; }

    /// <summary>
    /// Feeds one frame's wall-clock duration into the accumulator and returns
    /// the number of fixed ticks the caller must now execute (0 to
    /// <see cref="MaxTicksPerFrame"/>). Negative or non-finite durations
    /// throw; absurdly long frames (breakpoints, laptop sleep) are handled by
    /// the cap, not by the caller.
    /// </summary>
    public int Advance(double frameSeconds)
    {
        if (!double.IsFinite(frameSeconds) || frameSeconds < 0.0)
            throw new ArgumentOutOfRangeException(nameof(frameSeconds), frameSeconds,
                "Frame duration must be finite and non-negative.");

        _accumulator += frameSeconds;

        int ticks = 0;
        while (_accumulator >= FixedDeltaTime && ticks < MaxTicksPerFrame)
        {
            _accumulator -= FixedDeltaTime;
            ticks++;
        }

        // Backlog beyond the cap is dropped a whole tick at a time so the
        // residual (and therefore Alpha) stays in [0, dt) exactly.
        while (_accumulator >= FixedDeltaTime)
        {
            _accumulator -= FixedDeltaTime;
            DroppedSeconds += FixedDeltaTime;
        }

        return ticks;
    }
}
