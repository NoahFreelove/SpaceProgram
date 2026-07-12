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

namespace Demo.Phase4;

/// <summary>
/// Phase 4 demo. P drops the vessel off rails into physics mode; hold F to
/// burn prograde and watch the live orbit line change; P again recovers
/// rails elements. L replaces the vessel's orbit with a computed
/// Luna-intercept transfer — warp up (physics warp clamps at 4x; go rails
/// for 1e6x) and watch the SOI handoff reparent it to Luna.
/// </summary>
public sealed class Phase4App : IEngineApp
{
    private const double ThrustPower = 5_000.0;   // N

    private readonly WindowLoop _loop;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly TimeWarp _warp = new();
    private readonly StarSystem _system;
    private readonly SimulationModeController _controller;
    private readonly Vessel _vessel;
    private readonly DebugFlyCamera _camera = new(Vec3d.Zero, initialMoveSpeed: 10.0);

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private Mesh? _sphereMesh;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;
    private double _renderTime;
    private long _appliedWarp = 1;
    // The explicit command channel from input to sim (IEngineApp's
    // determinism boundary): FrameUpdate WRITES the pending command,
    // FixedTick is the only READER and applies it at the tick boundary.
    // Review wf_54df589b-40a: a raw frame-sampled bool read mid-tick blurred
    // the boundary; this is the depth-1 command queue form of the same input.
    private bool _thrustCommandPending;
    private string _lastSoiParent;

    private Vec3d[] _orbitLine = [];
    private OrbitalElements _orbitLineElements;
    private CelestialBody? _orbitLineParent;
    private double _orbitLineMaxRadius;
    private int _framebufferHeight = 1080;

    private Func<double, Vec3d>? _followTarget;
    private Vec3d _followOffset;
    private Vec3d _lastCameraSet;

    public Phase4App(WindowLoop loop)
    {
        _loop = loop;
        _system = StarSystem.LoadFromJsonFile(
            Path.Combine(AppContext.BaseDirectory, "system.json"));

        CelestialBody terra = _system["Terra"];
        _vessel = new Vessel("Pioneer", terra, new OrbitalElements(
            6.771e6, 0.01, 0.2, 0.3, 0.7, 0.0, 0.0, terra.GravitationalParameter),
            massKg: 2000.0, exhaustVelocity: 3000.0);
        _controller = new SimulationModeController(_clock);
        _controller.Register(_vessel);
        _lastSoiParent = _vessel.Parent.Name;
    }

    public double FixedDeltaTime => _clock.FixedDeltaTime;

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

