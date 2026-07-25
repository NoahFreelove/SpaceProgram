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

namespace Demo.Phase10;

/// <summary>
/// Phase 10 demo: attitude dynamics and multi-part mass properties.
///
/// <para>The phase in one keypress — <b>M</b> moves the main engine between an
/// OFF-AXIS mount and the centre of mass. Hold <b>Space</b> either way: off-axis
/// it torques the craft over, on-axis it pushes dead straight. Nothing else
/// changes, which is exactly the point: where you mount an engine now decides
/// how the craft flies.</para>
///
/// <para><b>I/K, J/L, U/O</b> fire RCS as body-frame control torque.
/// <b>D</b> spins an asymmetric body about its INTERMEDIATE axis and lets the
/// Dzhanibekov flip run — the discriminator that catches a wrong Euler
/// equation. <b>R</b> drops a capsule with an offset centre of pressure into
/// Terra's atmosphere and it weathervanes to retrograde on its own (undamped,
/// so it swings rather than settles — a stated consequence of decision 3).
/// <b>C</b> walks the centre of mass aft, as a draining tank would, and the
/// same thruster's arm — and its torque — changes with it.</para>
///
/// <para>The pane reads out the live quaternion and its norm, ω in both frames,
/// ‖L‖ and rotational energy (constant while torque-free, which is what
/// acceptance (b) pins), and the current centre of mass.</para>
/// </summary>
public sealed class Phase10App : IEngineApp
{
    // A 3 m x 12 m stack, ~2 t. Principal moments for a solid cylinder:
    // lateral m(3r² + h²)/12, axial m r²/2.
    private const double VesselMassKg = 2000.0;
    private const double VesselRadius = 1.5;
    private const double VesselHeight = 12.0;
    private const double MainThrust = 30_000.0;      // N
    private const double MainExhaustVelocity = 3000.0;
    private const double RcsTorque = 4000.0;         // N·m per axis
    private const double OffAxisMountX = 1.2;        // m from the axis
    private const double OrbitAltitude = 4.0e5;      // m
    private const double CapsuleDragArea = 12.0;

    private readonly WindowLoop _loop;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly TimeWarp _warp = new();
    private readonly StarSystem _system;
    private readonly SimulationModeController _controller;
    private readonly CelestialBody _terra;
    private Vessel _vessel;
    private readonly MapCamera _camera = new(initialDistance: 40.0);

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private LodSphereRenderer? _lodSphere;
    private Mesh? _bodyMesh;
    private Mesh? _noseMesh;
    private double _lastFrameDelta;
    private long _advancedTicks = 1;
    private int _framebufferHeight = 1080;

    private bool _offAxisMount = true;
    private bool _mainEngineFiring;
    private Vec3d _rcsCommand;
    private double _centerOfMassZ;
    private double _referenceMomentum;
    private double _referenceEnergy;
    private string _status =
        "Orbiting. Hold SPACE to fire the off-axis engine and watch it torque over.";
    private string _scenario = "Orbit";

    public Phase10App(WindowLoop loop)
    {
        _loop = loop;
        _system = StarSystem.LoadFromJsonFile(
            Path.Combine(AppContext.BaseDirectory, "system.json"));
        _terra = _system["Terra"];
        _controller = new SimulationModeController(_clock);
        _vessel = BuildVessel();
        CaptureRotationalReferences();
    }

    /// <summary>
    /// The engine/game boundary this phase draws: the DEMO composes parts and
    /// hands over one aggregate. The engine never learns what a part is.
    /// </summary>
    private static MassProperties ComposeStack(double centerOfMassZ)
    {
        double lateral = VesselMassKg * (3.0 * VesselRadius * VesselRadius
            + VesselHeight * VesselHeight) / 12.0;
        double axial = VesselMassKg * VesselRadius * VesselRadius / 2.0;
        return new MassProperties(
            VesselMassKg, new Vec3d(0.0, 0.0, centerOfMassZ),
            InertiaTensor.FromPrincipalMoments(lateral, lateral, axial));
    }

    private Vessel BuildVessel()
    {
        var orbit = new OrbitalElements(
            _terra.Radius + OrbitAltitude, 0.0, 0.0, 0.0, 0.0, 0.0,
            _clock.CurrentSeconds, _terra.GravitationalParameter);
        var vessel = new Vessel("Ares", _terra, orbit, VesselMassKg, MainExhaustVelocity);
        _controller.Register(vessel);
        _centerOfMassZ = 0.0;
        _controller.SetMassProperties(vessel, ComposeStack(_centerOfMassZ));
        _controller.SwitchToPhysics(vessel);
        _controller.SetAttitude(vessel, QuatD.Identity, Vec3d.Zero);
        MountThrusters(vessel);
        return vessel;
    }

