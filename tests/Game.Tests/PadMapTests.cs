using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client;
using Game.Client.Pads;
using Game.Client.Ui;
using Xunit;

namespace Game.Tests;

/// <summary>What the buttons of a pad mean, with a pad that only exists here.</summary>
public class PadMapTests
{
    private readonly GameSettings _settings = new(); private readonly ScriptedPad _hands = new(); private readonly PadInput _pad;
    public PadMapTests() { _pad = new(_hands, _settings); _pad.Poll(); }
    private List<PadPress> Now(double seconds = 0) { _pad.Poll(); if (seconds > 0) _pad.Advance(seconds); var all = new List<PadPress>(); while (_pad.Next(out var press)) all.Add(press); return all; }
    private List<PadPress> Press(params PadButton[] buttons) { foreach (var b in buttons) _hands.Down.Add(b); return Now(); }
    private List<PadPress> Release(params PadButton[] buttons) { foreach (var b in buttons) _hands.Down.Remove(b); return Now(); }

    [Fact]
    public void EveryActionHasAPlaceOnThePadAndNoTwoShareOne()
    {
        Assert.Equal(Enum.GetValues<GameAction>().Order(), PadMap.Actions.Select(a => a.Action).Order());
        foreach (var place in new[] { PadPlace.Cockpit, PadPlace.Map, PadPlace.Hangar })
        {
            var here = PadMap.Actions.Where(a => (a.Place & place) != 0 && a.Default is not null).ToArray();
            Assert.Equal(here.Length, here.Select(a => a.Default).Distinct().Count()); foreach (var a in here) Assert.True(PadMap.Free(a.Default!.Value, a.Place), $"{a.Action} sits on a button that is spoken for");
        }
        foreach (var a in KeyMap.Actions) { Assert.NotEmpty(_pad.Map.NameOf(a.Action)); Assert.Equal(a.Hangar, PadMap.Info(a.Action)!.Default is not null && PadMap.Info(a.Action)!.Place == PadPlace.Hangar); }
    }

    [Fact]
    public void WhatCannotBeTakenBackIsHeld() => Assert.Equal([GameAction.Stage], PadMap.Actions.Where(a => a.Hold).Select(a => a.Action));

    [Fact]
    public void TheWordsFollowWhateverWasUsedLast()
    {
        var keys = new KeyMap(_settings) { Pad = _pad }; Assert.Equal("press M", keys.Expand("press {ToggleMap}"));
        Press(PadButton.West); string with = keys.Expand("press {ToggleMap}"); Assert.NotEqual("press M", with); Assert.DoesNotContain("{", with); Assert.Equal("M", keys.KeyName(GameAction.ToggleMap));
        _pad.InUse = false; Assert.Equal("press M", keys.Expand("press {ToggleMap}")); Assert.Equal("Click it", keys.Expand("{Click} it"));
        Release(PadButton.West); Press(PadButton.North); Assert.Equal(with, keys.Expand("press {ToggleMap}")); _hands.Plugged = false; Now(); Assert.Equal("press M", keys.Expand("press {ToggleMap}"));
    }

    [Fact]
    public void AShoulderChangesWhatAButtonMeansAndATapOfItIsItsOwn()
    {
        Press(PadButton.LeftBumper); Assert.Equal(new PadPress(PadButton.South, PadLayer.Left), Assert.Single(Press(PadButton.South)));
        Assert.Equal(GameAction.DeployParachutes, _pad.Map.ActionFor(new(PadButton.South, PadLayer.Left), PadPlace.Cockpit)!.Action); Release(PadButton.South); Assert.Empty(Release(PadButton.LeftBumper));
        Assert.Equal(PadLayer.None, _pad.Layer); Press(PadButton.RightBumper); Assert.True(Assert.Single(Release(PadButton.RightBumper)).Tap);
        Press(PadButton.RightBumper); Now(1); Assert.Empty(Release(PadButton.RightBumper));   // held for a while, and thought better of
        Press(PadButton.LeftBumper); Press(PadButton.RightBumper); Assert.Equal(PadLayer.Left, _pad.Layer); Release(PadButton.LeftBumper); Assert.Equal(PadLayer.Right, _pad.Layer); Release(PadButton.RightBumper); Assert.Equal(PadLayer.None, _pad.Layer);
    }

