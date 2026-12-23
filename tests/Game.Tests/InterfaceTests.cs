using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Engine.Core;
using Game.Client;
using Game.Client.Capture;
using Game.Client.Flight;
using Game.Client.Ui;
using Game.Core.Content;
using Game.Core.Flight;
using Silk.NET.Input;
using Xunit;

namespace Game.Tests;

public class InterfaceTests
{
    // Local frame: X east, Y up, Z south.
    private static NavballFrame Ball(double heading, double pitch, double roll)
    {
        double h = heading * Math.PI / 180, p = pitch * Math.PI / 180; Vec3d north = -Vec3d.UnitZ, nose = (north * Math.Cos(h) + Vec3d.UnitX * Math.Sin(h)) * Math.Cos(p) + Vec3d.UnitY * Math.Sin(p), right = Vec3d.UnitX * Math.Cos(h) - north * Math.Sin(h);
        var level = QuatD.FromToRotation(Vec3d.UnitY, nose); Vec3d x = level.Rotate(Vec3d.UnitX); double twist = Math.Atan2(Vec3d.Dot(Vec3d.Cross(x, right), nose), Vec3d.Dot(x, right)) + roll * Math.PI / 180;
        return NavballFrame.From((QuatD.FromAxisAngle(nose, twist) * level).Normalized(), Vec3d.UnitX, north, Vec3d.UnitY);
    }

    [Fact]
    public void NavballShowsWhatThePilotFaces()
    {
        var level = Ball(90, 0, 0); var (offset, depth) = level.Project(Vec3d.UnitX); Assert.True(offset.Length() < 1e-6f); Assert.Equal(1, depth, 5);
        Assert.True(level.Project(Vec3d.UnitY).Offset.Y < -.99f); Assert.True(level.Project(Vec3d.UnitZ).Offset.X > .99f); Assert.True(level.Project(-Vec3d.UnitX).Depth < -.99f); Assert.Equal(0, level.RollDegrees, 6);
        // Nose up: the horizon sinks on the ball. Right bank: it tilts up on the right.
        Assert.True(Ball(90, 30, 0).Project(Vec3d.UnitX).Offset.Y > .4f); Assert.Equal(40, Math.Abs(Ball(200, 10, 40).RollDegrees), 4); Assert.True(Ball(90, 0, 40).Project(Vec3d.UnitZ).Offset.Y < 0);
        foreach (var (h, p) in new[] { (12.0, 34.0), (250.0, -70.0), (359.0, 89.0) }) Assert.True(Ball(h, p, 77).Project(Ball(0, 0, 0).Direction(h, p)).Depth > .99999f);
    }

    [Theory, InlineData(0, "0.0 m"), InlineData(-54.26, "−54.3 m"), InlineData(4321, "4,321 m"), InlineData(61488, "61.5 km"), InlineData(-498600, "−498.6 km"), InlineData(11400000, "11,400 km"), InlineData(1.496e11, "149.6 Gm"), InlineData(double.PositiveInfinity, "—")]
    public void DistancesReadNaturally(double metres, string text) => Assert.Equal(text, Format.Distance(metres));

    [Fact]
    public void AltimeterKeepsMetresToAHundredKilometres() { Assert.Equal(("61,488", "m"), Format.Split(61488)); Assert.Equal(("100.0", "km"), Format.Split(100000)); Assert.Equal("+12.0", Format.SignedSpeed(12)); Assert.Equal("0.0", Format.SignedSpeed(-.01)); Assert.Equal("100k×", Format.Warp(100000)); }

    [Theory, InlineData(1600, 900, 1), InlineData(1280, 720, 1.05), InlineData(1440, 810, 1.025), InlineData(2560, 1080, 1.15), InlineData(3840, 2160, 2)]
    public void InterfaceGrowsMoreSlowlyThanTheWindow(int width, int height, float scale) => Assert.Equal(scale, UiHost.AutomaticScale(new Vector2(width, height)), 2);

