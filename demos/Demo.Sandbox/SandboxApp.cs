using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using Engine.Sim;
using ImGuiNET;
using Silk.NET.Input;

namespace Demo.Sandbox;

internal sealed class SandboxApp(WindowLoop loop) : IEngineApp
{
    internal SandboxSession Session { get; private set; } = new();
    private readonly Queue<Action> _commands = [];
    private readonly MapCamera _camera = new(35) { PitchRadians = -.25 };
    private (double Distance, double Yaw, double Pitch) _flightPose = (35, 0, -.25), _mapPose = (2400000, 0, -.8);
    private IPlatformContext _context = null!;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _ui;
    private Mesh? _sphere;
    private readonly Dictionary<(PartDefinition Part, bool Deployed), (Mesh Mesh, Vector4 Color)[]> _partMeshes = [];
    private bool _twoStages = true, _landingGear = true;
    private int _sideCount, _sideSize = (int)PartSize.S, _sideRole = 2, _sideTanks = 1;
    private int _boosterSize = (int)PartSize.S, _boosterRole = 2, _upperTanks = 1, _boosterTanks = 1;
    private CraftLoadout? _builderBlueprint;
    private bool _loadedBlueprint;
    private LodSphereRenderer? _surface;
    private CelestialBody? _surfaceBody;
    private long _surfaceGeneration = -1;
    private string? _mapFocus;
    private bool _mapFocusShip, _impactFocus;
    private int _newSize = (int)PartSize.S, _newRole = 1;
    private readonly PartCatalog _catalog = SandboxSession.LoadCatalog();
    private readonly Vector3[] _point = new Vector3[1];
    private readonly Vec3d[] _line = new Vec3d[512];
    private readonly Dictionary<CelestialBody, (OrbitalElements Orbit, Vec3d[] Points)> _bodyOrbits = [];
    private OrbitalElements? _shipOrbit;
    private Vec3d[] _shipLine = [];
    private long _orbitTick = long.MinValue, _applied;
    private double _delta = .016;
    private bool _high;
    private string? _error;
    public double FixedDeltaTime => .02;
    internal void EnqueueKey(Key key) => Enqueue(() => Key(key));
    internal void Enqueue(Action command) => _commands.Enqueue(command);
    internal void ToggleMap()
    {
        var pose = (_camera.Distance, _camera.YawRadians, _camera.PitchRadians);
        if (Session.MapView) _mapPose = pose; else _flightPose = pose;
        Session.MapView = !Session.MapView;
        RestoreCamera();
    }
    private void RestoreCamera()
    {
        var pose = Session.MapView ? _mapPose : _flightPose;
        _camera.Distance = pose.Distance; _camera.YawRadians = pose.Yaw; _camera.PitchRadians = pose.Pitch;
    }
    internal void Replace(SandboxSession candidate)
    {
        ClearPartMeshes();
        Session = candidate; _error = null; _applied = 0; _mapFocus = null; _mapFocusShip = false; _impactFocus = false;
        _bodyOrbits.Clear(); _shipOrbit = null; _orbitTick = long.MinValue;
        RestoreCamera();
    }
    internal void LoadSave(string json) => Replace(SandboxSession.Load(json));
    internal string? Error => _error;
    public void Initialize(IPlatformContext context)
    {
        _context = context;
        // Warm persistence without advancing or replacing the live world.
        string saved = Session.Save();
        if (SandboxSession.Load(saved).Save() != saved) throw new InvalidOperationException("Persistence preparation failed.");
        if (context.IsHeadless) return;
        var size = context.Window!.FramebufferSize;
        _renderer = new(context.Gl!, size.X, size.Y, 1, 2.0 / 3);
        context.Window.FramebufferResize += s => _renderer.Resize(s.X, s.Y);
        _sphere = _renderer.CreateMesh(MeshGenerators.UvSphere(32, 16));
        _renderer.SetStarfield(new StarfieldOptions(20261002, 4096));
        _ui = new(context.Gl!, context.Window, context.Input!);
        _camera.Attach(context.Input!);
        foreach (var keyboard in context.Input!.Keyboards)
            keyboard.KeyDown += (_, key, _) => EnqueueKey(key);
    }
    private void Key(Key key)
    {
        if (_ui is not null && ImGui.GetIO().WantCaptureKeyboard && key != Silk.NET.Input.Key.Escape) return;
        switch (key)
        {
            case Silk.NET.Input.Key.Escape: loop.RequestExit(); break;
            case Silk.NET.Input.Key.M: ToggleMap(); break;
            case Silk.NET.Input.Key.Space: Session.Paused = !Session.Paused; break;
            case Silk.NET.Input.Key.Period: Session.RequestedWarp = Math.Min(1000000, Session.RequestedWarp * 10); break;
            case Silk.NET.Input.Key.Comma: Session.RequestedWarp = Math.Max(1, Session.RequestedWarp / 10); break;
            case Silk.NET.Input.Key.Slash: Session.RequestedWarp = 1; break;
            case Silk.NET.Input.Key.W: Session.Throttle = Math.Min(1, Session.Throttle + .1); break;
            case Silk.NET.Input.Key.S: Session.Throttle = Math.Max(0, Session.Throttle - .1); break;
            case Silk.NET.Input.Key.X: Session.Coast(); break;
            case Silk.NET.Input.Key.L: Session.ToggleGear(); break;
            case Silk.NET.Input.Key.G: Session.Stage(); break;
            case Silk.NET.Input.Key.F5: Session.SaveToDisk("sandbox-save.json"); break;
            case Silk.NET.Input.Key.F9: LoadSave(File.ReadAllText("sandbox-save.json")); break;
        }
    }
    public void FixedTick()
    {
        try { while (_commands.TryDequeue(out var command)) command(); _applied = Session.Tick(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or JsonException)
        { _commands.Clear(); _error = ex.Message; Session.Paused = true; }
    }
    public void FrameUpdate(double delta)
    {
        _delta = delta;
        if (_ui is null || !ImGui.GetIO().WantCaptureMouse) _camera.Update(delta);
    }
    public void Render(double alpha)
    {
        if (_renderer is null) return;
        var world = Session; var ship = world.Ship; var parent = ship.Parent;
        double time = world.Clock.CurrentSeconds;
        var state = ship.ParentRelativeState(time);
        Vec3d parentPosition = parent.AbsolutePosition(time), shipPosition = ship.AbsolutePosition(time);
        var mapBody = _mapFocus is null ? parent : world.System[_mapFocus];
        _camera.FocusPoint = world.MapView && !_mapFocusShip ? mapBody.AbsolutePosition(time) : shipPosition;
        _camera.UpVector = world.MapView ? Vec3d.UnitY : state.Position.Normalized();
        if (world.MapView && _impactFocus)
        {
            Vec3d fixedDirection = -Vec3d.UnitX;
            Vec3d direction = mapBody.Rotation?.ToParentRelative(fixedDirection, time) ?? fixedDirection;
            _camera.FocusPoint = mapBody.AbsolutePosition(time) + direction * mapBody.SurfaceRadiusAt(fixedDirection);
            _camera.UpVector = direction;
        }
        if (!world.MapView)
        {
            // Keep a low-altitude orbit camera above the analytic surface.
            Vec3d localCamera = _camera.Position - parentPosition;
            Vec3d fixedDirection = parent.Rotation?.ToBodyFixed(localCamera, time) ?? localCamera;
            double surface = parent.SurfaceRadiusAt(fixedDirection.Normalized()) + 2;
            if (localCamera.Length < surface) _camera.FocusPoint += localCamera.Normalized() * (surface - localCamera.Length);
        }
        _renderer.BeginFrame(new FrameContext(new CameraState(_camera.Position, _camera.Orientation, Math.PI / 3, .05), Vec3d.Zero));
        if (_surfaceBody != parent || _surfaceGeneration != world.Bodies.Generation)
        {
            _surface?.Dispose(); _surfaceBody = parent; _surfaceGeneration = world.Bodies.Generation;
            _surface = new(_renderer, CreateSurfaceGeometry(parent));
        }
        foreach (var body in world.System.Bodies)
            if (body != parent) _renderer.Draw(_sphere!, body.Parent is null ? Material.Unlit(new(1, .9f, .7f, 1)) : Material.Lambert(new(.6f, .6f, .65f, 1)),
                new WorldTransform(body.AbsolutePosition(time), body.Rotation?.OrientationAt(time) ?? QuatD.Identity, body.Radius));
        _surface!.Draw(parentPosition, parent.Rotation?.OrientationAt(time) ?? QuatD.Identity, _camera.Position,
            _context.Window!.FramebufferSize.Y / (Math.PI / 3), Material.LambertSurface(new(.25f, .5f, .8f, 1), parent.Radius, pattern: .03f));
        DrawCraft(ship, world.Craft);
        foreach (var detached in world.Detached)
            DrawCraft(world.Controller.Vessels.First(v => v.Name == detached.VesselName), detached.Craft);
        if (world.MapView)
        {
            foreach (var body in mapBody.Children)
                if (body.Orbit is { } orbit)
                {
                    if (!_bodyOrbits.TryGetValue(body, out var cached) || cached.Orbit != orbit)
                        _bodyOrbits[body] = cached = (orbit, OrbitSampler.SamplePositions(orbit, 512));
                    DrawLine(cached.Points, mapBody.AbsolutePosition(time), new(.35f, .45f, .65f, 1), !orbit.IsHyperbolic);
                }
            DrawShipOrbit();
        }
        foreach (var vessel in world.Controller.Vessels)
        {
            _point[0] = CameraRelative.ToRenderPosition(vessel.AbsolutePosition(time), _camera.Position);
            if (world.MapView || vessel != ship) _renderer.DrawParticles(_point, vessel == ship ? 8 : 12, vessel == ship ? new(.2f, 1, .5f, 1) : new(1, .4f, .05f, 1));
        }
        _renderer.EndFrame();
        _ui!.BeginFrame(_delta);
        foreach (var body in world.System.Bodies)
            if (_renderer.TryProjectToScreen(body.AbsolutePosition(time), out var pixel))
                ImGui.GetBackgroundDrawList().AddText(_ui.FramebufferToOverlay(pixel), 0xffeeeeee, body.Name);
        Hud(); _ui.Render();
    }
    private void DrawCraft(Vessel vessel, CraftLoadout craft)
    {
        double time = Session.Clock.CurrentSeconds;
        Vec3d position = vessel.AbsolutePosition(time);
        // At system scale the map marker is enough; retain cached meshes for zoom-in.
        if ((position - _camera.Position).Length > craft.Height * 10000) return;
        QuatD orientation = vessel.ParentRelativeAttitude(time).Orientation;
        Vec3d origin = position - orientation.Rotate(vessel.CenterOfMass);
        var poses = craft.Assembly.Poses;
        for (int i = 0; i < craft.Parts.Count; i++)
        {
            var part = craft.Parts[i];
            bool deployed = part.Kind == PartKind.LandingGear && vessel == Session.Ship && Session.GearDeployed;
            var key = (part, deployed);
            if (!_partMeshes.TryGetValue(key, out var sections))
                _partMeshes[key] = sections = PartModels.Create(part, deployed).Select(s => (_renderer!.CreateMesh(s.Mesh), s.Color)).ToArray();
            var transform = new WorldTransform(origin + orientation.Rotate(poses[i].Position), orientation * poses[i].Orientation, 1);
            foreach (var section in sections) _renderer!.Draw(section.Mesh, Material.Lambert(section.Color), transform);
        }
    }
    private void ClearPartMeshes()
    { foreach (var sections in _partMeshes.Values) foreach (var section in sections) section.Mesh.Dispose(); _partMeshes.Clear(); }
    private CraftLoadout BuilderBlueprint() => _builderBlueprint ??= _catalog.Assemble((PartSize)_newSize,
        (EngineRole)(_newRole + 1), _upperTanks, _twoStages, (PartSize)_boosterSize, (EngineRole)(_boosterRole + 1), _boosterTanks)
        .WithLandingGear(_catalog, _landingGear)
        .WithRadials(_catalog, _sideCount == 0 ? 0 : _sideCount == 1 ? 2 : 4, (PartSize)_sideSize, (EngineRole)(_sideRole + 1), _sideTanks);
    internal void LoadBlueprint(string json) { _builderBlueprint = CraftLoadout.LoadBlueprint(json); _loadedBlueprint = true; }

    internal static LodSphereGeometry CreateSurfaceGeometry(CelestialBody body)
    {
        double amplitude = (body.Terrain?.AmplitudeMeters ?? 0) + Math.Abs(body.SeaLevelAltitude ?? 0)
            + body.Craters.Sum(c => c.DepthMeters + c.RimHeightMeters);
        // An undisplaced sphere has no height function. Once an impact changes
        // the body's generation, Render rebuilds this with its new relief bound.
        return amplitude == 0 ? new(body.Radius) : new(body.Radius,
            heightFunction: d => body.SurfaceRadiusAt(d) - body.Radius,
            heightAmplitude: amplitude);
    }

    private void DrawLine(Vec3d[] points, Vec3d origin, Vector4 color, bool closed)
    {
        for (int i = 0; i < points.Length; i++) _line[i] = origin + points[i];
        _renderer!.DrawPolyline(_line.AsSpan(0, points.Length), color, closeLoop: closed);
    }
    private void DrawShipOrbit()
    {
        var ship = Session.Ship;
        if (ship.Mode == VesselMode.Landed || Session.Bodies.NBodyWindows.Count > 0) { _shipOrbit = null; return; }
        if (ship.Mode == VesselMode.Physics && Session.Clock.TickCount - _orbitTick < 10 && _shipOrbit is not null)
        { DrawLine(_shipLine, ship.Parent.AbsolutePosition(Session.Clock.CurrentSeconds), new(.2f, 1, .5f, 1), !_shipOrbit.Value.IsHyperbolic); return; }
        try
        {
            var state = ship.ParentRelativeState(Session.Clock.CurrentSeconds);
            var orbit = ship.Mode == VesselMode.Rails ? ship.Orbit : OrbitalMechanics.FromStateVectors(state.Position, state.Velocity, ship.Parent.GravitationalParameter, Session.Clock.CurrentSeconds);
            if (_shipOrbit != orbit)
            {
                double bound = double.IsFinite(ship.Parent.SoiRadius) ? ship.Parent.SoiRadius : orbit.PeriapsisRadius * 50;
                _shipLine = OrbitSampler.SamplePositions(orbit, 512, Math.Max(bound, orbit.PeriapsisRadius * 2)); _shipOrbit = orbit;
            }
            _orbitTick = Session.Clock.TickCount;
            DrawLine(_shipLine, ship.Parent.AbsolutePosition(Session.Clock.CurrentSeconds), new(.2f, 1, .5f, 1), !orbit.IsHyperbolic);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        { _shipOrbit = null; } // Unsupported near-parabolic display conic.
    }
    private void Hud()
    {
        ImGui.SetNextWindowSize(new Vector2(500, 760), ImGuiCond.FirstUseEver);
        ImGui.Begin("Flight sandbox");
        ImGui.Text($"{(Session.MapView ? "MAP" : "FLIGHT")} | Ranger / {Session.Ship.Parent.Name} | {Session.Ship.Mode}");
        ImGui.Text($"T+ {Session.Clock.CurrentSeconds:N1}s | {(Session.Paused ? "PAUSED" : "RUNNING")}");
        ImGui.Text($"Altitude {Session.Altitude:N0} m | Vertical {Session.VerticalSpeed:N1} m/s");
        ImGui.Text($"Active stage fuel {Session.ActiveFuel:N1} kg | Total fuel {Session.Fuel:N1} kg");
        ImGui.Text($"Mass {Session.Ship.MassKg:N0} kg | Stages separated {Session.StageCount}");
        if (Session.Craft.CanSeparate && ImGui.Button("Separate next stage [G]")) Enqueue(() => Session.Stage());
        ImGui.Text($"{Session.Craft.Engine.Name} | {Session.MaximumThrust / 1000:N0} kN");
        if (_shipOrbit is { } orbit && Session.MapView)
            ImGui.Text($"Orbit lowest {orbit.PeriapsisRadius - Session.Ship.Parent.Radius:N0} m | highest {(orbit.IsHyperbolic ? "Escape" : (orbit.ApoapsisRadius - Session.Ship.Parent.Radius).ToString("N0") + " m")}");
        ImGui.Text($"Warp requested {Session.RequestedWarp}x | limit {Session.Controller.ClampWarp(1000000)}x | applied {_applied}x");
        ImGui.TextWrapped("Atmosphere, surface proximity and hazards restrict warp. X cuts thrust and requests rails when safe.");
        if (ImGui.Button("Map / flight [M]")) Enqueue(ToggleMap);
        ImGui.SameLine(); if (ImGui.Button("Pause [Space]")) Enqueue(() => Session.Paused = !Session.Paused);
        float throttle = (float)Session.Throttle;
        if (ImGui.SliderFloat("Throttle", ref throttle, 0, 1)) { double value = throttle; Enqueue(() => Session.Throttle = value); }
        if (ImGui.Button("Cut / coast [X]")) Enqueue(() => Session.Coast());
        int direction = (int)Session.Direction;
        if (ImGui.Combo("Burn direction", ref direction, "Prograde\0Retrograde\0Radial out / launch\0Radial in\0Normal\0Anti-normal\0East / pitch\0"))
        { var value = (BurnDirection)direction; Enqueue(() => Session.Direction = value); }
        float pitch = (float)Session.PitchDegrees;
        if (ImGui.SliderFloat("East pitch (90 = up)", ref pitch, -90, 90))
        { double value = pitch; Enqueue(() => { Session.PitchDegrees = value; Session.Direction = BurnDirection.Pitch; }); }
        ImGui.Text($"Gear: {(Session.GearDeployed ? "deployed" : "retracted")} | Hull: {Session.Condition} | Pressure: {Session.PressureAtmospheres:N2} atm");
        if (ImGui.Button("Toggle gear [L]")) Enqueue(() => Session.ToggleGear());
        bool assist = Session.LandingAssist;
        if (ImGui.Checkbox("Landing assist (uses fuel; deploy gear first)", ref assist))
        { bool enabled = assist; Enqueue(() => Session.LandingAssist = enabled); }
        if (Session.Mission is { } mission)
        {
            ImGui.Text($"First Flight: {mission.Phase}");
            ImGui.TextWrapped(mission.Phase switch {
                MissionPhase.Launch => "Lift off from Terra.",
                MissionPhase.Orbit => "Raise periapsis above 80 km and keep apoapsis below 200 km. Pitch east during ascent; burn horizontally near apoapsis.",
                MissionPhase.Coast => $"Coast in the target orbit: {mission.CoastTicks * Session.Clock.FixedDeltaTime:N0}/30 s. Observe the asteroid impact (View impact site).",
                MissionPhase.Return => "Burn retrograde to return. Keep fuel for braking; deploy gear and enable landing assist during descent.",
                _ => mission.Debrief });
        }
        if (ImGui.Button("Warp -")) Enqueue(() => Session.RequestedWarp = Math.Max(1, Session.RequestedWarp / 10));
        ImGui.SameLine(); if (ImGui.Button("1x [/]")) Enqueue(() => Session.RequestedWarp = 1);
        ImGui.SameLine(); if (ImGui.Button("Warp +")) Enqueue(() => Session.RequestedWarp = Math.Min(1000000, Session.RequestedWarp * 10));
        if (ImGui.Button("Save [F5]")) Enqueue(() => Session.SaveToDisk("sandbox-save.json"));
        ImGui.SameLine(); if (ImGui.Button("Load [F9]")) Enqueue(() => LoadSave(File.ReadAllText("sandbox-save.json")));
        ImGui.Separator();
        if (ImGui.CollapsingHeader("Assembly / new flight", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (ImGui.Button("First Flight launcher preset"))
            {
                _twoStages = true; _landingGear = true; _newSize = (int)PartSize.S; _newRole = 0; _upperTanks = 3;
                _boosterSize = (int)PartSize.M; _boosterRole = 2; _boosterTanks = 2; _sideCount = 0;
                _builderBlueprint = null; _loadedBlueprint = false;
            }
            bool changed = ImGui.Checkbox("Two stages", ref _twoStages);
            changed |= ImGui.Checkbox("Upper-stage landing gear", ref _landingGear);
            changed |= ImGui.Combo("Upper size", ref _newSize, "XS 0.625m\0S 1.25m\0M 2.5m\0L 3.75m\0XL 5m\0");
            changed |= ImGui.Combo("Upper engine", ref _newRole, "Starter\0Vacuum\0Heavy lift\0");
            changed |= ImGui.SliderInt("Upper tanks", ref _upperTanks, 1, 4);
            if (_twoStages)
            {
                changed |= ImGui.Combo("Booster size", ref _boosterSize, "XS 0.625m\0S 1.25m\0M 2.5m\0L 3.75m\0XL 5m\0");
                changed |= ImGui.Combo("Booster engine", ref _boosterRole, "Starter\0Vacuum\0Heavy lift\0");
                changed |= ImGui.SliderInt("Booster tanks", ref _boosterTanks, 1, 4);
            }
            changed |= ImGui.Combo("Side boosters", ref _sideCount, "None\0Two opposite\0Four symmetric\0");
            if (_sideCount > 0)
            {
                changed |= ImGui.Combo("Side size", ref _sideSize, "XS\0S\0M\0L\0XL\0");
                changed |= ImGui.Combo("Side engine", ref _sideRole, "Starter\0Vacuum\0Heavy lift\0");
                changed |= ImGui.SliderInt("Side tanks", ref _sideTanks, 1, 4);
            }
            if (changed) { _builderBlueprint = null; _loadedBlueprint = false; }
            if (_loadedBlueprint) ImGui.TextWrapped("Loaded blueprint in use. Changing a selector creates a new design.");
            CraftLoadout? blueprint = null;
            try { blueprint = BuilderBlueprint(); }
            catch (InvalidDataException ex) { ImGui.TextWrapped(ex.Message); }
            if (blueprint is not null)
            {
                double wetMass = blueprint.DryMassKg + blueprint.FuelKg;
                ImGui.Text($"{blueprint.Parts.Count} parts | {wetMass:N0} kg loaded | {blueprint.Height:N1} m tall");
                double gravity = Session.System["Terra"].GravitationalParameter / Math.Pow(Session.System["Terra"].Radius, 2);
                ImGui.Text($"Liftoff thrust / weight: {blueprint.ActiveEngines.Sum(e => e.ThrustNewtons * e.SeaLevelThrustFactor) / (wetMass * gravity):N2}");
                if (blueprint.ActiveEngines.Sum(e => e.ThrustNewtons * e.SeaLevelThrustFactor) < wetMass * gravity) ImGui.TextWrapped("Too little thrust to lift off Terra. Reduce tanks or use a stronger booster.");
                if (ImGui.TreeNode("Connected parts (top to bottom)"))
                { foreach (var part in blueprint.Instances) ImGui.Text(part.Id + ": " + part.Definition.Name); ImGui.TreePop(); }
                ImGui.TextWrapped("Launch buttons replace the current flight. Save first to keep it.");
                foreach (var start in Enum.GetValues<FlightStart>())
                {
                    if (ImGui.Button(start.ToString())) { var selected = start; var craft = blueprint; Enqueue(() => Replace(new(selected, blueprint: craft))); }
                    ImGui.SameLine();
                }
                ImGui.NewLine();
                if (ImGui.Button("Start First Flight mission"))
                { var craft = blueprint; Enqueue(() => { var flight = new SandboxSession(FlightStart.Surface, blueprint: craft); flight.BeginMission(); Replace(flight); }); }
                if (ImGui.Button("Save blueprint")) { var craft = blueprint; Enqueue(() => File.WriteAllText("sandbox-craft.json", craft.SaveBlueprint())); }
                ImGui.SameLine();
            }
            if (ImGui.Button("Load blueprint")) Enqueue(() => LoadBlueprint(File.ReadAllText("sandbox-craft.json")));
        }
        ImGui.TextWrapped("Asteroid warning: arrival begins at T+120s, away from the surface launch site. Warp forward in orbit, then inspect the persistent crater in map or flight view.");
        foreach (var e in Session.Bodies.Events!.States) ImGui.Text($"{e.Id}: {e.Phase}");
        if (ImGui.Button("View impact site")) Enqueue(() => {
            if (!Session.MapView) ToggleMap(); _mapFocus = "Terra"; _mapFocusShip = false; _impactFocus = true;
            _camera.YawRadians = 0; _camera.PitchRadians = -1.25; _camera.Distance = 30000;
        });
        if (Session.MapView)
        {
            if (ImGui.Button("Focus Ranger")) Enqueue(() => { _mapFocusShip = true; _impactFocus = false; _camera.Distance = 100; });
            foreach (var body in Session.System.Bodies)
            {
                ImGui.SameLine();
                if (ImGui.Button("Focus " + body.Name)) { string name = body.Name; Enqueue(() => {
                    _mapFocus = name; _mapFocusShip = false; _impactFocus = false; _camera.Distance = Session.System[name].Radius * 4; }); }
            }
        }
        if (ImGui.CollapsingHeader("Standard parts catalog"))
        {
            ImGui.TextWrapped("Build an axial core with zero, two or four side boosters. Landing supports are visual previews; deployment comes later.");
            foreach (var part in _catalog.Parts.Where(p => p.Top == (PartSize)_newSize))
                ImGui.Text($"{part.Name}: {part.DryMassKg:N0} kg dry");
        }
        if (ImGui.Checkbox("High visual quality", ref _high)) _renderer!.SetQuality(_high ? 4 : 1, _high ? 1 : 2.0 / 3);
        ImGui.TextWrapped(Session.Status);
        ImGui.TextWrapped("W/S: throttle +/-10% | RMB: orbit camera | wheel: zoom | M: map | , . /: warp | F5/F9: save/load");
        ImGui.TextWrapped("Prototype: burn direction is assisted. Touchdown speed is reported; damage and landing-gear deployment come later. G separates; increase throttle to ignite the next engine.");
        if (_error is not null) ImGui.TextWrapped(_error);
        ImGui.End();
    }
    public void Shutdown() { ClearPartMeshes(); _surface?.Dispose(); _sphere?.Dispose(); _ui?.Dispose(); _renderer?.Dispose(); }
}
