using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using Engine.Sim;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;
using Demo.Common;

namespace Demo.Phase13d;

internal sealed class ScenarioApp(WindowLoop loop, double? snapshotTime = null, string? snapshotPath = null, bool highQuality = false, bool preparePersistence = true) : IEngineApp
{
    private ScenarioWorld _world = new(AppContext.BaseDirectory);
    private readonly MapCamera _camera = new(1.5e6) { YawRadians = -Math.PI / 2, PitchRadians = -.3 };
    private readonly Queue<Key> _commands = [];
    private IPlatformContext _context = null!;
    private ForwardRenderer _renderer = null!;
    private ImGuiOverlay _ui = null!;
    private Mesh _sphere = null!;
    private LodSphereRenderer? _surface;
    private CelestialBody? _surfaceBody;
    private int _craterCount = -1, _frames;
    private double _delta = .016;
    private long _warp = 1, _applied = 1;
    private bool _paused, _burn, _shipFocus;
    private bool _high = highQuality;
    private bool _encounterFocus = true;
    private string? _error;
    private readonly Vector3[] _points = new Vector3[128];
    private bool _scriptedInput;
    private bool _persistencePrepared;
    internal double PersistencePreparationMs { get; private set; }
    internal void PreparePersistence()
    {
        if (_persistencePrepared) return;
        long start = Stopwatch.GetTimestamp();
        // Pay one-time serializer/JIT setup before interactive simulation.
        // Validate an independent copy; never advance or replace the live world.
        string initial = _world.Save();
        if (ScenarioWorld.Load(initial).Save() != initial)
            throw new InvalidOperationException("Initial persistence round trip differs.");
        PersistencePreparationMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _persistencePrepared = true;
    }
    internal void UseScriptedInput() => _scriptedInput = true;
    internal void ReloadSavedWorld()
    {
        string saved = _world.Save();
        var restored = ScenarioWorld.Load(saved);
        if (saved != restored.Save()) throw new InvalidOperationException("Capture reload differs.");
        _world = restored;
    }
    internal ScenarioWorld World => _world;
    internal bool IsPaused => _paused;
    internal string? Error => _error;
    internal long RequestedWarp => _warp;
    internal void EnqueueCommand(Key key) => _commands.Enqueue(key);
    public double FixedDeltaTime => .02;
    public void Initialize(IPlatformContext context)
    {
        _context = context;
        if (preparePersistence) PreparePersistence();
        if (snapshotTime is { } target)
        { while (_world.Clock.CurrentSeconds < target) _world.Advance(1); _paused = true; }
        var size = context.Window!.FramebufferSize;
        _renderer = new(context.Gl!, size.X, size.Y, _high ? 4 : 1, _high ? 1 : 2.0 / 3); context.Window.FramebufferResize += s => _renderer.Resize(s.X, s.Y);
        _sphere = _renderer.CreateMesh(MeshGenerators.UvSphere(32, 16));
        _renderer.SetStarfield(new StarfieldOptions(20260930, 4096));
        _ui = new(context.Gl!, context.Window, context.Input!);
        if (snapshotTime is null && !_scriptedInput)
        { _camera.Attach(context.Input!); foreach (var keyboard in context.Input!.Keyboards) keyboard.KeyDown += (_, key, _) => EnqueueCommand(key); }
    }
    public void FixedTick()
    {
        try
        {
            while (_commands.TryDequeue(out var key))
                switch (key)
                {
                    case Key.Escape: loop.RequestExit(); break;
                    case Key.Space: _paused = !_paused; break;
                    case Key.Period: _warp = Math.Min(1000000, _warp * 10); break;
                    case Key.Comma: _warp = Math.Max(1, _warp / 10); break;
                    case Key.Slash: _warp = 1; break;
                    case Key.T: _shipFocus = !_shipFocus; break;
                    case Key.E: _encounterFocus = !_encounterFocus; break;
                    case Key.W: _burn = !_burn; break;
                    case Key.I: if (_world.Intercept()) { _shipFocus = true; _camera.Distance = 20000; _warp = 1; } break;
                    case Key.R: Reload(false); break;
                    case Key.B: Reload(true); break;
                    case Key.F5: File.WriteAllText("phase13d-save.json", _world.Save()); break;
                    case Key.F9: var restored = ScenarioWorld.Load(File.ReadAllText("phase13d-save.json")); _world = restored; _burn = _world.Ranger.ThrustNewtons > 0; break;
                }
            if (!_paused) { _burn = _world.Burn(_burn); _applied = _world.Advance(_warp); if (!_world.CanBurn) _burn = false; }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException) { _error = ex.Message; _paused = true; }
    }
    private void Reload(bool broken)
    {
        try { var candidate = new ScenarioWorld(AppContext.BaseDirectory, broken); _world = candidate; _error = null; _paused = false; _burn = false; _warp = 1; }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException) { _error = ex.Message; }
    }
    public void FrameUpdate(double delta) { _delta = delta; if (snapshotTime is null && !_scriptedInput) _camera.Update(delta); }
    public void Render(double alpha)
    {
        double time = _world.Clock.CurrentSeconds; var terra = _world.System["Terra"];
        if (_surfaceBody != terra || _craterCount != terra.Craters.Count)
        { _surface?.Dispose(); _surface = new(_renderer, new LodSphereGeometry(terra.Radius, heightFunction: d => terra.SurfaceRadiusAt(d) - terra.Radius, heightAmplitude: 3000)); _surfaceBody = terra; _craterCount = terra.Craters.Count; }
        _camera.FocusPoint = _shipFocus ? _world.Ranger.AbsolutePosition(time) : terra.AbsolutePosition(time);
        var encounterBody = _world.System.Bodies.FirstOrDefault(b => b.Name == "Intruder");
        if (_encounterFocus && !_shipFocus && encounterBody is not null)
        {
            Vec3d offset = encounterBody.AbsolutePosition(time) - terra.AbsolutePosition(time);
            _camera.FocusPoint = terra.AbsolutePosition(time) + offset * .5;
            _camera.Distance = Math.Max(1.5e6, offset.Length * 1.4);
        }
        _renderer.BeginFrame(new FrameContext(new CameraState(_camera.Position, _camera.Orientation, Math.PI / 3, .05), Vec3d.Zero));
        foreach (var body in _world.System.Bodies)
            if (body != terra) _renderer.Draw(_sphere, Material.Unlit(body.Parent is null ? new Vector4(1, .9f, .7f, 1) : new Vector4(.1f, .02f, .02f, 1)), new WorldTransform(body.AbsolutePosition(time), QuatD.Identity, body.Radius));
        _surface!.Draw(terra.AbsolutePosition(time), QuatD.Identity, _camera.Position, _context.Window!.FramebufferSize.Y / (Math.PI / 3), Material.LambertSurface(new Vector4(.25f, .55f, .85f, 1), terra.Radius, pattern: .03f));
        foreach (var vessel in _world.Vessels.Vessels)
        { _points[0] = CameraRelative.ToRenderPosition(vessel.AbsolutePosition(time), _camera.Position); _renderer.DrawParticles(_points.AsSpan(0, 1), vessel.Name == "Ranger" ? 8 : 14, vessel.Name == "Ranger" ? new Vector4(.2f, 1, .5f, 1) : new Vector4(1, .4f, .05f, 1)); }
        var impact = _world.Events.States.FirstOrDefault(s => s.Id == "impact-aftermath");
        if (impact.FinishedTick is { } hit)
        {
            double age = time - _world.Clock.ToSeconds(hit);
            if (age < 30)
            {
                Vec3d origin = terra.AbsolutePosition(time) - Vec3d.UnitX * (terra.Radius + 2000);
                for (int i = 0; i < _points.Length; i++) _points[i] = CameraRelative.ToRenderPosition(origin + new Vec3d(-age * (1500 + i * 30), Math.Sin(i * 2.4) * age * 1000, Math.Cos(i * 2.4) * age * 1000), _camera.Position);
                _renderer.DrawParticles(_points, 4, new Vector4(1, .6f, .1f, (float)Math.Max(0, 1 - age / 30)));
            }
        }
        _renderer.EndFrame(); _ui.BeginFrame(_delta);
        var incoming = _world.Vessels.Vessels.FirstOrDefault(v => v.Name == "Bolide" && v.Mode != VesselMode.Landed);
        if (incoming is not null && _renderer.TryProjectToScreen(incoming.AbsolutePosition(time), out var aim))
            ImGui.GetBackgroundDrawList().AddCircle(_ui.FramebufferToOverlay(aim), 16, 0xff4488ff, 32, 2);

        foreach (var body in _world.System.Bodies)
            if (_renderer.TryProjectToScreen(body.AbsolutePosition(time), out var pixel))
            {
                DrawLabel(pixel, body.Name == "Intruder" ? "Intruder (black hole)" : body.Name);
                if (body.Name == "Intruder") ImGui.GetBackgroundDrawList().AddCircle(_ui.FramebufferToOverlay(pixel), 18, 0xffaa66ff, 48, 2);
            }
        foreach (var vessel in _world.Vessels.Vessels) if (_renderer.TryProjectToScreen(vessel.AbsolutePosition(time), out var pixel)) DrawLabel(pixel, vessel.Name);
        ImGui.SetNextWindowSize(new Vector2(650, 0), ImGuiCond.Always); ImGui.Begin("Authored encounters");
        ImGui.Text($"t={time:N2}s | requested {_warp}x | advanced {_applied} ticks/update | limit {_world.Vessels.ClampWarp(1000000)}x | {(_paused ? "PAUSED" : "RUNNING")}");
        ImGui.TextWrapped(_world.WarpStatus);
        ImGui.Text($"Fuel: {_world.FuelRemainingKg:N1} kg | {(_world.Ranger.Mode == VesselMode.Landed ? "LANDED" : _world.Ranger.ThrustNewtons > 0 ? "BURNING" : !_world.CanBurn ? "FUEL EXHAUSTED - COASTING" : "COASTING")}");
        ImGui.TextWrapped("Asteroid warning: Bolide launches at 10s. Intruder warning: flyby begins at 60s. I moves Ranger beside the incoming asteroid on an intercept course; W toggles a prograde escape burn. Vessel-to-vessel destruction is game-owned.");
        if (incoming is not null)
            ImGui.Text($"Asteroid range: {(incoming.AbsolutePosition(time) - _world.Ranger.AbsolutePosition(time)).Length:N0} m");
        foreach (var state in _world.Events.States) ImGui.TextWrapped($"{state.Id}: {state.Phase} {state.Rule} {state.Detail}");
        var intruder = _world.System.Bodies.FirstOrDefault(b => b.Name == "Intruder");
        if (intruder is not null)
        {
            double distance = (intruder.AbsolutePosition(time) - _world.Ranger.AbsolutePosition(time)).Length;
            ImGui.Text($"Intruder distance: {distance / 1000:N1} km | tidal gradient: {GravityDiagnostics.TidalGradient(intruder.GravitationalParameter, Math.Max(1, distance)):E3} m/s² per m");
            ImGui.Text($"Capture surface: {intruder.Radius:E3} m | Ranger: {_world.Ranger.Mode} around {_world.Ranger.Parent.Name}");
        }
        ImGui.TextWrapped("R: validate/reload events.json. B: try broken file (world preserved). F5/F9: save/load. T: focus Ranger. E: auto-frame encounter. W: burn. Space: pause. Comma/period: decrease/increase warp. Slash (/): reset 1x. RMB/wheel: camera.");
        if (ImGui.Checkbox("High visual quality", ref _high)) _renderer.SetQuality(_high ? 4 : 1, _high ? 1 : 2.0 / 3);
        if (_error is not null) ImGui.TextWrapped(_error);
        ImGui.End(); _ui.Render();
        if (snapshotPath is not null && ++_frames == 30)
        {
            var size = _context.Window.FramebufferSize; var pixels = new byte[size.X * size.Y * 4]; var top = new byte[pixels.Length];
            _context.Gl!.ReadBuffer(ReadBufferMode.Back); _context.Gl.ReadPixels<byte>(0, 0, (uint)size.X, (uint)size.Y, PixelFormat.Rgba, PixelType.UnsignedByte, pixels.AsSpan());
            for (int row = 0; row < size.Y; row++) Array.Copy(pixels, row * size.X * 4, top, (size.Y - row - 1) * size.X * 4, size.X * 4);
            File.WriteAllText(Path.ChangeExtension(snapshotPath, ".save.json"), _world.Save());
            File.WriteAllBytes(snapshotPath, PngWriter.Encode(new TextureData(size.X, size.Y, top))); Console.WriteLine($"Snapshot t={time}: GL {_context.Gl.GetError()}"); loop.RequestExit();
        }
    }
    private void DrawLabel(Vector2 pixel, string label) => ImGui.GetBackgroundDrawList().AddText(_ui.FramebufferToOverlay(pixel), 0xffeeeeee, label);
    public void Shutdown() { _surface?.Dispose(); _sphere.Dispose(); _ui.Dispose(); _renderer.Dispose(); }
}
