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
/// Phase 4 demo. P drops the vessel off rails into physics mode; 1–6 select
/// a burn direction on the KSP-style PNR gizmo (prograde/retrograde/
/// normal±/radial±); hold F to burn along it and watch the live orbit line
/// and Ap/Pe markers respond; P again recovers rails elements. L replaces
/// the orbit with a computed Luna-intercept transfer — warp up (physics
/// warp clamps at 100x; go rails for 1e6x) and watch the SOI handoff reparent
/// it to Luna. Camera is the map camera (UAT round 2): RMB-drag rotates
/// around the vessel, scroll zooms, V resets the view — same controls as
/// the Phase 3/7 demos.
/// </summary>
public sealed class Phase4App : IEngineApp
{
    // Throttleable (UAT round 3): 5 kN of default thrust reads clearly on
    // prograde burns but a plane change needs ~10x more Δv for the same
    // visual effect — Noah couldn't see the normals move. - and = halve/
    // double the setting across this range.
    private const double MinThrustPower = 1_250.0;    // N
    private const double MaxThrustPower = 80_000.0;   // N
    // The integrator refuses (throws) rather than integrate a depleted
    // vessel — fuel is the game's job, so the demo cuts thrust at a floor
    // (same convention as Demo.Phase7).
    private const double PropellantFloorKg = 500.0;
    private const double InitialCameraDistance = 2.5e7;

    // The six PNR burn directions (ManeuverFrame: prograde = v-hat,
    // normal = h-hat, radial completes the right-handed triad — the
    // ratified Phase 5 convention, so the gizmo shows exactly the frame
    // ScheduleManeuver burns in). Colors are ImGui ABGR.
    private static readonly (string Label, Vec3d Pnr, uint Color)[] BurnDirections =
    [
        ("PRO",   new Vec3d(1.0, 0.0, 0.0),  0xFF64FF50),
        ("RETRO", new Vec3d(-1.0, 0.0, 0.0), 0xFF3C5AFF),
        ("NML+",  new Vec3d(0.0, 1.0, 0.0),  0xFFFF50E6),
        ("NML-",  new Vec3d(0.0, -1.0, 0.0), 0xFFBE3C96),
        ("RAD+",  new Vec3d(0.0, 0.0, 1.0),  0xFFFFBE46),
        ("RAD-",  new Vec3d(0.0, 0.0, -1.0), 0xFFAA8232),
    ];
    private const uint VesselColor = 0xFFFFE030;
    private const uint PeColor = 0xFF40C0FF;
    private const uint ApColor = 0xFFFF9040;

    // Audio (round 6). The rumble is a game fiction — vacuum carries no sound
    // — so the "audible range" is a chosen number, not physics. 2500 km puts
    // the engine at ~0.1 gain at the map camera's default 25,000 km standoff
    // and at full gain once the camera is closer than that, so scrolling in
    // audibly raises it: the level comes from the REAL camera-to-vessel
    // distance, measured in doubles.
    private const double EngineReferenceDistance = 2.5e6;   // m
    // Doppler with c = 343 m/s is degenerate at 7.8 km/s (PRECISION.md §37):
    // the demo raises the speed of sound instead of shipping a broken effect.
    private const double DemoSpeedOfSound = 8_000.0;        // m/s

    private readonly WindowLoop _loop;
    private readonly bool _audioRequested;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly TimeWarp _warp = new();
    private readonly StarSystem _system;
    private readonly SimulationModeController _controller;
    private readonly Vessel _vessel;
    private readonly MapCamera _camera = new(InitialCameraDistance);

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private Mesh? _sphereMesh;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;
    private long _appliedWarp = 1;
    // The explicit command channel from input to sim (IEngineApp's
    // determinism boundary): FrameUpdate WRITES the pending command,
    // FixedTick is the only READER and applies it at the tick boundary.
    // Review wf_54df589b-40a: a raw frame-sampled bool read mid-tick blurred
    // the boundary; this is the depth-1 command queue form of the same input.
    private bool _thrustCommandPending;
    private int _burnDirectionIndex;
    private double _thrustPower = 5_000.0;   // N, current throttle setting
    private string _lastSoiParent;

