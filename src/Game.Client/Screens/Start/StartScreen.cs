using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Engine.Sim;
using Game.Client.Pads;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.Vehicles;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens.Start;

/// <summary>What somebody wants to fly, and what comes before and after.</summary>
/// <param name="Back">Where the way back leads, and what it is called.</param>
/// <param name="Fly">Shows the flight. The caller knows where one goes when it is over.</param>
/// <param name="Craft">Opens the shelf of ready-made craft; null when there is no choice, because it has just been rolled out.</param>
internal sealed record StartRequest(CraftLoadout Loadout, string Name, Action Back, string BackLabel, Action<FlightSession, string?> Fly, Action<StartScreen>? Craft = null);

/// <summary>Any world, any way: the list of worlds on the left, the chosen one in the middle, and the ways to begin there on the right. Two clicks are
/// enough. Everything else has a sensible answer already and is a page further on.</summary>
internal sealed partial class StartScreen : IScreen
{
    internal enum Page { Ways, Orbit, Spot }
    private const float Margin = 20, LeftWidth = 372, RightWidth = 372, Inside = 18;
    private readonly GameServices _services; private readonly GlobeView _globe; private readonly Toasts _toasts = new(); private bool _painting = true, _wanted; private Vector2 _pressedAt; private bool _dragging;

    internal StartRequest Request { get; private set; }
    internal StartChoice Choice { get; }
    private Hangar.PartPictures? _pictures;
    /// <summary>Of the craft on the shelf, for whoever opens it.</summary>
    internal Hangar.PartPictures Pictures => _pictures ??= new(_services.Ui, _services.Parts.Parts, _services.IsCapture);
    internal OverlayStack Overlays { get; }
    internal Page Current { get; private set; }

    internal StartScreen(GameServices services, StartRequest request)
    {
        _services = services; Request = request; Choice = Remembered(services, request); Overlays = new(services); _globe = new(services); Meet();
    }
    /// <summary>Turns to the world that was chosen.</summary>
    internal void Meet() => _globe.Show(Choice.System.Definition, Choice.Body, StartChoice.BestSide(_services.Content, Choice.Body));
    /// <summary>Another craft for the same start.</summary>
    internal void Take(CraftLoadout loadout, string name) { Request = Request with { Loadout = loadout, Name = name }; Choice.Craft = loadout; }

    // ---- each frame -----------------------------------------------------------

    public bool PadScrolls => Overlays.Any;
    public void Update(double seconds)
    {
        _services.Audio.SetMood("hangar"); if (!Overlays.Any && _services.Pad.View is { } stick && stick.LengthSquared() > .001f) _globe.Drag(new Vector2(-stick.X, stick.Y) * (float)seconds * 700);
        _globe.Update(_services.IsCapture ? 0 : seconds); if (_services.IsCapture) _globe.Arrive();
    }
    public void Render(double alpha)
    {
        // Pictures are painted into the window itself, before what shall be seen in it.
        if (_painting) { var pictures = WorldPictures.For(_services); _painting = pictures.PaintNext(Choice.Systems); while (_painting && _services.Renderer.WaitForTerrain) _painting = pictures.PaintNext(Choice.Systems); }
        Vector2 screen = _services.Ui.Size; float left = Margin + LeftWidth, right = screen.X - Margin - RightWidth; bool ringed = Flight.FlightView.AppearanceOf(_services.Content, Choice.Body).Rings is not null;
        _globe.Middle = new((left + right) / 2 / screen.X, .5f); double share = Math.Min(.4, (right - left) / screen.Y * (ringed ? .26 : .45));
        // The whole orbit has to be seen while its height is chosen.
        if (Current == Page.Orbit) share = Math.Min(share, Math.Min(.42, (right - left) / screen.Y * .46) / (1 + Choice.OrbitAltitude / Choice.Body.Radius)); _globe.Come(share); if (_services.IsCapture) _globe.Arrive(); _globe.Turning = Current == Page.Ways; _globe.Render();
    }

