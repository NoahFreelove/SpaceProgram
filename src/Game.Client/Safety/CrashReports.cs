using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Game.Client;

/// <summary>Writes down what went wrong, for the player to read and to pass on if they want to. Nothing is sent anywhere.</summary>
/// <remarks>Reports are plain text. The home folder, the user's name and the computer's name are taken out before anything is written.</remarks>
internal sealed class CrashReports(string folder)
{
    private const int Kept = 20, MostPerRun = 10, LogLines = 60;
    private readonly DateTime _started = DateTime.Now; private readonly Dictionary<string, string> _written = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    /// <summary>Lines about the game and the machine that hold for the whole run, in the order they were learned.</summary>
    internal List<(string Name, string Value)> Facts { get; } = [];
    /// <summary>The same for what may change while the game runs.</summary>
    internal Func<IEnumerable<(string Name, string Value)>>? Live { get; set; }

    /// <returns>The file, or null when none could be written. The same mistake again is only noted in the report it already has.</returns>
    /// <param name="scene">Where the player was and what was going on.</param>
    /// <param name="during">The part of the game that failed, in a word or two.</param>
    internal string? Write(Exception error, string during, IEnumerable<(string Name, string Value)>? scene = null)
    {
        lock (_gate)
            try
            {
                string kind = Fingerprint(error);
                if (_written.TryGetValue(kind, out string? known)) { File.AppendAllText(known, $"Again at {DateTime.Now:HH:mm:ss}, in {during}.\n"); return known; }
                if (_written.Count >= MostPerRun) return null; Directory.CreateDirectory(folder);
                string stem = $"{DateTime.Now:yyyy-MM-dd-HHmmss}-{Root(error).GetType().Name}", path = Path.Combine(folder, stem + ".txt");
                for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{stem}-{i}.txt");
                SafeFile.Write(path, Compose(error, during, scene ?? [])); _written[kind] = path;
                foreach (string old in Directory.EnumerateFiles(folder, "*.txt").OrderDescending(StringComparer.Ordinal).Skip(Kept).ToArray()) File.Delete(old);
                return path;
            }
            // There is nowhere left to complain to.
            catch (Exception ex) { Console.Error.WriteLine($"No crash report could be written: {ex.Message}"); return null; }
    }

    internal string Compose(Exception error, string during, IEnumerable<(string Name, string Value)> scene)
    {
        var text = new StringBuilder("Space Program crash report\n\nThis file is only on this computer. The game sends nothing to anyone. If you want help, pass it on yourself;\n"
            + "your home folder, user name and computer name have been left out.\n\n");
        void Line(string name, string value) => text.Append(CultureInfo.InvariantCulture, $"{name + ":",-13}{value.ReplaceLineEndings(" ")}\n");
        Line("When", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}, {Say(DateTime.Now - _started)} after the start"); Line("Failed in", during);
        foreach (var (name, value) in scene) Line(name, value); foreach (var (name, value) in Facts.Concat(Now())) Line(name, value);
        Line("System", $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, {RuntimeInformation.FrameworkDescription}");
        Line("Memory", $"{Environment.WorkingSet >> 20} MB used, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 20} MB in the computer");
        text.Append(CultureInfo.InvariantCulture, $"\nWhat happened\n\n{error}\n\nThe last lines of the log\n\n");
        foreach (string line in GameLog.Last(LogLines)) text.Append(line).Append('\n');
        return Scrub(text.Append('\n').ToString());
    }

    private IEnumerable<(string, string)> Now() { try { return Live?.Invoke().ToArray() ?? []; } catch (Exception) { return []; } }

    private static Exception Root(Exception error)
    {
        while (error is AggregateException or System.Reflection.TargetInvocationException && error.InnerException is { } inner) error = inner;
        return error;
    }
    /// <summary>Two failures are the same when the same kind of thing went wrong in the same place.</summary>
    private static string Fingerprint(Exception error)
        => $"{Root(error).GetType()} {string.Join('\n', (Root(error).StackTrace ?? Root(error).Message).Split('\n').Take(3))}";
    private static string Say(TimeSpan time) => time.TotalMinutes < 2 ? $"{time.TotalSeconds:0} seconds" : time.TotalHours < 2
        ? $"{time.TotalMinutes:0} minutes" : $"{time.TotalHours:0.0} hours";

    /// <summary>Takes out what says who and where the player is.</summary>
    internal static string Scrub(string text)
        => Scrub(text, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), UserPaths.Data, Environment.UserName, Environment.MachineName);
    internal static string Scrub(string text, string home, string data, string user, string machine)
    {
        if (data.Length > 1) text = text.Replace(data, "<game data>", StringComparison.Ordinal);
        if (home.Length > 1) text = text.Replace(home, "~", StringComparison.Ordinal);
        // Home folders of other names: a disk moved from another computer, or the machine a mod was made on.
        text = Regex.Replace(text, @"(?<=(/home|/Users|[A-Za-z]:\\Users)[/\\])[^/\\\s:""']+", "<user>");
        foreach (var (word, instead) in new[] { (user, "<user>"), (machine, "<computer>") })
            if (word.Length > 1) text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}_]){Regex.Escape(word)}(?![\p{{L}}\p{{N}}_])", instead);
        return text;
    }
}