    [Fact]
    public void ADirectionStepsOnceThenWaitsThenRuns()
    {
        Assert.False(Assert.Single(Press(PadButton.Down)).Repeat); int steps = 0; for (int i = 0; i < 21; i++) steps += Now(1 / 60.0).Count; Assert.Equal(0, steps);
        for (int i = 0; i < 60; i++) steps += Now(1 / 60.0).Count(p => p is { Repeat: true, Button: PadButton.Down }); Assert.InRange(steps, 8, 11); Release(PadButton.Down); Assert.Empty(Now(1));
        // The stick does the same, needs a real push, and does not tremble at the edge.
        _hands.Left = new(0, .5f); Assert.Empty(Now(.01)); _hands.Left = new(.1f, .8f); Assert.Equal(new PadPress(PadButton.Up, Stick: true), Assert.Single(Now(.01)));
        foreach (float y in new[] { .52f, .57f, .5f, .6f }) { _hands.Left = new(0, y); Assert.Empty(Now(.01)); } _hands.Left = default; Assert.Empty(Now(.01)); Assert.Empty(Now(1));
        // With a shoulder held the stick flies something and does not walk.
        Press(PadButton.LeftBumper); _hands.Left = new(1, 0); Assert.Empty(Now(.5));
    }

    [Fact]
    public void ButtonsCanBeSwappedAndNothingIsLeftWithoutOne()
    {
        Assert.True(_pad.Map.Bind(GameAction.ToggleGear, new(PadButton.South, PadLayer.Left))); Assert.Equal(new(PadButton.Down), _pad.Map[GameAction.DeployParachutes]); Assert.Equal(2, _settings.PadBindings.Count);
        var again = new PadMap(_settings); Assert.Equal(new(PadButton.South, PadLayer.Left), again[GameAction.ToggleGear]); Assert.Equal(GameAction.ToggleGear, again.ActionFor(new(PadButton.South, PadLayer.Left), PadPlace.Cockpit)!.Action);
        // Back, menu and the shoulders stay where every menu needs them.
        foreach (var taken in new PadChord[] { new(PadButton.East), new(PadButton.Start), new(PadButton.LeftBumper), new(PadButton.Back), new(PadButton.RightTrigger), new(PadButton.Up, PadLayer.Right) }) Assert.False(again.Bind(GameAction.ToggleSas, taken), $"{taken}");
        Assert.True(again.Bind(GameAction.ToggleGear, new(PadButton.Down))); Assert.Empty(_settings.PadBindings); again.Bind(GameAction.ToggleMap, new(PadButton.West)); again.Reset(); Assert.Equal(new(PadButton.North), again[GameAction.ToggleMap]);
        _settings.PadBindings["ToggleMap"] = "Left+Right+Banana"; _settings.PadBindings["Stage"] = "East"; again = new(_settings); Assert.Equal((new PadChord(PadButton.North), new PadChord(PadButton.South)), (again[GameAction.ToggleMap]!.Value, again[GameAction.Stage]!.Value));
    }

    /// <summary>The first action that no button leads to any more, in any of the places it is for.</summary>
    private static string? OutOfReach(PadMap map) => PadMap.Actions.Where(a => a.Default is not null).SelectMany(a => new[] { PadPlace.Cockpit, PadPlace.Map, PadPlace.Hangar }.Where(p => (a.Place & p) != 0).Select(p => (a.Action, Place: p)))
        .Where(a => map.ActionFor(map[a.Action]!.Value, a.Place)?.Action != a.Action).Select(a => $"{a.Action} ({a.Place})").FirstOrDefault();

