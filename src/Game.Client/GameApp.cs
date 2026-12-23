using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using Engine.Platform;
using Game.Client.Audio;
using Game.Client.Capture;
using Game.Client.Pads;
using Game.Client.Screens;
using Game.Client.Ui;
using Game.Core.Content;
using Game.Core.Vehicles;
using Game.Rendering;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace Game.Client;

/// <summary>One full-window state of the game: menu, hangar, flight...</summary>
internal interface IScreen : IDisposable
{
    /// <summary>50 Hz simulation step.</summary>
    void FixedTick() { }
    /// <summary>Once per rendered frame, before drawing.</summary>
    void Update(double frameSeconds) { }
    /// <summary>Draws 3D content, including BeginFrame/EndFrame on the renderer.</summary>
    void Render(double alpha);
    /// <summary>Builds ImGui windows and overlay drawing on top of the scene.</summary>
    void DrawUi(double frameSeconds) { }
    void KeyDown(Key key) { }
    /// <summary>A button of the pad. Unless a screen knows better it walks through what is on screen, and goes back where Escape would.</summary>
    void PadDown(PadPress press) { if (!Focus.Take(press) && press is { Tap: false, Repeat: false, Button: PadButton.East or PadButton.Start }) KeyDown(Key.Escape); }
    /// <summary>Whether the stick that looks around moves lists instead, because there is nothing to look around at.</summary>
    bool PadScrolls => true;
    /// <summary>The pad that was being used is gone.</summary>
    void PadLost() { }
    /// <summary>What the player is doing here, to follow "while": "you were flying".</summary>
    string Called => "the menu was open";
    /// <summary>One line for a crash report on what is going on. No names a player has given.</summary>
    string Details => "";
    /// <summary>Saves what would be lost if the game ended now.</summary>
    /// <param name="proven">Read it back before it replaces anything, because something has just gone wrong.</param>
    Kept Keep(bool proven) => default;
    /// <summary>Ways to carry on when this screen has failed, best first. The title screen is always offered.</summary>
    IEnumerable<WayOn> WaysOn() => [];
    /// <summary>False while hidden under another screen that should not run it.</summary>
    void IDisposable.Dispose() { }
}

/// <summary>Everything screens share.</summary>
internal sealed class GameServices
{
    public required GameApp App { get; init; }
    public required ContentDatabase Content { get; init; }
    public required GameSettings Settings { get; init; }
    public required PartCatalog Parts { get; init; }
    /// <summary>What the player decided about mods.</summary>
    public ModCare Mods { get => _mods ??= new(Content.Found); init => _mods = value; }
    private ModCare? _mods;
    public required SceneRenderer Renderer { get; init; }
    public required UiHost Ui { get; init; }
    public required KeyMap Keys { get; init; }
    public required GameAudio Audio { get; init; }
    public required IInputContext Input { get; init; }
    public PadInput Pad { get; init; } = new(new NoPads(), new());
    public bool IsCapture { get; init; }
    /// <summary>True when ImGui is not using the keyboard, so held keys mean flight input.</summary>
    public bool KeyHeld(Key key) => !ImGui.GetIO().WantTextInput && Input.Keyboards.Count > 0 && Input.Keyboards[0].IsKeyPressed(key);
    public bool Held(GameAction action) => KeyHeld(Keys[action]);
    public bool PointerFree => !ImGui.GetIO().WantCaptureMouse;
}

