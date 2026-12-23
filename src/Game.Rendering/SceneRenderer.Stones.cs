using System;
using System.Numerics;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// Shadows of loose stones on the ground. Without them a stone hovers, whatever its light.
public sealed partial class SceneRenderer
{
    /// <summary>Half the width of the two maps in metres: around the feet, and out to where a boulder is a few pixels.</summary>
    private static readonly double[] StoneReach = [30, 250];
    /// <summary>One map seen from the sun. It is kept until the camera, the sun or the stones have moved.</summary>
    private struct StoneMap { internal bool Made; internal Vec3d Centre, Side, Up, Sun; internal double Tall, Deep; internal long Stones; internal int First, Count; }

    private ShaderProgram _stoneShadow = null!; private GpuTexture? _stoneMaps; private uint _stoneTarget; private readonly StoneMap[] _stones = new StoneMap[StoneReach.Length]; private readonly Vector4[] _stoneAxes = new Vector4[StoneReach.Length * 3]; private bool _stonesShown; private string? _stoneBody;

    private void CreateStoneShadows() { _stoneShadow = ShaderProgram.Graphics(_gl, "scattershadow.vert", "shadow.frag"); _gl.CreateFramebuffers(1, out _stoneTarget); _gl.NamedFramebufferDrawBuffer(_stoneTarget, ColorBuffer.None); _gl.NamedFramebufferReadBuffer(_stoneTarget, ColorBuffer.None); ResetStoneShadows(); }
    private void ResetStoneShadows()
    {
        _stoneMaps?.Dispose(); _stoneMaps = null; int size = Settings.StoneShadows; if (size == 0) return; Array.Clear(_stones);
        _stoneMaps = new(_gl, TextureTarget.Texture2DArray, SizedInternalFormat.DepthComponent32f, size, size, StoneReach.Length); _gl.TextureParameter(_stoneMaps.Handle, TextureParameterName.TextureCompareMode, (int)GLEnum.CompareRefToTexture); _gl.TextureParameter(_stoneMaps.Handle, TextureParameterName.TextureCompareFunc, (int)GLEnum.Lequal);
    }
    private void ForgetStoneShadows() { _stonesShown = false; for (int i = 0; i < _stones.Length; i++) _stones[i].Count = 0; }

