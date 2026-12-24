using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>The sky over an impact, entirely determined by how long ago it was.</summary>
/// <param name="Position">Ground zero.</param>
/// <param name="Up">Unit vector away from the ground.</param>
/// <param name="Along">Unit vector along the ground in the direction the rock was travelling.</param>
/// <param name="Seconds">Since the strike.</param>
/// <param name="FireballRadius">Its largest radius in metres.</param>
/// <param name="CloudHeight">Height of the cloud's cap now.</param>
/// <param name="CapRadius">Radius of that cap now.</param>
/// <param name="CraterRadius">Of the crater, which sets the scale of the ejecta.</param>
/// <param name="ShockRadius">Radius of the blast front now; 0 where there is no air.</param>
/// <param name="ShockFog">0..1, how much mist it still condenses.</param>
/// <param name="Kelvin">Temperature of the hottest gas now.</param>
/// <param name="Dust">0..1, what has not yet blown away.</param>
/// <param name="EjectaSpeed">Of the fastest blocks, m/s.</param>
public readonly record struct Burst(Vec3d Position, Vec3d Up, Vec3d Along, double Seconds, double FireballRadius, double CloudHeight, double CapRadius,
    double CraterRadius,
    double ShockRadius, float ShockFog, float Kelvin, float Dust, double EjectaSpeed, double Gravity, bool Air, Vector3 Tint, float Seed);

/// <summary>The burnt, buried and at first glowing ground around an impact.</summary>
/// <param name="Kelvin">Temperature of the melt on the crater floor; below 650 it no longer shows.</param>
/// <param name="Fallen">0..1, how much of the ejecta has come down.</param>
/// <param name="Front">Distance in crater radii within which it has.</param>
/// <param name="Soot">1 when fresh, less once weathered.</param>
/// <param name="Open">Distance in crater radii within which nothing covers what is there, for a lake of melt that draws itself.</param>
public readonly record struct Scar(Vec3d Position, Vec3d Up, Vec3d Along, double CraterRadius, float Kelvin, float Fallen, float Front, float Soot, float Seed, float Open = 0);

/// <summary>A world being pulled apart.</summary>
/// <param name="Body">Name as submitted with <see cref="SceneRenderer.DrawPlanet"/>.</param>
/// <param name="Axis">Unit world vector towards whatever is pulling.</param>
/// <param name="Damage">0 whole, 1 about to come apart.</param>
/// <param name="Stretch">Fraction by which it is drawn longer along the axis.</param>
public readonly record struct TidalStress(string Body, Vec3d Axis, float Damage, float Stretch, float Kelvin = 1900);

// Impacts and tides. Bursts are marched at half size; what happened to the ground is laid over the finished surfaces.
public sealed partial class SceneRenderer
{
    private readonly List<Burst> _bursts = [];
    private readonly List<Scar> _scars = [];
    private readonly List<TidalStress> _stresses = [];
    private readonly List<(Vec3d Position, Vector3 Power, double Radius)> _flashes = [];
    private ShaderProgram? _flash, _burst, _upsample, _scar, _fracture, _ejecta;

    /// <summary>Adds the fireball, cloud, ejecta and blast front of an impact.</summary>
    public void DrawBurst(in Burst burst) => _bursts.Add(burst);
    /// <summary>Lights up the air itself around a point of light too strong for a sprite.</summary>
    /// <param name="power">Light on a surface one kilometre away; 1 is full sunlight.</param>
    /// <param name="radius">Radius of the source in metres; the air inside it glows evenly.</param>
    public void DrawFlash(in Vec3d position, Vector3 power, double radius) => _flashes.Add((position, power, radius));
    /// <summary>Marks the ground around a crater.</summary>
    public void DrawScar(in Scar scar) => _scars.Add(scar);
    /// <summary>Stretches and cracks a submitted body for this frame.</summary>
    public void DrawTidalStress(in TidalStress stress) => _stresses.Add(stress);

