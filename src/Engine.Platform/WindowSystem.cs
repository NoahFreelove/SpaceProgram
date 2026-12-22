using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Silk.NET.Core.Loader;
using Silk.NET.GLFW;
using Silk.NET.OpenGL;

namespace Engine.Platform;

/// <summary>What keeps a window with the engine's graphics from opening.</summary>
public enum WindowObstacle
{
    /// <summary>The window library that belongs to the program is not there or does not load.</summary>
    NoLibrary,
    /// <summary>Neither Wayland nor X11 answers.</summary>
    NoDesktop,
    /// <summary>The graphics driver does not offer OpenGL 4.6 core.</summary>
    NoGraphics,
}

/// <summary>Thrown by <see cref="WindowLoop.Run"/> before anything has been shown.</summary>
/// <param name="offered">OpenGL version and device the driver does offer, when it offers any.</param>
public sealed class WindowUnavailableException(WindowObstacle obstacle, string message, string? offered = null, Exception? inner = null) : Exception(message, inner)
{
    public WindowObstacle Obstacle { get; } = obstacle;
    public string? Offered { get; } = offered;
}

/// <summary>The parts of GLFW that Silk.NET does not reach or does not survive.</summary>
public static unsafe class WindowSystem
{
    private const int WaylandAppId = 0x00026001;   // since GLFW 3.4; older ones ignore it with a warning
    private const int ContextRobustness = 0x00022005, LoseContextOnReset = 0x00031002;
    private static readonly GlfwCallbacks.ErrorCallback Report = (code, text) => Console.Error.WriteLine($"Window system: {code}: {text}");

    /// <summary>Loads the native libraries that came with the program in preference to whatever the system has under the same name,
    /// so that everybody plays with the ones it was tested with. Call before the first window or sound.</summary>
    public static void PreferShippedLibraries()
    {
        if (PathResolver.Default is not DefaultPathResolver resolver) return;
        resolver.Resolvers.Insert(0, name => Path.IsPathRooted(name) ? [] : Shipped(name, AppContext.BaseDirectory));
    }

    /// <summary>Files beside the program that go by a library's name, or by a less exact version of it.</summary>
    internal static IEnumerable<string> Shipped(string library, string folder)
    {
        for (string name = library; name.Length > 0; name = name[..Math.Max(0, name.LastIndexOf('.'))])
        {
            if (File.Exists(Path.Combine(folder, name))) yield return Path.Combine(folder, name);
            if (name.EndsWith(".so", StringComparison.Ordinal) || !name.Contains(".so.", StringComparison.Ordinal)) yield break;
        }
    }

    /// <summary>Tries the context the engine needs on a window nobody sees. Without this, Silk.NET passes the window it did not get on
    /// to GLFW, which ends the process on the spot.</summary>
    internal static void Check()
    {
        Glfw glfw; string? problem = null;
        try { glfw = GlfwProvider.GLFW.Value; }
        catch (GlfwException ex) { throw new WindowUnavailableException(WindowObstacle.NoDesktop, ex.Message, inner: ex); }
        catch (Exception ex) when (ex is FileNotFoundException or DllNotFoundException or BadImageFormatException)
        {
            throw new WindowUnavailableException(WindowObstacle.NoLibrary, ex.Message, inner: ex);
        }
        // Only a context made for it can tell that the driver was reset. Not every driver has them.
        foreach (bool robust in new[] { true, false })
            if (Opens(glfw, 4, 6, null, out problem, robust)) { if (robust) AskForResets(glfw); return; }
        string? offered = null;
        Opens(glfw, 1, 0, gl => offered = $"{gl.GetStringS(StringName.Version)} on {gl.GetStringS(StringName.Renderer)}", out _);
        throw new WindowUnavailableException(WindowObstacle.NoGraphics, problem ?? "The driver gave no reason.", offered);
    }

    private static bool Opens(Glfw glfw, int major, int minor, Action<GL>? look, out string? problem, bool robust = false)
    {
        problem = null; glfw.DefaultWindowHints(); glfw.SetErrorCallback(Report); glfw.WindowHint(WindowHintBool.Visible, false);
        glfw.WindowHint(WindowHintInt.ContextVersionMajor, major); glfw.WindowHint(WindowHintInt.ContextVersionMinor, minor);
        if (major > 3) { glfw.WindowHint(WindowHintBool.OpenGLForwardCompat, true); glfw.WindowHint(WindowHintOpenGlProfile.OpenGlProfile, OpenGlProfile.Core); }
        if (robust) AskForResets(glfw);
        var window = glfw.CreateWindow(64, 64, "", null, null);
        try
        {
            if (window is not null)
            {
                if (look is null) return true;
                glfw.MakeContextCurrent(window); look(GL.GetApi(name => glfw.GetProcAddress(name))); return true;
            }
            var code = glfw.GetError(out byte* text);
            problem = text is null ? code.ToString() : System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)text); return false;
        }
        finally { if (window is not null) glfw.DestroyWindow(window); glfw.DefaultWindowHints(); glfw.SetErrorCallback(Glfw.ErrorCallback); }
    }

    private static void AskForResets(Glfw glfw) => glfw.WindowHint((WindowHintInt)ContextRobustness, LoseContextOnReset);

    /// <summary>Under Wayland a window belongs to a desktop entry by this name; under X11 by its class.</summary>
    internal static void NameApplication(string id)
    {
        var glfw = GlfwProvider.GLFW.Value; glfw.SetErrorCallback(Report); glfw.WindowHintString(WaylandAppId, id); glfw.GetError(out byte* _);
        glfw.SetErrorCallback(Glfw.ErrorCallback);
    }

    /// <summary>From now on trouble with the clipboard, a cursor or an unplugged monitor is a line in the terminal, not an exception.</summary>
    internal static void TakeErrorsLightly() => GlfwProvider.GLFW.Value.SetErrorCallback(Report);

    /// <summary>The part of the main screen that panels and docks leave free, or null when nobody says.</summary>
    internal static (int X, int Y, int Width, int Height)? Desk()
    {
        var glfw = GlfwProvider.GLFW.Value; var screen = glfw.GetPrimaryMonitor(); if (screen is null) return null;
        glfw.GetMonitorWorkarea(screen, out int x, out int y, out int width, out int height); return width > 0 && height > 0 ? (x, y, width, height) : null;
    }

    /// <summary>Where a window of the wanted size goes: in the middle, and never larger than the screen has room for.</summary>
    /// <returns>Whether it had to be made smaller; then it is better maximized.</returns>
    public static (int X, int Y, int Width, int Height, bool Smaller) Place(int width, int height, (int X, int Y, int Width, int Height) desk)
    {
        const int title = 40; int w = Math.Min(width, desk.Width), h = Math.Min(height, desk.Height - title);
        return (desk.X + (desk.Width - w) / 2, desk.Y + title + (desk.Height - title - h) / 2, w, h, w < width || h < height);
    }
}