    [Fact]
    public void LargeTextNeverPushesPanelsIntoEachOther()
    {
        foreach (var window in new Vector2[] { new(1024, 768), new(1280, 720), new(1600, 900), new(1920, 1200), new(3440, 1440), new(3840, 2160) })
            foreach (float preference in new[] { .8f, 1, 1.5f }) { var room = window / UiHost.FittedScale(window, preference); Assert.True(room.X >= UiHost.MinimumSize.X - .01f && room.Y >= UiHost.MinimumSize.Y - .01f, $"{window} at {preference}: {room}"); }
        Assert.True(UiHost.FittedScale(new(1280, 800), 1) > 1.03f); Assert.Equal(1, UiHost.FittedScale(new(1600, 900), 1), 3); Assert.True(UiHost.FittedScale(new(1600, 900), 1.5f) > 1.25f);
    }

    [Fact]
    public void EveryActionHasOneDefaultKeyAndNoDefaultsClash()
    {
        Assert.Equal(Enum.GetValues<GameAction>().Order(), KeyMap.Actions.Select(a => a.Action).Order()); var map = new KeyMap(new()); Assert.False(map.HasConflicts);
        Assert.Equal((Key.W, Key.Space, Key.T, Key.M, Key.F5, Key.F9), (map[GameAction.PitchDown], map[GameAction.Stage], map[GameAction.ToggleSas], map[GameAction.ToggleMap], map[GameAction.QuickSave], map[GameAction.QuickLoad]));
    }

    /// <summary>Full screen and help work in the hangar as well, so a key they share with something there does only one of the two.</summary>
    [Fact]
    public void AKeyThatWorksEverywhereIsMissedInTheHangar()
    {
        foreach (var (hangar, key, everywhere) in new[] { (GameAction.HangarSymmetry, Key.F11, GameAction.Fullscreen), (GameAction.HangarUndo, Key.F11, GameAction.Fullscreen), (GameAction.HangarFrame, Key.F1, GameAction.Help) })
        {
            var map = new KeyMap(new GameSettings()); Assert.False(map.HasConflicts); map.Bind(hangar, key);
            Assert.True(map.HasConflicts); Assert.Equal([everywhere], map.ConflictsWith(hangar).Select(a => a.Action)); Assert.Equal([hangar], map.ConflictsWith(everywhere).Select(a => a.Action));
            map.Bind(hangar, Key.W); Assert.DoesNotContain(map.ConflictsWith(hangar), a => !a.Hangar);
        }
    }

    [Fact]
    public void RebindingReportsConflictsAndSurvivesARestart()
    {
        var settings = new GameSettings(); var map = new KeyMap(settings); map.Bind(GameAction.Stage, Key.M); Assert.True(map.HasConflicts); Assert.Equal(GameAction.ToggleMap, Assert.Single(map.ConflictsWith(GameAction.Stage)).Action); Assert.Equal("M", settings.Bindings["Stage"]);
        map.Bind(GameAction.ToggleMap, Key.Space); Assert.False(map.HasConflicts); map = new KeyMap(settings); Assert.Equal(GameAction.Stage, map.ActionFor(Key.M)); Assert.Equal("press Space now", map.Expand("press {ToggleMap} now"));
        map.Bind(GameAction.Stage, Key.Escape); Assert.Equal(Key.M, map[GameAction.Stage]); map.Bind(GameAction.Stage, Key.Space); map.Bind(GameAction.ToggleMap, Key.M); Assert.Empty(settings.Bindings);
        settings.Bindings["Stage"] = "NotAKey"; Assert.Equal(Key.Space, new KeyMap(settings)[GameAction.Stage]);
    }