    private void ClearImpacts() { _bursts.Clear(); _flashes.Clear(); _scars.Clear(); _stresses.Clear(); }
    private void CreateImpacts()
    {
        _flash ??= ShaderProgram.Fullscreen(_gl, "flash.frag", _limits); _burst ??= ShaderProgram.Fullscreen(_gl, "burst.frag", _limits);
        _scar ??= ShaderProgram.Fullscreen(_gl, "scar.frag", _limits); _fracture ??= ShaderProgram.Fullscreen(_gl, "fracture.frag", _limits);
        _ejecta ??= ShaderProgram.Graphics(_gl, "ejecta.vert", "ejecta.frag", _limits);
    }
    private void DisposeImpacts() { _flash?.Dispose(); _burst?.Dispose(); _upsample?.Dispose(); _scar?.Dispose(); _fracture?.Dispose(); _ejecta?.Dispose();
        _flash = _burst = _upsample = _scar = _fracture = _ejecta = null; }

    /// <summary>World axis and lengthening for the vertices of a body, in the form planet.vert expects.</summary>
    private Vector4 StretchOf(string body) {
        foreach (var s in _stresses) if (s.Body == body) return new(CameraRelative.ToRenderDirection(s.Axis), s.Stretch); return default; }

    /// <summary>Limits drawing to the part of the picture a sphere can touch. False when that is nothing.</summary>
    private bool ScissorSphere(in Vec3d centre, double radius, int divisor = 1)
    {
        var camera = _view.Camera; Vec3d p = camera.WorldOrientation.Conjugate().Rotate(centre - camera.WorldPosition); _box = null;
        if (p.Length <= radius * 1.05) return true;
        double depth = -p.Z; if (depth < -radius) return false; if (depth < radius * 1.05) return true;
        double tan = Math.Tan(camera.VerticalFovRadians / 2), half = _scene.Height / 2.0; Span<int> box = stackalloc int[4];
        for (int i = 0; i < 2; i++)
        {
            // Tangent lines from the eye to the circle in the plane of this axis.
            double q = i == 0 ? p.X : p.Y, middle = i == 0 ? _scene.Width / 2.0 : half, d2 = q * q + depth * depth,
                root = Math.Sqrt(d2 - radius * radius), a = q * root - depth * radius, b = depth * root + q * radius, c = q * root + depth * radius,
                e = depth * root - q * radius;
            int limit = i == 0 ? _scene.Width : _scene.Height; box[i] = b <= 0 ? 0 : (int)Math.Clamp(middle + a / b / tan * half - 2, 0, limit);
            box[i + 2] = e <= 0 ? limit : (int)Math.Clamp(middle + c / e / tan * half + 3, 0, limit);
        }
        if (box[2] <= box[0] || box[3] <= box[1]) return false;
        _box = (box[0] / divisor, box[1] / divisor, (box[2] - box[0]) / divisor + 1, (box[3] - box[1]) / divisor + 1); return true;
    }

    private static float SunsetOf(BodyFrame? body) => (float)(body?.Resources.Tables?.Medium.SunsetDepth ?? 0);
    private BodyFrame? BodyNamed(string name) { foreach (var b in _bodies) if (b.Instance.Name == name) return b; return null; }
    private BodyFrame? BodyUnder(in Vec3d position) { BodyFrame? best = null; double least = double.MaxValue; foreach (var b in _bodies) {
        double h = (position - b.Instance.Position).Length / b.Instance.Radius; if (!b.IsStar && h < least) { least = h; best = b; } } return best; }

    /// <summary>What the clouds of a body need to know about the explosion under them, or the fireball above.</summary>
    private void DescribeBlast(in PlanetInstance planet, ref BodyBlock block)
    {
        if (block.Clouds.W == 0) return; double reach = planet.Radius * 1.5, latest = double.MaxValue;
        foreach (var b in _bursts)
        {
            if (!b.Air || b.Seconds >= latest || (b.Position - planet.Position).Length > reach) continue; latest = b.Seconds;
            double front = Math.Min(b.ShockRadius, b.FireballRadius * 44), fading = Math.Clamp(1 - b.ShockRadius / (b.FireballRadius * 60), 0, 1),
                clear = Math.Clamp(1 - (b.Seconds - 700) / 1400, 0, 1);
            block.Blast = new(CameraRelative.ToRenderDirection((b.Position + b.Up * (b.FireballRadius * .7) - planet.Position) / 1000), (float)(front / 1000));
            block.BlastLook = new((float)(.55 * fading), (float)(.97 * clear), 0, 1);
        }
        if (_glare.Strength > 0 && (_glare.Position - planet.Position).Length < reach) {
            if (latest == double.MaxValue) block.Blast = new(CameraRelative.ToRenderDirection((_glare.Position - planet.Position) / 1000), 0);
            block.BlastLook.Z = _glare.Color; block.BlastLook.W = _glare.Radius / 1000; }
    }