    /// <summary>The cockpit and the map share some buttons and not others, so one change can push along more than one action.</summary>
    [Fact]
    public void WhateverIsRebound_EveryActionKeepsAButton()
    {
        var some = PadMap.Actions.Where(a => a.Default is not null).Select(a => a.Action).ToArray(); var chords = Enum.GetValues<PadButton>().SelectMany(b => Enum.GetValues<PadLayer>().Select(l => new PadChord(b, l))).ToArray();
        foreach (var action in some)
            foreach (var chord in chords)
            {
                var map = new PadMap(new()); bool done = map.Bind(action, chord); Assert.Equal(done ? chord : PadMap.Info(action)!.Default, map[action]); Assert.True(OutOfReach(map) is null, $"{action} on {chord}: {OutOfReach(map)}");
            }
        for (int seed = 0; seed < 100; seed++)
        {
            var random = new Random(seed); var settings = new GameSettings(); var map = new PadMap(settings); for (int i = 0; i < 40; i++) map.Bind(some[random.Next(some.Length)], chords[random.Next(chords.Length)]);
            Assert.Null(OutOfReach(map)); var read = new PadMap(settings); Assert.All(some, a => Assert.Equal(map[a], read[a]));
        }
    }

    /// <summary>Written by hand, or by a version that had other buttons.</summary>
    [Theory, InlineData("ToggleSas", "North", "ToggleSas"), InlineData("CycleSpeedFrame", "West", "CycleSpeedFrame"), InlineData("ToggleSas", null, null), InlineData("Stage", "", null)]
    public void AStrangeListOfButtonsLeavesNothingOutOfReach(string action, string? button, string? kept)
    {
        _settings.PadBindings[action] = button!; var map = new PadMap(_settings); Assert.Null(OutOfReach(map)); if (kept is not null) Assert.Equal(PadChord.Parse(button!), map[Enum.Parse<GameAction>(kept)]);
    }

    [Fact]
    public void TheSettingsFileKeepsThePadAndAnOlderOneDoesWithout()
    {
        string file = Path.Combine(Directory.CreateTempSubdirectory("pad-").FullName, "settings.json"); _pad.Map.Bind(GameAction.ToggleGear, new(PadButton.Up)); _settings.PadDeadZone = .2f; _settings.Save(file);
        var read = GameSettings.Load(file); Assert.Equal(_settings.PadBindings, read.PadBindings); Assert.Equal(.2f, read.PadDeadZone); File.WriteAllText(file, "{\"padBindings\":null}"); Assert.Empty(GameSettings.Load(file).PadBindings);
    }

    [Fact]
    public void TriggersPullAgainstEachOtherAndSticksCanBeSwapped()
    {
        Press(PadButton.RightTrigger); Assert.Equal(1, _pad.Triggers, 4); Press(PadButton.LeftTrigger); Assert.Equal(0, _pad.Triggers, 4); Release(PadButton.RightTrigger); Assert.Equal(-1, _pad.Triggers, 4);
        _hands.Right = new(1, 0); Now(); Assert.Equal((Vector2.Zero, Vector2.UnitX), (_pad.Main, _pad.View)); _settings.PadSwapSticks = true; Assert.Equal((Vector2.UnitX, Vector2.Zero), (_pad.Main, _pad.View));
    }

    /// <summary>A pad that switches itself off on the desk must not stop somebody who flies with the keyboard.</summary>
    [Fact]
    public void OnlyThePadInUseIsMissed()
    {
        Press(PadButton.South); Release(PadButton.South); _hands.Plugged = false; Now(); Assert.True(_pad.TakeLost()); Assert.False(_pad.TakeLost());
        _hands.Plugged = true; Now(); Press(PadButton.South); Release(PadButton.South); _pad.InUse = false; _hands.Plugged = false; Now(); Assert.False(_pad.TakeLost());
    }

    /// <summary>The signs in the menus and in the hangar have to be right before anybody has flown.</summary>
    [Fact]
    public void TheSignsFollowTheSwappedSticks()
    {
        Assert.False(PadGlyphs.Swapped); try { _settings.PadSwapSticks = true; Now(.01); Assert.True(PadGlyphs.Swapped); } finally { PadGlyphs.Swapped = false; }
    }
}
