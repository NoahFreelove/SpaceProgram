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

namespace Demo.Phase3;

/// <summary>
/// Phase 3 demo: KSP-style map view of the Phase 2 system. Orbit polylines
/// in camera-relative space (uniform-in-E sampling — dense at periapsis),
/// map camera zooming from vessel scale to full-system scale, focus
/// switching (Tab / buttons), body labels and Ap/Pe markers in screen space.
/// The acceptance vessel "Eccentra" flies e = 0.95 around Terra — zoom to
/// its periapsis and look for segmentation; zoom out to the full system and
/// look for line wobble.
/// </summary>
public sealed class Phase3App : IEngineApp
{
    /// <summary>A focus target; orbit fields are null for the root body
    /// (no orbit line to draw).</summary>
    private sealed record Focusable(
        string Name, Func<double, Vec3d> Position, double ViewDistance,
        OrbitalElements? Orbit = null, Func<double, Vec3d>? ParentPosition = null,
        Vec3d[]? OrbitLoop = null, Vector4 OrbitColor = default);

    private const double VerticalFovRadians = Math.PI / 3.0;

    private readonly WindowLoop _loop;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly TimeWarp _warp = new();
    private readonly StarSystem _system;
    private readonly Vessel _pioneer;
    private readonly Vessel _eccentra;
    private readonly MapCamera _camera = new(initialDistance: 5e11);

    private readonly List<Focusable> _focusables = [];
    private Vec3d[] _scratch = new Vec3d[4096];

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private Mesh? _sphereMesh;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;
    private double _renderTime;
    private int _focusIndex;
    private int _framebufferHeight = 1080;

