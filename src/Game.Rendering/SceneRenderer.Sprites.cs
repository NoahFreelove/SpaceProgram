using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// Instanced particles plus the resources sprites and plumes share: a tiling 3D
// noise volume and a readable copy of the scene depth for soft intersections.
public sealed partial class SceneRenderer
{
    /// <summary>Hard cap per frame; the farthest particles beyond it are dropped.</summary>
    public const int MaxSprites = 8192;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpriteInstance { public Vector4 Center, Color, Axis, Params; }

    private readonly List<(Vec3d Head, Vec3d Tail, float Radius, Vector4 Color)> _streaks = [];
    private readonly SpriteInstance[] _spriteQueue = new SpriteInstance[MaxSprites], _spriteSorted = new SpriteInstance[MaxSprites];
    private readonly ushort[] _spriteKeys = new ushort[MaxSprites];
    private int[] _spriteOrder = new int[MaxSprites], _spriteSwap = new int[MaxSprites];
    private readonly int[] _radix = new int[257];
    private FxProgram? _spriteProgram;
    private uint _spriteVao, _spriteVbo, _fxNoise, _fxDepth, _fxDepthFbo;
    private int _fxWidth, _fxHeight, _spriteCount, _spriteDrawn;
    private bool _fxReady, _fxLdr;
    private Matrix4x4 _fxView, _fxProjection;

    /// <summary>Motion-stretched additive spark from <paramref name="tail"/> to <paramref name="head"/>.</summary>
    public void DrawStreak(in Vec3d head, in Vec3d tail, float radius, Vector4 color) => _streaks.Add((head, tail, radius, color));

