using System;
using System.Globalization;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;

namespace Demo.Phase1;

/// <summary>
/// Phase 1 demo: sun + planet-scale spheres at real distances, two 1 m cube
/// "vessels" at the acceptance positions (1e8 and 1e11 m), fly camera, and
/// an auto-orbit mode that reproduces THE architecture test exactly: camera
/// circling a cube at 5 m. Watch for any jitter in position or depth.
/// </summary>
/// <remarks>
/// The sun radius is shrunk to 5e7 m (real: 6.96e8) so the contract's
/// (1e8, 0, 0) acceptance point sits outside it; planets keep real-ish radii
/// and distances. Real system data arrives with Phase 2's JSON loader.
/// </remarks>
public sealed class Phase1App : IEngineApp
{
    private sealed record Body(string Name, Vec3d Position, double Radius, Material Material);

    private static readonly Vec3d CubeNearPosition = new(1e8, 0.0, 0.0);
    private static readonly Vec3d CubeFarPosition = new(1e11, 0.0, 0.0);

    private static readonly Body[] Bodies =
    [
        new("Sun (shrunk 5e7)", Vec3d.Zero, 5e7, Material.Unlit(new Vector4(1.0f, 0.93f, 0.75f, 1f))),
        new("Cinder", new Vec3d(5.8e10, 0.0, 0.0), 2.44e6, Material.Lambert(new Vector4(0.55f, 0.52f, 0.48f, 1f))),
        new("Azure", new Vec3d(0.0, 0.0, -1.496e11), 6.37e6, Material.Lambert(new Vector4(0.22f, 0.42f, 0.80f, 1f))),
        new("Azure's moon", new Vec3d(3.84e8, 0.0, -1.496e11), 1.74e6, Material.Lambert(new Vector4(0.62f, 0.62f, 0.60f, 1f))),
        new("Rust", new Vec3d(-2.28e11, 0.0, 0.0), 3.39e6, Material.Lambert(new Vector4(0.72f, 0.45f, 0.30f, 1f))),
        new("Giant", new Vec3d(0.0, 0.0, 7.78e11), 7.15e7, Material.Lambert(new Vector4(0.76f, 0.69f, 0.55f, 1f))),
    ];

    private readonly WindowLoop _loop;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly DebugFlyCamera _camera = new(CubeNearPosition + new Vec3d(0.0, 1.5, 8.0), initialMoveSpeed: 5.0);

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private Mesh? _sphereMesh;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;

    private bool _autoOrbit;
    private bool _orbitFarCube;
    private double _orbitAngle;

    public Phase1App(WindowLoop loop) => _loop = loop;

    public double FixedDeltaTime => _clock.FixedDeltaTime;

    public void Initialize(IPlatformContext context)
    {
        _context = context;
        if (context.IsHeadless)
            return;

        GL gl = context.Gl!;
        var fb = context.Window!.FramebufferSize;
        _renderer = new ForwardRenderer(gl, fb.X, fb.Y);
        context.Window!.FramebufferResize += size => _renderer.Resize(size.X, size.Y);

        _sphereMesh = _renderer.CreateMesh(MeshGenerators.UvSphere(64, 32));
        _cubeMesh = _renderer.CreateMesh(MeshGenerators.Cube());
        _renderer.SetStarfield(new StarfieldOptions(Seed: 20260711, StarCount: 6144));

        _imgui = new ImGuiOverlay(gl, context.Window!, context.Input!);
        _camera.Attach(context.Input!);
        LookAt(CubeNearPosition);

        foreach (IKeyboard keyboard in context.Input!.Keyboards)
            keyboard.KeyDown += OnKeyDown;
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        switch (key)
        {
            case Key.Escape:
                _loop.RequestExit();
                break;
            case Key.O:
                _autoOrbit = !_autoOrbit;
                break;
            case Key.Number1:
                TeleportToCube(far: false);
                break;
            case Key.Number2:
                TeleportToCube(far: true);
                break;
        }
    }

