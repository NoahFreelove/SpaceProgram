using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Engine.Platform;
using Game.Client.Audio;
using Game.Client.Capture;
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
    public required SceneRenderer Renderer { get; init; }
    public required UiHost Ui { get; init; }
    public required KeyMap Keys { get; init; }
    public required GameAudio Audio { get; init; }
    public required IInputContext Input { get; init; }
    public bool IsCapture { get; init; }
    /// <summary>True when ImGui is not using the keyboard, so held keys mean flight input.</summary>
    public bool KeyHeld(Key key) => !ImGui.GetIO().WantTextInput && Input.Keyboards.Count > 0 && Input.Keyboards[0].IsKeyPressed(key);
    public bool Held(GameAction action) => KeyHeld(Keys[action]);
    public bool PointerFree => !ImGui.GetIO().WantCaptureMouse;
}

internal sealed class GameApp(WindowLoop loop, ContentDatabase content, GameSettings settings, CaptureRequest? capture, Benchmark? benchmark = null, RenderOptions? options = null,
    StartGuard? guard = null) : IEngineApp
{
    private GameServices _services = null!;
    private IPlatformContext _context = null!;
    private IScreen _screen = null!;
    private IScreen? _next;
    private double _delta = 1.0 / 60;
    private int _captureFrame, _frames;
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
        context.Window.FramebufferResize += s => { if (s.X > 0 && s.Y > 0) renderer.Resize(s.X, s.Y); };
        renderer.WaitForTerrain = capture is not null;
        var ui = new UiHost(context.Gl!, context.Window, context.Input!, content, settings);
        _services = new()
        {
            App = this, Content = content, Settings = settings, Parts = new(content), Renderer = renderer, Ui = ui, Keys = new(settings),
            Audio = new(content, settings, silent: Scripted), Input = context.Input!, IsCapture = Scripted,
        };
        Kit.Sound = sound => _services.Audio.PlayUi(sound); if (Scripted) renderer.Quality = QualityOf(settings.Graphics, renderer); else ApplyDisplay();
        foreach (var keyboard in context.Input!.Keyboards)
            keyboard.KeyDown += (_, key, _) => { if (!ImGui.GetIO().WantTextInput) _screen.KeyDown(key); };
        _screen = benchmark is not null ? new Blank() : capture is null ? new MainMenuScreen(_services) : capture.Scene.Create(_services);
        if (guard is { LeftOut: true } && _screen is MainMenuScreen menu) menu.Overlays.Push(new LeftOutOverlay(_services, listed: content.Idle.Count > 0));
    }

    /// <summary>Replaces the current screen before the next frame.</summary>
    internal void Show(IScreen screen) { _next?.Dispose(); _next = screen; }
    internal void Exit() => loop.RequestExit();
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

    public void FixedTick() { if (!Scripted) _screen.FixedTick(); }

    public void FrameUpdate(double delta)
    {
        if (benchmark is not null) { if (benchmark.BeginFrame(_services, out bool done) is { } route) Show(route); if (done) { Exit(); return; } }
        if (_next is not null) { _screen.Dispose(); _screen = _next; _next = null; }
        _delta = Scripted ? 1.0 / 60 : Math.Min(delta, .1); if (_screen is Blank) return; benchmark?.Step(_screen);
        if (capture is not null) capture.Scene.Step?.Invoke(_screen, _captureFrame);
        _screen.Update(_delta);
        _services.Audio.Update(_delta); benchmark?.Updated();
    }

    public void Render(double alpha)
    {
        _screen.Render(Scripted ? 1 : alpha); benchmark?.Rendered();
        _services.Ui.BeginFrame(_delta);
        _screen.DrawUi(_delta);
        _services.Ui.Render(); if (++_frames == 3) guard?.Reached(); if (benchmark is not null) { _context.Gl!.Flush(); benchmark.Drawn(); }
        if (capture is null) return;
        if (Snap is { } tag) { Snap = null; SaveCapture(Path.ChangeExtension(capture.Output, null) + $"-{tag}.png"); }
        if (++_captureFrame >= capture.Scene.Frames || SceneOver) { SaveCapture(capture.Output); Exit(); }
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
        _next?.Dispose(); _screen?.Dispose();
        if (_services is null) return;
        _services.Audio.Dispose(); _services.Ui.Dispose(); _services.Renderer.Dispose();
    }
}
