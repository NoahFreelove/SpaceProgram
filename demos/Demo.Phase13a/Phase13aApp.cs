using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using Demo.Common;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using Engine.Sim;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;

namespace Demo.Phase13a;

/// <summary>
/// Phase 13a demo — the phase's Invariant-11 deliverable: fly an asteroid
/// ("Bolide", 2.5e15 kg, no thrusters) into Terra on a rails orbit whose
/// periapsis already undercuts the surface. The existing round-7
/// auto-switching machinery forces it into PHYSICS at the atmosphere-top
/// crossing (no engine code added here — this is the same machinery Demo.
/// Phase7/9b exercise); it free-falls (zero drag area) to the datum sphere
/// and <see cref="SimulationModeController.Touchdown"/> fires. The handler
/// runs <see cref="CraterScaling.FromImpact"/> and
/// <see cref="BodyStateController.AddCrater"/> — both are safe to call from
/// inside the handler (design record addendum §3.4) — then invalidates the
/// LOD patches under the new bowl so the next <see cref="LodSphereRenderer.Draw"/>
/// rebuilds them against the composed height field.
/// </summary>
/// <remarks>
/// <para>
/// The player vessel ("Ranger") starts in a stable 300 km LEO, well above
/// Terra's 140 km atmosphere top, so it never force-enters on its own. G
/// teleports it — through <see cref="SimulationModeController.SetRailsOrbit"/>,
/// the same chokepoint operation Demo.Phase4 uses for its Luna transfer, no
/// new engine surface — to a point just above the newest crater's floor
/// with a mostly-radial, gently-drifting velocity. That new orbit's rails
/// periapsis sits deep inside the datum sphere (an ordinary steep-entry
/// orbit, exactly the impactor's shape), so the SAME auto-switching and
/// touchdown machinery carries it the rest of the way down, landing inside
/// the bowl the impact just cut. No physics happens in this file — every
/// number above is wiring: the engine drives entry, descent, and touchdown.
/// </para>
/// <para>
/// Camera is the map camera (Phase 3/4/9b/11 controls). T swaps focus
/// between the two vessels; C toggles Terra's sibling-orbit context
/// (<see cref="FlightOrbitContext"/>), visible once zoomed out to system
/// scale. Tint comes from the same authored "tint" fields
/// <see cref="SystemDisplay"/> reads for Phase 11.
/// </para>
/// </remarks>
public sealed class Phase13aApp : IEngineApp
{
    private const double VerticalFovRadians = Math.PI / 3.0;
    private const int OrbitLinePoints = 512;
    private const int ContextOrbitPoints = 256;
    private const double InitialCameraDistance = 2.0e7;

    // Scenario numbers (design record §14 reference impactor's mass; the
    // rest are this demo's own scenario authoring, not derived constants).
    private const double ImpactorMassKg = 2.5e15;
    private const double ImpactorApoapsisAltitude = 5.0e5;   // 500 km
    private const double ImpactorPeriapsisDepth = 2.0e5;     // 200 km BELOW the datum surface
    private const double PlayerAltitude = 3.0e5;             // 300 km LEO — above the 140 km atmosphere top

    // CraterScaling.FromImpact's radius scales with (m*v^2)^0.25; the
    // reference impactor at 18 km/s tops out at ~9 km of depth+rim relief
    // (PRECISION §43's worked example), and this demo's shallower periapsis
    // gives a slower, smaller impact (~7.5 km composed relief). The LOD
    // error metric subtracts this amplitude from EVERY patch's camera
    // distance (LodSphere.cs — "terrain can bring geometry closer"), so an
    // over-conservative bound forces near-maximum tessellation for any
    // camera altitude below it: the original 3.0e4 here pinned the
    // tessellator at ~depth 13 across the whole 0–30 km band and was the
    // heavy near-planet FPS drop in Noah's 13a UAT note 2. 9 km bounds the
    // real relief with margin and shrinks the pathological band ~3.3x.
    private const double CraterHeightAmplitude = 9.0e3;   // 9 km — bounds actual crater relief

