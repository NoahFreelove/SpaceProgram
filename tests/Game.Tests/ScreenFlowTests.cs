using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Engine.Core;
using Engine.Sim;
using Game.Client;
using Game.Client.Audio;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Ui;
using Game.Client.Visuals;
using Game.Core.Flight;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Real screens in the odd orders people go through them.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class ScreenFlowTests(ITestOutputHelper output)
{
    /// <summary>Lifts off and flies for some seconds.</summary>
    private static void FlyFor(FlightSession session, double seconds)
    {
        session.Controls.Throttle = 1; session.Stage(); for (int i = 0; i < seconds / FlightSession.TickSeconds; i++) session.Tick(); Assert.True(session.MissionSeconds > 0);
    }

    [Fact]
    public void GoingBackToTheLaunchSaysSo()
    {
        using var probe = new ScreenProbe(); using var screen = new FlightScreen(probe.Services, TestWorld.Flight()); FlyFor(screen.Session, 3); screen.Hud.Notify("From the flight before", seconds: 60);
        probe.Frame(screen, 30); Assert.Contains("From the flight before", probe.Toasts);
        screen.Revert(); probe.Frame(screen, 30); output.WriteLine(string.Join(" | ", probe.Toasts)); Assert.Equal(["Back on the pad"], probe.Toasts);
    }

    /// <summary>The first hint in orbit names these two keys, and they never got past 2x: every press began by stopping the clock's hurry altogether.</summary>
    [Fact]
    public void TheKeysForFasterAndSlowerTimeGoOneStepAtATime()
    {
        using var probe = new ScreenProbe(); using var screen = new FlightScreen(probe.Services, TestWorld.Flight()); var session = screen.Session; var steps = FlightSession.WarpSteps;
        foreach (long step in steps.Skip(1)) { screen.KeyDown(Silk.NET.Input.Key.Period); Assert.Equal(step, session.RequestedWarp); }
        foreach (long step in steps.Reverse().Skip(1).Take(3)) { screen.KeyDown(Silk.NET.Input.Key.Comma); Assert.Equal(step, session.RequestedWarp); }
        // A warp on its way to a moment is over with either of them.
        Assert.True(session.WarpTo(session.Clock.CurrentSeconds + 9000)); screen.KeyDown(Silk.NET.Input.Key.Comma); Assert.Null(session.WarpTarget); Assert.Equal(1, session.RequestedWarp);
        screen.KeyDown(Silk.NET.Input.Key.Period); screen.KeyDown(Silk.NET.Input.Key.Period); screen.KeyDown(Silk.NET.Input.Key.Slash); Assert.Equal(1, session.RequestedWarp);
    }

    [Fact]
    public void LightingAnEngineWithTheThrottleShutSaysWhatIsMissing()
    {
        // The lesson says the same with more words, once nobody is talking.
        using var probe = new ScreenProbe(settings: new() { ShowHints = false }); var craft = probe.Services.Parts.Build(TestWorld.Content.Get<Game.Craft.CraftDesign>("crafts", "shuttlecock"));
        using var screen = new FlightScreen(probe.Services, new FlightSession(TestWorld.Content, TestWorld.World, craft, LaunchKind.Pad)); probe.Step(screen, 5);
        Assert.True(probe.Click(screen, "Ignition")); probe.Step(screen, 20); Assert.Contains(probe.Toasts, t => t.Contains("throttle")); probe.Click(screen, "Open parachutes"); probe.Step(screen, 5); Assert.True(screen.Session.Parachutes is { Packed: > 0, Open: 0 });
    }

    /// <summary>A flight that begins in orbit has nothing lit. The burn came, the throttle was open, the craft pointed anywhere, and nothing on the screen said what was missing.</summary>
    [Fact]
    public void ABurnThatIsDueSaysWhatIsMissing()
    {
        using var probe = new ScreenProbe(settings: new() { ShowHints = false }); var craft = probe.Services.Parts.Build(TestWorld.Content.Get<Game.Craft.CraftDesign>("crafts", "lunar-ferry"));
        using var screen = new FlightScreen(probe.Services, new FlightSession(TestWorld.Content, TestWorld.World, craft, LaunchKind.Orbit)); var session = screen.Session; probe.Step(screen, 3);
        Assert.True(session.EnginesCold); Assert.DoesNotContain("Ignition", Kit.Seen!.Keys); session.Plan.Add(new(session.Clock.TickCount + 50 * 600, new(80, 0, 0))); session.Tick(); probe.Step(screen, 3);
        // Wherever a burn is offered, going there turns the craft towards it.
        Assert.True(probe.Click(screen, "Warp")); Assert.Equal(SasMode.Maneuver, session.Controls.Sas); Assert.NotNull(session.WarpTarget); for (int i = 0; i < 4000 && session.WarpTarget is not null; i++) session.Tick();
        Assert.InRange(session.Maneuver!.TimeToIgnition, FlightSession.BeforeBurn - 1, FlightSession.BeforeBurn + 1); probe.Step(screen, 30); Assert.Contains("Ignition", Kit.Seen!.Keys); Assert.DoesNotContain("Point at the burn", Kit.Seen.Keys);
        session.Controls.Sas = SasMode.Hold; probe.Step(screen, 30); Assert.True(probe.Click(screen, "Point at the burn")); Assert.Equal(SasMode.Maneuver, session.Controls.Sas);
        screen.KeyDown(Silk.NET.Input.Key.Z); session.Tick(); probe.Step(screen, 60); Assert.Contains(probe.Toasts, t => t.Contains("to light the next one")); Assert.True(probe.Click(screen, "Ignition")); for (int i = 0; i < 100; i++) session.Tick(); Assert.False(session.EnginesCold); Assert.True(session.Telemetry.ThrustNewtons > 0);
    }

    /// <summary>"Revert to hangar" promised the craft as it was before launch, and brought whatever had been built last.</summary>
    [Fact]
    public void TheHangarIsNotPromisedForAFlightThatDidNotStartThere()
    {
        using var probe = new ScreenProbe(); int back = 0; using var screen = new FlightScreen(probe.Services, TestWorld.Flight()) { ReturnToHangar = () => back++ };
        IReadOnlyList<string> Paused() { screen.Overlays.Clear(); screen.Overlays.Push(new PauseMenu(screen)); probe.Frame(screen, 3); return probe.Said; }
        FlyFor(screen.Session, 1); Assert.Contains("Revert to hangar", Paused()); screen.Overlays.Clear(); screen.QuickSave(); screen.QuickLoad(); Assert.Contains("Revert to hangar", Paused());
        var other = DockingFlightTests.Meet("top", 40, 0); GameFlow.Saves.Write(other, "Quicksave", SaveStore.QuickSave); screen.Overlays.Clear(); screen.QuickLoad(); Assert.Equal(other.Active.VesselName, screen.Session.Active.VesselName);
        Assert.DoesNotContain("Revert to hangar", Paused()); Assert.Contains("Back to the hangar", probe.Said); Assert.True(probe.Click(screen, "Back to the hangar")); probe.Frame(screen, 3);
        output.WriteLine(string.Join(" | ", probe.Said)); Assert.DoesNotContain(probe.Said, t => t.Contains("before launch")); Assert.Contains(probe.Said, t => t.Contains("built last")); Assert.True(probe.Click(screen, "Go back")); Assert.Equal(1, back);
    }

    /// <summary>"Impact on Terra", said a sign with a light at the edge of the screen for minutes, and a click on it did nothing.</summary>
    [Fact]
    public void TheSignOfAnEventIsTheWayToIt()
    {
        using var probe = new ScreenProbe(settings: new() { ShowHints = false }); using var screen = new FlightScreen(probe.Services, TestWorld.Flight()); var session = screen.Session; session.AddEvents("first-light"); probe.Step(screen, 3);
        session.RequestedWarp = 1000; for (int i = 0; i < 100000 && EventCamera.Suggest(session) is not { Live: true }; i++) session.Tick(); session.RequestedWarp = 1; Assert.True(EventCamera.Suggest(session)?.Live);
        for (int i = 0; i < 40 && !Kit.Seen!.ContainsKey("offered"); i++) probe.Step(screen, 30);
        Assert.False(screen.Watch.Active); Assert.True(probe.Click(screen, "offered")); Assert.True(screen.Watch.Active);
    }

    /// <summary>The rocket on the pad had "Landed on Terra", and whoever saved and left was warned that he would lose what he had just saved.</summary>
    [Fact]
    public void WhoHasJustSavedMayLeave()
    {
        using var probe = new ScreenProbe(); using var screen = new FlightScreen(probe.Services, TestWorld.Flight()); for (int i = 0; i < 200; i++) screen.Session.Tick(); Assert.Equal("On the launch pad", SaveStore.SituationOf(screen.Session));
        void Quit() { screen.Overlays.Clear(); screen.Overlays.Push(new PauseMenu(screen)); probe.Frame(screen, 3); Assert.True(probe.Click(screen, "Quit to title")); }
        Quit(); Assert.Null(probe.Next()); Assert.IsType<ConfirmOverlay>(screen.Overlays.Top);
        screen.QuickSave(); Quit(); using var title = probe.Next(); Assert.IsType<MainMenuScreen>(title);
    }

    /// <summary>Loudness of the next stretch of sound.</summary>
    private static double Loud(GameAudio audio, double seconds)
    {
        var left = new float[960]; var right = new float[960]; double sum = 0; int n = 0;
        for (double t = 0; t < seconds; t += .02) { audio.Update(.02); audio.Render(left, right); foreach (float s in left) sum += s * s; n += left.Length; }
        return Math.Sqrt(sum / n);
    }

    [Theory, InlineData("the flight"), InlineData("a click"), InlineData("a loaded save")]
    public void TheRadioStopsWith(string end)
    {
        var audio = new GameAudio(TestWorld.Content, new(), silent: true); audio.BeginOffline(); audio.SetMood(null); using var probe = new ScreenProbe(audio: audio);
        var screen = new FlightScreen(probe.Services, TestWorld.Flight()); screen.Hud.Say(new("Ines Okafor", "Pathfinder, you are go for launch. Please bring it back this time.", Character: "okafor"));
        probe.Frame(screen, 3); double talking = Loud(audio, .6); Assert.True(talking > 1e-3);
        if (end == "a click") Assert.True(probe.Click(screen, "skip")); else if (end == "a loaded save") screen.Resume(TestWorld.Flight()); else screen.Dispose();
        Loud(audio, .5); double after = Loud(audio, 1); output.WriteLine($"{talking:G3}, then {after:G3}"); Assert.True(after < talking * 1e-2);
    }

    /// <summary>Every slider pulled what it was shown to its nearest step, so a volume of 33% written by hand or by an older version was 35% once somebody had looked at it.</summary>
    [Fact]
    public void LookingAtTheSettingsChangesNoneOfThem()
    {
        var settings = new GameSettings(); var numbers = typeof(GameSettings).GetProperties().Where(p => p.PropertyType == typeof(float) && p.Name != nameof(GameSettings.UiScale)).ToArray();
        Assert.True(numbers.Length > 9); foreach (var p in numbers) p.SetValue(settings, (float)p.GetValue(settings)! * .87f + .013f); string before = JsonSerializer.Serialize(settings);
        using var probe = new ScreenProbe(settings: settings); var stack = new OverlayStack(probe.Services); var page = new SettingsOverlay(probe.Services); stack.Push(page);
        foreach (var which in Enum.GetValues<SettingsOverlay.Page>()) { page.Current = which; for (int i = 0; i < 5; i++) probe.Frame(() => stack.Draw(1 / 60.0)); Assert.Equal(before, JsonSerializer.Serialize(settings)); }
        // Somebody who moves one still lands on a step.
        page.Current = SettingsOverlay.Page.Sound; probe.Frame(() => stack.Draw(1 / 60.0)); var slider = Kit.Seen!["Music"]; var io = ImGuiNET.ImGui.GetIO(); io.AddMousePosEvent(slider.Min.X + slider.Size.X * .42f, slider.Min.Y + slider.Size.Y / 2);
        for (int i = 0; i < 2; i++) probe.Frame(() => stack.Draw(1 / 60.0)); io.AddMouseWheelEvent(0, 1); for (int i = 0; i < 3; i++) probe.Frame(() => stack.Draw(1 / 60.0));
        Assert.Equal(.5f, settings.MusicVolume, 1e-5f);
    }

    /// <summary>The title menu offered to go on with a flight that had just been deleted.</summary>
    [Fact]
    public void TheTitleMenuKnowsWhatHasBeenDeleted()
    {
        string folder = Directory.CreateTempSubdirectory("spaceprogram-menu-").FullName;
        try
        {
            var saves = new SaveStore(Path.Combine(folder, "saves")); saves.Write(TestWorld.Flight(), "Older"); System.Threading.Thread.Sleep(20); saves.Write(TestWorld.Flight(LaunchKind.Orbit), "Newer");
            using var probe = new ScreenProbe(); using var menu = new MainMenuScreen(probe.Services, saves, new(Path.Combine(folder, "careers"))); probe.Frame(menu, 2); Assert.Contains(probe.Said, t => t.StartsWith("Newer", StringComparison.Ordinal));
            menu.Overlays.Push(new SavesOverlay(saves)); probe.Frame(menu, 2); saves.Delete(saves.Find("newer")!); menu.Overlays.Pop(); probe.Frame(menu, 40); output.WriteLine(string.Join(" | ", probe.Said));
            Assert.Contains(probe.Said, t => t.StartsWith("Older", StringComparison.Ordinal)); Assert.DoesNotContain(probe.Said, t => t.StartsWith("Newer", StringComparison.Ordinal));
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void Wreck(FlightSession flight) { typeof(FlightCraft).GetProperty(nameof(FlightCraft.Condition))!.SetValue(flight.Active, HullCondition.Destroyed); flight.Tick(); }
    private static void Watch(FlightScreen screen, double seconds) { for (int i = 0; i < seconds * 60; i++) screen.Update(1 / 60.0); }

    /// <summary>The summary came up by itself once in a flight and never again, whatever happened to the craft flown after that.</summary>
    [Fact]
    public void EveryCraftThatIsLostIsSummedUp()
    {
        using var probe = new ScreenProbe(); var flight = DockingFlightTests.Meet("top", 40, 0); using var screen = new FlightScreen(probe.Services, flight); Watch(screen, 5); Assert.False(screen.Overlays.Any);
        string first = flight.Active.VesselName; Wreck(flight); Watch(screen, 5); Assert.IsType<FlightSummaryOverlay>(screen.Overlays.Top);
        screen.Overlays.Pop(); Assert.NotEqual(first, flight.Active.VesselName); flight.Tick(); Watch(screen, 5); Assert.False(screen.Overlays.Any);
        Wreck(flight); Watch(screen, 5); Assert.IsType<FlightSummaryOverlay>(screen.Overlays.Top);
        // Whoever goes on watching a wreck has seen it.
        screen.Overlays.Pop(); Watch(screen, 10); Assert.False(screen.Overlays.Any);
    }

    /// <summary>Loading the quicksave of one craft while flying another offered to go back to the launch of the wrong one.</summary>
    [Fact]
    public void ALoadedFlightDoesNotGoBackToTheLaunchOfAnother()
    {
        using var probe = new ScreenProbe(); FlightSession Named(string name) => new(TestWorld.Content, TestWorld.World, TestWorld.Launcher(), LaunchKind.Pad, name);
        using (var alpha = new FlightScreen(probe.Services, Named("Alpha")))
        {
            FlyFor(alpha.Session, 3); alpha.QuickSave(); FlyFor(alpha.Session, 1); alpha.QuickLoad(); Assert.Equal("Alpha", alpha.Session.Active.VesselName); Assert.True(alpha.CanRevert);
            alpha.Revert(); alpha.QuickLoad(); Assert.True(alpha.CanRevert); alpha.Revert(); Assert.Equal(("Alpha", 0), (alpha.Session.Active.VesselName, alpha.Session.MissionSeconds));
        }
        using var beta = new FlightScreen(probe.Services, Named("Beta")); FlyFor(beta.Session, 3); Assert.True(beta.CanRevert); beta.QuickLoad(); Assert.Equal("Alpha", beta.Session.Active.VesselName); Assert.False(beta.CanRevert);
    }

    /// <summary>In the sandbox there is no space centre to go to, and leaving in the middle of a flight throws it away.</summary>
    [Fact]
    public void TheWayOutOfTheSandboxIsCalledWhatItIs()
    {
        using var probe = new ScreenProbe(); bool left = false; var flight = TestWorld.Flight(LaunchKind.Orbit); flight.Tick(); using var screen = new FlightScreen(probe.Services, flight) { ReturnToCentre = _ => left = true, ReturnToHangar = () => { } };
        screen.ShowSummary(); probe.Frame(screen, 20); output.WriteLine(string.Join(" | ", probe.Said)); Assert.DoesNotContain("Space centre", probe.Said); Assert.True(probe.Click(screen, "Hangar")); Assert.False(left); Assert.IsType<ConfirmOverlay>(screen.Overlays.Top);
        Assert.True(probe.Click(screen, "Leave")); Assert.True(left);
        using var loaded = new FlightScreen(probe.Services, TestWorld.Flight(LaunchKind.Orbit)); loaded.Session.Tick(); loaded.ShowSummary(); probe.Frame(loaded, 20); Assert.Contains("Title screen", probe.Said);
        loaded.Overlays.Clear(); Wreck(loaded.Session); loaded.ShowSummary(); probe.Frame(loaded, 20); Assert.True(probe.Click(loaded, "Title screen")); Assert.False(loaded.Overlays.Any); using var next = Assert.IsType<MainMenuScreen>(probe.Next());
    }

    /// <summary>The Treasury's line grows with the acts, and so must the warning about it.</summary>
    [Fact]
    public void TheAccountTurnsAmberWhenHelpCanBeHad()
    {
        string folder = Directory.CreateTempSubdirectory("spaceprogram-office-").FullName;
        try
        {
            var career = Career.Begin(TestWorld.Content, new CareerStore(folder), "Meridian", 5); var c = career.Campaign; foreach (string seen in new[] { "opening", "act-1", "act-2", "act-3" }) career.MarkSeen(seen);
            career.Waiting.Clear(); using var probe = new ScreenProbe(); using var screen = new SpaceCentreScreen(probe.Services, career); screen.Open(Game.Client.Screens.Centre.Place.Office);
            foreach (var (act, funds) in new[] { (1, 4000.0), (1, 9000.0), (3, 9000.0), (3, 16000.0) })
            {
                c.State.Act = act; c.State.Funds = funds; probe.Frame(screen, 60); Assert.Contains(career.Money(funds), probe.Said);
                Assert.Equal((act, funds, c.CanRequestRelief), (act, funds, probe.Shows(Theme.Warning)));
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void MoneyThatIsMissingHasTheSameSignEverywhere()
    {
        string folder = Directory.CreateTempSubdirectory("spaceprogram-office-").FullName;
        try { var career = Career.Begin(TestWorld.Content, new CareerStore(folder), "Meridian", 5); Assert.Equal(("−472 cr", "0 cr", "1,200 cr"), (career.Money(-472), career.Money(0), career.Money(1200))); }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>A mod that leaves a goal's text empty gets the game's own words for it, not a crash in the first seconds of the flight.</summary>
    [Fact]
    public void AGoalWithAnEmptyTextIsDescribedInFlight()
    {
        string folder = Directory.CreateTempSubdirectory("spaceprogram-empty-").FullName;
        try
        {
            var content = CampaignWorld.With(("missions/test.json", """
                { "id": "quiet", "title": "Quiet", "giver": "okafor", "briefing": [ "x" ], "objectives": [ { "type": "reach", "body": "Luna", "text": " " } ],
                  "bonus": [ { "objective": { "type": "reach", "body": "Rust", "text": "" }, "reward": { "funds": 1 } } ] }
                """));
            var career = Career.Begin(content, new CareerStore(folder), "Meridian", 5); var c = career.Campaign; c.State.Funds = 1e6; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
            c.Accept("quiet"); career.Waiting.Clear(); using var probe = new ScreenProbe(content); Assert.Null(career.Launch(new(CampaignWorld.Stock("perch"), "Test", [])));
            foreach (string id in c.State.Active.Keys.Where(id => id != "quiet").ToArray()) c.State.Active.Remove(id);
            using var screen = CareerFlow.FlightScreenFor(probe.Services, career); probe.Frame(screen, 10); output.WriteLine(string.Join("\n", screen.Hud.Objectives.Select(o => o.Text)));
            Assert.Equal(2, screen.Hud.Objectives.Count); Assert.All(screen.Hud.Objectives, o => Assert.Matches("(Luna|Rust)", o.Text));
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>Texts name an action in braces, and whoever shows one has to put the player's own key there.</summary>
    [Fact]
    public void NoPaperOnTheNoticeBoardShowsBraces()
    {
        string folder = Directory.CreateTempSubdirectory("spaceprogram-board-").FullName;
        try
        {
            var career = Career.Begin(TestWorld.Content, new CareerStore(folder), "Meridian", 5); var c = career.Campaign; c.State.Act = 4; foreach (string seen in new[] { "opening", "act-1", "act-2", "act-3", "act-4" }) career.MarkSeen(seen);
            career.Waiting.Clear(); using var probe = new ScreenProbe(); int looked = 0;
            foreach (var mission in c.Content.Missions.Values.Where(m => m.Briefing.Any(b => b.Contains('{'))))
            {
                c.State.Active.Clear(); c.State.Active[mission.Id] = new(mission.Id, 0, null); c.Changed(); using var screen = new SpaceCentreScreen(probe.Services, career); screen.Open(Game.Client.Screens.Centre.Place.Missions); probe.Frame(screen, 60);
                Assert.True(probe.Click(screen, "tab1")); probe.Frame(screen, 5); Assert.Contains(mission.Title, probe.Said); looked++;
                Assert.DoesNotContain(probe.Said, t => t.Contains('{'));
            }
            Assert.True(looked > 2);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>With "Louder Than the Band" taken on, the hangar still had the Shuttlecock on the table: the one craft its engineer says is too fat for it.</summary>
    [Fact]
    public void TheHangarPutsTheRocketForTheJobOnTheTable()
    {
        string folder = Directory.CreateTempSubdirectory("spaceprogram-job-").FullName;
        try
        {
            var career = Career.Begin(TestWorld.Content, new CareerStore(folder), "Meridian", 5); var c = career.Campaign; foreach (string seen in new[] { "opening", "act-1" }) career.MarkSeen(seen);
            career.Waiting.Clear(); using var probe = new ScreenProbe(); var stock = Game.Core.Vehicles.PartCatalog.StockCrafts(TestWorld.Content); career.Journal.LastCraft = stock.First(d => d.Name == "Shuttlecock");
            c.State.Completed["first-hop"] = new(0, "First Hop", new(), 0, 1); c.State.Active.Clear(); c.Changed(); Assert.Equal("Shuttlecock", Chosen());
            c.State.Active["sound-barrier"] = new("sound-barrier", 0, null); c.Changed(); Assert.Equal("Firefly", Chosen());
            string? Chosen() { using var screen = new SpaceCentreScreen(probe.Services, career); screen.Open(Game.Client.Screens.Centre.Place.Hangar); probe.Frame(screen, 40); return screen.RoomOf<Game.Client.Screens.Centre.DrawingOffice>()!.Chosen; }
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>"Until morning", pressed on the first morning, let a day go by and the calendar still said day 1.</summary>
    [Fact]
    public void AfterTheNightItIsAnotherDay()
    {
        string folder = Directory.CreateTempSubdirectory("spaceprogram-day-").FullName;
        try
        {
            var career = Career.Begin(TestWorld.Content, new CareerStore(folder), "Meridian", 5); foreach (string seen in new[] { "opening", "act-1" }) career.MarkSeen(seen);
            career.Waiting.Clear(); using var probe = new ScreenProbe(); using var screen = new SpaceCentreScreen(probe.Services, career); double now = career.State.TimeSeconds;
            for (int i = 0; i < 30; i++)
            {
                double next = screen.Scene.NextMorning(now, career.Calendar.DaySeconds); Assert.InRange(next - now, 0, career.Calendar.DaySeconds * 1.3); Assert.True(i < 2 || next - now < career.Calendar.DaySeconds * 1.1);
                Assert.NotEqual(career.Day(now), career.Day(next)); Assert.Contains(screen.Scene.HourAt(next + 60), new[] { "dawn", "morning" }); now = next;
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>Whoever opened the map for the first time saw a planet, and on two days of three his own craft was behind it.</summary>
    [Fact]
    public void TheFirstLookAtTheMapShowsWhereTheCraftIs()
    {
        using var probe = new ScreenProbe(capture: true);
        for (int i = 0; i < 8; i++)
        {
            using var screen = new FlightScreen(probe.Services, TestWorld.Flight(LaunchKind.Orbit)); var session = screen.Session; session.RequestedWarp = 100; double until = session.Clock.CurrentSeconds + i * 240; while (session.Clock.CurrentSeconds < until) session.Tick();
            probe.Frame(screen); screen.ToggleMap(); screen.Map.Frame(session); double now = session.Clock.CurrentSeconds; Engine.Core.Vec3d center = session.Vessel.Parent.AbsolutePosition(now), craft = session.Vessel.AbsolutePosition(now) - center, eye = screen.Map.Camera.State.WorldPosition - center;
            var way = (craft - eye).Normalized(); double along = -Engine.Core.Vec3d.Dot(eye, way), miss = (eye + way * along).Length; Assert.True(along > (craft - eye).Length || miss > session.Vessel.Parent.Radius, $"Behind the planet after {i * 4} minutes.");
        }
    }
}
