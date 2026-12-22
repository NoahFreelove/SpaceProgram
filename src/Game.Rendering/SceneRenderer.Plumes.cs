using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>Propellant-dependent look of an exhaust plume. Colours are linear HDR radiance per nozzle radius of gas.</summary>
/// <param name="Core">Hot inner flame.</param>
/// <param name="Edge">Cooler mixing layer.</param>
public readonly record struct PlumeStyle(Vector3 Core, Vector3 Edge)
{
    /// <summary>Visible length at sea level in nozzle radii.</summary>
    public float Length { get; init; } = 22;
    /// <summary>Strength of the shock diamonds.</summary>
    public float Diamonds { get; init; } = 1;
    /// <summary>Opacity of the exhaust itself; soot and alumina hide what is behind them.</summary>
    public float Soot { get; init; } = .2f;
    /// <summary>Turbulent breakup of the outer edge.</summary>
    public float Turbulence { get; init; } = 1;
    /// <summary>0..1 overshoot just after ignition.</summary>
    public float Ignition { get; init; }
    /// <summary>Metres from the nozzle to a surface that deflects the flow; 0 when unobstructed.</summary>
    public float Floor { get; init; }

    /// <summary>Kerosene and oxygen: sooty orange.</summary>
    public static readonly PlumeStyle Kerolox = new(new(11f, 5.4f, 1.9f), new(2.3f, .62f, .10f)) { Length = 40, Diamonds = 1.25f, Soot = .26f };
    /// <summary>Hydrogen and oxygen: nearly transparent blue with sharp diamonds.</summary>
    public static readonly PlumeStyle Hydrolox = new(new(1.0f, 1.6f, 3.2f), new(.12f, .20f, .66f)) { Length = 24, Diamonds = 1.7f, Soot = .02f, Turbulence = .6f };
    /// <summary>Aluminised solid propellant: opaque yellow-white.</summary>
    public static readonly PlumeStyle Solid = new(new(17f, 11f, 5f), new(4.2f, 1.9f, .55f)) { Length = 46, Diamonds = .15f, Soot = .85f, Turbulence = 1.5f };
    /// <summary>Cold or monopropellant thrusters.</summary>
    public static readonly PlumeStyle ColdGas = new(new(.55f, .62f, .72f), new(.2f, .24f, .3f)) { Length = 14, Diamonds = .2f, Soot = .1f, Turbulence = .5f };
}

// Exhaust, re-entry plasma and vapour cones: one raymarched volume per instance. A few small ones are marched pixel by
// pixel; once they would fill much of the picture all of them are marched at half size and laid over it by plumeblend.frag.
public sealed partial class SceneRenderer
{
    public const int MaxPlumes = 96;
    /// <summary>Texture reads one step costs, its arithmetic counted in reads, and most reads of a pixel when laying the result over the picture.</summary>
    private const int PlumeStepReads = 6, PlumeBlendReads = 21, PlumeDepthReads = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct PlumeData { public Vector4 Center, Axis, Core, Edge, Shape, Extra, Hull; }

    private readonly List<(PlumeInstance Plume, PlumeStyle Style, int Mode, float Length)> _exhaust = [];
    private readonly PlumeData[] _plumeData = new PlumeData[MaxPlumes];
    private readonly float[] _plumeDepth = new float[MaxPlumes];
    private readonly (int Left, int Low, int Width, int Height)[] _plumeBox = new (int, int, int, int)[MaxPlumes];
    private ShaderProgram? _plumeWhole, _plumeHalf, _plumeRange, _plumeBlend;
    private RenderTarget? _plumeLight, _plumeSolid;
    private RenderQuality? _plumesFor;
    private uint _plumeVao, _plumeVbo;

    /// <summary>Exhaust with an explicit propellant look.</summary>
    public void DrawPlume(in PlumeInstance plume, in PlumeStyle style) => _exhaust.Add((plume, style, 0, 0));

    /// <summary>Shock-heated air around a blunt body.</summary>
    /// <param name="nose">World position of the windward end of the craft.</param>
    /// <param name="flow">Unit direction of the air relative to the craft.</param>
    /// <param name="radius">Radius of the windward face, metres.</param>
    /// <param name="length">Length of the craft along the flow, metres.</param>
    public void DrawPlasma(in Vec3d nose, in Vec3d flow, float radius, float length, float intensity, Vector3 core, Vector3 edge, int seed) =>
        _exhaust.Add((new(nose, flow, radius, intensity, 0, default, seed), new(core, edge), 1, length / radius));

    /// <summary>Transonic condensation: a skirt of cloud standing on the widest part of the craft.</summary>
    /// <param name="brightness">Sunlight reaching the cloud; it does not glow.</param>
    public void DrawVapourCone(in Vec3d centre, in Vec3d flow, float radius, float density, Vector3 brightness, int seed) =>
        _exhaust.Add((new(centre, flow, radius, density, 0, default, seed), new(brightness, brightness), 2, 4));