    // The teleport ("G"): a point just above the crater floor, falling in
    // on a steep, mostly-radial trajectory — the same "periapsis deep below
    // the surface" shape the impactor uses, just aimed at the existing bowl
    // instead of the untouched datum sphere.
    private const double TeleportApproachAltitude = 2000.0;  // m above the local crater floor
    private const double TeleportDescentSpeed = 250.0;       // m/s, inbound (radial)
    private const double TeleportDriftSpeed = 25.0;          // m/s, tangential (keeps h well away from 0)

    // Master seed for BodyStateController's per-event substreams (Phase 13b
    // consumes these; nothing in 13a draws from it — see the ctor doc on
    // BodyStateController).
    private const ulong MasterSeed = 0x13AC0FFEEUL;

    /// <summary>Where the SOURCE copy of Demo.Phase11's system.json lives,
    /// relative to a repo root — this demo does not own a system.json of
    /// its own; it reads Phase11's, the same "walk up from the build
    /// output" resolution Phase11App.ResolvePath performs.</summary>
    private static readonly string SourceRelativeDirectory =
        Path.Combine("demos", "Demo.Phase11");

    private static readonly Vector4 SunTint = new(1.00f, 0.93f, 0.75f, 1f);
    private static readonly Vector4 DefaultBodyTint = new(0.50f, 0.55f, 0.60f, 1f);
    private static readonly Vector4 PlayerTint = new(0.30f, 0.85f, 0.95f, 1f);
    private static readonly Vector4 ImpactorTint = new(0.85f, 0.35f, 0.20f, 1f);
    private static readonly Vector4 PlayerOrbitColor = new(0.30f, 0.85f, 0.95f, 1f);
    private static readonly Vector4 ImpactorOrbitColor = new(0.95f, 0.45f, 0.25f, 1f);
    private static readonly Vector4 ContextOrbitColor = new(0.55f, 0.55f, 0.62f, 0.6f);
    private static readonly Vector4 ErrorColor = new(1.00f, 0.38f, 0.32f, 1f);
    private const uint PlayerMarkerColor = 0xFFF0E050;
    private const uint ImpactorMarkerColor = 0xFF3050E0;   // ImGui ABGR

    private sealed class OrbitLineCache
    {
        public OrbitalElements Elements;
        public CelestialBody? Parent;
        public double MaxRadius;
        public Vec3d[] Shape = [];
    }

    private readonly WindowLoop _loop;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly TimeWarp _warp = new();
    private readonly MapCamera _camera = new(InitialCameraDistance);

    private readonly string _resolvedPath;
    private readonly bool _resolvedFromSource;
    private readonly StarSystem _system;
    private readonly IReadOnlyDictionary<string, BodyDisplay> _display;
    private readonly CelestialBody _terra;
    private readonly SimulationModeController _controller;
    private readonly BodyStateController _bodies;
    private readonly Vessel _player;
    private readonly Vessel _impactor;
    private readonly List<(CelestialBody Body, Vec3d[] Shape)> _contextOrbits = [];

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private LodSphereRenderer? _lodSphere;
    private Mesh? _sphereMesh;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;
    private int _framebufferHeight = 1080;
    private long _appliedWarp = 1;
    private string? _simError;
    private bool _showContext;
    private bool _focusImpactor = true;
    private string _status = "Warp up with '.' and watch Bolide come in.";

    private bool _impactRecorded;
    private double _impactSpeed;
    private double _impactMassKg;
    private double _impactEnergyJoules;

    private readonly OrbitLineCache _playerOrbitLine = new();
    private readonly OrbitLineCache _impactorOrbitLine = new();

