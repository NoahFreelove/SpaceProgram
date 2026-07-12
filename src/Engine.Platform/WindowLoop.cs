// Phase 0 API proposal — signatures only, deliberately not compilable.
// Implementation begins after architect approval (workflow contract: interface first).

using System;

namespace Engine.Platform;

/// <summary>Startup options for <see cref="WindowLoop"/>. Everything else
/// (GL version 4.6 core, debug context in DEBUG builds) is fixed by the
/// tech-stack contract, not configurable.</summary>
public sealed record WindowLoopOptions(
    string Title = "Space Simulation Engine",
    int Width = 1600,
    int Height = 900,
    bool VSync = true,
    int MaxTicksPerFrame = 8);

/// <summary>
/// The windowed main loop: owns the Silk.NET window, the GL context, input,
/// and a <see cref="FixedStepDriver"/>. Per rendered frame it runs the
/// driver's tick count of <see cref="IEngineApp.FixedTick"/> calls, then
/// <see cref="IEngineApp.FrameUpdate"/>, then <see cref="IEngineApp.Render"/>
/// with the driver's alpha.
/// </summary>
/// <remarks>
/// Wall-clock frame durations come from the Silk.NET window's frame timing
/// and exist only inside this class and the driver. The app never reads a
/// wall clock (Invariant 6); its only time sources are FixedTick count and
/// the frame delta handed to FrameUpdate.
/// </remarks>
public sealed class WindowLoop
{
    public WindowLoop(WindowLoopOptions options);

    /// <summary>
    /// Creates the window and GL context, calls
    /// <see cref="IEngineApp.Initialize"/>, then blocks running the frame
    /// loop until the window closes or <see cref="RequestExit"/> is called.
    /// Always calls <see cref="IEngineApp.Shutdown"/> on the way out, even
    /// when exiting due to an exception.
    /// </summary>
    public void Run(IEngineApp app);

    /// <summary>Asks the loop to exit after the current frame. Safe to call
    /// from within any app callback.</summary>
    public void RequestExit();
}
