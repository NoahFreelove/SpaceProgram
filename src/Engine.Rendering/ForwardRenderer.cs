using System;
using System.Numerics;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Engine.Rendering;

/// <summary>Procedural starfield skybox configuration. Same seed → same sky,
/// every run, every machine (Invariant 6 discipline applied to art).</summary>
/// <param name="Seed">Deterministic star placement seed.</param>
/// <param name="StarCount">Number of stars, default 4096.</param>
public readonly record struct StarfieldOptions(int Seed, int StarCount = 4096);

/// <summary>Per-frame counters, reset at <see cref="ForwardRenderer.BeginFrame"/>;
/// for the debug overlay.</summary>
public readonly record struct RendererStats(int DrawCalls, int Triangles);

/// <summary>
/// The engine's one renderer: forward, two fixed shaders (unlit, Lambert),
/// single sun light, reversed-Z FP32 depth with infinite far plane
/// (Invariant 4). Deliberately a concrete class — this engine has exactly
/// one renderer, so an IRenderer abstraction would be architecture for its
/// own sake (contract: out of scope, permanently).
/// </summary>
/// <remarks>
/// <para>
/// Frame protocol: <see cref="BeginFrame"/> → <see cref="Draw"/> × N →
/// <see cref="EndFrame"/> → (caller draws the ImGui overlay) → present.
/// Draw order between opaque draws is irrelevant: depth testing resolves it.
/// </para>
/// <para>
/// Rendering goes to an internal offscreen framebuffer with a
/// GL_DEPTH_COMPONENT32F attachment, blitted to the window's default
/// framebuffer in <see cref="EndFrame"/> (architect-approved): windowing
/// systems only guarantee ~24-bit fixed-point default depth buffers, so an
/// FBO is the only way to actually honor Invariant 4.
/// </para>
/// <para>
/// All world→float conversion for draw positions and light directions
/// happens inside this class via <see cref="CameraRelative"/> and
/// <see cref="RenderMath"/> (Invariant 2). Callers hand over doubles and
/// never perform their own narrowing.
/// </para>
/// </remarks>
public sealed class ForwardRenderer : IDisposable
{
    private const string MeshVertexSource = """
        #version 460 core
        layout (location = 0) in vec3 aPos;
        layout (location = 1) in vec3 aNormal;
        layout (location = 2) in vec2 aUv;
        uniform mat4 uModel;
        uniform mat4 uView;
        uniform mat4 uProj;
        out vec3 vNormal;
        out vec3 vBodyDir;
        out vec2 vUv;
        void main()
        {
            vNormal = mat3(uModel) * aNormal;   // uniform scale: normalize in fragment
            vBodyDir = aNormal;                 // RAW: body-fixed direction — the
                                                // surface pattern must spin WITH
                                                // the body, so it reads the
                                                // pre-rotation normal (§32)
            vUv = aUv;                          // v=0 = image top (§36)
            gl_Position = uProj * uView * uModel * vec4(aPos, 1.0);
        }
        """;

    private const string MeshFragmentSource = """
        #version 460 core
        in vec3 vNormal;
        in vec3 vBodyDir;
        in vec2 vUv;
        uniform vec4 uColor;
        uniform vec3 uToSun;
        uniform int uLit;
        uniform float uPattern;        // 0 = off; else albedo modulation depth
        uniform float uPatternScale;   // meters: body radius (body-fixed coords)
        uniform sampler2D uAlbedo;     // unit 0; sampled only when uHasTexture
        uniform int uHasTexture;
        out vec4 fragColor;

        // Cascaded 3D checker on the body-fixed surface point: cell size
        // auto-selects from the screen-space footprint (two adjacent
        // power-of-two scales, blended), so the pattern gives perspective
        // and spin cues at EVERY altitude without assets (PRECISION §32).
        float checkerAt(vec3 p, float s)
        {
            vec3 c = floor(p / s);
            return mod(c.x + c.y + c.z, 2.0);
        }
        float surfacePattern(vec3 dir)
        {
            vec3 p = dir * uPatternScale;
            float fw = max(length(fwidth(p)), 1e-3);
            float level = log2(fw * 24.0);          // cells ~24 px footprints
                                                     // (12 px showed moire at
                                                     // grazing mid-distance)
            float l0 = floor(level);
            float a = checkerAt(p, exp2(l0));
            float b = checkerAt(p, exp2(l0 + 1.0));
            return mix(a, b, level - l0);
        }
        void main()
        {
            vec4 color = uColor;
            if (uHasTexture == 1)
                color *= texture(uAlbedo, vUv);   // texel × BaseColor (§36)
            if (uPattern > 0.0)
            {
                float pat = surfacePattern(normalize(vBodyDir));
                color.rgb *= 1.0 + uPattern * (pat - 0.5);
            }
            if (uLit == 1)
            {
                float ndl = max(dot(normalize(vNormal), uToSun), 0.0);
                fragColor = vec4(color.rgb * (0.03 + 0.97 * ndl), color.a);
            }
            else
            {
                fragColor = color;
            }
        }
        """;