    public Phase13aApp(WindowLoop loop)
    {
        _loop = loop;
        (_resolvedPath, _resolvedFromSource) = ResolvePath("system.json");
        Console.WriteLine($"Demo.Phase13a: resolved system.json -> {_resolvedPath} " +
                           $"(fromSource={_resolvedFromSource})");
        _system = StarSystem.LoadFromJsonFile(_resolvedPath);
        _display = SystemDisplay.Load(_resolvedPath);
        _terra = _system["Terra"];

        _controller = new SimulationModeController(_clock);
        _bodies = new BodyStateController(_system, _clock, _controller, MasterSeed);

        _player = new Vessel("Ranger", _terra, PlayerOrbit(_terra),
            massKg: 4000.0, exhaustVelocity: 3200.0);
        _controller.Register(_player);

        _impactor = new Vessel("Bolide", _terra, ImpactorOrbit(_terra),
            massKg: ImpactorMassKg, exhaustVelocity: 3000.0);
        _controller.Register(_impactor);

        _controller.Touchdown += OnTouchdown;

        if (_terra.Parent is { } helios)
            foreach (CelestialBody body in FlightOrbitContext.BodiesInContext(helios))
                if (body.Orbit is { } orbit)
                    _contextOrbits.Add((body, OrbitSampler.SamplePositions(orbit, ContextOrbitPoints)));
    }

    public double FixedDeltaTime => _clock.FixedDeltaTime;

    // ------------------------------------------------------------ scenario

    private static OrbitalElements PlayerOrbit(CelestialBody terra) => new(
        SemiMajorAxis: terra.Radius + PlayerAltitude, Eccentricity: 0.001, Inclination: 0.05,
        LongitudeOfAscendingNode: 0.0, ArgumentOfPeriapsis: 0.0, MeanAnomalyAtEpoch: 1.0,
        EpochSeconds: 0.0, GravitationalParameter: terra.GravitationalParameter);

    /// <summary>Rails elements whose periapsis is deep below the datum
    /// sphere (spec §4's "you can fly one into Terra today" path): the
    /// apoapsis stays above the atmosphere top, so the orbit is an ordinary
    /// ellipse until the existing auto-switching machinery forces PHYSICS
    /// at the atmosphere-top crossing.</summary>
    private static OrbitalElements ImpactorOrbit(CelestialBody terra)
    {
        double apoapsis = terra.Radius + ImpactorApoapsisAltitude;
        double periapsis = terra.Radius - ImpactorPeriapsisDepth;
        double a = 0.5 * (apoapsis + periapsis);
        double e = (apoapsis - periapsis) / (apoapsis + periapsis);
        return new OrbitalElements(
            SemiMajorAxis: a, Eccentricity: e, Inclination: 0.3,
            LongitudeOfAscendingNode: 0.6, ArgumentOfPeriapsis: 0.0, MeanAnomalyAtEpoch: 2.6,
            EpochSeconds: 0.0, GravitationalParameter: terra.GravitationalParameter);
    }

