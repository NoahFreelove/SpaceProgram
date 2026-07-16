using System;
using System.Globalization;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;

namespace Demo.Phase9;

/// <summary>
/// Phase 9 demo: THE architecture test, grounded. A Terra-radius LOD sphere
/// SPINS while a 1 m cube sits LANDED on its equator (the cube's world
/// position is recomputed from its body-fixed point every frame, exactly
/// like a Phase 7 LANDED vessel) — the cube must ride the rotating ground
/// with zero visible jitter, gap, or slide at 5 m camera distance, with the
/// body at 1e8 m (key 1) and 1e11 m (key 2) from the origin. Scroll from
/// the cube to full-planet view: patches split and merge under a 1 px
/// screen-error budget with hysteresis; no cracks, no pop, no oscillation.
/// O toggles the acceptance auto-orbit (camera circling the cube at 5 m).
/// </summary>
public sealed class Phase9App : IEngineApp
{
    private const double BodyRadius = 6.371e6;              // Terra-scale
    private const double SpinPeriodSeconds = 600.0;         // fast enough to see
    private static readonly Vec3d BodyNearPosition = new(1e8, 0.0, 0.0);
    private static readonly Vec3d BodyFarPosition = new(1e11, 0.0, 0.0);
    // +Z exactly: the demo cube is BODY-AXIS aligned, so its ground point
    // must be axis-aligned too or the cube tilts off local vertical
    // (review wf_e321b7ba: the draft's (0.2,0.05,1) point tilted it 11.65°
    // — a 13 cm corner gap at the 5 m orbit that would read as an LOD
    // failure). Sphere fall-off under the 1 m footprint is ~40 nm.
    private static readonly Vec3d CubeBodyFixedDirection = Vec3d.UnitZ;

    private readonly WindowLoop _loop;
    private readonly MapCamera _camera = new(initialDistance: 5.0) { MinDistance = 2.0 };

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private LodSphereRenderer? _lodSphere;
    private ImGuiOverlay? _imgui;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;
    private int _framebufferHeight = 1080;
    private bool _farScene;
    private bool _autoOrbit;
    private double _orbitAngle;
    private double _spinAngle;                              // demo clock, render-side

    public Phase9App(WindowLoop loop) => _loop = loop;

    public double FixedDeltaTime => 0.02;

    public void Initialize(IPlatformContext context)
    {
        _context = context;
        if (context.IsHeadless)
            return;

        GL gl = context.Gl!;
        var fb = context.Window!.FramebufferSize;
        _framebufferHeight = fb.Y;
        _renderer = new ForwardRenderer(gl, fb.X, fb.Y);
        context.Window!.FramebufferResize += size =>
        {
            _framebufferHeight = size.Y;
            _renderer.Resize(size.X, size.Y);
        };

        _lodSphere = new LodSphereRenderer(_renderer,
            new LodSphereGeometry(BodyRadius));
        _cubeMesh = _renderer.CreateMesh(MeshGenerators.Cube());
        _renderer.SetStarfield(new StarfieldOptions(Seed: 20260716, StarCount: 6144));
        _imgui = new ImGuiOverlay(gl, context.Window!, context.Input!);
        _camera.Attach(context.Input!);

        foreach (IKeyboard keyboard in context.Input!.Keyboards)
            keyboard.KeyDown += OnKeyDown;
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        switch (key)
        {
            case Key.Escape: _loop.RequestExit(); break;
            case Key.O: _autoOrbit = !_autoOrbit; break;
            case Key.Number1: _farScene = false; break;
            case Key.Number2: _farScene = true; break;
            case Key.V: _camera.Distance = 5.0; break;
        }
    }

