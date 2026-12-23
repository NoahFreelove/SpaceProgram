using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>A cloud of debris on its way around a planet.</summary>
/// <param name="Angle">Around the ring's normal from its reference direction, radians.</param>
/// <param name="Radius">Metres from the planet's centre.</param>
/// <param name="AngleSpread">Standard deviation along the orbit, radians. Beyond about one and a half it is simply a full circle.</param>
/// <param name="RadiusSpread">Standard deviation across it, metres.</param>
public readonly record struct RubbleCloud(float Angle, float Radius, float AngleSpread, float RadiusSpread, float Weight = 1);

/// <summary>Debris in orbit, seen as a ring.</summary>
/// <param name="Id">Tells rings apart from frame to frame.</param>
/// <param name="Body">Name of the planet as submitted; it also receives the ring's shadow.</param>
/// <param name="Normal">Unit normal of the plane the debris orbits in, along its angular momentum.</param>
/// <param name="Reference">Unit vector in that plane where angles start.</param>
/// <param name="Thickness">Standard deviation of the height above the plane, metres.</param>
/// <param name="Opacity">Mean optical depth looking straight through; 0.7 hides most of what is behind.</param>
/// <param name="Settled">0 for fresh rubble, 1 for a ring with fine structure like an old one.</param>
public readonly record struct RubbleRing(int Id, string Body, Vec3d Normal, Vec3d Reference, double Inner, double Outer, double Thickness,
    float Opacity, float Settled, Vector3 Color);

/// <summary>Decides when the map of a ring is drawn again.</summary>
internal struct MapPace
{
    private object? _source; private long _stamp; private int _wait;
    /// <param name="frames">Least number of frames from one drawing to the next.</param>
    internal bool Due(object source, long stamp, int frames)
    {
        // Under time warp the pieces never stand still; the map then follows them every few frames.
        if (_wait > 0) _wait--; if (ReferenceEquals(source, _source) && (_stamp == stamp || _wait > 0)) return false;
        _source = source; _stamp = stamp; _wait = frames; return true;
    }
}

// Debris rings: orbiting clouds are splatted into a map of angle and radius, which the ring, its shadow and its planet all read.
public sealed partial class SceneRenderer
{
    private sealed class RubbleState : IDisposable
    {
        internal required RubbleRing Ring; internal required GpuTexture Map, Fine; internal uint Target; internal int Idle;
        internal MapPace Pace; internal int Angles; internal bool Wanted; internal required GL Gl;
        public void Dispose() { Gl.DeleteFramebuffer(Target); Map.Dispose(); Fine.Dispose(); }
    }
    private readonly Dictionary<int, RubbleState> _rubble = [];
    private readonly List<int> _rubbleGone = [];
    private ShaderProgram? _rubbleRing, _rubbleMap;
    private uint _rubbleVao, _rubbleBuffer;
    private float[] _rubbleScratch = [];

