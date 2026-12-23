using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Engine.Core;
using Engine.Sim;
using Game.Client;
using Game.Client.Audio;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.World;
using ImGuiNET;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

[CollectionDefinition(nameof(HudLayoutTests), DisableParallelization = true)]
public sealed class HudLayoutCollection;

/// <summary>Lays the real instruments out without a window and looks for panels that cover each other: every side panel with
/// somebody talking, messages, lessons and warnings, in the windows people have.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class HudLayoutTests(ITestOutputHelper output) : IDisposable
{
    private readonly nint _context = UiHost.CreateContext(); private readonly List<GCHandle> _pinned = []; private float _fonts;
    private readonly GameAudio _audio = new(TestWorld.Content, new(), silent: true);
    public void Dispose() { Kit.Laid = null; ImGui.DestroyContext(_context); foreach (var pin in _pinned) pin.Free(); _audio.Dispose(); }

    public static TheoryData<int, int, float> Windows()
    {
        var data = new TheoryData<int, int, float>();
        foreach (var (w, h) in new[] { (1280, 720), (1366, 768), (1600, 900), (1920, 1080), (2560, 1080) }) foreach (float scale in new[] { 1, 1.25f }) data.Add(w, h, scale);
        return data;
    }

    private Vector2 Open(int width, int height, float preference)
    {
        ImGui.SetCurrentContext(_context); var window = new Vector2(width, height); float scale = UiHost.FittedScale(window, preference); var io = ImGui.GetIO();
        if (_fonts != scale)
        {
            Fonts.Load(TestWorld.Content); io.Fonts.Clear(); Fonts.AddTo(io.Fonts, scale, _pinned, UiHost.IsSmall(window)); io.Fonts.Build(); io.Fonts.GetTexDataAsRGBA32(out nint _, out _, out _); io.Fonts.SetTexID(1);
            Fonts.Measure(_fonts = scale);
        }
        io.DisplaySize = window / scale; io.DeltaTime = 1 / 60f; Theme.Apply(); return io.DisplaySize;
    }
    private void Frame(Action draw) { Kit.Laid = []; ImGui.NewFrame(); Canvas.FrameStarted(_fonts); draw(); ImGui.EndFrame(); }

    private GameServices Services(HowMuch much = HowMuch.Calm) => new()
    { App = null!, Content = TestWorld.Content, Settings = new() { Instruments = much }, Parts = null!, Renderer = null!, Ui = null!, Keys = new(new()), Audio = _audio, Input = null!, IsCapture = true };

    // ---- what can be on the screen --------------------------------------

    private static readonly Advisory[] Trouble =
    [
        new(AdvisoryKind.Overheating, AdvisoryLevel.Caution, "Getting hot", "Heat shield M is at 68% of what it can take, 1,904 K. Keep the heat shield facing the airflow."),
        new(AdvisoryKind.Unstable, AdvisoryLevel.Caution, "About to tumble", "The nose is 31° off the airflow, and thicker air will throw the craft around. Set SAS to retrograde."),
        new(AdvisoryKind.ParachutesPacked, AdvisoryLevel.Caution, "Parachute still packed", "It is slow enough to open."), new(AdvisoryKind.PowerLow, AdvisoryLevel.Caution, "Power low", "The batteries last another 3 min."),
        new(AdvisoryKind.Damaged, AdvisoryLevel.Note, "Damaged", "A strut has broken."),
    ];
    private const string Speech = "That is as close as anybody has come to it, and closer than I would have let you. Hold it there while the instruments run, "
        + "and when they are done we would all be glad if you came home. The kettle is on, and there is a queue of people here who want to shake your hand.";
    private static readonly string[] News =
    [
        "Alongside: the gravimeter can be taken here. Press B", "A piece the size of a hill has come down on the far side of Luna. The observatory is still counting the craters it left behind",
        "+14.2 science", "Close to it: 3,000 km or less, and slow enough to look", "Quicksaved",
    ];
    private static readonly (string, bool)[] Goals =
    [
        ("Reach a stable orbit around Luna", true), ("Come within 3,000 km of the Visitor before it leaves, with somebody aboard who can describe it · 41,300 km", false),
        ("Take a gravimeter reading there", false), ("Bring everybody home", false), ("Extra: bring the seismometer back in one piece", false),
    ];

    private static void Warn(FlightHud hud) => hud.Rehearsed = Trouble;
    private static void Talk(FlightHud hud) => hud.Say(new("Ines Okafor", Speech, "Flight Director", Seconds: 60));
    private static void Tell(FlightHud hud) { foreach (string text in News) hud.Notify(text, seconds: 60, urgency: Urgency.News); }

    /// <summary>Everybody talking at once, for as long as a test looks.</summary>
    internal static void Clutter(FlightHud hud)
    {
        Warn(hud); hud.Say(new("Ines Okafor", Speech, "Flight Director", Seconds: 9000)); foreach (string text in News) hud.Notify(text, seconds: 9000, urgency: Urgency.News);
        hud.Objectives = Goals; hud.ObjectivesTitle = "Alongside"; hud.Programme = new("Science", () => 420, (_, _) => { }); hud.Readings = 2;
    }

    /// <summary>Flights whose instruments differ, by name.</summary>
    private static IEnumerable<(string Name, FlightSession Session)> Flights()
    {
        yield return ("pad", TestWorld.Flight()); yield return ("orbit", TestWorld.Flight(LaunchKind.Orbit));
        yield return ("landing", CockpitTests.AboveLuna(1800, 40, 12)); yield return ("docking", DockingFlightTests.Meet("top", 12, 1));
        var pair = DockingFlightTests.Meet("top", 1, 0, .2); for (int i = 0; i < 3000 && pair.Crafts.Count > 1; i++) pair.Tick(); yield return ("docked", pair);
        var burn = TestWorld.Flight(LaunchKind.Orbit); burn.Plan.Add(new(burn.Clock.TickCount + 60000, new Vec3d(120, 0, 0))); burn.Target = "Luna"; burn.Tick(); burn.RequestedWarp = 1000; yield return ("burn", burn);
    }

    /// <summary>What may lie over something else: the ball's square has empty corners, and a menu the pilot opened by clicking belongs on top.</summary>
    private static bool Allowed(string a, string b) => a == b && a is "lamp" || (a, b) is ("ball", "speed" or "altitude" or "landing" or "burn") or ("speed" or "altitude" or "landing" or "burn", "ball") || a is "part" or "card" || b is "part" or "card";

    private static List<string> Overlaps(Vector2 room)
    {
        var found = new List<string>(); var laid = Kit.Laid!;
        for (int i = 0; i < laid.Count; i++)
        {
            var (name, min, max) = laid[i]; if (min.X < -.6f || min.Y < -.6f || max.X > room.X + .6f || max.Y > room.Y + .6f) found.Add($"{name} leaves the window");
            for (int j = i + 1; j < laid.Count; j++)
            {
                var (other, from, to) = laid[j]; if (Allowed(name, other)) continue; Vector2 a = Vector2.Max(min, from), b = Vector2.Min(max, to);
                if (b.X - a.X > 1 && b.Y - a.Y > 1) found.Add($"{name} and {other} by {b.X - a.X:0}x{b.Y - a.Y:0}");
            }
        }
        return found;
    }

    [Theory, MemberData(nameof(Windows))]
    public void NothingCoversAnythingElse(int width, int height, float preference)
    {
        var room = Open(width, height, preference); var wrong = new SortedDictionary<string, string>(StringComparer.Ordinal); int looked = 0; output.WriteLine($"{room.X:0} x {room.Y:0} units");
        foreach (var (name, session) in Flights())
            foreach (var drawer in Enum.GetValues<Drawer>())
                foreach (bool map in new[] { false, true })
                    for (int extras = 0; extras < 32 * 3; extras++)
                    {
                        // Everything open at once is what a small window finds hardest; the rest of the time a few of those will do.
                        var much = (HowMuch)(extras / 32); if (map && name is "pad" or "landing" or "docking" || much != HowMuch.Calm && (extras % 32) is not (0 or 5 or 14 or 22 or 31)) continue;
                        var services = Services(much); var hud = new FlightHud(services) { Objectives = Goals, ObjectivesTitle = "Alongside", Programme = new("Science", () => 420, (_, _) => { }), Readings = 2 };
                        using var view = new MapView(services); view.Attach(hud); hud.TopInset = (extras & 16) != 0 && !map ? 52 : 0; if (map && (extras & 16) != 0) view.SelectedNode = 0; if (drawer != Drawer.None) hud.ToggleDrawer(drawer);
                        if ((extras & 1) != 0) Talk(hud); if ((extras & 2) != 0) Tell(hud); if ((extras & 4) != 0) Warn(hud);
                        if ((extras & 8) != 0) { hud.Coach = new(TestWorld.Content, []); hud.Coach.Update(session, map); }
                        if (map && drawer == Drawer.None) view.ShowTrip(true);
                        void Draw() { if (map) view.DrawUi(session, hud, 1.0 / 60); hud.Draw(session, map, .5); }
                        Frame(Draw); Frame(Draw); Frame(Draw); looked++;
                        foreach (string o in Overlaps(room))
                        {
                            string kind = Regex.Replace(o.Split(" by ")[0], "toast: .*?(?= and |$)", "toast"); string with = much + " " + string.Join("+", new[] { "speech", "messages", "warnings", "lesson", map ? "burn editor" : "event" }.Where((_, i) => (extras >> i & 1) != 0));
                            wrong.TryAdd(kind, $"{o}: {name}{(map ? ", map" : "")}, {drawer}, {with}");
                        }
                    }
        foreach (string w in wrong.Values) output.WriteLine(w); output.WriteLine($"{looked} pictures"); Assert.Empty(wrong.Values);
    }

    /// <summary>The page after a failure has every way on it can have, the longest words, and a way on that failed as well.</summary>
    [Theory, MemberData(nameof(Windows))]
    public void ThePageAfterAFailureFitsTheWindow(int width, int height, float preference)
    {
        var room = Open(width, height, preference); var kept = new Kept(false, "The disk is full. Nothing could be written to /home/player/.local/share/SpaceProgram/careers");
        string[] names = ["Go on from the last save", "Back to the launch", "Back to the space centre, before the launch", "Title screen", "Quit"];
        var page = new TroubleScreen(Services(), new("you were flying", null, kept, false, false), [.. names.Select(n => new WayOn(n, "Today, 17:30 · Kestrel 4 is flying", () => null))],
            _ => "The save could not be read, because it was written by a newer version of the game.");
        try
        {
            Kit.Seen = []; for (int i = 0; i < 3; i++) Frame(() => page.DrawUi(1.0 / 60));
            foreach (string name in names) { var (min, size) = Kit.Seen[name]; Assert.True(min.X >= 0 && min.Y >= 0 && min.X + size.X <= room.X && min.Y + size.Y + 80 <= room.Y, $"{name} at {min} in {room}"); }
        }
        finally { Kit.Seen = null; }
    }

    /// <summary>With everybody talking at once there is one short line and one longer text, clear of the craft and of the way it flies.</summary>
    [Theory, MemberData(nameof(Windows))]
    public void OneLineAndOneTextAreTheMostThereEverIs(int width, int height, float preference)
    {
        var room = Open(width, height, preference); var middle = room / 2;
        foreach (var (name, session) in Flights())
            foreach (var drawer in new[] { Drawer.None, Drawer.Parts })
            {
                var hud = new FlightHud(Services()) { Coach = new(TestWorld.Content, []) }; hud.Coach.Update(session, false); if (drawer != Drawer.None) hud.ToggleDrawer(drawer); Clutter(hud); hud.Say(new("Theo Lind", "And I would like it noted that I said so.")); int lines = 0, texts = 0;
                for (int i = 0; i < 60 * 30; i++)
                {
                    Frame(() => hud.Draw(session, false, 1.0 / 60)); var line = Kit.Laid!.Where(l => l.Name.StartsWith("toast", StringComparison.Ordinal)).ToArray(); var text = Kit.Laid!.Where(l => l.Name is "comms" or "hint").ToArray();
                    Assert.True(line.Length <= 1 && text.Length <= 1, $"{line.Length} lines and {text.Length} texts, {name}"); lines += line.Length; texts += text.Length;
                    // The craft in the middle and the sky it flies into.
                    foreach (var (what, min, max) in line.Concat(text).Concat(Kit.Laid!.Where(l => l.Name == "lamp"))) Assert.False(max.X > middle.X - 90 && min.X < middle.X + 90 && max.Y > 130 && min.Y < middle.Y + 90, $"{what} lies across the craft: {name}, {drawer}, {min} to {max} of {room}");
                }
                Assert.True(lines > 600 && texts > 1000, $"{name}: {lines} {texts}");
            }
    }

    /// <summary>What had to wait too long, or was over before anybody looked, can still be read.</summary>
    [Fact]
    public void WhateverIsSaidIsInTheLog()
    {
        Open(1600, 900, 1); var session = TestWorld.Flight(LaunchKind.Orbit); var hud = new FlightHud(Services()); hud.Meet(session); hud.Say(new("Ines Okafor", Speech)); foreach (string text in News) hud.Notify(text, urgency: Urgency.News);
        hud.Notify("Target a craft first"); var log = hud.Record(session).Select(l => l.Text).ToArray(); foreach (string text in News) Assert.Contains(text, log); Assert.Contains(log, l => l.StartsWith("Ines Okafor: That is as close", StringComparison.Ordinal)); Assert.DoesNotContain("Target a craft first", log);
    }

    /// <summary>A lesson waits for whoever is talking, comes in the pause after it, and goes when the pilot does what it says.</summary>
    [Fact]
    public void ALessonWaitsForQuietAndGoesWhenItIsLearnt()
    {
        Open(1600, 900, 1); var session = TestWorld.Flight(); var learned = new List<string>(); var hud = new FlightHud(Services()) { Coach = new(TestWorld.Content, learned) }; hud.Say(new("Ines Okafor", "Good morning, Pathfinder.", Seconds: 3));
        void Fly(double seconds) { for (int i = 0; i < seconds * 60; i++) { hud.Coach.Update(session, false); Frame(() => hud.Draw(session, false, 1.0 / 60)); } }
        Fly(2.5); Assert.Null(hud.Lesson); Fly(1.5); Assert.Equal("throttle", hud.Lesson?.Id); session.Controls.Throttle = 1; session.Tick(); Fly(.1); Assert.Contains("throttle", learned); Assert.NotEqual("throttle", hud.Lesson?.Id);
    }
}
