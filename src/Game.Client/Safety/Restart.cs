using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Game.Client;

/// <summary>A save to go back to once the game has started again.</summary>
/// <param name="Name">The folder of a career, or the file of a flight.</param>
/// <param name="Written">Tells one state of a career from another. Files are moved about when it is saved, and keep their times.</param>
internal sealed record Resume(bool IsCareer, string Name, DateTime Written)
{
    public override string ToString() => $"{(IsCareer ? "career" : "flight")}:{Written.Ticks}:{Name}";
    internal static Resume? Parse(string text) => text.Split(':', 3) is ["career" or "flight", var time, { Length: > 0 } name] parts && long.TryParse(time, out long ticks) && ticks >= 0 && ticks <= DateTime.MaxValue.Ticks
        ? new(parts[0] == "career", name, new(ticks, DateTimeKind.Utc)) : null;
}

/// <summary>Starts the game again: this very program, with the options it was started with, and nothing else ever. There is no shell in between.</summary>
/// <remarks>The new run is started while the old one is still there, so that a player whose game cannot start again keeps the one that is running. It says
/// that it is up, and then waits until the old one has saved everything and is gone. It notices that by its input ending, which happens however a process ends.</remarks>
internal static class Restart
{
    internal const string Failed = "The game could not start itself again. Close it and start it by hand when it suits you; what you chose is kept.";
    internal const string Option = "--again"; private const string Up = "up"; private const string Program = "SpaceProgram";
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);
    /// <summary>Kept until the end: letting go of it would end its input.</summary>
    private static Process? _next; internal static Process? Next => _next;

    /// <summary>In a run that was started by <see cref="Now"/>: waits for the one before it, and takes out of the options what was meant for this.</summary>
    internal static string[] Begun(string[] args, out Resume? to)
    {
        to = null; if (args is not [.. var own, Option, var goal]) return args; to = Resume.Parse(goal);
        if (!Console.IsInputRedirected) return own;
        Console.Out.WriteLine(Up); Console.Out.Flush();
        Task.Run(() => { try { using var input = Console.OpenStandardInput(); var some = new byte[64]; while (input.Read(some) > 0) { } } catch (IOException) { } }).Wait(Longest);
        return own;
    }

    /// <param name="args">What this run was started with. Leaving the mods out was meant for one run, and that one is over.</param>
    /// <returns>Why the game cannot start again, or null when it is about to, and only waits for this run to end.</returns>
    internal static string? Now(IEnumerable<string> args, Resume? to) => From(AppContext.BaseDirectory, args, to, TimeSpan.FromSeconds(10));

    internal static string[] Options(IEnumerable<string> args, Resume? to) => [.. args.Where(a => a != "--no-mods"), Option, to?.ToString() ?? ""];

    /// <param name="folder">Where the game is. Only a program of its name is started.</param>
    /// <param name="patience">How long it may take to say that it is up.</param>
    internal static string? From(string folder, IEnumerable<string> args, Resume? to, TimeSpan patience)
    {
        string program = Path.Combine(folder, OperatingSystem.IsWindows() ? Program + ".exe" : Program); Process? next = null;
        try
        {
            var start = new ProcessStartInfo(program, Options(args, to)) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
            next = Process.Start(start); var said = next!.StandardOutput.ReadLineAsync();
            if (said.Wait(patience) && said.Result == Up) { _next = next; return null; }
            Console.Error.WriteLine($"{program} was started again and did not answer.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException) { Console.Error.WriteLine($"{program} could not be started again: {ex.Message}"); }
        try { next?.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        next?.Dispose(); return Failed;
    }
}
