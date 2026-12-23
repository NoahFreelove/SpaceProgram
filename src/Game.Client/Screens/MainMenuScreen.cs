using System;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Client.Flight;
using Game.Client.Screens.Centre;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens;

/// <summary>Title screen over a live craft in orbit.</summary>
internal sealed class MainMenuScreen : IScreen
{
    private readonly GameServices _services; private readonly FlightSession _scene; private readonly FlightView _view; private readonly FlightCamera _camera = new(); private readonly SaveStore _saves; private SaveEntry? _latest; private readonly CareerStore _careers; private CareerEntry? _career; private bool _anything, _covered; private double _time, _yaw;
    internal OverlayStack Overlays { get; }

    internal MainMenuScreen(GameServices services, SaveStore? saves = null, CareerStore? careers = null)
    {
        _careers = careers ?? CareerFlow.Store; _careers.LetGo();
        _services = services; _view = new(services); Overlays = new(services); _saves = saves ?? GameFlow.Saves; FindLast(); _scene = FlightScreen.StockFlight(services, LaunchKind.Orbit); _scene.Controls.Sas = SasMode.Prograde; _camera.Distance = _scene.Active.Loadout.HeightMeters * 1.25; FlyToDaylight();
    }
    /// <summary>What was played last comes first, also when it cannot be opened: then the list says why, and what can be.</summary>
    private void FindLast() { _career = _careers.List().FirstOrDefault(); _latest = _saves.Latest; _anything = _career is not null || _saves.List().Count > 0; }
    /// <summary>Runs the scene forward until the sun is well up, so the planet below is lit.</summary>
    private void FlyToDaylight()
    {
        _scene.RequestedWarp = 100;
        for (int i = 0; i < 2500; i++) { _scene.Tick(); double time = _scene.Clock.CurrentSeconds; Vec3d sun = (_scene.System.Root.AbsolutePosition(time) - _scene.Vessel.AbsolutePosition(time)).Normalized(); if (Vec3d.Dot(sun, _scene.Telemetry.Up) > .9 && Vec3d.Dot(sun, _scene.Telemetry.East) > 0) break; }
        _scene.RequestedWarp = 1; for (int i = 0; i < 6000 && (i < 50 || Vec3d.Dot(_scene.Telemetry.Orientation.Rotate(Vec3d.UnitY), _scene.Telemetry.Velocity.Normalized()) < .9995 || _scene.Telemetry.AngularVelocityBody.Length > .01); i++) _scene.Tick();
        // Stand on the sunny side of the craft, a little off the light so that it keeps its shape.
        double now = _scene.Clock.CurrentSeconds, best = -1; Vec3d light = (_scene.System.Root.AbsolutePosition(now) - _scene.Vessel.AbsolutePosition(now)).Normalized(); Aim(1);
        for (double yaw = 0; yaw < 2 * Math.PI; yaw += .05) { _camera.Yaw = yaw; double facing = Vec3d.Dot(_camera.Orientation.Rotate(Vec3d.UnitZ), light); if (facing > best) { best = facing; _yaw = yaw + .9; } }
    }
    private void Aim(double alpha) { _camera.Up = _scene.Telemetry.Up; _camera.Axis = _scene.Vessel.Parent.Rotation?.SpinAxis ?? Vec3d.UnitY; _camera.Focus = FlightView.RenderPosition(_scene, _scene.Vessel, alpha); }

    public void FixedTick() => _scene.Tick();
    public void Update(double frameSeconds) { _time += frameSeconds; _camera.Yaw = _yaw + Math.Sin(_time * .021) * .5; _camera.Pitch = .33 + Math.Sin(_time * .034) * .07; }
    public void Render(double alpha)
    {
        Aim(alpha);
        // The craft sits right of centre, clear of the menu.
        _camera.Focus -= _camera.Orientation.Rotate(Vec3d.UnitX) * (_camera.Distance * .38); _view.Draw(_scene, _camera, alpha, false); _view.Finish();
        // Once the menu stands, there is time for what the list of worlds will want.
        if (_time > 1.5) Start.WorldPictures.For(_services).ThinkAhead();
    }