    public Phase3App(WindowLoop loop)
    {
        _loop = loop;
        _system = StarSystem.LoadFromJsonFile(
            Path.Combine(AppContext.BaseDirectory, "system.json"));

        CelestialBody terra = _system["Terra"];
        _pioneer = new Vessel("Pioneer", terra, new OrbitalElements(
            6.771e6, 0.01, 0.9, 0.3, 0.7, 0.0, 0.0, terra.GravitationalParameter));

        // THE acceptance orbit: e = 0.95, periapsis ~130 km above Terra.
        _eccentra = new Vessel("Eccentra", terra, new OrbitalElements(
            1.3e8, 0.95, 0.42, 1.0, 2.4, 3.14, 0.0, terra.GravitationalParameter));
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

        // Orbit shapes are immutable on rails: sample once, cache in each
        // Focusable. The focused orbit alone swaps in a per-frame local arc
        // at close zoom (UAT-1) — see the orbit-line loop in Render.
        _focusables.Add(new Focusable("Eccentra (e=0.95)", _eccentra.AbsolutePosition, 3e8,
            _eccentra.Orbit, _eccentra.Parent.AbsolutePosition,
            OrbitSampler.SamplePositions(_eccentra.Orbit, 1024), new Vector4(0.95f, 0.35f, 0.30f, 1f)));
        _focusables.Add(new Focusable("Pioneer", _pioneer.AbsolutePosition, 3e7,
            _pioneer.Orbit, _pioneer.Parent.AbsolutePosition,
            OrbitSampler.SamplePositions(_pioneer.Orbit, 512), new Vector4(0.9f, 0.9f, 0.9f, 1f)));
        foreach (CelestialBody body in _system.Bodies)
            _focusables.Add(new Focusable(body.Name, body.AbsolutePosition, body.Radius * 8.0,
                body.Orbit, body.Parent is { } parent ? parent.AbsolutePosition : null,
                body.Orbit is { } orbit ? OrbitSampler.SamplePositions(orbit, 512) : null,
                BodyLineColor(body.Name)));
        Focus(0);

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
            case Key.Tab: Focus((_focusIndex + 1) % _focusables.Count); break;
        }
    }

    private void Focus(int index)
    {
        _focusIndex = index;
        _camera.Distance = _focusables[index].ViewDistance;
    }

    public void FixedTick() => _clock.Advance(_warp.Factor);

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _camera.Update(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        _renderTime = _clock.CurrentSeconds + alpha * _warp.Factor * _clock.FixedDeltaTime;
        double t = _renderTime;
        _camera.FocusPoint = _focusables[_focusIndex].Position(t);

        var camera = new CameraState(
            _camera.Position, _camera.Orientation,
            VerticalFovRadians: VerticalFovRadians, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, _system.Root.AbsolutePosition(t)));

        DrawBodies(_system.Root, t);

        // Orbit lines: cached parent-relative shape + live parent position.
        // UAT-1: once the FOCUSED orbit's cached-loop chord sagitta would
        // exceed a quarter pixel at the current zoom, swap in a loop with a
        // dense local arc spliced around the object's current anomaly — the
        // object then sits exactly ON its drawn line at any zoom.
        for (int i = 0; i < _focusables.Count; i++)
        {
            Focusable focusable = _focusables[i];
            if (focusable.Orbit is not { } orbit || focusable.OrbitLoop is not { } loop)
                continue;
            Vec3d parentPosition = focusable.ParentPosition!(t);
            if (i == _focusIndex && QuarterPixelSagittaBudget(orbit, loop.Length) is { } budget)
            {
                double anomaly = KeplerSolver.SolveEccentricAnomaly(
                    orbit.MeanAnomalyAt(t), orbit.Eccentricity);
                DrawOrbit(OrbitSampler.SamplePositionsWithLocalArc(orbit, loop, anomaly, budget),
                    parentPosition, focusable.OrbitColor);
            }
            else
            {
                DrawOrbit(loop, parentPosition, focusable.OrbitColor);
            }
        }

        _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.9f, 0.9f, 0.9f, 1f)),
            new WorldTransform(_pioneer.AbsolutePosition(t), QuatD.Identity, 1.0));
        _renderer.Draw(_cubeMesh!, Material.Lambert(new Vector4(0.95f, 0.35f, 0.30f, 1f)),
            new WorldTransform(_eccentra.AbsolutePosition(t), QuatD.Identity, 1.0));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawLabels(t);
        DrawOverlay(t);
        _imgui.Render();
    }

    private void DrawBodies(CelestialBody body, double t)
    {
        Material material = body.Parent is null
            ? Material.Unlit(new Vector4(1.0f, 0.93f, 0.75f, 1f))
            : Material.Lambert(BodyLineColor(body.Name) with { W = 1f });
        _renderer!.Draw(_sphereMesh!, material,
            new WorldTransform(body.AbsolutePosition(t), QuatD.Identity, body.Radius));
        foreach (CelestialBody child in body.Children)
            DrawBodies(child, t);
    }

    /// <summary>Quarter-pixel sagitta budget (meters) at the current zoom,
    /// or null while the cached loop's own worst chord sagitta (a·ΔE²/8,
    /// PRECISION.md §21) is already below it — the cheap always-cached
    /// path.</summary>
    private double? QuarterPixelSagittaBudget(in OrbitalElements orbit, int loopPointCount)
    {
        double segment = 2.0 * Math.PI / loopPointCount;
        double worstSagitta = orbit.SemiMajorAxis * segment * segment / 8.0;
        double budget = 0.25 * _camera.Distance * VerticalFovRadians / Math.Max(1, _framebufferHeight);
        return worstSagitta > budget ? budget : null;
    }

    private void DrawOrbit(Vec3d[] parentRelativeShape, Vec3d parentAbsolute, Vector4 color)
    {
        if (_scratch.Length < parentRelativeShape.Length)
            _scratch = new Vec3d[Math.Max(parentRelativeShape.Length, _scratch.Length * 2)];
        Span<Vec3d> points = _scratch.AsSpan(0, parentRelativeShape.Length);
        for (int i = 0; i < parentRelativeShape.Length; i++)
            points[i] = parentAbsolute + parentRelativeShape[i];
        _renderer!.DrawPolyline(points, color, closeLoop: true);
    }

    private static Vector4 BodyLineColor(string name) => name switch
    {
        "Hermia" => new Vector4(0.55f, 0.52f, 0.48f, 1f),
        "Terra" => new Vector4(0.25f, 0.50f, 0.95f, 1f),
        "Luna" => new Vector4(0.62f, 0.62f, 0.60f, 1f),
        "Ares" => new Vector4(0.80f, 0.45f, 0.28f, 1f),
        "Zeus" => new Vector4(0.80f, 0.70f, 0.50f, 1f),
        "Io-like" => new Vector4(0.85f, 0.80f, 0.45f, 1f),
        _ => new Vector4(0.6f, 0.6f, 0.6f, 1f),
    };

    private void DrawLabels(double t)
    {
        ImDrawListPtr drawList = ImGui.GetForegroundDrawList();
        foreach (CelestialBody body in _system.Bodies)
            Label(drawList, body.AbsolutePosition(t), body.Name, 0xFFE0E0E0);
        Label(drawList, _pioneer.AbsolutePosition(t), "Pioneer", 0xFFFFFFFF);
        Label(drawList, _eccentra.AbsolutePosition(t), "Eccentra", 0xFF5060F0);

        // Ap/Pe markers for the focused vessel's orbit (screen-space).
        Vessel? focused = _focusIndex switch { 0 => _eccentra, 1 => _pioneer, _ => null };
        if (focused is not null)
        {
            Vec3d parentPos = focused.Parent.AbsolutePosition(t);
            Vec3d pe = parentPos + OrbitalMechanics.PositionAtEccentricAnomaly(focused.Orbit, 0.0);
            Vec3d ap = parentPos + OrbitalMechanics.PositionAtEccentricAnomaly(focused.Orbit, Math.PI);
            Marker(drawList, pe, "Pe", 0xFF40C0FF);
            Marker(drawList, ap, "Ap", 0xFFFF9040);
        }
    }

    // TryProjectToScreen yields FRAMEBUFFER pixels; ImGui draw lists take
    // WINDOW units — convert or labels drift off their objects on scaled
    // displays (UAT-2).
    private void Label(ImDrawListPtr drawList, in Vec3d worldPos, string text, uint abgr)
    {
        if (_renderer!.TryProjectToScreen(worldPos, out Vector2 fbPx))
        {
            Vector2 px = _imgui!.FramebufferToOverlay(fbPx);
            drawList.AddText(new Vector2(px.X + 8f, px.Y - 6f), abgr, text);
        }
    }

    private void Marker(ImDrawListPtr drawList, in Vec3d worldPos, string text, uint abgr)
    {
        if (_renderer!.TryProjectToScreen(worldPos, out Vector2 fbPx))
        {
            Vector2 px = _imgui!.FramebufferToOverlay(fbPx);
            drawList.AddCircleFilled(px, 4f, abgr);
            drawList.AddText(new Vector2(px.X + 7f, px.Y + 3f), abgr, text);
        }
    }

    private void DrawOverlay(double t)
    {
        ImGui.Begin("Phase 3 — map view");
        ImGui.Text($"warp = {_warp.Factor:N0}x   ( , . / )   tick = {_clock.TickCount:N0}");
        ImGui.Text($"t = {t.ToString("R", CultureInfo.InvariantCulture)} s");
        ImGui.Text($"zoom = {_camera.Distance:0.###e0} m   draws = {_renderer!.Stats.DrawCalls}");

        ImGui.SeparatorText("Focus (Tab cycles)");
        for (int i = 0; i < _focusables.Count; i++)
        {
            bool selected = i == _focusIndex;
            if (ImGui.RadioButton(_focusables[i].Name, selected) && !selected)
                Focus(i);
        }

        ImGui.SeparatorText("Acceptance checklist");
        ImGui.TextWrapped("1. Focus Eccentra, zoom to its periapsis: the red " +
            "e=0.95 line must stay a smooth curve (no segments).");
        ImGui.TextWrapped("2. Zoom out to the full system: all orbit lines " +
            "must be pixel-stable (no wobble) while dragging the view.");
        ImGui.Text("RMB drag: rotate   scroll: zoom   Esc: quit");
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
