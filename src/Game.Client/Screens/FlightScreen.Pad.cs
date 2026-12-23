using System;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Game.Client.Flight;
using Game.Client.Pads;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Screens;

// Flying with a pad. The left stick flies, the right one looks around, the triggers move a throttle that stays where it is put. A shoulder held
// down gives the other buttons a second meaning: left for what the craft has, right for its thrusters and for where the nose should point.
internal sealed partial class FlightScreen
{
    private const double SecondsToStage = .45, LookSpeed = 2.6, ZoomSpeed = 7, TriggerThrottle = 1.5 * ThrottlePerSecond; private const float PointerSpeed = 950;
    private double _charge, _asked = -10, _shoulder, _clock; private bool _charging, _hands, _pushed; private float _inset; private Vector2 _pointer = new(-1);

    /// <summary>Off the stick and on the instruments: directions walk through the switches instead of flying. The flight goes on.</summary>
    internal bool HandsOnPanel => _hands;
    /// <summary>What each button points the nose at while the right shoulder is held. Pressing it again just holds still.</summary>
    internal static readonly (PadButton Button, SasMode Mode)[] Headings =
    [
        (PadButton.Up, SasMode.Prograde), (PadButton.Down, SasMode.Retrograde), (PadButton.Left, SasMode.RadialIn), (PadButton.Right, SasMode.RadialOut),
        (PadButton.North, SasMode.Normal), (PadButton.South, SasMode.AntiNormal), (PadButton.West, SasMode.Maneuver), (PadButton.East, SasMode.Target),
    ];
    public bool PadScrolls => Overlays.Any || _hands && Focus.CanScroll;
    private PadPlace Here => MapOpen ? PadPlace.Map : PadPlace.Cockpit;

    public void PadDown(PadPress press)
    {
        if (Overlays.PadDown(press)) { _hands = false; return; }
        if (press.Tap) { if (_hands) Focus.TakeTab(press); return; }
        if (_hands && press.Layer == PadLayer.None && press.Button is not (PadButton.LeftBumper or PadButton.RightBumper) && Focus.Take(press)) return;
        if (press.Stick) return;
        if (MapOpen && Map.OnHandle && press is { Layer: PadLayer.None, Button: PadButton.Up or PadButton.Down }) { Map.Notch(press.Button == PadButton.Up ? 1 : -1); return; }
        if (press.Repeat) return;
        switch (press.Chord)
        {
            case { Button: PadButton.Start, Layer: PadLayer.None }: Overlays.Push(new PauseMenu(this)); return;
            case { Button: PadButton.Back, Layer: PadLayer.None }: _hands = !_hands; if (_hands) Lead(); return;
            case { Button: PadButton.East, Layer: PadLayer.None }: Back(); return;
            case { Layer: PadLayer.Right } chord when Array.Find(Headings, h => h.Button == chord.Button) is { Mode: not SasMode.Off } heading: Head(heading.Mode); return;
        }
        if (_services.Pad.Map.ActionFor(press.Chord, Here) is not { } info) return;
        if (info.Hold) { _charging = true; _charge = 0; return; }
        Do(info.Action);
        if (info.Action is GameAction.Programme or GameAction.PartList) { _hands = Hud.DrawerOpen; Hud.LeadsToDrawer = _hands; }
        else if (info.Action == GameAction.PlanTrip) { _hands = Map.TripOpen; Map.Lead("trip", _hands); }
        else if (info.Action == GameAction.ToggleMap) _hands = false;
    }
    /// <summary>Puts the first step where the player is most likely to go.</summary>
    private void Lead() { if (MapOpen) Map.Lead(null, true); else Hud.LeadsToDrawer = Hud.DrawerOpen; }

    /// <summary>One step out of whatever is open, down to stopping the clock from racing.</summary>
    private void Back()
    {
        if (Watch.Active) Watch.Stop();
        else if (Hud.PartOpen) Hud.ClosePart();
        else if (Hud.DrawerOpen) { Hud.CloseDrawer(); _hands = false; }
        else if (MapOpen && Map.Back()) _hands = false;
        else if (_hands) _hands = false;
        else if (MapOpen) ToggleMap();
        else if (Session.RequestedWarp > 1 || Session.AppliedWarp > 1) Do(GameAction.WarpStop);
        else return;
        _services.Audio.PlayUi(Audio.UiSound.Back);
    }