    public void DrawUi(double frameSeconds)
    {
        // Something may have been deleted in the panel that lay over the menu.
        if (_covered && !Overlays.Any) FindLast(); _covered = Overlays.Any;
        var screen = ImGui.GetIO().DisplaySize; var back = Canvas.Background; float left = Math.Clamp(screen.X * .065f, 48, 140), width = 340; float reach = left + width + 320;
        Span<Vector2> shade = stackalloc Vector2[9]; Span<uint> tint = stackalloc uint[9]; for (int i = 0; i < 9; i++) { float f = i / 8f, a = 1 - f * f * (3 - 2 * f); shade[i] = new(reach * f, screen.Y / 2); tint[i] = Theme.Color(new Vector4(.01f, .018f, .034f, .9f * a)); }
        back.Strip(shade, tint, screen.Y);
        float items = 8 * 46 + 12, y = Math.Max(120, screen.Y * .5f - items * .32f); if (y + items > screen.Y - 60) y = screen.Y - 60 - items;
        back.Text(Fonts.Title, new(left + 10, y - 74), "Space Program", Theme.Color(Theme.Text)); back.Fill(new(left + 14, y - 96), new(left + 58, y - 94), Theme.Color(Theme.Accent));
        var canvas = Kit.BeginArea("title", new(left, y), new(width, items)); float row = y; bool Item(string label, string? detail = null, bool enabled = true) { ImGui.SetCursorScreenPos(new(left, row)); row += detail is null ? 42 : 54; return Kit.MenuItem(label, width, detail, enabled, detail is null ? 40 : 52); }
        // Whichever was played last, a career or a sandbox flight.
        bool career = _career is not null && (_latest is null || _career.Written >= _latest.Written);
        if (career && Item("Continue", $"{_career!.Title} · {_career.Problem ?? _career.Situation}"))
            Report(_career.Problem ?? CareerFlow.Open(_services, _careers, _career.Folder, ask: Overlays));
        if (!career && _latest is not null && Item("Continue", $"{_latest.Title} · {_latest.Situation}")) Report(GameFlow.Load(_services, _saves, _latest, Overlays));
        if (Item("New career")) Overlays.Push(new NewCareerOverlay(_careers));
        if (Item("Load game", enabled: _anything)) Overlays.Push(new LoadOverlay(_careers, _saves));
        if (Item("Sandbox")) Overlays.Push(new Start.SandboxOverlay());
        if (Item("Settings")) Overlays.Push(new SettingsOverlay(_services)); if (Item("Mods", News())) Overlays.Push(new ModsOverlay(_services)); if (Item("Credits")) Overlays.Push(new CreditsOverlay(_services.Content)); if (Item("Quit")) _services.App.Exit();
        Kit.EndPanel();
        string version = "Version " + _services.Content.Packs.First(p => p.Manifest.Id == "core").Manifest.Version; int mods = _services.Content.Packs.Count - 1, problems = _services.Content.Issues.Count; float end = back.Text(Fonts.Small, new(left + 16, screen.Y - 26), mods > 0 ? $"{version} · {mods} {(mods == 1 ? "mod" : "mods")}" : version, Theme.Color(Theme.Dim), new(0, .5f)); if (problems > 0) back.Text(Fonts.Small, new(end + 10, screen.Y - 26), $"{problems} content {(problems == 1 ? "problem" : "problems")}, see Mods", Theme.Color(Theme.Warning), new(0, .5f));
        Overlays.Draw(frameSeconds, true);
    }
    /// <summary>Mods that came or changed since last time, said once.</summary>
    private string? News()
    {
        var news = _services.Mods.News; if (news.Count == 0) return null; if (!_told) { _told = true; _services.Mods.Heard(); }
        int changed = news.Count(m => _services.Mods.State(m) == ModState.Changed), fresh = news.Count - changed;
        return news.Count == 1 ? changed == 1 ? $"{news[0].Manifest.Name} has changed, and is off for now" : $"New: {news[0].Manifest.Name}. Switch it on here"
            : string.Join(", ", new[] { fresh > 0 ? $"{fresh} new" : "", changed > 0 ? $"{changed} changed" : "" }.Where(t => t.Length > 0)) + ", and off until you say so";
    }
    private bool _told;
    /// <summary>Opens the save somebody was about to open before the game started again.</summary>
    internal void GoOn(Resume to)
    {
        const string gone = "The save you were about to open is not there any more.";
        if (to.IsCareer) Report(_careers.List().Any(c => c.Folder == to.Name) && _careers.Written(to.Name, to.Written) is { } career ? career.Problem ?? CareerFlow.Open(_services, _careers, career.Folder, career.File, Overlays) : gone);
        else Report(_saves.List().FirstOrDefault(s => SaveStore.NameOf(s) == to.Name) is { } flight ? GameFlow.Load(_services, _saves, flight, Overlays) : gone);
    }
    private void Report(string? problem) { if (problem is not null) Overlays.Push(new LoadOverlay(_careers, _saves, problem: problem)); }
    public void KeyDown(Key key) => Overlays.KeyDown(key);
    public void PadDown(Pads.PadPress press) { if (!Overlays.PadDown(press)) Focus.Take(press); }
    public void Dispose() { Overlays.Clear(); Kit.KeyboardNavigation(false); _view.Dispose(); }
}
