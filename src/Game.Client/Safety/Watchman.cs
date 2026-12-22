using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Content;
using Silk.NET.OpenGL;

namespace Game.Client;

/// <summary>Thrown when a failure cannot even be shown. The game has to end, but not without a word.</summary>
/// <param name="report">The crash report, if there is one.</param>
internal sealed class GameOverException(string? report, Exception inner) : Exception(inner.Message, inner) { internal string? Report { get; } = report; }

/// <summary>Looks after a game that somebody is playing: crash reports, requests to stop, and failures on threads the game loop never sees.</summary>
/// <remarks>Captures and benchmarks have none. They fail loudly and write nothing into the player's folders.</remarks>
internal sealed class Watchman : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private readonly LastRun _run; private readonly StopSignals _signals; private int _ending; private static Watchman? _current;

    /// <param name="data">Folder for the reports, the log and the marker that says the game is running.</param>
    internal Watchman(string data)
    {
        _current = this; GameLog.Start(Path.Combine(data, "log.txt")); Reports = new(Path.Combine(data, "crash-reports")); _run = new(Path.Combine(data, "running"));
        _signals = new(Stuck, Patience); var build = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Reports.Facts.Add(("Build", build ?? "unknown")); AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += OnUnobserved;
    }

    internal CrashReports Reports { get; }
    /// <summary>See <see cref="LastRun.Left"/>.</summary>
    internal string? Left => _run.Left;
    /// <summary>What to exit with after a request to stop, or null while there was none.</summary>
    internal int? StopCode => _signals.ExitCode is > 0 and var code ? code : null;
    /// <summary>Saves what is being played, called from a thread that is not the game's. The argument is how long to wait for the game to hold still.</summary>
    internal Func<TimeSpan, bool>? Keep { get; set; }

    /// <summary>Notes for later reports what this game is made of and runs on.</summary>
    internal void Look(GL gl, ContentDatabase content, Func<string> window, Func<string> sound)
    {
        string Mods() => content.Packs.Count == 1 ? "none" : string.Join(", ", content.Packs.Skip(1).Select(p => $"{p.Manifest.Id} {p.Manifest.Version}"));
        Reports.Facts.Insert(0, ("Version", content.Packs[0].Manifest.Version));
        Reports.Facts.Add(("Mods", Mods() + (content.Issues.Count > 0 ? $"; {content.Issues.Count} problems" : "")));
        Reports.Facts.Add(("Graphics", $"{gl.GetStringS(StringName.Renderer)}, {gl.GetStringS(StringName.Vendor)}, OpenGL {gl.GetStringS(StringName.Version)}"
            + (gl.GetInteger(GLEnum.ResetNotificationStrategy) == (int)GLEnum.LoseContextOnReset ? "" : ", cannot tell when the driver is reset")));
        Reports.Live = () => [("Window", window()), ("Sound", sound())];
    }

    /// <summary>Writes down a failure that the game can go on without: a stretch of ground, a sound, a course that was asked for.</summary>
    internal static void Report(Exception error) => _current?.Note(error);
    private void Note(Exception error) { Console.Error.WriteLine($"Went on after: {error}"); Reports.Write(error, "the background; the game went on"); }
    /// <summary>The first picture is up.</summary>
    internal void Reached() => Console.Error.WriteLine($"Ready after {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds:0.0} s.");
    internal void Tell(StartProblem problem) => _run.Tell($"{problem.Title}.\n{problem.Text}");

    private void Stuck()
    {
        bool saved = Keep?.Invoke(TimeSpan.Zero) ?? false;
        Console.Error.WriteLine($"The game did not answer within {Patience.TotalSeconds:0} s and is ended. {(saved ? "What was being played is saved." : "Careers and flights are as they were last saved.")}");
    }

    private void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e) { e.SetObserved(); Note(e.Exception); }

    /// <summary>The runtime is about to end the process, whatever is done here. So is this, but with a message and the game saved.</summary>
    private void OnUnhandled(object sender, UnhandledExceptionEventArgs e)
    {
        if (Interlocked.Exchange(ref _ending, 1) != 0) return; var error = e.ExceptionObject as Exception ?? new InvalidOperationException($"{e.ExceptionObject}");
        Console.Error.WriteLine($"Failed outside of the game loop: {error}");
        string? report = Reports.Write(error, $"the thread \"{Thread.CurrentThread.Name ?? "without a name"}\"");
        bool saved = false; try { saved = Keep?.Invoke(Patience) ?? false; } catch (Exception ex) { Console.Error.WriteLine($"Not saved: {ex}"); }
        var problem = StartProblem.Unexpected(error, report, saved); Tell(problem); StopSignals.End(problem.Show());
    }

    public void Dispose()
    {
        _current = null; AppDomain.CurrentDomain.UnhandledException -= OnUnhandled; TaskScheduler.UnobservedTaskException -= OnUnobserved;
        _signals.Dispose(); _run.Dispose();
    }
}