    private void Head(SasMode mode)
    {
        var c = Session.Controls;
        // One button for everything that has to do with the target: its port when there is one, then towards it, then away.
        if (mode == SasMode.Target)
            mode = c.Sas switch { SasMode.Dock => SasMode.Target, SasMode.Target => SasMode.AntiTarget, SasMode.AntiTarget => SasMode.Hold, _ => Session.Telemetry.Docking is not null ? SasMode.Dock : SasMode.Target };
        else if (c.Sas == mode) mode = SasMode.Hold;
        if (FlightHud.CanHold(Session, mode)) { c.Sas = mode; _services.Audio.PlayUi(Audio.UiSound.Click); }
        else { _services.Audio.PlayUi(Audio.UiSound.Error); Hud.Notify(FlightHud.WhyNot(Session, mode), Theme.Warning); }
    }

    public void PadLost()
    {
        _hands = _charging = false; if (!Overlays.Any) Overlays.Push(new PauseMenu(this));
    }

    /// <summary>What the stick and the triggers add to the keys. Runs with the simulation, so that a push means the same at any frame rate.</summary>
    private void ReadPad(double fine, ref Vec3d push)
    {
        var pad = _services.Pad; if (!pad.InUse) return;
        var c = Session.Controls; var s = _services.Settings; var stick = _hands || MapOpen ? Vector2.Zero : pad.Main; double x = stick.X * fine, y = stick.Y * fine;
        if (pad.Layer == PadLayer.Right) { push += new Vec3d(x, pad.Triggers * fine, y); return; }
        bool roll = pad.Layer == PadLayer.Left != s.PadRollFirst; c.Pitch = Math.Clamp(c.Pitch + (s.PadInvertPitch ? y : -y), -1, 1);
        if (roll) c.Roll = Math.Clamp(c.Roll - x, -1, 1); else c.Yaw = Math.Clamp(c.Yaw - x, -1, 1);
        // With the left shoulder held the triggers go all the way at once, which is a press and not a pull.
        if (pad.Layer == PadLayer.None && pad.Triggers is var pull and not 0) c.Throttle = Math.Clamp(c.Throttle + pull * fine * TriggerThrottle * FlightSession.TickSeconds, 0, 1);
    }

    private void UpdatePad(double seconds)
    {
        var pad = _services.Pad; _clock += seconds; PadGlyphs.Swapped = _services.Settings.PadSwapSticks;
        if (!pad.InUse || Overlays.Any) { _charging = false; PadGlyphs.Progress = 0; _services.Ui.PadPointer = null; _shoulder = 0; if (!pad.InUse) _hands = false; return; }
        _shoulder = pad.Layer == PadLayer.None || _hands && Hud.DrawerOpen ? 0 : _shoulder + seconds;
        Charge(pad, seconds);
        var view = pad.View * (float)(LookSpeed * _services.Settings.PadCameraSpeed * seconds); if (_services.Settings.PadInvertCamera) view.Y = -view.Y;
        if (PadScrolls) { }
        else if (pad.Layer == PadLayer.Left) Zoom((float)(pad.View.Y * ZoomSpeed * seconds));
        else if (MapOpen) Map.Camera.Turn(view.X, view.Y); else if (Watch.Active) Watch.Turn(view.X, view.Y); else Camera.Turn(view.X, view.Y);
        if (MapOpen && !_hands && pad.Layer == PadLayer.None && !Map.OnHandle) Zoom((float)(((pad.Held(PadButton.Up) ? 1 : 0) - (pad.Held(PadButton.Down) ? 1 : 0)) * ZoomSpeed * seconds));
        Point(pad, (float)seconds);
        if (pad.Layer == PadLayer.Right && !MapOpen && !Session.Controls.Rcs && Session.Active.Loadout.HasThrusters && pad.Main.Length() > .5f && _clock - _asked > 6)
        { _asked = _clock; Hud.Notify($"The thrusters are off. {Hud.KeyOf(GameAction.ToggleRcs)} turns them on", Theme.Warning); }
    }
    private void Zoom(float notches) { if (notches == 0) return; if (MapOpen) Map.Scroll(notches); else if (Watch.Active) Watch.Scroll(notches); else Camera.Scroll(notches); }