    public void DrawUi(double frameSeconds)
    {
        var screen = ImGui.GetIO().DisplaySize; Focus.Scope("start"); Kit.KeyboardNavigation(!Overlays.Any);
        if (!_wanted) { _wanted = true; Focus.Want(StartChoice.Name(Offered)); }
        // One window for all of it, so that arrow keys walk across.
        var canvas = Kit.BeginArea("start", Vector2.Zero, screen); DrawGlobeArea(canvas, screen);
        DrawWorlds(canvas, new(Margin, Margin), new(LeftWidth, screen.Y - Margin * 2));
        Vector2 at = new(screen.X - Margin - RightWidth, Margin), size = new(RightWidth, screen.Y - Margin * 2); Kit.Glass(canvas, at, at + size, name: "start here"); at += new Vector2(Inside, 14); size -= new Vector2(Inside * 2, 28);
        if (Current != Page.Ways && !Choice.Allows(_opened)) Current = Page.Ways;
        switch (Current) { case Page.Orbit: DrawOrbit(canvas, at, size); break; case Page.Spot: DrawSpot(canvas, at, size); break; default: DrawWays(canvas, at, size); break; }
        Kit.EndPanel(); DrawPadHints(screen); _toasts.Draw(Canvas.Foreground, new(screen.X / 2, 26), frameSeconds); Overlays.Draw(frameSeconds, true);
    }

    // ---- the worlds -------------------------------------------------------------

    private void DrawWorlds(Canvas canvas, Vector2 at, Vector2 size)
    {
        Kit.Glass(canvas, at, at + size, name: "worlds"); const float foot = 104; Kit.Caption(canvas, at + new Vector2(Inside, 16), size.X - Inside * 2, "Where to?");
        ImGui.SetCursorScreenPos(at + new Vector2(8, 36)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("list", new(size.X - 12, size.Y - 40 - foot), ImGuiChildFlags.None, ImGuiWindowFlags.NavFlattened); ImGui.PopStyleVar(); Focus.Region();
        var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); const float tile = 68, tall = 86; float width = size.X - 24, y = origin.Y + 2, chosen = -1;
        foreach (var system in Choice.Systems)
        {
            if (Choice.Systems.Count > 1)
            {
                DrawSystem(list, system, new(origin.X, y), new(width, 32)); y += 36; if (!ReferenceEquals(system, Choice.System)) continue;
                // A word about the system where there is room for it.
                var about = Fonts.Small.Wrap(system.Definition.Description ?? "", width - 24); float rows = 1, across = 0; foreach (var g in system.Groups) { if (across > 0 && (g.Apart || across + g.Worlds.Count * tile > width + 1)) { across = 0; rows++; } across += g.Worlds.Count * tile; while (across > width + 1) { across -= width; rows++; } }
                if (Choice.Systems.Count * 36 + rows * (tall + 4) + about.Count * 17 + 24 < size.Y - 40 - foot) { foreach (string line in about) { list.Text(Fonts.Small, new(origin.X + 10, y), line, Theme.Color(Theme.Dim)); y += 17; } y += 8; }
            }
            float x = 0;
            foreach (var group in system.Groups)
            {
                if (x > 0 && (group.Apart || x + group.Worlds.Count * tile > width + 1)) { x = 0; y += tall + 4; }
                // A planet and its moons share a tray.
                if (group.Worlds.Count > 1) list.Fill(new(origin.X + x + 1, y), new(origin.X + Math.Min(width, x + group.Worlds.Count * tile) - 1, y + tall), Theme.Color(new Vector4(.5f, .7f, .9f, .05f)), 6);
                for (int i = 0; i < group.Worlds.Count; i++)
                {
                    if (x + tile > width + 1) { x = 0; y += tall + 4; }
                    DrawWorld(list, system, group.Worlds[i], new(origin.X + x, y), new(tile, tall), i > 0); if (ReferenceEquals(group.Worlds[i], Choice.Body)) chosen = y - origin.Y; x += tile;
                }
            }
            y += tall + 10;
        }
        ImGui.SetCursorScreenPos(new(origin.X, y)); ImGui.Dummy(new(1, 1));
        // The chosen world comes into view when it changes, and the heading above it as well where there is room.
        if (chosen >= 0 && !ReferenceEquals(_inView, Choice.Body)) { _inView = Choice.Body; float room = ImGui.GetWindowHeight(), top = ImGui.GetScrollY(); if (chosen + tall + 8 > top + room) ImGui.SetScrollY(chosen + tall + 8 - room); else if (chosen - 44 < top) ImGui.SetScrollY(Math.Max(0, chosen - 44)); }
        ImGui.EndChild(); DrawCraft(canvas, new(at.X + Inside, at.Y + size.Y - foot), size.X - Inside * 2);
    }