    [Fact]
    public void HintsNameRealActions()
    {
        foreach (var hint in TestWorld.Content.All<CoachHint>("hints")) foreach (Match token in Regex.Matches(hint.Text, @"\{(\w+)\}")) Assert.True(Enum.TryParse<GameAction>(token.Groups[1].Value, out _) || KeyMap.Gestures.ContainsKey(token.Groups[1].Value), $"{hint.Id}: {token.Value}");
    }

    [Fact]
    public void CoachTeachesByDoing()
    {
        var learned = new List<string>(); var saved = new List<string>(); var flight = TestWorld.Flight(); var coach = new FlightCoach(TestWorld.Content, learned); coach.Learned += saved.Add; coach.Update(flight, false); Assert.Equal("throttle", coach.Current?.Id);
        flight.Controls.Throttle = 1; flight.Tick(); coach.Update(flight, false); Assert.Contains("throttle", learned); Assert.Equal(learned, saved); Assert.NotEqual("throttle", coach.Current?.Id);
        for (int i = 0; i < 1500 && coach.Current is null; i++) { flight.Tick(); coach.Update(flight, false); }
        Assert.Equal("turn-east", coach.Current?.Id); coach.Enabled = false; coach.Update(flight, false); Assert.Null(coach.Current); coach.Enabled = true; coach.Update(flight, false); coach.Dismiss(); coach.Update(flight, false); Assert.Null(coach.Current); Assert.Contains("turn-east", learned);
        var orbit = TestWorld.Flight(LaunchKind.Orbit); orbit.Tick(); coach.Update(orbit, false); Assert.Equal("map", coach.Current?.Id); coach.Update(orbit, true); Assert.Contains("map", learned); Assert.Equal("plan", coach.Current?.Id); orbit.Plan.Add(new(orbit.Clock.TickCount + 5000, Vec3d.Zero)); coach.Update(orbit, true); Assert.Contains("plan", learned);
    }

    /// <summary>"Go somewhere: plan a trip" stood beside the open trip planner, and came up in the middle of pulling at a burn.</summary>
    [Fact]
    public void NobodyIsToldToBeginWhatHeIsDoing()
    {
        var flight = TestWorld.Flight(LaunchKind.Orbit); flight.Tick(); var coach = new FlightCoach(TestWorld.Content, new List<string> { "map" }); coach.Update(flight, true); Assert.Equal("plan", coach.Current?.Id);
        flight.Plan.Add(new(flight.Clock.TickCount + 5000, Vec3d.Zero)); coach.Planning = true; coach.Update(flight, true); Assert.NotEqual("trip", coach.Current?.Id);
        coach.Planning = false; coach.Update(flight, true); Assert.Equal("trip", coach.Current?.Id);
    }

    [Fact]
    public void CaptureHelperTurnsTheCraftWhereItSays()
    {
        var flight = TestWorld.Flight(LaunchKind.Orbit); CaptureScenes.Turn(flight, 40, 25, 0); flight.Tick(); Assert.Equal(40, flight.Telemetry.HeadingDegrees, 1); Assert.Equal(25, flight.Telemetry.PitchDegrees, 1);
    }

    [Fact]
    public void TheReadmeNamesTheKeysTheGameUses()
    {
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(ContentDatabase.FindShippedContent(), "..", "README.md"));
        string table = readme[readme.IndexOf("| Keys |", StringComparison.Ordinal)..readme.IndexOf("Everything can be changed", StringComparison.Ordinal)];
        Assert.Equal(KeyMap.Actions.Where(a => !a.Hangar).Select(a => KeyMap.NameOf(a.Default)).Order(StringComparer.Ordinal),
            System.Text.RegularExpressions.Regex.Matches(table, "`([^`]+)`").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
    }

    [Theory, InlineData("Ines Okafor", "IO"), InlineData("Dr. Ana-Maria Voss", "AM"), InlineData("KESTREL", "K")]
    public void InitialsStandInForPortraits(string name, string initials) => Assert.Equal(initials, FlightHud.Initials(name));
}