    private void Charge(PadInput pad, double seconds)
    {
        if (!_charging) { PadGlyphs.Progress = Math.Max(0, PadGlyphs.Progress - (float)seconds * 6); return; }
        bool held = pad.Map[GameAction.Stage] is { } chord && pad.Held(chord.Button) && pad.Layer == chord.Layer; _charge += seconds; PadGlyphs.Progress = (float)Math.Min(1, _charge / SecondsToStage);
        if (held && _charge >= SecondsToStage) { _charging = false; Do(GameAction.Stage); return; }
        if (held) return;
        _charging = false; if (_clock - _asked > 3) { _asked = _clock; Hud.Notify($"Hold {Hud.KeyOf(GameAction.Stage)} until the ring closes", Theme.Dim); }
    }

    /// <summary>On the map the left stick pushes a pointer, because an orbit has no list of places to walk through. It slows down over things that can be chosen,
    /// and slides onto the nearest one when it is let go of.</summary>
    private void Point(PadInput pad, float seconds)
    {
        if (!MapOpen) _pushed = false;
        if (!MapOpen || _hands) { _services.Ui.PadPointer = null; _services.Ui.PadPress = false; return; }
        var screen = _services.Ui.Size; if (_pointer.X < 0) _pointer = screen * new Vector2(.5f, .42f);
        var push = pad.Layer == PadLayer.None ? pad.Main : Vector2.Zero; var near = Map.Nearest(_pointer); bool pressing = pad.Held(PadButton.South) && pad.Layer == PadLayer.None;
        float distance = near is { } at ? Vector2.Distance(at, _pointer) : float.PositiveInfinity;
        _pushed |= push != Vector2.Zero || pressing; Map.Unasked = !_pushed;
        if (push != Vector2.Zero) _pointer += new Vector2(push.X, -push.Y) * PointerSpeed * seconds * (distance < 16 && !pressing ? .45f : 1);
        else if (near is { } spot && distance < 34 && !pressing) _pointer += (spot - _pointer) * (1 - MathF.Exp(-seconds * 18));
        _pointer = Vector2.Clamp(_pointer, new(4), screen - new Vector2(4)); _services.Ui.PadPointer = _pointer; _services.Ui.PadPress = pressing;
    }

    private void DrawPad(Vector2 screen)
    {
        _inset = 0; var pad = _services.Pad; Focus.Allowed = _hands || Overlays.Any; Focus.Scope(MapOpen ? "map" : "cockpit"); if (!pad.InUse || Overlays.Any) return;
        if (MapOpen && Map.LeadsTo is not null) _hands = true; else if (_hands && MapOpen && Map.PanelsGone) _hands = false;
        if (_services.Ui.PadPointer is { } at) PadPointer.Draw(Canvas.Foreground, at, _services.Ui.PadPress);
        if (_charging && Hud.StageNext is { } next)
            PadBar.Draw(Canvas.Foreground, new(screen.X / 2, screen.Y - 286), [(PadGlyphs.Of(_services.Pad.Map[GameAction.Stage]!.Value.Button, true), next)]);
        if (_shoulder > .22)
        { PadLegend.Draw(pad, Here, screen, (float)Math.Min(1, (_shoulder - .22) / .12), Headings); _inset = PadLegend.Top + PadLegend.Height + 8 - (MapOpen ? 56 : 16); return; }
        if (!Hud.Visible || !_hands && !MapOpen) return;
        _inset = 34; float y = MapOpen ? 66 : 28;
        if (_hands) PadBar.Draw(Canvas.Foreground, new(screen.X / 2, y), [(PadGlyphs.Pad(), "Move"), (PadGlyphs.Of(PadButton.South), "Press"), (PadGlyphs.Of(PadButton.East), MapOpen ? "Back to the map" : "Back to flying")]);
        else PadBar.Draw(Canvas.Foreground, new(screen.X / 2, y), [(PadGlyphs.Main(), "Point"), (PadGlyphs.Of(PadButton.South), "Choose"), (PadGlyphs.View(), "Turn"),
            (PadGlyphs.Pad(StickWay.Along), "Zoom"), (Hud.KeyOf(GameAction.NextFocus), "Next world"), (PadGlyphs.Of(PadButton.Back), "Panels"), (PadGlyphs.Of(PadButton.East), "Cockpit")]);
    }
}
