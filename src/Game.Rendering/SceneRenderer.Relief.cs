using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// Shadows that mountains and crater walls throw, and how much sky a valley sees.
public sealed partial class SceneRenderer
{
    private const int MaxRelief = 5;
    private const double FinestRelief = 2048;
    [InlineArray(MaxRelief)] private struct ReliefLevels { private Vector4 _first; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ReliefBlock { internal Vector4 U, V, Z; internal ReliefLevels Level; internal Vector4 Sun; internal int Count, Size, Pad0, Pad1; internal Vector4 Sun2; }

    /// <summary>One square map. <see cref="Exponent"/> gives its size: each step is four times wider.</summary>
    private struct ReliefMap { internal int Exponent; internal double X, Y; internal bool Made; }

    private ShaderProgram _reliefTop = null!, _reliefLight = null!;
    private GpuTexture _reliefHeight = null!, _reliefShade = null!, _reliefBed = null!; private uint _reliefBuffer, _reliefTarget;
    private ReliefMap[] _relief = []; private ReliefBlock _reliefBlock; private Vec3d _reliefAnchor, _reliefEast, _reliefNorth; private double _reliefRadius; private string? _reliefBody; private int _reliefTurn;
    private readonly List<(int Level, int First, int Count)> _reliefDraws = [];

    private unsafe void CreateRelief()
    {
        _reliefTop = ShaderProgram.Graphics(_gl, "relief.vert", "relief.frag"); _reliefLight = ShaderProgram.Compute(_gl, "relief.comp");
        _gl.CreateBuffers(1, out _reliefBuffer); _gl.NamedBufferStorage(_reliefBuffer, (nuint)sizeof(ReliefBlock), null, BufferStorageMask.DynamicStorageBit); _gl.CreateFramebuffers(1, out _reliefTarget); ResetRelief();
    }
    private void ResetRelief()
    {
        _reliefHeight?.Dispose(); _reliefShade?.Dispose(); _reliefBed?.Dispose(); var s = Settings; _relief = new ReliefMap[s.ReliefLevels]; _reliefBody = null;
        _reliefHeight = new(_gl, TextureTarget.Texture2DArray, SizedInternalFormat.R32f, s.ReliefSize, s.ReliefSize, s.ReliefLevels); _reliefBed = new(_gl, TextureTarget.Texture2DArray, SizedInternalFormat.R32f, s.ReliefSize, s.ReliefSize, s.ReliefLevels); _reliefShade = new(_gl, TextureTarget.Texture2DArray, SizedInternalFormat.Rgba16f, s.ReliefSize, s.ReliefSize, s.ReliefLevels);
    }

    /// <summary>Smallest map worth having from a height: its texels should stay about as large as a pixel on the ground.</summary>
    internal static int ReliefExponent(double altitude) => Math.Max(0, (int)Math.Floor(Math.Log(Math.Max(1, altitude) / 2200, 4) + 1));
    internal static double ReliefWidth(int exponent) => FinestRelief * Math.Pow(4, exponent);

    /// <summary>Places the maps under the camera and queues the terrain for those due to be redrawn this frame.</summary>
    private unsafe void PlanRelief()
    {
        _reliefDraws.Clear(); _reliefBlock = default; _reliefBlock.Size = _reliefHeight.Width;
        if (Has(LandscapeFeatures.TerrainShadows) && _host is { Shape.Ground: { } } host && host.Altitude < host.Shape.Radius * 2 && _surfaces.TryGetValue(host.Instance.Name, out var surface) && surface.Ready)
        {
            var planet = host.Instance; double radius = planet.Radius; Vec3d eye = planet.Orientation.Conjugate().Rotate(_view.Camera.WorldPosition - planet.Position), up = eye.Normalized();
            if (_reliefBody != planet.Name || _reliefRadius != radius || Vec3d.Dot(up, _reliefAnchor) < .9945)
            {
                _reliefBody = planet.Name; _reliefRadius = radius; _reliefAnchor = up; _reliefEast = Vec3d.Cross(Math.Abs(up.Y) < .99 ? Vec3d.UnitY : Vec3d.UnitX, up).Normalized(); _reliefNorth = Vec3d.Cross(up, _reliefEast); Array.Clear(_relief);
            }
            double x = Vec3d.Dot(eye, _reliefEast), y = Vec3d.Dot(eye, _reliefNorth), z = Vec3d.Dot(eye, _reliefAnchor) - radius; Vector4 Axis(Vec3d axis, double offset) => new(CameraRelative.ToRenderDirection(planet.Orientation.Rotate(axis)), (float)offset);
            _reliefBlock.U = Axis(_reliefEast, x); _reliefBlock.V = Axis(_reliefNorth, y); _reliefBlock.Z = Axis(_reliefAnchor, z);
            Vector4 Sun(Vec3d position, double size)
            {
                Vec3d sun = planet.Orientation.Conjugate().Rotate((position - planet.Position).Normalized()); double blur = 2.2 * size / Math.Max(1, (position - planet.Position).Length);
                return new((float)Vec3d.Dot(sun, _reliefEast), (float)Vec3d.Dot(sun, _reliefNorth), (float)Vec3d.Dot(sun, _reliefAnchor), (float)Math.Max(.004, blur));
            }
            _reliefBlock.Sun = Sun(_view.SunPosition, _view.SunRadius); if (host.Twin) { var second = _view.Suns[host.Sun2.Index]; _reliefBlock.Sun2 = Sun(second.Position, second.Radius); }

            int n = _relief.Length, first = ReliefExponent(host.Altitude); while (first > 0 && ReliefWidth(first) > radius) first--;
            int levels = 1; while (levels < n && ReliefWidth(first + levels - 1) < radius * 1.1) levels++; _reliefBlock.Count = levels; bool planned = false; _reliefTurn++;
            for (int i = levels - 1; i >= 0; i--)
            {
                int slot = (first + i) % n; ref var map = ref _relief[slot]; double width = ReliefWidth(first + i), texel = width / _reliefBlock.Size, miss = Math.Max(Math.Abs(map.X - x), Math.Abs(map.Y - y));
                bool wrong = !map.Made || map.Exponent != first + i || miss > width * .16, due = _reliefTurn % levels == i;
                if (wrong || due && !planned || WaitForTerrain)
                {
                    planned |= due; map = new() { Exponent = first + i, X = Math.Round(x / texel) * texel, Y = Math.Round(y / texel) * texel, Made = true };
                    int from = _commands.Count; AddRelief(host, surface.Visible, map, width); AddRelief(host, surface.Hidden, map, width); _reliefDraws.Add((i, from, _commands.Count - from));
                }
                _reliefBlock.Level[i] = new((float)map.X, (float)map.Y, (float)(1 / width), slot);
            }
        }
        else _reliefBody = null;
    }
    private void AddRelief(BodyFrame body, List<SurfaceTile> tiles, in ReliefMap map, double width)
    {
        foreach (var tile in tiles)
        {
            double reach = width / 2 + tile.BoundRadius; if (Math.Abs(Vec3d.Dot(tile.Origin, _reliefEast) - map.X) > reach || Math.Abs(Vec3d.Dot(tile.Origin, _reliefNorth) - map.Y) > reach || Vec3d.Dot(tile.Direction, _reliefAnchor) < 0) continue;
            AddTile(body, tile);
        }
    }

    private unsafe void RenderRelief()
    {
        fixed (ReliefBlock* p = &_reliefBlock) _gl.NamedBufferSubData(_reliefBuffer, 0, (nuint)sizeof(ReliefBlock), p);
        _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 2, _reliefBuffer); if (_reliefDraws.Count == 0) return;
        ResetState(); BindBody(_host); _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _reliefTarget); _gl.Viewport(0, 0, (uint)_reliefHeight.Width, (uint)_reliefHeight.Height);
        _gl.Disable(EnableCap.DepthTest); _gl.Disable(EnableCap.CullFace); _gl.Enable(EnableCap.Blend); _gl.BlendFunc(BlendingFactor.One, BlendingFactor.One); _gl.BlendEquation(BlendEquationModeEXT.Max); _gl.ClearColor(-1e9f, 0, 0, 0);
        // The bed of a sea goes into a map of its own: the light walks over the heights thousands of times, and should not have to carry it along.
        bool bed = _host!.Look.Ocean is not null; _gl.NamedFramebufferDrawBuffers(_reliefTarget, bed ? 2u : 1u, [ColorBuffer.ColorAttachment0, ColorBuffer.ColorAttachment1]);
        foreach (var (level, first, count) in _reliefDraws)
        {
            var at = _reliefBlock.Level[level]; _gl.NamedFramebufferTextureLayer(_reliefTarget, FramebufferAttachment.ColorAttachment0, _reliefHeight.Handle, 0, (int)at.W); _gl.NamedFramebufferTextureLayer(_reliefTarget, FramebufferAttachment.ColorAttachment1, _reliefBed.Handle, 0, (int)at.W); _gl.Clear(ClearBufferMask.ColorBufferBit);
            BindTiles(); _reliefTop.Set("uTarget", at); _reliefTop.Set("uFrozen", new Vector2(_host!.Look.Ocean?.LevelMeters ?? 0, FreezesBelow(_host))); _reliefTop.Use(); DrawTiles(first, count);
            if (at.Z >= .9 / FinestRelief && _shadowBatches > 0) { _scatterTop.Set("uTarget", at); DrawScatter(_scatterTop, 0, _shadowBatches); }
        }
        _gl.BlendEquation(BlendEquationModeEXT.FuncAdd); _gl.Disable(EnableCap.Blend); _gl.ClearColor(0, 0, 0, 1); _gl.MemoryBarrier(MemoryBarrierMask.TextureFetchBarrierBit); _gl.TextureBarrier();
        _reliefHeight.Bind(17); _reliefShade.BindImage(0); var effort = Settings.ReliefEffort; var light = For(_reliefLight, _host); light.Set("uEffort", effort.Sun, effort.Around, effort.Out); int size = _reliefHeight.Width;
        foreach (var (level, _, _) in _reliefDraws) { light.Set("uLevel", level); Dispatch(light, 8, size, size, 1, ReliefReads(_quality) + (light == _reliefLight ? 0 : effort.Sun)); }
        _gl.MemoryBarrier(MemoryBarrierMask.TextureFetchBarrierBit); ResetState();
    }
    private void BindRelief() { _reliefBed.Bind(30); _reliefHeight.Bind(17); _reliefShade.Bind(18); }

    private void DisposeRelief() { _reliefTop.Dispose(); _reliefLight.Dispose(); _reliefHeight.Dispose(); _reliefShade.Dispose(); _reliefBed.Dispose(); _gl.DeleteBuffer(_reliefBuffer); _gl.DeleteFramebuffer(_reliefTarget); }
}
