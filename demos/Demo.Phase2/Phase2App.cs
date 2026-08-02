using System;
using System.Globalization;
using System.IO;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using Engine.Sim;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;

namespace Demo.Phase2;

/// <summary>
/// Phase 2 demo: the mini solar system from system.json on rails, a vessel
/// as a point in Terra orbit, warp controls 1x → 1e6x (comma/period), and a
/// live ImGui readout of the vessel's orbital elements recovered from its
/// state vectors every frame — continuously dogfooding both conversion
/// directions.
/// </summary>
/// <remarks>
/// Rails rendering evaluates analytic solutions at
/// t = tickSeconds + alpha · warp · dt: interpolation is exact evaluation,
/// not lerping, so motion stays smooth at every warp level. Sim time itself
/// remains integer ticks (Invariant 5); warp advances the clock by
/// warp-many ticks per fixed step.
/// </remarks>
public sealed class Phase2App : IEngineApp
{
    private readonly WindowLoop _loop;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly TimeWarp _warp = new();
    private readonly StarSystem _system;
    private readonly Vessel _vessel;
    private readonly DebugFlyCamera _camera;

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private Mesh? _sphereMesh;
    private Mesh? _cubeMesh;
    private readonly System.Collections.Generic.Dictionary<string, Texture2D> _bodyTextures = [];
    private double _lastFrameDelta;
    private double _renderTime;

    private Func<double, Vec3d>? _followTarget;
    private Vec3d _followOffset;
    private Vec3d _lastCameraSet;

    public Phase2App(WindowLoop loop)
    {
        _loop = loop;
        _system = StarSystem.LoadFromJsonFile(
            Path.Combine(AppContext.BaseDirectory, "system.json"));

        CelestialBody terra = _system["Terra"];
        _vessel = new Vessel("Pioneer", terra, new OrbitalElements(
            SemiMajorAxis: 6.771e6, Eccentricity: 0.01, Inclination: 0.9,
            LongitudeOfAscendingNode: 0.3, ArgumentOfPeriapsis: 0.7,
            MeanAnomalyAtEpoch: 0.0, EpochSeconds: 0.0,
            GravitationalParameter: terra.GravitationalParameter));

        _camera = new DebugFlyCamera(Vec3d.Zero, initialMoveSpeed: 1e4);
    }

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

        // Phase 6 round 5: per-planet textures from system.json's "texture"
        // fields (demo-side; the sim loader ignores them). Sample art is
        // generated at first run; drop your own equirect PNG on any path in
        // textures/ to re-skin that body.
        SampleTextures.EnsureGenerated(Path.Combine(AppContext.BaseDirectory, "textures"));
        foreach ((string name, Demo.Common.BodyDisplay display) in Demo.Common.SystemDisplay.Load(
                     Path.Combine(AppContext.BaseDirectory, "system.json")))
        {
            if (display.TexturePath is { } texturePath)
            {
                string fullPath = Path.Combine(AppContext.BaseDirectory, texturePath);
                if (File.Exists(fullPath))
                    _bodyTextures[name] = _renderer.CreateTexture(TextureLoader.Load(fullPath));
            }
        }