    private void RenderGroundMarks()
    {
        if (_scars.Count + _stresses.Count == 0) return;
        CreateImpacts(); _timers.Begin("scars"); CopyDepthOnce(); Vec3d eye = _view.Camera.WorldPosition;
        BlendState(BlendingFactor.One, BlendingFactor.SrcAlpha); _gl.Disable(EnableCap.DepthTest); _gl.BindTextureUnit(1, _fxDepth);
        _groundNoise.Bind(2);
        foreach (var s in _scars)
        {
            double distance = (s.Position - eye).Length, reach = s.CraterRadius * 9; var body = BodyUnder(s.Position);
            if (reach / distance < _frame.Quality.W * 1.5 || body is null || body.AsPoint || Vec3d.Dot(s.Position - eye, s.Up) > reach
                || !ScissorSphere(s.Position, reach)) continue;
            BindBody(body);
            _scar!.Set("uSpot", new Vector4(CameraRelative.ToRenderDirection((s.Position - eye) / 1000), (float)(s.CraterRadius / 1000)));
            _scar.Set("uZenith", new Vector4(CameraRelative.ToRenderDirection(s.Up), s.Kelvin));
            _scar.Set("uAlong", new Vector4(CameraRelative.ToRenderDirection(s.Along), s.Seed));
            _scar.Set("uAge", new Vector4(s.Fallen, s.Soot, s.Front, s.Open)); DrawInBox(_scar, _scene, _budget.ScarReads);
        }
        foreach (var s in _stresses)
        {
            if (s.Damage <= 0 || BodyNamed(s.Body) is not { AsPoint: false } body
                || !ScissorSphere(body.Instance.Position, body.Instance.Radius * (1.1 + s.Stretch))) continue;
            BindBody(body);
            _fracture!.Set("uAxis", new Vector4(CameraRelative.ToRenderDirection(body.Instance.Orientation.Conjugate().Rotate(s.Axis)), s.Damage));
            _fracture.Set("uStretch", StretchOf(s.Body)); _fracture.Set("uHot", new Vector2(s.Kelvin, body.Resources.Seed.X));
            DrawInBox(_fracture, _scene, _budget.FractureReads);
        }
        ResetState();
    }

    private void RenderFlashes()
    {
        if (_flashes.Count == 0) return; CreateImpacts(); _timers.Begin("flash"); CopyDepthOnce();
        foreach (var (position, power, radius) in _flashes)
        {
            if (BodyUnder(position) is not { Resources.Tables: not null } body) continue;
            _scene.Bind(); BlendState(BlendingFactor.One, BlendingFactor.One); _gl.Disable(EnableCap.DepthTest); BindBody(body); _gl.BindTextureUnit(1, _fxDepth);
            _flash!.Set("uSpot", new Vector4(CameraRelative.ToRenderDirection((position - _view.Camera.WorldPosition) / 1000), (float)(radius / 1000)));
            _flash.Set("uPower", power); BindVeil(body, _flash); DrawFullscreen(_flash, _scene, EventBudget.FlashReads);
        }
        ResetState();
    }

