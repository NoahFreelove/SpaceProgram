using System;
using Silk.NET.OpenGL;

namespace Engine.Rendering;

/// <summary>
/// A mesh uploaded to the GPU (VAO + interleaved vertex buffer + index
/// buffer). Created only by <see cref="ForwardRenderer.CreateMesh"/>; the
/// constructor is internal so no GL object can exist outside the renderer's
/// ownership.
/// </summary>
/// <remarks>
/// Dispose outside of a BeginFrame/EndFrame pair only. Meshes are expected
/// to live for the whole demo (a handful of spheres, one cube) — per-frame
/// mesh churn is not a supported pattern in this engine.
/// </remarks>
public sealed class Mesh : IDisposable
{
    private const uint Stride = 8 * sizeof(float);   // position 3 + normal 3 + uv 2

    private readonly GL _gl;
    private uint _vao;
    private uint _vbo;
    private uint _ebo;
    private bool _disposed;

    /// <summary>Number of indices drawn (triangles × 3).</summary>
    public int IndexCount { get; }

    internal unsafe Mesh(GL gl, MeshData data)
    {
        data.Validate();
        _gl = gl;
        IndexCount = data.Indices.Length;

        var interleaved = new float[data.VertexCount * 8];
        for (int i = 0; i < data.VertexCount; i++)
        {
            int o = i * 8;
            interleaved[o + 0] = data.Positions[i].X;
            interleaved[o + 1] = data.Positions[i].Y;
            interleaved[o + 2] = data.Positions[i].Z;
            interleaved[o + 3] = data.Normals[i].X;
            interleaved[o + 4] = data.Normals[i].Y;
            interleaved[o + 5] = data.Normals[i].Z;
            interleaved[o + 6] = data.Uvs[i].X;
            interleaved[o + 7] = data.Uvs[i].Y;
        }

        _vao = gl.GenVertexArray();
        gl.BindVertexArray(_vao);

        _vbo = gl.GenBuffer();
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        gl.BufferData<float>(BufferTargetARB.ArrayBuffer, interleaved, BufferUsageARB.StaticDraw);

        _ebo = gl.GenBuffer();
        gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _ebo);
        gl.BufferData<uint>(BufferTargetARB.ElementArrayBuffer, data.Indices, BufferUsageARB.StaticDraw);

        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, Stride, (void*)0);
        gl.EnableVertexAttribArray(1);
        gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, Stride, (void*)(3 * sizeof(float)));
        gl.EnableVertexAttribArray(2);
        gl.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, Stride, (void*)(6 * sizeof(float)));

        gl.BindVertexArray(0);
    }

    internal void Bind() => _gl.BindVertexArray(_vao);

    /// <summary>Releases the GL buffers. Idempotent.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _gl.DeleteVertexArray(_vao);
        _gl.DeleteBuffer(_vbo);
        _gl.DeleteBuffer(_ebo);
        _vao = _vbo = _ebo = 0;
    }
}
