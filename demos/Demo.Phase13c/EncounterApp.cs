using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using Engine.Sim;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;
using Demo.Common;

namespace Demo.Phase13c;

internal sealed partial class EncounterApp(WindowLoop loop, string? scene = null, string? snapshot = null) : IEngineApp
{
    private Encounter _world = new();
    private readonly MapCamera _camera = new(2e6);
    private readonly Queue<Key> _commands = new();
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _ui;
    private Mesh? _sphere;
    private Mesh? _hazardMesh;
    private readonly Vector3[] _shipMarker = new Vector3[1];
    private readonly Vector3[] _hazardMarkers = new Vector3[BodyStateController.MaxDebrisParticles];
    private LodSphereRenderer? _surface;
    private IPlatformContext? _context;
    private double _frameDelta = .016;
    private long _warp = 1;
    private long _applied = 1;
    private bool _paused;
    private bool _shipFocus;
    private bool _rebuildSurface = true;
    private string? _error;
    private int _frames;
    private const string SavePath = "phase13c-save.json";
    public double FixedDeltaTime => .02;

    public void Initialize(IPlatformContext context)
    {
        _context = context;
        if (scene is not null)
        {
            if (scene is not ("approach" or "aftermath" or "sun" or "impact" or "eclipse" or "total-eclipse" or "hazards")) throw new ArgumentException("Unknown snapshot scene.");
            int target = scene is "aftermath" or "hazards" ? 4000 : scene == "impact" ? 3720 : 2000;
            while (_world.Clock.TickCount < target) _world.Advance(Math.Min(100, target - _world.Clock.TickCount));
            _paused = true;
            if (scene is "aftermath" or "impact" or "hazards") { _camera.Distance = 4e5; _camera.YawRadians = -Math.PI / 2; _camera.PitchRadians = -.3; }
        }
        if (scene is "sun" or "impact") _visual.LensFlare = true;
        if (scene == "sun") SetSunView(true);
        if (scene == "hazards") { _visual.Effects = false; _visual.ParticlePercent = 0; }
        if (scene is "eclipse" or "total-eclipse")
        {
            Vec3d sun = _world.System.Root.AbsolutePosition(_world.Clock.ToSeconds(new SimTime(_world.Clock.TickCount)));
            Vec3d planet = _world.System["A"].AbsolutePosition(_world.Clock.ToSeconds(new SimTime(_world.Clock.TickCount)));
            Vec3d away = (planet - sun).Normalized();
            Vec3d side = Vec3d.Cross(away, Vec3d.UnitY).Normalized();
            Vec3d offset = planet - sun + away * 8e6 + side * (scene == "eclipse" ? 140000 : 0);
            _camera.Distance = offset.Length;
            _camera.YawRadians = Math.Atan2(offset.X, offset.Z);
            _camera.PitchRadians = -Math.Asin(offset.Y / offset.Length);
            _visual.LensFlare = true;
        }
        if (context.IsHeadless) return;
        LoadVisualSettings();
        var fb = context.Window!.FramebufferSize;
        _renderer = new ForwardRenderer(context.Gl!, fb.X, fb.Y, _visual.Antialiasing ? 4 : 1, _visual.RenderScale);
        context.Window.FramebufferResize += size => _renderer.Resize(size.X, size.Y);
        _sphere = _renderer.CreateMesh(MeshGenerators.UvSphere(48, 24));
        _hazardMesh = _renderer.CreateMesh(MeshGenerators.UvSphere(8, 4));
        _renderer.SetStarfield(new StarfieldOptions(Seed: 20260930, StarCount: 4096));
        _ui = new ImGuiOverlay(context.Gl!, context.Window, context.Input!);
        if (scene is null)
        {
            _camera.Attach(context.Input!);
            foreach (var keyboard in context.Input!.Keyboards)
                keyboard.KeyDown += (_, key, _) => _commands.Enqueue(key);
        }
    }