    private unsafe void InitPlumes()
    {
        _gl.CreateVertexArrays(1, out _plumeVao); _gl.CreateBuffers(1, out _plumeVbo);
        _gl.NamedBufferStorage(_plumeVbo, (nuint)(MaxPlumes * sizeof(PlumeData)), null, BufferStorageMask.DynamicStorageBit);
        _gl.VertexArrayVertexBuffer(_plumeVao, 0, _plumeVbo, 0, (uint)sizeof(PlumeData)); _gl.VertexArrayBindingDivisor(_plumeVao, 0, 1);
        for (uint i = 0; i < 7; i++)
        {
            _gl.EnableVertexArrayAttrib(_plumeVao, i); _gl.VertexArrayAttribFormat(_plumeVao, i, i == 6 ? 3 : 4, VertexAttribType.Float, false, i * 16);
            _gl.VertexArrayAttribBinding(_plumeVao, i, 0);
        }
        _plumeRange = ShaderProgram.Fullscreen(_gl, "plumedepth.frag"); _plumeBlend = ShaderProgram.Fullscreen(_gl, "plumeblend.frag"); FollowPlumeQuality();
    }

    /// <summary>The number of steps is part of the shader, so another quality needs another one.</summary>
    private void FollowPlumeQuality()
    {
        if (_plumesFor == _quality) return; _plumesFor = _quality; _plumeWhole?.Dispose(); _plumeHalf?.Dispose();
        string steps = $"PLUME_STEPS {Settings.PlumeSteps}";
        _plumeWhole = ShaderProgram.Graphics(_gl, "plume.vert", "plume.frag", steps, "SCALE 1");
        _plumeHalf = ShaderProgram.Graphics(_gl, "plume.vert", "plume.frag", steps, "SCALE 2");
    }
    private void DisposePlumes()
    {
        foreach (var p in new[] { _plumeWhole, _plumeHalf, _plumeRange, _plumeBlend }) p?.Dispose(); _plumeLight?.Dispose(); _plumeSolid?.Dispose();
        _gl.DeleteVertexArray(_plumeVao); _gl.DeleteBuffer(_plumeVbo);
    }

    /// <summary>How far down a plume still gives off light worth marching through, in nozzle radii. Thin gas spreads so fast that it is dark long before it ends.</summary>
    /// <param name="burning">Length of the flame at this throttle, in nozzle radii.</param><param name="open">0 in thick air to 1 in vacuum.</param>
    internal static float PlumeReach(float burning, float open, float brightness)
    {
        float most = burning * (1.5f + 2.6f * open); if (open <= 0) return most;
        for (float z = burning; z < most; z += burning * .05f)
        {
            float wide = PlumeWidth(z, open), thin = 1 - open + open * 1.25f / MathF.Pow(wide, 1.75f);
            if (brightness * wide * thin * MathF.Exp(-z / (burning * (.42f - .12f * open))) < .004f) return z;
        }
        return most;
    }

    /// <summary>Radius the gas has spread to some way down, as in the shader.</summary>
    private static float PlumeWidth(float down, float open) => 1 + (.16f + 4.04f * open) * (1 - MathF.Exp(-down / (3.2f - .8f * open))) + down * (.05f + .43f * open);

