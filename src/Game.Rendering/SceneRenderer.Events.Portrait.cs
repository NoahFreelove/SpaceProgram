using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// A black hole also shows worlds that stand outside the picture. Nothing has drawn those, so the most prominent one is
// painted by a second camera that looks straight at it from the same place, for the lens to bend.
public sealed partial class SceneRenderer
{
    private const double WidestPortrait = .9, SmallestPortrait = 6;   // half angle in radians; pixels of radius below which a plain ball will do

    private BodyFrame? _sitter;
    private int _sitterFirst, _sitterCount;
    private FrameBlock _portraitFrame;
    private uint _portraitBuffer;
    private bool _painted;
    private RenderTarget? _portrait, _portraitClouds, _portraitSmooth;

    /// <summary>Picks who is painted this frame and lists its ground, also what lies outside the view.</summary>
    private void PlanPortrait()
    {
        _sitter = null; _painted = false; double most = SmallestPortrait; Vec3d eye = _view.Camera.WorldPosition;
        foreach (var hole in _darkMasses)
        {
            double distance = (hole.Position - eye).Length;
            foreach (var body in _order)
                if (body.AngularPixels > most && HalfAngle(body) < WidestPortrait && Bent(hole, distance, body) && !WhollyInView(body)) {
                    most = body.AngularPixels; _sitter = body; }
        }
        if (_sitter is null) return;
        var surface = _surfaces[_sitter.Instance.Name]; _sitterFirst = _commands.Count; _sitterCount = surface.Visible.Count + surface.Hidden.Count;
        foreach (var tile in surface.Visible) AddTile(_sitter, tile); foreach (var tile in surface.Hidden) AddTile(_sitter, tile);
    }

    private static double Outermost(BodyFrame body) => Math.Max(body.Resources.Tables?.Medium.TopRadius * 1000 ?? 0, body.Instance.Radius + body.Shape.Amplitude);
    private static double HalfAngle(BodyFrame body) => Math.Asin(Math.Min(1, Outermost(body) * 1.03 / Math.Max(1, body.Distance)));

    private bool WhollyInView(BodyFrame body)
    {
        var camera = _view.Camera; Vec3d p = camera.WorldOrientation.Conjugate().Rotate(body.Instance.Position - camera.WorldPosition);
        double up = Math.Tan(camera.VerticalFovRadians / 2), side = up * Width / Height, reach = Outermost(body);
        return (-p.Z * side - Math.Abs(p.X)) / Math.Sqrt(1 + side * side) > reach && (-p.Z * up - Math.Abs(p.Y)) / Math.Sqrt(1 + up * up) > reach;
    }

    private unsafe void PaintPortrait()
    {
        if (_sitter is not { } body || _painted) return;
        _painted = true; int size = PortraitSize(body.AngularPixels, _budget.Portrait); var camera = _view.Camera; double tan = Math.Tan(HalfAngle(body));
        if (_portrait?.Width != size)
        {
            DisposePortrait(); _gl.CreateBuffers(1, out _portraitBuffer);
            _gl.NamedBufferStorage(_portraitBuffer, (nuint)sizeof(FrameBlock), null, BufferStorageMask.DynamicStorageBit);
            _portrait = new(_gl, size, size, SizedInternalFormat.Rgba16f, SizedInternalFormat.DepthComponent32f);
            RenderTarget Clouds() => new(_gl, size, size, SizedInternalFormat.Rgba16f, second: SizedInternalFormat.R32f); _portraitClouds = Clouds(); _portraitSmooth = Clouds();
        }
        var facing = Turned(camera.WorldOrientation, (body.Instance.Position - camera.WorldPosition).Normalized());
        Vector3 Axis(Vec3d v, double scale) => CameraRelative.ToRenderDirection(facing.Rotate(v) * scale); ref var f = ref _portraitFrame; f = _frame;
        f.ViewProjection = RenderMath.BuildViewMatrix(facing) * RenderMath.BuildInfiniteReversedZProjection(2 * Math.Atan(tan), 1, camera.NearPlaneMeters);
        f.Viewport = new(size, size, 1f / size, 1f / size); f.Quality.W = (float)(2 * tan / size);
        f.Right = new(Axis(Vec3d.UnitX, tan), 0); f.Up = new(Axis(Vec3d.UnitY, tan), 0); f.Forward = new(Axis(-Vec3d.UnitZ, 1), f.Forward.W);
        fixed (FrameBlock* p = &f) _gl.NamedBufferSubData(_portraitBuffer, 0, (nuint)sizeof(FrameBlock), p);

        _timers.Begin("portrait"); _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 0, _portraitBuffer); ResetState(); _portrait!.Bind();
        _gl.ClearColor(0, 0, 0, 1); _gl.ClearDepth(0); _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        BeginSurfaces(); DrawSurface(body, _sitterFirst, _sitterCount, inBands: false); _gl.BindBuffer(BufferTargetARB.DrawIndirectBuffer, 0);
        if (body.Resources.Tables is not null && Has(LandscapeFeatures.Air)) DrawAir(body, _portrait);
        if (body.Look.Clouds is not null && Has(LandscapeFeatures.Clouds)) DrawClouds(body, _portraitClouds!, _portraitSmooth!, _portrait);
        _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 0, _frameBuffer); ResetState(); _scene.Bind();
    }

    /// <summary>Side of the picture of a body so many pixels in radius. A lens stretches what it shows to two or three times its size.</summary>
    internal static int PortraitSize(double pixels, int most) => (int)Math.Min(most, Math.Ceiling(Math.Max(1, pixels * 6) / 64) * 64);

    /// <summary>An orientation turned the short way until it looks along a direction.</summary>
    internal static QuatD Turned(in QuatD from, in Vec3d direction)
    {
        Vec3d forward = from.Rotate(-Vec3d.UnitZ), axis = Vec3d.Cross(forward, direction); double sine = axis.Length, cosine = Vec3d.Dot(forward, direction);
        axis = sine > 1e-9 ? axis / sine : from.Rotate(Vec3d.UnitY); return QuatD.FromAxisAngle(axis, Math.Atan2(sine, cosine)) * from;
    }

    private void BindPortrait(ShaderProgram lens, int number)
    {
        lens.Set("uSitter", number); (_portrait?.Color ?? _blackTable).Bind(21); if (number < 0) return;
        var f = _portraitFrame; float tan = f.Up.AsVector3().LengthSquared();   // of the half angle, squared: turns the axes into coordinates across the picture
        lens.Set("uPortraitRight", f.Right.AsVector3() / tan); lens.Set("uPortraitUp", f.Up.AsVector3() / tan); lens.Set("uPortraitForward", f.Forward.AsVector3());
    }

    private void DisposePortrait()
    {
        if (_portrait is null) return; _portrait.Dispose(); _portraitClouds!.Dispose(); _portraitSmooth!.Dispose(); _gl.DeleteBuffer(_portraitBuffer);
        _portrait = _portraitClouds = _portraitSmooth = null;
    }
}
