using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

public sealed partial class SceneRenderer
{
    internal const double AstronomicalUnit = 1.496e11;
    private const int MaxLights = 16, MaxOccluders = 4, MaxBodies = 32;

    [InlineArray(MaxLights)] private struct LightArray { private Vector4 _first; }
    [InlineArray(MaxOccluders)] private struct OccluderArray { private Vector4 _first; }

    // std140 mirrors of the Frame block in common.glsl and the Body block in body.glsl.
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameBlock
    {
        internal Matrix4x4 ViewProjection, Shadow; internal Vector4 Viewport, Right, Up, Forward, Sun, SunLight, ShadowParameters, Quality; internal LightArray LightPosition, LightColor; internal int LightCount, Pad0, Pad1, Pad2; internal Matrix4x4 Shadow2; internal Vector4 Sun2, SunLight2, ShadowParameters2;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BodyBlock
    {
        internal Vector4 Center, ToSun, Light, Rayleigh, MieScatter, MieExtinct, Absorb, Ambient; internal OccluderArray Occluder; internal Vector4 Clouds, CloudColor, Ring, RingColor, Ground; internal Matrix4x4 WorldToCloud, BodyToWorld; internal Vector4 Moon, MoonLight, Belt, BeltAxis, BeltSide, Blast, BlastLook, ToSun2, Light2; internal OccluderArray Occluder2; internal Vector4 Hot, HotSite;
    }

    /// <summary>A submitted body with everything the passes need to know about it this frame.</summary>
    private sealed class BodyFrame
    {
        internal required PlanetInstance Instance; internal required PlanetResources Resources; internal required SurfaceShape Shape; internal int Slot; internal double Distance, Altitude, AngularPixels; internal bool AsPoint, IsStar, Twin; internal Lamp Sun, Sun2;
        internal PlanetAppearance Look => Instance.Appearance;
    }

    private uint _frameBuffer, _bodyBuffer, _emptyVao;
    private int _bodyStride;
    private FrameBlock _frame;
    private readonly List<BodyFrame> _bodies = [];
    private BodyFrame? _host;   // body whose air and ground dominate the camera's surroundings
    private byte[] _bodyData = [];

    private unsafe void CreateFrameResources()
    {
        _gl.CreateVertexArrays(1, out _emptyVao); _gl.CreateBuffers(1, out _frameBuffer); _gl.NamedBufferStorage(_frameBuffer, (nuint)sizeof(FrameBlock), null, BufferStorageMask.DynamicStorageBit);
        _gl.GetInteger(GetPName.UniformBufferOffsetAlignment, out int alignment); _bodyStride = (sizeof(BodyBlock) + alignment - 1) / alignment * alignment; _bodyData = new byte[_bodyStride * MaxBodies];
        _gl.CreateBuffers(1, out _bodyBuffer); _gl.NamedBufferStorage(_bodyBuffer, (nuint)_bodyData.Length, null, BufferStorageMask.DynamicStorageBit);
    }
    private void DisposeFrame() { _gl.DeleteVertexArray(_emptyVao); _gl.DeleteBuffer(_frameBuffer); _gl.DeleteBuffer(_bodyBuffer); }

    /// <summary>Sunlight at a distance. Falls off more gently than nature so that outer worlds stay legible.</summary>
    internal static double SunStrength(double distance) => Math.Clamp(Math.Pow(AstronomicalUnit / Math.Max(1, distance), 1.1), .12, 8);

    private unsafe void PrepareFrame()
    {
        var camera = _view.Camera; var eye = camera.WorldPosition; double tan = Math.Tan(camera.VerticalFovRadians / 2); ChooseSuns(eye); var (sun, sun2) = (_sun1, _sun2);
        Vector3 Axis(Vec3d v, double scale = 1) => CameraRelative.ToRenderDirection(camera.WorldOrientation.Rotate(v) * scale);
        _frame.ViewProjection = _viewProjection; _frame.Viewport = new(_scene.Width, _scene.Height, 1f / _scene.Width, 1f / _scene.Height);
        _frame.Right = new(Axis(Vec3d.UnitX, tan * Width / Height), 0); _frame.Up = new(Axis(Vec3d.UnitY, tan), 0); _frame.Forward = new(Axis(-Vec3d.UnitZ), (float)camera.NearPlaneMeters);
        _frame.Sun = sun.Block; _frame.SunLight = new(sun.Light, (float)(_view.TimeSeconds % 3600)); _frame.Sun2 = sun2.Block; _frame.SunLight2 = new(sun2.Light, 0);
        _frame.Quality = new(Settings.SkySteps, Settings.HazeSteps, Settings.CloudSteps, (float)(2 * tan / _scene.Height));
        _lights.Sort((a, b) => ((a.Position - eye).Length - a.Radius).CompareTo((b.Position - eye).Length - b.Radius)); _frame.LightCount = Math.Min(MaxLights, _lights.Count);
        for (int i = 0; i < _frame.LightCount; i++) { _frame.LightPosition[i] = new(CameraRelative.ToRenderPosition(_lights[i].Position, eye), _lights[i].Radius); _frame.LightColor[i] = new(_lights[i].Color, 0); }
        (_frame.Shadow, _frame.ShadowParameters) = FitCraftShadow(eye, ShadowCaster(eye, sun.Way), Settings.ShadowSize); (_frame.Shadow2, _frame.ShadowParameters2) = TwoShadows ? FitCraftShadow(eye, sun2.Way, SecondShadowSize) : default;
        CollectBodies(eye);
        fixed (FrameBlock* p = &_frame) _gl.NamedBufferSubData(_frameBuffer, 0, (nuint)sizeof(FrameBlock), p);
        fixed (byte* p = _bodyData) _gl.NamedBufferSubData(_bodyBuffer, 0, (nuint)(_bodyStride * Math.Min(MaxBodies, _bodies.Count + 1)), p);
        _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 0, _frameBuffer);
    }

