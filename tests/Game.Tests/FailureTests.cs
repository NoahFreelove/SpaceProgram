using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Engine.Platform;
using Game.Client;
using Game.Client.Ui;
using Game.Rendering;
using Xunit;

namespace Game.Tests;

/// <summary>What the game does with its own mistakes.</summary>
public sealed class FailureTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("failures-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Exception Thrown(string message) { try { throw new InvalidOperationException(message); } catch (Exception ex) { return ex; } }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Exception Another() { try { throw new FormatException("Something else."); } catch (Exception ex) { return ex; } }

    // ---- reports ----

    [Fact]
    public void AReportSaysWhatHappenedButNotToWhom()
    {
        const string text = "/home/anna/.local/share/SpaceProgram/log.txt, /home/anna/x, /home/bob/mods/a.json, C:\\Users\\Carl\\x, annabel, by anna on workbench.";
        Assert.Equal("<game data>/log.txt, ~/x, /home/<user>/mods/a.json, C:\\Users\\<user>\\x, annabel, by <user> on <computer>.",
            CrashReports.Scrub(text, "/home/anna", "/home/anna/.local/share/SpaceProgram", "anna", "workbench"));

        var reports = new CrashReports(_folder) { Live = () => throw new InvalidOperationException("The window is gone.") };
        reports.Facts.Add(("Graphics", "A card"));
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            made = File.ReadAllText(reports.Write(Thrown($"No {home}/mods."), "drawing", [("Screen", "a flight")])!);
        foreach (string wanted in new[] { "Failed in:   drawing", "Screen:      a flight", "Graphics:    A card",
            "System.InvalidOperationException: No ~/mods.", nameof(Thrown) }) Assert.Contains(wanted, made);
        Assert.DoesNotContain(home, made);
    }

    [Fact]
    public void TheSameMistakeIsWrittenDownOnce()
    {
        var reports = new CrashReports(_folder); string first = reports.Write(Thrown("One."), "drawing")!;
        Assert.Equal(first, reports.Write(Thrown("Two."), "drawing"));
        Assert.NotEqual(first, reports.Write(Another(), "drawing")); Assert.Equal(2, Directory.GetFiles(_folder).Length);
        Assert.Contains("Again at", File.ReadAllText(first));
    }

    [Fact]
    public void ReportsDoNotPileUp()
    {
        for (int i = 0; i < 30; i++) File.WriteAllText(Path.Combine(_folder, $"2020-01-{i + 1:00}-000000-Old.txt"), "");
        var reports = new CrashReports(_folder); string made = reports.Write(Thrown("One."), "drawing")!; var left = Directory.GetFiles(_folder);
        Assert.Equal(20, left.Length); Assert.Contains(made, left); Assert.DoesNotContain(left, f => f.Contains("2020-01-01", StringComparison.Ordinal));
        Assert.Null(new CrashReports("/dev/null/reports").Write(Thrown("Nowhere to go."), "drawing"));
    }

    // ---- not going round in circles ----

    [Fact]
    public void AFailureSoonAfterAnotherIsSuspectAndAWayIsTakenOnce()
    {
        var now = TimeSpan.FromMinutes(5); var trouble = new Trouble(() => now); Assert.False(trouble.Happened()); now += TimeSpan.FromSeconds(59);
        Assert.True(trouble.Happened());
        now += Trouble.Calm; Assert.False(trouble.Happened());
        var save = new WayOn("Go on", "", () => null, "career"); var menu = new WayOn("Title screen", "", () => null);
        Assert.Equal([save, menu], trouble.Untried([save, menu]));
        now += Trouble.Calm; Assert.Null(trouble.Take(save)); Assert.Equal([menu], trouble.Untried([save, menu]));
        // Loading a save that fails counts from the loading.
        trouble.Take(menu); Assert.Equal([menu], trouble.Untried([save, menu])); Assert.True(trouble.Happened());
    }

    [Fact]
    public void ThePieceOfWorldThatCannotBeMadeIsLeftOut()
    {
        var failures = new List<Exception>(); var before = BackgroundWork.Failed; BackgroundWork.Failed = failures.Add;
        try
        {
            int tried = 0;
            using var builder = new BackgroundBuilder<Piece, Box>("test", 1, (order, box) =>
            {
                if (order.Id == 2) { Interlocked.Increment(ref tried); throw new DivideByZeroException(); }
                box.Id = order.Id;
            });
            var made = new List<int>();
            for (int round = 0; round < 200 && (made.Count < 9 || failures.Count == 0); round++)
            {
                builder.Publish([.. Enumerable.Range(0, 10).Where(i => !made.Contains(i)).Select(i => new Piece(i))]); Thread.Sleep(2);
                while (builder.TryCollect(out var order, out _)) if (!made.Contains(order.Id)) made.Add(order.Id);
            }
            Assert.Equal([0, 1, 3, 4, 5, 6, 7, 8, 9], made.Order()); Assert.Equal(1, tried);
            Assert.IsType<DivideByZeroException>(Assert.Single(failures).InnerException);
        }
        finally { BackgroundWork.Failed = before; }
    }
    private readonly record struct Piece(int Id) : IOrder<Piece> { public double Priority => Id; public bool Matches(in Piece other) => Id == other.Id; }
    private sealed class Box { internal int Id; }

    // ---- the last run ----

    [Fact]
    public void TheNextStartKnowsHowThisOneEnded()
    {
        string path = Path.Combine(_folder, "data", "running");
        using (var first = new LastRun(path)) { Assert.Null(first.Left); using var second = new LastRun(path); Assert.Null(second.Left); }
        Assert.False(File.Exists(path));
        using (var told = new LastRun(path)) { told.Tell("The graphics driver stopped."); }
        using (var after = new LastRun(path)) Assert.Equal("The graphics driver stopped.", after.Left);
        File.WriteAllText(path, ""); using (var killed = new LastRun(path)) Assert.Equal("", killed.Left);
        using var nowhere = new LastRun("/dev/null/running"); Assert.Null(nowhere.Left); nowhere.Tell("Nobody hears this.");
    }

    [Fact]
    public void TheLogIsKeptInAFileAndTheOneBefore()
    {
        string path = Path.Combine(_folder, "log.txt"); var terminal = new StringWriter(); var log = new GameLog(terminal, path); log.WriteLine("First.");
        log.Write("Sec"); log.Write("ond.\n");
        Assert.Equal("First.\nSecond.\n", terminal.ToString());
        Assert.Equal(["First.", "Second."], GameLog.Last(200).Where(l => l is "First." or "Second.").TakeLast(2));
        Assert.Equal(2, ReadShared(path).Length); _ = new GameLog(terminal, path); Assert.Equal(2, ReadShared(Path.Combine(_folder, "log-before.txt")).Length);
        new GameLog(terminal, "/dev/null/log.txt").WriteLine("Only the terminal hears this.");
    }
    private static string[] ReadShared(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    // ---- words ----

    [Fact]
    public void AStartThatFailsHasItsOwnExitCodeAndSaysWhatToDo()
    {
        var problems = new[]
        {
            StartProblem.Content(new DirectoryNotFoundException()), StartProblem.Of(new(WindowObstacle.NoDesktop, "X11: Failed to open display")),
            StartProblem.Of(new(WindowObstacle.NoGraphics, "No", "4.3 on llvmpipe")), StartProblem.Unexpected(new FormatException(), null),
            StartProblem.LostGraphics(null, true), StartProblem.NotKept("Could not save, because the disk is full"),
        };
        Assert.Equal([3, 4, 5, 70, 71, 74], problems.Select(p => p.ExitCode)); Assert.Contains("\"content\"", problems[0].Text);
        Assert.Contains("DISPLAY", problems[1].Text);
        Assert.Contains("offers OpenGL 4.3", problems[2].Text); Assert.Contains("no graphics driver is in use", problems[2].Text);
        Assert.Contains("was saved first", problems[4].Text);
        Assert.Equal(3, StartProblem.Of(new(WindowObstacle.NoLibrary, "No")).ExitCode);
    }

    [Fact]
    public void ALongPathStaysInsideItsPanel()
    {
        const string path = "/home/player/.local/share/SpaceProgram/crash-reports/2026-12-22-174216-InvalidOperationException.txt";
        static float Measure(string s) => s.Length;
        var lines = UiFont.Wrap($"A crash report is in {path}", 60, Measure); Assert.All(lines, l => Assert.True(l.Length <= 60, l));
        Assert.Equal("A crash report is in", lines[0]);
        Assert.Equal(path, string.Concat(lines.Skip(1))); Assert.EndsWith("/", lines[1]);
        Assert.Equal(["a", "word", "too wide"], UiFont.Wrap("a word\ntoo wide", 1, s => s == "too wide" ? 1 : s.Length));
    }
}