    public void FixedTick()
    {
        // Pure rendering demo: no simulation state (the LANDED-cube math is
        // render-side, mirroring what a Phase 7 vessel's analytic state
        // would produce at the same angle).
    }

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _spinAngle = (_spinAngle
            + 2.0 * Math.PI * frameDeltaSeconds / SpinPeriodSeconds) % (2.0 * Math.PI);
        if (_autoOrbit)
        {
            _orbitAngle += frameDeltaSeconds * 0.4;
            _camera.YawRadians = _orbitAngle;
            _camera.PitchRadians = -0.25;
            _camera.Distance = 5.0;
        }
        _camera.Update(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        Vec3d bodyPosition = _farScene ? BodyFarPosition : BodyNearPosition;
        QuatD spin = QuatD.FromAxisAngle(Vec3d.UnitY, _spinAngle);
        // The grounded cube: body-fixed point rotated by the spin, world
        // position composed in doubles — the render-side twin of a LANDED
        // vessel's analytic state (Phase 7).
        Vec3d cubeBodyFixed = CubeBodyFixedDirection * (BodyRadius + 0.5);
        Vec3d cubePosition = bodyPosition + spin.Rotate(cubeBodyFixed);
        _camera.FocusPoint = cubePosition;

        var camera = new CameraState(
            _camera.Position, _camera.Orientation,
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, SunWorldPosition: Vec3d.Zero));

        double pixelsPerRadian = _framebufferHeight / (Math.PI / 3.0);
        _lodSphere!.Draw(bodyPosition, spin, _camera.Position, pixelsPerRadian,
            Material.Lambert(new Vector4(0.30f, 0.55f, 0.90f, 1f)));
        _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.95f, 0.85f, 0.30f, 1f)),
            new WorldTransform(cubePosition, spin, 1.0));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawOverlay(bodyPosition);
        _imgui.Render();
    }

    private void DrawOverlay(in Vec3d bodyPosition)
    {
        ImGui.Begin("Phase 9 — chunked LOD sphere");
        double altitude = (_camera.Position - bodyPosition).Length - BodyRadius;
        ImGui.Text($"scene = body at {(_farScene ? "1e11" : "1e8")} m from origin   " +
                   $"camera altitude = {FormatMeters(altitude)}");
        ImGui.Text($"camera distance to cube = {FormatMeters(_camera.Distance)}   " +
                   $"auto-orbit = {(_autoOrbit ? "ON (5 m acceptance circle)" : "off")}");
        ImGui.SeparatorText("LOD");
        var geometry = _lodSphere!.Geometry;
        int maxDepth = 0;
        foreach (LodPatchId id in geometry.Selected)
            maxDepth = Math.Max(maxDepth, id.Depth);
        ImGui.Text($"patches = {geometry.Selected.Count} (budget 640, live GPU " +
                   $"{_lodSphere.LivePatchCount})   deepest = {maxDepth}/{geometry.MaxDepth}");
        ImGui.Text("split > 1.0 px, merge < 0.45 px (hysteresis, PRECISION §31)");
        ImGui.SeparatorText("NEXT");
        ImGui.TextWrapped(
            "Press O: the camera circles the cube at 5 m while the planet spins " +
            "under it — the cube must sit ON the ground, no jitter, no gap, no " +
            "sliding. Then scroll out to the whole planet and back in: smooth " +
            "silhouette at every zoom, no cracks or popping at patch seams. " +
            "Press 2 and repeat everything at 1e11 m from the origin.");
        ImGui.Text("O auto-orbit   1/2 near/far scene   V snap to 5 m   " +
                   "RMB drag rotate   scroll zoom   Esc quit");
        ImGui.End();
    }

    private static string FormatMeters(double meters) =>
        Math.Abs(meters) >= 1e4
            ? (meters / 1000.0).ToString("N1", CultureInfo.InvariantCulture) + " km"
            : meters.ToString("N2", CultureInfo.InvariantCulture) + " m";

    public void Shutdown()
    {
        _lodSphere?.Dispose();
        _cubeMesh?.Dispose();
        _imgui?.Dispose();
        _renderer?.Dispose();
    }
}
