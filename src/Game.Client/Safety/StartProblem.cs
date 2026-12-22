using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Engine.Platform;

namespace Game.Client;

/// <summary>What to tell somebody whose game does not run: why, and what they can do about it.</summary>
/// <param name="ExitCode">Tells scripts apart what a person reads in <paramref name="Text"/>.</param>
internal sealed record StartProblem(string Title, string Text, int ExitCode)
{
    internal const int NoContent = 3, NoDesktop = 4, NoGraphics = 5, Mistake = 70, GraphicsLost = 71, NotSaved = 74;
    private const string Drivers = "The game needs OpenGL 4.6: a graphics card or chip from about 2014 or later, with an up-to-date driver.";

    internal static StartProblem Of(WindowUnavailableException ex) => ex.Obstacle switch
    {
        WindowObstacle.NoDesktop => new("There is no desktop to open a window on",
            "Neither Wayland nor X11 answered. Start the game from a graphical session. Over ssh or in a container, WAYLAND_DISPLAY or DISPLAY has to be set.\n"
            + $"The window system said: {ex.Message}", NoDesktop),
        WindowObstacle.NoLibrary => new("A part of the game is missing",
            $"The window library (GLFW) that comes with the game could not be loaded. Unpack or install the game again.\nThe system said: {ex.Message}", NoContent),
        _ => new("The graphics driver is not up to this game",
            Drivers + "\n" + (ex.Offered is { } offered ? $"This computer offers OpenGL {offered}."
                : $"This computer offers no OpenGL at all. The driver said: {ex.Message}")
            + (ex.Offered?.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase) == true
                ? "\nllvmpipe means that no graphics driver is in use. Install the one for your card and restart." : ""), NoGraphics),
    };

    /// <summary>Everything the game itself brings along, such as parts and planets, failed to load.</summary>
    internal static StartProblem Content(Exception ex) => ex is DirectoryNotFoundException
        ? new("The game's content folder is missing",
            "There has to be a folder called \"content\" next to the program. Keep everything together when you move the game, or unpack it again.", NoContent)
        : new("The game's own files are damaged",
            $"Unpack or install the game again. If you changed anything in the content folder, undo that; changes belong in a mod.\nWhat was found: {ex.Message}", NoContent);

    internal static StartProblem Unexpected(Exception ex, string? report, bool saved = false) => new("The game had to stop",
        $"It ran into a mistake it could not get past ({ex.GetType().Name}).{(saved ? " What you were doing was saved first." : " Careers and flights are as they were last saved.")}\n" + About(report), Mistake);
    internal static StartProblem LostGraphics(string? report, bool saved) => new("The graphics driver stopped",
        $"The driver was reset, and the game cannot draw any more.{(saved ? " What you were doing was saved first." : " Careers and flights are as they were last saved.")}\n"
        + "If it keeps happening, update the driver, or choose lower graphics quality in Settings.\n" + About(report), GraphicsLost);
    internal static StartProblem NotKept(string why)
        => new("The last stretch was not saved", $"{why.TrimEnd('.')}. Careers and flights are as they were last saved.", NotSaved);
    private static string About(string? report) => report is null ? "No crash report could be written."
        : $"A crash report is in {report}\nIt stays on this computer unless you pass it on.";

    /// <summary>Tells the player in the terminal and, when nobody can be looking at one, on the screen.</summary>
    internal int Show(bool unattended = false)
    {
        Console.Error.WriteLine($"\n{Title}.\n{Text}"); if (!unattended && Console.IsErrorRedirected && !OperatingSystem.IsWindows()) Dialog(); return ExitCode;
    }

    private void Dialog()
    {
        if (Environment.GetEnvironmentVariable("SPACE_PROGRAM_NO_DIALOGS") is { Length: > 0 }) return;
        if (Environment.GetEnvironmentVariable("DISPLAY") is null or "" && Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is null or "") return;
        var tools = new (string Name, string[] Arguments)[]
        {
            ("zenity", ["--error", "--no-markup", "--title", "Space Program", "--width", "480", "--text", $"{Title}.\n\n{Text}"]),
            ("kdialog", ["--title", "Space Program", "--error", $"{Title}.\n\n{Text}"]), ("xmessage", ["-center", $"{Title}.\n\n{Text}"]),
        };
        foreach (var (name, arguments) in tools)
            try { using var shown = Process.Start(new ProcessStartInfo(name, arguments) { UseShellExecute = false }); if (shown is not null) return; }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { }
    }
}
