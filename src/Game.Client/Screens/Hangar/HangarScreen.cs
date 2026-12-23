using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Craft;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens.Hangar;

/// <summary>The vehicle assembly building: parts on the left, the craft in the middle, its numbers on the right.</summary>
/// <remarks>Files: this one is life cycle and input; HangarScreen.Overlay draws marks over the hall, HangarScreen.Bars the
/// bars and the part menu, HangarScreen.Files keeps designs and rolls them out.</remarks>
internal sealed partial class HangarScreen : IScreen
{
    private const float Margin = 10, BarHeight = 50;
    private readonly GameServices _services;
    private readonly HangarView _view;
    private readonly PartPictures _pictures;
    private readonly Toasts _toasts = new();
    private readonly IMouse? _mouse; private double _seconds; private bool _framed;
    // A press and release between two frames would otherwise go unnoticed.
    private bool _leftDown, _rightDown; private float _wheel;
    private bool _shelfBlocked, _pressed; private (string Node, double Left)? _shown;

    internal HangarRequest Request { get; }
    internal CraftLibrary Library { get; }
    internal HangarBench Bench { get; }
    internal OverlayStack Overlays { get; }
    internal ShelfPanel Shelf { get; }
    internal CraftPanel Panel { get; }

    /// <param name="work">Carries on with this instead of what the request or the last visit left.</param>
    internal HangarScreen(GameServices services, HangarRequest? request = null, CraftWork? work = null, CraftLibrary? library = null)
    {
        _services = services; Request = request ?? new();
        Library = library ?? CraftLibrary.For(services);
        work ??= Request.Design is { } asked ? new(asked) : Library.LoadDraft(Request.Workspace) ?? new(CraftDesign.Empty());
        var world = StartPlan.Home(services.Content); var last = Request.Launch is null ? services.Settings.LastStart : null;
        // Reckoned for the world it is most likely to fly to.
        if (last is not null) world = services.Content.All<WorldDefinition>("systems").FirstOrDefault(w => w.Id == last.System) ?? world; var grounds = Ground.Of(world.Build(), last?.Body ?? world.Site().Body);
        Bench = new(services.Parts, work.Design, grounds[0]); Remember(work); Overlays = new(services); _view = new(services);
        _pictures = new(services.Ui, services.Parts.Parts, services.IsCapture); Shelf = new(services, _pictures, Request);
        if (work.Design.Parts.Count > 0) Shelf.Query = Shelf.Query with { Category = null };
        Panel = new(Bench, _pictures, services.Parts, grounds) { Show = Show, Request = Request };
        Bench.Cue += Play; Bench.Said += (text, complaint) => _toasts.Add(text, complaint ? Theme.Warning : Theme.Accent); Bench.MenuRequested += OpenMenu;
        _mouse = services.Input.Mice.Count > 0 ? services.Input.Mice[0] : null;
        if (_mouse is not null) { _mouse.MouseDown += OnMouseDown; _mouse.Scroll += OnScroll; }
    }

    private void OnMouseDown(IMouse _, MouseButton button) { _leftDown |= button == MouseButton.Left; _rightDown |= button == MouseButton.Right; }
    private void OnScroll(IMouse _, ScrollWheel wheel) => _wheel += wheel.Y;

    // ---- each frame --------------------------------------------------------

    public void Update(double seconds)
    {
        _seconds = seconds; var ui = _services.Ui; Bench.Screen = ui.Size; Bench.Sensitivity = _services.Settings.CameraSensitivity;
        Bench.InvertCamera = _services.Settings.InvertCameraY;
        Bench.Camera.Margins = (Margin + ShelfPanel.Width, Margin + CraftPanel.Width, BarHeight, StripHeight + Margin * 2);
        if (!_framed) { Bench.FrameAll(); Bench.Camera.Settle(Bench.Screen); _framed = true; }

        var pointer = ReadPointer(seconds); bool pressed = pointer.Left && !_pressed, lifted = Bench.HoldingLifted; _pressed = pointer.Left;
        TurnWithKeys(seconds); Bench.Update(pointer, seconds);
        // The press that throws a part away must not pick up a new one from the card underneath.
        if (pressed) _shelfBlocked = lifted && Bench.Held is null;
        if (_shown is { } shown) _shown = shown.Left > seconds ? shown with { Left = shown.Left - seconds } : null;
        _services.Audio.SetMood("hangar"); KeepDraft(seconds);
    }