    private void CollectBodies(in Vec3d eye)
    {
        _bodies.Clear(); _host = null; double pixelAngle = _frame.Quality.W, closest = double.PositiveInfinity; KeepForemost(_planets, eye, MaxBodies - 1);
        foreach (var planet in _planets)
        {
            double distance = (planet.Position - eye).Length; bool star = planet.Appearance.Kind == PlanetKind.Star;
            var body = new BodyFrame { Instance = planet, Resources = ResourcesFor(planet), Shape = ShapeOf(planet), Slot = _bodies.Count + 1, Distance = distance, Altitude = distance - planet.Radius, AngularPixels = planet.Radius / Math.Max(distance, planet.Radius) / pixelAngle, IsStar = star };
            body.AsPoint = !star && body.AngularPixels < .9; _bodies.Add(body); LearnLand(body);
            // The surroundings belong to the body that fills most of the view, provided it is near enough to matter.
            if (!star && body.Altitude / planet.Radius < closest) { closest = body.Altitude / planet.Radius; _host = body; }
        }
        // Slot 0 describes empty space for scenes without a nearby body.
        var empty = new BodyBlock { Center = new(0, 0, 1e9f, 0), ToSun = _frame.Sun, Light = new(_frame.SunLight.AsVector3(), 0), Ambient = new(.0016f, .0019f, .0026f, 0), WorldToCloud = Matrix4x4.Identity, BodyToWorld = Matrix4x4.Identity, ToSun2 = _frame.Sun2, Light2 = new(_frame.SunLight2.AsVector3(), 0) };
        Store(0, empty);
        foreach (var body in _bodies)
        {
            // The world below shares the camera's idea of which sun is the brighter one, or shadows would belong to the wrong one.
            bool near = ReferenceEquals(body, _host); (body.Sun, body.Sun2) = LampsAt(body.Instance.Position, near ? _sun1.Index : -1, near ? _sun2.Index : -1, near); body.Twin = body.Sun2.Index >= 0;
        }
        foreach (var body in _bodies) Store(body.Slot, Describe(body, eye));
    }
    /// <summary>Drops what there is no room for. A system may hold hundreds of bodies, and the order they are listed in says nothing about which of them is in front of the camera.</summary>
    internal static void KeepForemost(List<PlanetInstance> planets, Vec3d eye, int most)
    {
        if (planets.Count <= most) return;
        // By how large each looks, after the suns, which light the rest.
        double Weight(PlanetInstance p) => p.Appearance.Kind == PlanetKind.Star ? double.PositiveInfinity : p.Radius / Math.Max(1, (p.Position - eye).Length);
        var kept = planets.OrderByDescending(Weight).Take(most).ToArray(); planets.Clear(); planets.AddRange(kept);
    }
    private void Store(int slot, in BodyBlock block) => MemoryMarshal.Write(_bodyData.AsSpan(slot * _bodyStride), block);