    // Phase 6 round 3: analytic anti-aliased lines. Each polyline segment is
    // one instance of a screen-facing quad; the fragment shader fades alpha
    // across the quad's width, so smoothness does not depend on the MSAA
    // sample count (which caps 1 px GL lines at "better, not perfect" —
    // Noah's round-1 verdict). PRECISION.md §34.
    private const string LineVertexSource = """
        #version 460 core
        layout (location = 0) in vec3 aA;   // segment start, camera-relative (per instance)
        layout (location = 1) in vec3 aB;   // segment end, camera-relative (per instance)
        uniform mat4 uView;
        uniform mat4 uProj;
        uniform vec2 uViewportPx;
        uniform float uHalfWidthPx;         // core + falloff
        noperspective out float vAcrossPx;  // signed px distance from the centerline
        void main()
        {
            vec4 clipA = uProj * uView * vec4(aA, 1.0);
            vec4 clipB = uProj * uView * vec4(aB, 1.0);

            // Clip to w = eps in HOMOGENEOUS space before the NDC divide:
            // hardware clipping runs after this shader, so an endpoint
            // behind the camera would flip the projected direction and
            // smear the quad across the screen.
            const float wEps = 1e-4;
            if (clipA.w < wEps && clipB.w < wEps)
            {
                gl_Position = vec4(2.0, 2.0, 2.0, 1.0);   // zero-area, culled
                vAcrossPx = 0.0;
                return;
            }
            if (clipA.w < wEps)
                clipA = mix(clipA, clipB, (wEps - clipA.w) / (clipB.w - clipA.w));
            if (clipB.w < wEps)
                clipB = mix(clipB, clipA, (wEps - clipB.w) / (clipA.w - clipB.w));

            vec2 screenA = clipA.xy / clipA.w * 0.5 * uViewportPx;
            vec2 screenB = clipB.xy / clipB.w * 0.5 * uViewportPx;
            vec2 dir = screenB - screenA;
            float len = length(dir);
            dir = len > 1e-6 ? dir / len : vec2(1.0, 0.0);
            vec2 normal = vec2(-dir.y, dir.x);

            bool endB = (gl_VertexID & 2) != 0;
            float side = (gl_VertexID & 1) != 0 ? 1.0 : -1.0;

            // Square caps (extend half a width along the segment) make
            // adjacent quads overlap at joins; the ¼-pixel sampling budget
            // keeps turn angles far too small for the overlap to read.
            vec4 clip = endB ? clipB : clipA;
            vec2 offsetPx = normal * (side * uHalfWidthPx)
                          + dir * ((endB ? 1.0 : -1.0) * uHalfWidthPx);
            clip.xy += offsetPx / (0.5 * uViewportPx) * clip.w;
            gl_Position = clip;
            vAcrossPx = side * uHalfWidthPx;
        }
        """;

    private const string LineFragmentSource = """
        #version 460 core
        noperspective in float vAcrossPx;
        uniform vec4 uColor;
        uniform float uCorePx;
        uniform float uFalloffPx;
        out vec4 fragColor;
        void main()
        {
            float alpha = 1.0 - smoothstep(uCorePx, uCorePx + uFalloffPx, abs(vAcrossPx));
            fragColor = vec4(uColor.rgb, uColor.a * alpha);
        }
        """;

    // 13b B5: debris fields as instanced screen-space quads — one instance
    // per particle center (already camera-relative, Invariant 2 — the
    // caller converts; this shader never sees a world-space double), one
    // uniform size/color for the whole draw (screen-space "sizePixels" is
    // deliberately not physical scale — YAGNI, the demo picks sizes). Same
    // corner-from-gl_VertexID trick as the line shader, expanding evenly in
    // both screen axes instead of along a segment direction.
    private const string ParticleVertexSource = """
        #version 460 core
        layout (location = 0) in vec3 aCenter;   // camera-relative (per instance)
        uniform mat4 uView;
        uniform mat4 uProj;
        uniform vec2 uViewportPx;
        uniform float uHalfSizePx;
        out vec2 vParticleCorner;
        void main()
        {
            vec4 clip = uProj * uView * vec4(aCenter, 1.0);
            if (clip.w < 1e-4)
            {
                gl_Position = vec4(2.0, 2.0, 2.0, 1.0);   // behind the camera plane: cull
                return;
            }
            vec2 corner = vec2((gl_VertexID & 1) != 0 ? 1.0 : -1.0,
                                (gl_VertexID & 2) != 0 ? 1.0 : -1.0);
            vParticleCorner = corner;
            clip.xy += corner * uHalfSizePx / (0.5 * uViewportPx) * clip.w;
            gl_Position = clip;
        }
        """;

