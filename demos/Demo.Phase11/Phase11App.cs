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

namespace Demo.Phase11;

/// <summary>
/// Phase 11 demo — the system-authoring sandbox. The demo OWNS its two JSON
/// files and, in a repo run, reads the SOURCE copies under
/// <c>demos/Demo.Phase11/</c> (see <c>ResolvePath</c>): edit
/// <c>system.json</c> in any text editor, press <c>R</c>, and the scene
/// rebuilds from disk without a restart or a rebuild. Press
/// <c>B</c> to swap in <c>system-broken.json</c>, which trips every content
/// error rule the validator has (21 error lines across 20 distinct rules —
/// json-syntax is the one rule a parseable file cannot carry) plus every
/// warning rule (6 warning lines across 3 distinct rules): the report panel
/// turns red, the offending body path and rule id are named on each line,
/// and the PREVIOUS scene keeps rendering — a refused file never leaves the
/// author staring at an empty window.
/// </summary>
/// <remarks>
/// The vessel "Wayfarer" is placed by a deterministic rule (first body whose
/// parent is not the root, else the root's first child) on an ellipse whose
/// apoapsis is 1.2x that body's SOI, so warping up walks it out of the SOI —
/// and the orbit context (Demo.Common.FlightOrbitContext) re-derives itself
/// live at the handoff. Camera is the map camera, same controls as Phases
/// 3/4/7. All world positions here are Vec3d; the single camera-relative
/// conversion inside the renderer is the only place floats meet the world
/// (Invariant 2).
/// </remarks>
public sealed class Phase11App : IEngineApp
{
    private const string GoodFile = "system.json";
    private const string BrokenFile = "system-broken.json";
    private const double VerticalFovRadians = Math.PI / 3.0;
    private const int OrbitLinePoints = 512;

    /// <summary>Where the SOURCE copies of the two JSON files live, relative
    /// to a repo root. <see cref="ResolvePath"/> prefers them over the build
    /// output so the file Noah edits in his editor is the file R reloads.</summary>
    private static readonly string SourceRelativeDirectory =
        Path.Combine("demos", "Demo.Phase11");

    private static readonly Vector4 ErrorColor = new(1.00f, 0.38f, 0.32f, 1f);
    private static readonly Vector4 WarningColor = new(1.00f, 0.82f, 0.30f, 1f);
    private static readonly Vector4 OkColor = new(0.45f, 0.90f, 0.50f, 1f);
    private static readonly Vector4 MutedColor = new(0.62f, 0.62f, 0.68f, 1f);
    private static readonly Vector4 SunTint = new(1.00f, 0.93f, 0.75f, 1f);
    private static readonly Vector4 DefaultBodyTint = new(0.50f, 0.55f, 0.60f, 1f);
    private static readonly Vector4 VesselOrbitColor = new(0.95f, 0.35f, 0.30f, 1f);
    private const uint VesselMarkerColor = 0xFFFFE030;   // ImGui ABGR

    /// <summary>One rebuilt world. Nullable at the app level and replaced
    /// WHOLESALE by a clean reload — a refused file leaves the previous
    /// instance untouched, which is what keeps the last good scene on
    /// screen while the report explains the new one.</summary>
    private sealed class Scene(
        StarSystem system, SimulationModeController controller, Vessel? vessel,
        IReadOnlyDictionary<string, BodyDisplay> display, double cameraDistance)
    {
        public StarSystem System { get; } = system;
        public SimulationModeController Controller { get; } = controller;
        public Vessel? Vessel { get; } = vessel;
        public IReadOnlyDictionary<string, BodyDisplay> Display { get; } = display;
        public double CameraDistance { get; } = cameraDistance;
        public List<ContextOrbit> Context { get; } = [];
    }

    private sealed record ContextOrbit(
        CelestialBody Body, OrbitalElements Orbit, Vec3d[] Loop, Vector4 Color);

