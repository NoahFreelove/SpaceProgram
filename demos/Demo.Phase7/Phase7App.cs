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

namespace Demo.Phase7;

/// <summary>
/// Phase 7 demo: full reentry-and-return around a rotating, atmosphere-
/// bearing Terra. D executes a deorbit burn (retrograde until the periapsis
/// dips to 60 km); the forced rails→physics switch fires at the exact
/// atmosphere-entry tick; drag against the co-rotating air decelerates the
/// vessel (watch q and the heat proxy spike); touchdown snaps it LANDED,
/// where it rides the planet's spin at any warp. T takes off again —
/// inheriting the surface velocity — and F cuts/relights the thrust.
/// </summary>
public sealed class Phase7App : IEngineApp
{
    private const double TakeoffThrust = 60_000.0;   // N
    private const double DeorbitThrust = 10_000.0;   // N
    private const double DeorbitPeriapsisAltitude = 6.0e4;   // m

    private enum Burn { None, Deorbit, Takeoff }

    private readonly WindowLoop _loop;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly TimeWarp _warp = new();
    private readonly StarSystem _system;
    private readonly SimulationModeController _controller;
    private readonly CelestialBody _terra;
    private readonly Vessel _vessel;
    private readonly MapCamera _camera = new(initialDistance: 3e7);

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private Mesh? _sphereMesh;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;
    private long _advancedTicks = 1;
    private string _status = "On rails in LEO. Press D to deorbit.";

    // Input commands cross into the sim ONLY at tick boundaries (the
    // Phase 4/5 command-channel convention).
    private Burn _pendingBurn;
    private bool _cutThrustPending;
    private Burn _activeBurn;

    private Vec3d[] _orbitLine = [];
    private OrbitalElements _orbitLineElements;
    private Vec3d[] _atmosphereRing = [];