    private const string ParticleFragmentSource = """
        #version 460 core
        uniform vec4 uColor;
        in vec2 vParticleCorner;
        out vec4 fragColor;
        void main()
        {
            float radiusSquared = dot(vParticleCorner, vParticleCorner);
            if (radiusSquared >= 1.0) discard;
            fragColor = vec4(uColor.rgb, uColor.a * (1.0 - smoothstep(0.0, 1.0, radiusSquared)));
        }
        """;

    private const string StarVertexSource = """
        #version 460 core
        layout (location = 0) in vec4 aStar;   // xyz unit direction, w brightness
        uniform mat4 uView;
        uniform mat4 uProj;
        out float vBright;
        void main()
        {
            vec4 p = uProj * uView * vec4(aStar.xyz, 0.0);
            gl_Position = vec4(p.xy, 0.0, p.w);   // NDC depth 0 == cleared reversed-Z far
            gl_PointSize = 1.0 + 2.0 * aStar.w;
            vBright = aStar.w;
        }
        """;

    private const string StarFragmentSource = """
        #version 460 core
        in float vBright;
        out vec4 fragColor;
        void main()
        {
            fragColor = vec4(vec3(0.35 + 0.65 * vBright), 1.0);
        }
        """;

    private readonly GL _gl;
    private int _width;
    private int _height;
    private uint _fbo;
    private uint _colorRb;
    private uint _depthRb;
    private readonly uint _meshProgram;
    private readonly uint _starProgram;
    private readonly int _locModel, _locView, _locProj, _locColor, _locToSun, _locLit;
    private readonly int _locPattern, _locPatternScale, _locHasTexture;
    private readonly int _locStarView, _locStarProj;
    private readonly uint _lineProgram;
    private readonly int _locLineView, _locLineProj, _locLineColor;
    private readonly int _locLineViewport, _locLineHalfWidth, _locLineCore, _locLineFalloff;
    private uint _lineVao;
    private uint _lineVbo;
    private int _lineVboCapacity;
    private float[] _lineScratch = new float[3 * 1024];

    private readonly uint _particleProgram;
    private readonly int _locParticleView, _locParticleProj, _locParticleColor;
    private readonly int _locParticleViewport, _locParticleHalfSize;
    private uint _particleVao;
    private uint _particleVbo;
    private int _particleVboCapacity;
    private float[] _particleScratch = new float[3 * 1024];

    // Line weight (PRECISION.md §34): a fully-covered core plus a 1 px
    // smoothstep skirt — reads at the old 1 px weight but resolves cleanly
    // at every angle. Screen-space, so zoom-independent.
    private const float LineCorePx = 0.75f;
    private const float LineFalloffPx = 1.0f;
    private uint _starVao;
    private uint _starVbo;
    private int _starCount;
    private FrameContext _frame;
    private Matrix4x4 _view;
    private Matrix4x4 _proj;
    private int _requestedSamples = 4;
    private double _renderScale = 1;
    private int _outputWidth;
    private int _outputHeight;
    private int _drawCalls;
    private int _triangles;
    private bool _inFrame;
    private bool _disposed;

    /// <summary>Compiles shaders, creates the offscreen framebuffer at the
    /// given size, configures GL global state (reversed-Z clip control,
    /// GREATER depth func, CCW backface culling) once for the lifetime of
    /// the renderer.</summary>
    /// <param name="gl">The GL 4.6 core API object from the platform context.</param>
    /// <param name="framebufferWidth">Initial framebuffer width, pixels.</param>
    /// <param name="framebufferHeight">Initial framebuffer height, pixels.</param>
    public ForwardRenderer(GL gl, int framebufferWidth, int framebufferHeight)
        : this(gl, framebufferWidth, framebufferHeight, 4) { }