    private AudioSystem? _audio;
    private Sound? _engineSound;
    private Sound? _beepSound;
    private AudioSource? _engineSource;
    private AudioSource? _beepSource;
    private bool _listenerParked;
    private CelestialBody? _parkedListenerParent;
    private Vec3d _parkedListenerOffset;
    private bool _dopplerEnabled;
    private bool _muted;
    private float _engineGain;
    private double _listenerDistance;
    private VesselMode _lastMode;

    private Vec3d[] _orbitLine = [];
    private OrbitalElements _orbitLineElements;
    private CelestialBody? _orbitLineParent;
    private double _orbitLineMaxRadius;
    private int _framebufferHeight = 1080;

    public Phase4App(WindowLoop loop, bool audioEnabled = true)
    {
        _loop = loop;
        _audioRequested = audioEnabled;
        _system = StarSystem.LoadFromJsonFile(
            Path.Combine(AppContext.BaseDirectory, "system.json"));

        CelestialBody terra = _system["Terra"];
        _vessel = new Vessel("Pioneer", terra, new OrbitalElements(
            6.771e6, 0.01, 0.2, 0.3, 0.7, 0.0, 0.0, terra.GravitationalParameter),
            massKg: 2000.0, exhaustVelocity: 9000.0);   // NTR-ish ve: 80 kN still gives ~168 s of burn above the floor
        _controller = new SimulationModeController(_clock);
        _controller.Register(_vessel);
        _lastSoiParent = _vessel.Parent.Name;
        _lastMode = _vessel.Mode;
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

        foreach (IKeyboard keyboard in context.Input!.Keyboards)
            keyboard.KeyDown += OnKeyDown;

        InitializeAudio();
    }

    /// <summary>
    /// Opens the audio device and loads the two generated placeholder sounds.
    /// A machine with no device needs no special handling here — the engine
    /// hands back a silent system whose every call is a no-op (§37).
    /// </summary>
    private void InitializeAudio()
    {
        _audio = _audioRequested
            ? AudioSystem.Create()
            : AudioSystem.CreateSilent("--no-audio on the command line");

        string directory = Path.Combine(AppContext.BaseDirectory, "sounds");
        SampleSounds.Generate(directory);

        _engineSound = _audio.CreateSound(WavLoader.Load(Path.Combine(directory, "engine.wav")));
        _beepSound = _audio.CreateSound(WavLoader.Load(Path.Combine(directory, "beep.wav")));

        // The rumble loops forever at gain 0 and is mixed in by throttle:
        // starting and stopping a source per burn would click at the splice.
        _engineSource = _audio.CreateSource();
        _engineSource.Looping = true;
        _engineSource.ReferenceDistance = EngineReferenceDistance;
        _engineSource.Gain = 0f;
        _engineSource.Play(_engineSound);

        // Transition beeps are UI feedback, not events at a place: head-
        // relative, so they are audible at any zoom (and they exercise the
        // non-positional path, which stereo sounds would also need).
        _beepSource = _audio.CreateSource();
        _beepSource.Positional = false;
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        switch (key)
        {
            case Key.Escape: _loop.RequestExit(); break;
            case Key.Period: _warp.Increase(); break;
            case Key.Comma: _warp.Decrease(); break;
            case Key.Slash: _warp.Reset(); break;
            case Key.V: ResetView(); break;
            case Key.P: ToggleMode(); break;
            case Key.L: SpawnLunaTransfer(); break;
            case Key.Number1: _burnDirectionIndex = 0; break;
            case Key.Number2: _burnDirectionIndex = 1; break;
            case Key.Number3: _burnDirectionIndex = 2; break;
            case Key.Number4: _burnDirectionIndex = 3; break;
            case Key.Number5: _burnDirectionIndex = 4; break;
            case Key.Number6: _burnDirectionIndex = 5; break;
            case Key.Minus:
                _thrustPower = Math.Max(MinThrustPower, _thrustPower * 0.5); break;
            case Key.Equal:
                _thrustPower = Math.Min(MaxThrustPower, _thrustPower * 2.0); break;
            case Key.K: ToggleParkedListener(); break;
            case Key.J: ToggleDoppler(); break;
            case Key.M: _muted = !_muted; break;
            case Key.A: _controller.AutoModeSwitching = !_controller.AutoModeSwitching; break;
        }
    }

