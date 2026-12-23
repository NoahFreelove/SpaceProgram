using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>A hull that lies in the water, for the foam and the small waves around it.</summary>
/// <param name="Position">Middle of it at the surface.</param>
/// <param name="Along">From there to its end along the surface; zero for something round.</param>
/// <param name="HalfWidth">Metres from its middle line to its side, at the surface.</param>
/// <param name="Stir">0 for one that lies still for long, 1 for one that has just come down.</param>
public readonly record struct HullInSea(Vec3d Position, Vec3d Along, float HalfWidth, float Stir)
{
    /// <summary>Away from the water it lies in, as it is drawn: hulls lean with the waves.</summary>
    public Vec3d Up { get; init; } = Vec3d.UnitY;
    /// <summary>Metres above its waterline up to which it is wet.</summary>
    public float Wet { get; init; } = .2f;
}

/// <summary>What something has done to the sea: a ring of waves that runs out, and foam that stays.</summary>
/// <param name="Foam">0..1, how thick the foam is within <paramref name="FoamRadius"/>.</param>
/// <param name="Steepness">Slope of the ring's waves; 0 for no ring.</param>
public readonly record struct SeaMark(Vec3d Position, float FoamRadius, float Foam, float Ring = 0, float Steepness = 0, float Width = 1);