    /// <summary>Adds a debris ring for this frame.</summary>
    /// <param name="source">What <paramref name="clouds"/> are taken from. The same ring of another flight is another source.</param>
    /// <param name="stamp">Changes whenever <paramref name="clouds"/> do; the map is only redrawn then.</param>
    public unsafe void DrawRubble(in RubbleRing ring, ReadOnlySpan<RubbleCloud> clouds, object source, long stamp)
    {
        CreateRubble();
        if (_rubble.TryGetValue(ring.Id, out var state) && state.Angles != _budget.MapAngles) { state.Dispose(); _rubble.Remove(ring.Id); state = null; }
        if (state is null)
        {
            var map = new GpuTexture(_gl, TextureTarget.Texture2D, SizedInternalFormat.R16f, _budget.MapAngles, _budget.MapRadii, levels: 6, repeat: true);
            _gl.TextureParameter(map.Handle, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
            var fine = new GpuTexture(_gl, TextureTarget.Texture2D, SizedInternalFormat.Rgb16f, 2048, 1,
                levels: 8).Upload(BuildRingProfile((ulong)ring.Id * 7919 + 17, 2048));
            fine.GenerateMipmaps();
            _gl.CreateFramebuffers(1, out uint target); _gl.NamedFramebufferTexture(target, FramebufferAttachment.ColorAttachment0, map.Handle, 0);
            _rubble[ring.Id] = state = new() { Ring = ring, Map = map, Fine = fine, Target = target, Gl = _gl, Angles = _budget.MapAngles };
        }
        state.Ring = ring; state.Idle = 0; state.Wanted = true; if (clouds.Length == 0 || !state.Pace.Due(source, stamp, _budget.MapFrames)) return;

        const int floats = 5; int stride = (clouds.Length + _budget.MapClouds - 1) / _budget.MapClouds, taken = (clouds.Length + stride - 1) / stride, count = taken * 2; if (_rubbleScratch.Length < count * floats) _rubbleScratch = new float[count * floats];
        // Weights are set so that the map averages one over the ring, whatever the number of clouds.
        double span = ring.Outer - ring.Inner, sum = 0; for (int i = 0; i < taken; i++) sum += clouds[i * stride].Weight;
        double area = (ring.Outer * ring.Outer - ring.Inner * ring.Inner) / 2;
        for (int i = 0; i < taken; i++)
        {
            var c = clouds[i * stride]; float weight = (float)(c.Weight / sum * area / (Math.Max(ring.Inner, c.Radius) * span));
            for (int k = 0; k < 2; k++)
            {
                int at = (i * 2 + k) * floats; _rubbleScratch[at] = (float)(c.Angle / (2 * Math.PI));
                _rubbleScratch[at + 1] = (float)((c.Radius - ring.Inner) / span);
                _rubbleScratch[at + 2] = (float)(c.AngleSpread / (2 * Math.PI)); _rubbleScratch[at + 3] = (float)(c.RadiusSpread / span);
                _rubbleScratch[at + 4] = weight;
            }
        }
        _timers.Begin("ring map");
        fixed (float* p = _rubbleScratch) _gl.NamedBufferData(_rubbleBuffer, (nuint)(count * floats * sizeof(float)), p, GLEnum.StreamDraw);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, state.Target); _gl.Viewport(0, 0, (uint)_budget.MapAngles, (uint)_budget.MapRadii); _gl.ClearColor(0, 0, 0, 0);
        _gl.ColorMask(true, true, true, true); _gl.Clear(ClearBufferMask.ColorBufferBit);
        _gl.Disable(EnableCap.DepthTest); _gl.Disable(EnableCap.CullFace); _gl.Enable(EnableCap.Blend); _gl.BlendFunc(BlendingFactor.One, BlendingFactor.One);
        _rubbleMap!.Use(); _gl.BindVertexArray(_rubbleVao); NextPiece(); _gl.DrawArraysInstanced(PrimitiveType.TriangleStrip, 0, 4, (uint)count);
        state.Map.GenerateMipmaps(); _timers.End(); _scene.Bind(); ResetState();
    }

    private void CreateRubble()
    {
        _rubbleRing ??= ShaderProgram.Fullscreen(_gl, "rubble.frag", _limits); if (_rubbleMap is not null) return;
        _rubbleMap = ShaderProgram.Graphics(_gl, "rubblemap.vert", "rubblemap.frag");
        _gl.CreateBuffers(1, out _rubbleBuffer); _gl.CreateVertexArrays(1, out _rubbleVao);
        _gl.VertexArrayVertexBuffer(_rubbleVao, 0, _rubbleBuffer, 0, 5 * sizeof(float)); _gl.VertexArrayBindingDivisor(_rubbleVao, 0, 1);
        for (uint a = 0; a < 2; a++) { _gl.EnableVertexArrayAttrib(_rubbleVao, a);
            _gl.VertexArrayAttribFormat(_rubbleVao, a, a == 0 ? 4 : 1, VertexAttribType.Float, false, a * 4 * sizeof(float));
            _gl.VertexArrayAttribBinding(_rubbleVao, a, 0); }
    }

