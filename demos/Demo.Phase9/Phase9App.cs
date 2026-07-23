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
    private Texture2D? _planetTexture;
    private bool _textured = true;
    private double _lastFrameDelta;
    private int _framebufferHeight = 1080;
    private bool _farScene;
    private bool _autoOrbit;
    private double _autoOrbitDistance = 5.0;
    private double _orbitAngle;
    // Start near local noon at the cube: the sun sits at the origin and
    // the body at +X, so the body-fixed +Z ground point is subsolar at
    // spin angle 3π/2 ≈ 4.71 (it began at 0 = the terminator, which made
    // the whole acceptance scene near-black in the first capture). The
    // 600 s spin then walks the cube through a visible day-night cycle.
    private double _spinAngle = 4.55;                       // demo clock, render-side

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
        // Phase 6 round 5: equirect graticule on the LOD sphere — textures
        // riding THE architecture test. T falls back to the Phase 9 checker.
        _planetTexture = _renderer.CreateTexture(
            TextureLoader.Load(GraticuleTexture.EnsureGenerated()));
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
            case Key.O: _autoOrbit = !_autoOrbit; _autoOrbitDistance = 5.0; break;
            case Key.Number1: _farScene = false; break;
            case Key.Number2: _farScene = true; break;
            case Key.T: _textured = !_textured; break;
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
            _orbitAngle += frameDeltaSeconds * 0.4;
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

        // Camera up: local vertical near the ground, blending to universal
        // +Y when zoomed out (Noah's Phase 9 UAT note — "bottom of screen
        // towards the center" low, universal down when orbiting/beyond).
        double focusAltitude = (cubePosition - bodyPosition).Length - BodyRadius;
        double effectiveAltitude = focusAltitude + _camera.Distance;
        double blend = Math.Clamp((effectiveAltitude - 1.0e5) / 9.0e5, 0.0, 1.0);
        Vec3d radialUp = (cubePosition - bodyPosition).Normalized();
        Vec3d blended = radialUp * (1.0 - blend) + Vec3d.UnitY * blend;
        _camera.UpVector = blended.LengthSquared > 1e-12
            ? blended.Normalized() : Vec3d.UnitY;

        // Auto-orbit circles in the LOCAL TANGENT frame at constant
        // altitude — a world-yaw orbit (the Phase 1 pattern) sinks below
        // the ground as it sweeps, because the orbit plane tilts against
        // the local horizontal (found by the Phase 9 remote-UAT capture:
        // altitude decayed +5.3 m → −2.4 m across half a turn).
        CameraState camera = _autoOrbit
            ? AutoOrbitCamera(cubePosition, bodyPosition)
            : ManualCamera(bodyPosition);
        _renderer!.BeginFrame(new FrameContext(camera, SunWorldPosition: Vec3d.Zero));

        double pixelsPerRadian = _framebufferHeight / (Math.PI / 3.0);
        // Texture AND checker compose (round 5): the graticule gives global
        // orientation, the §32 screen-footprint checker keeps near-surface
        // parallax cues alive — at 5 m any global texture is one flat texel.
        Material ground = _textured
            ? Material.LambertSurface(Vector4.One, BodyRadius) with { Albedo = _planetTexture }
            : Material.LambertSurface(new Vector4(0.30f, 0.55f, 0.90f, 1f), BodyRadius);
        _lodSphere!.Draw(bodyPosition, spin, camera.WorldPosition, pixelsPerRadian, ground);
        _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.95f, 0.85f, 0.30f, 1f)),
            new WorldTransform(cubePosition, spin, 1.0));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawOverlay(bodyPosition, camera.WorldPosition);
        _imgui.Render();
    }

    /// <summary>MapCamera's pose, ground-clamped: its world-axis orbit
    /// knows nothing about the surface, so RMB-drag or scroll near the
    /// ground could park the camera below it (the second remote-UAT
    /// capture measured −77 m at a 6 km zoom). Push radially out to a
    /// 1.5 m altitude floor; orientation is left as-is.</summary>
    private CameraState ManualCamera(in Vec3d bodyPosition)
    {
        Vec3d position = _camera.Position;
        Vec3d radial = position - bodyPosition;
        if (radial.Length < BodyRadius + 1.5)
            position = bodyPosition + radial.Normalized() * (BodyRadius + 1.5);
        return new CameraState(position, _camera.Orientation,
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
    }

    /// <summary>The acceptance orbit, surface-aligned: a circle in the
    /// local tangent plane at 0.35 rad elevation, looking at the cube with
    /// local-vertical up. Distance defaults to the 5 m acceptance circle.</summary>
    private CameraState AutoOrbitCamera(in Vec3d cubePosition, in Vec3d bodyPosition)
    {
        double distance = _autoOrbitDistance;
        const double elevation = 0.35;
        Vec3d up = (cubePosition - bodyPosition).Normalized();
        Vec3d reference = Math.Abs(up.Y) < 0.9 ? Vec3d.UnitY : Vec3d.UnitX;
        Vec3d east = Vec3d.Cross(reference, up).Normalized();
        Vec3d north = Vec3d.Cross(up, east);
        Vec3d offset =
            (east * Math.Cos(_orbitAngle) + north * Math.Sin(_orbitAngle))
                * (distance * Math.Cos(elevation))
            + up * (distance * Math.Sin(elevation));
        Vec3d position = cubePosition + offset;
        Vec3d forward = (cubePosition - position).Normalized();
        Vec3d right = Vec3d.Cross(forward, up).Normalized();
        Vec3d cameraUp = Vec3d.Cross(right, forward);
        return new CameraState(position, LookRotation(right, cameraUp, forward),
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
    }

    /// <summary>Camera→world basis (camera looks down −Z) to a unit QuatD —
    /// standard trace-branch matrix-to-quaternion conversion, doubles.</summary>
    private static QuatD LookRotation(in Vec3d right, in Vec3d up, in Vec3d forward)
    {
        double m00 = right.X, m01 = up.X, m02 = -forward.X;
        double m10 = right.Y, m11 = up.Y, m12 = -forward.Y;
        double m20 = right.Z, m21 = up.Z, m22 = -forward.Z;
        double trace = m00 + m11 + m22;
        double x, y, z, w;
        if (trace > 0.0)
        {
            double s = Math.Sqrt(trace + 1.0) * 2.0;
            w = 0.25 * s; x = (m21 - m12) / s; y = (m02 - m20) / s; z = (m10 - m01) / s;
        }
        else if (m00 > m11 && m00 > m22)
        {
            double s = Math.Sqrt(1.0 + m00 - m11 - m22) * 2.0;
            w = (m21 - m12) / s; x = 0.25 * s; y = (m01 + m10) / s; z = (m02 + m20) / s;
        }
        else if (m11 > m22)
        {
            double s = Math.Sqrt(1.0 + m11 - m00 - m22) * 2.0;
            w = (m02 - m20) / s; x = (m01 + m10) / s; y = 0.25 * s; z = (m12 + m21) / s;
        }
        else
        {
            double s = Math.Sqrt(1.0 + m22 - m00 - m11) * 2.0;
            w = (m10 - m01) / s; x = (m02 + m20) / s; y = (m12 + m21) / s; z = 0.25 * s;
        }
        return new QuatD(x, y, z, w).Normalized();
    }

    private void DrawOverlay(in Vec3d bodyPosition, in Vec3d cameraPosition)
    {
        ImGui.Begin("Phase 9 — chunked LOD sphere");
        double altitude = (cameraPosition - bodyPosition).Length - BodyRadius;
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
            "Press 2 and repeat everything at 1e11 m from the origin. " +
            "Round 5: the surface is a generated equirect graticule (10°/30° " +
            "grid) — lines must stay continuous across patch seams at every " +
            "zoom, with no smearing at the dateline. Convention check: equator " +
            "cyan, prime meridian red, 90°-EAST green — green leads red " +
            "across the sky as the planet spins prograde.");
        ImGui.Text($"texture = {(_textured ? "graticule (T for checker)" : "checker (T for graticule)")}");
        ImGui.Text("O auto-orbit   1/2 near/far scene   T texture   V snap to 5 m   " +
                   "RMB drag rotate   scroll zoom   Esc quit");
        ImGui.End();
    }

    private static string FormatMeters(double meters) =>
        Math.Abs(meters) >= 1e4
            ? (meters / 1000.0).ToString("N1", CultureInfo.InvariantCulture) + " km"
            : meters.ToString("N2", CultureInfo.InvariantCulture) + " m";

    public void Shutdown()
    {
        _planetTexture?.Dispose();
        _lodSphere?.Dispose();
        _cubeMesh?.Dispose();
        _imgui?.Dispose();
        _renderer?.Dispose();
    }
}