    private CelestialBody? _inView;

    /// <summary>One line for each system. Only one is open at a time, or the list would grow with every pack.</summary>
    private void DrawSystem(Canvas canvas, SystemWorlds system, Vector2 at, Vector2 size)
    {
        bool open = ReferenceEquals(system, Choice.System); if (Kit.Hit("system " + system.Definition.Id, at, size, out _, out float glow, system.Definition.Description is { Length: > 0 } about ? about : null, minor: open) && !open) { Choice.Pick(system, StartChoice.MainOf(system)); Meet(); }
        if (glow > 0) canvas.Fill(at + new Vector2(1, 0), at + size - new Vector2(1, 0), Theme.Color(new Vector4(.5f, .7f, .9f, .1f), glow), 6);
        uint ink = Theme.Color(open ? Theme.Accent : Theme.Mix(Theme.Dim, Theme.Text, glow)); Vector2 c = at + new Vector2(15, size.Y / 2);
        if (open) { canvas.Line(c + new Vector2(-4, -2), c + new Vector2(0, 2), ink, 1.5f); canvas.Line(c + new Vector2(0, 2), c + new Vector2(4, -2), ink, 1.5f); } else { canvas.Line(c + new Vector2(-2, -4), c + new Vector2(2, 0), ink, 1.5f); canvas.Line(c + new Vector2(2, 0), c + new Vector2(-2, 4), ink, 1.5f); }
        float x = at.X + size.X - 16; foreach (var sun in system.System.Suns.Take(4).Reverse()) { nint picture = _services.Ui is { } && _services.Renderer is not null ? WorldPictures.For(_services)[system.Definition.Id, sun.Name] : 0; if (picture != 0) canvas.Image(picture, new(x - 9, c.Y - 9), new(x + 9, c.Y + 9)); x -= 20; }
        canvas.Text(Fonts.Strong, new(at.X + 28, c.Y), Fonts.Strong.Fit(system.Definition.Name, x - at.X - 34), ink, new(0, .5f));
    }

    private void DrawWorld(Canvas canvas, SystemWorlds system, CelestialBody body, Vector2 at, Vector2 size, bool small)
    {
        ImGui.PushID(system.Definition.Id); bool on = ReferenceEquals(body, Choice.Body), clicked = Kit.Hit(body.Name, at, size, out bool over, out float glow); ImGui.PopID();
        // A pad picks by moving, and its button goes on to the ways.
        if (clicked && Focus.On) Focus.Want(StartChoice.Name(Offered)); if ((clicked || over && Focus.On) && !on) { Choice.Pick(system, body); Meet(); on = true; }
        if (on) { canvas.Fill(at + new Vector2(1, 0), at + size - new Vector2(1, 0), Theme.Color(new Vector4(.15f, .205f, .28f, 1)), 6); canvas.Outline(at + new Vector2(1, 0), at + size - new Vector2(1, 0), Theme.Color(Theme.Accent, .8f), 6); }
        else if (glow > 0) canvas.Fill(at + new Vector2(1, 0), at + size - new Vector2(1, 0), Theme.Color(new Vector4(.5f, .7f, .9f, .1f), glow), 6);
        float half = small ? 21 : 28; Vector2 middle = at + new Vector2(size.X / 2, 36); nint picture = _services.Ui is { } && _services.Renderer is not null ? WorldPictures.For(_services)[system.Definition.Id, body.Name] : 0;
        if (picture != 0) canvas.Image(picture, middle - new Vector2(half), middle + new Vector2(half));
        else { var c = Flight.FlightView.AppearanceOf(_services.Content, body).MidColor; canvas.Disc(middle, half * .8f, Theme.Color(new Vector4(MathF.Sqrt(c[0]), MathF.Sqrt(c[1]), MathF.Sqrt(c[2]), .5f))); }
        canvas.Text(Fonts.Small, at + new Vector2(size.X / 2, size.Y - 13), Fonts.Small.Fit(body.Name, size.X - 4), Theme.Color(on ? Theme.Text : Theme.Mix(Theme.Dim, Theme.Text, glow)), new(.5f, .5f));
    }