    /// <summary>Puts what was submitted into the form the shader reads, farthest first. Returns how many can be seen and the depth of the nearest.</summary>
    private int GatherPlumes(out float nearest)
    {
        foreach (var plume in _plumes) _exhaust.Add((plume, PlumeStyle.Kerolox, 0, 0));
        int count = 0; nearest = float.MaxValue; var camera = _view.Camera;
        Vector3 forward = CameraRelative.ToRenderDirection(camera.WorldOrientation.Rotate(-Vec3d.UnitZ));
        foreach (ref readonly var item in CollectionsMarshal.AsSpan(_exhaust))
        {
            var (p, s, mode, length) = item; if (count == MaxPlumes || p.Throttle <= 0 || p.NozzleRadius <= 0) continue;
            Vector3 centre = CameraRelative.ToRenderPosition(p.Position, camera.WorldPosition), axis = CameraRelative.ToRenderDirection(p.Direction);
            float open = p.Expansion * p.Expansion * (3 - 2 * p.Expansion);
            float whole = mode switch { 0 => PlumeReach(s.Length * (.3f + .7f * p.Throttle), open, Math.Max(s.Core.X, Math.Max(s.Core.Y, s.Core.Z)) * .5f), 1 => length * 1.5f + 11, _ => length }, reach = whole;
            // Cone around everything the density function in the shader can reach, in nozzle radii.
            var (wide, widening) = mode switch { 0 => (1.6f + 4.2f * open, .075f + .50f * open), 1 => (6.8f, 0f), _ => (5f, 0f) };
            float floor = mode == 0 && s.Floor > 0 && s.Floor / p.NozzleRadius < reach ? s.Floor / p.NozzleRadius : 0;
            if (floor > 0) reach = Math.Min(reach, floor + .5f);
            // Gas that meets the ground runs out sideways, so there a cylinder has to hold it.
            float far = Math.Max(wide + widening * reach, floor > 0 ? 3.7f * PlumeWidth(reach, open) : 0);
            if (Vector3.Dot(centre, forward) < -(reach + far) * p.NozzleRadius) continue;
            float depth = Vector3.Dot(centre + axis * (Math.Min(reach, 6) * .5f * p.NozzleRadius), forward); nearest = Math.Min(nearest, depth);
            _plumeDepth[count] = -depth;
            _plumeData[count++] = new()
            {
                Center = new(centre, p.NozzleRadius), Axis = new(axis, p.Throttle), Core = new(s.Core, p.Expansion), Edge = new(s.Edge, s.Soot), Shape = new(reach, far, mode + Math.Clamp(s.Ignition, 0, .99f), (p.Seed & 1023) / 1024f),
                Extra = new(s.Length, s.Diamonds, s.Turbulence, mode == 1 ? length : floor), Hull = new(wide, widening, whole, 0),
            };
        }
        _exhaust.Clear(); Array.Sort(_plumeDepth, _plumeData, 0, count); return count;
    }