    /// <summary>Creates a renderer with a requested MSAA count of 1, 2, or 4.
    /// Driver limits may reduce it. Precision/depth format are unchanged.</summary>
    public ForwardRenderer(GL gl, int framebufferWidth, int framebufferHeight, int samples, double renderScale = 1)
    {
        if (samples is not (1 or 2 or 4)) throw new ArgumentOutOfRangeException(nameof(samples));
        ValidateQuality(samples, renderScale);
        _requestedSamples = samples;
        _renderScale = renderScale;
        ArgumentNullException.ThrowIfNull(gl);
        _gl = gl;

        _meshProgram = CompileProgram(MeshVertexSource, MeshFragmentSource);
        _locModel = _gl.GetUniformLocation(_meshProgram, "uModel");
        _locView = _gl.GetUniformLocation(_meshProgram, "uView");
        _locProj = _gl.GetUniformLocation(_meshProgram, "uProj");
        _locColor = _gl.GetUniformLocation(_meshProgram, "uColor");
        _locToSun = _gl.GetUniformLocation(_meshProgram, "uToSun");
        _locLit = _gl.GetUniformLocation(_meshProgram, "uLit");
        _locPattern = _gl.GetUniformLocation(_meshProgram, "uPattern");
        _locPatternScale = _gl.GetUniformLocation(_meshProgram, "uPatternScale");
        _locHasTexture = _gl.GetUniformLocation(_meshProgram, "uHasTexture");
        // The one sampler lives on unit 0, set once for the program's life.
        _gl.UseProgram(_meshProgram);
        _gl.Uniform1(_gl.GetUniformLocation(_meshProgram, "uAlbedo"), 0);

        _starProgram = CompileProgram(StarVertexSource, StarFragmentSource);
        _locStarView = _gl.GetUniformLocation(_starProgram, "uView");
        _locStarProj = _gl.GetUniformLocation(_starProgram, "uProj");

        _lineProgram = CompileProgram(LineVertexSource, LineFragmentSource);
        _locLineView = _gl.GetUniformLocation(_lineProgram, "uView");
        _locLineProj = _gl.GetUniformLocation(_lineProgram, "uProj");
        _locLineColor = _gl.GetUniformLocation(_lineProgram, "uColor");
        _locLineViewport = _gl.GetUniformLocation(_lineProgram, "uViewportPx");
        _locLineHalfWidth = _gl.GetUniformLocation(_lineProgram, "uHalfWidthPx");
        _locLineCore = _gl.GetUniformLocation(_lineProgram, "uCorePx");
        _locLineFalloff = _gl.GetUniformLocation(_lineProgram, "uFalloffPx");

        _particleProgram = CompileProgram(ParticleVertexSource, ParticleFragmentSource);
        _locParticleView = _gl.GetUniformLocation(_particleProgram, "uView");
        _locParticleProj = _gl.GetUniformLocation(_particleProgram, "uProj");
        _locParticleColor = _gl.GetUniformLocation(_particleProgram, "uColor");
        _locParticleViewport = _gl.GetUniformLocation(_particleProgram, "uViewportPx");
        _locParticleHalfSize = _gl.GetUniformLocation(_particleProgram, "uHalfSizePx");

        CreateFramebuffer(framebufferWidth, framebufferHeight);

        // Invariant 4 state, set once, never revisited:
        _gl.ClipControl(GLEnum.LowerLeft, GLEnum.ZeroToOne);
        _gl.ClearDepth(0.0f);                       // reversed-Z "far"
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthFunc(GLEnum.Greater);
        _gl.Enable(EnableCap.CullFace);
        _gl.CullFace(GLEnum.Back);
        _gl.FrontFace(GLEnum.Ccw);
        _gl.Enable(EnableCap.ProgramPointSize);
    }

    /// <summary>Recreates the offscreen framebuffer. Wire to the window's
    /// FramebufferResize event.</summary>
    public void Resize(int width, int height)
    {
        DestroyFramebuffer();
        CreateFramebuffer(width, height);
    }

    /// <summary>Validates and uploads a mesh; the returned handle is owned by
    /// the caller and disposed outside frames.</summary>
    public Mesh CreateMesh(MeshData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new Mesh(_gl, data);
    }

    /// <summary>Validates and uploads a texture (mips generated; fixed
    /// sampling state — trilinear, REPEAT, anisotropy ≤ 8, §36); the
    /// returned handle is owned by the caller and disposed outside
    /// frames. Assign to <see cref="Material.Albedo"/> to use.</summary>
    public Texture2D CreateTexture(TextureData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new Texture2D(_gl, data);
    }

    /// <summary>Enables the procedural starfield skybox (drawn at the
    /// reversed-Z far value, behind everything). Call once at startup; call
    /// again to reseed.</summary>
    public unsafe void SetStarfield(in StarfieldOptions options)
    {
        if (options.StarCount < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "StarCount must be >= 1.");

        if (_starVao == 0)
        {
            _starVao = _gl.GenVertexArray();
            _starVbo = _gl.GenBuffer();
        }

        // Deterministic xorshift64* — System.Random's algorithm is not
        // guaranteed stable across runtime versions; this is (Invariant 6).
        ulong state = (ulong)options.Seed * 0x9E3779B97F4A7C15UL + 0xBF58476D1CE4E5B9UL;
        if (state == 0)
            state = 0x9E3779B97F4A7C15UL;
        double NextUnit()
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            return (state >> 11) * (1.0 / 9007199254740992.0);   // [0, 1)
        }