        _sphereMesh = _renderer.CreateMesh(MeshGenerators.UvSphere(64, 32));
        _cubeMesh = _renderer.CreateMesh(MeshGenerators.Cube());
        _renderer.SetStarfield(new StarfieldOptions(Seed: 20260711, StarCount: 6144));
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
            case Key.Escape: _loop.RequestExit(); break;
            case Key.Period: _warp.Increase(); break;
            case Key.Comma: _warp.Decrease(); break;
            case Key.Slash: _warp.Reset(); break;
            case Key.V: FollowVessel(); break;
            case Key.P: ToggleMode(); break;
            case Key.L: SpawnLunaTransfer(); break;
        }
    }

    private void ToggleMode()
    {
        try
        {
            if (_vessel.Mode == VesselMode.Rails)
                _controller.SwitchToPhysics(_vessel);
            else
                _controller.SwitchToRails(_vessel);
        }
        catch (InvalidOperationException)
        {
            // Parabolic-band edge or double-switch race from key repeat: ignore in the demo.
        }
    }

    /// <summary>Replaces the orbit with a Terra-frame transfer whose apoapsis
    /// meets Luna half an orbit from now (rails only).</summary>
    private void SpawnLunaTransfer()
    {
        if (_vessel.Mode != VesselMode.Rails || _vessel.Parent.Name != "Terra")
            return;

        CelestialBody terra = _system["Terra"];
        CelestialBody luna = _system["Luna"];
        double t = _clock.CurrentSeconds;

        const double periapsis = 6.671e6;               // 300 km
        double apoapsis = luna.Orbit!.Value.SemiMajorAxis;
        double a = (periapsis + apoapsis) / 2.0;
        double e = (apoapsis - periapsis) / (apoapsis + periapsis);
        double halfPeriod = Math.PI * Math.Sqrt(a * a * a / terra.GravitationalParameter);

        // Aim the apoapsis at Luna's longitude half a transfer period from now.
        Vec3d lunaPos = luna.ParentRelativeState(t).Position;
        double lunaLongitude = Math.Atan2(-lunaPos.Z, lunaPos.X);
        double target = lunaLongitude + luna.Orbit!.Value.MeanMotion * halfPeriod;
        double argPe = OrbitalMechanics.Wrap2Pi(target - Math.PI);

        var transfer = new OrbitalElements(
            a, e, 0.0, 0.0, argPe, 0.0, t, terra.GravitationalParameter);
        // Through the chokepoint (Invariant 7): scenario orbit replacement
        // is a controller operation, same as mode switches.
        _controller.SetRailsOrbit(_vessel, transfer);
    }

    public void FixedTick()
    {
        // Consume the command channel; thrust state is then pure sim input.
        bool burn = _thrustCommandPending;
        if (_vessel.Mode == VesselMode.Physics && burn && _vessel.PhysicsVelocity.LengthSquared > 0.0)
        {
            _vessel.ThrustDirection = _vessel.PhysicsVelocity.Normalized();
            _vessel.ThrustNewtons = ThrustPower;
        }
        else
        {
            _vessel.ThrustNewtons = 0.0;
        }
        _appliedWarp = _controller.Advance(_warp.Factor);
    }

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _thrustCommandPending = _context?.Input?.Keyboards is [var kb, ..] && kb.IsKeyPressed(Key.F);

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
            _camera.Position, _camera.Orientation,
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, _system.Root.AbsolutePosition(t)));

        DrawBodies(_system.Root, t);
        DrawVesselOrbit(t);
        _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.85f, 0.15f, 0.12f, 1f)),
            new WorldTransform(VesselRenderPosition(t, alpha), QuatD.Identity, 1.0));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawOverlay(t);
        _imgui.Render();
    }

    private Vec3d VesselRenderPosition(double t, double alpha) =>
        _vessel.Mode == VesselMode.Rails
            ? _vessel.AbsolutePosition(t)
            : _vessel.Parent.AbsolutePosition(t) + _vessel.InterpolatedPhysicsPosition(alpha);

    private void DrawVesselOrbit(double t)
    {
        // Rails: cache by elements. Physics: live elements each frame.
        OrbitalElements elements;
        if (_vessel.Mode == VesselMode.Rails)
        {
            elements = _vessel.Orbit;
        }
        else
        {
            try
            {
                elements = OrbitalMechanics.FromStateVectors(
                    _vessel.PhysicsPosition, _vessel.PhysicsVelocity,
                    _vessel.Parent.GravitationalParameter, t);
            }
            catch (InvalidOperationException)
            {
                return;   // parabolic band mid-burn: skip the line this frame
            }
        }

        if (_orbitLineParent != _vessel.Parent || elements != _orbitLineElements)
        {
            _orbitLineElements = elements;
            _orbitLineParent = _vessel.Parent;
            _orbitLineMaxRadius = _vessel.Parent.SoiRadius is double.PositiveInfinity
                ? elements.PeriapsisRadius * 50.0 : _vessel.Parent.SoiRadius;
            _orbitLine = elements.IsHyperbolic
                ? OrbitSampler.SamplePositions(elements, 512, _orbitLineMaxRadius)
                : OrbitSampler.SamplePositions(elements, 512);
        }

        // Phase 6: quarter-pixel local-arc splice (UAT-1 class, BOTH
        // regimes) — the line passes through the vessel at any zoom.
        Vec3d parentPos = _vessel.Parent.AbsolutePosition(t);
        Vec3d[] shape = _orbitLine;
        double cameraDistance =
            (_camera.Position - (parentPos + _vessel.ParentRelativeState(t).Position)).Length;
        double budget = 0.25 * cameraDistance * (Math.PI / 3.0) / Math.Max(1, _framebufferHeight);
        if (budget > 0.0 && WorstChordSagitta(elements) > budget)
        {
            double meanAnomaly = elements.MeanAnomalyAt(t);
            shape = elements.IsHyperbolic
                ? OrbitSampler.SamplePositionsWithLocalArc(elements, _orbitLine,
                    KeplerSolver.SolveHyperbolicAnomaly(meanAnomaly, elements.Eccentricity),
                    budget, _orbitLineMaxRadius)
                : OrbitSampler.SamplePositionsWithLocalArc(elements, _orbitLine,
                    KeplerSolver.SolveEccentricAnomaly(meanAnomaly, elements.Eccentricity),
                    budget);
        }

        var points = new Vec3d[shape.Length];
        for (int i = 0; i < shape.Length; i++)
            points[i] = parentPos + shape[i];
        _renderer!.DrawPolyline(points, new Vector4(0.95f, 0.35f, 0.30f, 1f),
            closeLoop: !_orbitLineElements.IsHyperbolic);
    }

    /// <summary>Worst chord sagitta of the cached 512-point line: a*dE^2/8
    /// for the loop; the outermost-|H| curvature bound for the strip
    /// (PRECISION.md sections 21 and 27).</summary>
    private double WorstChordSagitta(in OrbitalElements elements)
    {
        if (!elements.IsHyperbolic)
        {
            double dE = 2.0 * Math.PI / _orbitLine.Length;
            return elements.SemiMajorAxis * dE * dE / 8.0;
        }
        double coshMax = (1.0 - _orbitLineMaxRadius / elements.SemiMajorAxis) / elements.Eccentricity;
        double hMax = Math.Acosh(Math.Max(1.0, coshMax));
        double dH = 2.0 * hMax / (_orbitLine.Length - 1);
        double e = elements.Eccentricity;
        double curvatureBound = Math.Abs(elements.SemiMajorAxis) * Math.Sqrt(
            Math.Cosh(hMax) * Math.Cosh(hMax) + (e * e - 1.0) * Math.Sinh(hMax) * Math.Sinh(hMax));
        return curvatureBound * dH * dH / 8.0;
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
        ImGui.Begin("Phase 4 — physics & mode transitions");

        if (_vessel.Parent.Name != _lastSoiParent)
        {
            _lastSoiParent = _vessel.Parent.Name;
            // The SOI handoff just happened; the readout below reflects it.
        }

        ImGui.SeparatorText("Vessel");
        ImGui.Text($"mode = {_vessel.Mode}   SOI = {_vessel.Parent.Name}");
        ImGui.Text($"mass = {_vessel.MassKg:N1} kg   thrust = {_vessel.ThrustNewtons:N0} N");
        OrbitalState rel = _vessel.ParentRelativeState(t);
        ImGui.Text($"alt = {(rel.Position.Length - _vessel.Parent.Radius) / 1000.0:N1} km   |v| = {rel.Velocity.Length:N1} m/s");
        if (_vessel.Mode == VesselMode.Rails)
        {
            ImGui.Text($"a = {_vessel.Orbit.SemiMajorAxis:N0} m   e = {_vessel.Orbit.Eccentricity:0.00000}");
            ImGui.Text($"Ap = {(_vessel.Orbit.ApoapsisRadius - _vessel.Parent.Radius) / 1000.0:N0} km   " +
                        $"Pe = {(_vessel.Orbit.PeriapsisRadius - _vessel.Parent.Radius) / 1000.0:N0} km");
        }

        ImGui.SeparatorText("Time");
        ImGui.Text($"warp = {_warp.Factor:N0}x requested, {_appliedWarp:N0}x applied" +
                   (_appliedWarp < _warp.Factor ? "  (physics clamp: 4x max)" : ""));
        ImGui.Text($"t = {t.ToString("R", CultureInfo.InvariantCulture)} s   tick = {_clock.TickCount:N0}");

        ImGui.SeparatorText("Controls");
        ImGui.Text("P: rails <-> physics    hold F: burn prograde (physics)");
        ImGui.Text("L: set Luna-intercept transfer (rails)   V: focus vessel");
        ImGui.Text(", . / : warp    RMB/WASD: camera    Esc: quit");

        ImGui.SeparatorText("Acceptance script");
        ImGui.TextWrapped("1. P to physics, hold F ~30 s: watch Ap climb on the live line. " +
            "2. P back to rails: elements recovered. 3. L for the Luna transfer, " +
            "then warp with . — at SOI entry the readout flips to SOI = Luna and " +
            "the orbit line re-roots around Luna.");
        ImGui.End();
    }

    private void FollowVessel()
    {
        _followTarget = t => VesselRenderPosition(t, 1.0);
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
