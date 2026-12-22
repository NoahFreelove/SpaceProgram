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
          --check-content [dir]        List what is wrong with the mods in this directory (default: your mods folder).
          --windowed <W>x<H>           Window size (default 1600x900).
          --list-scenes                Print the names usable with --capture.
          --capture <scene> <out.png>  Render a scripted scene off-screen and exit.
          --benchmark <route|all>      Fly scripted routes off-screen and report frame times.
          --quality <level>            Low, Medium or High for a capture or benchmark.
          --render-audio <what> <out.wav>  Render a sound, mood:<id> or scenario without playing it.
          --native                     Write captures at framebuffer resolution instead of window size.
          --system-gpu                 Run on the GPU the desktop picks instead of the fastest one.
          --careful                    Cut GPU work into small pieces, as is always done on integrated graphics.
          --without <a,b,...>          Leave parts of the landscape out: scatter, tree-shadows, terrain-shadows, clouds,
                                       cirrus, air, moonlight, ground-detail, batches.
          --with <a,b,...>             Draw parts that are off by default on integrated graphics.
          --time-draws                 Let --benchmark also report the longest single draw of every pass.
          --ui-scale <factor>          Interface size for this run, e.g. 1.25.
        """;

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args is ["--render-audio", var what, var wav, ..]) return Audio.AudioRender.Run(PlayableContent.Load(args[3..], GameRules.Create()), what, wav);
        if (args is ["--check-content", .. var folder] && folder.Length < 2) return ContentCheck.Run(folder.FirstOrDefault() ?? UserPaths.Mods, Console.Out);
        var mods = new List<string> { UserPaths.Mods }; int width = 1600, height = 900; string? scene = null, output = null; bool native = false, systemGpu = false, noMods = false; float uiScale = 0; string? route = null; var quality = GraphicsQuality.High;
        var rendering = new RenderOptions();
        for (int i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case "--mods" when i + 1 < args.Length: mods.Add(Path.GetFullPath(args[++i])); break;
                case "--no-mods": noMods = true; break;
                case "--windowed" when i + 1 < args.Length:
                    var size = args[++i].Split('x'); width = int.Parse(size[0]); height = int.Parse(size[1]); break;
                case "--native": native = true; break;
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
                default: Console.WriteLine(Usage); return args[i] is "-h" or "--help" ? 0 : 2;
            }
        bool scripted = scene is not null || route is not null; var benchmark = route is null ? null : Benchmark.Named(route);
        if (route is not null && benchmark is null) { Console.Error.WriteLine($"Unknown route '{route}'. Routes: all, {string.Join(", ", Benchmark.All.Select(r => r.Name))}."); return 2; }
        // A capture must look the same on every machine, so it ignores installed mods and settings.
        var settings = scripted ? new GameSettings { Graphics = quality } : GameSettings.Load(); if (uiScale > 0) settings.UiScale = uiScale;
        if (scripted) mods.RemoveAt(0);
        using var guard = scripted || noMods || !mods.Any(HasFolders) ? null : new StartGuard(UserPaths.StartMarker);
        var use = noMods ? ModUse.Listed : guard?.Begin() ?? ModUse.All;
        var content = PlayableContent.Load(use == ModUse.None ? [] : mods, GameRules.Create(),
            use == ModUse.All ? settings.DisabledMods : [ContentDatabase.EveryMod]);
        if (content.Packs.Count == 1) guard?.Reached();   // from here on it is not a start with mods
        if (guard is { LeftOut: true }) Console.Error.WriteLine("The last start with mods did not reach the menu, so this one goes without them.");
        foreach (var issue in content.Issues) Console.Error.WriteLine($"[{issue.PackId}] {issue.Path}: {issue.Message}");
        if (scene is not null && !CaptureScenes.All.ContainsKey(scene)) { Console.Error.WriteLine($"Unknown scene '{scene}'. Try --list-scenes."); return 2; }
        if (settings.PreferFastGpu && !systemGpu) GpuSelection.PreferFast();
        var loop = new WindowLoop(new(Title: "Space Program", Width: width, Height: height, VSync: !scripted, Visible: !scripted));
        var app = new GameApp(loop, content, settings, scene is null ? null : new CaptureRequest(CaptureScenes.All[scene], output!, native), benchmark, rendering, guard);
        loop.Run(app);
        return app.ExitCode;
    }

    private static bool HasFolders(string root)
    {
        try { return Directory.EnumerateDirectories(root).Any(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