    /// <summary>Part of the picture a plume can cover, and the depths between which its gas lies.</summary>
    private (int Left, int Low, int Width, int Height) BoxOf(in PlumeData plume, ref double nearest, ref double farthest)
    {
        Vector3 d = new(plume.Axis.X, plume.Axis.Y, plume.Axis.Z), centre = new(plume.Center.X, plume.Center.Y, plume.Center.Z), t = Vector3.Normalize(Vector3.Cross(d, Math.Abs(d.Y) < .9f ? Vector3.UnitY : Vector3.UnitX)), b = Vector3.Cross(d, t);
        float left = 1, right = -1, low = 1, high = -1, near = (float)_view.Camera.NearPlaneMeters; bool behind = false;
        for (int i = 0; i < 8; i++)
        {
            float z = (i & 4) != 0 ? plume.Shape.X : (int)plume.Shape.Z == 0 ? -1.2f : -2.5f, wide = (int)plume.Shape.Z == 0 && plume.Extra.W > 0 ? plume.Shape.Y : plume.Hull.X + plume.Hull.Y * z;
            var at = Vector4.Transform(centre + (t * ((i & 1) != 0 ? wide : -wide) + b * ((i & 2) != 0 ? wide : -wide) + d * z) * plume.Center.W, _viewProjection);
            nearest = Math.Min(nearest, at.W); farthest = Math.Max(farthest, at.W); if (at.W < near) { behind = true; continue; }
            left = Math.Min(left, at.X / at.W); right = Math.Max(right, at.X / at.W); low = Math.Min(low, at.Y / at.W); high = Math.Max(high, at.Y / at.W);
        }
        int w = _scene.Width, h = _scene.Height; if (behind) return (0, 0, w, h);
        int x0 = (int)(Math.Clamp(left * .5f + .5f, 0, 1) * w), y0 = (int)(Math.Clamp(low * .5f + .5f, 0, 1) * h), x1 = (int)MathF.Ceiling(Math.Clamp(right * .5f + .5f, 0, 1) * w), y1 = (int)MathF.Ceiling(Math.Clamp(high * .5f + .5f, 0, 1) * h);
        return (x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    private unsafe void RenderPlumes()
    {
        if (_exhaust.Count + _plumes.Count == 0) return; int count = GatherPlumes(out float front); if (count == 0) return;
        FollowPlumeQuality(); PrepareFx();
        double nearest = double.MaxValue, farthest = 0; long area = 0; int left = _scene.Width, low = _scene.Height, right = 0, high = 0;
        for (int i = 0; i < count; i++)
        {
            var box = _plumeBox[i] = BoxOf(_plumeData[i], ref nearest, ref farthest); area += (long)box.Width * box.Height;
            if (box.Width * box.Height == 0) continue;
            left = Math.Min(left, box.Left); low = Math.Min(low, box.Low); right = Math.Max(right, box.Left + box.Width);
            high = Math.Max(high, box.Low + box.Height);
        }
        if (area == 0) return;
        fixed (PlumeData* data = _plumeData) _gl.NamedBufferSubData(_plumeVbo, 0, (nuint)(count * sizeof(PlumeData)), data);
        _timers.Begin("sprites"); BeginFx(); DrawSpritesBehind(front); _timers.Begin("plumes");
        // The noise tiles every unit, so every rate used in the shader is a multiple of 1/512.
        float clock = (float)(_view.TimeSeconds % 512); int samples = Math.Max(2, Settings.Samples); bool half = area > Settings.PlumePixels;
        var program = half ? _plumeHalf! : _plumeWhole!; program.Set("uClock", clock);
        if (half)
        {
            int w = _scene.Width / 2 + 1, h = _scene.Height / 2 + 1;
            if (_plumeLight is null || _plumeLight.Width != w || _plumeLight.Height != h)
            { _plumeLight?.Dispose(); _plumeSolid?.Dispose(); _plumeLight = new(_gl, w, h, SizedInternalFormat.Rgba16f, second: SizedInternalFormat.Rgba16f); _plumeSolid = new(_gl, w, h, SizedInternalFormat.RG32f); }
            (int, int, int, int) reduced = (left / 2, low / 2, (right - left) / 2 + 2, (high - low) / 2 + 2); _gl.Disable(EnableCap.DepthTest);
            _gl.Disable(EnableCap.CullFace); _gl.Disable(EnableCap.Blend);
            double near = _view.Camera.NearPlaneMeters;
            _plumeRange!.Set("uGas", new Vector2((float)Math.Min(1, near / Math.Max(near, nearest)), (float)(near / Math.Max(near, farthest))));
            _plumeSolid!.Bind(); _gl.BindTextureUnit(0, _fxDepth); _box = reduced; DrawInBox(_plumeRange, _plumeSolid, PlumeDepthReads);
            _plumeLight.Bind(); var (x, y, across, up) = Within(reduced, w, h); _gl.Enable(EnableCap.ScissorTest); _gl.Scissor(x, y, (uint)across, (uint)up);
            _gl.ClearColor(0, 0, 0, 0); _gl.Clear(ClearBufferMask.ColorBufferBit); _gl.Disable(EnableCap.ScissorTest);
            _plumeSolid.Color!.Bind(2); MarchPlumes(program, _plumeLight, count, 2);
            _scene.BindColor(); _gl.Disable(EnableCap.CullFace); _plumeLight.Color!.Bind(0); _plumeLight.Second!.Bind(1); _plumeSolid.Color!.Bind(2);
            _scene.Depth!.Bind(3);
            _plumeBlend!.Set("uSamples", samples); _box = (left, low, right - left, high - low); DrawInBox(_plumeBlend, _scene, PlumeBlendReads);
        }
        else { _scene.BindColor(); _scene.Depth!.Bind(1); program.Set("uSamples", samples); MarchPlumes(program, _scene, count, 1); }
        _scene.Bind(); EndFx();
    }

    /// <summary>Draws the prepared plumes in order, as many at a time as the GPU may be given at once, and a large one in parts.</summary>
    private void MarchPlumes(ShaderProgram program, RenderTarget target, int count, int scale)
    {
        // Back faces and no depth test: the march clips itself, so the camera may sit inside the plume.
        _gl.Enable(EnableCap.CullFace); _gl.CullFace(TriangleFace.Front); _gl.Disable(EnableCap.DepthTest); _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        _gl.BindTextureUnit(0, _fxNoise); program.Use(); _gl.BindVertexArray(_plumeVao); int reads = Settings.PlumeSteps * PlumeStepReads;
        double most = (Careful ? CarefulReads : BriskReads) / (double)reads; Span<float> pixels = stackalloc float[count];
        for (int i = 0; i < count; i++) pixels[i] = (_plumeBox[i].Width / scale + 2f) * (_plumeBox[i].Height / scale + 2f);
        void Send(int first, int next) { NextPiece(); _gl.DrawArraysInstancedBaseInstance(PrimitiveType.Triangles, 0, 36, (uint)(next - first), (uint)first); _drawCalls++; }
        for (int first = 0; first < count;)
        {
            int next = Together(pixels, first, most); if (pixels[first] <= most) { Send(first, next); first = next; continue; }
            var (left, low, width, height) = _plumeBox[first]; (left, low, width, height) = (left / scale, low / scale, width / scale + 2, height / scale + 2);
            var (columns, rows) = Cut(width, height, reads, Careful); _gl.Enable(EnableCap.ScissorTest);
            for (int y = 0; y < rows; y++) for (int x = 0; x < columns; x++)
            {
                int x0 = width * x / columns, y0 = height * y / rows;
                _gl.Scissor(left + x0, low + y0, (uint)(width * (x + 1) / columns - x0), (uint)(height * (y + 1) / rows - y0)); Send(first, first + 1);
            }
            _gl.Disable(EnableCap.ScissorTest); first++;
        }
        _gl.CullFace(TriangleFace.Back); _gl.BindVertexArray(0);
    }
}