    public void FixedTick() => _clock.Advance();

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        if (_autoOrbit)
        {
            // THE architecture test: circle the cube at exactly 5 m.
            _orbitAngle += frameDeltaSeconds * 0.4;
            Vec3d cube = _orbitFarCube ? CubeFarPosition : CubeNearPosition;
            Vec3d dir = new Vec3d(Math.Cos(_orbitAngle), 0.28, Math.Sin(_orbitAngle)).Normalized();
            _camera.Position = cube + dir * 5.0;
            LookAt(cube);
        }
        else
        {
            _camera.Update(frameDeltaSeconds);
        }
    }

    public void Render(double alpha)
    {
        var camera = new CameraState(
            _camera.Position, _camera.Orientation,
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, SunWorldPosition: Vec3d.Zero));

        foreach (Body body in Bodies)
            _renderer.Draw(_sphereMesh!, body.Material, new WorldTransform(body.Position, QuatD.Identity, body.Radius));

        var cubeMaterial = Material.Lambert(new Vector4(0.85f, 0.15f, 0.12f, 1f));
        _renderer.Draw(_cubeMesh!, cubeMaterial, new WorldTransform(CubeNearPosition, QuatD.Identity, 1.0));
        _renderer.Draw(_cubeMesh!, cubeMaterial, new WorldTransform(CubeFarPosition, QuatD.Identity, 1.0));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawOverlay();
        _imgui.Render();
    }

    private void DrawOverlay()
    {
        ImGui.Begin("Phase 1 — renderer core");

        ImGui.SeparatorText("Acceptance: orbit a 1 m cube at 5 m");
        bool orbit = _autoOrbit;
        if (ImGui.Checkbox("Auto-orbit (O)", ref orbit))
            _autoOrbit = orbit;
        bool far = _orbitFarCube;
        if (ImGui.Checkbox("Far cube (1e11 m) instead of near (1e8 m)", ref far))
        {
            _orbitFarCube = far;
            if (_autoOrbit)
                TeleportToCube(far);
        }
        if (ImGui.Button("Teleport to near cube (1)"))
            TeleportToCube(far: false);
        ImGui.SameLine();
        if (ImGui.Button("Teleport to far cube (2)"))
            TeleportToCube(far: true);

        ImGui.SeparatorText("Camera world position (full precision)");
        ImGui.Text($"X = {R(_camera.Position.X)} m");
        ImGui.Text($"Y = {R(_camera.Position.Y)} m");
        ImGui.Text($"Z = {R(_camera.Position.Z)} m");
        ImGui.Text($"speed = {_camera.MoveSpeed:0.###} m/s (scroll x2, Shift x10)");

        ImGui.SeparatorText("Renderer");
        RendererStats stats = _renderer!.Stats;
        ImGui.Text($"draw calls = {stats.DrawCalls}   triangles = {stats.Triangles}");
        ImGui.Text($"tick = {_clock.TickCount}");

        ImGui.SeparatorText("Bodies (teleport)");
        foreach (Body body in Bodies)
        {
            if (ImGui.Button($"{body.Name}"))
            {
                _autoOrbit = false;
                _camera.Position = body.Position + new Vec3d(0.0, body.Radius * 0.5, body.Radius * 3.0);
                _camera.MoveSpeed = body.Radius * 0.2;
                LookAt(body.Position);
            }
        }

        ImGui.SeparatorText("Controls");
        ImGui.Text("RMB drag: look   WASD/EQ: move   O: orbit   Esc: quit");
        ImGui.End();
    }

    private void TeleportToCube(bool far)
    {
        _orbitFarCube = far;
        _orbitAngle = 0.0;
        Vec3d cube = far ? CubeFarPosition : CubeNearPosition;
        _camera.Position = cube + new Vec3d(0.0, 1.5, 8.0);
        _camera.MoveSpeed = 5.0;
        LookAt(cube);
    }

    private void LookAt(Vec3d target)
    {
        Vec3d forward = (target - _camera.Position).Normalized();
        _camera.PitchRadians = Math.Asin(Math.Clamp(forward.Y, -1.0, 1.0));
        _camera.YawRadians = Math.Atan2(-forward.X, -forward.Z);
    }

    private static string R(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    public void Shutdown()
    {
        _sphereMesh?.Dispose();
        _cubeMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }
}
