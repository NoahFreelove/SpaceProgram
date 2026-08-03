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

namespace Demo.Phase8;

/// <summary>
/// Phase 8 demo: vessel lifecycle and mass properties. L launches a
/// two-stage stack off the pad (LANDED → PHYSICS); the pitch program flies
/// stage 1 to depletion, the stack coasts above the atmosphere, and
/// <c>Separate</c> splits off the spent booster (momentum-conserving, both
/// halves recoil). <c>SetMassProperties</c> swaps the upper stage to its
/// vacuum engine (vₑ 3000 → 4500), which burns horizontal-lock to a
/// 160 km periapsis and goes rails. The booster coasts on rails to its
/// EXACT-TICK forced atmosphere entry, reenters under the physics warp
/// clamp with live q / heat readouts and engine-tracked running PEAKS,
/// and a demo-side burning-up rule <c>Remove</c>s it when the peak heat
/// proxy crosses the threshold — the moment it is gone, warp un-clamps.
/// Flight profile pinned headless in TwoStageAscentScenarioTests.
/// </summary>
public sealed class Phase8App : IEngineApp
{
    // The pinned stack (keep in sync with TwoStageAscentScenarioTests):
    private const double StackMassKg = 18_000.0;
    private const double StageOneThrust = 400_000.0;      // N
    private const double StageOneExhaustVelocity = 3_000.0;
    private const double StageOneCutoffKg = 4_500.0;      // booster dry + full upper
    private const double BoosterDryKg = 1_500.0;
    private const double StageTwoThrust = 120_000.0;      // N
    private const double StageTwoExhaustVelocity = 4_500.0;   // vacuum engine swap
    private const double StageTwoFloorKg = 600.0;
    private const double TargetPeriapsisAltitude = 1.6e5;  // m
    private const double PitchStartAltitude = 8.0e3;
    private const double PitchEndAltitude = 8.0e4;
    private const double SeparationMargin = 1.5e4;         // m above atmosphere top
    private const double AscentDragArea = 1.0;
    private const double BoosterDragArea = 8.0;
    private const double BurnUpHeatProxy = 5.0e8;          // demo burning-up rule

    private enum MissionPhase { Pad, StageOneBurn, CoastToSeparation, StageTwoBurn, Orbit }

    private readonly WindowLoop _loop;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly TimeWarp _warp = new();
    private readonly StarSystem _system;
    private readonly SimulationModeController _controller;
    private readonly CelestialBody _terra;
    private readonly Vessel _stack;
    private Vessel? _booster;
    private bool _boosterRemoved;
    private double _boosterRemovalAltitude;
    private readonly MapCamera _camera = new(initialDistance: 3e4);

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private LodSphereRenderer? _lodSphere;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;
    private long _advancedTicks = 1;
    private int _framebufferHeight = 1080;
    private MissionPhase _phase = MissionPhase.Pad;
    private bool _launchPending;
    private bool _showBoosterLine = true;   // B toggles (Noah's UAT note)
    private bool _focusBooster;
    private bool _focusTogglePending;
    private string _status = "Two-stage stack on the pad, riding the spin.";

    private TrajectoryLine _stackLine = new();
    private TrajectoryLine _boosterLine = new();
    private Vec3d[] _atmosphereRing = [];

