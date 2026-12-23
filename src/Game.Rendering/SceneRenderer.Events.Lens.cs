using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// Black holes: a screen pass that looks up where each bent ray really came from.
public sealed partial class SceneRenderer
{
    private const int MaxLensed = 10, LensIdleFrames = 600;
    private ShaderProgram? _lens;
    private GpuTexture? _lensSky;
    private int _lensIdle;
    private readonly Vector4[] _lensedAt = new Vector4[MaxLensed], _lensedLook = new Vector4[MaxLensed], _lensedSun = new Vector4[MaxLensed];

    private void CreateLens() => _lens ??= ShaderProgram.Fullscreen(_gl, "lens.frag", _limits);
    private void DisposeLens() { _lens?.Dispose(); _lens = null; _lensSky?.Dispose(); _lensSky = null; }

    /// <summary>Stars and Milky Way as one cube map. A hundred megabytes at High, so it only exists while a hole does.</summary>
    private unsafe GpuTexture LensSky()
    {
        int size = _budget.LensSky; if (_lensSky is { } ready && ready.Width == size) return ready;
        _timers.Begin("lens sky"); _lensSky?.Dispose(); int levels = BitOperations.Log2((uint)size) + 1;
        var sky = _lensSky = new(_gl, TextureTarget.TextureCubeMap, SizedInternalFormat.R11fG11fB10f, size, size, levels: levels);
        _gl.TextureParameter(sky.Handle, TextureParameterName.TextureMaxAnisotropy, 8f);
        using var fill = ShaderProgram.Fullscreen(_gl, "lenssky.frag"); using var stars = ShaderProgram.Graphics(_gl, "lensstar.vert", "star.frag");
        // A reference pixel is 1/1080 of a sixty degree view; a texel at a face centre is 2/size.
        fill.Set("uGain", GalaxyGain); stars.Set("uGain", StarGain); stars.Set("uTexels", (float)(2 * Math.Tan(Math.PI / 6) / 1080 / (2.0 / size)));
        // Only ever drawn into: a driver may take a tenth of a second to turn an image written by a compute shader into a target.
        _gl.CreateFramebuffers(1, out uint target); _gl.Disable(EnableCap.DepthTest); _gl.Disable(EnableCap.CullFace); _skyNow.Galaxy.Bind(1);
        for (int face = 0; face < 6; face++)
        {
            _gl.NamedFramebufferTextureLayer(target, FramebufferAttachment.ColorAttachment0, sky.Handle, 0, face);
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, target); _gl.Viewport(0, 0, (uint)size, (uint)size);
            fill.Set("uFace", face); _gl.Disable(EnableCap.Blend); DrawFullscreen(fill, size, size, 2);
            stars.Set("uFace", face); stars.Use(); _gl.Enable(EnableCap.Blend); _gl.BlendFunc(BlendingFactor.One, BlendingFactor.One);
            _gl.BindVertexArray(_skyNow.Stars); for (int first = 0; first < _skyNow.Count; first += StarsAtOnce) { NextPiece(); _gl.DrawArrays(PrimitiveType.Points, first, (uint)Math.Min(StarsAtOnce, _skyNow.Count - first)); }
        }
        _gl.DeleteFramebuffer(target); NextPiece(); sky.GenerateMipmaps(); _timers.End(); _scene.Bind(); ResetState(); return sky;
    }

    /// <summary>Draws the holes further away than <paramref name="nearest"/> that have not been drawn yet.</summary>
    private void RenderDarkMasses(double nearest)
    {
        if (_darkMasses.Count == 0) { if (_lensSky is not null && nearest == 0 && ++_lensIdle > LensIdleFrames) { _lensSky.Dispose(); _lensSky = null; } return; }
        _lensIdle = 0; Vec3d eye = _view.Camera.WorldPosition;
        for (int i = 0; i < _darkMasses.Count; i++)
        {
            var hole = _darkMasses[i]; double distance = (hole.Position - eye).Length; if (distance <= nearest || hole.HorizonRadius <= 0) continue;
            _darkMasses.RemoveAt(i--); if (distance > hole.HorizonRadius * 1.001) RenderDarkMass(hole, distance);
        }
    }

    private void RenderDarkMass(in DarkMass hole, double distance)
    {
        double rs = hole.HorizonRadius, pixel = _frame.Quality.W; if (Lensing.EinsteinAngle(rs, distance) < pixel * .4 || _skyGlare * 900 > 9) return;
        // Beyond this angle light is bent by less than anybody could see, and the picture is left alone.
        double least = _budget.Detail == 0 ? .7 : .15, einsteinRing = Lensing.EinsteinAngle(rs, distance),
            touched = Math.Max(einsteinRing * einsteinRing / (pixel * least), Math.Max(einsteinRing * 1.6, 16 * rs / distance));
        bool all = touched > 1.2; if (!all && !ScissorSphere(hole.Position, distance * Math.Sin(touched))) return;
        CreateLens(); var sky = LensSky(); PaintPortrait(); _timers.Begin("lens"); CopyDepthOnce(); var behind = CopyColor();
        Vec3d eye = _view.Camera.WorldPosition, axis = (hole.Position - eye) / distance; var lens = _lens!;
        int count = 0, sitter = -1;
        foreach (var body in _bodies)
        {
            if (count == _budget.LensedBodies || !Bent(hole, distance, body)) continue; if (ReferenceEquals(body, _sitter)) sitter = count;
            Vec3d to = body.Instance.Position - eye; double radius = body.Instance.Radius;
            Vec3d toSun = body.Sun.Way; double size = radius, halo = 1.02;
            if (body.Resources.Tables is { } tables) halo = tables.Medium.TopRadius * 1000 / radius;
            var look = new Vector4(MeanColor(body.Look, 1e9) * (float)body.Sun.Strength, 0);
            if (body.IsStar) { var glow = Color(body.Look.Glow); look = new(glow / Math.Max(.01f, Math.Max(glow.X, Math.Max(glow.Y, glow.Z))) * SunDisc, 2); }
            else if (body.AsPoint) { size = body.Distance * pixel * 1.4; look = new(PointColor(body), 1); }
            _lensedAt[count] = new(CameraRelative.ToRenderDirection(to / rs), (float)(size / rs)); _lensedLook[count] = look;
            _lensedSun[count++] = new(CameraRelative.ToRenderDirection(toSun), (float)halo);
        }
        BindBody(_host); int scale = _budget.LensScale; var reduced = scale > 1 ? Reduced(scale) : null;
        if (reduced is null) BlendState(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        if (!all) ScissorSphere(hole.Position, distance * Math.Sin(touched), scale);
        behind.Color!.Bind(0); _gl.BindTextureUnit(1, _fxDepth); _groundNoise.Bind(2); sky.Bind(3);
        lens.Set("uHole", new Vector4(CameraRelative.ToRenderDirection(axis), (float)(distance / rs)));
        lens.Set("uGas", new Vector4(hole.Gas, hole.Warmth, (float)(hole.Phase % 1), .02f));
        lens.Set("uGasAxis", new Vector4(CameraRelative.ToRenderDirection(hole.GasAxis), (float)least));
        lens.Set("uGlare", _skyGlare > 1e-5 ? 1f : 0); lens.Set("uBehindCount", count); lens.Set("uMetres", (float)rs);
        lens.Set("uBehind", _lensedAt); lens.Set("uBehindLook", _lensedLook); lens.Set("uBehindSun", _lensedSun); BindPortrait(lens, sitter);
        float depth = (float)Math.Min(1, _frame.Forward.W / distance); DrawInBox(lens, reduced ?? _scene, _budget.LensReads, reduced is null ? depth : 0);
        if (reduced is not null)
        {
            if (!all) ScissorSphere(hole.Position, distance * Math.Sin(touched));
            Enlarge(reduced, scale, null, distance / 1000, depth);
        }
        ResetState();
    }

    /// <summary>Whether a hole visibly displaces a body.</summary>
    private bool Bent(in DarkMass hole, double distance, BodyFrame body)
    {
        // Nearer bodies hide the hole; the others are what it distorts.
        Vec3d eye = _view.Camera.WorldPosition, axis = (hole.Position - eye) / distance, to = body.Instance.Position - eye;
        double radius = body.Instance.Radius, along = Vec3d.Dot(to, axis);
        if (along < 0 || body.Distance < distance - radius - (hole.Position - body.Instance.Position).Length * .7) return false;
        // Something many Einstein rings away from the line of sight is not visibly moved.
        double apart = Math.Atan2(Vec3d.Cross(to, axis).Length, along), einstein = Lensing.EinsteinAngle(hole.HorizonRadius, distance);
        return body.AsPoint || apart <= einstein * einstein / _frame.Quality.W * 2 + einstein * 4 + radius / body.Distance;
    }

    /// <summary>Colour with which a body too small to resolve is drawn.</summary>
    private Vector3 PointColor(BodyFrame body)
    {
        Vec3d toEye = (_view.Camera.WorldPosition - body.Instance.Position).Normalized(); double phase = .5 + .5 * Vec3d.Dot(toEye, body.Sun.Way);
        double strength = Math.Pow(body.AngularPixels * body.AngularPixels, .30) * .9 * phase * body.Sun.Strength; var color = MeanColor(body.Look, 1e9);
        var light = Vector3.Lerp(color / Math.Max(.05f, Math.Max(color.X, Math.Max(color.Y, color.Z))), Vector3.One, .3f) * (float)strength;
        foreach (var m in _melts) if (m.Body == body.Instance.Name) light += new Vector3(1.6f, .85f, .36f) * (m.Glow * (float)(Math.Pow(body.AngularPixels * body.AngularPixels, .30) * Math.Clamp(m.Front / 2, 0, 1)));   // it shines by itself
        return light;
    }
}
