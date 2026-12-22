using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>
/// Draws the game world. Submission order does not matter: opaque geometry is
/// drawn as submitted, transparent work is queued and composited in
/// <see cref="EndFrame"/>.
/// </summary>
/// <remarks>First version: a thin layer over <see cref="ForwardRenderer"/> so the
/// rest of the game can be built against a stable API. The public surface is the
/// contract; everything behind it may be replaced.</remarks>
public sealed partial class SceneRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly ForwardRenderer _forward;
    private readonly Mesh _sphere;
    private readonly Dictionary<string, (LodSphereRenderer Lod, long Generation, double Radius)> _surfaces = new(StringComparer.Ordinal);
    private readonly List<(Sprite Sprite, SpriteBlend Blend)> _sprites = [];
    private readonly List<PlumeInstance> _plumes = [];
    private readonly Vector3[] _one = new Vector3[1];
    private SceneView _view;

    public SceneRenderer(GL gl, int framebufferWidth, int framebufferHeight)
    {
        _gl = gl; _forward = new(gl, framebufferWidth, framebufferHeight, 4);
        _sphere = _forward.CreateMesh(MeshGenerators.UvSphere(64, 32));
        _forward.SetStarfield(new StarfieldOptions(20261002, 6000));
        Height = framebufferHeight; Width = framebufferWidth;
        InitPlumes(); InitSprites();
    }

    public int Width { get; private set; }
    public int Height { get; private set; }
    public RendererStats Stats => _forward.Stats;
    public Mesh CreateMesh(MeshData data) => _forward.CreateMesh(data);
    public Texture2D CreateTexture(TextureData data) => _forward.CreateTexture(data);
    public void Resize(int width, int height) { Width = Math.Max(1, width); Height = Math.Max(1, height); _forward.Resize(Width, Height); }

    public void BeginFrame(in SceneView view)
    {
        _view = view; _sprites.Clear(); _plumes.Clear();
        _forward.BeginFrame(new FrameContext(view.Camera, view.SunPosition));
    }

    public void DrawMesh(Mesh mesh, in SurfaceMaterial material, in WorldTransform transform)
    {
        var color = material.BaseColor + new Vector4(material.Emissive, 0) + new Vector4(1, .35f, .1f, 0) * material.Heat;
        _forward.Draw(mesh, material.Emissive != Vector3.Zero ? Material.Unlit(color) : Material.Lambert(color) with { Albedo = material.Albedo }, transform);
    }

    public void DrawPlanet(in PlanetInstance planet)
    {
        var a = planet.Appearance;
        var color = new Vector4(a.Ocean is { } o ? o.DeepColor[0] : a.MidColor[0], a.Ocean is { } p ? p.DeepColor[1] : a.MidColor[1], a.Ocean is { } q ? q.DeepColor[2] : a.MidColor[2], 1);
        if (a.Kind == PlanetKind.Star || (planet.Position - _view.Camera.WorldPosition).Length > planet.Radius * 50)
        {
            _forward.Draw(_sphere, a.Kind == PlanetKind.Star ? Material.Unlit(new(1, .95f, .85f, 1)) : Material.Lambert(color), new WorldTransform(planet.Position, planet.Orientation, planet.Radius));
            return;
        }
        if (!_surfaces.TryGetValue(planet.Name, out var surface) || surface.Generation != planet.SurfaceGeneration || surface.Radius != planet.Radius)
        {
            surface.Lod?.Dispose();
            var geometry = planet.HeightAt is null || planet.HeightAmplitude == 0 ? new LodSphereGeometry(planet.Radius)
                : new LodSphereGeometry(planet.Radius, heightFunction: planet.HeightAt, heightAmplitude: planet.HeightAmplitude);
            _surfaces[planet.Name] = surface = (new LodSphereRenderer(_forward, geometry), planet.SurfaceGeneration, planet.Radius);
        }
        surface.Lod.Draw(planet.Position, planet.Orientation, _view.Camera.WorldPosition, Height / _view.Camera.VerticalFovRadians,
            Material.LambertSurface(color, planet.Radius, .06f));
    }

    public void DrawLine(ReadOnlySpan<Vec3d> points, Vector4 color, bool closed = false) => _forward.DrawPolyline(points, color, closed);
    public void DrawSprite(in Sprite sprite, SpriteBlend blend = SpriteBlend.Alpha) => _sprites.Add((sprite, blend));
    public void DrawPlume(in PlumeInstance plume) => _plumes.Add(plume);
    /// <summary>Point light for this frame. This placeholder pipeline ignores it.</summary>
    public void AddLight(in Vec3d position, Vector3 color, float radius) { }

    /// <summary>Framebuffer pixel (origin top-left) of a world point; false when behind the camera.</summary>
    public bool TryProject(in Vec3d world, out Vector2 pixel) => _forward.TryProjectToScreen(world, out pixel);

    /// <summary>Composites queued transparent work, resolves to the window and leaves state ready for UI.</summary>
    public void EndFrame()
    {
        RenderPlumes(); RenderSprites();
        _forward.EndFrame();
    }

    private double PixelsPerMeter(in Vec3d position) => Height / (2 * Math.Tan(_view.Camera.VerticalFovRadians / 2)) / Math.Max(.1, (position - _view.Camera.WorldPosition).Length);
    private void Point(in Vec3d position, double radius, Vector4 color, float minPixels)
    {
        double pixels = Math.Max(minPixels, 2 * radius * PixelsPerMeter(position));
        if (pixels < .3) return;
        _one[0] = CameraRelative.ToRenderPosition(position, _view.Camera.WorldPosition);
        _forward.DrawParticles(_one, (float)Math.Min(pixels, 4096), color);
    }

    public void Dispose()
    {
        foreach (var surface in _surfaces.Values) surface.Lod.Dispose();
        DisposePlumes(); DisposeSprites();
        _sphere.Dispose(); _forward.Dispose();
    }
}