    public Phase7App(WindowLoop loop)
    {
        _loop = loop;
        _system = StarSystem.LoadFromJsonFile(
            Path.Combine(AppContext.BaseDirectory, "system.json"));
        _terra = _system["Terra"];

        // 250 km LEO — above the 140 km atmosphere top, prograde-equatorial
        // so the deorbit reenters WITH the planet's spin.
        _vessel = new Vessel("Icarus", _terra, new OrbitalElements(
            _terra.Radius + 2.5e5, 1e-3, 0.05, 0.0, 0.0, 0.0, 0.0,
            _terra.GravitationalParameter),
            massKg: 2000.0, exhaustVelocity: 3000.0)
        { DragArea = 8.0 };

        _controller = new SimulationModeController(_clock);
        _controller.Register(_vessel);
        _controller.Touchdown += vessel => _status =
            $"TOUCHDOWN at {vessel.TouchdownSpeed:0.0} m/s air-relative. " +
            "Warp freely — the ground carries you. T to take off.";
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

        // Atmosphere-top ring in the ecliptic plane (visual aid only).
        _atmosphereRing = new Vec3d[128];
        for (int i = 0; i < _atmosphereRing.Length; i++)
        {
            double angle = 2.0 * Math.PI * i / _atmosphereRing.Length;
            _atmosphereRing[i] = new Vec3d(
                Math.Cos(angle), 0.0, Math.Sin(angle)) * _terra.AtmosphereTopRadius;
        }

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
            case Key.D: _pendingBurn = Burn.Deorbit; break;
            case Key.T: _pendingBurn = Burn.Takeoff; break;
            case Key.F: _cutThrustPending = true; break;
        }
    }

    public void FixedTick()
    {
        ConsumePendingCommands();
        SteerActiveBurn();
        _advancedTicks = _controller.Advance(_warp.Factor);
    }

    private void ConsumePendingCommands()
    {
        if (_cutThrustPending)
        {
            _cutThrustPending = false;
            _vessel.ThrustNewtons = 0.0;
            _activeBurn = Burn.None;
        }
        if (_pendingBurn == Burn.None)
            return;
        Burn requested = _pendingBurn;
        _pendingBurn = Burn.None;
        try
        {
            switch (requested)
            {
                case Burn.Deorbit when _vessel.Mode == VesselMode.Rails:
                    _controller.SwitchToPhysics(_vessel);
                    _vessel.ThrustNewtons = DeorbitThrust;
                    _activeBurn = Burn.Deorbit;
                    _status = "Deorbit burn: retrograde until periapsis 60 km.";
                    break;
                case Burn.Takeoff when _vessel.Mode == VesselMode.Landed:
                    _controller.SwitchToPhysics(_vessel);   // inherits omega x r
                    _vessel.ThrustNewtons = TakeoffThrust;
                    _activeBurn = Burn.Takeoff;
                    _status = "Takeoff burn: thrusting up. F cuts thrust.";
                    break;
            }
        }
        catch (InvalidOperationException exception)
        {
            _status = exception.Message;
        }
    }

    private void SteerActiveBurn()
    {
        if (_vessel.Mode != VesselMode.Physics || _activeBurn == Burn.None)
            return;
        switch (_activeBurn)
        {
            case Burn.Deorbit:
                Vec3d velocity = _vessel.PhysicsVelocity;
                if (velocity.LengthSquared > 0.0)
                    _vessel.ThrustDirection = -velocity.Normalized();
                OrbitalElements current = OrbitalMechanics.FromStateVectors(
                    _vessel.PhysicsPosition, _vessel.PhysicsVelocity,
                    _terra.GravitationalParameter, _clock.CurrentSeconds);
                if (current.PeriapsisRadius <= _terra.Radius + DeorbitPeriapsisAltitude)
                {
                    _vessel.ThrustNewtons = 0.0;
                    _activeBurn = Burn.None;
                    // Back to RAILS for the coast — this is what arms the
                    // exact-tick forced-entry event and frees the warp
                    // (review wf_c4f034e1-cf8: staying in physics here
                    // meant the marquee entry event never fired in the
                    // demo and warp sat clamped at 4x the whole coast).
                    _controller.SwitchToRails(_vessel);
                    _status = "On rails, coasting to entry. Warp freely — " +
                              "it stops at the exact entry tick and re-clamps to 4x.";
                }
                break;
            case Burn.Takeoff:
                _vessel.ThrustDirection = _vessel.PhysicsPosition.Normalized();
                break;
        }
    }

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _camera.Update(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        double t = _clock.CurrentSeconds + alpha * _advancedTicks * _clock.FixedDeltaTime;
        Vec3d vesselPosition = _vessel.Mode == VesselMode.Physics
            ? _terra.AbsolutePosition(t) + _vessel.InterpolatedPhysicsPosition(alpha)
            : _vessel.AbsolutePosition(t);
        _camera.FocusPoint = vesselPosition;

        var camera = new CameraState(
            _camera.Position, _camera.Orientation,
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, _system.Root.AbsolutePosition(t)));

        _renderer.Draw(_sphereMesh!, Material.Lambert(new Vector4(0.25f, 0.50f, 0.95f, 1f)),
            new WorldTransform(_terra.AbsolutePosition(t), QuatD.Identity, _terra.Radius));
        _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.95f, 0.85f, 0.30f, 1f)),
            new WorldTransform(vesselPosition, QuatD.Identity, 2.0));

        DrawRing(_atmosphereRing, _terra.AbsolutePosition(t), new Vector4(0.30f, 0.75f, 0.95f, 0.6f));
        if (_vessel.Mode == VesselMode.Rails)
        {
            if (_orbitLine.Length == 0 || _vessel.Orbit != _orbitLineElements)
            {
                _orbitLineElements = _vessel.Orbit;
                _orbitLine = OrbitSampler.SamplePositions(_orbitLineElements, 512);
            }
            DrawRing(_orbitLine, _terra.AbsolutePosition(t), new Vector4(0.95f, 0.85f, 0.30f, 1f));
        }

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawOverlay(t);
        _imgui.Render();
    }

    private readonly Vec3d[] _ringScratch = new Vec3d[512];

    private void DrawRing(Vec3d[] shape, Vec3d center, Vector4 color)
    {
        Span<Vec3d> points = _ringScratch.AsSpan(0, shape.Length);
        for (int i = 0; i < shape.Length; i++)
            points[i] = center + shape[i];
        _renderer!.DrawPolyline(points, color, closeLoop: true);
    }

    private void DrawOverlay(double t)
    {
        OrbitalState state = _vessel.ParentRelativeState(t);
        double r = state.Position.Length;
        double altitude = r - _terra.Radius;
        Vec3d airRelative = AtmospherePhysics.AirRelativeVelocity(
            state.Position, state.Velocity, _terra.Rotation!.Value.AngularVelocity);
        double density = _terra.Atmosphere!.Value.DensityAt(altitude);
        double q = AtmospherePhysics.DynamicPressure(density, airRelative.Length);
        double heat = AtmospherePhysics.HeatFluxProxy(density, airRelative.Length);

        ImGui.Begin("Phase 7 — atmospheres, rotation, landing");
        ImGui.Text($"mode = {_vessel.Mode}   warp = {_warp.Factor:N0}x " +
                   $"(applied {_advancedTicks:N0})   t = {t.ToString("0.0", CultureInfo.InvariantCulture)} s");
        ImGui.Text($"altitude   = {altitude / 1000.0:N1} km");
        ImGui.Text($"air-rel v  = {airRelative.Length:N1} m/s   (inertial {state.Velocity.Length:N1})");
        ImGui.Text($"q          = {q:N0} Pa");
        ImGui.Text($"heat proxy = {heat:0.###e0}");
        ImGui.Text($"mass       = {_vessel.MassKg:N0} kg   thrust = {_vessel.ThrustNewtons:N0} N");
        if (_vessel.Mode == VesselMode.Landed)
            ImGui.Text($"landed; last touchdown {_vessel.TouchdownSpeed:0.0} m/s");

        ImGui.SeparatorText("Status");
        ImGui.TextWrapped(_status);

        ImGui.SeparatorText("Acceptance walk");
        ImGui.TextWrapped("1. D: deorbit (burn ends back ON RAILS). 2. Warp " +
            "— it stops exactly at the entry tick and re-clamps to 4x. " +
            "3. Watch q/heat spike; air-rel speed bleeds toward 0 while " +
            "INERTIAL speed settles at the ~465 m/s ground co-rotation. " +
            "4. Touchdown -> LANDED; warp a day and watch the ground carry " +
            "you. 5. T: take off (surface velocity comes free); F cuts thrust.");
        ImGui.Text(", . / warp   RMB drag rotate   scroll zoom   Esc quit");
        ImGui.End();
    }

    public void Shutdown()
    {
        _sphereMesh?.Dispose();
        _cubeMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }
}
