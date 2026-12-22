using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// Orbit lines: analytically smoothed screen-space quads, drawn with constant display brightness.
public sealed partial class SceneRenderer
{
    private const float LineHalfWidth = 1.75f;
    private readonly List<(int Start, int Count, Vector4 Color)> _lines = [];
    private readonly List<float> _segments = [];
    private float[] _segmentScratch = new float[3 * 1024];
    private ShaderProgram _line = null!;
    private uint _lineVao, _lineBuffer;
    private int _lineCapacity;

    private void CreateLineResources()
    {
        _line = ShaderProgram.Graphics(_gl, "line.vert", "line.frag"); _gl.CreateVertexArrays(1, out _lineVao); _gl.CreateBuffers(1, out _lineBuffer);
        _gl.VertexArrayVertexBuffer(_lineVao, 0, _lineBuffer, 0, LineSegmentPacker.FloatsPerSegment * sizeof(float)); _gl.VertexArrayBindingDivisor(_lineVao, 0, 1);
        for (uint a = 0; a < 2; a++) { _gl.EnableVertexArrayAttrib(_lineVao, a); _gl.VertexArrayAttribFormat(_lineVao, a, 3, VertexAttribType.Float, false, a * 3 * sizeof(float)); _gl.VertexArrayAttribBinding(_lineVao, a, 0); }
    }
    private void ClearLines() { _lines.Clear(); _segments.Clear(); }

    public void DrawLine(ReadOnlySpan<Vec3d> points, Vector4 color, bool closed = false)
    {
        if (points.Length < 2) return;
        int count = LineSegmentPacker.Pack(points, _view.Camera.WorldPosition, closed, ref _segmentScratch); if (count == 0) return;
        _lines.Add((_segments.Count / LineSegmentPacker.FloatsPerSegment, count, color)); _segments.AddRange(_segmentScratch.AsSpan(0, count * LineSegmentPacker.FloatsPerSegment));
    }

    private unsafe void RenderLines()
    {
        if (_lines.Count == 0) return;
        if (_lineCapacity < _segments.Count) { _lineCapacity = _segments.Count * 2; _gl.NamedBufferData(_lineBuffer, (nuint)(_lineCapacity * sizeof(float)), null, GLEnum.DynamicDraw); }
        fixed (float* p = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_segments)) _gl.NamedBufferSubData(_lineBuffer, 0, (nuint)(_segments.Count * sizeof(float)), p);
        BlendState(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha); _exposure.Bind(0); _line.Set("uHalfWidth", LineHalfWidth * _scene.Height / Height); _line.Use(); _gl.BindVertexArray(_lineVao);
        foreach (var (start, count, color) in _lines) { _line.Set("uColor", color); _gl.DrawArraysInstancedBaseInstance(PrimitiveType.TriangleStrip, 0, 4, (uint)count, (uint)start); _drawCalls++; }
        ResetState();
    }
    private void DisposeLines() { _line.Dispose(); _gl.DeleteVertexArray(_lineVao); _gl.DeleteBuffer(_lineBuffer); }
}
