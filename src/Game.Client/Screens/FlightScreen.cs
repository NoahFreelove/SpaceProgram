using System;
using System.IO;
using Engine.Core;
using Game.Client.Flight;
using Game.Client.Ui;
using Game.Client.Visuals;
using Game.Core.Flight;
using Game.Craft;
using Silk.NET.Input;

namespace Game.Client.Screens;

/// <summary>Flying: owns the session and wires it to view, HUD, map and audio.</summary>
internal sealed class FlightScreen : IScreen
{
    private readonly GameServices _services;
    private readonly FlightView _view;
    private readonly IMouse? _mouse; private double _frameSeconds;
    internal FlightSession Session { get; private set; }
    internal FlightCamera Camera { get; } = new();
    internal EventCamera Watch { get; } = new();
    internal MapView Map { get; }
    internal FlightHud Hud { get; }
    internal OverlayStack Overlays { get; }
    internal bool MapOpen { get; private set; }

    internal FlightScreen(GameServices services, FlightSession session)
    {
        _services = services; _view = new(services); Map = new(services); Hud = new(services); Overlays = new(services); Session = session; Map.Attach(Hud);
        Hud.Coach = new(services.Content, services.Settings.LearnedHints) { Enabled = services.Settings.ShowHints && !services.IsCapture };
        Hud.Coach.Learned += _ => { if (!_services.IsCapture) _services.Settings.Save(); };
        Camera.Distance = Math.Max(12, session.Active.Loadout.HeightMeters * 2.2); Subscribe();
        if (!services.IsCapture && session.Vessel.Mode == Engine.Sim.VesselMode.Landed && session.MissionSeconds < 1) _launch = session.Save();
        _mouse = services.Input.Mice.Count > 0 ? services.Input.Mice[0] : null;
        if (_mouse is not null) _mouse.Scroll += OnScroll;
    }
    internal static FlightSession StockFlight(GameServices s, LaunchKind launch) =>
        new(s.Content, s.Content.Get<WorldDefinition>("systems", "sol"), s.Parts.Assemble(PartSize.S, "starter", 3, true, PartSize.M, "heavy", 2), launch);

    private void Subscribe() => Session.EventRaised += e =>
    {
        Hud.On(e); _services.Audio.On(e);
        if (e.Kind is FlightEventKind.Destroyed or FlightEventKind.PartFailed or FlightEventKind.Overheating && e.Subject == Session.Active.VesselName) Watch.Stop();   // the craft needs its pilot
    };
    private void OnScroll(IMouse mouse, ScrollWheel wheel) { if (!_services.PointerFree) return; if (MapOpen) Map.Scroll(wheel.Y); else if (Watch.Active) Watch.Scroll(wheel.Y); else Camera.Scroll(wheel.Y); }
    internal void ToggleMap() { MapOpen = !MapOpen; Watch.Stop(); }
    internal void WatchEvent() { MapOpen = false; Watch.Toggle(Session); }

    public void FixedTick()
    {
        if (!_services.IsCapture)
        {
            if (Overlays.Any) return;
            double Axis(GameAction plus, GameAction minus) => (_services.Held(plus) ? 1 : 0) - (_services.Held(minus) ? 1 : 0);
            var c = Session.Controls;
            c.Pitch = Axis(GameAction.PitchUp, GameAction.PitchDown); c.Yaw = Axis(GameAction.YawLeft, GameAction.YawRight); c.Roll = Axis(GameAction.RollLeft, GameAction.RollRight);
            c.Translate = new(Axis(GameAction.TranslateRight, GameAction.TranslateLeft), Axis(GameAction.TranslateForward, GameAction.TranslateBack), Axis(GameAction.TranslateUp, GameAction.TranslateDown));
            double throttle = Axis(GameAction.ThrottleUp, GameAction.ThrottleDown);
            if (throttle != 0) c.Throttle = Math.Clamp(c.Throttle + throttle * .6 * FlightSession.TickSeconds, 0, 1);
        }
        Session.Tick(); _view.Tick(Session);
    }

    public void Update(double frameSeconds)
    {
        _frameSeconds = frameSeconds; if (_mouse is not null) { if (MapOpen) Map.Turn(_mouse, _services.PointerFree); else if (Watch.Active) Watch.Turn(_mouse, _services.PointerFree, _services.Settings); else Camera.Update(_mouse, _services.PointerFree, _services.Settings); }
        if (Hud.Coach is { } coach) { if (!_services.IsCapture) coach.Enabled = _services.Settings.ShowHints; coach.Update(Session, MapOpen); }
        _services.Audio.Flight(Session, Session.Paused || Overlays.Any, cameraDistance: Camera.Distance);
    }

