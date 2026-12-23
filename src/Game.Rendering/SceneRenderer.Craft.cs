using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// Vessels and structures: sun shadows, reflections of the surroundings, and shading.
public sealed partial class SceneRenderer
{
    private const double ShadowReach = 6000;
    private ShaderProgram _mesh = null!, _shadow = null!, _surroundings = null!;
    private GpuTexture _environment = null!; private int _environmentTurn; private bool _wasInside;
    private uint _shadowCompare, _shadowPlain;
    private readonly List<int> _casters = [], _sorted = [];

    private void CreateCraftResources()
    {
        _mesh = ShaderProgram.Graphics(_gl, "mesh.vert", "mesh.frag"); _shadow = ShaderProgram.Graphics(_gl, "shadow.vert", "shadow.frag"); _surroundings = ShaderProgram.Compute(_gl, "environment.comp");
        _environment = new(_gl, TextureTarget.TextureCubeMap, SizedInternalFormat.Rgba16f, 64, 64, levels: 7);
        _gl.CreateSamplers(1, out _shadowCompare); _gl.CreateSamplers(1, out _shadowPlain);
        foreach (uint s in new[] { _shadowCompare, _shadowPlain })
        {
            _gl.SamplerParameter(s, SamplerParameterI.WrapS, (int)GLEnum.ClampToEdge); _gl.SamplerParameter(s, SamplerParameterI.WrapT, (int)GLEnum.ClampToEdge);
            _gl.SamplerParameter(s, SamplerParameterI.MinFilter, (int)(s == _shadowCompare ? GLEnum.Linear : GLEnum.Nearest)); _gl.SamplerParameter(s, SamplerParameterI.MagFilter, (int)(s == _shadowCompare ? GLEnum.Linear : GLEnum.Nearest));
        }
        _gl.SamplerParameter(_shadowCompare, SamplerParameterI.CompareMode, (int)GLEnum.CompareRefToTexture); _gl.SamplerParameter(_shadowCompare, SamplerParameterI.CompareFunc, (int)GLEnum.Lequal);
    }

