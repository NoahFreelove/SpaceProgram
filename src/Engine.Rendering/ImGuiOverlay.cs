using System;
using System.Numerics;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.OpenGL;
using Silk.NET.OpenGL.Extensions.ImGui;
using Silk.NET.Windowing;

namespace Engine.Rendering;

/// <summary>
/// Thin wrapper around Silk.NET's Dear ImGui GL backend — the debug UI for
/// every demo (finalized as such in Phase 1). Rendering-side code, so float
/// is permitted here; nothing in this class touches world-space coordinates.
/// </summary>
/// <remarks>
/// <para>
/// Per-frame protocol, all from inside the platform loop's Render callback:
/// <see cref="BeginFrame"/>, then any <c>ImGuiNET.ImGui.*</c> calls,
/// then <see cref="Render"/> last so the overlay draws on top.
/// </para>
/// <para>
/// COORDINATE SPACES (UAT-2/UAT-3, 2026-07-12): ImGui works in WINDOW
/// units; the renderer (and <see cref="ForwardRenderer.TryProjectToScreen"/>)
/// works in FRAMEBUFFER pixels. On scaled displays these differ (a 1.5×
/// fractionally scaled desktop gives window 1600×900 with framebuffer
/// 2400×1350). Positions handed to ImGui draw lists must go through
/// <see cref="FramebufferToOverlay(Vector2)"/>. BeginFrame also overrides
/// <c>io.DisplayFramebufferScale</c> with the true float ratio: Silk's
/// controller computes it with integer division, which collapses 1.5× to 1
/// and mis-scissors every draw command (all overlay content above a Y
/// coordinate vanished on the measured UAT display).
/// </para>
/// </remarks>
public sealed class ImGuiOverlay : IDisposable
{
    private readonly ImGuiController _controller;
    private readonly IView _view;

    public ImGuiOverlay(GL gl, IView view, IInputContext input)
    {
        ArgumentNullException.ThrowIfNull(gl);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(input);
        _view = view;
        _controller = new ImGuiController(gl, view, input);
    }

    /// <summary>Starts an ImGui frame. <paramref name="frameDeltaSeconds"/> is
    /// the wall-clock frame delta (drives ImGui animations and input repeat).</summary>
    public void BeginFrame(double frameDeltaSeconds)
    {
        _controller.Update((float)frameDeltaSeconds);
        // The controller just set io.DisplayFramebufferScale via integer
        // division; re-set it with the real ratio before anything renders.
        // MakeCurrent first: Update restores whatever context was current
        // on entry, so don't assume it left its own.
        _controller.MakeCurrent();
        ImGui.GetIO().DisplayFramebufferScale =
            ComputeDisplayFramebufferScale(_view.FramebufferSize, _view.Size);
    }

    /// <summary>Draws the ImGui frame. Call last in the render pass.</summary>
    public void Render() => _controller.Render();

    /// <summary>
    /// Maps framebuffer pixels (e.g. from
    /// <see cref="ForwardRenderer.TryProjectToScreen"/>) into this overlay's
    /// ImGui coordinate space (window units) for draw-list placement.
    /// </summary>
    public Vector2 FramebufferToOverlay(Vector2 framebufferPixels) =>
        FramebufferToOverlay(framebufferPixels, _view.FramebufferSize, _view.Size);

    /// <summary>Pure form of <see cref="FramebufferToOverlay(Vector2)"/> for
    /// tests: divides by <see cref="ComputeDisplayFramebufferScale"/>.</summary>
    public static Vector2 FramebufferToOverlay(
        Vector2 framebufferPixels, Vector2D<int> framebufferSize, Vector2D<int> windowSize)
    {
        Vector2 scale = ComputeDisplayFramebufferScale(framebufferSize, windowSize);
        return new Vector2(framebufferPixels.X / scale.X, framebufferPixels.Y / scale.Y);
    }

    /// <summary>Framebuffer-pixels-per-window-unit, as floats — 1.5 on a
    /// 150%-scaled display. Falls back to 1 per axis for degenerate
    /// (minimized/zero) sizes rather than dividing by zero.</summary>
    public static Vector2 ComputeDisplayFramebufferScale(
        Vector2D<int> framebufferSize, Vector2D<int> windowSize) =>
        new(windowSize.X > 0 && framebufferSize.X > 0 ? (float)framebufferSize.X / windowSize.X : 1f,
            windowSize.Y > 0 && framebufferSize.Y > 0 ? (float)framebufferSize.Y / windowSize.Y : 1f);

    public void Dispose() => _controller.Dispose();
}