    public Phase8App(WindowLoop loop)
    {
        _loop = loop;
        _system = StarSystem.LoadFromJsonFile(
            Path.Combine(AppContext.BaseDirectory, "system.json"));
        _terra = _system["Terra"];

        // Pad start: a gentle wind-matched drop onto the equator settles the
        // stack LANDED before the first frame (the engine has no "spawn
        // landed" — the ground is earned via touchdown, Phase 7).
        Vec3d padPoint = new(_terra.Radius + 2.0, 0.0, 0.0);
        _stack = new Vessel("Stack", _terra,
            OrbitalMechanics.FromStateVectors(
                padPoint, _terra.Rotation!.Value.SurfaceVelocityAt(padPoint),
                _terra.GravitationalParameter, 0.0),
            StackMassKg, StageOneExhaustVelocity) { DragArea = AscentDragArea };
        _controller = new SimulationModeController(_clock);
        _controller.Register(_stack);
        while (_stack.Mode != VesselMode.Landed)
            _controller.Advance(1);

        _controller.Touchdown += args =>
        {
            if (args.Vessel == _booster)
                _status = $"Booster SURVIVED to touchdown at " +
                          $"{args.TouchdownSpeed:0.0} m/s (shallow entry).";
        };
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

        // Phase 9: LOD sphere replaces the inherited 256x128 workaround.
        _lodSphere = new LodSphereRenderer(_renderer, new LodSphereGeometry(_terra.Radius));
        _cubeMesh = _renderer.CreateMesh(MeshGenerators.Cube());
        _renderer.SetStarfield(new StarfieldOptions(Seed: 20260713, StarCount: 6144));
        _imgui = new ImGuiOverlay(gl, context.Window!, context.Input!);
        _camera.Attach(context.Input!);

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
            case Key.L: _launchPending = true; break;
            case Key.B: _showBoosterLine = !_showBoosterLine; break;
            case Key.Tab: _focusTogglePending = true; break;
        }
    }

    public void FixedTick()
    {
        ConsumePendingCommands();
        RunMissionAutomation();
        RunBurningUpRule();
        try
        {
            _advancedTicks = _controller.Advance(_warp.Factor);
        }
        catch (InvalidOperationException exception)
        {
            // Fail loud — only the failing ≤4-tick chunk is discarded;
            // committed ticks stand (§30 throw semantics). Cut thrust and
            // report instead of taking the app down.
            _stack.ThrustNewtons = 0.0;
            _status = $"Thrust cut: {exception.Message}";
        }
    }

    private void ConsumePendingCommands()
    {
        if (_focusTogglePending)
        {
            _focusTogglePending = false;
            _focusBooster = !_focusBooster && BoosterFlying;
        }
        if (!_launchPending)
            return;
        _launchPending = false;
        if (_phase != MissionPhase.Pad || _stack.Mode != VesselMode.Landed)
            return;
        _controller.SwitchToPhysics(_stack);   // takeoff inherits omega x r
        _stack.ThrustNewtons = StageOneThrust;
        _phase = MissionPhase.StageOneBurn;
        _status = "Liftoff. Stage 1 pitch program flying itself.";
    }

    /// <summary>The scripted flight profile — same script the headless
    /// scenario test pins, driven one tick at a time.</summary>
    private void RunMissionAutomation()
    {
        switch (_phase)
        {
            case MissionPhase.StageOneBurn:
                SteerStageOne();
                if (_stack.MassKg <= StageOneCutoffKg)
                {
                    _stack.ThrustNewtons = 0.0;   // MECO
                    _phase = MissionPhase.CoastToSeparation;
                    _status = "MECO. Coasting up out of the atmosphere to stage.";
                }
                break;

            case MissionPhase.CoastToSeparation:
                double altitude = _stack.PhysicsPosition.Length - _terra.Radius;
                if (altitude < _terra.Atmosphere!.Value.TopAltitude + SeparationMargin)
                    break;
                _booster = _controller.Separate(
                    _stack, "Booster", BoosterDryKg,
                    _stack.PhysicsVelocity.Normalized() * -2.0,   // gentle retro kick
                    debrisDragArea: BoosterDragArea);
                _controller.SetMassProperties(_stack, _stack.MassKg,
                    exhaustVelocity: StageTwoExhaustVelocity);    // vacuum engine swap
                _stack.ThrustNewtons = StageTwoThrust;
                _controller.SwitchToRails(_booster);   // coast to the forced entry
                _phase = MissionPhase.StageTwoBurn;
                _status = "SEPARATION (momentum-conserving) + engine swap " +
                          "vₑ 3000 → 4500 via SetMassProperties. Stage 2 lit.";
                break;

            case MissionPhase.StageTwoBurn:
                if (_stack.MassKg <= StageTwoFloorKg)
                {
                    _stack.ThrustNewtons = 0.0;
                    _phase = MissionPhase.Orbit;   // dry — coast on whatever we got
                    _status = "Stage 2 ran dry before the target periapsis.";
                    break;
                }
                SteerStageTwoHorizontal();
                if (CurrentPeriapsisAltitude() > TargetPeriapsisAltitude)
                {
                    _stack.ThrustNewtons = 0.0;
                    _controller.SwitchToRails(_stack);
                    _phase = MissionPhase.Orbit;
                    _status = "Orbit! Upper stage on rails, periapsis above the " +
                              "atmosphere. The booster is not so lucky.";
                }
                break;
        }
    }

    /// <summary>The game-side burning-up rule the whole phase exists to
    /// support: threshold on the ENGINE's peak heat readout (tracked per
    /// RK4 substep — physics warp cannot skip the between-frame maximum), then
    /// <c>Remove</c>. The engine never destroys vessels itself.</summary>
    private void RunBurningUpRule()
    {
        if (_booster is not { Mode: VesselMode.Physics } booster || _boosterRemoved)
            return;
        if (booster.PeakHeatFluxProxy < BurnUpHeatProxy)
            return;
        _boosterRemovalAltitude = booster.PhysicsPosition.Length - _terra.Radius;
        _controller.Remove(booster);
        _boosterRemoved = true;
        _focusBooster = false;
        _status = $"BOOSTER BURNED UP at {_boosterRemovalAltitude / 1000.0:N1} km " +
                  $"(heat proxy ≥ {BurnUpHeatProxy:0.#e0}) — Removed. Warp un-clamped.";
    }

    private void SteerStageOne()
    {
        Vec3d up = _stack.PhysicsPosition.Normalized();
        Vec3d east = Vec3d.Cross(
            _terra.Rotation!.Value.AngularVelocity, _stack.PhysicsPosition).Normalized();
        double altitude = _stack.PhysicsPosition.Length - _terra.Radius;
        double f = Math.Clamp(
            (altitude - PitchStartAltitude) / (PitchEndAltitude - PitchStartAltitude), 0.0, 1.0);
        _stack.ThrustDirection = (up * (1.0 - f) + east * f).Normalized();
    }

    /// <summary>Insertion guidance: thrust along the HORIZONTAL component of
    /// velocity — a lofted ascent must build tangential speed, not reinforce
    /// its own climb.</summary>
    private void SteerStageTwoHorizontal()
    {
        Vec3d up = _stack.PhysicsPosition.Normalized();
        Vec3d horizontal = _stack.PhysicsVelocity - up * Vec3d.Dot(_stack.PhysicsVelocity, up);
        if (horizontal.LengthSquared > 1.0)
            _stack.ThrustDirection = horizontal.Normalized();
    }

    private double CurrentPeriapsisAltitude()
    {
        try
        {
            return OrbitalMechanics.FromStateVectors(
                _stack.PhysicsPosition, _stack.PhysicsVelocity,
                _terra.GravitationalParameter, _clock.CurrentSeconds).PeriapsisRadius
                - _terra.Radius;
        }
        catch (ArgumentException) { return double.NegativeInfinity; }
    }

    private bool BoosterFlying => _booster is not null && !_boosterRemoved;

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _camera.Update(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        double t = _clock.CurrentSeconds + alpha * _advancedTicks * _clock.FixedDeltaTime;
        Vec3d stackPosition = VesselPosition(_stack, t, alpha);
        Vec3d terraPosition = _terra.AbsolutePosition(t);
        Vessel? booster = BoosterFlying ? _booster : null;
        Vec3d boosterPosition = booster is not null
            ? VesselPosition(booster, t, alpha) : default;
        _camera.FocusPoint = _focusBooster && booster is not null
            ? boosterPosition : stackPosition;

        // Camera up: local vertical inside the atmosphere, universal +Y
        // above (Phase 9 UAT round 2).
        {
            Vec3d radial = _camera.FocusPoint - terraPosition;
            double top = _terra.Atmosphere!.Value.TopAltitude;
            double altitude = radial.Length - _terra.Radius + _camera.Distance;
            double blend = Math.Clamp((altitude - top) / (3.0 * top), 0.0, 1.0);
            Vec3d up = radial.Normalized() * (1.0 - blend) + Vec3d.UnitY * blend;
            _camera.UpVector = up.LengthSquared > 1e-12 ? up.Normalized() : Vec3d.UnitY;
        }
        var camera = new CameraState(
            _camera.Position, _camera.Orientation,
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, _system.Root.AbsolutePosition(t)));

        _lodSphere!.Draw(terraPosition,
            _terra.Rotation is { } spin ? spin.OrientationAt(t) : QuatD.Identity,
            _camera.Position, _framebufferHeight / (Math.PI / 3.0),
            Material.LambertSurface(new Vector4(0.25f, 0.50f, 0.95f, 1f), _terra.Radius));
        _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.95f, 0.85f, 0.30f, 1f)),
            new WorldTransform(stackPosition, QuatD.Identity, 2.0));
        if (booster is not null)
            _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.90f, 0.45f, 0.20f, 1f)),
                new WorldTransform(boosterPosition, QuatD.Identity, 1.5));

        DrawRing(_atmosphereRing, terraPosition, new Vector4(0.30f, 0.75f, 0.95f, 0.6f));
        _stackLine.Draw(this, _stack, t, new Vector4(0.95f, 0.85f, 0.30f, 1f));
        if (booster is not null && _showBoosterLine)
            _boosterLine.Draw(this, booster, t, new Vector4(0.90f, 0.45f, 0.20f, 1f));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawGizmos(t, stackPosition, booster, boosterPosition);
        DrawOverlay(t);
        _imgui.Render();
    }

    private Vec3d VesselPosition(Vessel vessel, double t, double alpha) =>
        vessel.Mode == VesselMode.Physics
            ? _terra.AbsolutePosition(t) + vessel.InterpolatedPhysicsPosition(alpha)
            : vessel.AbsolutePosition(t);

    /// <summary>Display conic for a vessel: rails elements, or the
    /// instantaneous conic recovered from the physics state.</summary>
    private OrbitalElements? DisplayElements(Vessel vessel)
    {
        if (vessel.Mode == VesselMode.Rails)
            return vessel.Orbit;
        if (vessel.Mode != VesselMode.Physics)
            return null;
        try
        {
            return OrbitalMechanics.FromStateVectors(
                vessel.PhysicsPosition, vessel.PhysicsVelocity,
                _terra.GravitationalParameter, _clock.CurrentSeconds);
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Per-vessel cached orbit line with the UAT-1 local-arc splice
    /// (the Phase 6/7 treatment: the line passes through the vessel at any
    /// zoom once the cached loop's sagitta exceeds a quarter pixel).</summary>
    private sealed class TrajectoryLine
    {
        private Vec3d[] _line = [];
        private OrbitalElements _elements;

        public void Draw(Phase8App app, Vessel vessel, double t, Vector4 color)
        {
            if (app.DisplayElements(vessel) is not { IsHyperbolic: false } elements)
                return;
            if (_line.Length == 0 || elements != _elements)
            {
                _elements = elements;
                _line = OrbitSampler.SamplePositions(elements, 512);
            }

            Vec3d[] shape = _line;
            double segment = 2.0 * Math.PI / _line.Length;
            double worstSagitta = elements.SemiMajorAxis * segment * segment / 8.0;
            double budget = 0.25 * app._camera.Distance * (Math.PI / 3.0)
                            / Math.Max(1, app._framebufferHeight);
            if (budget > 0.0 && worstSagitta > budget)
            {
                double anomaly = KeplerSolver.SolveEccentricAnomaly(
                    elements.MeanAnomalyAt(t), elements.Eccentricity);
                shape = OrbitSampler.SamplePositionsWithLocalArc(elements, _line, anomaly, budget);
            }
            app.DrawRing(shape, app._terra.AbsolutePosition(t), color);
        }
    }

    private Vec3d[] _ringScratch = new Vec3d[4096];

    private void DrawRing(Vec3d[] shape, Vec3d center, Vector4 color)
    {
        if (_ringScratch.Length < shape.Length)
            _ringScratch = new Vec3d[Math.Max(shape.Length, _ringScratch.Length * 2)];
        Span<Vec3d> points = _ringScratch.AsSpan(0, shape.Length);
        for (int i = 0; i < shape.Length; i++)
            points[i] = center + shape[i];
        _renderer!.DrawPolyline(points, color, closeLoop: true);
    }

    private void DrawGizmos(double t, in Vec3d stackPosition, Vessel? booster,
        in Vec3d boosterPosition)
    {
        ImDrawListPtr drawList = ImGui.GetForegroundDrawList();

        if (TryProject(stackPosition, out Vector2 stackPx))
        {
            drawList.AddCircle(stackPx, 9f, 0xFF30E0FF, 0, 2f);
            drawList.AddText(new Vector2(stackPx.X + 12f, stackPx.Y - 6f), 0xFF30E0FF,
                _phase == MissionPhase.Orbit ? "Upper stage" : "Stack");
        }
        if (booster is not null && TryProject(boosterPosition, out Vector2 boosterPx))
        {
            drawList.AddCircle(boosterPx, 7f, 0xFF3070FF, 0, 2f);
            drawList.AddText(new Vector2(boosterPx.X + 10f, boosterPx.Y - 6f), 0xFF3070FF,
                "Booster");
        }
        if (TryProject(_terra.AbsolutePosition(t), out Vector2 terraPx))
            drawList.AddText(new Vector2(terraPx.X + 8f, terraPx.Y - 6f), 0xFFE0E0E0, "Terra");

        Vessel focused = _focusBooster && booster is not null ? booster : _stack;
        if (DisplayElements(focused) is { IsHyperbolic: false } elements)
        {
            Vec3d parent = _terra.AbsolutePosition(t);
            Marker(drawList, parent + OrbitalMechanics.PositionAtEccentricAnomaly(elements, 0.0),
                $"Pe {(elements.PeriapsisRadius - _terra.Radius) / 1000.0:N0} km", 0xFF40C0FF);
            Marker(drawList, parent + OrbitalMechanics.PositionAtEccentricAnomaly(elements, Math.PI),
                $"Ap {(elements.ApoapsisRadius - _terra.Radius) / 1000.0:N0} km", 0xFFFF9040);
        }
    }

    private bool TryProject(in Vec3d worldPos, out Vector2 overlayPx)
    {
        if (_renderer!.TryProjectToScreen(worldPos, out Vector2 fbPx))
        {
            overlayPx = _imgui!.FramebufferToOverlay(fbPx);
            return true;
        }
        overlayPx = default;
        return false;
    }

    private void Marker(ImDrawListPtr drawList, in Vec3d worldPos, string text, uint abgr)
    {
        if (TryProject(worldPos, out Vector2 px))
        {
            drawList.AddCircleFilled(px, 4f, abgr);
            drawList.AddText(new Vector2(px.X + 7f, px.Y + 3f), abgr, text);
        }
    }

    private void DrawOverlay(double t)
    {
        ImGui.Begin("Phase 8 — staging, mass properties, burning up");
        ImGui.Text($"warp = {_warp.Factor:N0}x (applied {_advancedTicks:N0})   " +
                   $"t = {t.ToString("0.0", CultureInfo.InvariantCulture)} s   " +
                   $"clamp = {(_controller.AnyPhysicsVessel
                       ? $"{SimulationModeController.MaxPhysicsWarpFactor}x (physics)"
                       : "free")}");

        VesselBlock("Stack / upper stage", _stack, t);
        if (_booster is { } booster)
        {
            if (_boosterRemoved)
            {
                ImGui.SeparatorText("Booster (REMOVED — post-mortem reads)");
                ImGui.Text($"burned up at {_boosterRemovalAltitude / 1000.0:N1} km");
                ImGui.Text($"peak q     = {booster.PeakDynamicPressure / 1000.0:N1} kPa " +
                           $"   peak heat = {booster.PeakHeatFluxProxy:0.###e0}");
            }
            else
            {
                VesselBlock("Booster", booster, t);
            }
        }

        ImGui.SeparatorText("Status");
        ImGui.TextWrapped(_status);
        ImGui.SeparatorText("NEXT");
        ImGui.TextWrapped(NextHint());
        ImGui.Text("L launch   Tab focus stack/booster   B booster line   , . / warp   " +
                   "RMB drag rotate   scroll zoom   Esc quit");
        ImGui.End();
    }

    private void VesselBlock(string title, Vessel vessel, double t)
    {
        ImGui.SeparatorText(title);
        OrbitalState state = vessel.ParentRelativeState(t);
        double altitude = state.Position.Length - _terra.Radius;
        ImGui.Text($"mode = {vessel.Mode}   alt = {altitude / 1000.0:N1} km   " +
                   $"mass = {vessel.MassKg:N0} kg   vₑ = {vessel.ExhaustVelocity:N0}");
        if (DisplayElements(vessel) is { IsHyperbolic: false } elements)
            ImGui.Text($"Pe {(elements.PeriapsisRadius - _terra.Radius) / 1000.0:N0} km   " +
                       $"Ap {(elements.ApoapsisRadius - _terra.Radius) / 1000.0:N0} km");
        if (vessel.Mode == VesselMode.Physics && _terra.Atmosphere is { } atmosphere)
        {
            double density = atmosphere.DensityAt(altitude);
            double airSpeed = AtmospherePhysics.AirRelativeVelocity(
                state.Position, state.Velocity,
                _terra.Rotation!.Value.AngularVelocity).Length;
            ImGui.Text($"q = {AtmospherePhysics.DynamicPressure(density, airSpeed) / 1000.0:N1} kPa   " +
                       $"heat = {AtmospherePhysics.HeatFluxProxy(density, airSpeed):0.###e0}");
            ImGui.Text($"PEAK q = {vessel.PeakDynamicPressure / 1000.0:N1} kPa   " +
                       $"PEAK heat = {vessel.PeakHeatFluxProxy:0.###e0} " +
                       $"(burn-up at {BurnUpHeatProxy:0.#e0})");
        }
    }

    private string NextHint() => _phase switch
    {
        MissionPhase.Pad =>
            "Press L to launch the two-stage stack (18 t, 400 kN). The whole " +
            "profile flies itself — you fly the camera and the warp.",
        MissionPhase.StageOneBurn =>
            "Stage 1 burning through its 13.5 t of propellant — pitch program " +
            "tips east from 8 km. MECO at 4,500 kg.",
        MissionPhase.CoastToSeparation =>
            "Coasting above the atmosphere (cyan ring). Separation at 155 km.",
        MissionPhase.StageTwoBurn =>
            "Watch the two orbit lines diverge — the booster (orange) recoiled " +
            "from the split and coasts to reentry. Tab focuses it. Stage 2 " +
            "burns horizontal until Pe > 160 km.",
        _ when BoosterFlying && _booster!.Mode == VesselMode.Rails =>
            "Warp with '.' — the clock stops at the booster's EXACT atmosphere-" +
            "entry tick and re-clamps to " +
            $"{SimulationModeController.MaxPhysicsWarpFactor}x while it reenters. " +
            "Tab to watch it.",
        _ when BoosterFlying =>
            "Booster reentering under the physics warp clamp. Its PEAK heat is " +
            "engine-tracked per substep — the burning-up rule Removes it at " +
            "5e8. (A shallow entry can survive to touchdown instead.)",
        _ =>
            "Mission complete: booster gone, warp free ('.'), upper stage " +
            "cruising on rails. Re-run for the staging spectacle.",
    };

    public void Shutdown()
    {
        _lodSphere?.Dispose();
        _cubeMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }
}