// Water. Far away it belongs to the ground and is drawn with it. Around a camera that is low over a sea it is a surface of its own that
// rises and falls, drawn over the bed below it.
public sealed partial class SceneRenderer
{
    internal const int MostHulls = 8, MostMarks = 16;
    private const int SeaRings = 256, SeaSpokes = 384, SeaBatch = 12;
    // Above these heights the waves are drawn flat, and the sea as part of the ground.
    private const double SeaMesh = 2600, SeaLit = 60000;
    /// <summary>How far down the bed is moved at least, so that a hull is seen below the surface.</summary>
    private const double SeaRoom = 9;
    [InlineArray(SeaSwell.Halvings)] private struct SeenArray { private Vector4 _first; }
    [InlineArray(4)] private struct FourArray { private Vector4 _first; }
    [InlineArray(MostHulls)] private struct HullArray { private Vector4 _first; }
    [InlineArray(MostMarks)] private struct MarkArray { private Vector4 _first; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SeaBlock { internal Vector4 Now, Per; internal SeenArray Seen; internal FourArray Gust, Base; internal HullArray Hull, HullAlong, HullUp; internal MarkArray Mark, MarkRing; internal int Hulls, Marks, Pad0, Pad1; }

    private ShaderProgram? _seaSurface; private ShaderProgram _waves = null!; private GpuTexture _waveShift = null!, _waveSlope = null!; private uint _seaBuffer, _waveBuffer, _seaVao, _seaIndices;
    private SeaBlock _seaBlock; private readonly Dictionary<string, (OceanAppearance Look, double Radius, double Gravity, SeaSwell Swell)> _swells = new(StringComparer.Ordinal);
    private readonly List<HullInSea> _hulls = []; private readonly List<SeaMark> _marks = [];
    private BodyFrame? _sea; private bool _seaStands; private double _seaAbove, _seaStand, _seaLift; private Vec3d _seaFoot; private MoltenWorld? _seaFire; private SeaSwell? _swellNow;

    /// <summary>Adds a hull that lies in the water. Only the nearest few are used.</summary>
    public void AddHull(in HullInSea hull) => _hulls.Add(hull);
    /// <summary>Adds a ring or a patch of foam on the water. Only the nearest few are used.</summary>
    public void AddSeaMark(in SeaMark mark) => _marks.Add(mark);
    /// <summary>Share of their height that waves are drawn with, seen from so many metres above the sea. A craft that is drawn afloat moves by the same share.</summary>
    public static double WavesStand(double altitude) { double t = Math.Clamp((altitude - 500) / 1700, 0, 1); return 1 - t * t * (3 - 2 * t); }

    /// <summary>Whether a sea close by really rises and falls. On Low it is flat, and its waves are only painted on.</summary>
    public bool SeaRises => _quality != RenderQuality.Low && Has(LandscapeFeatures.TerrainShadows);

    private unsafe void CreateSea()
    {
        _waves = ShaderProgram.Compute(_gl, "waves.comp"); int size = SeaSwell.Texels, levels = SeaSwell.Halvings;
        _waveShift = new(_gl, TextureTarget.Texture2DArray, SizedInternalFormat.Rgba16f, size, size, SeaSwell.Groups, levels, repeat: true); _waveSlope = new(_gl, TextureTarget.Texture2DArray, SizedInternalFormat.Rgba16f, size, size, SeaSwell.Groups, levels, repeat: true);
        _gl.CreateBuffers(1, out _seaBuffer); _gl.NamedBufferStorage(_seaBuffer, (nuint)sizeof(SeaBlock), null, BufferStorageMask.DynamicStorageBit);
        _gl.CreateBuffers(1, out _waveBuffer); _gl.NamedBufferStorage(_waveBuffer, (nuint)(SeaSwell.Groups * SeaSwell.Each * sizeof(Vector4)), null, BufferStorageMask.DynamicStorageBit);
        var indices = new ushort[SeaRings * SeaBatch * 6]; int n = 0, across = SeaBatch + 1;
        for (int r = 0; r < SeaRings; r++) for (int s = 0; s < SeaBatch; s++) { ushort a = (ushort)(r * across + s), b = (ushort)(a + 1), c = (ushort)(a + across), d = (ushort)(c + 1); indices[n++] = a; indices[n++] = c; indices[n++] = b; indices[n++] = b; indices[n++] = c; indices[n++] = d; }
        _gl.CreateBuffers(1, out _seaIndices); fixed (ushort* p = indices) _gl.NamedBufferStorage(_seaIndices, (nuint)(indices.Length * sizeof(ushort)), p, BufferStorageMask.None); _gl.CreateVertexArrays(1, out _seaVao); _gl.VertexArrayElementBuffer(_seaVao, _seaIndices);
    }
    private void DisposeSea() { _waves.Dispose(); _seaSurface?.Dispose(); _waveShift.Dispose(); _waveSlope.Dispose(); _gl.DeleteBuffer(_seaBuffer); _gl.DeleteBuffer(_waveBuffer); _gl.DeleteBuffer(_seaIndices); _gl.DeleteVertexArray(_seaVao); }

    private SeaSwell SwellOf(in PlanetInstance planet, OceanAppearance look)
    {
        if (_swells.TryGetValue(planet.Name, out var known) && ReferenceEquals(known.Look, look) && known.Radius == planet.Radius && known.Gravity == planet.Gravity) return known.Swell;
        var made = new SeaSwell(planet.Name, look, planet.Radius + look.LevelMeters, planet.Gravity); _swells[planet.Name] = (look, planet.Radius, planet.Gravity, made); return made;
    }

    /// <summary>Decides which sea the camera is over, and works out its waves for this moment.</summary>
    private unsafe void PlanSea()
    {
        _seaBlock = default; _sea = null; _seaStands = false; _swellNow = null;
        if (_host is { Look.Ocean: { } look, IsStar: false } host && Has(LandscapeFeatures.GroundDetail) && host.Altitude - look.LevelMeters < SeaLit && StretchOf(host.Instance.Name).W == 0 && WaterInSight(host, look.LevelMeters))
        {
            var planet = host.Instance; var toBody = planet.Orientation.Conjugate(); Vec3d eye = toBody.Rotate(_view.Camera.WorldPosition - planet.Position); double radius = planet.Radius + look.LevelMeters; _sea = host; _seaFoot = eye.Normalized(); _seaFire = MeltOf(host); _seaLift = _seaFire?.Lifted(_seaFoot) ?? 0; _seaAbove = eye.Length - radius - _seaLift;
            var swell = _swellNow = SwellOf(planet, look); swell.Set(_seaFoot, _view.TimeSeconds, _view.Waves * Math.Clamp((SeaLit - _seaAbove) / 20000, 0, 1), _view.Pace); double left = _seaFire?.WavesLeft(_seaFoot, _seaAbove, radius) ?? 1; _seaStand = WavesStand(_seaAbove) * left;
            _seaStands = SeaRises && host.Shape.OceanLevel is not null && _seaAbove is > .2 and < SeaMesh && left > 0;
            _seaBlock.Now = new((float)swell.Wind, (float)Math.Max(1e-3, swell.Strength), (float)swell.Height, (float)(_view.TimeSeconds * .1838 % 1)); _seaBlock.Per = new((float)(1 / SeaSwell.Period(0)), (float)(1 / SeaSwell.Period(1)), (float)(1 / SeaSwell.Period(2)), (float)(1 / SeaSwell.Period(3)));
            swell.WriteSeen(_seaBlock.Seen); swell.Gusts.CopyTo(_seaBlock.Gust); SeaSwell.Origins(_seaFoot * radius, _seaBlock.Base);
            Nearest(_hulls, h => h.Position, MostHulls); Nearest(_marks, m => m.Position, MostMarks); var camera = _view.Camera.WorldPosition;
            for (int i = 0; i < _hulls.Count; i++) { var h = _hulls[i]; _seaBlock.Hull[i] = new(CameraRelative.ToRenderPosition(h.Position, camera), h.HalfWidth); _seaBlock.HullAlong[i] = new(CameraRelative.ToRenderDirection(h.Along), h.Stir); _seaBlock.HullUp[i] = new(CameraRelative.ToRenderDirection(h.Up), h.Wet); }
            for (int i = 0; i < _marks.Count; i++) { var m = _marks[i]; _seaBlock.Mark[i] = new(CameraRelative.ToRenderPosition(m.Position, camera), m.FoamRadius); _seaBlock.MarkRing[i] = new(m.Ring, m.Steepness, Math.Max(.05f, m.Width), m.Foam); }
            (_seaBlock.Hulls, _seaBlock.Marks) = (_hulls.Count, _marks.Count);
        }
        fixed (SeaBlock* p = &_seaBlock) _gl.NamedBufferSubData(_seaBuffer, 0, (nuint)sizeof(SeaBlock), p);
        _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 3, _seaBuffer); if (_swellNow is null) return;
        Span<Vector4> waves = stackalloc Vector4[SeaSwell.Groups * SeaSwell.Each]; _swellNow.Write(waves); fixed (Vector4* p = waves) _gl.NamedBufferSubData(_waveBuffer, 0, (nuint)(waves.Length * sizeof(Vector4)), p);
        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 8, _waveBuffer); _waves.Set("uSides", new Vector4((float)SeaSwell.Period(0), (float)SeaSwell.Period(1), (float)SeaSwell.Period(2), (float)SeaSwell.Period(3)));
        // Every smaller copy is worked out like the first. Having the driver scale them down, layer by layer, took three times as long as all of this.
        for (int level = 0; level < SeaSwell.Halvings; level++) { int size = SeaSwell.Texels >> level; _waveShift.BindImage(0, level); _waveSlope.BindImage(1, level); _waves.Set("uBroad", (float)(1 << level)); Dispatch(_waves, 8, size, size, SeaSwell.Groups, SeaSwell.Each * 4, SeaSwell.Groups); }
        _gl.MemoryBarrier(MemoryBarrierMask.TextureFetchBarrierBit);
        float reads = WaveReads(_quality); if (reads != _waveReads) _waveSlope.SetAnisotropy(_waveReads = reads);
    }
    private float _waveReads;
    /// <summary>Whether any of the ground that is drawn may lie below the sea, and has not melted.</summary>
    private bool WaterInSight(BodyFrame body, double level)
    {
        var fire = MeltOf(body); foreach (var tile in _surfaces[body.Instance.Name].Visible) if (tile.Lowest < level && !(fire is { } f && f.Covers(tile.Direction, tile.BoundRadius / body.Instance.Radius))) return true; return false;
    }
    /// <summary>Most places along a pixel's strip of water that are read. More would keep only those waves that run across the view, and weave the glitter into a cloth.</summary>
    private static float WaveReads(RenderQuality quality) => quality switch { RenderQuality.High => 4, RenderQuality.Medium => 3, _ => 2 };
    private void Nearest<T>(List<T> things, Func<T, Vec3d> where, int most)
    {
        if (things.Count <= most) return; var eye = _view.Camera.WorldPosition; things.Sort((a, b) => (where(a) - eye).Length.CompareTo((where(b) - eye).Length)); things.RemoveRange(most, things.Count - most);
    }

    /// <summary>What every surface with water on it needs to know.</summary>
    private void SetSea(ShaderProgram p, BodyFrame body)
    {
        var look = body.Look.Ocean; bool here = ReferenceEquals(body, _sea); _waveShift.Bind(26); _waveSlope.Bind(27); p.Set("uReads", WaveReads(_quality));
        p.Set("uWater", new Vector4(look?.Wind ?? 0, look?.Foam ?? 0, look?.Clarity ?? 12, here ? 1 : 0)); p.Set("uSink", here && _seaStands ? new Vector3((float)Math.Max(SeaRoom, _swellNow!.Deepest * 2), look!.LevelMeters, FreezesBelow(body)) : new Vector3(0, 0, -1000));
    }
    private static float FreezesBelow(BodyFrame body) => body.Look.Climate is null || body.Shape.Ground is null ? -1000 : body.Look.Ocean?.FreezesBelow ?? -1000;

    /// <summary>Draws the sea around the camera, over its bed and around the hulls in it.</summary>
    private unsafe void RenderSea()
    {
        if (!_seaStands || _sea is not { } host) return; _timers.Begin("sea"); CopyDepthOnce(); var behind = CopyColor();
        var planet = host.Instance; double radius = planet.Radius + host.Look.Ocean!.LevelMeters, above = _seaAbove; Vec3d east = Vec3d.Cross(Math.Abs(_seaFoot.Y) < .99 ? Vec3d.UnitY : Vec3d.UnitX, _seaFoot).Normalized(), north = Vec3d.Cross(_seaFoot, east);
        double start = Math.Max(2.5, above * .4), reach = 1.25 * (Math.Sqrt(2 * radius * Math.Max(0, above)) + Math.Sqrt(2 * radius * (_swellNow!.Height + .5))) + 200, growth = Math.Log(1 + reach / start) / SeaRings;
        var program = For(_seaSurface ??= ShaderProgram.Graphics(_gl, "sea.vert", "sea.frag"), host); BindBody(host); BindLighting(); _groundNoise.Bind(2); _patterns.Bind(3); behind.Color!.Bind(28); _depthCopy!.Depth!.Bind(29); SetLook(program, host.Look, host.Resources, host.Shape); SetSea(program, host);
        program.Set("uGrid", new Vector4(SeaRings, SeaSpokes, SeaBatch, (float)(above + _seaLift))); program.Set("uRings", new Vector3((float)start, (float)growth, (float)_seaStand)); program.Set("uFootEast", CameraRelative.ToRenderDirection(east)); program.Set("uFootNorth", CameraRelative.ToRenderDirection(north)); program.Set("uFootUp", CameraRelative.ToRenderDirection(_seaFoot));
        if (_seaFire is { } fire) SetMelt(program, fire, _seaFoot); else program.Set("uMeltSite", Vector4.Zero);   // it heaves with the ground, and shines with the light of the fire
        ResetState(); _gl.Disable(EnableCap.CullFace); _scene.Bind(); program.Use(); _gl.BindVertexArray(_seaVao);   // far waves are seen from the side, and a hole where one turns away would show the bed
        Span<Vector4> planes = stackalloc Vector4[4]; FrustumPlanes(planet.Orientation, planes); const int batches = SeaSpokes / SeaBatch; const int perDraw = 3;   // a third of a usual view, so that no single draw fills the picture
        for (int i = 0; i < batches;)
        {
            if (!SeaBatchSeen(i, planes, east, north, above, Math.Min(reach, radius))) { i++; continue; }
            int first = i; while (i < batches && i - first < perDraw && SeaBatchSeen(i, planes, east, north, above, Math.Min(reach, radius))) i++;
            program.Set("uFirst", (float)first); NextPiece(); _gl.DrawElementsInstanced(PrimitiveType.Triangles, SeaRings * SeaBatch * 6, DrawElementsType.UnsignedShort, null, (uint)(i - first)); _drawCalls++; _triangles += (i - first) * SeaRings * SeaBatch * 2;
        }
        _gl.BindVertexArray(0); _depthCopied = false; ResetState();
    }
    /// <summary>Whether a wedge of the grid may be on the screen: the point below the camera and two far corners, all beyond one side of the picture, are not.</summary>
    private static bool SeaBatchSeen(int batch, ReadOnlySpan<Vector4> planes, in Vec3d east, in Vec3d north, double above, double reach)
    {
        double wide = 2 * Math.PI * SeaBatch / SeaSpokes, from = batch * wide; Vec3d up = Vec3d.Cross(east, north), foot = up * -(above + 3), top = up * -(above - 3), a = (east * Math.Cos(from) + north * Math.Sin(from)) * (reach / Math.Cos(wide / 2)), b = (east * Math.Cos(from + wide) + north * Math.Sin(from + wide)) * (reach / Math.Cos(wide / 2)); double dip = Math.Min(above, 0) - reach * .1;
        foreach (var p in planes)
        {
            double Side(in Vec3d at) => p.X * at.X + p.Y * at.Y + p.Z * at.Z;
            if (Side(foot) < 0 && Side(top) < 0 && Side(foot + a) < 0 && Side(foot + b) < 0 && Side(top + a) < 0 && Side(top + b) < 0 && Side(foot + a + up * dip) < 0 && Side(foot + b + up * dip) < 0) return false;
        }
        return true;
    }
}
