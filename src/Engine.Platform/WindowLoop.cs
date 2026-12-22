using System;
using System.Runtime.ExceptionServices;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace Engine.Platform;

/// <summary>Startup options for <see cref="WindowLoop"/>. Everything else
/// (GL version 4.6 core) is fixed by the tech-stack contract, not
/// configurable.</summary>
/// <param name="AppId">Name of the program's desktop entry, so that the desktop
/// shows its icon and groups its windows.</param>
/// <param name="FitScreen">Centre the window and keep it within the screen;
/// one that has to shrink opens maximized.</param>
public sealed record WindowLoopOptions(
    string Title = "Space Simulation Engine",
    int Width = 1600,
    int Height = 900,
    bool VSync = true,
    int MaxTicksPerFrame = 8,
    bool Visible = true,
    string? AppId = null,
    bool FitScreen = false);

/// <summary>
/// The windowed main loop: owns the Silk.NET window, the GL context, input,
/// and a <see cref="FixedStepDriver"/>. Per rendered frame it runs the
/// driver's tick count of <see cref="IEngineApp.FixedTick"/> calls, then
/// <see cref="IEngineApp.FrameUpdate"/>, then <see cref="IEngineApp.Render"/>
/// with the driver's alpha.
/// </summary>
/// <remarks>
/// Wall-clock frame durations come from the Silk.NET window's frame timing
/// and exist only inside this class and the driver. The app never reads a
/// wall clock (Invariant 6); its only time sources are FixedTick count and
/// the frame delta handed to FrameUpdate.
/// </remarks>
public sealed class WindowLoop
{
    private readonly WindowLoopOptions _options;
    private IWindow? _window;

    public WindowLoop(WindowLoopOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxTicksPerFrame < 1)
            throw new ArgumentOutOfRangeException(nameof(options),
                "MaxTicksPerFrame must be at least 1.");
        _options = options;
    }

    /// <summary>
    /// Creates the window and GL context, calls
    /// <see cref="IEngineApp.Initialize"/>, then blocks running the frame
    /// loop until the window closes or <see cref="RequestExit"/> is called.
    /// Always calls <see cref="IEngineApp.Shutdown"/> on the way out, even
    /// when exiting due to an exception.
    /// </summary>
    /// <exception cref="WindowUnavailableException">This computer has no desktop,
    /// or no OpenGL 4.6.</exception>
    public void Run(IEngineApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        WindowSystem.Check();
        if (_options.AppId is { } id) WindowSystem.NameApplication(id);

        var windowOptions = WindowOptions.Default with
        {
            Title = _options.Title,
            Size = new Vector2D<int>(_options.Width, _options.Height),
            VSync = _options.VSync,
            IsVisible = _options.Visible,
            API = new GraphicsAPI(
                ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.ForwardCompatible,
                new APIVersion(4, 6)),
            WindowClass = _options.AppId,
        };
        if (_options.FitScreen && WindowSystem.Desk() is { } desk)
        {
            var place = WindowSystem.Place(_options.Width, _options.Height, desk);
            windowOptions = windowOptions with
            {
                Position = new Vector2D<int>(place.X, place.Y),
                Size = new Vector2D<int>(place.Width, place.Height),
                WindowState = place.Smaller ? WindowState.Maximized : WindowState.Normal,
            };
        }

        _window = Window.Create(windowOptions);
        WindowContext? context = null;
        FixedStepDriver? driver = null;
        bool shutdownDone = false;
        ExceptionDispatchInfo? failure = null;

        // The window cannot be taken down while it is calling us, so a failure waits until it has closed.
        void Guard(Action step)
        {
            if (failure is not null)
                return;
            try { step(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); _window.Close(); }
        }

        void ShutdownOnce()
        {
            if (shutdownDone)
                return;
            shutdownDone = true;
            app.Shutdown();
        }

        _window.Load += () => Guard(() =>
        {
            WindowSystem.TakeErrorsLightly();
            GL gl = _window.CreateOpenGL();
            IInputContext input = _window.CreateInput();
            context = new WindowContext(_window, gl, input);
            driver = new FixedStepDriver(app.FixedDeltaTime, _options.MaxTicksPerFrame);
            app.Initialize(context);
        });

        _window.Update += frameSeconds => Guard(() =>
        {
            int ticks = driver!.Advance(frameSeconds);
            for (int i = 0; i < ticks; i++)
                app.FixedTick();
            app.FrameUpdate(frameSeconds);
        });

        _window.Render += _ => Guard(() => app.Render(driver!.Alpha));

        _window.Closing += ShutdownOnce;

        try
        {
            _window.Run();
        }
        finally
        {
            ShutdownOnce();
            context?.DisposeResources();
            _window.Dispose();
            _window = null;
        }
        failure?.Throw();
    }

    /// <summary>Asks the loop to exit after the current frame. Safe to call
    /// from within any app callback.</summary>
    public void RequestExit() => _window?.Close();
}