    /// <summary>Main engine at the tail plus four RCS blocks. Only the main
    /// engine's x offset changes with <see cref="_offAxisMount"/>; everything
    /// else about the craft is identical, so any difference in how it flies is
    /// the mount and nothing else.</summary>
    private void MountThrusters(Vessel vessel)
    {
        double x = _offAxisMount ? OffAxisMountX : vessel.CenterOfMass.X;
        _controller.SetThrusters(vessel, [
            // Nose is −Z by convention, so the tail is +Z and its thrust
            // pushes the vessel along −Z.
            new Thruster(new Vec3d(x, 0.0, VesselHeight * 0.5), -Vec3d.UnitZ,
                MainThrust, MainExhaustVelocity),
        ]);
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

        _lodSphere = new LodSphereRenderer(_renderer, new LodSphereGeometry(_terra.Radius));
        // A tall box plus a small nose marker: without an asymmetric silhouette
        // you cannot see rotation at all.
        _bodyMesh = _renderer.CreateMesh(MeshGenerators.Cube());
        _noseMesh = _renderer.CreateMesh(MeshGenerators.UvSphere(16, 8));
        _renderer.SetStarfield(new StarfieldOptions(Seed: 20260725, StarCount: 6144));
        _imgui = new ImGuiOverlay(gl, context.Window!, context.Input!);
        _camera.Attach(context.Input!);

        foreach (IKeyboard keyboard in context.Input!.Keyboards)
        {
            keyboard.KeyDown += OnKeyDown;
            keyboard.KeyUp += OnKeyUp;
        }
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        switch (key)
        {
            case Key.Escape: _loop.RequestExit(); break;
            case Key.Period: _warp.Increase(); break;
            case Key.Comma: _warp.Decrease(); break;
            case Key.Slash: _warp.Reset(); break;
            case Key.Space: _mainEngineFiring = true; break;
            case Key.M: _pendingMountToggle = true; break;
            case Key.C: _pendingCenterOfMassShift = true; break;
            case Key.D: _pendingScenario = Scenario.Dzhanibekov; break;
            case Key.R: _pendingScenario = Scenario.Reentry; break;
            case Key.N: _pendingScenario = Scenario.Orbit; break;
            case Key.X: _pendingKillRotation = true; break;

            // RCS: body-frame control torque, exactly what a reaction wheel
            // or an RCS block produces. No autopilot — SAS is game-side.
            case Key.I: _rcsCommand = _rcsCommand with { X = +RcsTorque }; break;
            case Key.K: _rcsCommand = _rcsCommand with { X = -RcsTorque }; break;
            case Key.J: _rcsCommand = _rcsCommand with { Y = +RcsTorque }; break;
            case Key.L: _rcsCommand = _rcsCommand with { Y = -RcsTorque }; break;
            case Key.U: _rcsCommand = _rcsCommand with { Z = +RcsTorque }; break;
            case Key.O: _rcsCommand = _rcsCommand with { Z = -RcsTorque }; break;
        }
    }

    private void OnKeyUp(IKeyboard keyboard, Key key, int scancode)
    {
        switch (key)
        {
            case Key.Space: _mainEngineFiring = false; break;
            case Key.I or Key.K: _rcsCommand = _rcsCommand with { X = 0.0 }; break;
            case Key.J or Key.L: _rcsCommand = _rcsCommand with { Y = 0.0 }; break;
            case Key.U or Key.O: _rcsCommand = _rcsCommand with { Z = 0.0 }; break;
        }
    }

    private enum Scenario { Orbit, Dzhanibekov, Reentry }

    private bool _pendingMountToggle;
    private bool _pendingCenterOfMassShift;
    private bool _pendingKillRotation;
    private Scenario? _pendingScenario;

    public void FixedTick()
    {
        ConsumePendingCommands();

        _vessel.ControlTorque = _rcsCommand;
        if (_vessel.Thrusters.Count > 0)
            _vessel.SetThrottle(0, _mainEngineFiring ? 1.0 : 0.0);

        try
        {
            _advancedTicks = _controller.Advance(_warp.Factor);
        }
        catch (InvalidOperationException exception)
        {
            if (_vessel.Thrusters.Count > 0)
                _vessel.SetThrottle(0, 0.0);
            _mainEngineFiring = false;
            _status = $"Thrust cut: {exception.Message}";
        }
    }