    private unsafe void InitSprites()
    {
        _spriteProgram = new(_gl, SpriteVertex, SpriteFragment);
        _sprites.EnsureCapacity(MaxSprites); _streaks.EnsureCapacity(1024); _spriteVao = _gl.GenVertexArray(); _spriteVbo = _gl.GenBuffer();
        _gl.BindVertexArray(_spriteVao); _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _spriteVbo);
        _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(MaxSprites * sizeof(SpriteInstance)), null, BufferUsageARB.StreamDraw);
        for (uint i = 0; i < 4; i++)
        {
            _gl.EnableVertexAttribArray(i); _gl.VertexAttribDivisor(i, 1);
            _gl.VertexAttribPointer(i, 4, VertexAttribPointerType.Float, false, (uint)sizeof(SpriteInstance), (void*)(i * 16));
        }
        _gl.BindVertexArray(0);
        byte[] noise = FxNoise.Build();
        _fxNoise = _gl.GenTexture(); _gl.BindTexture(TextureTarget.Texture3D, _fxNoise);
        fixed (byte* data = noise)
            _gl.TexImage3D(TextureTarget.Texture3D, 0, InternalFormat.Rgba8, FxNoise.Size, FxNoise.Size, FxNoise.Size, 0, PixelFormat.Rgba, PixelType.UnsignedByte, data);
        _gl.GenerateMipmap(TextureTarget.Texture3D);
        _gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        _gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.BindTexture(TextureTarget.Texture3D, 0);
    }

    private void DisposeSprites()
    {
        _spriteProgram?.Dispose(); _gl.DeleteVertexArray(_spriteVao); _gl.DeleteBuffer(_spriteVbo); _gl.DeleteTexture(_fxNoise);
        if (_fxDepth != 0) { _gl.DeleteTexture(_fxDepth); _gl.DeleteFramebuffer(_fxDepthFbo); }
    }

    /// <summary>Draws whatever <see cref="RenderPlumes"/> left in front of the exhaust. Call after it.</summary>
    private void RenderSprites()
    {
        if (_sprites.Count > 0 || _streaks.Count > 0 || _fxReady)
        {
            BeginFx(); DrawSpriteRange(_spriteDrawn, _spriteCount - _spriteDrawn); EndFx();
        }
        _streaks.Clear(); _fxReady = false;
    }

    private unsafe void DrawSpriteRange(int first, int count)
    {
        if (count <= 0) return;
        var p = _spriteProgram!; p.Use(); BindFxInputs(p);
        Vector3 sun = Vector3.TransformNormal(CameraRelative.ToRenderDirection((_view.SunPosition - _view.Camera.WorldPosition).Normalized()), _fxView);
        _gl.Uniform3(p["uSun"], sun.X, sun.Y, sun.Z);
        _gl.BindVertexArray(_spriteVao); _gl.Disable(EnableCap.CullFace); _gl.Enable(EnableCap.DepthTest);
        _gl.DrawArraysInstancedBaseInstance(PrimitiveType.TriangleStrip, 0, 4, (uint)count, (uint)first);
        _gl.BindVertexArray(0);
    }

    // ---- shared per-frame effect state ----------------------------------

    private (bool Blend, bool Cull, bool Depth, bool Write) _fxSaved;

    private void BeginFx()
    {
        _fxSaved = (_gl.IsEnabled(EnableCap.Blend), _gl.IsEnabled(EnableCap.CullFace), _gl.IsEnabled(EnableCap.DepthTest), _gl.GetBoolean(GetPName.DepthWritemask));
        if (!_fxReady)
        {
            var camera = _view.Camera;
            _fxView = RenderMath.BuildViewMatrix(camera.WorldOrientation);
            _fxProjection = RenderMath.BuildInfiniteReversedZProjection(camera.VerticalFovRadians, (double)Width / Height, camera.NearPlaneMeters);
            CopySceneDepth(); QueueSprites(); _fxReady = true;
        }
        // Premultiplied output lets glow and smoke share one sorted draw.
        _gl.Enable(EnableCap.Blend); _gl.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha); _gl.DepthMask(false);
    }

    private void EndFx()
    {
        if (!_fxSaved.Blend) _gl.Disable(EnableCap.Blend);
        if (_fxSaved.Cull) _gl.Enable(EnableCap.CullFace); else _gl.Disable(EnableCap.CullFace);
        if (_fxSaved.Depth) _gl.Enable(EnableCap.DepthTest); else _gl.Disable(EnableCap.DepthTest);
        _gl.DepthMask(_fxSaved.Write);
        _gl.ActiveTexture(TextureUnit.Texture1); _gl.BindTexture(TextureTarget.Texture2D, 0);
        _gl.ActiveTexture(TextureUnit.Texture0); _gl.BindTexture(TextureTarget.Texture3D, 0); _gl.UseProgram(0);
    }

    private void BindFxInputs(FxProgram p)
    {
        p.Matrix("uView", _fxView); p.Matrix("uProj", _fxProjection);
        _gl.Uniform1(p["uNear"], (float)_view.Camera.NearPlaneMeters);
        _gl.Uniform1(p["uLdr"], _fxLdr ? 1 : 0);
        // The noise tiles every unit, so every rate used in the shaders is a multiple of 1/512.
        _gl.Uniform1(p["uTime"], (float)(_view.TimeSeconds % 512));
        _gl.Uniform1(p["uNoise"], 0); _gl.Uniform1(p["uDepth"], 1);
        _gl.ActiveTexture(TextureUnit.Texture1); _gl.BindTexture(TextureTarget.Texture2D, _fxDepth);
        _gl.ActiveTexture(TextureUnit.Texture0); _gl.BindTexture(TextureTarget.Texture3D, _fxNoise);
    }

    private unsafe void CopySceneDepth()
    {
        int scene = _gl.GetInteger(GetPName.DrawFramebufferBinding), read = _gl.GetInteger(GetPName.ReadFramebufferBinding);
        Span<int> viewport = stackalloc int[4]; _gl.GetInteger(GetPName.Viewport, viewport);
        int w = viewport[2], h = viewport[3];
        if (w != _fxWidth || h != _fxHeight || _fxDepth == 0)
        {
            if (_fxDepth != 0) { _gl.DeleteTexture(_fxDepth); _gl.DeleteFramebuffer(_fxDepthFbo); }
            // A depth blit needs an identical format, so mirror the scene's packing.
            _gl.GetFramebufferAttachmentParameter(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.DepthAttachment, FramebufferAttachmentParameterName.StencilSize, out int stencil);
            _gl.GetFramebufferAttachmentParameter(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0, FramebufferAttachmentParameterName.ComponentType, out int component);
            _fxLdr = component != (int)GLEnum.Float;
            _fxDepth = _gl.GenTexture(); _gl.BindTexture(TextureTarget.Texture2D, _fxDepth);
            if (stencil > 0) _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Depth32fStencil8, (uint)w, (uint)h, 0, PixelFormat.DepthStencil, (PixelType)GLEnum.Float32UnsignedInt248Rev, null);
            else _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.DepthComponent32f, (uint)w, (uint)h, 0, PixelFormat.DepthComponent, PixelType.Float, null);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            _gl.BindTexture(TextureTarget.Texture2D, 0);
            _fxDepthFbo = _gl.GenFramebuffer(); _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _fxDepthFbo);
            _gl.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, stencil > 0 ? FramebufferAttachment.DepthStencilAttachment : FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, _fxDepth, 0);
            _gl.DrawBuffer(DrawBufferMode.None); (_fxWidth, _fxHeight) = (w, h);
        }
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, (uint)scene); _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _fxDepthFbo);
        _gl.BlitFramebuffer(viewport[0], viewport[1], viewport[0] + w, viewport[1] + h, 0, 0, w, h, (uint)ClearBufferMask.DepthBufferBit, GLEnum.Nearest);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, (uint)scene); _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, (uint)read);
    }

    private unsafe void QueueSprites()
    {
        var camera = _view.Camera; _spriteCount = _spriteDrawn = 0;
        Vector3 forward = CameraRelative.ToRenderDirection(camera.WorldOrientation.Rotate(-Vec3d.UnitZ));
        float pixelsPerRadian = (float)(Height / (2 * Math.Tan(camera.VerticalFovRadians / 2)));
        void Add(Vector3 center, float radius, float minPixels, Vector4 color, Vector4 axis, Vector4 parameters)
        {
            float depth = Vector3.Dot(center, forward), reach = radius + new Vector3(axis.X, axis.Y, axis.Z).Length();
            if (depth < -reach || _spriteCount == MaxSprites || (color.W <= .002f && parameters.Y == 0)) return;
            float scale = pixelsPerRadian / Math.Max(depth, .05f);
            if (radius * scale < minPixels) radius = minPixels / scale;
            if (reach * scale < .25f) return;
            // Far to near on a log scale: 1 cm to ~10^7 m fits sixteen bits with 0.05% steps.
            _spriteKeys[_spriteCount] = (ushort)(65535 - Math.Clamp((MathF.Log2(Math.Max(depth, .01f)) + 7) * 2100, 0, 65535));
            _spriteQueue[_spriteCount++] = new() { Center = new(center, radius), Color = color, Axis = axis, Params = parameters };
        }
        foreach (ref readonly var item in CollectionsMarshal.AsSpan(_sprites))
        {
            var s = item.Sprite;
            Add(CameraRelative.ToRenderPosition(s.Position, camera.WorldPosition), s.Radius, s.MinPixels, s.Color, new(0, 0, 0, s.Rotation),
                new((float)s.Shape, item.Blend == SpriteBlend.Additive ? 1 : 0, s.Rotation * .6180f, 0));
        }
        foreach (ref readonly var s in CollectionsMarshal.AsSpan(_streaks))
        {
            Vector3 head = CameraRelative.ToRenderPosition(s.Head, camera.WorldPosition), tail = CameraRelative.ToRenderPosition(s.Tail, camera.WorldPosition);
            Add((head + tail) / 2, s.Radius, .7f, s.Color, new((head - tail) / 2, 0), new(5, 1, 0, 0));
        }
        SortSprites();
        if (_spriteCount == 0) return;
        for (int i = 0; i < _spriteCount; i++) _spriteSorted[i] = _spriteQueue[_spriteOrder[i]];
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _spriteVbo);
        _gl.InvalidateBufferData(_spriteVbo);
        fixed (SpriteInstance* data = _spriteSorted) _gl.BufferSubData(BufferTargetARB.ArrayBuffer, 0, (nuint)(_spriteCount * sizeof(SpriteInstance)), data);
    }

    private void SortSprites()
    {
        for (int i = 0; i < _spriteCount; i++) _spriteOrder[i] = i;
        for (int shift = 0; shift < 16; shift += 8)
        {
            Array.Clear(_radix);
            for (int i = 0; i < _spriteCount; i++) _radix[(_spriteKeys[i] >> shift & 255) + 1]++;
            for (int i = 0; i < 256; i++) _radix[i + 1] += _radix[i];
            for (int i = 0; i < _spriteCount; i++) { int k = _spriteOrder[i]; _spriteSwap[_radix[_spriteKeys[k] >> shift & 255]++] = k; }
            (_spriteOrder, _spriteSwap) = (_spriteSwap, _spriteOrder);
        }
    }

    /// <summary>Draws the sprites behind <paramref name="depth"/> metres so exhaust can be composited over them.</summary>
    private void DrawSpritesBehind(float depth)
    {
        int key = 65535 - (int)Math.Clamp((MathF.Log2(Math.Max(depth, .01f)) + 7) * 2100, 0, 65535), n = _spriteDrawn;
        while (n < _spriteCount && _spriteKeys[_spriteOrder[n]] < key) n++;
        DrawSpriteRange(_spriteDrawn, n - _spriteDrawn); _spriteDrawn = n;
    }

    private const string FxCommon = """
        #version 460 core
        uniform mat4 uView, uProj;
        uniform float uNear, uTime;
        uniform int uLdr;
        uniform sampler3D uNoise;
        uniform sampler2D uDepth;
        // Reversed-Z with an infinite far plane: view distance is near / depth.
        float sceneDistance() { float d = texelFetch(uDepth, ivec2(gl_FragCoord.xy), 0).r; return d > 0.0 ? uNear / d : 1e30; }
        // Only used when the target cannot hold HDR; a floating point target is tone mapped later.
        vec3 present(vec3 c) { return uLdr == 1 ? 1.0 - exp(-c * 0.8) : c; }
        """;

    private const string SpriteVertex = """
        #version 460 core
        layout (location = 0) in vec4 aCenter;  // camera-relative, radius
        layout (location = 1) in vec4 aColor;
        layout (location = 2) in vec4 aAxis;    // half length of a streak, rotation
        layout (location = 3) in vec4 aParams;  // shape, additive, seed
        uniform mat4 uView, uProj;
        out vec2 vUv;
        out vec2 vDisk;
        out float vDistance;
        flat out vec4 vColor;
        flat out vec4 vParams;
        flat out float vRadius;
        void main()
        {
            vec2 corner = vec2((gl_VertexID & 1) != 0 ? 1.0 : -1.0, (gl_VertexID & 2) != 0 ? 1.0 : -1.0);
            vec3 c = (uView * vec4(aCenter.xyz, 1.0)).xyz, axis = mat3(uView) * aAxis.xyz, p;
            float len = length(axis);
            if (len > 1e-5)
            {
                vec3 dir = axis / len, side = cross(dir, normalize(-c));
                side = length(side) > 1e-3 ? normalize(side) : vec3(1, 0, 0);
                p = c + dir * corner.y * (len + aCenter.w) + side * corner.x * aCenter.w;
                vDisk = corner;
            }
            else
            {
                float s = sin(aAxis.w), k = cos(aAxis.w);
                vDisk = mat2(k, s, -s, k) * corner;
                p = c + vec3(vDisk * aCenter.w, 0.0);
            }
            vUv = corner; vDistance = -p.z; vColor = aColor; vParams = aParams; vRadius = aCenter.w;
            gl_Position = uProj * vec4(p, 1.0);
        }
        """;

    private const string SpriteFragment = FxCommon + "\n" + """
        in vec2 vUv;
        in vec2 vDisk;
        in float vDistance;
        flat in vec4 vColor;
        flat in vec4 vParams;
        flat in float vRadius;
        uniform vec3 uSun;   // view space
        out vec4 fragColor;
        void main()
        {
            int shape = int(vParams.x + 0.5);
            float r = length(vDisk), a = 0.0;
            vec3 rgb = vColor.rgb;
            if (shape == 1)
            {
                if (r >= 1.0) discard;
                vec3 q = vec3(vUv * 0.21, uTime * 0.015625) + fract(vec3(0.71, 1.37, 2.11) * vParams.z);
                vec4 n = texture(uNoise, q);
                float fine = texture(uNoise, q * 3.0 + 0.37).g;
                float billow = n.r * 0.62 + fine * 0.38;
                float edge = 1.0 - r * r;
                a = smoothstep(0.02, 0.62, edge * 1.25 + (billow - 0.62) * 1.5) * smoothstep(0.0, 0.25, edge);
                float hot = smoothstep(1.9, 3.2, max(rgb.r, rgb.g));
                vec3 normal = normalize(vec3(vDisk, sqrt(max(edge, 0.0)) + 0.25) + (n.gba - 0.5) * vec3(1.1, 1.1, 0.4));
                float wrap = clamp(dot(normal, uSun) * 0.6 + 0.45, 0.0, 1.0);
                float toward = texture(uNoise, q + vec3(uSun.xy * 0.05, 0.0)).r;
                float light = mix(0.62, 1.34, wrap) * clamp(1.0 + (n.r - toward) * 1.5, 0.62, 1.35) * mix(0.80, 1.10, billow);
                float heat = clamp(edge * 0.75 + (billow - 0.5) * 1.4, 0.0, 1.0);
                rgb = mix(rgb * light, rgb * vec3(pow(heat, 1.4) * 1.3 + 0.02, heat * heat * 1.15 + 0.012, heat * heat * heat + 0.01) * 1.3, hot);
            }
            else if (shape == 2) { a = exp(-r * r * 9.0) * step(r, 1.0); rgb *= 1.0 + 2.0 * exp(-r * r * 40.0); }
            else if (shape == 3) { float d = (r - 0.82) / 0.09; a = exp(-d * d) * step(r, 1.0); }
            else if (shape == 4)
            {
                vec2 k = abs(vDisk);
                a = exp(-r * r * 30.0) + 0.09 * exp(-r * 4.0) * pow(max(1.0 - r * r, 0.0), 3.0)
                  + 0.25 * (exp(-k.y * 90.0) * exp(-k.x * 5.0) + exp(-k.x * 90.0) * exp(-k.y * 7.0)) * (1.0 - smoothstep(0.6, 1.0, r));
            }
            else if (shape == 5) { float x = vDisk.x; a = exp(-x * x * 6.0) * smoothstep(-1.0, 0.6, vDisk.y) * (1.0 - smoothstep(0.85, 1.0, vDisk.y)); }
            else { a = exp(-r * r * 3.5) - 0.03; }
            a = clamp(a, 0.0, 1.0) * vColor.a;
            if (shape != 4)
            {
                float behind = sceneDistance() - vDistance;
                a *= clamp(behind / (vRadius * (shape == 1 ? 0.55 : 0.2) + 0.01), 0.0, 1.0);
            }
            if (shape == 1) a *= smoothstep(0.1, 1.0, vDistance / max(vRadius, 0.2));
            if (a < 0.002) discard;
            fragColor = vec4(present(rgb) * a, a * (1.0 - vParams.y));
        }
        """;

    /// <summary>Linked program with a small uniform cache.</summary>
    private sealed class FxProgram : IDisposable
    {
        private readonly GL _gl; private readonly uint _id; private readonly Dictionary<string, int> _uniforms = new(StringComparer.Ordinal);
        internal FxProgram(GL gl, string vertex, string fragment)
        {
            _gl = gl; _id = gl.CreateProgram();
            uint Stage(ShaderType type, string source)
            {
                uint s = gl.CreateShader(type); gl.ShaderSource(s, source); gl.CompileShader(s);
                if (gl.GetShader(s, ShaderParameterName.CompileStatus) == 0) throw new InvalidOperationException($"{type}: {gl.GetShaderInfoLog(s)}");
                gl.AttachShader(_id, s); return s;
            }
            uint v = Stage(ShaderType.VertexShader, vertex), f = Stage(ShaderType.FragmentShader, fragment);
            gl.LinkProgram(_id);
            if (gl.GetProgram(_id, ProgramPropertyARB.LinkStatus) == 0) throw new InvalidOperationException("Link: " + gl.GetProgramInfoLog(_id));
            gl.DeleteShader(v); gl.DeleteShader(f);
        }
        internal int this[string name] => _uniforms.TryGetValue(name, out int location) ? location : _uniforms[name] = _gl.GetUniformLocation(_id, name);
        internal void Use() => _gl.UseProgram(_id);
        internal unsafe void Matrix(string name, Matrix4x4 value) => _gl.UniformMatrix4(this[name], 1, false, (float*)&value);
        public void Dispose() => _gl.DeleteProgram(_id);
    }
}

