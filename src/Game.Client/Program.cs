using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Engine.Platform;
using Game.Client.Capture;
using Game.Core.Content;

namespace Game.Client;

internal static class Program
{
    private const string Usage = """
        SpaceProgram [options]
          --mods <dir>                 Also load content packs from this directory.
          --no-mods                    Leave every mod out, this time only.
          --check-content [path]       List what is wrong with one mod, or with a folder of them (default: your mods folder).
          --windowed <W>x<H>           Window size (default 1600x900).
          --list-scenes                Print the names usable with --capture.
          --capture <scene> <out.png>  Render a scripted scene off-screen and exit.
          --benchmark <route|all>      Fly scripted routes off-screen and report frame times.
          --quality <level>            Low, Medium or High for a capture or benchmark.
          --render-audio <what> <out.wav>  Render a sound, mood:<id> or scenario without playing it.
          --pad                        Show a capture as somebody with a gamepad sees it.
          --native                     Write captures at framebuffer resolution instead of window size.
          --system-gpu                 Run on the GPU the desktop picks instead of the fastest one.
          --careful                    Cut GPU work into small pieces, as is always done on integrated graphics.
          --without <a,b,...>          Leave parts of the landscape out: scatter, tree-shadows, terrain-shadows, clouds,
                                       cirrus, air, moonlight, ground-detail, batches.
          --with <a,b,...>             Draw parts that are off by default on integrated graphics.
          --time-draws                 Let --benchmark also report the longest single draw of every pass.
          --ui-scale <factor>          Interface size for this run, e.g. 1.25.
          --drill <a,b,...>            Fail on purpose each time the Pause key is pressed, to see what a player sees:
                                       tick, draw, ui, key, thread, task, sound, graphics, stuck, trouble.
        Exit codes: 0 all well, 1 a capture went wrong, 2 options not understood, 3 files of the game missing or damaged, 4 no desktop,
        5 no OpenGL 4.6, 70 stopped by a mistake in the game, 71 the graphics driver was reset, 74 closing could not save, 128 + n stopped by signal n.
        """;

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        args = Restart.Begun(args, out _resume);
        try { return Start(args); }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or IndexOutOfRangeException && _reading) { Console.WriteLine(Usage); return 2; }
        catch (ContentUnavailableException ex) { Console.Error.WriteLine(ex.InnerException); return StartProblem.Content(ex.InnerException!).Show(_unattended); }
        catch (WindowUnavailableException ex) { return StartProblem.Of(ex).Show(_unattended); }
    }

    /// <summary>True while the options are being read, and when nobody is there to answer a question.</summary>
    private static bool _reading, _unattended; private static Resume? _resume;
    private sealed class ContentUnavailableException(Exception inner) : Exception(inner.Message, inner);
    private static ContentDatabase Load(FoundMods mods, string[]? idle = null)
    {
        try { return PlayableContent.Load(mods, GameRules.Create(), idle); }
        catch (Exception ex) { throw new ContentUnavailableException(ex); }
    }

    private static int Start(string[] args)
    {
        if (args is ["--render-audio", var what, var wav, ..]) return Audio.AudioRender.Run(Load(FoundMods.In(args[3..])), what, wav);
        if (args is ["--check-content", .. var folder] && folder.Length < 2) return ContentCheck.Run(folder.FirstOrDefault() ?? UserPaths.Mods, Console.Out);
        var mods = new List<string> { UserPaths.Mods }; int width = 1600, height = 900; bool sized = false; _reading = true; string? scene = null, output = null; bool native = false, pad = false, systemGpu = false, noMods = false; float uiScale = 0; string? route = null; var quality = GraphicsQuality.High;
        var rendering = new RenderOptions();
        for (int i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case "--mods" when i + 1 < args.Length: mods.Add(Path.GetFullPath(args[++i])); break;
                case "--no-mods": noMods = true; break;
                case "--windowed" when i + 1 < args.Length:
                    var size = args[++i].Split('x'); width = int.Parse(size[0]); height = int.Parse(size[1]); sized = true; break;
                case "--native": native = true; break;
                case "--pad": pad = true; break;
                case "--system-gpu": systemGpu = true; rendering = rendering with { SystemGpu = true }; break;
                case "--careful": rendering = rendering with { Careful = true }; break;
                case "--time-draws": rendering = rendering with { TimeDraws = true }; break;
                case "--without" when i + 1 < args.Length && RenderOptions.TryParse(args[i + 1], out var without): rendering = rendering with { Without = without }; i++; break;
                case "--with" when i + 1 < args.Length && RenderOptions.TryParse(args[i + 1], out var with): rendering = rendering with { With = with }; i++; break;
                case "--ui-scale" when i + 1 < args.Length: uiScale = float.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--benchmark" when i + 1 < args.Length: route = args[++i]; break;
                case "--quality" when i + 1 < args.Length: quality = Enum.Parse<GraphicsQuality>(args[++i], true); break;
                case "--list-scenes": foreach (string name in CaptureScenes.All.Keys.Order()) Console.WriteLine(name); return 0;
                case "--capture" when i + 2 < args.Length: scene = args[++i]; output = Path.GetFullPath(args[++i]); break;
                case "--drill" when i + 1 < args.Length && Drill.Choose(args[i + 1]): i++; break;
                default: Console.WriteLine(Usage); return args[i] is "-h" or "--help" ? 0 : 2;
            }
        _reading = false; bool scripted = _unattended = scene is not null || route is not null; var benchmark = route is null ? null : Benchmark.Named(route);
        if (route is not null && benchmark is null) { Console.Error.WriteLine($"Unknown route '{route}'. Routes: all, {string.Join(", ", Benchmark.All.Select(r => r.Name))}."); return 2; }
        bool before = !scripted && ModCare.PlayedBefore(UserPaths.Data, UserPaths.Settings);
        WindowSystem.PreferShippedLibraries(); using var watch = scripted ? null : new Watchman(UserPaths.Data);
        if (!scripted)
            foreach (string place in new[] { UserPaths.Data, UserPaths.Config, UserPaths.Saves, UserPaths.Crafts }) SafeFile.Sweep(place, TimeSpan.FromHours(1));
        // A capture must look the same on every machine, so it ignores installed mods and settings.
        var settings = scripted ? new GameSettings { Graphics = quality } : GameSettings.Load(); if (uiScale > 0) settings.UiScaleForNow = uiScale;
        if (scripted) mods.RemoveAt(0);
        using var guard = scripted || noMods || !mods.Any(HasMods) ? null : new StartGuard(UserPaths.StartMarker);
        var use = noMods ? ModUse.Listed : guard?.Begin() ?? ModUse.All;
        var found = use == ModUse.None ? null : FoundMods.In(mods);
        var care = scripted ? new ModCare(found!) : new ModCare(found, mods, UserPaths.ModChoices, before ? settings.DisabledMods : null);
        var content = Load(care.Found, use == ModUse.All ? care.Idle : [ContentDatabase.EveryMod]);
        if (content.Packs.Count == 1) guard?.Reached();   // from here on it is not a start with mods
        if (guard is { LeftOut: true }) Console.Error.WriteLine("The last start with mods did not reach the menu, so this one goes without them.");
        foreach (var issue in content.Issues) Console.Error.WriteLine($"[{issue.PackId}] {issue.Path}: {issue.Message}");
        if (scene is not null && !CaptureScenes.All.ContainsKey(scene)) { Console.Error.WriteLine($"Unknown scene '{scene}'. Try --list-scenes."); return 2; }
        if (settings.PreferFastGpu && !systemGpu) GpuSelection.PreferFast();
        var loop = new WindowLoop(new(Title: "Space Program", Width: width, Height: height, VSync: !scripted, Visible: !scripted, AppId: "spaceprogram", FitScreen: !scripted && !sized));
        var app = new GameApp(loop, content, settings, scene is null ? null : new CaptureRequest(CaptureScenes.All[scene], output!, native) { Pad = pad }, benchmark, rendering, guard, watch, care) { Resume = _resume };
        if (watch is null) { loop.Run(app); return app.ExitCode; }
        watch.Keep = app.KeepFromOutside; app.Again = to => Restart.Now(args, to);
        try { loop.Run(app); return app.Farewell?.Show() ?? app.ExitCode; }
        catch (Exception ex) when (ex is not WindowUnavailableException)
        {
            // Failures on a screen never get here, so this is the start, the end, or the message about a failure.
            if (ex is not GameOverException) Console.Error.WriteLine(ex);
            string? report = ex is GameOverException over ? over.Report : watch.Reports.Write(ex, "starting or closing");
            var problem = StartProblem.Unexpected(ex.InnerException is { } inner && ex is GameOverException ? inner : ex, report);
            watch.Tell(problem); return problem.Show();
        }
    }

    private static bool HasMods(string root)
    {
        try { return Directory.EnumerateDirectories(root).Any() || Directory.EnumerateFiles(root).Any(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