/// <remarks>Everything a screen does runs inside <see cref="FixedTick"/>, <see cref="FrameUpdate"/> or <see cref="Render"/>, and each of them hands what
/// it catches to <see cref="Failed"/>. Input that arrives between them waits, because an exception cannot cross the window library.</remarks>
internal sealed class GameApp(WindowLoop loop, ContentDatabase content, GameSettings settings, CaptureRequest? capture, Benchmark? benchmark = null, RenderOptions? options = null,
    StartGuard? guard = null, Watchman? watch = null, ModCare? care = null) : IEngineApp
{
    private GameServices _services = null!;
    private IPlatformContext _context = null!;
    private IScreen _screen = null!;
    private IScreen? _next;
    private double _delta = 1.0 / 60;
    private int _captureFrame, _frames;
    private readonly Toasts _notices = new(); private Vector2 _mouseAt; private bool _hidden;
    private readonly Queue<Key> _keys = new(); private Vector2? _resized; private readonly Trouble _trouble = new(); private bool _over;
    /// <summary>Held while screens run. Whoever else gets hold of it may touch them, because the loop is between two frames.</summary>
    private readonly object _busy = new();
    /// <summary>Scenes and routes drive themselves: no audio, no settings written, a fixed frame time.</summary>
    private bool Scripted => capture is not null || benchmark is not null;
    internal int ExitCode { get; private set; }

    public double FixedDeltaTime => Game.Core.Flight.FlightSession.TickSeconds;

    public void Initialize(IPlatformContext context)
    {
        _context = context;
        var size = context.Window!.FramebufferSize;
        var rendering = options ?? new();
        // An unattended run must never end up on the GPU that draws the desktop by accident: a hang there takes the desktop with it.
        if (Scripted && !rendering.SystemGpu && SceneRenderer.SharesTheDesktop(context.Gl!)) throw new InvalidOperationException("Only integrated graphics were found. Pass --system-gpu to run this scene there.");
        var renderer = new SceneRenderer(context.Gl!, size.X, size.Y, rendering.Careful) { TimePieces = rendering.TimeDraws };
        renderer.Features = (renderer.Features | rendering.With) & ~rendering.Without;
        context.Window.FramebufferResize += s => { if (s.X > 0 && s.Y > 0) _resized = new(s.X, s.Y); };
        renderer.WaitForTerrain = capture is not null;
        var ui = new UiHost(context.Gl!, context.Window, context.Input!, content, settings);
        // Steam describes its own pads this way. A scripted run must not depend on what is plugged in.
        if (!Scripted) SilkPads.Learn(Environment.GetEnvironmentVariable("SDL_GAMECONTROLLERCONFIG"));
        var pad = new PadInput(Scripted ? Thumbs : new SilkPads(context.Input!), settings);
        _services = new()
        {
            App = this, Content = content, Settings = settings, Parts = new(content), Renderer = renderer, Ui = ui, Keys = new(settings) { Pad = pad },
            Audio = new(content, settings, silent: Scripted), Input = context.Input!, Pad = pad, IsCapture = Scripted, Mods = care ?? new(content.Found),
        };
        content.Programs = OwnPrograms.For(_services).Known();
        if (!Scripted) { context.Window.FocusChanged += on => pad.Deck.Listening = on; pad.Deck.Changed += PadChanged; Follow(context.Input!); }
        Kit.Sound = sound => _services.Audio.PlayUi(sound); if (Scripted) renderer.Quality = QualityOf(settings.Graphics, renderer); else ApplyDisplay();
        foreach (var keyboard in context.Input!.Keyboards)
            keyboard.KeyDown += (_, key, _) => { if (key == Key.Pause) Drill.Arm(); else if (!ImGui.GetIO().WantTextInput) _keys.Enqueue(key); };
        watch?.Look(context.Gl!, content, () => $"{context.Window.FramebufferSize.X}x{context.Window.FramebufferSize.Y}, interface at {_services.Ui.Scale:0.##}, "
            + $"{_services.Renderer.Quality}{(settings.Fullscreen ? ", fullscreen" : "")}", () => _services.Audio.State);
        _screen = benchmark is not null ? new Blank() : capture is null ? new MainMenuScreen(_services) : capture.Scene.Create(_services);
        if (_screen is MainMenuScreen menu)
        {
            if (Resume is not null) menu.GoOn(Resume);
            if (guard is { LeftOut: true }) menu.Overlays.Push(new LeftOutOverlay(_services, listed: content.Idle.Count > 0));
            else if (watch?.Left is { } left) menu.Overlays.Push(new CutShortOverlay(left));
        }
        if (watch is not null) { BackgroundWork.Failed = Watchman.Report; _services.Audio.Failed = Watchman.Report; }
    }

    /// <summary>The pad of a scripted run. Nobody holds it until the script plugs it in.</summary>
    internal ScriptedPad Thumbs { get; } = new() { Plugged = false };
    private void PadChanged(string name, bool here)
    {
        // Pads that are there from the start are nothing new.
        if (_frames > 3 || !here) _notices.Add(here ? $"{name} connected" : $"{name} disconnected", here ? Theme.Good : Theme.Warning, key: "pad");
    }
    /// <summary>Keyboard and mouse take over from the pad as soon as they are touched.</summary>
    private void Follow(IInputContext input)
    {
        foreach (var keyboard in input.Keyboards) keyboard.KeyDown += (_, _, _) => _services.Pad.InUse = false;
        foreach (var mouse in input.Mice) { mouse.MouseDown += (_, _) => _services.Pad.InUse = false; mouse.Scroll += (_, _) => _services.Pad.InUse = false; }
    }
    private void WatchMouse()
    {
        if (Scripted || _services.Input.Mice.Count == 0) return;
        var mouse = _services.Input.Mice[0]; if (Vector2.DistanceSquared(mouse.Position, _mouseAt) > 36) { if (_frames > 3) _services.Pad.InUse = false; _mouseAt = mouse.Position; }
        if (_hidden != _services.Pad.InUse) { _hidden = _services.Pad.InUse; mouse.Cursor.CursorMode = _hidden ? CursorMode.Hidden : CursorMode.Normal; }
    }

    /// <summary>A few words over whatever screen comes next.</summary>
    internal void Say(string text) => _notices.Add(text, Theme.Accent, 8);
    internal IEnumerable<string> Said => _notices.Texts;
    /// <summary>Replaces the current screen before the next frame.</summary>
    internal void Show(IScreen screen) { _next?.Dispose(); _next = screen; }
    internal void Exit() => loop?.RequestExit();

    /// <summary>Set by whoever can start the game anew. Returns why it cannot be done, or null when it only waits for this run to end.</summary>
    internal Func<Resume?, string?>? Again { private get; set; }
    /// <summary>What to open first, because somebody was on the way there when the game started again.</summary>
    internal Resume? Resume { private get; init; }
    /// <summary>Saves, starts the game anew and ends this run. When that cannot be, says why, and everything stays as it is.</summary>
    /// <param name="to">A save to go back to then.</param>
    internal string? StartAgain(Resume? to)
    {
        if (Again is null) return "The game cannot start itself again here.";
        // As when loading: whoever leaves a flight for its own autosave wants that one, and not the flight in its place.
        bool given = to is { IsCareer: false } && to.Name == SaveStore.AutoSave && _screen is FlightScreen { Companion: null };
        if (_screen is not null && !given && Try(() => _screen.Keep(false)) is { Problem: { } problem }) return $"{problem.TrimEnd('.')}. So the game was not started again.";
        if (Again(to) is { } why) return why; _given = given; Exit(); return null;
    }
    private bool _given;
    private static RenderQuality QualityOf(GraphicsQuality setting, SceneRenderer renderer) => setting switch
    {
        GraphicsQuality.Low => RenderQuality.Low, GraphicsQuality.Medium => RenderQuality.Medium, GraphicsQuality.High => RenderQuality.High, _ => renderer.SuggestedQuality,
    };
    private sealed class Blank : IScreen { public void Render(double alpha) { } }

    /// <summary>Applies the window and graphics quality settings.</summary>
    internal void ApplyDisplay()
    {
        _services.Renderer.Quality = QualityOf(settings.Graphics, _services.Renderer);
        var window = _context.Window!; window.VSync = settings.VSync; var state = settings.Fullscreen ? WindowState.Fullscreen : WindowState.Normal;
        if (window.WindowState != state && (settings.Fullscreen || window.WindowState == WindowState.Fullscreen)) window.WindowState = state;
    }

    public void FixedTick()
    {
        if (Scripted) return;
        lock (_busy)
            try { TakeInput(); Drill.Fail("tick"); _screen.FixedTick(); }
            catch (Exception ex) when (Catches) { Failed(ex, "a step of the simulation", trusted: false); }
    }

    public void FrameUpdate(double delta)
    {
        lock (_busy)
        {
            if (watch?.StopCode is { } code) { ExitCode = code; Exit(); return; }
            if (Drill.At("stuck")) Thread.Sleep(Timeout.Infinite);
            Drill.Elsewhere();
            try { Advance(delta); } catch (Exception ex) when (Catches) { Failed(ex, "getting the next picture ready", trusted: false); }
        }
    }

    private void Advance(double delta)
    {
        if (benchmark is not null) { if (benchmark.BeginFrame(_services, out bool done) is { } route) Show(route); if (done) { Exit(); return; } }
        if (_next is not null) { var next = _next; _next = null; var last = _screen; _screen = next; last.Dispose(); Focus.Clear(); Typing.Close(false); }
        WatchMouse(); TakeInput(); _services.Pad.Advance(Scripted ? 1.0 / 60 : Math.Min(delta, .1)); _delta = Scripted ? 1.0 / 60 : Math.Min(delta, .1); if (_screen is Blank) return; benchmark?.Step(_screen);
        if (capture is not null)
        {
            if (capture.Pad) { _services.Ui.ScriptedPointer = null; Thumbs.Plugged = _services.Pad.InUse = true; }
            capture.Scene.Step?.Invoke(_screen, _captureFrame);
        }
        _screen.Update(_delta); if (Focus.Shown && _screen.PadScrolls) Focus.Scroll(-_services.Pad.View.Y * (float)_delta * 1100);
        _services.Audio.Update(_delta); benchmark?.Updated();
    }

    private void TakeInput()
    {
        if (_resized is { } size) { _resized = null; _services.Renderer.Resize((int)size.X, (int)size.Y); }
        while (_keys.TryDequeue(out var key)) { Drill.Fail("key"); _screen.KeyDown(key); }
        _services.Pad.Poll(); Focus.Shown = _services.Pad.InUse;
        while (_services.Pad.Next(out var press)) if (Typing.On) Typing.PadDown(press); else _screen.PadDown(press);
        if (_services.Pad.TakeLost()) _screen.PadLost();
    }

    public void Render(double alpha)
    {
        lock (_busy)
        {
            bool drawn = false;
            try
            {
                Drill.Fail("draw"); _screen.Render(Scripted ? 1 : alpha); benchmark?.Rendered(); drawn = true;
                _services.Ui.BeginFrame(_delta);
                if (Drill.At("ui")) { Kit.BeginArea("drill", Vector2.Zero, new(9, 9)); ImGui.PushID(1); throw new InvalidOperationException("This is a drill: ui."); }
                _screen.DrawUi(_delta); Typing.Draw(_delta); _notices.Draw(Canvas.Foreground, new(_services.Ui.Size.X / 2, 8), _delta);
                _services.Ui.Render(); if (++_frames == 3) { guard?.Reached(); watch?.Reached(); } if (benchmark is not null) { _context.Gl!.Flush(); benchmark.Drawn(); }
            }
            // Drawing changes nothing, so what was drawn can still be trusted. The interface may have stopped in the middle of an order.
            catch (Exception ex) when (Catches) { if (!GraphicsLost()) Failed(ex, drawn ? "the interface" : "drawing", trusted: !drawn); return; }
            if (watch is not null && GraphicsLost()) return;
            if (capture is null) return;
            if (Snap is { } tag) { Snap = null; SaveCapture(Path.ChangeExtension(capture.Output, null) + $"-{tag}.png"); }
            if (++_captureFrame >= capture.Scene.Frames * (capture.Pad ? 3 : 1) || SceneOver) { SaveCapture(capture.Output); Exit(); }
        }
    }

    // ---- when things go wrong -------------------------------------------

    /// <summary>A capture or benchmark that fails should do so loudly; there is nobody to ask.</summary>
    private bool Catches => watch is not null && !_over;

    /// <summary>Gives up the screen that failed and asks the player how to go on.</summary>
    /// <param name="trusted">Whether the game's state is still whole, so that it may be saved.</param>
    private void Failed(Exception error, string during, bool trusted)
    {
        Console.Error.WriteLine($"Failed in {during}: {error}"); var screen = _screen; string? report = watch!.Reports.Write(error, during, SceneOf(screen));
        // The message about a failure must not fail itself; if it does, there is nothing left to show it with.
        if (screen is TroubleScreen) { _over = true; throw new GameOverException(report, error); }
        bool again = _trouble.Happened(); Kept kept = trusted && !again ? Try(() => screen.Keep(true)) : default;
        var ways = new List<WayOn>(); Try(() => { ways.AddRange(screen.WaysOn()); return default; });
        ways.Add(new("Title screen", "Start from the menu", () => { GameFlow.QuitToMenu(_services); return null; }));
        ways.Add(new("Quit", "Close the game", () => { Exit(); return null; }));
        var notice = new TroubleNotice(screen.Called, report, kept, again, screen is MainMenuScreen || trusted && !again);
        Try(() => { screen.Dispose(); return default; }); if (_next is { } next) { _next = null; Try(() => { next.Dispose(); return default; }); }
        _keys.Clear(); _services.Pad.Forget(); Focus.Clear(); _services.Ui.Mend(); _services.Audio.SetMood(null); _screen = new TroubleScreen(_services, notice, _trouble.Untried(ways), Take);
    }

    /// <summary>Follows one of the ways on. A way that fails too is one less, not the end.</summary>
    private string? Take(WayOn way)
    {
        try { return _trouble.Take(way); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"\"{way.Label}\" failed: {ex}"); watch!.Reports.Write(ex, $"going on with \"{way.Label}\"", []);
            return $"That did not work either ({ex.GetType().Name}).";
        }
    }

    private static Kept Try(Func<Kept> action)
    {
        try { return action(); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"While clearing up: {ex}"); return new(true, $"What you were doing could not be saved, because {SafeFile.Say(ex)}");
        }
    }

    private static IEnumerable<(string, string)> SceneOf(IScreen screen)
    {
        yield return ("Screen", $"{screen.GetType().Name}, while {screen.Called}"); string details;
        try { details = screen.Details; } catch (Exception ex) { details = $"unknown ({ex.GetType().Name})"; }
        if (details.Length > 0) yield return ("State", details);
    }

    internal GL Gl => _context.Gl!;

    /// <summary>What to tell the player once the window is gone, or null when there is nothing to say.</summary>
    internal StartProblem? Farewell { get; private set; }

    /// <summary>True when the driver has thrown the game's pictures away. Nothing can be drawn after that, not even a message.</summary>
    private bool GraphicsLost()
    {
        if (!Drill.At("graphics") && _context.Gl!.GetGraphicsResetStatus() is GLEnum.NoError) return false;
        _over = true; var kept = Try(() => _screen.Keep(true));
        string? report = watch!.Reports.Write(new InvalidOperationException("The graphics driver was reset."), "drawing", SceneOf(_screen));
        Farewell = StartProblem.LostGraphics(report, kept.Saved); watch.Tell(Farewell); Exit(); return true;
    }

    /// <summary>For other threads, when the game is about to end and its loop does not answer: saves what is being played if the loop holds still.</summary>
    internal bool KeepFromOutside(TimeSpan patience)
    {
        if (_over || _screen is null || !System.Threading.Monitor.TryEnter(_busy, patience)) return false;
        try { _over = true; return Try(() => _screen.Keep(true)).Saved; } finally { System.Threading.Monitor.Exit(_busy); }
    }

    /// <summary>Set by a scene that wants a picture of this frame as well as of its last, under the same name with this at the end.</summary>
    internal string? Snap { get; set; }
    /// <summary>Set by a scene that has nothing more to show.</summary>
    internal bool SceneOver { get; set; }

    private void SaveCapture(string path)
    {
        var gl = _context.Gl!; var size = _context.Window!.FramebufferSize;
        var pixels = new byte[size.X * size.Y * 4];
        gl.ReadBuffer(ReadBufferMode.Back); gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
        gl.ReadPixels<byte>(0, 0, (uint)size.X, (uint)size.Y, PixelFormat.Rgba, PixelType.UnsignedByte, pixels.AsSpan());
        var error = gl.GetError();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Captures are written at the logical window size so scaled desktops give the same image.
        var (w, h, rgb) = PngEncoder.FlipAndReduce(pixels, size.X, size.Y, capture!.Native ? size.X : _context.Window.Size.X);
        File.WriteAllBytes(path, PngEncoder.Encode(w, h, rgb));
        Console.WriteLine($"{capture.Scene.Name}: {w}x{h} -> {path} (GL {error})");
        if (error != GLEnum.NoError) ExitCode = 1;
    }

    public void Shutdown()
    {
        if (_services is null || _screen is null) { _services?.Audio.Dispose(); return; }
        // Closing the window is not a decision to lose anything.
        if (watch is not null && !_over && !_given && Try(() => _screen.Keep(false)) is { Problem: { } problem })
        {
            // Whoever asked for the end from outside is not there to read it.
            if (watch.StopCode is null) Farewell = StartProblem.NotKept(problem); else Console.Error.WriteLine(problem);
        }
        Action[] parts = [() => _next?.Dispose(), _screen.Dispose, _services.Audio.Dispose, _services.Ui.Dispose, _services.Renderer.Dispose];
        foreach (var part in parts) try { part(); } catch (Exception ex) when (watch is not null) { Console.Error.WriteLine($"While closing: {ex}"); }
    }
}