    private readonly WindowLoop _loop;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly TimeWarp _warp = new();
    private readonly MapCamera _camera = new(1e8);

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private Mesh? _sphereMesh;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;
    private int _framebufferHeight = 1080;
    private long _appliedWarp = 1;

    private string _fileName = GoodFile;
    private string _resolvedPath = "";
    private bool _resolvedFromSource;
    private SystemValidationReport? _report;
    private string? _fileError;
    private string? _simError;
    private bool _keptPreviousScene;
    private int _reloadCount;
    private Scene? _scene;
    private CelestialBody? _lastVesselParent;
    private bool _showContext = true;

    // Vessel-conic cache, same shape as Phase4App.DrawVesselOrbit.
    private Vec3d[] _orbitLine = [];
    private OrbitalElements _orbitLineElements;
    private CelestialBody? _orbitLineParent;
    private double _orbitLineMaxRadius;
    private Vec3d[] _scratch = new Vec3d[1024];

    public Phase11App(WindowLoop loop)
    {
        _loop = loop;
        Reload();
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
        _renderer.SetStarfield(new StarfieldOptions(Seed: 20260802, StarCount: 6144));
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
            case Key.R: Reload(); break;
            case Key.B:
                _fileName = _fileName == GoodFile ? BrokenFile : GoodFile;
                Reload();
                break;
        }
    }

    // ---------------------------------------------------------------- reload

    /// <summary>Which copy of <paramref name="fileName"/> this run edits.
    /// Walks up from the build output looking for <c>demos/Demo.Phase11/</c>
    /// — in a repo run that finds the SOURCE file, so editing the one under
    /// version control and pressing R actually does something. A published
    /// or relocated build finds nothing and falls back to the copy beside
    /// the executable, which is the only file it has.</summary>
    private static (string Path, bool FromSource) ResolvePath(string fileName)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(
                directory.FullName, SourceRelativeDirectory, fileName);
            if (File.Exists(candidate))
                return (Path.GetFullPath(candidate), true);
        }
        return (Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, fileName)), false);
    }

    /// <summary>Re-reads the current file from disk and validates it. On a
    /// clean report the scene is rebuilt; on ANY error the scene is left
    /// exactly as it was and the report alone changes (ratified decision 1:
    /// errors refuse the file, warnings never do).</summary>
    private void Reload()
    {
        _reloadCount++;
        (string path, _resolvedFromSource) = ResolvePath(_fileName);
        _resolvedPath = path;

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _report = null;
            _fileError = e.Message;
            _keptPreviousScene = _scene is not null;
            return;
        }

        _fileError = null;
        _report = StarSystem.Validate(text);
        if (_report.HasErrors)
        {
            _keptPreviousScene = _scene is not null;
            return;
        }

        try
        {
            BuildScene(path);
            _keptPreviousScene = false;
        }
        catch (Exception e) when (
            e is InvalidDataException or ArgumentException or KeyNotFoundException)
        {
            // Should be unreachable — a validator-clean file constructs — but
            // an authoring sandbox is exactly where an escaped case would show
            // up, and losing the scene to an unhandled throw would be the
            // worst possible answer.
            _fileError = e.Message;
            _keptPreviousScene = _scene is not null;
        }
    }

    private void BuildScene(string path)
    {
        StarSystem system = StarSystem.LoadFromJsonFile(path);
        // Display fields (tint/texture) come from the SAME file, read by the
        // demo-side reader: the sim loader ignores them by design (§7).
        IReadOnlyDictionary<string, BodyDisplay> display = SystemDisplay.Load(path);
        var controller = new SimulationModeController(_clock);

        Vessel? vessel = null;
        double cameraDistance = system.Root.Radius * 8.0;
        if (HomeBody(system) is { } home && double.IsFinite(home.SoiRadius))
        {
            // Apoapsis at 1.2x the home body's SOI: warp up and Wayfarer
            // leaves, so the SOI handoff and the context re-derivation that
            // follows it are watchable rather than theoretical.
            double apoapsis = 1.2 * home.SoiRadius;
            double periapsis = Math.Min(
                Math.Max(home.PhysicsExitRadius * 1.2, home.Radius * 1.5), apoapsis * 0.5);
            vessel = new Vessel("Wayfarer", home, new OrbitalElements(
                    SemiMajorAxis: 0.5 * (periapsis + apoapsis),
                    Eccentricity: (apoapsis - periapsis) / (apoapsis + periapsis),
                    Inclination: 0.35,
                    LongitudeOfAscendingNode: 0.0,
                    ArgumentOfPeriapsis: 0.0,
                    MeanAnomalyAtEpoch: 0.0,
                    EpochSeconds: _clock.CurrentSeconds,
                    GravitationalParameter: home.GravitationalParameter),
                massKg: 1500.0);
            controller.Register(vessel);
            cameraDistance = apoapsis * 2.5;
        }

        _scene = new Scene(system, controller, vessel, display, cameraDistance);
        _lastVesselParent = null;    // forces the context rebuild next frame
        _orbitLineParent = null;     // and the vessel-conic cache
        ResetView();
    }

    /// <summary>The deterministic home-body rule: the first body in document
    /// order whose parent is NOT the root (a moon — the interesting case,
    /// because its parent's other children make a non-trivial context set),
    /// else the root's first child, else none.</summary>
    private static CelestialBody? HomeBody(StarSystem system)
    {
        CelestialBody root = system.Root;
        foreach (CelestialBody body in Descendants(root))
            if (!ReferenceEquals(body.Parent, root))
                return body;
        return root.Children.Count > 0 ? root.Children[0] : null;
    }

    private static IEnumerable<CelestialBody> Descendants(CelestialBody body)
    {
        foreach (CelestialBody child in body.Children)
        {
            yield return child;
            foreach (CelestialBody grandchild in Descendants(child))
                yield return grandchild;
        }
    }

    private void ResetView()
    {
        _camera.Distance = _scene?.CameraDistance ?? 1e8;
        _camera.YawRadians = 0.0;
        _camera.PitchRadians = -1.1;
    }

    // ------------------------------------------------------------- sim/frame

    public void FixedTick()
    {
        if (_scene is null)
        {
            _clock.Advance(_warp.Factor);
            return;
        }
        try
        {
            _appliedWarp = _scene.Controller.Advance(_warp.Factor);
            _simError = null;
        }
        catch (InvalidOperationException e)
        {
            // The controller fails loud; chunks it already committed in this
            // call STAND (§30 — only the failing ≤4-tick chunk is discarded).
            // The sandbox keeps flying rather than taking the window down,
            // but it says so: a recurring throw would otherwise be
            // indistinguishable from a frozen clock.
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
        Scene? scene = _scene;

        Vec3d origin = scene?.System.Root.AbsolutePosition(t) ?? Vec3d.Zero;
        Vec3d? vesselPosition = null;
        if (scene is not null)
        {
            RefreshContext(scene);
            if (scene.Vessel is { } vessel)
                vesselPosition = VesselRenderPosition(vessel, t, alpha);
            _camera.FocusPoint = vesselPosition
                ?? HomeBody(scene.System)?.AbsolutePosition(t) ?? origin;
        }

        var camera = new CameraState(
            _camera.Position, _camera.Orientation,
            VerticalFovRadians: VerticalFovRadians, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, origin));

        if (scene is not null)
        {
            DrawBodies(scene, scene.System.Root, t);
            if (_showContext)
            {
                DrawVesselOrbit(scene, t);
                DrawContextOrbits(scene, t);
            }
            if (vesselPosition is { } position)
                _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.95f, 0.85f, 0.20f, 1f)),
                    new WorldTransform(position, QuatD.Identity, 1.0));
        }

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        if (scene is not null)
            DrawLabels(scene, t, vesselPosition);
        DrawReportPanel(scene, t);
        _imgui.Render();
    }

    private static Vec3d VesselRenderPosition(Vessel vessel, double t, double alpha) =>
        vessel.Mode == VesselMode.Physics
            ? vessel.Parent.AbsolutePosition(t) + vessel.InterpolatedPhysicsPosition(alpha)
            : vessel.AbsolutePosition(t);

    // --------------------------------------------------------------- drawing

    private void DrawBodies(Scene scene, CelestialBody body, double t)
    {
        Vector4 tint = TintOf(scene, body.Name,
            body.Parent is null ? SunTint : DefaultBodyTint);
        Material material = body.Parent is null
            ? Material.Unlit(tint)
            : Material.Lambert(tint);
        _renderer!.Draw(_sphereMesh!, material,
            new WorldTransform(body.AbsolutePosition(t), QuatD.Identity, body.Radius));
        foreach (CelestialBody child in body.Children)
            DrawBodies(scene, child, t);
    }

    private static Vector4 TintOf(Scene scene, string name, Vector4 fallback) =>
        scene.Display.TryGetValue(name, out BodyDisplay? display) && display.Tint is { } tint
            ? new Vector4(tint, 1f)
            : fallback;

    /// <summary>Re-derives the orbit context whenever the vessel changes SOI
    /// parent — the single trigger the Phase 11 rule asks for. Shapes are
    /// sampled once here, not per frame: rails orbits are immutable.</summary>
    private void RefreshContext(Scene scene)
    {
        if (scene.Vessel is not { } vessel || ReferenceEquals(vessel.Parent, _lastVesselParent))
            return;

        _lastVesselParent = vessel.Parent;
        scene.Context.Clear();
        foreach (CelestialBody body in FlightOrbitContext.BodiesInContext(vessel.Parent))
        {
            if (body.Orbit is not { } orbit)
                continue;
            scene.Context.Add(new ContextOrbit(body, orbit,
                OrbitSampler.SamplePositions(orbit, OrbitLinePoints),
                TintOf(scene, body.Name, DefaultBodyTint)));
        }
    }

    private void DrawContextOrbits(Scene scene, double t)
    {
        foreach (ContextOrbit entry in scene.Context)
        {
            Vec3d[] shape = entry.Loop;
            if (QuarterPixelSagittaBudget(entry.Orbit, shape.Length) is { } budget)
                shape = OrbitSampler.SamplePositionsWithLocalArc(entry.Orbit, shape,
                    KeplerSolver.SolveEccentricAnomaly(
                        entry.Orbit.MeanAnomalyAt(t), entry.Orbit.Eccentricity),
                    budget);
            DrawShape(shape, entry.Body.Parent!.AbsolutePosition(t), entry.Color, closeLoop: true);
        }
    }

    /// <summary>Vessel conic, cached and spliced exactly as
    /// <c>Phase4App.DrawVesselOrbit</c> does (both regimes — an SOI handoff
    /// can hand the vessel a hyperbolic leg).</summary>
    private void DrawVesselOrbit(Scene scene, double t)
    {
        if (scene.Vessel is not { } vessel || DisplayElements(vessel, t) is not { } elements)
            return;

        if (!ReferenceEquals(_orbitLineParent, vessel.Parent) || elements != _orbitLineElements)
        {
            _orbitLineElements = elements;
            _orbitLineParent = vessel.Parent;
            _orbitLineMaxRadius = vessel.Parent.SoiRadius is double.PositiveInfinity
                ? elements.PeriapsisRadius * 50.0
                : vessel.Parent.SoiRadius;
            _orbitLine = elements.IsHyperbolic
                ? OrbitSampler.SamplePositions(elements, OrbitLinePoints, _orbitLineMaxRadius)
                : OrbitSampler.SamplePositions(elements, OrbitLinePoints);
        }

        Vec3d[] shape = _orbitLine;
        double budget = 0.25 * _camera.Distance * VerticalFovRadians / Math.Max(1, _framebufferHeight);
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

        DrawShape(shape, vessel.Parent.AbsolutePosition(t), VesselOrbitColor,
            closeLoop: !elements.IsHyperbolic);
    }

    private static OrbitalElements? DisplayElements(Vessel vessel, double t)
    {
        if (vessel.Mode != VesselMode.Physics)
            return vessel.Orbit;
        try
        {
            return OrbitalMechanics.FromStateVectors(
                vessel.PhysicsPosition, vessel.PhysicsVelocity,
                vessel.Parent.GravitationalParameter, t);
        }
        catch (InvalidOperationException) { return null; }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Quarter-pixel sagitta budget (meters) at the current zoom, or
    /// null while the cached loop is already finer than that (PRECISION.md
    /// §21 — same test Phase 3 and Phase 4 use).</summary>
    private double? QuarterPixelSagittaBudget(in OrbitalElements orbit, int loopPointCount)
    {
        double segment = 2.0 * Math.PI / loopPointCount;
        double worstSagitta = orbit.SemiMajorAxis * segment * segment / 8.0;
        double budget = 0.25 * _camera.Distance * VerticalFovRadians / Math.Max(1, _framebufferHeight);
        return worstSagitta > budget ? budget : null;
    }

    /// <summary>Worst chord sagitta of the cached line: a·dE²/8 for a loop,
    /// the outermost-|H| curvature bound for a hyperbolic strip
    /// (PRECISION.md §21 and §27).</summary>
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

    /// <summary>Composes a parent-relative shape onto its parent's absolute
    /// position IN DOUBLES and hands the result to the renderer, which owns
    /// the one camera-relative conversion (Invariant 2).</summary>
    private void DrawShape(Vec3d[] parentRelativeShape, Vec3d parentAbsolute, Vector4 color, bool closeLoop)
    {
        if (_scratch.Length < parentRelativeShape.Length)
            _scratch = new Vec3d[Math.Max(parentRelativeShape.Length, _scratch.Length * 2)];
        Span<Vec3d> points = _scratch.AsSpan(0, parentRelativeShape.Length);
        for (int i = 0; i < parentRelativeShape.Length; i++)
            points[i] = parentAbsolute + parentRelativeShape[i];
        _renderer!.DrawPolyline(points, color, closeLoop);
    }

    // ---------------------------------------------------------------- overlay

    private void DrawLabels(Scene scene, double t, Vec3d? vesselPosition)
    {
        ImDrawListPtr drawList = ImGui.GetForegroundDrawList();
        LabelBodies(scene.System.Root, t, drawList);

        if (vesselPosition is { } position && scene.Vessel is { } vessel &&
            TryProject(position, out Vector2 px))
        {
            drawList.AddCircle(px, 9f, VesselMarkerColor, 0, 2f);
            drawList.AddText(new Vector2(px.X + 12f, px.Y - 6f), VesselMarkerColor, vessel.Name);
        }
    }

    private void LabelBodies(CelestialBody body, double t, ImDrawListPtr drawList)
    {
        if (TryProject(body.AbsolutePosition(t), out Vector2 px))
            drawList.AddText(new Vector2(px.X + 8f, px.Y - 6f), 0xFFE0E0E0, body.Name);
        foreach (CelestialBody child in body.Children)
            LabelBodies(child, t, drawList);
    }

    // TryProjectToScreen yields FRAMEBUFFER pixels; ImGui draw lists take
    // WINDOW units — convert, or labels drift on scaled displays (UAT-2).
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

    /// <summary>The validation report, one line per issue. The demo formats
    /// the issues itself (Severity/BodyPath/Rule/Message are the public
    /// surface) so each line can be colored by severity; the report's own
    /// ToString formats the same fields unstyled, by hand-kept convention,
    /// not a guaranteed byte-identical match — a multi-line json-syntax
    /// Message (JsonException text can itself contain newlines) makes any
    /// Split-based equivalence check between the two unsafe.</summary>
    private static string FormatIssue(in ValidationIssue issue) =>
        $"{(issue.Severity == ValidationSeverity.Error ? "ERROR" : "WARNING")} " +
        $"{(issue.BodyPath.Length == 0 ? "(file)" : issue.BodyPath)} — {issue.Message} [{issue.Rule}]";

    /// <summary>"CO2 96.5% / N2 3.5%" — composed straight from the AUTHORED
    /// <see cref="AtmosphereSpecies"/> fractions, document order, one
    /// decimal place trimmed of trailing zeros. Trace species get more
    /// precision instead of collapsing to a lie: "0.#" alone rendered
    /// anything under 0.05 mol% as "0%", indistinguishable from a species
    /// that is not there — and trace constituents (real Venus carries SO2
    /// at ~150 ppm) are exactly what the eleven-gas preset table exists to
    /// support (adversarial review wf_42fa8434, dropped finding D4). Below
    /// 1%, three decimals (150 ppm reads "0.015%"); below 10 ppm — where
    /// even that would round to "0" — the honest "&lt;0.001%".</summary>
    private static string SpeciesTag(IReadOnlyList<AtmosphereSpecies> species)
    {
        var parts = new List<string>(species.Count);
        foreach (AtmosphereSpecies s in species)
        {
            double percent = s.MolarFraction * 100.0;
            string shown = percent >= 1.0 ? percent.ToString("0.#")
                : percent >= 0.001 ? percent.ToString("0.###")
                : "<0.001";
            parts.Add($"{s.Name} {shown}%");
        }
        return string.Join(" / ", parts);
    }

    private void DrawReportPanel(Scene? scene, double t)
    {
        ImGui.Begin($"System — {_fileName}");

        // Which file is live is never a guess: the resolved absolute path is
        // on screen, and it says whether it came from the source tree or the
        // build output.
        ImGui.Text(_resolvedPath);
        ImGui.Text(_resolvedFromSource
            ? "(source tree — edit this file and press R)"
            : "(build output — no source copy found beside it)");
        ImGui.Text("R: reload · B: toggle broken file");
        ImGui.Separator();

        if (_fileError is { } fileError)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, ErrorColor);
            ImGui.TextWrapped($"ERROR (file) — {fileError}");
            ImGui.PopStyleColor();
        }
        else if (_report is { } report)
        {
            // Gate the green line on !HasErrors, not on "no issues at all":
            // a warnings-only file LOADS, and saying nothing positive about
            // it would misreport a successful rebuild as a failed one. The
            // warnings then print underneath it.
            if (!report.HasErrors)
            {
                int warnings = report.Issues.Count;
                ImGui.PushStyleColor(ImGuiCol.Text, OkColor);
                ImGui.TextWrapped(
                    $"system definition valid ({scene?.System.Bodies.Count ?? 0} bodies)" +
                    (warnings == 0 ? "." : $" — {warnings} warning(s) below."));
                ImGui.PopStyleColor();
            }
            foreach (ValidationIssue issue in report.Issues)
            {
                ImGui.PushStyleColor(ImGuiCol.Text,
                    issue.Severity == ValidationSeverity.Error ? ErrorColor : WarningColor);
                ImGui.TextWrapped(FormatIssue(issue));
                ImGui.PopStyleColor();
            }

            // Phase 12 §7: one line per loaded body with a physical-form
            // atmosphere. Prints ONLY stored/authored values — the derived
            // (ρ0, H) already sit on AtmosphereModel from the loader, and
            // the species percents come straight from AtmosphereSpecies —
            // nothing here is recomputed, so the readout can never drift
            // from what BuildAtmosphere actually derived.
            if (!report.HasErrors && scene is not null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, MutedColor);
                foreach (CelestialBody body in scene.System.Bodies)
                {
                    if (body.AtmosphereSpecies is not { } species || body.Atmosphere is not { } model)
                        continue;
                    ImGui.TextWrapped(
                        $"{body.Name} derived: ρ0 = {model.SeaLevelDensity:G6} kg/m³ · " +
                        $"H = {model.ScaleHeight:G6} m — species: {SpeciesTag(species)}");
                }
                ImGui.PopStyleColor();
            }
        }

        if (_simError is { } simError)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, ErrorColor);
            ImGui.TextWrapped($"sim: {simError}");
            ImGui.PopStyleColor();
        }

        if (_keptPreviousScene)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, WarningColor);
            ImGui.TextWrapped("the file was refused — the PREVIOUS scene is still on screen; " +
                              "fix the lines above and press R");
            ImGui.PopStyleColor();
        }

        ImGui.SeparatorText("Scene");
        if (scene is null)
        {
            ImGui.TextWrapped("no scene has ever loaded — nothing to draw yet");
        }
        else
        {
            ImGui.Text($"bodies = {scene.System.Bodies.Count}   root = {scene.System.Root.Name}" +
                       $"   reloads = {_reloadCount}");
            if (scene.Vessel is { } vessel)
            {
                OrbitalState state = vessel.ParentRelativeState(t);
                ImGui.Text($"{vessel.Name}: SOI = {vessel.Parent.Name}   mode = {vessel.Mode}");
                ImGui.Text($"alt = {(state.Position.Length - vessel.Parent.Radius) / 1000.0:N0} km" +
                           $"   |v| = {state.Velocity.Length:N1} m/s");
                if (DisplayElements(vessel, t) is { } elements)
                    ImGui.Text($"a = {elements.SemiMajorAxis:N0} m   e = {elements.Eccentricity:0.00000}");
            }
            else
            {
                ImGui.Text("no vessel: the system has no body below the root");
            }

            ImGui.Checkbox("Orbit context", ref _showContext);
            ImGui.SameLine();
            ImGui.Text(scene.Context.Count == 0
                ? "(no context orbits)"
                : $"({scene.Context.Count} orbit(s): {string.Join(", ", ContextNames(scene))})");
        }

        ImGui.SeparatorText("Time");
        ImGui.Text($"warp = {_warp.Factor:N0}x requested, {_appliedWarp:N0}x applied");
        ImGui.Text($"t = {t.ToString("R", CultureInfo.InvariantCulture)} s   tick = {_clock.TickCount:N0}");

        ImGui.SeparatorText("Controls");
        ImGui.Text("RMB drag: rotate   scroll: zoom   V: reset view   C: orbit context");
        ImGui.Text("R: reload file   B: toggle system.json / system-broken.json");
        ImGui.Text(", . / : warp   Esc: quit");

        ImGui.SeparatorText("Acceptance script");
        ImGui.TextWrapped("1. The demo owns its two JSON files, and in a repo run it reads the " +
            "SOURCE copies — the exact path is printed at the top of this panel. Open that " +
            "system.json in an editor, change a tint or a semi-major " +
            "axis, save, press R — the scene rebuilds from disk. 2. Break it: delete a brace and " +
            "press R for the json-syntax line, or set a negative radius for radius-invalid. The " +
            "panel turns red, names the body path and the rule id, and the scene you were just " +
            "looking at is STILL on screen. 3. Press B for the prepared system-broken.json: every " +
            "content error rule fires at least once (21 error lines across 20 distinct rules), plus " +
            "6 warnings in yellow across 3 distinct rules (soi-exceeds-parent, periapsis-in-atmosphere, " +
            "sibling-soi-overlap x4 among the physical-form bodies' overlapping orbits). " +
            "4. Press B again, then R — clean, green, and the vessel is back. 5. Warp up with " +
            "'.': Wayfarer's apoapsis is 1.2x its home body's SOI, so it leaves — watch the SOI " +
            "readout flip and the drawn orbit context change with it.");
        ImGui.End();
    }

    private static IEnumerable<string> ContextNames(Scene scene)
    {
        foreach (ContextOrbit entry in scene.Context)
            yield return entry.Body.Name;
    }

    public void Shutdown()
    {
        _sphereMesh?.Dispose();
        _cubeMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }
}
