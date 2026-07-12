// Phase 1 API proposal — signatures only, lives outside all csproj globs so
// main stays green. Moves into src/Engine.Rendering with implementations
// after architect approval (workflow contract: interface first).

using System;
using Silk.NET.OpenGL;

namespace Engine.Rendering;

/// <summary>Procedural starfield skybox configuration. Same seed → same sky,
/// every run, every machine (Invariant 6 discipline applied to art).</summary>
/// <param name="Seed">Deterministic star placement seed.</param>
/// <param name="StarCount">Number of stars, default 4096.</param>
public readonly record struct StarfieldOptions(int Seed, int StarCount = 4096);

/// <summary>Per-frame counters, reset at <see cref="ForwardRenderer.BeginFrame"/>;
/// for the debug overlay.</summary>
public readonly record struct RendererStats(int DrawCalls, int Triangles);

/// <summary>
/// The engine's one renderer: forward, two fixed shaders (unlit, Lambert),
/// single sun light, reversed-Z FP32 depth with infinite far plane
/// (Invariant 4). Deliberately a concrete class — this engine has exactly
/// one renderer, so an IRenderer abstraction would be architecture for its
/// own sake (contract: out of scope, permanently).
/// </summary>
/// <remarks>
/// <para>
/// Frame protocol: <see cref="BeginFrame"/> → <see cref="Draw"/> × N →
/// <see cref="EndFrame"/> → (caller draws the ImGui overlay) → present.
/// Draw order between opaque draws is irrelevant: depth testing resolves it.
/// </para>
/// <para>
/// DECISION POINT (flagged for architect review): rendering goes to an
/// internal offscreen framebuffer with a GL_DEPTH_COMPONENT32F attachment,
/// blitted to the window's default framebuffer in <see cref="EndFrame"/>.
/// Windowing systems only guarantee ~24-bit fixed-point default depth
/// buffers, so an FBO is the only way to actually honor Invariant 4's
/// "32-bit float depth". Cost: one fullscreen blit per frame.
/// </para>
/// <para>
/// All world→float conversion for draw positions and light directions
/// happens inside this class via <see cref="CameraRelative"/> and
/// <see cref="RenderMath"/> (Invariant 2). Callers hand over doubles and
/// never perform their own narrowing.
/// </para>
/// </remarks>
public sealed class ForwardRenderer : IDisposable
{
    /// <summary>Compiles shaders, creates the offscreen framebuffer at the
    /// given size, configures GL global state (reversed-Z clip control,
    /// GREATER depth func, CCW backface culling) once for the lifetime of
    /// the renderer.</summary>
    /// <param name="gl">The GL 4.6 core API object from the platform context.</param>
    /// <param name="framebufferWidth">Initial framebuffer width, pixels.</param>
    /// <param name="framebufferHeight">Initial framebuffer height, pixels.</param>
    public ForwardRenderer(GL gl, int framebufferWidth, int framebufferHeight);

    /// <summary>Recreates the offscreen framebuffer. Wire to the window's
    /// FramebufferResize event.</summary>
    public void Resize(int width, int height);

    /// <summary>Validates and uploads a mesh; the returned handle is owned by
    /// the caller and disposed outside frames.</summary>
    public Mesh CreateMesh(MeshData data);

    /// <summary>Enables the procedural starfield skybox (drawn at infinite
    /// depth behind everything). Call once at startup; call again to reseed.</summary>
    public void SetStarfield(in StarfieldOptions options);

    /// <summary>Starts a frame: clears color and reversed-Z depth (to 0),
    /// latches the camera and sun for every subsequent draw, resets
    /// <see cref="Stats"/>.</summary>
    public void BeginFrame(in FrameContext frame);

    /// <summary>Submits one mesh with the given material at the given
    /// world-space pose (doubles in, conversion inside — Invariant 2).</summary>
    public void Draw(Mesh mesh, in Material material, in WorldTransform transform);

    /// <summary>Draws the skybox, resolves the offscreen framebuffer to the
    /// default framebuffer, and leaves GL state ready for the ImGui overlay
    /// pass.</summary>
    public void EndFrame();

    /// <summary>Counters for the frame most recently begun.</summary>
    public RendererStats Stats { get; }

    /// <summary>Releases shaders, framebuffer, and skybox resources (not
    /// meshes — those are caller-owned).</summary>
    public void Dispose();
}