    /// <summary>One sun-aligned box around everything near enough to cast a visible shadow.</summary>
    /// <returns>Where a camera-relative point lies on the map; and texels, metres covered, 1, depth range in metres. Zero without anything to cast one.</returns>
    private (Matrix4x4 Place, Vector4 Box) FitCraftShadow(in Vec3d eye, in Vec3d toSun, int texels)
    {
        _casters.Clear();
        Vector3 light = CameraRelative.ToRenderDirection(toSun), side = Vector3.Normalize(Vector3.Cross(MathF.Abs(light.Y) < .9f ? Vector3.UnitY : Vector3.UnitX, light)), up = Vector3.Cross(light, side);
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < _meshes.Count; i++)
        {
            var (mesh, material, transform) = _meshes[i]; if (!material.CastsShadow || material.BaseColor.W < 1 || !_bounds.TryGetValue(mesh, out var bounds)) continue;
            if ((transform.Position - eye).Length > ShadowReach) continue;
            float r = bounds.Radius * (float)transform.UniformScale; var c = CameraRelative.ToRenderPosition(transform.Position, eye) + Vector3.Transform(bounds.Center * (float)transform.UniformScale, CameraRelative.ToRenderRotation(transform.Rotation));
            Vector3 p = new(Vector3.Dot(c, side), Vector3.Dot(c, up), -Vector3.Dot(c, light)); min = Vector3.Min(min, p - new Vector3(r)); max = Vector3.Max(max, p + new Vector3(r)); _casters.Add(i);
        }
        if (_casters.Count == 0) return default;
        // Rounding the size up in steps keeps the texel grid from breathing as a craft turns.
        float size = Math.Max(max.X - min.X, max.Y - min.Y) * 1.02f; size = MathF.Pow(1.12f, MathF.Ceiling(MathF.Log(Math.Max(2, size)) / MathF.Log(1.12f))); float depth = max.Z - min.Z + 2, u0 = (min.X + max.X - size) / 2, v0 = (min.Y + max.Y - size) / 2, z0 = min.Z - 1;
        return (new(side.X / size, up.X / size, -light.X / depth, 0, side.Y / size, up.Y / size, -light.Y / depth, 0, side.Z / size, up.Z / size, -light.Z / depth, 0, -u0 / size, -v0 / size, -z0 / depth, 1), new(texels, size, 1, depth));
    }

    private void RenderCraftShadows()
    {
        if (_casters.Count == 0) return;
        Cast(_shadowTarget, _frame.Shadow); if (TwoShadows) Cast(_shadowTarget2 ??= new(_gl, SecondShadowSize, SecondShadowSize, null, SizedInternalFormat.DepthComponent32f), _frame.Shadow2); ResetState();
    }
    private RenderTarget? _shadowTarget2;
    /// <summary>The lesser sun's shadow may be a little softer.</summary>
    private int SecondShadowSize => Math.Min(2048, Settings.ShadowSize);
    private void Cast(RenderTarget target, in Matrix4x4 place)
    {
        target.Bind(); _gl.DepthMask(true); _gl.ClearDepth(1); _gl.Clear(ClearBufferMask.DepthBufferBit); _gl.DepthFunc(DepthFunction.Less); _gl.Disable(EnableCap.CullFace); _gl.Enable(EnableCap.PolygonOffsetFill); _gl.PolygonOffset(1.5f, 2); _shadow.Use();
        foreach (int i in _casters) { var (mesh, _, transform) = _meshes[i]; _shadow.Set("uModelShadow", RenderMath.BuildModelMatrix(transform, _view.Camera.WorldPosition) * place); DrawMeshBuffers(mesh); }
    }

    private void RenderEnvironment()
    {
        var room = _view.Room; var surroundings = For(_surroundings, _host); surroundings.Set("uRoomLamps", room is null ? Vector4.Zero : new Vector4(room.Lamps, 1));
        if (room is not null)
        {
            surroundings.Set("uRoomCeiling", room.Ceiling); surroundings.Set("uRoomWalls", room.Walls); surroundings.Set("uRoomFloor", room.Floor);
            surroundings.Set("uRoomDaylight", room.Daylight); surroundings.Set("uRoomOpening", new Vector4(room.Opening, room.OpeningHalfWidth));
        }
        BindBody(_host); surroundings.Set("uGroundReflect", _host is null ? Vector3.Zero : MeanColor(_host.Look, _host.Altitude)); _environment.BindImage(0);
        // Surroundings change slowly, so at the lowest quality each frame renews half of them.
        bool all = _quality != RenderQuality.Low || _framesSinceCut < 4 || WaitForTerrain || room is not null != _wasInside; _wasInside = room is not null; int half = _environmentTurn++ & 1;
        Dispatch(surroundings, 8, _environment.Width, _environment.Width, all ? 6 : 3, surroundings == _surroundings ? 80 : 150, first: all ? 0 : half * 3); _gl.MemoryBarrier(MemoryBarrierMask.TextureFetchBarrierBit | MemoryBarrierMask.TextureUpdateBarrierBit | MemoryBarrierMask.FramebufferBarrierBit); _environment.GenerateMipmaps();
    }

    private void BindLighting() { _shadowTarget.Depth!.Bind(4); _gl.BindSampler(4, _shadowCompare); _shadowTarget.Depth!.Bind(5); _gl.BindSampler(5, _shadowPlain); _environment.Bind(6); BindRelief();
        if (Twin) { var second = (_shadowTarget2 ?? _shadowTarget).Depth!; second.Bind(7); _gl.BindSampler(7, _shadowCompare); second.Bind(24); _gl.BindSampler(24, _shadowPlain); }
    }

    private void RenderMeshes(bool translucent)
    {
        _sorted.Clear(); for (int i = 0; i < _meshes.Count; i++) if (_meshes[i].Material.BaseColor.W < 1 == translucent) _sorted.Add(i);
        if (_sorted.Count == 0) return;
        var eye = _view.Camera.WorldPosition;
        if (translucent) { _sorted.Sort((a, b) => (_meshes[b].Transform.Position - eye).LengthSquared.CompareTo((_meshes[a].Transform.Position - eye).LengthSquared)); BlendState(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha); _gl.Enable(EnableCap.CullFace); }
        BindBody(_host); BindLighting(); _groundNoise.Bind(2); var program = For(_mesh, _host); program.Use(); bool twin = program != _mesh;
        foreach (int i in _sorted)
        {
            var (mesh, material, transform) = _meshes[i]; program.Set("uModel", RenderMath.BuildModelMatrix(transform, eye)); program.Set("uScale", (float)transform.UniformScale); program.Set("uBase", material.BaseColor);
            program.Set("uSurface", new Vector4((float)material.Finish, material.Metallic, material.Roughness, material.Heat)); program.Set("uEmissive", material.Emissive);
            Vec3d toSun = (_view.SunPosition - transform.Position).Normalized(); program.Set("uMeshSun", new Vector4(CameraRelative.ToRenderDirection(toSun), 1));
            if (twin) program.Set("uMeshSun2", new Vector4(CameraRelative.ToRenderDirection((_view.Suns[_sun2.Index].Position - transform.Position).Normalized()), 1)); program.Set("uHasAlbedo", material.Albedo is null ? 0 : 1); material.Albedo?.Bind(TextureUnit.Texture0);
            DrawMeshBuffers(mesh); _triangles += mesh.IndexCount / 3;
        }
        ResetState();
    }
    private unsafe void DrawMeshBuffers(Mesh mesh) { mesh.Bind(); _gl.DrawElements(PrimitiveType.Triangles, (uint)mesh.IndexCount, DrawElementsType.UnsignedInt, null); _drawCalls++; }

    private void DisposeCraft() { _shadowTarget2?.Dispose(); _mesh.Dispose(); _shadow.Dispose(); _surroundings.Dispose(); _environment.Dispose(); _gl.DeleteSampler(_shadowCompare); _gl.DeleteSampler(_shadowPlain); }
}