        var stars = new float[options.StarCount * 4];
        for (int i = 0; i < options.StarCount; i++)
        {
            double y = 2.0 * NextUnit() - 1.0;                   // uniform on the sphere
            double phi = 2.0 * Math.PI * NextUnit();
            double ringRadius = Math.Sqrt(Math.Max(0.0, 1.0 - y * y));
            double brightness = NextUnit();
            brightness *= brightness * brightness;               // few bright, many dim
            int o = i * 4;
            stars[o + 0] = (float)(ringRadius * Math.Cos(phi));
            stars[o + 1] = (float)y;
            stars[o + 2] = (float)(ringRadius * Math.Sin(phi));
            stars[o + 3] = (float)brightness;
        }

        _gl.BindVertexArray(_starVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _starVbo);
        _gl.BufferData<float>(BufferTargetARB.ArrayBuffer, stars, BufferUsageARB.StaticDraw);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 4, VertexAttribPointerType.Float, false, 4 * sizeof(float), (void*)0);
        _gl.BindVertexArray(0);
        _starCount = options.StarCount;
    }

    /// <summary>Starts a frame: clears color and reversed-Z depth (to 0),
    /// latches the camera and sun for every subsequent draw, resets
    /// <see cref="Stats"/>.</summary>
    public void BeginFrame(in FrameContext frame)
    {
        if (_inFrame)
            throw new InvalidOperationException("BeginFrame called twice without EndFrame.");
        _frame = frame;
        _inFrame = true;
        _drawCalls = 0;
        _triangles = 0;

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        _gl.Viewport(0, 0, (uint)_width, (uint)_height);

        // Re-assert state the ImGui pass may have touched last frame.
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthFunc(GLEnum.Greater);
        _gl.DepthMask(true);
        _gl.Enable(EnableCap.CullFace);
        _gl.Disable(EnableCap.Blend);

        _gl.ClearColor(0.004f, 0.004f, 0.008f, 1.0f);
        _gl.Clear((uint)(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit));

        double aspect = _height > 0 ? (double)_width / _height : 1.0;
        _view = RenderMath.BuildViewMatrix(frame.Camera.WorldOrientation);
        _proj = RenderMath.BuildInfiniteReversedZProjection(
            frame.Camera.VerticalFovRadians, aspect, frame.Camera.NearPlaneMeters);

        _gl.UseProgram(_meshProgram);
        SetMatrix(_locView, _view);
        SetMatrix(_locProj, _proj);
    }

    /// <summary>Submits one mesh with the given material at the given
    /// world-space pose (doubles in, conversion inside — Invariant 2).</summary>
    public unsafe void Draw(Mesh mesh, in Material material, in WorldTransform transform)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (!_inFrame)
            throw new InvalidOperationException("Draw outside BeginFrame/EndFrame.");

        Matrix4x4 model = RenderMath.BuildModelMatrix(transform, _frame.Camera.WorldPosition);
        SetMatrix(_locModel, model);
        _gl.Uniform4(_locColor, material.BaseColor.X, material.BaseColor.Y, material.BaseColor.Z, material.BaseColor.W);

        bool lit = material.Kind == MaterialKind.Lambert;
        _gl.Uniform1(_locLit, lit ? 1 : 0);
        _gl.Uniform1(_locPattern, material.SurfacePattern);
        _gl.Uniform1(_locPatternScale, Math.Max(1f, material.SurfacePatternScale));
        _gl.Uniform1(_locHasTexture, material.Albedo is not null ? 1 : 0);
        material.Albedo?.Bind(TextureUnit.Texture0);
        if (lit)
        {
            // Per-object sun direction, computed in doubles (see FrameContext).
            Vec3d toSun = _frame.SunWorldPosition - transform.Position;
            Vector3 l = toSun.LengthSquared > 0.0
                ? CameraRelative.ToRenderDirection(toSun.Normalized())
                : Vector3.UnitY;   // object exactly at the sun: direction undefined, pick any
            _gl.Uniform3(_locToSun, l.X, l.Y, l.Z);
        }

        mesh.Bind();
        _gl.DrawElements(PrimitiveType.Triangles, (uint)mesh.IndexCount, DrawElementsType.UnsignedInt, (void*)0);
        _drawCalls++;
        _triangles += mesh.IndexCount / 3;
    }

    /// <summary>
    /// Draws a polyline through world-space points (doubles in, converted to
    /// camera-relative floats inside — Invariant 2). Depth-tested against
    /// geometry but never written, so orbit lines hide behind planets without
    /// z-fighting them. Elliptic orbits pass <paramref name="closeLoop"/> =
    /// true; hyperbolic arcs leave it false (Phase 3). Segments render as
    /// analytically anti-aliased screen-space quads (Phase 6 round 3,
    /// PRECISION.md §34) — smoothness is independent of the MSAA sample count.
    /// </summary>
    public unsafe void DrawPolyline(ReadOnlySpan<Vec3d> worldPoints, Vector4 color, bool closeLoop = false)
    {
        if (!_inFrame)
            throw new InvalidOperationException("DrawPolyline outside BeginFrame/EndFrame.");
        if (worldPoints.Length < 2)
            return;

        if (_lineVao == 0)
        {
            _lineVao = _gl.GenVertexArray();
            _lineVbo = _gl.GenBuffer();
            _gl.BindVertexArray(_lineVao);
            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _lineVbo);
            int stride = LineSegmentPacker.FloatsPerSegment * sizeof(float);
            _gl.EnableVertexAttribArray(0);
            _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, (uint)stride, (void*)0);
            _gl.VertexAttribDivisor(0, 1);
            _gl.EnableVertexAttribArray(1);
            _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, (uint)stride, (void*)(3 * sizeof(float)));
            _gl.VertexAttribDivisor(1, 1);
            _gl.BindVertexArray(0);
        }

        int segments = LineSegmentPacker.Pack(
            worldPoints, _frame.Camera.WorldPosition, closeLoop, ref _lineScratch);
        if (segments == 0)
            return;
        int floats = segments * LineSegmentPacker.FloatsPerSegment;

        _gl.BindVertexArray(_lineVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _lineVbo);
        if (_lineVboCapacity < floats)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(floats * sizeof(float)),
                null, BufferUsageARB.DynamicDraw);
            _lineVboCapacity = floats;
        }
        fixed (float* data = _lineScratch)
        {
            _gl.BufferSubData(BufferTargetARB.ArrayBuffer, 0, (nuint)(floats * sizeof(float)), data);
        }

        _gl.UseProgram(_lineProgram);
        SetMatrix(_locLineView, _view);
        SetMatrix(_locLineProj, _proj);
        _gl.Uniform4(_locLineColor, color.X, color.Y, color.Z, color.W);
        _gl.Uniform2(_locLineViewport, (float)_width, (float)_height);
        _gl.Uniform1(_locLineHalfWidth, LineCorePx + LineFalloffPx);
        _gl.Uniform1(_locLineCore, LineCorePx);
        _gl.Uniform1(_locLineFalloff, LineFalloffPx);

        // Alpha-blended edge skirt; depth is read (lines still hide behind
        // planets) but never written. Winding depends on the projected
        // screen direction, so culling is off for the quads.
        _gl.DepthMask(false);
        _gl.Disable(EnableCap.CullFace);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        _gl.DrawArraysInstanced(PrimitiveType.TriangleStrip, 0, 4, (uint)segments);
        _gl.Disable(EnableCap.Blend);
        _gl.Enable(EnableCap.CullFace);
        _gl.DepthMask(true);
        _gl.BindVertexArray(0);
        _gl.UseProgram(_meshProgram);
        _drawCalls++;
    }

    /// <summary>
    /// Draws one screen-space quad per debris particle, instanced (13b B5,
    /// mirroring <see cref="DrawPolyline"/>'s pattern). <paramref
    /// name="cameraRelativePositions"/> are ALREADY camera-relative floats —
    /// the caller (a demo) is the one that routes world-space positions
    /// through the one Invariant-2 chokepoint; this method never performs
    /// that conversion and never accepts a world-space double. One uniform
    /// <paramref name="sizePixels"/> and <paramref name="color"/> apply to
    /// every particle in the call — screen-space size, not physical scale
    /// (out of scope by design: debris radii vary far more than a legible
    /// on-screen size ever should). Same depth-tested/not-written,
    /// alpha-blended, cull-off GL state as <see cref="DrawPolyline"/>, for
    /// the same reason: particles must hide behind planets/vessels via the
    /// depth TEST without fighting each other or writing spurious depth.
    /// </summary>
    public unsafe void DrawParticles(
        ReadOnlySpan<Vector3> cameraRelativePositions, float sizePixels, Vector4 color)
    {
        if (!_inFrame)
            throw new InvalidOperationException("DrawParticles outside BeginFrame/EndFrame.");
        if (!float.IsFinite(sizePixels) || sizePixels <= 0f)
            throw new ArgumentOutOfRangeException(nameof(sizePixels));
        if (cameraRelativePositions.Length == 0)
            return;

        if (_particleVao == 0)
        {
            _particleVao = _gl.GenVertexArray();
            _particleVbo = _gl.GenBuffer();
            _gl.BindVertexArray(_particleVao);
            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _particleVbo);
            int stride = ParticlePacker.FloatsPerParticle * sizeof(float);
            _gl.EnableVertexAttribArray(0);
            _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, (uint)stride, (void*)0);
            _gl.VertexAttribDivisor(0, 1);
            _gl.BindVertexArray(0);
        }

        int count = ParticlePacker.Pack(cameraRelativePositions, ref _particleScratch);
        int floats = count * ParticlePacker.FloatsPerParticle;

        _gl.BindVertexArray(_particleVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _particleVbo);
        if (_particleVboCapacity < floats)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(floats * sizeof(float)),
                null, BufferUsageARB.DynamicDraw);
            _particleVboCapacity = floats;
        }
        fixed (float* data = _particleScratch)
        {
            _gl.BufferSubData(BufferTargetARB.ArrayBuffer, 0, (nuint)(floats * sizeof(float)), data);
        }

        _gl.UseProgram(_particleProgram);
        SetMatrix(_locParticleView, _view);
        SetMatrix(_locParticleProj, _proj);
        _gl.Uniform4(_locParticleColor, color.X, color.Y, color.Z, color.W);
        // sizePixels is measured in output pixels. Using the reduced scene
        // dimensions makes particles grow (and overlap more) after upscale.
        _gl.Uniform2(_locParticleViewport, (float)_outputWidth, (float)_outputHeight);
        _gl.Uniform1(_locParticleHalfSize, sizePixels * 0.5f);

        // Same state discipline as DrawPolyline: depth-tested but not
        // written, alpha-blended, culling off (screen-facing quads have no
        // stable winding), all restored before returning.
        _gl.DepthMask(false);
        _gl.Disable(EnableCap.CullFace);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        _gl.DrawArraysInstanced(PrimitiveType.TriangleStrip, 0, 4, (uint)count);
        _gl.Disable(EnableCap.Blend);
        _gl.Enable(EnableCap.CullFace);
        _gl.DepthMask(true);
        _gl.BindVertexArray(0);
        _gl.UseProgram(_meshProgram);
        _drawCalls++;
    }

    /// <summary>
    /// Projects a world-space point to screen pixels (origin top-left) using
    /// the frame latched by <see cref="BeginFrame"/>. False when the point is
    /// at or behind the camera plane. Valid from BeginFrame until the next
    /// BeginFrame — including during the post-EndFrame ImGui pass, which is
    /// exactly where labels and Ap/Pe markers are drawn (Phase 3).
    /// </summary>
    public bool TryProjectToScreen(in Vec3d worldPosition, out Vector2 screenPixels)
    {
        Vector3 renderPos = CameraRelative.ToRenderPosition(worldPosition, _frame.Camera.WorldPosition);
        if (!RenderMath.TryProjectToNdc(renderPos, _view, _proj, out Vector2 ndc))
        {
            screenPixels = default;
            return false;
        }
        screenPixels = new Vector2(
            (ndc.X + 1f) * 0.5f * _outputWidth,
            (1f - ndc.Y) * 0.5f * _outputHeight);
        return true;
    }

    /// <summary>Draws the skybox, resolves the offscreen framebuffer to the
    /// default framebuffer, and leaves GL state ready for the ImGui overlay
    /// pass.</summary>
    public void EndFrame()
    {
        if (!_inFrame)
            throw new InvalidOperationException("EndFrame without BeginFrame.");
        _inFrame = false;

        if (_starCount > 0)
        {
            // Stars sit exactly at the cleared depth (0): GEQUAL passes only
            // where no geometry wrote depth (PRECISION.md §8).
            _gl.UseProgram(_starProgram);
            SetMatrix(_locStarView, _view);
            SetMatrix(_locStarProj, _proj);
            _gl.DepthMask(false);
            _gl.DepthFunc(GLEnum.Gequal);
            _gl.BindVertexArray(_starVao);
            _gl.DrawArrays(PrimitiveType.Points, 0, (uint)_starCount);
            _gl.BindVertexArray(0);
            _gl.DepthFunc(GLEnum.Greater);
            _gl.DepthMask(true);
        }

        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _fbo);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, 0);
        _gl.BlitFramebuffer(
            0, 0, _width, _height,
            0, 0, _outputWidth, _outputHeight,
            (uint)ClearBufferMask.ColorBufferBit, _renderScale == 1 ? GLEnum.Nearest : GLEnum.Linear);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        _gl.Viewport(0, 0, (uint)_outputWidth, (uint)_outputHeight);
    }

    /// <summary>Counters for the frame most recently begun.</summary>
    public RendererStats Stats => new(_drawCalls, _triangles);

    /// <summary>Releases shaders, framebuffer, and skybox resources (not
    /// meshes — those are caller-owned).</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _gl.DeleteProgram(_meshProgram);
        _gl.DeleteProgram(_starProgram);
        _gl.DeleteProgram(_lineProgram);
        _gl.DeleteProgram(_particleProgram);
        if (_starVao != 0)
        {
            _gl.DeleteVertexArray(_starVao);
            _gl.DeleteBuffer(_starVbo);
        }
        if (_lineVao != 0)
        {
            _gl.DeleteVertexArray(_lineVao);
            _gl.DeleteBuffer(_lineVbo);
        }
        if (_particleVao != 0)
        {
            _gl.DeleteVertexArray(_particleVao);
            _gl.DeleteBuffer(_particleVbo);
        }
        DestroyFramebuffer();
    }

    private unsafe void SetMatrix(int location, Matrix4x4 matrix) =>
        // System.Numerics row-major memory + transpose=false = GLSL sees the
        // transpose, so standard column-vector GLSL chains reproduce our
        // row-vector math exactly.
        _gl.UniformMatrix4(location, 1, false, (float*)&matrix);

    /// <summary>Changes render resolution and antialiasing between frames.
    /// UI remains at output resolution and depth remains reversed-Z D32F.
    /// Downsampling uses a single-sample target to allow a direct color blit.</summary>
    public void SetQuality(int samples, double renderScale = 1)
    {
        ValidateQuality(samples, renderScale);
        if (_requestedSamples == samples && _renderScale == renderScale) return;
        _requestedSamples = samples;
        _renderScale = renderScale;
        DestroyFramebuffer();
        CreateFramebuffer(_outputWidth, _outputHeight);
    }

    private static void ValidateQuality(int samples, double scale)
    {
        if (samples is not (1 or 2 or 4)) throw new ArgumentOutOfRangeException(nameof(samples));
        if (!double.IsFinite(scale) || scale < .5 || scale > 1 || (samples > 1 && scale != 1))
            throw new ArgumentOutOfRangeException(nameof(scale), "Scale must be 0.5..1; MSAA requires full resolution.");
    }

    private void CreateFramebuffer(int width, int height)
    {
        _outputWidth = Math.Max(1, width);
        _outputHeight = Math.Max(1, height);
        _width = Math.Max(1, (int)(_outputWidth * _renderScale));
        _height = Math.Max(1, (int)(_outputHeight * _renderScale));

        // Phase 6: 4× MSAA (clamped to the driver's max). Orbit polylines
        // aliased visibly at close zoom (Noah's re-UAT observation); with
        // multisampled renderbuffers the existing EndFrame blit doubles as
        // the resolve. Reversed-Z FP32 depth (Invariant 4) is unaffected —
        // depth is per-sample D32F and never leaves the FBO.
        _gl.GetInteger(GLEnum.MaxSamples, out int maxSamples);
        uint samples = (uint)Math.Clamp(maxSamples, 1, _requestedSamples);

        _fbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);

        _colorRb = _gl.GenRenderbuffer();
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _colorRb);
        if (samples == 1)
            _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.Rgba8, (uint)_width, (uint)_height);
        else
            _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, samples,
                GLEnum.Rgba8, (uint)_width, (uint)_height);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
            RenderbufferTarget.Renderbuffer, _colorRb);

        _depthRb = _gl.GenRenderbuffer();
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthRb);
        if (samples == 1)
            _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent32f, (uint)_width, (uint)_height);
        else
            _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, samples,
                GLEnum.DepthComponent32f, (uint)_width, (uint)_height);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment,
            RenderbufferTarget.Renderbuffer, _depthRb);

        GLEnum status = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != GLEnum.FramebufferComplete)
            throw new InvalidOperationException($"Offscreen framebuffer incomplete: {status}.");
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    private void DestroyFramebuffer()
    {
        if (_fbo == 0)
            return;
        _gl.DeleteFramebuffer(_fbo);
        _gl.DeleteRenderbuffer(_colorRb);
        _gl.DeleteRenderbuffer(_depthRb);
        _fbo = _colorRb = _depthRb = 0;
    }

    private uint CompileProgram(string vertexSource, string fragmentSource)
    {
        uint vs = CompileShader(ShaderType.VertexShader, vertexSource);
        uint fs = CompileShader(ShaderType.FragmentShader, fragmentSource);
        uint program = _gl.CreateProgram();
        _gl.AttachShader(program, vs);
        _gl.AttachShader(program, fs);
        _gl.LinkProgram(program);
        _gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int linked);
        if (linked == 0)
            throw new InvalidOperationException($"Shader link failed: {_gl.GetProgramInfoLog(program)}");
        _gl.DetachShader(program, vs);
        _gl.DetachShader(program, fs);
        _gl.DeleteShader(vs);
        _gl.DeleteShader(fs);
        return program;
    }

    private uint CompileShader(ShaderType type, string source)
    {
        uint shader = _gl.CreateShader(type);
        _gl.ShaderSource(shader, source);
        _gl.CompileShader(shader);
        _gl.GetShader(shader, ShaderParameterName.CompileStatus, out int ok);
        if (ok == 0)
            throw new InvalidOperationException($"{type} compile failed: {_gl.GetShaderInfoLog(shader)}");
        return shader;
    }
}
