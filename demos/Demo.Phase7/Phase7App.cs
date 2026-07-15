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
/// reads zero — a steep profile, ratified back when the physics warp cap
/// was 4x and kept as-is); the forced rails→physics switch fires at the exact
/// atmosphere-entry tick; drag against the co-rotating air decelerates the
/// vessel (watch q and the heat proxy spike); touchdown snaps it LANDED,
/// where it rides the planet's spin at any warp. T takes off again —
/// inheriting the surface velocity — and F cuts/relights the thrust.
/// </summary>
public sealed class Phase7App : IEngineApp
{
    private const double TakeoffThrust = 60_000.0;   // N
    private const double DeorbitThrust = 10_000.0;   // N
    private const double DeorbitPeriapsisAltitude = 0.0;   // m — steep entry (ratified profile; predates the §30 warp-cap raise)
    // The integrator refuses (throws) rather than integrate a depleted
    // vessel — fuel management is the game's job, so the demo cuts thrust
    // at this floor (dry mass + margin).
    private const double PropellantFloorKg = 500.0;
    private const double PitchOverAltitude = 5.0e4;   // takeoff: radial below, prograde above
    // Orientation-dependent drag is game-side (design record); the demo
    // emulates attitude with the DragArea knob it owns: blunt-side-forward
    // for reentry, nose-first while thrusting uphill. Without this the
    // 8 m^2 capsule's drag EXCEEDS thrust in sea-level air and the ascent
    // stalls at ~120 m/s until the tank runs dry (Noah's UAT round 3).
    private const double BluntDragArea = 8.0;    // m^2, reentry attitude
    private const double AscentDragArea = 1.0;   // m^2, nose-first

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
    private int _framebufferHeight = 1080;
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
        _framebufferHeight = fb.Y;
        _renderer = new ForwardRenderer(gl, fb.X, fb.Y);
        context.Window!.FramebufferResize += size =>
        {
            _framebufferHeight = size.Y;
            _renderer.Resize(size.X, size.Y);
        };