    /// <summary>Places the maps on the ground below the camera and queues the stones for those that are out of date.</summary>
    private void PlanStoneShadows(BodyFrame host, double scale)
    {
        var planet = host.Instance; if (_stoneMaps is null || host.Look.Boulders <= 0 || host.Altitude > StoneReach[1] * 2 || !Has(LandscapeFeatures.TerrainShadows)) return;
        var toBody = planet.Orientation.Conjugate(); Vec3d eye = toBody.Rotate(_view.Camera.WorldPosition - planet.Position), up = eye.Normalized(), sun = toBody.Rotate((_view.SunPosition - _view.Camera.WorldPosition).Normalized()); double height = Vec3d.Dot(sun, up); if (height < .02) return;
        if (_stoneBody != planet.Name) { _stoneBody = planet.Name; Array.Clear(_stones); }
        double ground = planet.Radius + host.Shape.Ground!.Sample(up, 0).Height, above = Math.Max(0, eye.Length - ground); Vec3d below = up * ground; long clearing = _view.Clearing.Radius > 0 ? (long)Math.Round((_view.Clearing.Position - planet.Position).Length * 4) : 0; _stonesShown = true;
        for (int i = 0; i < _stones.Length; i++)
        {
            ref var map = ref _stones[i]; double reach = StoneReach[i]; bool far = i > 0; long stones = clearing; int first = _batches.Count;
            bool moved = !map.Made || WaitForTerrain || (map.Centre - below).Length > reach * .22 || (map.Sun - sun).Length > .003;
            foreach (var ((layer, _), patch) in _patches)
                if (patch.LastUsed == _terrainFrame && !patch.Stale && (layer < 2 || !far) && (patch.Origin - below).Length < reach * 1.5 + patch.Bound) stones = unchecked(stones * 31 + patch.Slot * 7 + patch.Edition);
            if (moved || stones != map.Stones)
            {
                // The map lies square to the sunlight, so along the ground it reaches farther the lower the sun stands. Cut it to fit.
                if (moved) { map.Centre = below; map.Sun = sun; map.Side = Vec3d.Cross(sun, up).Length is > 1e-3 ? Vec3d.Cross(sun, up).Normalized() : Vec3d.Cross(sun, Math.Abs(sun.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized(); map.Up = Vec3d.Cross(map.Side, sun); map.Tall = reach * Math.Min(1, height + .28); map.Deep = reach * 3 + 60; }
                map.Made = true; map.Stones = stones;
                foreach (var ((layer, _), patch) in _patches)
                {
                    if (patch.LastUsed != _terrainFrame || patch.Stale || layer == 2 && far || (patch.Origin - below).Length > reach * 1.5 + patch.Bound) continue; double full = ScatterLayer.All[layer].Reach * (layer == 0 ? Math.Sqrt(scale) : scale), near = Math.Max(0, (patch.Origin - eye).Length - patch.Bound), kept = Math.Min(1, 1 / (1 + 9 * near * near / (full * full)) + .04); if (near > full) continue; int at = patch.Slot * ScatterPatchData.Capacity;
                    for (int kind = 0; kind < patch.Counts.Length; at += patch.Counts[kind++])
                    {
                        if (patch.Counts[kind] == 0 || !ScatterPatchData.IsStone((ScatterKind)kind)) continue; int count = Math.Min(patch.Counts[kind], (int)Math.Ceiling(patch.Counts[kind] * kept) + 2); var shape = _farShapes[ScatterMeshes.StoneIndex((ScatterKind)kind, host.Look.Stones.Shape)];
                        _batches.Add(new() { Origin = new(CameraRelative.ToRenderDirection(planet.Orientation.Rotate(patch.Origin - eye)), (float)full), Body = new(CameraRelative.ToRenderDirection(patch.Origin / 1000), kind) });
                        _scatterCommands.Add(new() { Count = (uint)shape.IndexCount, Instances = (uint)count, FirstIndex = (uint)shape.FirstIndex, BaseVertex = shape.BaseVertex, BaseInstance = (uint)at });
                    }
                }
                map.First = first; map.Count = _batches.Count - first; if (map.Count == 0) map.Made = false;
            }
            Vec3d offset = eye - map.Centre; Vector4 Axis(Vec3d axis, double half) => new(CameraRelative.ToRenderDirection(planet.Orientation.Rotate(axis) * (.5 / half)), (float)(.5 + .5 * Vec3d.Dot(offset, axis) / half));
            _stoneAxes[i * 3] = Axis(map.Side, reach); _stoneAxes[i * 3 + 1] = Axis(map.Up, map.Tall); _stoneAxes[i * 3 + 2] = Axis(-map.Sun, map.Deep);
        }
    }

    private void RenderStoneShadows()
    {
        if (_stoneMaps is null) return;
        for (int i = 0; i < _stones.Length; i++)
        {
            if (_stones[i].Count == 0) continue; BindBody(_host); _gl.NamedFramebufferTextureLayer(_stoneTarget, FramebufferAttachment.DepthAttachment, _stoneMaps.Handle, 0, i); _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _stoneTarget); _gl.Viewport(0, 0, (uint)_stoneMaps.Width, (uint)_stoneMaps.Height);
            _gl.DepthMask(true); _gl.ClearDepth(1); _gl.Clear(ClearBufferMask.DepthBufferBit); _gl.DepthFunc(DepthFunction.Less); _gl.Disable(EnableCap.CullFace); _stoneShadow.Set("uTarget", _stoneAxes.AsSpan(i * 3, 3)); DrawScatter(_stoneShadow, _stones[i].First, _stones[i].Count);
        }
        ResetState();
    }
    /// <summary>Hands the maps to a ground shader; other bodies than the one below have none.</summary>
    private void SetStoneShadows(ShaderProgram program, bool here)
    {
        bool any = here && _stonesShown && _stoneMaps is not null; program.Set("uStoneInfo", new Vector4(any ? _stones.Length : 0, any ? 1f / _stoneMaps!.Width : 0, 0, 0)); if (any) { program.Set("uStoneMap", _stoneAxes); _stoneMaps!.Bind(23); }
    }
    private void DisposeStoneShadows() { _stoneShadow.Dispose(); _stoneMaps?.Dispose(); _gl.DeleteFramebuffer(_stoneTarget); }
}
