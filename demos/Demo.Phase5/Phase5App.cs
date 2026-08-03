using System;
using System.Collections.Generic;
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

namespace Demo.Phase5;

/// <summary>
/// Phase 5 demo: two vessels propagating (one may drop to physics), a
/// scripted maneuver node executed at its exact tick under any warp with
/// its prediction drawn ahead of time, and F5/F9 save/load — reload
/// mid-mission and the trajectories are identical.
/// </summary>
public sealed class Phase5App : IEngineApp
{
    private readonly WindowLoop _loop;
    private readonly TimeWarp _warp = new();

    private StarSystem _system;
    private SimClock _clock;
    private SimulationModeController _controller;
    private BodyStateController _bodyController;
    private Vessel _active;
    private Vessel _background;

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private Mesh? _sphereMesh;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;
    private double _renderTime;
    private long _appliedWarp = 1;
    private string _statusLine = "ready";

    private IReadOnlyList<TrajectoryPredictor.Leg>? _prediction;
    private Vec3d[][] _predictionLines = [];

    private Func<double, Vec3d>? _followTarget;
    private Vec3d _followOffset;
    private Vec3d _lastCameraSet;
    private readonly DebugFlyCamera _camera = new(Vec3d.Zero, initialMoveSpeed: 10.0);

    private string SavePath => Path.Combine(AppContext.BaseDirectory, "save.json");

    public Phase5App(WindowLoop loop)
    {
        _loop = loop;
        (_system, _clock, _controller, _bodyController, _active, _background) = BuildWorld();
    }

    private static (StarSystem, SimClock, SimulationModeController, BodyStateController, Vessel, Vessel)
        BuildWorld()
    {
        StarSystem system = StarSystem.LoadFromJsonFile(
            Path.Combine(AppContext.BaseDirectory, "system.json"));
        CelestialBody terra = system["Terra"];
        var clock = new SimClock(0.02);
        var controller = new SimulationModeController(clock);
        var active = new Vessel("Pioneer", terra, new OrbitalElements(
            6.771e6, 0.01, 0.2, 0.3, 0.7, 0.0, 0.0, terra.GravitationalParameter), massKg: 2000.0);
        var background = new Vessel("Relay", terra, new OrbitalElements(
            4.2164e7, 0.0002, 0.001, 0.0, 0.0, 1.0, 0.0, terra.GravitationalParameter));
        controller.Register(active);
        controller.Register(background);
        // Phase 13a: no randomness is drawn from a seed in this demo yet
        // (BodyStateController's own doc comment) — 0 is as good as any.
        var bodyController = new BodyStateController(system, clock, controller, 0UL);
        return (system, clock, controller, bodyController, active, background);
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
        _imgui = new ImGuiOverlay(gl, context.Window!, context.Input!);
        _camera.Attach(context.Input!);
        FollowActive();

        foreach (IKeyboard keyboard in context.Input!.Keyboards)
            keyboard.KeyDown += OnKeyDown;
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        switch (key)
        {
            case Key.Escape: _loop.RequestExit(); break;
            case Key.Period: _warp.Increase(); break;
            case Key.Comma: _warp.Decrease(); break;
            case Key.Slash: _warp.Reset(); break;
            case Key.V: FollowActive(); break;
            case Key.M: ScheduleScriptedManeuver(); break;
            case Key.P: TogglePhysics(); break;
            case Key.F5: SaveWorld(); break;
            case Key.F9: LoadWorld(); break;
        }
    }

    private void ScheduleScriptedManeuver()
    {
        if (_active.Mode != VesselMode.Rails)
            return;
        var node = new ManeuverNode(
            _clock.Now + (long)(120.0 / _clock.FixedDeltaTime),   // 2 minutes out
            new Vec3d(200.0, 0.0, 0.0));                          // 200 m/s prograde
        _prediction = ManeuverPlanner.PredictAfterManeuver(
            _active.Parent, _active.Orbit, node, _clock);
        _predictionLines = BuildPredictionLines(_prediction);
        _controller.ScheduleManeuver(_active, node);
        _statusLine = $"maneuver scheduled at tick {node.Time.Ticks:N0} " +
                      $"({_prediction.Count} predicted leg(s))";
    }

    private Vec3d[][] BuildPredictionLines(IReadOnlyList<TrajectoryPredictor.Leg> legs)
    {
        var lines = new List<Vec3d[]>();
        foreach (TrajectoryPredictor.Leg leg in legs)
        {
            double maxRadius = double.IsFinite(leg.Body.SoiRadius)
                ? leg.Body.SoiRadius
                : leg.Elements.PeriapsisRadius * 50.0;
            lines.Add(leg.Elements.IsHyperbolic
                ? OrbitSampler.SamplePositions(leg.Elements, 256, maxRadius)
                : OrbitSampler.SamplePositions(leg.Elements, 256));
        }
        return [.. lines];
    }

    private void TogglePhysics()
    {
        try
        {
            if (_active.Mode == VesselMode.Rails)
                _controller.SwitchToPhysics(_active);
            else
                _controller.SwitchToRails(_active);
        }
        catch (InvalidOperationException) { /* parabolic edge: ignore in demo */ }
    }

    private void SaveWorld()
    {
        File.WriteAllText(SavePath, SaveGame.Save(_system, _clock, _controller, _bodyController));
        _statusLine = $"saved -> {SavePath} (tick {_clock.TickCount:N0})";
    }

    private void LoadWorld()
    {
        if (!File.Exists(SavePath))
        {
            _statusLine = "no save file yet (F5 first)";
            return;
        }
        SaveGame.LoadResult loaded = SaveGame.Load(File.ReadAllText(SavePath));
        _system = loaded.System;
        _clock = loaded.Clock;
        _controller = loaded.Controller;
        _bodyController = loaded.BodyController;
        _active = _controller.Vessels[0];
        _background = _controller.Vessels[1];
        _prediction = null;
        _predictionLines = [];
        _warp.Reset();
        FollowActive();
        _statusLine = $"loaded <- {SavePath} (tick {_clock.TickCount:N0})";
    }

