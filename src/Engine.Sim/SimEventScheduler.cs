using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

/// <summary>A scheduled event's handle: inspect or cancel.</summary>
public sealed class SimEventHandle
{
    internal SimEventHandle(SimTime time, string name, Action action)
    {
        Time = time;
        Name = name;
        Action = action;
    }

    /// <summary>The exact tick the event fires at.</summary>
    public SimTime Time { get; }

    /// <summary>Diagnostic name ("SOI entry: Luna", "Maneuver 1").</summary>
    public string Name { get; }

    /// <summary>True once fired; fired events never fire again.</summary>
    public bool Fired { get; internal set; }

    /// <summary>True if cancelled before firing.</summary>
    public bool Cancelled { get; internal set; }

    internal Action Action { get; }
}

/// <summary>
/// Events on the simulation timeline, keyed by EXACT tick (Invariant 5 —
/// integer tick keys are what makes "fires at the exact tick" a hard
/// guarantee instead of a tolerance). Warp cannot skip events:
/// <see cref="SimulationModeController.Advance"/> splits its clock jumps at
/// <see cref="NextEventTime"/> so the clock LANDS on every event tick
/// before continuing (Phase 5 acceptance c).
/// </summary>
/// <remarks>
/// Events at the same tick fire in scheduling order (deterministic,
/// Invariant 6). Actions run inside Advance, on the sim timeline — they may
/// reschedule and cancel freely, including scheduling another event at the
/// very tick being processed (it fires in the same pass).
/// </remarks>
public sealed class SimEventScheduler
{
    private readonly SimClock _clock;
    private readonly PriorityQueue<SimEventHandle, (long Ticks, long Sequence)> _queue = new();
    private long _sequence;

    public SimEventScheduler(SimClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <summary>Number of pending (scheduled, unfired, uncancelled) events.
    /// Lazy-cancelled entries may inflate this until they drain.</summary>
    public int PendingCount { get; private set; }

    /// <summary>The earliest pending event tick, or null.</summary>
    public SimTime? NextEventTime
    {
        get
        {
            Drain();
            return _queue.TryPeek(out SimEventHandle? handle, out _) ? handle.Time : null;
        }
    }

    /// <summary>
    /// Schedules <paramref name="action"/> at <paramref name="time"/>, which
    /// must not be in the past (== now is legal: it fires during the next
    /// Advance, at the current tick).
    /// </summary>
    public SimEventHandle Schedule(SimTime time, string name, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (time.Ticks < _clock.TickCount)
            throw new ArgumentOutOfRangeException(nameof(time), time,
                $"Cannot schedule in the past (now = tick {_clock.TickCount}).");

        var handle = new SimEventHandle(time, name, action);
        _queue.Enqueue(handle, (time.Ticks, _sequence++));
        PendingCount++;
        return handle;
    }

    /// <summary>Cancels a pending event; harmless on fired/cancelled handles.</summary>
    public void Cancel(SimEventHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.Fired || handle.Cancelled)
            return;
        handle.Cancelled = true;
        PendingCount--;
    }

    /// <summary>Fires every pending event with time ≤ now, in (tick,
    /// scheduling) order. Called by the mode controller after each clock
    /// landing; not intended for game code.</summary>
    public void FireDue(SimTime now)
    {
        while (true)
        {
            Drain();
            if (!_queue.TryPeek(out SimEventHandle? handle, out _) || handle.Time.Ticks > now.Ticks)
                return;
            _queue.Dequeue();
            handle.Fired = true;
            PendingCount--;
            handle.Action();
        }
    }

    private void Drain()
    {
        while (_queue.TryPeek(out SimEventHandle? handle, out _) && handle.Cancelled)
            _queue.Dequeue();
    }
}