        _imgui = new ImGuiOverlay(gl, context.Window!, context.Input!);
        _camera.Attach(context.Input!);
        FollowVessel();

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
            case Key.Period:
                _warp.Increase();
                break;
            case Key.Comma:
                _warp.Decrease();
                break;
            case Key.Slash:
                _warp.Reset();
                break;
            case Key.V:
                FollowVessel();
                break;
        }
    }

    public void FixedTick() => _clock.Advance(_warp.Factor);

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _camera.Update(frameDeltaSeconds);

        if (_followTarget is not null)
        {
            // Fly-camera input moves the follow offset; the target's motion
            // (planet barreling along at km/s under warp) is added on top.
            _followOffset += _camera.Position - _lastCameraSet;
            _camera.Position = _followTarget(_renderTime) + _followOffset;
            _lastCameraSet = _camera.Position;
        }
    }

    public void Render(double alpha)
    {
        // Analytic rails: evaluate at the exact inter-tick instant.
        _renderTime = _clock.CurrentSeconds + alpha * _warp.Factor * _clock.FixedDeltaTime;
        double t = _renderTime;

        var camera = new CameraState(
            _camera.Position, _camera.Orientation,
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, _system.Root.AbsolutePosition(t)));

        DrawBodyRecursive(_system.Root, t);
        _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.85f, 0.15f, 0.12f, 1f)),
            new WorldTransform(_vessel.AbsolutePosition(t), QuatD.Identity, 1.0));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawOverlay(t);
        _imgui.Render();
    }

    private void DrawBodyRecursive(CelestialBody body, double t)
    {
        Material material = body.Parent is null
            ? Material.Unlit(new Vector4(1.0f, 0.93f, 0.75f, 1f))
            : Material.Lambert(BodyColor(body.Name));
        if (_bodyTextures.TryGetValue(body.Name, out Texture2D? texture))
        {
            // Textured bodies: white base so the art shows as authored
            // (texel × BaseColor); the sun keeps its warm unlit tint under
            // its subtle granulation texture.
            if (body.Parent is not null)
                material = Material.Lambert(Vector4.One);
            material = material with { Albedo = texture };
        }
        // Analytic spin (Phase 7 rotation data was always in this file;
        // textures finally make it visible — watch Terra turn under warp).
        QuatD spin = body.Rotation?.OrientationAt(t) ?? QuatD.Identity;
        _renderer!.Draw(_sphereMesh!, material,
            new WorldTransform(body.AbsolutePosition(t), spin, body.Radius));
        foreach (CelestialBody child in body.Children)
            DrawBodyRecursive(child, t);
    }

    private static Vector4 BodyColor(string name) => name switch
    {
        "Hermia" => new Vector4(0.55f, 0.52f, 0.48f, 1f),
        "Terra" => new Vector4(0.22f, 0.42f, 0.80f, 1f),
        "Luna" => new Vector4(0.62f, 0.62f, 0.60f, 1f),
        "Ares" => new Vector4(0.72f, 0.45f, 0.30f, 1f),
        "Zeus" => new Vector4(0.76f, 0.69f, 0.55f, 1f),
        _ => new Vector4(0.6f, 0.6f, 0.6f, 1f),
    };

    private void DrawOverlay(double t)
    {
        ImGui.Begin("Phase 2 — Kepler on rails");

        ImGui.SeparatorText("Time");
        ImGui.Text($"warp = {_warp.Factor:N0}x   ( , slower   . faster   / reset )");
        ImGui.Text($"tick = {_clock.TickCount:N0}");
        ImGui.Text($"t = {FormatTime(t)}   ({t.ToString("R", CultureInfo.InvariantCulture)} s)");

        ImGui.SeparatorText($"Vessel '{_vessel.Name}' — live elements (state → elements each frame)");
        OrbitalState state = _vessel.ParentRelativeState(t);
        OrbitalElements live = OrbitalMechanics.FromStateVectors(
            state.Position, state.Velocity, _vessel.Parent.GravitationalParameter, t);
        double radius = state.Position.Length;
        ImGui.Text($"a  = {live.SemiMajorAxis:N0} m      e = {live.Eccentricity:0.000000}");
        ImGui.Text($"i  = {live.Inclination:0.000000} rad   Ω = {live.LongitudeOfAscendingNode:0.000000} rad");
        ImGui.Text($"ω  = {live.ArgumentOfPeriapsis:0.000000} rad   M₀ = {live.MeanAnomalyAtEpoch:0.000000} rad");
        ImGui.Text($"alt = {(radius - _vessel.Parent.Radius) / 1000.0:N1} km   |v| = {state.Velocity.Length:N1} m/s");
        ImGui.Text($"Ap = {(live.ApoapsisRadius - _vessel.Parent.Radius) / 1000.0:N1} km   Pe = {(live.PeriapsisRadius - _vessel.Parent.Radius) / 1000.0:N1} km   T = {live.Period:N0} s");

        ImGui.SeparatorText("Focus");
        if (ImGui.Button("Vessel (V)"))
            FollowVessel();
        foreach (CelestialBody body in _system.Bodies)
        {
            if (ImGui.Button(body.Name))
                FollowBody(body);
        }

        ImGui.SeparatorText("Camera");
        ImGui.Text($"X = {_camera.Position.X.ToString("R", CultureInfo.InvariantCulture)}");
        ImGui.Text($"Y = {_camera.Position.Y.ToString("R", CultureInfo.InvariantCulture)}");
        ImGui.Text($"Z = {_camera.Position.Z.ToString("R", CultureInfo.InvariantCulture)}");
        ImGui.Text($"speed = {_camera.MoveSpeed:N0} m/s   draws = {_renderer!.Stats.DrawCalls}");
        ImGui.Text("RMB look · WASD/EQ move · scroll speed · Esc quit");
        ImGui.End();
    }

    private void FollowVessel()
    {
        _followTarget = _vessel.AbsolutePosition;
        _followOffset = new Vec3d(0.0, 3.0, 12.0);
        SnapCamera();
        _camera.MoveSpeed = 10.0;
    }

    private void FollowBody(CelestialBody body)
    {
        _followTarget = body.AbsolutePosition;
        _followOffset = new Vec3d(0.0, body.Radius * 0.5, body.Radius * 3.5);
        SnapCamera();
        _camera.MoveSpeed = body.Radius * 0.2;
    }

    private void SnapCamera()
    {
        double t = _renderTime;
        _camera.Position = _followTarget!(t) + _followOffset;
        _lastCameraSet = _camera.Position;
        Vec3d forward = (_followTarget(t) - _camera.Position).Normalized();
        _camera.PitchRadians = Math.Asin(Math.Clamp(forward.Y, -1.0, 1.0));
        _camera.YawRadians = Math.Atan2(-forward.X, -forward.Z);
    }

    private static string FormatTime(double seconds)
    {
        double d = seconds / 86_400.0;
        int years = (int)(d / 365.25);
        double days = d - years * 365.25;
        return $"y{years} d{days:0.00}";
    }

    public void Shutdown()
    {
        foreach (Texture2D texture in _bodyTextures.Values)
            texture.Dispose();
        _sphereMesh?.Dispose();
        _cubeMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }
}