    private void ConsumePendingCommands()
    {
        if (_pendingScenario is { } scenario)
        {
            _pendingScenario = null;
            StartScenario(scenario);
        }
        if (_pendingMountToggle)
        {
            _pendingMountToggle = false;
            if (_vessel.Mode == VesselMode.Physics && _scenario == "Orbit")
            {
                _offAxisMount = !_offAxisMount;
                MountThrusters(_vessel);
                _status = _offAxisMount
                    ? $"Main engine OFF-AXIS ({OffAxisMountX:0.0} m out). Hold SPACE: it torques."
                    : "Main engine ON the centre of mass. Hold SPACE: dead straight, zero torque.";
            }
        }
        if (_pendingCenterOfMassShift)
        {
            _pendingCenterOfMassShift = false;
            if (_vessel.Inertia is not null)
            {
                // What a draining tank does: the centre of mass walks, so every
                // thruster's arm changes. The engine never does this on its own
                // (ratified decision 1) — the game hands over new properties.
                _centerOfMassZ = _centerOfMassZ > 1.5 ? -2.0 : _centerOfMassZ + 1.0;
                _controller.SetMassProperties(_vessel, ComposeStack(_centerOfMassZ));
                if (!_offAxisMount)
                    MountThrusters(_vessel);
                _status = $"Centre of mass moved to z = {_centerOfMassZ:0.0} m — every " +
                          "thruster arm moved with it.";
            }
        }
        if (_pendingKillRotation)
        {
            _pendingKillRotation = false;
            if (_vessel.Inertia is not null && _vessel.Mode == VesselMode.Physics)
            {
                _controller.SetAttitude(_vessel, _vessel.Orientation, Vec3d.Zero);
                CaptureRotationalReferences();
                _status = "Rotation zeroed (SetAttitude — the engine ships no autopilot).";
            }
        }
    }

    private void StartScenario(Scenario scenario)
    {
        // Each scenario is a fresh vessel: the chokepoint owns every mode
        // change, and Remove is its inverse (Phase 8). Copy first — Remove
        // mutates the list being walked.
        var registered = new List<Vessel>(_controller.Vessels);
        foreach (Vessel existing in registered)
            _controller.Remove(existing);

        switch (scenario)
        {
            case Scenario.Orbit:
                _scenario = "Orbit";
                _offAxisMount = true;
                _vessel = BuildVessel();
                _camera.Distance = 40.0;
                _status = "Orbiting. Hold SPACE to fire the off-axis engine; M re-mounts it.";
                break;

            case Scenario.Dzhanibekov:
                _scenario = "Dzhanibekov";
                _vessel = BuildTumbler();
                _camera.Distance = 40.0;
                _status = "Spinning about the INTERMEDIATE axis. Watch it flip — " +
                          "roughly every 4 s, and it keeps doing it. Torque-free the " +
                          "whole time: ‖L‖ and energy below are constant.";
                break;

            case Scenario.Reentry:
                _scenario = "Reentry";
                _vessel = BuildCapsule();
                _camera.Distance = 60.0;
                _status = "Capsule released 150° off retrograde with its centre of " +
                          "pressure aft. Aerodynamic torque swings it around — and with " +
                          "no damping it keeps swinging.";
                break;
        }
        CaptureRotationalReferences();
    }

    /// <summary>An asymmetric brick spun about its intermediate axis.</summary>
    private Vessel BuildTumbler()
    {
        var orbit = new OrbitalElements(
            _terra.Radius + OrbitAltitude, 0.0, 0.0, 0.0, 0.0, 0.0,
            _clock.CurrentSeconds, _terra.GravitationalParameter);
        var vessel = new Vessel("Dzhanibekov", _terra, orbit, VesselMassKg, MainExhaustVelocity);
        _controller.Register(vessel);
        _controller.SetMassProperties(vessel, new MassProperties(
            VesselMassKg, Vec3d.Zero,
            InertiaTensor.FromPrincipalMoments(1000.0, 2000.0, 3000.0)));
        _controller.SwitchToPhysics(vessel);
        // Mostly about Y — the INTERMEDIATE moment — with a small nudge.
        _controller.SetAttitude(vessel, QuatD.Identity, new Vec3d(0.02, 2.0, 0.0));
        return vessel;
    }

