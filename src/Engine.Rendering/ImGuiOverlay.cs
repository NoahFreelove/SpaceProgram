using System;
using Silk.NET.Input;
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
/// Per-frame protocol, all from inside the platform loop's Render callback:
/// <see cref="BeginFrame"/>, then any <c>ImGuiNET.ImGui.*</c> calls,
/// then <see cref="Render"/> last so the overlay draws on top.
/// </remarks>
public sealed class ImGuiOverlay : IDisposable
{
    private readonly ImGuiController _controller;

    public ImGuiOverlay(GL gl, IView view, IInputContext input)
    {
        ArgumentNullException.ThrowIfNull(gl);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(input);
        _controller = new ImGuiController(gl, view, input);
    }

    /// <summary>Starts an ImGui frame. <paramref name="frameDeltaSeconds"/> is
    /// the wall-clock frame delta (drives ImGui animations and input repeat).</summary>
    public void BeginFrame(double frameDeltaSeconds) =>
        _controller.Update((float)frameDeltaSeconds);

    /// <summary>Draws the ImGui frame. Call last in the render pass.</summary>
    public void Render() => _controller.Render();

    public void Dispose() => _controller.Dispose();
}