    public void FixedTick() => _appliedWarp = _controller.Advance(_warp.Factor);

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _camera.Update(frameDeltaSeconds);
        if (_followTarget is not null)
        {
            _followOffset += _camera.Position - _lastCameraSet;
            _camera.Position = _followTarget(_renderTime) + _followOffset;
            _lastCameraSet = _camera.Position;
        }
    }

    public void Render(double alpha)
    {
        _renderTime = _clock.CurrentSeconds + alpha * _appliedWarp * _clock.FixedDeltaTime;
        double t = _renderTime;

        var camera = new CameraState(
            _camera.Position, _camera.Orientation, Math.PI / 3.0, 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, _system.Root.AbsolutePosition(t)));

        DrawBodies(_system.Root, t);
        DrawVessel(_active, new Vector4(0.85f, 0.15f, 0.12f, 1f), t, alpha);
        DrawVessel(_background, new Vector4(0.3f, 0.8f, 0.4f, 1f), t, alpha);

        // Predicted trajectory (drawn until the burn news becomes old news).
        if (_prediction is not null)
        {
            for (int i = 0; i < _predictionLines.Length; i++)
            {
                TrajectoryPredictor.Leg leg = _prediction[i];
                Vec3d parentPos = leg.Body.AbsolutePosition(t);
                var points = new Vec3d[_predictionLines[i].Length];
                for (int j = 0; j < points.Length; j++)
                    points[j] = parentPos + _predictionLines[i][j];
                Vector4 color = i == 0
                    ? new Vector4(0.3f, 0.85f, 0.95f, 1f)
                    : new Vector4(0.95f, 0.65f, 0.25f, 1f);
                _renderer.DrawPolyline(points, color, closeLoop: !leg.Elements.IsHyperbolic);
            }
        }

        _renderer.EndFrame();
        _imgui!.BeginFrame(_lastFrameDelta);
        DrawOverlay(t);
        _imgui.Render();
    }

    private void DrawVessel(Vessel vessel, Vector4 color, double t, double alpha)
    {
        Vec3d position = vessel.Mode == VesselMode.Rails
            ? vessel.AbsolutePosition(t)
            : vessel.Parent.AbsolutePosition(t) + vessel.InterpolatedPhysicsPosition(alpha);
        _renderer!.Draw(_cubeMesh!, Material.Lambert(color),
            new WorldTransform(position, QuatD.Identity, 1.0));

        if (vessel.Mode == VesselMode.Rails)
        {
            Vec3d parentPos = vessel.Parent.AbsolutePosition(t);
            Vec3d[] shape = OrbitSampler.SamplePositions(vessel.Orbit, 256);
            var points = new Vec3d[shape.Length];
            for (int i = 0; i < shape.Length; i++)
                points[i] = parentPos + shape[i];
            _renderer.DrawPolyline(points, color with { W = 0.8f }, closeLoop: true);
        }
    }

    private void DrawBodies(CelestialBody body, double t)
    {
        Material material = body.Parent is null
            ? Material.Unlit(new Vector4(1.0f, 0.93f, 0.75f, 1f))
            : Material.Lambert(new Vector4(0.5f, 0.55f, 0.6f, 1f));
        _renderer!.Draw(_sphereMesh!, material,
            new WorldTransform(body.AbsolutePosition(t), QuatD.Identity, body.Radius));
        foreach (CelestialBody child in body.Children)
            DrawBodies(child, t);
    }

    private void DrawOverlay(double t)
    {
        ImGui.Begin("Phase 5 — sim infrastructure");
        ImGui.TextWrapped(_statusLine);

        ImGui.SeparatorText("Timeline");
        ImGui.Text($"warp = {_warp.Factor:N0}x req / {_appliedWarp:N0}x applied   tick = {_clock.TickCount:N0}");
        ImGui.Text($"t = {t.ToString("R", CultureInfo.InvariantCulture)} s");
        ImGui.Text($"scheduler: {_controller.Scheduler.PendingCount} pending" +
            (_controller.Scheduler.NextEventTime is { } n ? $", next at tick {n.Ticks:N0}" : ""));

        ImGui.SeparatorText("Vessels");
        foreach (Vessel vessel in _controller.Vessels)
            ImGui.Text($"{vessel.Name}: {vessel.Mode} @ {vessel.Parent.Name}, {vessel.MassKg:N1} kg");

        ImGui.SeparatorText("Controls");
        ImGui.Text("M: schedule +200 m/s prograde node (+2 min) with prediction");
        ImGui.Text("P: physics toggle   F5/F9: save/load   V: focus   , . / warp");
        ImGui.TextWrapped("Acceptance script: M, then warp to 1e6x — the burn fires at its " +
            "exact tick and the new orbit overlays the cyan prediction. F5, keep flying, " +
            "F9 — you are back, bit-for-bit.");
        ImGui.End();
    }

    private void FollowActive()
    {
        _followTarget = t => _active.Mode == VesselMode.Rails
            ? _active.AbsolutePosition(t)
            : _active.Parent.AbsolutePosition(t) + _active.InterpolatedPhysicsPosition(1.0);
        _followOffset = new Vec3d(0.0, 3.0, 12.0);
        _camera.Position = _followTarget(_renderTime) + _followOffset;
        _lastCameraSet = _camera.Position;
        _camera.MoveSpeed = 10.0;
    }

    public void Shutdown()
    {
        _sphereMesh?.Dispose();
        _cubeMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }
}