    private void DrawCraft(Canvas canvas, Vector2 at, float width)
    {
        canvas.Rule(at, width, Theme.Color(Theme.Line)); canvas.Text(Fonts.Strong, at + new Vector2(0, 22), Fonts.Strong.Fit(Request.Name, width - 110), Theme.Color(Theme.Text), new(0, .5f));
        canvas.Text(Fonts.Small, at + new Vector2(0, 40), $"{Format.Mass(Request.Loadout.MassKg)}, tanks full", Theme.Color(Theme.Dim), new(0, .5f));
        if (Request.Craft is { } open) { ImGui.SetCursorScreenPos(new(at.X + width - 96, at.Y + 15)); if (Kit.Button("Change", new(96, 30), tip: "Fly something else")) open(this); }
        ImGui.SetCursorScreenPos(new(at.X - 8, at.Y + 60)); if (Kit.Button(Request.BackLabel, new(width + 16, 32), ButtonKind.Quiet)) Request.Back();
    }

    // ---- the globe -----------------------------------------------------------------

    private void DrawGlobeArea(Canvas canvas, Vector2 screen)
    {
        Vector2 min = new(Margin * 2 + LeftWidth, 0), size = new(screen.X - Margin * 4 - LeftWidth - RightWidth, screen.Y - 44);
        ImGui.SetCursorScreenPos(min); ImGui.InvisibleButton("globe", size); bool over = ImGui.IsItemHovered(), held = ImGui.IsItemActive(); var io = ImGui.GetIO();
        var focus = Focus.Item("The globe", ImGui.GetItemID(), _globe.Centre - new Vector2(30), new(60), minor: true);
        if (over && io.MouseWheel != 0) _globe.Zoom(io.MouseWheel);
        if (ImGui.IsItemActivated()) { _pressedAt = io.MousePos; _dragging = false; }
        if (held && Vector2.Distance(io.MousePos, _pressedAt) > 4) _dragging = true; if (held && _dragging) _globe.Drag(io.MouseDelta);
        if (ImGui.IsItemDeactivated() && !_dragging && over && _globe.Under(io.MousePos) is { } at) Point(at.Latitude, at.Longitude);
        if (focus.Pressed && _globe.Under(_globe.Centre) is { } middle) Point(middle.Latitude, middle.Longitude);
        if (Current == Page.Orbit) DrawOrbitLine(canvas);
        if (Current == Page.Spot) DrawPlaces(canvas, over && !held);
        if (focus.On) { canvas.Ring(_globe.Centre, 16, Theme.Color(Theme.Accent), 1.5f); canvas.Disc(_globe.Centre, 2, Theme.Color(Theme.Accent)); }
    }
    /// <summary>Somebody pointed at the ground, which from the first page also means that they want to choose a spot.</summary>
    private void Point(double latitude, double longitude)
    {
        if (!FlightStart.HasGround(Choice.Body) || Current == Page.Orbit) return; Choice.PointAt(latitude, longitude); if (Current == Page.Ways) Open(Choice.Way == StartWay.Orbit ? StartWay.Ground : Choice.Way);
    }

