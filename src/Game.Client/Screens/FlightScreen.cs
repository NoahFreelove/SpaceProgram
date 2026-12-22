using System;
using System.IO;
using Engine.Core;
using Game.Client.Flight;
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
    internal MapView Map { get; }
    internal FlightHud Hud { get; }
    internal bool MapOpen { get; private set; }

    internal FlightScreen(GameServices services, FlightSession session)
    {
        _services = services; _view = new(services); Map = new(services); Hud = new(services); Session = session; Map.Attach(Hud);
        Hud.Coach = new(services.Content, services.Settings.LearnedHints) { Enabled = services.Settings.ShowHints && !services.IsCapture };
        Hud.Coach.Learned += _ => { if (!_services.IsCapture) _services.Settings.Save(); };
        Camera.Distance = Math.Max(12, session.Active.Loadout.HeightMeters * 2.2); Subscribe();
        _mouse = services.Input.Mice.Count > 0 ? services.Input.Mice[0] : null;
        if (_mouse is not null) _mouse.Scroll += OnScroll;
    }
    internal static FlightSession StockFlight(GameServices s, LaunchKind launch) =>
        new(s.Content, s.Content.Get<WorldDefinition>("systems", "sol"), s.Parts.Assemble(PartSize.S, "starter", 3, true, PartSize.M, "heavy", 2), launch);

    private void Subscribe() => Session.EventRaised += e => { Hud.On(e); _services.Audio.On(e); };
    private void OnScroll(IMouse mouse, ScrollWheel wheel) { if (!_services.PointerFree) return; if (MapOpen) Map.Scroll(wheel.Y); else Camera.Scroll(wheel.Y); }
    internal void ToggleMap() => MapOpen = !MapOpen;

    public void FixedTick()
    {
        if (!_services.IsCapture)
        {
            double Axis(Key plus, Key minus) => (_services.KeyHeld(plus) ? 1 : 0) - (_services.KeyHeld(minus) ? 1 : 0);
            var c = Session.Controls;
            c.Pitch = Axis(Key.S, Key.W); c.Yaw = Axis(Key.A, Key.D); c.Roll = Axis(Key.Q, Key.E);
            double throttle = Axis(Key.ShiftLeft, Key.ControlLeft);
            if (throttle != 0) c.Throttle = Math.Clamp(c.Throttle + throttle * .6 * FlightSession.TickSeconds, 0, 1);
        }
        Session.Tick();
    }

    public void Update(double frameSeconds)
    {
        _frameSeconds = frameSeconds; if (_mouse is not null) { if (MapOpen) Map.Turn(_mouse, _services.PointerFree); else Camera.Update(_mouse, _services.PointerFree, _services.Settings); }
        Hud.Coach?.Update(Session, MapOpen);
        _services.Audio.Flight(Session, Session.Paused);
    }

    public void Render(double alpha)
    {
        var vessel = Session.Vessel;
        Camera.Focus = FlightView.RenderPosition(Session, vessel, alpha); Camera.Up = Session.Telemetry.Up; Camera.Axis = vessel.Parent.Rotation?.SpinAxis ?? Vec3d.UnitY;
        KeepAboveGround();
        if (MapOpen) Map.Frame(Session, _frameSeconds);
        _view.Draw(Session, MapOpen ? Map.Camera : Camera, alpha, MapOpen);
        _view.Finish();
    }

    private void KeepAboveGround()
    {
        var body = Session.Vessel.Parent; double time = Session.Clock.CurrentSeconds;
        Vec3d local = Camera.Position - body.AbsolutePosition(time), fixedDirection = (body.Rotation?.ToBodyFixed(local, time) ?? local).Normalized();
        double floor = body.SurfaceRadiusAt(fixedDirection) + 1;
        if (local.Length < floor) Camera.Focus += local.Normalized() * (floor - local.Length);
    }

    public void DrawUi(double frameSeconds) { if (MapOpen) Map.DrawUi(Session, Hud, frameSeconds); Hud.Planning = MapOpen && Map.SelectedNode == 0; Hud.Draw(Session, MapOpen, frameSeconds); }

    public void KeyDown(Key key)
    {
        var c = Session.Controls; string quicksave = Path.Combine(UserPaths.Saves, "quicksave.json");
        switch (key)
        {
            case Key.Escape: _services.App.Show(new MainMenuScreen(_services)); break;
            case Key.M: ToggleMap(); break;
            case Key.Space: Session.Stage(); break;
            case Key.Z: c.Throttle = 1; break;
            case Key.X: c.Throttle = 0; break;
            case Key.G: Session.ToggleGear(); break;
            case Key.T: c.Sas = c.Sas == SasMode.Off ? SasMode.Hold : SasMode.Off; break;
            case Key.R: c.Rcs = !c.Rcs; break;
            case Key.U: c.Lights = !c.Lights; break;
            case Key.P: Session.Paused = !Session.Paused; break;
            case Key.Period: Session.ChangeWarp(1); break;
            case Key.Comma: Session.ChangeWarp(-1); break;
            case Key.Slash: Session.RequestedWarp = 1; break;
            case Key.F2: Hud.Visible = !Hud.Visible; break;
            case Key.F5: UserPaths.WriteAtomically(quicksave, Session.Save()); break;
            case Key.F9 when File.Exists(quicksave): Session = FlightSession.Load(_services.Content, File.ReadAllText(quicksave)); Subscribe(); break;
        }
    }

    public void Dispose() { if (_mouse is not null) _mouse.Scroll -= OnScroll; _services.Audio.StopFlight(); _view.Dispose(); }
}
