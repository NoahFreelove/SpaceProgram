using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>One bead of a smoke or meteor trail.</summary>
/// <param name="Radius">Metres.</param>
/// <param name="Depth">Optical depth through the middle; 1 hides most of what is behind.</param>
/// <param name="Kelvin">Of glowing gas; below 650 only sunlight shows it.</param>
/// <param name="Torn">0 for a clean new trail, 1 for one the wind has pulled to pieces.</param>
/// <param name="Along">Metres along the trail from any fixed start, so that its texture stays put.</param>
public readonly record struct TrailPoint(Vec3d Position, float Radius, float Depth, float Kelvin, float Torn, double Along);

// Trails hundreds of kilometres long, lit by the sun where it still shines and hidden by clouds in front.
public sealed partial class SceneRenderer
{
    private const int MaxTrailPoints = 2048;
    [StructLayout(LayoutKind.Sequential)] private struct TrailVertex { internal Vector4 Place, Along, Look; }
    private readonly TrailVertex[] _trail = new TrailVertex[MaxTrailPoints * 2];
    private readonly List<(int First, int Count, Vector3 Tint, Vec3d At)> _trails = [];
    private int _trailCount;
    private ShaderProgram? _trailProgram;
    private uint _trailVao, _trailBuffer;

    /// <summary>Adds a trail through these points, in order.</summary>
    public void DrawTrail(ReadOnlySpan<TrailPoint> points, Vector3 tint)
    {
        if (points.Length < 2 || _trailCount + points.Length * 2 > _trail.Length) return;
        Vec3d eye = _view.Camera.WorldPosition; int first = _trailCount;
        for (int i = 0; i < points.Length; i++)
        {
            ref readonly var p = ref points[i];
            Vec3d along = points[Math.Min(i + 1, points.Length - 1)].Position - points[Math.Max(i - 1, 0)].Position; double length = along.Length;
            var made = new TrailVertex { Place = new(CameraRelative.ToRenderDirection((p.Position - eye) / 1000), p.Radius / 1000),
                Along = new(CameraRelative.ToRenderDirection(length > 0 ? along / length : Vec3d.UnitX), (float)(p.Along / 1000 % 4096)) };
            made.Look = new(p.Depth, p.Kelvin, -1, p.Torn); _trail[_trailCount++] = made; made.Look.Z = 1; _trail[_trailCount++] = made;
        }
        _trails.Add((first, points.Length * 2, tint, points[points.Length / 2].Position));
    }

    private unsafe void CreateTrails()
    {
        if (_trailProgram is not null) return;
        _trailProgram = ShaderProgram.Graphics(_gl, "trail.vert", "trail.frag", _limits); _gl.CreateBuffers(1, out _trailBuffer); _gl.CreateVertexArrays(1, out _trailVao);
        _gl.NamedBufferStorage(_trailBuffer, (nuint)(_trail.Length * sizeof(TrailVertex)), null, BufferStorageMask.DynamicStorageBit);
        _gl.VertexArrayVertexBuffer(_trailVao, 0, _trailBuffer, 0, (uint)sizeof(TrailVertex));
        for (uint a = 0; a < 3; a++) { _gl.EnableVertexArrayAttrib(_trailVao, a);
            _gl.VertexArrayAttribFormat(_trailVao, a, 4, VertexAttribType.Float, false, a * 16); _gl.VertexArrayAttribBinding(_trailVao, a, 0); }
    }

    private unsafe void RenderTrails()
    {
        if (_trails.Count == 0) return;
        CreateTrails(); _timers.Begin("trails"); CopyDepthOnce(); BlendState(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha); _gl.Disable(EnableCap.DepthTest);
        fixed (TrailVertex* p = _trail) _gl.NamedBufferSubData(_trailBuffer, 0, (nuint)(_trailCount * sizeof(TrailVertex)), p);
        foreach (var (first, count, tint, at) in _trails)
        {
            var body = BodyUnder(at); BindBody(body); _gl.BindTextureUnit(0, _fxDepth); BindVeil(body, _trailProgram!);
            _trailProgram!.Set("uTint", tint); _trailProgram.Set("uSunset", SunsetOf(body)); _trailProgram.Use(); _gl.BindVertexArray(_trailVao);
            NextPiece(); _gl.DrawArrays(PrimitiveType.TriangleStrip, first, (uint)count); _drawCalls++;
        }
        ResetState();
    }
    private void ClearTrails() { _trails.Clear(); _trailCount = 0; }
    private void DisposeTrails() { if (_trailProgram is null) return; _trailProgram.Dispose(); _trailProgram = null; _gl.DeleteBuffer(_trailBuffer); _gl.DeleteVertexArray(_trailVao); }
}