    private HangarPointer ReadPointer(double seconds)
    {
        if (WithPad) { _leftDown = _rightDown = false; _wheel = 0; return ReadPadPointer(seconds); }
        var ui = _services.Ui; var at = ui.Pointer; bool scripted = ui.ScriptedPointer is not null, covered = Covered(at);
        bool left = scripted ? ui.ScriptedPress : _leftDown || _mouse?.IsButtonPressed(MouseButton.Left) == true;
        bool right = !scripted && (_rightDown || _mouse?.IsButtonPressed(MouseButton.Right) == true), middle = !scripted
            && _mouse?.IsButtonPressed(MouseButton.Middle) == true;
        float wheel = scripted ? ui.ScriptedWheel : _wheel; _leftDown = _rightDown = false; _wheel = 0;
        if (Overlays.Any) return new(at, OverPanel: true);
        return new(at, left, right, middle, wheel, KeyDown(Key.ShiftLeft, Key.ShiftRight), KeyDown(Key.AltLeft, Key.AltRight), covered, Shelf.Contains(at));
    }
    private bool KeyDown(Key one, Key other) => _services.Input.Keyboards is { Count: > 0 } k && (k[0].IsKeyPressed(one) || k[0].IsKeyPressed(other));
    private bool Control => KeyDown(Key.ControlLeft, Key.ControlRight);

    /// <summary>Held keys move the view while there is nothing in the hand for them to move.</summary>
    private void TurnWithKeys(double seconds)
    {
        if (_services.IsCapture || Overlays.Any || Control || Bench.Snap.Where is { At: DesignSocket.Side }) return;
        float Axis(GameAction plus, GameAction minus) => (_services.Held(plus) ? 1 : 0) - (_services.Held(minus) ? 1 : 0);
        float turn = Axis(GameAction.HangarTurnRight, GameAction.HangarTurnLeft), rise = Axis(GameAction.HangarRaise, GameAction.HangarLower);
        if (turn != 0) Bench.Camera.Turn(new(-turn * (float)seconds * 260, 0));
        if (rise != 0) Bench.Slide(rise * seconds * Math.Max(3, Bench.Camera.Distance * .5));
    }

    public void Render(double alpha)
    {
        string? pointed = Bench.Held is null ? Bench.Hovered : null;
        _view.Highlight = pointed ?? Panel.Hovered ?? _shown?.Node ?? _menu?.Node; _view.HighlightAlone = pointed is null && _menu is null;
        _view.Draw(Bench, _seconds);
    }

    public void DrawUi(double seconds)
    {
        var screen = _services.Ui.Size; Focus.Allowed = true; Focus.Scope("hangar"); DrawOverlay();
        if (Shelf.Draw(new(Margin, BarHeight + Margin), screen.Y - BarHeight - Margin * 2, Bench.Held) is { } taken && !_shelfBlocked
            && !Overlays.Any)
            Bench.Take(taken.Id);
        Panel.Draw(new(screen.X - Margin - CraftPanel.Width, BarHeight + Margin), screen.Y - BarHeight - Margin * 2, Bench.Hovered);
        DrawBar(screen); DrawStrip(screen); DrawWelcome(screen); Panel.DrawPlaces(); DrawMenu(screen); OfferHall(); DrawPadMarks(screen);
        _toasts.Draw(Canvas.Foreground, new(Middle(screen), BarHeight + 16), seconds); Overlays.Draw(seconds);
    }

    /// <summary>Centre of the space left between the panels.</summary>
    private static float Middle(Vector2 screen) => (ShelfPanel.Width + screen.X - CraftPanel.Width) / 2;