    public void Render(double alpha)
    {
        var vessel = Session.Vessel;
        Camera.Focus = FlightView.RenderPosition(Session, vessel, alpha); Camera.Up = Session.Telemetry.Up; Camera.Axis = vessel.Parent.Rotation?.SpinAxis ?? Vec3d.UnitY;
        KeepAboveGround(Camera, vessel.Parent);
        if (MapOpen) Map.Frame(Session, _frameSeconds); else Watch.Frame(Session, _frameSeconds);
        if (Watch.Active) KeepAboveGround(Watch.Camera, vessel.Parent);
        _view.Draw(Session, MapOpen ? Map.Camera : Watch.Active ? Watch.Camera : Camera, alpha, MapOpen);
        _view.Finish();
    }

    private void KeepAboveGround(FlightCamera camera, Engine.Sim.CelestialBody body)
    {
        double time = Session.Clock.CurrentSeconds;
        Vec3d local = camera.Position - body.AbsolutePosition(time), fixedDirection = (body.Rotation?.ToBodyFixed(local, time) ?? local).Normalized();
        double floor = body.SurfaceRadiusAt(fixedDirection) + 1;
        if (local.Length < floor) camera.Focus += local.Normalized() * (floor - local.Length);
    }

    public void DrawUi(double frameSeconds)
    {
        if (MapOpen) Map.DrawUi(Session, Hud, frameSeconds); Hud.Planning = MapOpen && Map.SelectedNode == 0;
        bool instruments = Hud.Visible; Hud.TopInset = MapOpen ? 0 : Watch.DrawUi(_services, Session, ImGuiNET.ImGui.GetIO().DisplaySize, instruments, frameSeconds);
        Hud.Visible &= !Watch.Active; Hud.Draw(Session, MapOpen, frameSeconds); Hud.Visible = instruments; Overlays.Draw(frameSeconds);
    }

    public void KeyDown(Key key)
    {
        if (Overlays.KeyDown(key)) return;
        if (key == Key.Escape) { Overlays.Push(new PauseMenu(this)); return; }
        var c = Session.Controls;
        switch (_services.Keys.ActionFor(key))
        {
            case GameAction.Help: Overlays.Push(new HelpOverlay()); break;
            case GameAction.ToggleMap: ToggleMap(); break;
            case GameAction.NextFocus when MapOpen: Map.NextFocus(Session); break;
            case GameAction.WatchEvent: WatchEvent(); break;
            case GameAction.Stage: Session.Stage(); break;
            case GameAction.ThrottleFull: c.Throttle = 1; break;
            case GameAction.ThrottleCut: c.Throttle = 0; break;
            case GameAction.ToggleGear: Session.ToggleGear(); break;
            case GameAction.ToggleSas: c.Sas = c.Sas == SasMode.Off ? SasMode.Hold : SasMode.Off; break;
            case GameAction.ToggleRcs: c.Rcs = !c.Rcs; break;
            case GameAction.ToggleLights: c.Lights = !c.Lights; break;
            case GameAction.ToggleBrakes: Hud.Brakes = !Hud.Brakes; break;
            case GameAction.CycleSpeedFrame: FlightHud.CycleFrame(Session); break;
            case GameAction.Pause: Session.Paused = !Session.Paused; break;
            case GameAction.WarpUp: Session.CancelWarp(); Session.ChangeWarp(1); break;
            case GameAction.WarpDown: Session.CancelWarp(); Session.ChangeWarp(-1); break;
            case GameAction.WarpStop: Session.CancelWarp(); Session.RequestedWarp = 1; break;
            case GameAction.ToggleHud: Hud.Visible = !Hud.Visible; break;
            case GameAction.QuickSave: QuickSave(); break;
            case GameAction.QuickLoad: QuickLoad(); break;
        }
    }

    private void QuickSave()
    {
        try { GameFlow.Saves.Write(Session, "Quicksave", SaveStore.QuickSave); Hud.Notify("Quicksaved", Theme.Good); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Hud.Notify($"Could not save: {ex.Message}", Theme.Danger); }
    }
    private void QuickLoad()
    {
        if (GameFlow.Saves.Find(SaveStore.QuickSave) is not { } entry) { Hud.Notify("There is no quicksave yet", Theme.Warning); return; }
        if (GameFlow.TryRead(_services, GameFlow.Saves, entry, out var session) is { } problem) Hud.Notify(problem, Theme.Danger); else { Resume(session!); Hud.Notify("Quicksave loaded", Theme.Good); }
    }

    /// <summary>State before liftoff, kept so the flight can be flown again.</summary>
    private string? _launch;
    internal bool CanRevert => _launch is not null && Session.MissionSeconds > 0;
    internal void Revert() { if (_launch is null) return; Resume(FlightSession.Load(_services.Content, _launch)); Hud.Notify("Back on the pad"); }
    private void Resume(FlightSession session) { Session = session; Subscribe(); }

    public void Dispose() { Overlays.Clear(); Kit.KeyboardNavigation(false); if (_mouse is not null) _mouse.Scroll -= OnScroll; _services.Audio.StopFlight(); _view.Dispose(); }
}