    /// <summary>A capsule on a reentry trajectory with its centre of pressure
    /// aft of its centre of mass — statically stable, so it weathervanes.</summary>
    private Vessel BuildCapsule()
    {
        double apoapsis = _terra.Radius + 1.0e5;
        const double periapsis = 5.2e6;
        var orbit = new OrbitalElements(
            0.5 * (apoapsis + periapsis),
            (apoapsis - periapsis) / (apoapsis + periapsis),
            0.0, 0.0, 0.0, Math.PI, _clock.CurrentSeconds, _terra.GravitationalParameter);
        var vessel = new Vessel("Capsule", _terra, orbit, VesselMassKg, MainExhaustVelocity)
        {
            DragArea = CapsuleDragArea,
        };
        _controller.Register(vessel);
        _controller.SetMassProperties(vessel, new MassProperties(
            VesselMassKg, Vec3d.Zero,
            InertiaTensor.FromPrincipalMoments(3000.0, 3000.0, 1500.0)));
        _controller.SwitchToPhysics(vessel);
        _controller.SetAttitude(vessel, QuatD.FromAxisAngle(Vec3d.UnitX, 1.05), Vec3d.Zero);
        // Aft of the centre of mass along the airflow: the restoring geometry.
        vessel.CenterOfPressure = new Vec3d(0.0, 0.0, -4.0);
        return vessel;
    }

    private void CaptureRotationalReferences()
    {
        if (_vessel.Inertia is not { } inertia)
        {
            _referenceMomentum = 0.0;
            _referenceEnergy = 0.0;
            return;
        }
        Vec3d omega = _vessel.AngularVelocityBody;
        _referenceMomentum = inertia.Multiply(omega).Length;
        _referenceEnergy = 0.5 * Vec3d.Dot(omega, inertia.Multiply(omega));
    }

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _camera.Update(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        double t = _clock.CurrentSeconds + alpha * _advancedTicks * _clock.FixedDeltaTime;
        Vec3d terraPosition = _terra.AbsolutePosition(t);
        Vec3d comPosition = _vessel.Mode == VesselMode.Physics
            ? terraPosition + _vessel.InterpolatedPhysicsPosition(alpha)
            : _vessel.AbsolutePosition(t);
        AttitudeState attitude = _vessel.Mode == VesselMode.Physics
            ? _vessel.InterpolatedAttitude(alpha)
            : _vessel.ParentRelativeAttitude(t);

        _camera.FocusPoint = comPosition;
        _camera.UpVector = Vec3d.UnitY;
        var camera = new CameraState(
            _camera.Position, _camera.Orientation,
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, _system.Root.AbsolutePosition(t)));

        _lodSphere!.Draw(terraPosition,
            _terra.Rotation is { } spin ? spin.OrientationAt(t) : QuatD.Identity,
            _camera.Position, _framebufferHeight / (Math.PI / 3.0),
            Material.LambertSurface(new Vector4(0.25f, 0.50f, 0.95f, 1f), _terra.Radius));