    /// <summary>
    /// Parks the ear where the camera is and leaves it there. The camera keeps
    /// following the vessel, so sight and hearing separate: the vessel flies
    /// away at kilometres per second while the listener stays put, which is
    /// what makes distance falloff and doppler audible.
    /// </summary>
    /// <remarks>
    /// The park point is stored PARENT-RELATIVE and recomposed each frame
    /// (Invariant 3's discipline, applied by the game side). Storing a fixed
    /// heliocentric point instead would have parked the ear in a frame the
    /// velocities are not expressed in — Terra sails past at ~30 km/s, so the
    /// distance would change far faster than the velocity fed to doppler,
    /// and the two would silently disagree.
    /// </remarks>
    private void ToggleParkedListener()
    {
        _listenerParked = !_listenerParked;
        if (!_listenerParked) return;

        _parkedListenerParent = _vessel.Parent;
        _parkedListenerOffset = _camera.Position - _vessel.Parent.AbsolutePosition(_clock.CurrentSeconds);
    }

    private void ToggleDoppler()
    {
        if (_audio is null) return;
        _dopplerEnabled = !_dopplerEnabled;
        _audio.DopplerFactor = _dopplerEnabled ? 1f : 0f;
        _audio.SpeedOfSound = _dopplerEnabled ? DemoSpeedOfSound : 343.0;
    }

    private void ResetView()
    {
        _camera.Distance = InitialCameraDistance;
        _camera.YawRadians = 0.0;
        _camera.PitchRadians = -1.1;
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
        // Round 7: thrust is commanded in RAILS too — the controller switches
        // the vessel to physics on the tick it sees thrust, so the demo no
        // longer has to press P first.
        bool burn = _thrustCommandPending;
        if (_vessel.Mode != VesselMode.Landed && burn &&
            _vessel.MassKg > PropellantFloorKg &&
            TryBurnDirection(out Vec3d direction))
        {
            _vessel.ThrustDirection = direction;
            _vessel.ThrustNewtons = _thrustPower;
        }
        else
        {
            _vessel.ThrustNewtons = 0.0;
        }
        try
        {
            _appliedWarp = _controller.Advance(_warp.Factor);
        }
        catch (InvalidOperationException)
        {
            // The engine fails loud and mutates nothing (Advance atomicity)
            // — e.g. a race between the floor check and depletion. Cut
            // thrust and keep flying.
            _vessel.ThrustNewtons = 0.0;
        }
    }

    /// <summary>The selected PNR direction in the parent's inertial frame at
    /// the current physics state; false when the frame is degenerate (zero
    /// velocity or radial trajectory).</summary>
    private bool TryBurnDirection(out Vec3d direction)
    {
        try
        {
            OrbitalState state = _vessel.Mode == VesselMode.Physics
                ? new OrbitalState(_vessel.PhysicsPosition, _vessel.PhysicsVelocity)
                : _vessel.ParentRelativeState(_clock.CurrentSeconds);
            direction = ManeuverFrame.ToInertial(BurnDirections[_burnDirectionIndex].Pnr, state);
            return true;
        }
        catch (ArgumentException)
        {
            direction = default;
            return false;
        }
    }

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _thrustCommandPending = _context?.Input?.Keyboards is [var kb, ..] && kb.IsKeyPressed(Key.F);
        _camera.Update(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        double t = _clock.CurrentSeconds + alpha * _appliedWarp * _clock.FixedDeltaTime;
        Vec3d vesselPosition = VesselRenderPosition(t, alpha);
        _camera.FocusPoint = vesselPosition;
        UpdateAudio(t, vesselPosition);

        var camera = new CameraState(
            _camera.Position, _camera.Orientation,
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, _system.Root.AbsolutePosition(t)));

