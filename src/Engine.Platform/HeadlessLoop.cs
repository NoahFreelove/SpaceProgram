// Phase 0 API proposal — signatures only, deliberately not compilable.
// Implementation begins after architect approval (workflow contract: interface first).

using System;

namespace Engine.Platform;

/// <summary>
/// The test-facing loop variant (Invariant 6): drives an
/// <see cref="IEngineApp"/> by whole ticks with no window, no wall clock, and
/// no frame pacing. <see cref="IEngineApp.FrameUpdate"/> and
/// <see cref="IEngineApp.Render"/> are never called — an app whose sim state
/// diverges between this loop and <see cref="WindowLoop"/> has a determinism
/// bug by definition, and tests are expected to catch exactly that.
/// </summary>
/// <remarks>
/// No <see cref="FixedStepDriver"/> here on purpose: there is no wall clock
/// to accumulate, so tests state their intent directly in ticks
/// ("run 157,788,000,000 ticks" for the 100-year acceptance test — cheap,
/// since Phase 0 apps do near-nothing per tick).
/// </remarks>
public sealed class HeadlessLoop : IDisposable
{
    /// <summary>Calls <see cref="IEngineApp.Initialize"/> immediately with a
    /// headless <see cref="IPlatformContext"/> (IsHeadless = true, null
    /// window/GL/input).</summary>
    public HeadlessLoop(IEngineApp app);

    /// <summary>Runs exactly <paramref name="count"/> calls to
    /// <see cref="IEngineApp.FixedTick"/>. Non-negative; callable repeatedly
    /// so tests can interleave assertions between batches.</summary>
    public void RunTicks(long count);

    /// <summary>Calls <see cref="IEngineApp.Shutdown"/> exactly once.</summary>
    public void Dispose();
}
