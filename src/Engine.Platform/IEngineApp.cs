// Phase 0 API proposal — signatures only, deliberately not compilable.
// Implementation begins after architect approval (workflow contract: interface first).

namespace Engine.Platform;

/// <summary>
/// The contract between a runnable (demo or, eventually, the game) and the
/// main loop. The loop owns wall-clock time and frame pacing; the app owns
/// simulation state and rendering. Sim advances only in whole fixed ticks
/// (Invariant 5); rendering interpolates between the last two sim states.
/// </summary>
/// <remarks>
/// <para>
/// Call sequence per rendered frame, driven by <see cref="WindowLoop"/>:
/// <see cref="FixedTick"/> × N (N from <see cref="FixedStepDriver"/>, may be 0),
/// then <see cref="FrameUpdate"/> once, then <see cref="Render"/> once.
/// <see cref="HeadlessLoop"/> calls only <see cref="Initialize"/>,
/// <see cref="FixedTick"/>, and <see cref="Shutdown"/> — a correct app's sim
/// state evolves identically under both loops (Invariant 6).
/// </para>
/// <para>
/// Determinism boundary: <see cref="FixedTick"/> may read only sim state and
/// explicitly enqueued commands. Wall-clock values (frame delta, input
/// sampling times) exist only inside <see cref="FrameUpdate"/> and
/// <see cref="Render"/> and must never leak into tick logic.
/// </para>
/// </remarks>
public interface IEngineApp
{
    /// <summary>
    /// Fixed timestep in seconds — the single value the loop's accumulator
    /// runs on. Must match the app's <c>SimClock.FixedDeltaTime</c> (the app
    /// should return it from the same instance) and must not change after
    /// <see cref="Initialize"/>.
    /// </summary>
    double FixedDeltaTime { get; }

    /// <summary>
    /// Called once before the first tick. Window, GL context, and input are
    /// available through <paramref name="context"/> when running windowed;
    /// under <see cref="HeadlessLoop"/> the context reports
    /// <c>IsHeadless == true</c> and provides no graphics or input.
    /// </summary>
    void Initialize(IPlatformContext context);

    /// <summary>
    /// Advances the simulation by exactly one fixed tick, including advancing
    /// the app's <c>SimClock</c> by exactly 1. No wall-clock reads, no
    /// rendering, no allocation-order nondeterminism (Invariant 6).
    /// </summary>
    void FixedTick();

    /// <summary>
    /// Once per rendered frame, before <see cref="Render"/>: input sampling
    /// and render-side state (debug fly camera, ImGui). Never called by the
    /// headless loop; must not mutate sim state.
    /// </summary>
    /// <param name="frameDeltaSeconds">Wall-clock seconds since the previous
    /// frame. For render-side smoothing only.</param>
    void FrameUpdate(double frameDeltaSeconds);

    /// <summary>
    /// Draws one frame.
    /// </summary>
    /// <param name="alpha">Interpolation factor in [0, 1): how far wall-clock
    /// time has progressed from the most recent completed tick toward the next
    /// one. Renderable state should be evaluated at
    /// <c>lerp(previousTickState, currentTickState, alpha)</c>; a Phase 0 app
    /// with nothing tick-animated may ignore it.</param>
    void Render(double alpha);

    /// <summary>Called once on exit, after the final frame; release GL and
    /// other resources here.</summary>
    void Shutdown();
}