        // PhysicsPosition is the CENTRE OF MASS, so the body-frame origin — and
        // with it the mesh — sits at com − q·CenterOfMass. Getting this wrong is
        // the trap the design record calls out.
        Vec3d originPosition = comPosition - attitude.Orientation.Rotate(_vessel.CenterOfMass);
        _renderer.Draw(_bodyMesh!, Material.Lambert(new Vector4(0.85f, 0.85f, 0.90f, 1f)),
            new WorldTransform(originPosition, attitude.Orientation, VesselHeight * 0.5));
        // Nose marker at −Z, so the craft's attitude is legible at a glance.
        _renderer.Draw(_noseMesh!, Material.Lambert(new Vector4(0.95f, 0.35f, 0.20f, 1f)),
            new WorldTransform(
                originPosition + attitude.Orientation.Rotate(new Vec3d(0.0, 0.0, -VesselHeight * 0.6)),
                attitude.Orientation, 1.6));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawOverlay(t, attitude);
        _imgui.Render();
    }

    private void DrawOverlay(double t, in AttitudeState attitude)
    {
        ImGui.Begin("Phase 10 — attitude dynamics & mass properties");
        ImGui.Text($"scenario = {_scenario}   warp = {_warp.Factor:N0}x " +
                   $"(applied {_advancedTicks:N0})   " +
                   $"t = {t.ToString("0.0", CultureInfo.InvariantCulture)} s");

        ImGui.SeparatorText("Attitude");
        QuatD q = attitude.Orientation;
        ImGui.Text($"q    = ({q.X:+0.0000;-0.0000}, {q.Y:+0.0000;-0.0000}, " +
                   $"{q.Z:+0.0000;-0.0000}, {q.W:+0.0000;-0.0000})");
        // Renormalized once per completed step, so this reads 1 to the last
        // few bits rather than drifting (acceptance g).
        ImGui.Text($"|q|  = {q.Length.ToString("R", CultureInfo.InvariantCulture)}");
        Vec3d omegaBody = attitude.AngularVelocityBody;
        Vec3d omegaWorld = attitude.AngularVelocityWorld;
        ImGui.Text($"ω body  = ({omegaBody.X:+0.0000;-0.0000}, {omegaBody.Y:+0.0000;-0.0000}, " +
                   $"{omegaBody.Z:+0.0000;-0.0000}) rad/s");
        ImGui.Text($"ω world = ({omegaWorld.X:+0.0000;-0.0000}, {omegaWorld.Y:+0.0000;-0.0000}, " +
                   $"{omegaWorld.Z:+0.0000;-0.0000}) rad/s");

        if (_vessel.Inertia is { } inertia)
        {
            double momentum = inertia.Multiply(omegaBody).Length;
            double energy = 0.5 * Vec3d.Dot(omegaBody, inertia.Multiply(omegaBody));
            ImGui.SeparatorText("Conserved while torque-free (acceptance b)");
            ImGui.Text($"‖L‖   = {momentum:N6}   drift {RelativeDrift(momentum, _referenceMomentum):0.###e0}");
            ImGui.Text($"E_rot = {energy:N6}   drift {RelativeDrift(energy, _referenceEnergy):0.###e0}");

            ImGui.SeparatorText("Mass properties (composed game-side, handed over whole)");
            ImGui.Text($"mass = {_vessel.MassKg:N1} kg   com = ({_vessel.CenterOfMass.X:0.00}, " +
                       $"{_vessel.CenterOfMass.Y:0.00}, {_vessel.CenterOfMass.Z:0.00}) m");
            ImGui.Text($"I    = diag({inertia.Ixx:N0}, {inertia.Iyy:N0}, {inertia.Izz:N0}) kg·m²");
            ImGui.TextWrapped("The tensor never scales as mass depletes — the engine cannot " +
                              "know how the tanks drain, so the game recomposes (decision 1).");
        }

        ImGui.SeparatorText("Thrust");
        if (_vessel.Thrusters.Count > 0)
        {
            Thruster main = _vessel.Thrusters[0];
            Vec3d arm = main.Position - _vessel.CenterOfMass;
            Vec3d torque = Vec3d.Cross(arm, main.Direction * main.ThrustNewtons);
            ImGui.Text($"mount = ({main.Position.X:0.00}, {main.Position.Y:0.00}, " +
                       $"{main.Position.Z:0.00}) m   arm = ({arm.X:0.00}, {arm.Y:0.00}, {arm.Z:0.00}) m");
            ImGui.Text($"thrust = {main.ThrustNewtons:N0} N   " +
                       $"torque = ({torque.X:N0}, {torque.Y:N0}, {torque.Z:N0}) N·m");
        }
        else
        {
            ImGui.Text("no thrusters mounted");
        }
        ImGui.Text($"control torque = ({_rcsCommand.X:N0}, {_rcsCommand.Y:N0}, " +
                   $"{_rcsCommand.Z:N0}) N·m   (uncapped — authority is game policy)");

        ImGui.SeparatorText("Flight");
        OrbitalState state = _vessel.ParentRelativeState(t);
        ImGui.Text($"mode = {_vessel.Mode}   alt = {(state.Position.Length - _terra.Radius) / 1000.0:N1} km");
        if (_scenario == "Reentry" && _vessel.CenterOfPressure is { } cop)
        {
            Vec3d retrograde = -_vessel.PhysicsVelocity.Normalized();
            Vec3d nose = attitude.Orientation.Rotate(-Vec3d.UnitZ);
            double angle = Math.Acos(Math.Clamp(Vec3d.Dot(nose, retrograde), -1.0, 1.0));
            ImGui.Text($"cop = z {cop.Z:0.0} m   angle off retrograde = " +
                       $"{angle * 180.0 / Math.PI:N1}°   q = {_vessel.PeakDynamicPressure / 1000.0:N2} kPa peak");
        }

        ImGui.SeparatorText("Status");
        ImGui.TextWrapped(_status);
        ImGui.SeparatorText("Controls");
        ImGui.TextWrapped(
            "SPACE main engine   M mount off-axis / on the centre of mass   " +
            "C walk the centre of mass   X kill rotation\n" +
            "I/K J/L U/O  RCS torque about body X / Y / Z\n" +
            "N orbit scenario   D Dzhanibekov flip   R reentry weathervane\n" +
            ", . / warp   RMB drag rotate   scroll zoom   Esc quit");
        ImGui.End();
    }

    private static double RelativeDrift(double value, double reference) =>
        reference > 0.0 ? Math.Abs(value - reference) / reference : 0.0;

    public void Shutdown()
    {
        _lodSphere?.Dispose();
        _bodyMesh?.Dispose();
        _noseMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }
}