        DrawBodies(_system.Root, t);
        DrawVesselOrbit(t);
        _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.85f, 0.15f, 0.12f, 1f)),
            new WorldTransform(vesselPosition, QuatD.Identity, 1.0));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawGizmos(t, vesselPosition);
        DrawOverlay(t);
        _imgui.Render();
    }

    /// <summary>
    /// Places the ear and the vessel's voice once per frame. Audio is
    /// wall-clock presentation: nothing here touches sim state, and the
    /// engine never rescales playback for time warp — the demo simply mutes
    /// above 1x, because real-time audio at 1e6x means nothing (§37).
    /// </summary>
    private void UpdateAudio(double t, in Vec3d vesselPosition)
    {
        if (_audio is null) return;

        // Both velocities are PARENT-RELATIVE. Doppler needs only their
        // difference, and a shared frame differences exactly; a parked
        // listener is treated as at rest in that same frame.
        Vec3d vesselVelocity = _vessel.Mode == VesselMode.Physics
            ? _vessel.PhysicsVelocity
            : _vessel.ParentRelativeState(t).Velocity;

        // The two transitions worth hearing: the Invariant-7 mode chokepoint,
        // and an SOI handoff (a fifth lower, so they are distinguishable).
        if (_vessel.Mode != _lastMode)
        {
            _lastMode = _vessel.Mode;
            PlayBeep(vesselPosition, vesselVelocity, 1f);
        }
        if (_vessel.Parent.Name != _lastSoiParent)
        {
            _lastSoiParent = _vessel.Parent.Name;
            PlayBeep(vesselPosition, vesselVelocity, 0.66f);
        }

        double throttleFraction =
            Math.Log(_thrustPower / MinThrustPower) / Math.Log(MaxThrustPower / MinThrustPower);
        bool burning = _vessel.Mode == VesselMode.Physics && _vessel.ThrustNewtons > 0.0;
        float target = burning ? (float)(0.35 + 0.65 * throttleFraction) : 0f;

        // Ramp rather than jump: an instant gain step clicks.
        _engineGain += (target - _engineGain) * (float)Math.Clamp(_lastFrameDelta * 8.0, 0.0, 1.0);

        _engineSource!.Gain = Math.Clamp(_engineGain, 0f, 1f);
        _engineSource.Pitch = (float)(0.75 + 0.5 * throttleFraction);
        _engineSource.WorldPosition = vesselPosition;
        _engineSource.WorldVelocity = vesselVelocity;

        // Parked: at rest in the PARENT frame, which is the frame both
        // velocities are expressed in. Unparked: riding the camera, which
        // tracks the vessel, so the relative velocity is zero.
        Vec3d listenerPosition = _listenerParked && _parkedListenerParent is { } parkedParent
            ? parkedParent.AbsolutePosition(t) + _parkedListenerOffset
            : _camera.Position;
        Vec3d listenerVelocity = _listenerParked ? Vec3d.Zero : vesselVelocity;
        _listenerDistance = (vesselPosition - listenerPosition).Length;
        QuatD orientation = _camera.Orientation;
        _audio.SetListener(listenerPosition,
            orientation.Rotate(-Vec3d.UnitZ), orientation.Rotate(Vec3d.UnitY), listenerVelocity);
        _audio.MasterGain = _muted || _appliedWarp > 1 ? 0f : 1f;
        _audio.Update();
    }

    private void PlayBeep(in Vec3d position, in Vec3d velocity, float pitch)
    {
        if (_beepSource is null || _beepSound is null) return;

        _beepSource.WorldPosition = position;
        _beepSource.WorldVelocity = velocity;
        _beepSource.Pitch = pitch;
        _beepSource.Play(_beepSound);
    }

    private Vec3d VesselRenderPosition(double t, double alpha) =>
        _vessel.Mode == VesselMode.Rails
            ? _vessel.AbsolutePosition(t)
            : _vessel.Parent.AbsolutePosition(t) + _vessel.InterpolatedPhysicsPosition(alpha);

    /// <summary>Current conic elements for display and markers: the rails
    /// orbit, or the instantaneous conic recovered from the physics state.
    /// Null in the parabolic/radial corners where recovery throws.</summary>
    private OrbitalElements? DisplayElements(double t)
    {
        if (_vessel.Mode == VesselMode.Rails)
            return _vessel.Orbit;
        try
        {
            return OrbitalMechanics.FromStateVectors(
                _vessel.PhysicsPosition, _vessel.PhysicsVelocity,
                _vessel.Parent.GravitationalParameter, t);
        }
        catch (InvalidOperationException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private void DrawVesselOrbit(double t)
    {
        if (DisplayElements(t) is not { } elements)
            return;   // parabolic band mid-burn: skip the line this frame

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
        double budget = 0.25 * _camera.Distance * (Math.PI / 3.0) / Math.Max(1, _framebufferHeight);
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

    /// <summary>Screen-space gizmos (overlay/window units — the UAT-2
    /// convention): vessel ring + name, body labels, Ap/Pe markers with
    /// altitudes, and the PNR burn-direction gizmo (Noah's UAT round 2).
    /// This is a demo-side direction display, NOT the game's draggable
    /// maneuver-node editor (game-side per the Phase 5 contract).</summary>
    private void DrawGizmos(double t, in Vec3d vesselPosition)
    {
        ImDrawListPtr drawList = ImGui.GetForegroundDrawList();

        bool vesselVisible = TryProject(vesselPosition, out Vector2 vesselPx);
        if (vesselVisible)
        {
            drawList.AddCircle(vesselPx, 9f, VesselColor, 0, 2f);
            drawList.AddText(new Vector2(vesselPx.X + 12f, vesselPx.Y - 6f), VesselColor, "Pioneer");
        }

        // The six maneuver-frame directions as rays from the vessel; the
        // selected burn direction is ringed at the tip.
        OrbitalState state = _vessel.ParentRelativeState(t);
        if (vesselVisible && TryManeuverFrame(state, out var frame))
        {
            double rayLength = _camera.Distance * 0.11;
            for (int i = 0; i < BurnDirections.Length; i++)
            {
                Vec3d pnr = BurnDirections[i].Pnr;
                Vec3d dir = frame.Prograde * pnr.X + frame.Normal * pnr.Y + frame.Radial * pnr.Z;
                if (!TryProject(vesselPosition + dir * rayLength, out Vector2 tipPx))
                    continue;
                bool selected = i == _burnDirectionIndex;
                uint color = BurnDirections[i].Color;
                drawList.AddLine(vesselPx, tipPx, color, selected ? 3f : 1.5f);
                drawList.AddCircleFilled(tipPx, selected ? 5f : 3f, color);
                if (selected)
                    drawList.AddCircle(tipPx, 9f, color, 0, 2f);
                drawList.AddText(new Vector2(tipPx.X + 7f, tipPx.Y - 5f), color,
                    BurnDirections[i].Label);
            }
        }

        LabelBodies(_system.Root, t, drawList);

        // Ap/Pe markers with altitudes on the live conic (hyperbolic legs
        // have a periapsis but no apoapsis).
        if (DisplayElements(t) is { } elements)
        {
            Vec3d parent = _vessel.Parent.AbsolutePosition(t);
            double bodyRadius = _vessel.Parent.Radius;
            Marker(drawList,
                parent + (elements.IsHyperbolic
                    ? OrbitalMechanics.PositionAtHyperbolicAnomaly(elements, 0.0)
                    : OrbitalMechanics.PositionAtEccentricAnomaly(elements, 0.0)),
                $"Pe {(elements.PeriapsisRadius - bodyRadius) / 1000.0:N0} km", PeColor);
            if (!elements.IsHyperbolic)
                Marker(drawList, parent + OrbitalMechanics.PositionAtEccentricAnomaly(elements, Math.PI),
                    $"Ap {(elements.ApoapsisRadius - bodyRadius) / 1000.0:N0} km", ApColor);
        }
    }

    private static bool TryManeuverFrame(
        in OrbitalState state, out (Vec3d Prograde, Vec3d Normal, Vec3d Radial) frame)
    {
        try
        {
            frame = ManeuverFrame.FromState(state);
            return true;
        }
        catch (ArgumentException)
        {
            frame = default;
            return false;
        }
    }

    private void LabelBodies(CelestialBody body, double t, ImDrawListPtr drawList)
    {
        if (TryProject(body.AbsolutePosition(t), out Vector2 px))
            drawList.AddText(new Vector2(px.X + 8f, px.Y - 6f), 0xFFE0E0E0, body.Name);
        foreach (CelestialBody child in body.Children)
            LabelBodies(child, t, drawList);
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
        ImGui.Begin("Phase 4 — physics & mode transitions");

        ImGui.SeparatorText("Vessel");
        OrbitalState rel0 = _vessel.ParentRelativeState(t);
        ImGui.Text($"mode = {_vessel.Mode} ({(_vessel.ModeIsEngineManaged ? "engine" : "manual")})" +
                   $"   SOI = {_vessel.Parent.Name}");
        double altitudeKm = (rel0.Position.Length - _vessel.Parent.Radius) / 1000.0;
        ImGui.Text($"physics below {_vessel.Parent.PhysicsAltitude / 1000.0:N0} km" +
                   $"   (now {altitudeKm:N0} km)   auto = {(_controller.AutoModeSwitching ? "on" : "off")} (A)");
        ImGui.Text($"mass = {_vessel.MassKg:N1} kg   thrust = {_vessel.ThrustNewtons:N0} N");
        OrbitalState rel = rel0;
        ImGui.Text($"alt = {(rel.Position.Length - _vessel.Parent.Radius) / 1000.0:N1} km   |v| = {rel.Velocity.Length:N1} m/s");
        if (DisplayElements(t) is { } elements)
        {
            ImGui.Text($"a = {elements.SemiMajorAxis:N0} m   e = {elements.Eccentricity:0.00000}");
            ImGui.Text(elements.IsHyperbolic
                ? $"Pe = {(elements.PeriapsisRadius - _vessel.Parent.Radius) / 1000.0:N0} km   Ap = — (hyperbolic)"
                : $"Pe = {(elements.PeriapsisRadius - _vessel.Parent.Radius) / 1000.0:N0} km   " +
                  $"Ap = {(elements.ApoapsisRadius - _vessel.Parent.Radius) / 1000.0:N0} km");
        }

        ImGui.SeparatorText("Burn");
        ImGui.Text($"direction = {BurnDirections[_burnDirectionIndex].Label}   (1-6 selects, hold F burns)");
        ImGui.Text($"throttle  = {_thrustPower / 1000.0:0.##} kN   (- halves, = doubles; " +
                   "plane changes want 40+ kN to show)");
        if (_vessel.Mode == VesselMode.Physics && _vessel.MassKg <= PropellantFloorKg)
            ImGui.Text("propellant floor reached — thrust locked out (fuel is game-side)");

        ImGui.SeparatorText("Audio");
        if (_audio is { IsAvailable: true })
        {
            ImGui.Text($"device = {_audio.DeviceName}");
            ImGui.Text(_listenerParked
                ? $"listener = PARKED, {_listenerDistance / 1000.0:N1} km from the vessel (K releases)"
                : $"listener = camera, {_listenerDistance / 1000.0:N1} km from the vessel (K parks it)");
            ImGui.Text($"engine gain = {_engineGain:0.000}   " +
                       $"doppler = {(_dopplerEnabled ? $"on, c = {DemoSpeedOfSound / 1000.0:N0} km/s" : "off")} (J)");
            if (_muted || _appliedWarp > 1)
                ImGui.Text(_muted ? "MUTED (M)" : "muted while warping — real-time audio has no meaning at warp");
        }
        else
        {
            ImGui.TextWrapped($"silent: {_audio?.UnavailableReason ?? "audio not initialized"}");
        }

        ImGui.SeparatorText("Time");
        ImGui.Text($"warp = {_warp.Factor:N0}x requested, {_appliedWarp:N0}x applied" +
                   (_appliedWarp < _warp.Factor
                       ? $"  (physics clamp: {SimulationModeController.MaxPhysicsWarpFactor}x max)"
                       : ""));
        ImGui.Text($"t = {t.ToString("R", CultureInfo.InvariantCulture)} s   tick = {_clock.TickCount:N0}");

        ImGui.SeparatorText("Controls");
        ImGui.Text("RMB drag: rotate   scroll: zoom   V: reset view");
        ImGui.Text("P: rails <-> physics    1-6: burn direction    hold F: burn (physics)");
        ImGui.Text("- =: throttle    L: Luna transfer (rails)    , . / : warp    Esc: quit");
        ImGui.Text("K: park the listener    J: doppler    M: mute    (--no-audio starts silent)");
        ImGui.Text("A: automatic mode switching (P still forces it either way)");

        ImGui.SeparatorText("Acceptance script");
        ImGui.TextWrapped("0. Round 7: just hold F from rails — the engine switches to physics " +
            "on the tick it sees thrust and hands the vessel back to rails when you release, so " +
            "warp is available again immediately. Lower Pe below the physics altitude shown " +
            "above and it enters by itself at the exact crossing tick, at any warp. P still " +
            "forces the mode manually, and a vessel you put in physics yourself STAYS there " +
            "(mode reads 'manual') until you press P again.");
        ImGui.TextWrapped("1. P to physics, hold F ~30 s: watch the Ap marker slide along the " +
            "live line and its km readout climb. Try 1-6 on the gizmo: RETRO lowers Pe, " +
            "NML tilts the plane, RAD rotates the line. 2. P back to rails: elements " +
            "recovered. 3. L for the Luna transfer, then warp with . — at SOI entry the " +
            "readout flips to SOI = Luna and the orbit line re-roots around Luna " +
            "(zoom in: the line passes through the vessel on the hyperbolic leg).");
        ImGui.TextWrapped("Audio (round 6): P beeps at the mode chokepoint, the SOI handoff " +
            "beeps a fifth lower. In physics mode hold F — the rumble comes up with throttle " +
            "(- and = change its pitch too) and scrolling the camera in makes it louder, " +
            "because gain follows the REAL camera-to-vessel distance. Press K to park the ear " +
            "where it is: the vessel now flies away from a fixed point, so the rumble fades " +
            "with distance and, with J, drops in pitch as it recedes. Warping mutes it.");
        ImGui.End();
    }

    public void Shutdown()
    {
        // Sources and sounds first: their device handles die with the context.
        _engineSource?.Dispose();
        _beepSource?.Dispose();
        _engineSound?.Dispose();
        _beepSound?.Dispose();
        _audio?.Dispose();
        _sphereMesh?.Dispose();
        _cubeMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }
}