    private RubbleState? RubbleOf(string body) { foreach (var state in _rubble.Values) if (state.Wanted && state.Ring.Body == body) return state; return null; }

    private void DescribeRubble(string body, ref BodyBlock block)
    {
        if (_rubble.Count == 0 || RubbleOf(body)?.Ring is not { } ring) return;
        block.Belt = new((float)(ring.Inner / 1000), (float)(ring.Outer / 1000), ring.Opacity, 1);
        block.BeltAxis = new(CameraRelative.ToRenderDirection(ring.Normal), ring.Settled);
        block.BeltSide = new(CameraRelative.ToRenderDirection(ring.Reference), (float)(ring.Thickness / 1000));
    }
    private void BindRubble(string? body) { var state = body is null || _rubble.Count == 0 ? null : RubbleOf(body);
        (state?.Map ?? _blackTable).Bind(19); (state?.Fine ?? _blackTable).Bind(20); }

    /// <summary>One half of the ring around a body: what lies beyond its centre goes before its air, the rest after.</summary>
    private void DrawRubbleRing(BodyFrame body, int half)
    {
        if (_rubble.Count == 0 || RubbleOf(body.Instance.Name) is not { } state) return;
        double span = state.Ring.Outer / Math.Max(1, body.Distance) / _frame.Quality.W; if (span < 1) return;
        double reach = state.Ring.Outer + 3 * state.Ring.Thickness; if (!ScissorSphere(body.Instance.Position, reach)) return;
        // From inside it fills the view, but there it is only fog and nobody misses the detail.
        Vec3d eye = _view.Camera.WorldPosition - body.Instance.Position; bool inside = Math.Abs(Vec3d.Dot(eye, state.Ring.Normal)) < 4 * state.Ring.Thickness
            && eye.Length > state.Ring.Inner && eye.Length < state.Ring.Outer; int scale = inside ? Math.Max(2, _budget.RingScale) : _budget.RingScale;
        _timers.Begin(half < 0 ? "ring beyond" : "ring before"); CopyDepthOnce(); BindBody(body); var reduced = scale > 1 ? Reduced(scale) : null;
        if (reduced is null) { BlendState(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha); _gl.Disable(EnableCap.DepthTest); }
        ScissorSphere(body.Instance.Position, reach, scale); _gl.BindTextureUnit(1, _fxDepth); _groundNoise.Bind(2);
        _rubbleRing!.Set("uScale", scale); _rubbleRing.Set("uHalf", (float)half); _rubbleRing.Set("uTint", state.Ring.Color); DrawInBox(_rubbleRing, reduced ?? _scene, _budget.RingReads);
        if (reduced is not null) { ScissorSphere(body.Instance.Position, reach); Enlarge(reduced, scale, null, 0); }
        _gl.Enable(EnableCap.DepthTest);
    }

    /// <summary>Frees rings nobody has asked for in a while. Runs after the frame is drawn.</summary>
    private void RetireRubble()
    {
        foreach (var (id, state) in _rubble) { if (!state.Wanted && ++state.Idle > 300) _rubbleGone.Add(id); state.Wanted = false; }
        foreach (int id in _rubbleGone) { _rubble[id].Dispose(); _rubble.Remove(id); } _rubbleGone.Clear();
    }

    private void DisposeRubblePrograms() { _rubbleRing?.Dispose(); _rubbleRing = null; }
    private void DisposeRubble() { foreach (var s in _rubble.Values) s.Dispose(); _rubbleRing?.Dispose(); _rubbleMap?.Dispose();
        _gl.DeleteBuffer(_rubbleBuffer); _gl.DeleteVertexArray(_rubbleVao); }
}