/// <summary>Tiling 3D noise: R billowy, G cellular detail, B and A smooth.</summary>
internal static class FxNoise
{
    internal const int Size = 64;

    internal static byte[] Build()
    {
        var data = new byte[Size * Size * Size * 4];
        Parallel.For(0, Size, z =>
        {
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    var p = new Vector3(x, y, z) / Size;
                    float smooth = Fbm(p, 4, 1), cells = Cells(p, 4) * .6f + Cells(p, 8) * .28f + Cells(p, 16) * .12f;
                    float billow = Math.Clamp((smooth - (1 - cells) * .45f) * 1.7f, 0, 1);
                    int i = ((z * Size + y) * Size + x) * 4;
                    data[i] = Byte(billow); data[i + 1] = Byte(Cells(p, 8) * .65f + Cells(p, 16) * .35f); data[i + 2] = Byte(Fbm(p, 8, 7)); data[i + 3] = Byte(Fbm(p, 4, 19));
                }
        });
        return data;
    }
    private static byte Byte(float v) => (byte)(Math.Clamp(v, 0, 1) * 255);

    private static uint Hash(int x, int y, int z, int seed)
    { uint h = (uint)(x * 374761393 + y * 668265263 + z * 1274126177 + seed * 1431655765); h = (h ^ h >> 13) * 1274126177; return h ^ h >> 16; }

    private static float Fbm(Vector3 p, int period, int seed)
    {
        float sum = 0, amplitude = .5f;
        for (int i = 0; i < 4; i++, period *= 2, amplitude *= .5f) sum += amplitude * Gradient(p * period, period, seed + i);
        return Math.Clamp(.5f + sum * .95f, 0, 1);
    }

    private static float Gradient(Vector3 p, int period, int seed)
    {
        int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z); var f = p - new Vector3(x, y, z);
        static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);
        float u = Fade(f.X), v = Fade(f.Y), w = Fade(f.Z);
        float Corner(int i, int j, int k)
        {
            uint h = Hash((x + i) % period, (y + j) % period, (z + k) % period, seed); var d = f - new Vector3(i, j, k);
            float a = (h & 1) == 0 ? d.X : -d.X, b = (h & 2) == 0 ? d.Y : -d.Y, c = (h & 4) == 0 ? d.Z : -d.Z;
            return (h >> 3 & 3) switch { 0 => a + b, 1 => b + c, 2 => c + a, _ => (a + b + c) * .8f };
        }
        float Mix(float a, float b, float t) => a + (b - a) * t;
        return Mix(Mix(Mix(Corner(0, 0, 0), Corner(1, 0, 0), u), Mix(Corner(0, 1, 0), Corner(1, 1, 0), u), v),
            Mix(Mix(Corner(0, 0, 1), Corner(1, 0, 1), u), Mix(Corner(0, 1, 1), Corner(1, 1, 1), u), v), w);
    }

    /// <summary>Inverted distance to the nearest feature point: 1 at cell centres.</summary>
    private static float Cells(Vector3 p, int period)
    {
        p *= period; int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z); float best = 4;
        for (int k = -1; k <= 1; k++) for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++)
        {
            uint h = Hash((x + i + period) % period, (y + j + period) % period, (z + k + period) % period, period);
            var point = new Vector3(x + i + (h & 1023) / 1023f, y + j + (h >> 10 & 1023) / 1023f, z + k + (h >> 20 & 1023) / 1023f);
            best = Math.Min(best, Vector3.DistanceSquared(p, point));
        }
        return Math.Clamp(1 - MathF.Sqrt(best) * .9f, 0, 1);
    }
}