    /// <summary>The last way that was flown, if this world allows it.</summary>
    private StartWay Offered => Choice.Allows(Choice.Way) ? Choice.Way : StartWay.Orbit;
    private StartWay _opened = StartWay.Ground;
    /// <summary>The page behind one of the ways.</summary>
    internal void Open(StartWay way) { _opened = way; Current = way == StartWay.Orbit ? Page.Orbit : Page.Spot; if (Current == Page.Spot) { var spot = Choice.SpotFor(way); _globe.GoTo(spot.Latitude, spot.Longitude); } }

    // ---- going ----------------------------------------------------------------------

    internal void Go(StartWay way) { if (Choice.Allows(way) && Begin(_services, Request, Choice, way) is { } problem) Complain(problem); }
    internal void Complain(string problem) => _toasts.Add(problem, Theme.Danger, 8);
    /// <summary>What was chosen last time, for this craft.</summary>
    internal static StartChoice Remembered(GameServices services, StartRequest request) => new(services.Content, request.Loadout, services.Settings.LastStart);
    /// <summary>Off it goes. Returns a readable reason when it cannot.</summary>
    internal static string? Begin(GameServices services, StartRequest request, StartChoice choice, StartWay way)
    {
        choice.Way = way; var start = choice.For(way); FlightSession.Begun begun;
        try { begun = FlightSession.Begin(services.Content, choice.System.Definition, request.Loadout, start, request.Name, choice.Events); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException) { return ex.Message; }
        services.Settings.LastStart = start; if (!services.IsCapture) services.Settings.Save();
        request.Fly(begun.Session, begun.Held ? "It cannot stand by itself on this ground. A stand holds it until the engines take the weight."
            : way == StartWay.Orbit ? null : choice.AboutSpot(way) ?? (way == StartWay.Descent && choice.LegsAreHigherUp ? "Its legs are further up. Drop the stages below them before you land." : null)); return null;
    }
    private void Back() { if (Current != Page.Ways) Current = Page.Ways; else Request.Back(); }

    public void KeyDown(Key key)
    {
        if (Overlays.KeyDown(key)) return;
        switch (key)
        {
            case Key.Escape: _services.Audio.PlayUi(Audio.UiSound.Click); Back(); break;
            case Key.A: _globe.Drag(new(60, 0)); break; case Key.D: _globe.Drag(new(-60, 0)); break; case Key.W: _globe.Drag(new(0, 60)); break; case Key.S: _globe.Drag(new(0, -60)); break;
            case Key.Number1 or Key.Number2 or Key.Number3 or Key.Number4: Go((StartWay)(key - Key.Number1)); break;
        }
    }
    public void PadDown(PadPress press)
    {
        if (Overlays.PadDown(press)) return;
        if (press is { Tap: false, Repeat: false, Button: PadButton.Start }) { Overlays.Push(new StartMenuOverlay(this)); return; }
        if (!Focus.Take(press) && press is { Tap: false, Repeat: false, Button: PadButton.East }) { Focus.Want(StartChoice.Name(Offered)); Back(); }
    }
    private void DrawPadHints(Vector2 screen)
    {
        if (!Focus.Shown || Overlays.Any) return;
        PadBar.Draw(Canvas.Foreground, new((LeftWidth + screen.X - RightWidth) / 2, screen.Y - 24), [(PadGlyphs.Pad(), "Move"), (PadGlyphs.Of(PadButton.South), "Choose"), (PadGlyphs.View(), "Turn"), (PadGlyphs.Of(PadButton.East), "Back")]);
    }

    public string Called => "you were choosing where to start";
    public string Details => $"{Choice.System.Definition.Id}, {Choice.Body.Name}, {Current}";
    public IEnumerable<WayOn> WaysOn() { yield return new(Request.BackLabel, "Nothing has been flown yet", () => { Request.Back(); return null; }, "back"); }
    public void Dispose() { Overlays.Clear(); _pictures?.Dispose(); Kit.KeyboardNavigation(false); _services.Audio.SetMood(null); }
}