    private BodyBlock Describe(BodyFrame body, in Vec3d eye)
    {
        var planet = body.Instance; var look = planet.Appearance; double km = planet.Radius / 1000;
        var block = new BodyBlock
        {
            Center = new(CameraRelative.ToRenderPosition(planet.Position / 1000, eye / 1000), (float)km), ToSun = body.Sun.Block,
            Light = new(body.Sun.Light, 0), ToSun2 = body.Sun2.Block, Light2 = new(body.Sun2.Light, 0), Ambient = new(.0016f, .0019f, .0026f, 0), BodyToWorld = Matrix4x4.CreateFromQuaternion(CameraRelative.ToRenderRotation(planet.Orientation)), WorldToCloud = Matrix4x4.Identity,
        };
        // Planet-relative kilometres lose too much if both ends are rounded first, so subtract in metres.
        var offset = CameraRelative.ToRenderDirection((planet.Position - eye) / 1000); block.Center = new(offset, (float)km); double reach = km;
        if (body.Resources.Tables is { } tables)
        {
            var m = tables.Medium; reach = m.TopRadius; block.Light.W = (float)m.TopRadius; block.Rayleigh = Pack(m.Rayleigh, 1 / m.RayleighHeight); block.MieScatter = Pack(m.MieScatter, 1 / m.MieHeight); block.MieExtinct = Pack(m.MieExtinct, m.Anisotropy);
            block.Absorb = Pack(m.Absorb, m.AbsorbCentre); block.Ambient.W = (float)(1 / m.AbsorbHalfWidth);
        }
        double region = Math.Max(reach, Math.Min(km * 4, body.Distance / 1000)); int count = FindOccluders(body, body.Sun, region, ref block.Occluder); if (body.Twin) block.Light2.W = FindOccluders(body, body.Sun2, region, ref block.Occluder2);
        if (Has(LandscapeFeatures.Moonlight)) (block.Moon, block.MoonLight) = Moonlight(body); block.Moon.W = look.Atmosphere?.Aureole ?? 0; block.MoonLight.W = look.Atmosphere?.Evenness ?? 0;
        Vector3 mean = MeanColor(look, body.Altitude); block.Ground = new(mean, count);
        if (look.Clouds is { } clouds && Has(LandscapeFeatures.Clouds))
        {
            double bottom = km + clouds.AltitudeMeters / 1000, thickness = Math.Clamp(clouds.AltitudeMeters / 1000 * .72, .8, 6); block.Clouds = new((float)bottom, (float)(bottom + thickness), clouds.Coverage, 26);
            // Whole turns are dropped in double precision; warp can make the clock very large.
            double drift = _view.TimeSeconds * clouds.WindSpeed / planet.Radius % (2 * Math.PI); var turn = (planet.Orientation * QuatD.FromAxisAngle(Vec3d.UnitY, drift)).Conjugate();
            block.WorldToCloud = Matrix4x4.CreateFromQuaternion(CameraRelative.ToRenderRotation(turn)); block.CloudColor = new(Color(clouds.Color ?? [1, 1, 1]), (float)(_view.TimeSeconds * clouds.WindSpeed / 40000 % 1));
        }
        block.RingColor.W = look.Atmosphere?.GroundHaze ?? 1;
        if (look.Rings is { } rings) { block.Ring = new((float)(rings.InnerRadius * km), (float)(rings.OuterRadius * km), rings.Opacity, 1); block.RingColor = new(Color(rings.Color), block.RingColor.W); }
        DescribeRubble(planet.Name, ref block); DescribeBlast(planet, ref block); DescribeMelt(planet, ref block); return block;
    }