    public void FixedTick()
    {
        try
        {
            while (_commands.TryDequeue(out var key))
            {
                switch (key)
                {
                    case Key.Escape: loop.RequestExit(); break;
                    case Key.Space: _paused = !_paused; break;
                    case Key.Period: _warp = Math.Min(1000000, _warp * 10); break;
                    case Key.Comma: _warp = Math.Max(1, _warp / 10); break;
                    case Key.T: if (_sunView) SetSunView(false); _shipFocus = !_shipFocus; break;
                    case Key.H:
                        if (_world.InterceptHazard()) { _shipFocus = true; _sunView = false; _camera.Distance = 5000; _paused = false; _warp = 1; }
                        break;
                    case Key.R: _world = new(); _rebuildSurface = true; _paused = false; break;
                    case Key.F5: File.WriteAllText(SavePath, _world.Save()); break;
                    case Key.F9: _world = Encounter.Load(File.ReadAllText(SavePath)); _rebuildSurface = true; break;
                }
            }
            bool wasResolved = _world.Resolved;
            int previousHits = _world.HazardHits;
            if (!_paused) _applied = _world.Advance(_warp);
            if (_world.Resolved != wasResolved) { _rebuildSurface = true; _warp = 1; }
            if (_world.HazardHits > previousHits) _paused = true;
            _error = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
        { _error = ex.Message; _paused = true; }
    }

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _frameDelta = frameDeltaSeconds;
        if (scene is null) _camera.Update(frameDeltaSeconds);
        SaveVisualPreferences(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        double time = _world.Clock.CurrentSeconds;
        var a = _world.System["A"];
        if (_rebuildSurface)
        {
            _surface?.Dispose();
            _surface = new LodSphereRenderer(_renderer!, new LodSphereGeometry(a.Radius,
                heightFunction: d => a.SurfaceRadiusAt(d) - a.Radius, heightAmplitude: 6000));
            _rebuildSurface = false;
        }
        Vec3d ship = _world.Ship.AbsolutePosition(time);
        _camera.FocusPoint = scene is "eclipse" or "total-eclipse" ? _world.System.Root.AbsolutePosition(time) : _sunView ? _world.System.Root.AbsolutePosition(time) + Vec3d.UnitX * (_world.System.Root.Radius * 1.5)
            : _shipFocus ? ship : a.AbsolutePosition(time);
        var camera = new CameraState(_camera.Position, _camera.Orientation, Math.PI / 3, .05);
        _renderer!.BeginFrame(new FrameContext(camera, Vec3d.Zero));
        foreach (var body in _world.System.Bodies)
        {
            if (ReferenceEquals(body, a)) continue;
            var color = body.Parent is null ? new Vector4(1, .9f, .7f, 1) : new Vector4(.95f, .3f, .12f, 1);
            _renderer.Draw(_sphere!, body.Parent is null ? Material.Unlit(color) : Material.Lambert(color),
                new WorldTransform(body.AbsolutePosition(time), QuatD.Identity, body.Radius));
        }
        _surface!.Draw(a.AbsolutePosition(time), QuatD.Identity, _camera.Position,
            _context!.Window!.FramebufferSize.Y / (Math.PI / 3),
            Material.LambertSurface(new Vector4(.25f, .55f, .85f, 1), a.Radius, pattern: .03f));
        _renderer.Draw(_sphere!, Material.Unlit(new Vector4(.3f, 1, .7f, 1)), new WorldTransform(ship, QuatD.Identity, Math.Max(1, _world.Ship.CollisionRadius)));
        int markerCount = 0;
        foreach (var field in _world.Bodies.DebrisFields)
            foreach (var particle in field.Particles)
            {
                Vec3d position = field.Parent.AbsolutePosition(time) + Encounter.HazardState(particle, time).Position;
                _renderer.Draw(_hazardMesh!, Material.Lambert(new Vector4(.65f, .8f, .85f, 1)),
                    new WorldTransform(position, QuatD.Identity, particle.RadiusMeters));
                _hazardMarkers[markerCount++] = CameraRelative.ToRenderPosition(position, _camera.Position);
            }
        if (_visual.OrbitLines) DrawOrbitComparison(a, time);
        DrawImpact(a, time);
        // Mandatory hazard markers are independent of cosmetic toggles/density.
        _renderer.DrawParticles(_hazardMarkers.AsSpan(0, markerCount), 7, new Vector4(.1f, 1, 1, 1));
        _shipMarker[0] = CameraRelative.ToRenderPosition(ship, _camera.Position);
        _renderer.DrawParticles(_shipMarker, 8, new Vector4(.3f, 1, .7f, 1));
        _renderer.EndFrame();
        _ui!.BeginFrame(_frameDelta);
        DrawCameraOptics(time);
        if (_renderer.TryProjectToScreen(ship, out var marker))
            ImGui.GetBackgroundDrawList().AddText(_ui.FramebufferToOverlay(marker), 0xFF80FF80, "Ranger (spacecraft)");
        ImGui.SetNextWindowSize(new Vector2(600, 0), ImGuiCond.Always);
        ImGui.SetNextWindowSizeConstraints(new Vector2(360, 0),
            new Vector2(760, Math.Max(200, ImGui.GetIO().DisplaySize.Y - 120)));
        ImGui.Begin("Worlds in collision");
        ImGui.TextWrapped(_world.Outcome);
        ImGui.Text($"t={time:N2} s | requested {_warp}x / applied {_applied}x | {(_paused ? "PAUSED" : _world.Ship.Mode)}");
        ImGui.Text($"Pre-merger maximum relative energy drift: {_world.MaximumEnergyDrift:E3} (gate 1e-8)");
        if (!_world.Resolved)
        {
            double gap = (_world.System["B"].AbsolutePosition(time) - a.AbsolutePosition(time)).Length - a.Radius - _world.System["B"].Radius;
            ImGui.Text($"Surface separation: {gap / 1000:N1} km | full-field vessel gravity active");
        }
        ImGui.Text($"Physical fragments: {_world.LiveHazards}/{Encounter.HazardCount} | ship hits: {_world.HazardHits}");
        if (_world.HazardHits > 0) ImGui.Text($"Last hit: {_world.LastHazardSpeed:N0} m/s — paused on contact; damage policy remains game-owned.");
        ImGui.TextWrapped("Cyan points: physical rocks (always visible). Orange plume: cosmetic. H: place Ranger on a fragment intercept. Hazard phase runs at 1x.");
        DrawOrbitReadout(time);
        ImGui.TextWrapped("RMB drag / wheel: camera. T: follow Ranger. Space: pause. , / .: warp. R: reset. F5/F9: save/load.");
        ImGui.TextWrapped("Green: Ranger spacecraft and current osculating orbit. Grey: original orbit. Warp returns to 1x at impact. Merger and crater are authored outcomes; disk readout creates no extra mass.");
        DrawVisualSettings();
        if (_error is not null) ImGui.TextWrapped(_error);
        ImGui.End(); _ui.Render();
        if (snapshot is not null && ++_frames == 30)
        {
            var size = _context.Window.FramebufferSize;
            byte[] pixels = new byte[size.X * size.Y * 4], topDown = new byte[pixels.Length];
            _context.Gl!.ReadBuffer(ReadBufferMode.Back);
            _context.Gl.ReadPixels<byte>(0, 0, (uint)size.X, (uint)size.Y, PixelFormat.Rgba, PixelType.UnsignedByte, pixels.AsSpan());
            for (int row = 0; row < size.Y; row++)
                Array.Copy(pixels, row * size.X * 4, topDown, (size.Y - row - 1) * size.X * 4, size.X * 4);
            File.WriteAllBytes(snapshot, PngWriter.Encode(new TextureData(size.X, size.Y, topDown)));
            Console.WriteLine($"Snapshot {scene}: {size.X}x{size.Y}; GL error {_context.Gl.GetError()}");
            loop.RequestExit();
        }
    }

    public void Shutdown()
    {
        SaveVisualPreferences(double.PositiveInfinity);
        _surface?.Dispose(); _hazardMesh?.Dispose(); _sphere?.Dispose(); _ui?.Dispose(); _renderer?.Dispose();
    }

}