    /// <summary>Which copy of Demo.Phase11's <paramref name="fileName"/>
    /// this run reads. Walks up from the build output looking for
    /// demos/Demo.Phase11/ — in a repo run that finds the SOURCE file (the
    /// one Noah edits for Phase 11 also updates this demo's system on the
    /// next launch). A published or relocated build finds nothing and falls
    /// back to the copy beside the executable (linked into this project's
    /// own output — see the csproj).</summary>
    private static (string Path, bool FromSource) ResolvePath(string fileName)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, SourceRelativeDirectory, fileName);
            if (File.Exists(candidate))
                return (Path.GetFullPath(candidate), true);
        }
        return (Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, fileName)), false);
    }

    // ----------------------------------------------------------- touchdown

    /// <summary>Raised post-step, every vessel's state and SOI parent
    /// already settled (design record addendum §3.4) — safe to mutate Terra
    /// from here. Bolide's touchdown scores the crater; Ranger's touchdown
    /// (from the G teleport) just updates the status line.</summary>
    private void OnTouchdown(TouchdownEventArgs args)
    {
        if (ReferenceEquals(args.Vessel, _impactor))
        {
            double g = _terra.GravitationalParameter / (_terra.Radius * _terra.Radius);
            Crater crater = CraterScaling.FromImpact(
                args.BodyFixedDirection, args.VesselMassKg, args.TouchdownSpeed, g);
            _bodies.AddCrater(_terra, crater);
            double extentRadians = crater.RadiusMeters / _terra.Radius;
            _lodSphere?.InvalidatePatchesWithin(crater.BodyFixedDirection, extentRadians);

            _impactRecorded = true;
            _impactSpeed = args.TouchdownSpeed;
            _impactMassKg = args.VesselMassKg;
            _impactEnergyJoules = 0.5 * args.VesselMassKg * args.TouchdownSpeed * args.TouchdownSpeed;
            _status = $"IMPACT — crater R={crater.RadiusMeters:N0} m. Press G to land Ranger in it.";
        }
        else
        {
            _status = $"{args.Vessel.Name} touched down at {args.TouchdownSpeed:N1} m/s.";
        }
    }

    /// <summary>The "land in it" half (G): repositions Ranger's RAILS orbit
    /// — <see cref="SimulationModeController.SetRailsOrbit"/>, the same
    /// chokepoint call Demo.Phase4 uses for its Luna transfer — to a point
    /// just above the newest crater's floor with a steep, mostly-radial
    /// velocity. That new orbit's periapsis is deep below the datum sphere
    /// (the impactor's own shape), so the existing forced-entry and
    /// touchdown machinery carries it the rest of the way down, unassisted.
    /// No engine code: every call here is public chokepoint surface.</summary>
    private void TeleportPlayerToCrater()
    {
        if (_terra.Craters.Count == 0)
        {
            _status = "No crater yet — Bolide hasn't hit. Warp with '.' and watch it come in.";
            return;
        }
        if (_player.Mode != VesselMode.Rails)
        {
            _status = $"Ranger must be on rails to retarget (currently {_player.Mode}).";
            return;
        }

        Crater crater = _terra.Craters[^1];
        double t = _clock.CurrentSeconds;
        double surfaceRadius = _terra.SurfaceRadiusAt(crater.BodyFixedDirection);
        Vec3d craterDirWorld = _terra.Rotation is { } spin
            ? spin.ToParentRelative(crater.BodyFixedDirection, t)
            : crater.BodyFixedDirection;

        // Perpendicular to the radial direction, robust near the poles.
        Vec3d reference = Math.Abs(Vec3d.Dot(craterDirWorld, Vec3d.UnitY)) > 0.9
            ? Vec3d.UnitX : Vec3d.UnitY;
        Vec3d tangential = Vec3d.Cross(craterDirWorld, reference).Normalized();

        Vec3d position = craterDirWorld * (surfaceRadius + TeleportApproachAltitude);
        Vec3d velocity = tangential * TeleportDriftSpeed - craterDirWorld * TeleportDescentSpeed;

        try
        {
            OrbitalElements elements = OrbitalMechanics.FromStateVectors(
                position, velocity, _terra.GravitationalParameter, t);
            _controller.SetRailsOrbit(_player, elements);
            _status = "Ranger repositioned just above the crater, falling in — " +
                       "forced entry and touchdown are automatic from here.";
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            _status = $"Teleport refused: {e.Message}";
        }
    }

    // --------------------------------------------------------------- input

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
        _renderer.SetStarfield(new StarfieldOptions(Seed: 20260803, StarCount: 6144));

        // The drawn ground IS the physics ground (Phase 9b's invariant,
        // extended to craters): the height function reads the SAME
        // SurfaceRadiusAt touchdown evaluates, so a crater the impactor cuts
        // is visible immediately once its patches are invalidated.
        _lodSphere = new LodSphereRenderer(_renderer, new LodSphereGeometry(
            _terra.Radius,
            heightFunction: d => _terra.SurfaceRadiusAt(d) - _terra.Radius,
            heightAmplitude: CraterHeightAmplitude));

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
            case Key.Period: _warp.Increase(); break;
            case Key.Comma: _warp.Decrease(); break;
            case Key.Slash: _warp.Reset(); break;
            case Key.V: ResetView(); break;
            case Key.C: _showContext = !_showContext; break;
            case Key.T: _focusImpactor = !_focusImpactor; break;
            case Key.G: TeleportPlayerToCrater(); break;
            case Key.A: _controller.AutoModeSwitching = !_controller.AutoModeSwitching; break;
        }
    }

    private void ResetView()
    {
        _camera.Distance = InitialCameraDistance;
        _camera.YawRadians = 0.0;
        _camera.PitchRadians = -1.1;
    }

    // ------------------------------------------------------------- sim/frame

    public void FixedTick()
    {
        try
        {
            _appliedWarp = _controller.Advance(_warp.Factor);
            _simError = null;
        }
        catch (InvalidOperationException e)
        {
            _appliedWarp = 1;
            _simError = e.Message;
        }
    }

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _camera.Update(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        double t = _clock.CurrentSeconds + alpha * _appliedWarp * _clock.FixedDeltaTime;

        Vec3d playerPos = VesselRenderPosition(_player, t, alpha);
        Vec3d impactorPos = VesselRenderPosition(_impactor, t, alpha);
        _camera.FocusPoint = _focusImpactor ? impactorPos : playerPos;

        var camera = new CameraState(_camera.Position, _camera.Orientation,
            VerticalFovRadians: VerticalFovRadians, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, _system.Root.AbsolutePosition(t)));

        DrawBodies(_system.Root, t);

        QuatD terraSpin = _terra.Rotation is { } spin ? spin.OrientationAt(t) : QuatD.Identity;
        _lodSphere!.Draw(_terra.AbsolutePosition(t), terraSpin, _camera.Position,
            _framebufferHeight / VerticalFovRadians,
            Material.LambertSurface(TintOf("Terra", DefaultBodyTint), _terra.Radius));

        if (_showContext)
            DrawContextOrbits(t);
        DrawVesselOrbit(_player, _playerOrbitLine, t, PlayerOrbitColor);
        DrawVesselOrbit(_impactor, _impactorOrbitLine, t, ImpactorOrbitColor);

        _renderer.Draw(_cubeMesh!, Material.Lambert(PlayerTint),
            new WorldTransform(playerPos, QuatD.Identity, 2.0));
        _renderer.Draw(_cubeMesh!, Material.Lambert(ImpactorTint),
            new WorldTransform(impactorPos, QuatD.Identity, 1500.0));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawGizmos(t, playerPos, impactorPos);
        DrawPanel(t);
        _imgui.Render();
    }

    private static Vec3d VesselRenderPosition(Vessel vessel, double t, double alpha) =>
        vessel.Mode == VesselMode.Physics
            ? vessel.Parent.AbsolutePosition(t) + vessel.InterpolatedPhysicsPosition(alpha)
            : vessel.AbsolutePosition(t);

    // --------------------------------------------------------------- drawing

    private void DrawBodies(CelestialBody body, double t)
    {
        if (!ReferenceEquals(body, _terra))
        {
            Vector4 tint = TintOf(body.Name, body.Parent is null ? SunTint : DefaultBodyTint);
            Material material = body.Parent is null ? Material.Unlit(tint) : Material.Lambert(tint);
            _renderer!.Draw(_sphereMesh!, material,
                new WorldTransform(body.AbsolutePosition(t), QuatD.Identity, body.Radius));
        }
        foreach (CelestialBody child in body.Children)
            DrawBodies(child, t);
    }

    private Vector4 TintOf(string name, Vector4 fallback) =>
        _display.TryGetValue(name, out BodyDisplay? display) && display.Tint is { } tint
            ? new Vector4(tint, 1f)
            : fallback;

    private void DrawContextOrbits(double t)
    {
        foreach ((CelestialBody body, Vec3d[] shape) in _contextOrbits)
            DrawShape(shape, body.Parent!.AbsolutePosition(t), ContextOrbitColor, closeLoop: true);
    }

    /// <summary>Current conic elements for display: the rails orbit, or the
    /// instantaneous conic recovered from the physics state. Null when
    /// landed or the state is conic-degenerate.</summary>
    private static OrbitalElements? DisplayElements(Vessel vessel, double t)
    {
        if (vessel.Mode == VesselMode.Rails)
            return vessel.Orbit;
        if (vessel.Mode != VesselMode.Physics)
            return null;
        try
        {
            return OrbitalMechanics.FromStateVectors(
                vessel.PhysicsPosition, vessel.PhysicsVelocity,
                vessel.Parent.GravitationalParameter, t);
        }
        catch (InvalidOperationException) { return null; }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Vessel conic, cached and spliced exactly as
    /// Phase4App/Phase11App's vessel-orbit drawing (both regimes — an SOI
    /// handoff or a recovered physics conic can be hyperbolic).</summary>
    private void DrawVesselOrbit(Vessel vessel, OrbitLineCache cache, double t, Vector4 color)
    {
        if (DisplayElements(vessel, t) is not { } elements)
            return;

        if (!ReferenceEquals(cache.Parent, vessel.Parent) || elements != cache.Elements)
        {
            cache.Elements = elements;
            cache.Parent = vessel.Parent;
            cache.MaxRadius = vessel.Parent.SoiRadius is double.PositiveInfinity
                ? elements.PeriapsisRadius * 50.0
                : vessel.Parent.SoiRadius;
            cache.Shape = elements.IsHyperbolic
                ? OrbitSampler.SamplePositions(elements, OrbitLinePoints, cache.MaxRadius)
                : OrbitSampler.SamplePositions(elements, OrbitLinePoints);
        }

        Vec3d[] shape = cache.Shape;
        double budget = 0.25 * _camera.Distance * VerticalFovRadians / Math.Max(1, _framebufferHeight);
        if (budget > 0.0 && WorstChordSagitta(cache) > budget)
        {
            double meanAnomaly = elements.MeanAnomalyAt(t);
            shape = elements.IsHyperbolic
                ? OrbitSampler.SamplePositionsWithLocalArc(elements, cache.Shape,
                    KeplerSolver.SolveHyperbolicAnomaly(meanAnomaly, elements.Eccentricity),
                    budget, cache.MaxRadius)
                : OrbitSampler.SamplePositionsWithLocalArc(elements, cache.Shape,
                    KeplerSolver.SolveEccentricAnomaly(meanAnomaly, elements.Eccentricity),
                    budget);
        }

        DrawShape(shape, vessel.Parent.AbsolutePosition(t), color, closeLoop: !elements.IsHyperbolic);
    }

    /// <summary>Worst chord sagitta of the cached line: a*dE^2/8 for a loop,
    /// the outermost-|H| curvature bound for a hyperbolic strip
    /// (PRECISION.md sections 21 and 27).</summary>
    private static double WorstChordSagitta(OrbitLineCache cache)
    {
        OrbitalElements elements = cache.Elements;
        if (!elements.IsHyperbolic)
        {
            double dE = 2.0 * Math.PI / cache.Shape.Length;
            return elements.SemiMajorAxis * dE * dE / 8.0;
        }
        double coshMax = (1.0 - cache.MaxRadius / elements.SemiMajorAxis) / elements.Eccentricity;
        double hMax = Math.Acosh(Math.Max(1.0, coshMax));
        double dH = 2.0 * hMax / (cache.Shape.Length - 1);
        double e = elements.Eccentricity;
        double curvatureBound = Math.Abs(elements.SemiMajorAxis) * Math.Sqrt(
            Math.Cosh(hMax) * Math.Cosh(hMax) + (e * e - 1.0) * Math.Sinh(hMax) * Math.Sinh(hMax));
        return curvatureBound * dH * dH / 8.0;
    }

    private void DrawShape(Vec3d[] parentRelativeShape, Vec3d parentAbsolute, Vector4 color, bool closeLoop)
    {
        var points = new Vec3d[parentRelativeShape.Length];
        for (int i = 0; i < parentRelativeShape.Length; i++)
            points[i] = parentAbsolute + parentRelativeShape[i];
        _renderer!.DrawPolyline(points, color, closeLoop);
    }

    // ---------------------------------------------------------------- overlay

    private void DrawGizmos(double t, in Vec3d playerPos, in Vec3d impactorPos)
    {
        ImDrawListPtr drawList = ImGui.GetForegroundDrawList();

        if (TryProject(playerPos, out Vector2 playerPx))
        {
            drawList.AddCircle(playerPx, 9f, PlayerMarkerColor, 0, 2f);
            drawList.AddText(new Vector2(playerPx.X + 12f, playerPx.Y - 6f), PlayerMarkerColor, "Ranger");
        }
        if (TryProject(impactorPos, out Vector2 impactorPx))
        {
            drawList.AddCircle(impactorPx, 9f, ImpactorMarkerColor, 0, 2f);
            drawList.AddText(new Vector2(impactorPx.X + 12f, impactorPx.Y - 6f), ImpactorMarkerColor, "Bolide");
        }
        if (TryProject(_terra.AbsolutePosition(t), out Vector2 terraPx))
            drawList.AddText(new Vector2(terraPx.X + 8f, terraPx.Y - 6f), 0xFFE0E0E0, "Terra");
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

    private void DrawPanel(double t)
    {
        ImGui.Begin("Phase 13a — impact, crater, land in it");

        ImGui.Text(_resolvedPath);
        ImGui.Text(_resolvedFromSource
            ? "(source tree — Demo.Phase11/system.json, shared live with Phase 11)"
            : "(build output — no source copy found beside it)");
        ImGui.Separator();

        ImGui.SeparatorText("Bodies");
        ImGui.Text($"Generation = {_bodies.Generation}   Terra.SoiRadius = {_terra.SoiRadius:N0} m");
        bool anyCraters = false;
        foreach (CelestialBody body in _system.Bodies)
        {
            if (body.Craters.Count == 0) continue;
            anyCraters = true;
            Crater newest = body.Craters[^1];
            ImGui.Text($"{body.Name}: {body.Craters.Count} crater(s) — newest R={newest.RadiusMeters:N0} m, " +
                       $"depth={newest.DepthMeters:N0} m, rim={newest.RimHeightMeters:N0} m");
        }
        if (!anyCraters)
            ImGui.Text("no craters yet — wait for impact");

        ImGui.SeparatorText("Bolide (impactor, 2.5e15 kg, no thrusters)");
        if (!_impactRecorded)
        {
            OrbitalState state = _impactor.ParentRelativeState(t);
            double altitude = state.Position.Length - _terra.Radius;
            ImGui.Text($"mode = {_impactor.Mode}   altitude = {altitude / 1000.0:N1} km   " +
                       $"speed = {state.Velocity.Length:N0} m/s");
        }
        else
        {
            ImGui.Text($"IMPACT — speed {_impactSpeed:N0} m/s, mass {_impactMassKg:0.###e0} kg, " +
                       $"energy {_impactEnergyJoules:0.###e0} J (~{_impactEnergyJoules / 4.184e15:N2} Mt TNT)");
        }

        ImGui.SeparatorText("Ranger (player)");
        ImGui.Text($"mode = {_player.Mode}   focus = {(_focusImpactor ? "Bolide" : "Ranger")} (T)");
        if (_player.Mode == VesselMode.Landed)
        {
            ImGui.Text($"LANDED — touchdown {_player.TouchdownSpeed:N1} m/s");
        }
        else
        {
            OrbitalState state = _player.ParentRelativeState(t);
            ImGui.Text($"altitude = {(state.Position.Length - _terra.Radius) / 1000.0:N1} km   " +
                       $"speed = {state.Velocity.Length:N0} m/s");
        }

        ImGui.SeparatorText("Time");
        ImGui.Text($"warp = {_warp.Factor:N0}x requested, {_appliedWarp:N0}x applied" +
                   (_appliedWarp < _warp.Factor
                       ? $"  (physics clamp: {SimulationModeController.MaxPhysicsWarpFactor}x)"
                       : ""));
        ImGui.Text($"t = {t.ToString("R", CultureInfo.InvariantCulture)} s   " +
                   $"AutoModeSwitching = {_controller.AutoModeSwitching} (A)");

        if (_simError is { } simError)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, ErrorColor);
            ImGui.TextWrapped($"sim: {simError}");
            ImGui.PopStyleColor();
        }

        ImGui.SeparatorText("Status");
        ImGui.TextWrapped(_status);

        ImGui.SeparatorText("Acceptance");
        ImGui.TextWrapped(
            "13a: impact -> crater -> land in it. Keys: , . / warp   V reset view   " +
            "C context orbits   T target view (Bolide/Ranger)   G teleport Ranger onto " +
            "the newest crater (falls in and lands automatically)   A auto mode switching   " +
            "Esc quit.");
        ImGui.End();
    }

    public void Shutdown()
    {
        _lodSphere?.Dispose();
        _sphereMesh?.Dispose();
        _cubeMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }
}