        // 256x128: the 64x32 sphere's faces dip up to ~7.7 km below the
        // true radius — a LANDED vessel (exactly on the analytic sphere)
        // visibly floated above the mesh (Noah's UAT). 256x128 brings the
        // sag under ~500 m; the ground ring below anchors the last meters.
        _sphereMesh = _renderer.CreateMesh(MeshGenerators.UvSphere(256, 128));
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
        try
        {
            _advancedTicks = _controller.Advance(_warp.Factor);
        }
        catch (InvalidOperationException exception)
        {
            // The engine fails loud — e.g. thrusting on a depleted tank.
            // Only the failing ≤4-tick chunk is discarded; ticks already
            // committed this call stand and stay consistent (§30 throw
            // semantics). Cut thrust and tell the pilot instead of taking
            // the whole app down.
            CutThrust($"Thrust cut: {exception.Message}");
        }
    }

    private void ConsumePendingCommands()
    {
        if (_cutThrustPending)
        {
            _cutThrustPending = false;
            CutThrust("Thrust cut. Coasting blunt-side forward.");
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
                    _status = "Deorbit burn: retrograde until periapsis ~0 km.";
                    break;
                case Burn.Takeoff when _vessel.Mode == VesselMode.Landed:
                    _controller.SwitchToPhysics(_vessel);   // inherits omega x r
                    _vessel.ThrustNewtons = TakeoffThrust;
                    _vessel.DragArea = AscentDragArea;      // nose-first
                    _activeBurn = Burn.Takeoff;
                    _status = "Takeoff burn: nose-first, thrusting up. F cuts thrust.";
                    break;
            }
        }
        catch (InvalidOperationException exception)
        {
            _status = exception.Message;
        }
    }

    private void CutThrust(string status)
    {
        _vessel.ThrustNewtons = 0.0;
        _activeBurn = Burn.None;
        _vessel.DragArea = BluntDragArea;   // coast/reenter blunt-side forward
        _status = status;
    }

    private void SteerActiveBurn()
    {
        if (_vessel.Mode != VesselMode.Physics || _activeBurn == Burn.None)
            return;
        // Fuel floor: the game manages propellant; the engine only refuses
        // to integrate an empty tank (it threw mid-takeoff in Noah's UAT).
        if (_vessel.MassKg <= PropellantFloorKg)
        {
            CutThrust("Propellant floor reached — thrust cut. Coasting " +
                      "blunt-side forward.");
            return;
        }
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
                    _vessel.DragArea = BluntDragArea;
                    // Back to RAILS for the coast — this is what arms the
                    // exact-tick forced-entry event and frees the warp
                    // (review wf_c4f034e1-cf8: staying in physics here
                    // meant the marquee entry event never fired in the
                    // demo and warp sat clamped at 4x the whole coast).
                    _controller.SwitchToRails(_vessel);
                    _status = "On rails, coasting to entry. Warp freely — " +
                              "it stops at the exact entry tick and re-clamps to " +
                              $"{SimulationModeController.MaxPhysicsWarpFactor}x.";
                }
                break;
            case Burn.Takeoff:
                // Radial climb off the pad, prograde once clear of the
                // thick air — a crude gravity turn for a suborbital hop.
                double altitude = _vessel.PhysicsPosition.Length - _terra.Radius;
                Vec3d up = _vessel.PhysicsPosition.Normalized();
                _vessel.ThrustDirection =
                    altitude < PitchOverAltitude || _vessel.PhysicsVelocity.LengthSquared <= 0.0
                        ? up
                        : _vessel.PhysicsVelocity.Normalized();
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
        DrawTrajectory(t);
        DrawGroundRing(t);

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawGizmos(t, vesselPosition);
        DrawOverlay(t);
        _imgui.Render();
    }

    /// <summary>Current conic elements for display: the rails orbit, or the
    /// instantaneous (drag-degrading) conic recovered from the physics
    /// state. Null when landed or when the state is conic-degenerate.</summary>
    private OrbitalElements? DisplayElements(double t)
    {
        if (_vessel.Mode == VesselMode.Rails)
            return _vessel.Orbit;
        if (_vessel.Mode != VesselMode.Physics)
            return null;
        try
        {
            return OrbitalMechanics.FromStateVectors(
                _vessel.PhysicsPosition, _vessel.PhysicsVelocity,
                _terra.GravitationalParameter, _clock.CurrentSeconds);
        }
        catch (ArgumentException) { return null; }   // radial/parabolic corner
    }

    /// <summary>Orbit line with the UAT-1 treatment: once the cached loop's
    /// worst chord sagitta would exceed a quarter pixel at the current
    /// zoom, splice a dense local arc through the vessel's current anomaly
    /// so the line passes THROUGH the cube at any zoom.</summary>
    private void DrawTrajectory(double t)
    {
        if (DisplayElements(t) is not { IsHyperbolic: false } elements)
            return;
        if (_orbitLine.Length == 0 || elements != _orbitLineElements)
        {
            _orbitLineElements = elements;
            _orbitLine = OrbitSampler.SamplePositions(elements, 512);
        }

        Vec3d[] shape = _orbitLine;
        double segment = 2.0 * Math.PI / _orbitLine.Length;
        double worstSagitta = elements.SemiMajorAxis * segment * segment / 8.0;
        double budget = 0.25 * _camera.Distance * (Math.PI / 3.0) / Math.Max(1, _framebufferHeight);
        if (budget > 0.0 && worstSagitta > budget)
        {
            double anomaly = KeplerSolver.SolveEccentricAnomaly(
                elements.MeanAnomalyAt(t), elements.Eccentricity);
            shape = OrbitSampler.SamplePositionsWithLocalArc(elements, _orbitLine, anomaly, budget);
        }
        DrawRing(shape, _terra.AbsolutePosition(t), new Vector4(0.95f, 0.85f, 0.30f, 1f));
    }

    /// <summary>The TRUE surface under the ship: a circle on the tangent
    /// plane at the sub-vessel point, on the exact analytic sphere. The
    /// planet mesh is a tessellation whose faces sag below the real radius,
    /// so near the ground this ring — not the polygons — is where "down"
    /// ends (the LANDED vessel sits exactly on it).</summary>
    private void DrawGroundRing(double t)
    {
        OrbitalState state = _vessel.ParentRelativeState(t);
        double altitude = state.Position.Length - _terra.Radius;
        if (altitude > 2.0e4)
            return;

        Vec3d up = state.Position.Normalized();
        Vec3d reference = Math.Abs(up.Y) < 0.9 ? Vec3d.UnitY : Vec3d.UnitX;
        Vec3d east = Vec3d.Cross(reference, up).Normalized();
        Vec3d north = Vec3d.Cross(up, east);
        Vec3d ground = up * _terra.Radius;
        double ringRadius = Math.Max(60.0, altitude * 0.5);

        var ring = new Vec3d[64];
        for (int i = 0; i < ring.Length; i++)
        {
            double angle = 2.0 * Math.PI * i / ring.Length;
            ring[i] = ground + (east * Math.Cos(angle) + north * Math.Sin(angle)) * ringRadius;
        }
        DrawRing(ring, _terra.AbsolutePosition(t), new Vector4(0.80f, 0.62f, 0.35f, 0.9f));
        _groundLabelPoint = _terra.AbsolutePosition(t) + ground + east * ringRadius;
        _groundLabelVisible = true;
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

    /// <summary>Screen-space gizmos (drawn in overlay/window units — the
    /// UAT-2 convention): vessel ring + name, Terra label, Ap/Pe markers
    /// with altitudes, and a velocity-direction arrow.</summary>
    private Vec3d _groundLabelPoint;
    private bool _groundLabelVisible;

    private void DrawGizmos(double t, in Vec3d vesselPosition)
    {
        ImDrawListPtr drawList = ImGui.GetForegroundDrawList();

        // Tag the ground ring so nobody mistakes it for a nav gizmo: it IS
        // the true surface (the planet mesh sags below the real radius).
        if (_groundLabelVisible && TryProject(_groundLabelPoint, out Vector2 groundPx))
            drawList.AddText(new Vector2(groundPx.X + 6f, groundPx.Y), 0xFF59A0CC, "surface");
        _groundLabelVisible = false;

        // The 2 m cube is invisible at most zooms — ring it so "where am I"
        // always has an answer.
        if (TryProject(vesselPosition, out Vector2 vesselPx))
        {
            drawList.AddCircle(vesselPx, 9f, 0xFF30E0FF, 0, 2f);
            drawList.AddText(new Vector2(vesselPx.X + 12f, vesselPx.Y - 6f), 0xFF30E0FF, "Icarus");

            // Velocity direction (parent-relative), one gizmo-length ahead.
            OrbitalState state = _vessel.ParentRelativeState(t);
            if (state.Velocity.LengthSquared > 0.0 &&
                TryProject(vesselPosition + state.Velocity.Normalized() * (_camera.Distance * 0.12),
                    out Vector2 tipPx))
            {
                drawList.AddLine(vesselPx, tipPx, 0xFF50FF80, 2f);
                drawList.AddCircleFilled(tipPx, 3f, 0xFF50FF80);
                drawList.AddText(new Vector2(tipPx.X + 6f, tipPx.Y - 6f), 0xFF50FF80,
                    $"{state.Velocity.Length:N0} m/s");
            }
        }

        if (TryProject(_terra.AbsolutePosition(t), out Vector2 terraPx))
            drawList.AddText(new Vector2(terraPx.X + 8f, terraPx.Y - 6f), 0xFFE0E0E0, "Terra");

        if (DisplayElements(t) is { IsHyperbolic: false } elements)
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
        if (DisplayElements(t) is { IsHyperbolic: false } elements)
            ImGui.Text($"Pe {(elements.PeriapsisRadius - _terra.Radius) / 1000.0:N0} km   " +
                       $"Ap {(elements.ApoapsisRadius - _terra.Radius) / 1000.0:N0} km   " +
                       $"zoom {_camera.Distance:0.#e0} m");
        if (_vessel.Mode == VesselMode.Landed)
            ImGui.Text($"LANDED; touchdown was {_vessel.TouchdownSpeed:0.0} m/s air-relative");

        ImGui.SeparatorText("Status");
        ImGui.TextWrapped(_status);

        ImGui.SeparatorText("NEXT");
        ImGui.TextWrapped(NextHint());
        ImGui.Text(", . / warp   RMB drag rotate   scroll zoom   Esc quit");
        ImGui.End();
    }

    /// <summary>One instruction at a time, from the sim state — the UAT
    /// walks itself.</summary>
    private string NextHint() => _vessel.Mode switch
    {
        VesselMode.Rails when _activeBurn == Burn.None &&
                              _vessel.Orbit.PeriapsisRadius > _terra.AtmosphereTopRadius =>
            "Press D to deorbit (retro burn until Pe reads ~0 km, then back on rails).",
        VesselMode.Rails =>
            "Warp with '.' — the clock stops EXACTLY at the atmosphere-entry " +
            $"tick (cyan ring) and warp re-clamps to " +
            $"{SimulationModeController.MaxPhysicsWarpFactor}x. Zoom to the ship: " +
            "the yellow line passes through it at any zoom.",
        VesselMode.Physics when _activeBurn == Burn.Deorbit =>
            "Burning retrograde... watch Pe fall toward 60 km.",
        VesselMode.Physics when _activeBurn == Burn.Takeoff =>
            "Suborbital hop, nose-first (drag area 1 m^2): expect ~50 km — " +
            "drag+gravity losses cap a single-stage capsule; reaching orbit " +
            "needs staging (game-side, later). Auto-cuts at the fuel floor, " +
            "flips blunt, arcs over, reenters, lands.",
        VesselMode.Physics =>
            "Reentry (seconds of real time at the " +
            $"{SimulationModeController.MaxPhysicsWarpFactor}x physics cap, §30). " +
            "Watch q/heat spike and air-rel speed bleed toward 0; inertial " +
            "settles near ~465 m/s. Touchdown is automatic.",
        _ => "Landed. Warp a day ('.') — the ground carries you (watch Terra " +
             "label swing around). Then T to take off.",
    };

    public void Shutdown()
    {
        _sphereMesh?.Dispose();
        _cubeMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }
}
