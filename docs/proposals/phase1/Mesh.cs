// Phase 1 API proposal — signatures only, lives outside all csproj globs so
// main stays green. Moves into src/Engine.Rendering with implementations
// after architect approval (workflow contract: interface first).

using System;

namespace Engine.Rendering;

/// <summary>
/// A mesh uploaded to the GPU (VAO + vertex/index buffers). Created only by
/// <see cref="ForwardRenderer.CreateMesh"/>; the constructor is internal so
/// no GL object can exist outside the renderer's ownership.
/// </summary>
/// <remarks>
/// Dispose outside of a BeginFrame/EndFrame pair only. Meshes are expected
/// to live for the whole demo (a handful of spheres, one cube) — per-frame
/// mesh churn is not a supported pattern in this engine.
/// </remarks>
public sealed class Mesh : IDisposable
{
    /// <summary>Number of indices drawn (triangles × 3).</summary>
    public int IndexCount { get; }

    /// <summary>Releases the GL buffers. Idempotent.</summary>
    public void Dispose();
}