    /// <summary>Whether a point of the window belongs to the interface. Worked out from the layout, because ImGui answers for the
    /// frame before and claims the mouse for as long as a drag that began on a card lasts.</summary>
    private bool Covered(Vector2 at)
    {
        var screen = _services.Ui.Size; if (at.Y < BarHeight || Shelf.Contains(at) || at.X > screen.X - Margin - CraftPanel.Width) return true;
        return Kit.Inside(at, _strip.Min, _strip.Max) || _welcome is { } w && Kit.Inside(at, w.Min, w.Max) || _menu is not null
            && Kit.Inside(at, _menuArea.Min, _menuArea.Max);
    }

    // ---- keys ----------------------------------------------------------------

    void IScreen.KeyDown(Key key)
    {
        if (Overlays.KeyDown(key)) return;
        if (key == Key.Escape) { Escape(); return; }
        if (_services.Keys.HangarActionFor(key, Control) is { } action) Do(action, KeyDown(Key.ShiftLeft, Key.ShiftRight));
        else if (_services.Keys.ActionFor(key) == GameAction.Help) Overlays.Push(new HangarHelpOverlay());
    }

    private void Do(GameAction action, bool shift = false)
    {
        switch (action)
        {
            case GameAction.HangarUndo: if (shift) Bench.Redo(); else Bench.Undo(); break;
            case GameAction.HangarRedo: Bench.Redo(); break;
            case GameAction.HangarSave: Save(); break;
            case GameAction.HangarOpen: Open(); break;
            case GameAction.HangarNew: StartNew(); break;
            case GameAction.HangarSearch: Shelf.FocusSearch(); break;
            case GameAction.HangarDelete: Bench.Discard(); break;
            case GameAction.HangarSymmetry: Bench.CycleSymmetry(shift ? -1 : 1); break;
            case GameAction.HangarAngleSnap: ToggleSteps(); break;
            case GameAction.HangarFrame: Bench.FrameAll(); break;
            case GameAction.HangarTurnLeft: Nudge(-1, 0); break;
            case GameAction.HangarTurnRight: Nudge(1, 0); break;
            case GameAction.HangarRaise: Nudge(0, 1); break;
            case GameAction.HangarLower: Nudge(0, -1); break;
        }
    }
    private void Nudge(int around, int along)
    {
        // What was nudged stays there until the stick or the cross moves on.
        if (Bench.Nudge(around, along)) { if (WithPad) Focus.Loose = _hand; return; }
        if (!WithPad || Bench.Held is not null) return;
        if (around != 0) Bench.Camera.Turn(new(-around * 40, 0)); else Bench.Slide(along * Bench.Camera.Distance * .08);
    }

    /// <summary>Lets go of one thing at a time and only then offers the way out.</summary>
    private void Escape()
    {
        if (_menu is not null) _menu = null;
        else if (Panel.Dismiss()) { }
        else if (Bench.Held is not null) Bench.Cancel();
        else Overlays.Push(new HangarMenuOverlay(this));
    }

    private void ToggleSteps() { Bench.AngleSnap = !Bench.AngleSnap; Play(HangarCue.Adjust); }

    /// <summary>Brings a part into view and lights it up for a moment.</summary>
    internal void Show(string node) { Bench.LookAt(node); _shown = (node, 2.5); }

    private void Play(HangarCue cue)
    {
        var (sound, rate) = cue switch
        {
            HangarCue.Pick => ("hangar.pick", 1.0), HangarCue.Snap => ("hangar.snap", 1), HangarCue.Reject => ("hangar.reject", 1),
                HangarCue.Discard => ("hangar.discard", 1),
            // A big stage lands with more weight than a thermometer.
            HangarCue.Place => ("hangar.place", Math.Clamp(1.25 - Bench.LastPlacedSize * .07, .75, 1.25)),
            HangarCue.PutBack or HangarCue.Undo => ("hangar.back", 1), _ => ("switch.mode", 1),
        };
        _services.Audio.Play(sound, 1, rate);
    }

    public void Dispose()
    {
        if (_mouse is not null) { _mouse.MouseDown -= OnMouseDown; _mouse.Scroll -= OnScroll; }
        WriteDraft(); Overlays.Clear(); Kit.KeyboardNavigation(false); _services.Audio.SetMood(null); _pictures.Dispose(); _view.Dispose();
    }
}