    private void RenderBursts()
    {
        if (_bursts.Count == 0) return;
        CreateImpacts(); _timers.Begin("bursts"); int scale = _budget.BurstScale; Vec3d eye = _view.Camera.WorldPosition; CopyDepthOnce();
        if (_bursts.Count > 1) _bursts.Sort((a, b)
            => (b.Position - _view.Camera.WorldPosition).LengthSquared.CompareTo((a.Position - _view.Camera.WorldPosition).LengthSquared));
        foreach (var b in _bursts)
        {
            double t = b.Seconds, ejecta = Math.Min(b.EjectaSpeed * .72 * t, b.EjectaSpeed * b.EjectaSpeed / b.Gravity) + b.CraterRadius,
                cloud = b.Air ? Math.Max(b.CloudHeight + b.CapRadius * .7, b.FireballRadius * 4.2) : 0, reach = Math.Max(cloud * .62, ejecta * 1.05);
            // The marched part sits in one sphere resting on the ground; the thin blast front is found directly.
            double centre = Math.Max(0, b.Air ? cloud * .42 : ejecta * .2), whole = Math.Max(centre + reach, b.ShockFog > 0 ? b.ShockRadius * 1.02
                : 0), distance = (b.Position - eye).Length;
            var body = BodyUnder(b.Position);
            if (whole / distance < _frame.Quality.W * 1.5) continue;
            var spot = new Vector4(CameraRelative.ToRenderDirection((b.Position - eye) / 1000), (float)t);
            Vector4 up = new(CameraRelative.ToRenderDirection(b.Up), b.Air ? 1 : 0), along = new(CameraRelative.ToRenderDirection(b.Along), b.Seed);
            var p = _burst!; p.Set("uSpot", spot); p.Set("uZenith", up); p.Set("uAlong", along);
            p.Set("uSize", new Vector4((float)(b.FireballRadius / 1000), (float)(b.CloudHeight / 1000), (float)(b.CraterRadius / 1000),
                (float)(b.ShockRadius / 1000)));
            p.Set("uState", new Vector4(b.Kelvin, b.Dust, (float)(b.EjectaSpeed / 1000), (float)(b.Gravity / 1000)));
            p.Set("uBound", new Vector4((float)(centre / 1000), (float)(reach / 1000), b.ShockFog, (float)(b.CapRadius / 1000)));
            p.Set("uTint", b.Tint); p.Set("uSunset", SunsetOf(body)); var reduced = Reduced(scale); BindBody(body);
            _gl.BindTextureUnit(1, _fxDepth); _groundNoise.Bind(2);
            Vec3d around = b.ShockFog > 0 && b.ShockRadius > reach + centre ? b.Position : b.Position + b.Up * centre;
            double wide = b.ShockFog > 0 && b.ShockRadius > reach + centre ? whole : b.ShockFog > 0 ? Math.Max(reach, b.ShockRadius + centre) : reach;
            bool seen = ScissorSphere(around, wide, scale); if (seen) DrawInBox(p, reduced, _budget.BurstReads); _scene.Bind();
            if (seen && ScissorSphere(around, wide)) Enlarge(reduced, scale, body, distance / 1000);
            double airborne = 2 * b.EjectaSpeed / b.Gravity; ResetState(); if (t > airborne) continue;
            BlendState(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha); BindBody(body); _ejecta!.Set("uSpot", spot); _ejecta.Set("uZenith", up);
            _ejecta.Set("uAlong", along); _ejecta.Set("uTint", b.Tint);
            _ejecta.Set("uThrow", new Vector4((float)(b.EjectaSpeed / 1000), (float)(b.Gravity / 1000), (float)(b.CraterRadius / 1000), 2300));
            _ejecta.Use(); _gl.BindVertexArray(_emptyVao);
            NextPiece(); _gl.DrawArrays(PrimitiveType.Points, 0, (uint)_budget.Ejecta);
            _drawCalls++; ResetState();
        }
    }

    /// <summary>Lets an effect fade behind the clouds that were drawn over the sky it stands in.</summary>
    private void BindVeil(BodyFrame? body, ShaderProgram program)
    {
        bool cloudy = body?.Look.Clouds is not null && ReferenceEquals(body, _host) && body.AngularPixels > 6; program.Set("uVeiled", cloudy ? 1f : 0);
        if (cloudy) { _cloudsShown.Color!.Bind(3); _cloudsShown.Second!.Bind(4); }
    }
}