    /// <summary>Bodies that can stand between a body and one of its suns. Suns that hide each other are dealt with in <see cref="LampsAt"/>.</summary>
    private int FindOccluders(BodyFrame body, in Lamp sun, double region, ref OccluderArray found)
    {
        int count = 0; Vec3d toSun = sun.Way;
        foreach (var other in _bodies)
        {
            if (ReferenceEquals(other, body) || other.IsStar || count == MaxOccluders) continue;
            Vec3d to = (other.Instance.Position - body.Instance.Position) / 1000; double along = Vec3d.Dot(to, toSun), radius = other.Instance.Radius / 1000;
            if (along <= 0 || (to - toSun * along).Length > radius + region + along * sun.Block.W) continue;
            found[count++] = new(CameraRelative.ToRenderDirection(to), (float)radius);
        }
        return count;
    }

    /// <summary>Direction and strength of the light the brightest neighbour throws at a body.</summary>
    private (Vector4 Direction, Vector4 Light) Moonlight(BodyFrame body)
    {
        double best = 0; Vector4 direction = default, light = default;
        foreach (var other in _bodies)
        {
            if (ReferenceEquals(other, body) || other.IsStar) continue;
            Vec3d to = other.Instance.Position - body.Instance.Position; double distance = to.Length, size = other.Instance.Radius / distance; to /= distance; var sun = other.Sun;
            double glow = Moonlight(size, Vec3d.Dot(sun.Way, -to)) * sun.Strength; if (other.Twin) glow += Moonlight(size, Vec3d.Dot(other.Sun2.Way, -to)) * other.Sun2.Strength; // One that goes under gives less and less, and none once it is half in.
            glow *= Math.Clamp((distance - body.Instance.Radius) / other.Instance.Radius, 0, 1); double fire = FireOf(other, size); if (glow + fire <= best) continue;
            best = glow + fire; var color = MeanColor(other.Look, 1e9) * sun.Tint; direction = new(CameraRelative.ToRenderDirection(to), 0); light = new((Vector3.One * .7f + color / Math.Max(.02f, Math.Max(color.X, Math.Max(color.Y, color.Z))) * .3f) * new Vector3(.80f, .92f, 1.12f) * (float)glow + new Vector3(1.0f, .42f, .13f) * (float)fire, 0);
        }
        return (direction, light);
    }
    /// <summary>Light from a neighbour, relative to sunlight. Far stronger than nature, and levelling off, so that a moonlit landing can be flown by eye.</summary>
    /// <param name="size">Its radius over its distance.</param><param name="phase">Cosine at the neighbour between the sun and the lit body: 1 when full.</param>
    internal static double Moonlight(double size, double phase) { double lit = (1 + phase) / 2, arriving = size * size * lit * lit; return .050 * arriving / (arriving + 2e-4); }

    private static Vector4 Pack(double[] v, double w) => new((float)v[0], (float)v[1], (float)v[2], (float)w);
    private static Vector3 Color(float[] v) => v.Length >= 3 ? new(v[0], v[1], v[2]) : Vector3.One;

    /// <summary>Average colour a body throws back at things above it.</summary>
    internal static Vector3 MeanColor(PlanetAppearance look, double altitude)
    {
        var land = Vector3.Lerp(Color(look.LowColor), Color(look.MidColor), look.Ocean is null ? .5f : .3f); if (look.Ocean is { } sea) land = Vector3.Lerp(land, Color(sea.DeepColor) + new Vector3(.02f), .6f * (float)Math.Clamp(altitude / 40000, 0, 1));
        return look.Clouds is { } clouds ? Vector3.Lerp(land, Color(clouds.Color ?? [1, 1, 1]) * .7f, .6f * clouds.Coverage * (float)Math.Clamp(altitude / clouds.AltitudeMeters - .5, 0, 1)) : land;
    }

    private void BindBody(BodyFrame? body)
    {
        _gl.BindBufferRange(BufferTargetARB.UniformBuffer, 1, _bodyBuffer, (body?.Slot ?? 0) * _bodyStride, (nuint)Unsafe.SizeOf<BodyBlock>());
        var r = body?.Resources; (r?.Transmittance ?? _blackTable).Bind(8); (r?.MultiScatter ?? _blackTable).Bind(9); (r?.Irradiance ?? _blackTable).Bind(10); (r?.Weather ?? _blackCube).Bind(11); (r?.Land ?? _blackCube).Bind(22); (r?.RingProfile ?? _blackTable).Bind(12); _cloudNoise.Bind(13); BindRubble(body?.Instance.Name);
    }
}
