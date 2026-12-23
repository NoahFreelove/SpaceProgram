using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>
/// Draws the game world. Submission order does not matter: everything is queued
/// and drawn in <see cref="EndFrame"/>.
/// </summary>
/// <remarks>
/// <para>Forward rendering into a multisampled half-float target with reversed-Z depth, then
/// resolve, metering, bloom and film tone mapping into the window. Air is applied by each surface
/// to itself and by one shell per planet for the background, so silhouettes stay clean with MSAA.</para>
/// <para>World positions become floats only through <see cref="CameraRelative"/>. Radiance 1 is a white
/// matte surface facing the sun at Terra's distance.</para>
/// </remarks>
public sealed partial class SceneRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly GpuTimers _timers;
    private readonly List<(Sprite Sprite, SpriteBlend Blend)> _sprites = [];
    private readonly List<PlumeInstance> _plumes = [];
    private readonly List<(Mesh Mesh, SurfaceMaterial Material, WorldTransform Transform)> _meshes = [];
    private readonly List<PlanetInstance> _planets = [];
    private readonly List<(Vec3d Position, Vector3 Color, float Radius)> _lights = [];
    private readonly ConditionalWeakTable<Mesh, MeshBounds> _bounds = [];
    private sealed record MeshBounds(Vector3 Center, float Radius);
    private SceneView _view;
    private Matrix4x4 _viewMatrix, _projection, _viewProjection;
    private int _drawCalls, _triangles;
    private RenderQuality _quality = RenderQuality.High;

    /// <param name="careful">Cut work into small pieces even if the GPU does not look like an integrated one.</param>
    public SceneRenderer(GL gl, int framebufferWidth, int framebufferHeight, bool careful = false)
    {
        if (Environment.GetEnvironmentVariable("SPACE_GL_DEBUG") == "1") EnableDebugOutput(gl);
        _gl = gl; _timers = new(gl); Width = Math.Max(1, framebufferWidth); Height = Math.Max(1, framebufferHeight);
        Careful = careful || IsIntegrated(DeviceName); Features = DefaultFeatures(Careful);
        gl.ClipControl(ClipControlOrigin.LowerLeft, ClipControlDepth.ZeroToOne);
        gl.Enable(EnableCap.TextureCubeMapSeamless); gl.Enable(EnableCap.ProgramPointSize); gl.FrontFace(FrontFaceDirection.Ccw); gl.CullFace(TriangleFace.Back);
        CreateFrameResources(); CreateWorldResources(); CreateTerrain(); CreateRelief(); CreateScatter(); CreateSea(); CreateCraftResources(); CreateLineResources(); CreateTargets(); InitPlumes(); InitSprites();
        _viewMatrix = _projection = _viewProjection = Matrix4x4.Identity;
        ResetState(); gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    /// <summary>Prints driver errors with the call stack that caused them.</summary>
    private static unsafe void EnableDebugOutput(GL gl)
    {
        gl.Enable(EnableCap.DebugOutput); gl.Enable(EnableCap.DebugOutputSynchronous);
        gl.DebugMessageCallback((_, type, _, _, _, message, _) => { if (type is GLEnum.DebugTypeError) Console.Error.WriteLine($"GL: {Silk.NET.Core.Native.SilkMarshal.PtrToString(message)}\n{Environment.StackTrace}"); }, null);
    }

    /// <summary>Name of the GPU actually in use, which on a hybrid Linux machine is often not the fast one.</summary>
    public string DeviceName => _gl.GetStringS(StringName.Renderer);
    public int Width { get; private set; }
    public int Height { get; private set; }
    public RendererStats Stats => new(_drawCalls, _triangles);
    /// <summary>Cost against looks; may be changed between frames.</summary>
    public RenderQuality Quality { get => _quality; set { if (value == _quality) return; _quality = value; CreateTargets(); ResetTerrain(); ResetRelief(); ResetStoneShadows(); } }

    /// <summary>A sensible first setting for this GPU. Never applied by itself, so captures look the same everywhere.</summary>
    public RenderQuality SuggestedQuality => SuggestQuality(DeviceName);
    internal static RenderQuality SuggestQuality(string device)
    {
        if (IsIntegrated(device)) return RenderQuality.Low;
        return device.Contains("Vega", StringComparison.OrdinalIgnoreCase) || device.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? RenderQuality.Medium : RenderQuality.High;
    }

    /// <summary>Turns on GPU timing of every pass.</summary>
    public bool TimingsEnabled { get => _timers.Enabled; set => _timers.Enabled = value; }
    /// <summary>For benchmarks that run at full speed: the CPU waits for each frame to be drawn.</summary>
    public bool TimingsWait { get => _timers.Waits; set => _timers.Waits = value; }
    /// <summary>Also times every heavy draw by itself, for <see cref="PassTiming.Longest"/>. Costs some speed.</summary>
    public bool TimePieces { get => _timers.Pieces; set => _timers.Pieces = value; }
    /// <summary>Smoothed GPU milliseconds per pass, a few frames old. Empty until <see cref="TimingsEnabled"/> is set.</summary>
    public IReadOnlyList<PassTiming> Timings => _timers.Read();

    /// <summary>GPU milliseconds of the newest frame whose timing has arrived. Zero until <see cref="TimingsEnabled"/> is set.</summary>
    public double LastGpuMilliseconds => _timers.LastFrame;

    public Mesh CreateMesh(MeshData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Vector3 min = new(float.MaxValue), max = new(float.MinValue); foreach (var p in data.Positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        var center = (min + max) / 2; float radius = 0; foreach (var p in data.Positions) radius = Math.Max(radius, (p - center).LengthSquared());
        var mesh = new Mesh(_gl, data); _bounds.Add(mesh, new(center, MathF.Sqrt(radius))); return mesh;
    }
    public Texture2D CreateTexture(TextureData data) => new(_gl, data);

    public void Resize(int width, int height)
    {
        width = Math.Max(1, width); height = Math.Max(1, height); if (width == Width && height == Height) return;
        Width = width; Height = height; CreateTargets();
    }

    public void BeginFrame(in SceneView view)
    {
        _view = view; _sprites.Clear(); _plumes.Clear(); _meshes.Clear(); _planets.Clear(); _lights.Clear(); _hulls.Clear(); _marks.Clear(); ClearLines(); ClearEvents(); _drawCalls = _triangles = 0;
        _viewMatrix = RenderMath.BuildViewMatrix(view.Camera.WorldOrientation);
        _projection = RenderMath.BuildInfiniteReversedZProjection(view.Camera.VerticalFovRadians, (double)Width / Height, view.Camera.NearPlaneMeters);
        _viewProjection = _viewMatrix * _projection;
    }

    public void DrawMesh(Mesh mesh, in SurfaceMaterial material, in WorldTransform transform) => _meshes.Add((mesh, material, transform));
    public void DrawPlanet(in PlanetInstance planet) => _planets.Add(planet);
    public void DrawSprite(in Sprite sprite, SpriteBlend blend = SpriteBlend.Alpha) => _sprites.Add((sprite, blend));
    public void DrawPlume(in PlumeInstance plume) => _plumes.Add(plume);

    /// <summary>Adds a point light for this frame, such as an engine or a lamp. It lights craft and ground but casts no shadow.</summary>
    /// <param name="color">Radiance given to a facing white surface close to the light; 1 matches full sunlight.</param>
    /// <param name="radius">Distance in metres at which the light has faded to nothing.</param>
    /// <remarks>Only the 16 nearest lights are used.</remarks>
    public void AddLight(in Vec3d position, Vector3 color, float radius) { if (radius > 0 && color != Vector3.Zero) _lights.Add((position, color, radius)); }

    /// <summary>Framebuffer pixel (origin top-left) of a world point; false when behind the camera.</summary>
    public bool TryProject(in Vec3d world, out Vector2 pixel)
    {
        pixel = default;
        if (!RenderMath.TryProjectToNdc(CameraRelative.ToRenderPosition(world, _view.Camera.WorldPosition), _viewMatrix, _projection, out var ndc)) return false;
        pixel = new((ndc.X + 1) * .5f * Width, (1 - ndc.Y) * .5f * Height); return true;
    }

    /// <summary>Renders everything queued, tone maps it into the window and leaves state ready for UI.</summary>
    public void EndFrame()
    {
        _timers.NextFrame(); ChooseSky(_view.Sky, _view.SkyMayWait); ResetState();
        PrepareFrame(); UpdateTerrain(); PlanScatter(); PrepareTiles(); UploadScatter();
        _timers.Begin("waves"); PlanSea(); _timers.Begin("relief"); RenderRelief();
        _timers.Begin("shadows"); RenderCraftShadows(); RenderStoneShadows();
        _timers.Begin("environment"); RenderEnvironment();
        _scene.Bind(); _gl.DepthMask(true); _gl.ClearColor(0, 0, 0, 1); _gl.ClearDepth(0); _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        _timers.Begin("craft"); RenderMeshes(translucent: false);
        RenderEventsSolid(); _timers.Begin("surfaces"); RenderSurfaces();
        _timers.Begin("scatter"); RenderScatter(); RenderSea(); RenderEventsOnGround();
        _timers.Begin("sky"); RenderBackground();
        RenderAir();
        _timers.Begin("glass"); RenderMeshes(translucent: true); RenderLines(); RenderEventsInAir();
        _timers.End(); ResetState(); RenderPlumes(); ResetState(); RenderSprites(); _timers.End(); ResetState();
        RenderPost(); FinishEvents();
        _timers.End(); ResetState();
    }

    /// <summary>Opaque geometry defaults: reversed-Z test and write, back faces culled, no blending.</summary>
    private void ResetState()
    {
        _gl.Enable(EnableCap.DepthTest); _gl.DepthFunc(DepthFunction.Greater); _gl.DepthMask(true); _gl.Enable(EnableCap.CullFace); _gl.Disable(EnableCap.Blend); _gl.Disable(EnableCap.PolygonOffsetFill);
        _gl.Disable(EnableCap.ScissorTest); _gl.Disable(EnableCap.StencilTest); _gl.ColorMask(true, true, true, true);
    }
    /// <summary>Depth tested but not written, drawn over what is there.</summary>
    private void BlendState(BlendingFactor source, BlendingFactor destination, DepthFunction depth = DepthFunction.Greater)
    {
        _gl.DepthMask(false); _gl.DepthFunc(depth); _gl.Disable(EnableCap.CullFace); _gl.Enable(EnableCap.Blend); _gl.BlendFunc(source, destination);
    }

    private double PixelsPerMeter(in Vec3d position) => Height / (2 * Math.Tan(_view.Camera.VerticalFovRadians / 2)) / Math.Max(.1, (position - _view.Camera.WorldPosition).Length);
    /// <summary>Soft round screen-facing dot, never smaller than <paramref name="minPixels"/>.</summary>
    private void Point(in Vec3d position, double radius, Vector4 color, float minPixels)
    {
        double pixels = Math.Max(minPixels, 2 * radius * PixelsPerMeter(position)); if (pixels < .3) return;
        BlendState(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        _point.Set("uPosition", CameraRelative.ToRenderPosition(position, _view.Camera.WorldPosition)); _point.Set("uSize", (float)Math.Min(pixels, 2048)); _point.Set("uColor", color); _point.Set("uHardness", 0f);
        _point.Use(); _gl.BindVertexArray(_emptyVao); _gl.DrawArrays(PrimitiveType.Points, 0, 1); _drawCalls++;
    }

    public void Dispose()
    {
        DisposePlumes(); DisposeSprites(); DisposeEvents(); DisposeTerrain(); DisposeRelief(); DisposeScatter(); DisposeSea(); DisposeWorld(); DisposeCraft(); DisposeLines(); DisposeTargets(); DisposeFrame(); _timers.Dispose();
    }
}
