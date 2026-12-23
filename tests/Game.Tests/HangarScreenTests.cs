using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client;
using Game.Client.Capture;
using Game.Client.Pads;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Screens.Hangar;
using Game.Client.Ui;
using Game.Craft;
using Silk.NET.Input;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The whole hangar as somebody uses it, with the mouse or a pad: everything but the picture of the hall.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class HangarScreenTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("hangar-screen-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private static readonly CraftDesign Rocket = new("rocket", "Little Rocket",
    [
        new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top), new("split", "decoupler-S", "pod"), new("tank", "tank-S-long", "split"), new("engine", "starter-S", "tank"),
        new("side", "radial-S", "tank", DesignSocket.Side, 0, 1.5, 2), new("booster", "solid-S", "side", DesignSocket.Side, 0, 0), new("fin", "fin-S", "tank", DesignSocket.Side, 45, .6, 4),
    ]);

    /// <summary>The hangar with a craft that was left there.</summary>
    private HangarScreen Open(ScreenProbe probe, CraftDesign design)
    { var library = new CraftLibrary(_folder, TestWorld.Content); library.SaveDraft("in-progress", new(design)); return new(probe.Services, null, null, library); }

    // ---- hands on a pad ----------------------------------------------------

    private static void Press(ScreenProbe probe, IScreen screen, PadButton button, PadLayer layer = PadLayer.None, int held = 1)
    {
        var down = probe.Hands.Down; var shoulder = layer == PadLayer.Left ? PadButton.LeftBumper : PadButton.RightBumper; if (layer != PadLayer.None) { down.Add(shoulder); probe.Step(screen); }
        down.Add(button); probe.Step(screen, held); down.Remove(button); probe.Step(screen); if (layer != PadLayer.None) { down.Remove(shoulder); probe.Step(screen); }
        // The next step starts from what this one led to.
        probe.Step(screen);
    }
    private static void Walk(ScreenProbe probe, IScreen screen, string to)
    {
        for (int i = 0; i < 60 && Focus.CurrentName != to; i++)
        {
            Assert.True(Focus.Spots.Any(s => s.Name == to), $"{to} is nowhere among {string.Join(", ", Focus.Spots.Select(s => s.Name))}");
            Assert.True(CaptureScenes.Way(Focus.Spots, Focus.Current, Focus.Spots.First(s => s.Name == to).Id) is not null, $"no way from {Focus.CurrentName} to {to}"); Press(probe, screen, CaptureScenes.Way(Focus.Spots, Focus.Current, Focus.Spots.First(s => s.Name == to).Id)!.Value);
        }
        Assert.Equal(to, Focus.CurrentName);
    }
    private static string Order(HangarScreen hangar) => string.Join(" / ", hangar.Bench.Editor.Stages.Select(s => string.Join(" ", s)));

    [Fact]
    public void APadThrowsPartsAwayAndGetsThemBack()
    {
        using var probe = new ScreenProbe(); using var hangar = Open(probe, Rocket); probe.Step(hangar, 2); Press(probe, hangar, PadButton.Right); var before = hangar.Design;
        Walk(probe, hangar, "part-fin"); Press(probe, hangar, PadButton.East, PadLayer.Left); Assert.Null(hangar.Design.Find("fin")); Assert.Contains(probe.Toasts, t => t.Contains("removed")); Assert.NotEqual(0u, Focus.Current);
        Press(probe, hangar, PadButton.North); Assert.Same(before, hangar.Design);
        // The same from the menu of a part, with all that hangs from it.
        Walk(probe, hangar, "part-side"); Press(probe, hangar, PadButton.South, PadLayer.Right); Walk(probe, hangar, "Throw away"); Press(probe, hangar, PadButton.South);
        Assert.Null(hangar.Design.Find("side")); Assert.Null(hangar.Design.Find("booster")); Assert.DoesNotContain("side", Order(hangar)); Press(probe, hangar, PadButton.North); Assert.Same(before, hangar.Design);
        // And out of the hand.
        Walk(probe, hangar, "part-booster"); Press(probe, hangar, PadButton.South); Assert.NotNull(hangar.Bench.Held); Press(probe, hangar, PadButton.East, PadLayer.Left); Assert.Null(hangar.Bench.Held); Assert.Null(hangar.Design.Find("booster"));
    }

    [Fact]
    public void APadCarriesPartsAndStagesThroughTheList()
    {
        using var probe = new ScreenProbe(); using var hangar = Open(probe, Rocket); probe.Step(hangar, 2); Press(probe, hangar, PadButton.Right); var before = hangar.Design; string order = Order(hangar); int stages = hangar.Bench.Editor.Stages.Count, tried = 0;
        output.WriteLine(order); Assert.Equal(4, stages);
        foreach (string what in hangar.Bench.Editor.Stages.SelectMany(s => s).Select(id => "item-" + id).Concat(Enumerable.Range(0, stages).Select(i => "stage" + i)).ToArray())
        {
            bool part = what.StartsWith("item-"); string id = part ? what[5..] : ""; int stage = part ? hangar.Bench.Editor.Stages.ToList().FindIndex(s => s.Contains(id)) : what[^1] - '0';
            // From the top of the list down: a place of its own above every stage, and the stage itself. A whole stage only goes between others.
            var stops = new List<StageDrop>(); for (int i = stages - 1; i >= 0; i--) { if (part || i + 1 != stage && i != stage) stops.Add(new(i + 1, true)); if (part || i == stage) stops.Add(new(i, false)); } if (part || stage != 0) stops.Add(new(0, true));
            int from = stops.IndexOf(new(stage, false));
            for (int to = 0; to < stops.Count; to++)
            {
                string told = $"{what} to {stops[to]}"; var expected = new CraftEditor(CraftDesignTests.Catalog, before); if (part) stops[to].Apply(expected, id); else stops[to].Apply(expected, stage);
                Walk(probe, hangar, what); Press(probe, hangar, PadButton.South); Assert.True(hangar.Panel.Carrying, told); for (int i = from; i != to; i += Math.Sign(to - from)) Press(probe, hangar, to > from ? PadButton.Down : PadButton.Up);
                Press(probe, hangar, PadButton.South); Assert.False(hangar.Panel.Carrying, told); Assert.True(string.Join(" / ", expected.Stages.Select(s => string.Join(" ", s))) == Order(hangar), $"{told}: {Order(hangar)}"); Sound(hangar, told); Assert.NotEqual(0u, Focus.Current);
                // It is still in the hand's reach afterwards, and thinking better of it leaves everything where it is.
                if (part) Assert.Equal(what, Focus.CurrentName); if (!ReferenceEquals(before, hangar.Design)) Press(probe, hangar, PadButton.North); Assert.Same(before, hangar.Design); tried++;
            }
            Walk(probe, hangar, what); Press(probe, hangar, PadButton.South); Press(probe, hangar, PadButton.Up); Press(probe, hangar, PadButton.East); Assert.False(hangar.Panel.Carrying); Assert.Same(before, hangar.Design);
        }
        Assert.True(tried > 40, tried.ToString());
    }

    /// <summary>With a stage added by hand there are more of them than the automatic order has, and the way back to it ended in a failure.</summary>
    [Fact]
    public void TheWayBackToAutomaticStagingIsOpenAfterAStageWasAdded()
    {
        using var probe = new ScreenProbe(); using var hangar = Open(probe, Rocket); probe.Step(hangar, 2); string automatic = Order(hangar); Assert.True(probe.Click(hangar, "add")); Assert.True(probe.Click(hangar, "add")); Assert.Equal(6, hangar.Bench.Editor.Stages.Count);
        Assert.True(probe.Click(hangar, "auto")); Assert.Equal(automatic, Order(hangar)); Assert.Null(hangar.Design.Stages);
    }

    // ---- copies around the middle --------------------------------------------

    /// <summary>What hangs from a side separator is there as often as the separator. Choosing copies for it was taken without a word and did nothing.</summary>
    [Fact]
    public void CopiesOfASideBoosterAreCopiesWithItsSeparator()
    {
        using var probe = new ScreenProbe(); using var hangar = Open(probe, Rocket); probe.Step(hangar, 2); hangar.OpenMenu("booster"); probe.Step(hangar, 2); output.WriteLine(string.Join(" | ", probe.Said));
        Assert.Contains("Copies, with its separator", probe.Said); Assert.True(probe.Click(hangar, "4")); Assert.Equal((4, 1), (hangar.Design.Find("side")!.Symmetry, hangar.Design.Find("booster")!.Symmetry)); Assert.Equal(4, hangar.Bench.Placed.Count(p => p.Node == "booster"));
        // Its own copies still are its own.
        hangar.OpenMenu("fin"); probe.Step(hangar, 2); Assert.Contains("Copies around the middle", probe.Said); Assert.True(probe.Click(hangar, "3")); Assert.Equal((4, 3), (hangar.Design.Find("side")!.Symmetry, hangar.Design.Find("fin")!.Symmetry));
        // And so says the editor, whoever asks it.
        Assert.True(hangar.Bench.Editor.SetSymmetry("booster", 2).Ok); Assert.Equal(2, hangar.Design.Find("side")!.Symmetry);
    }

    /// <summary>Whatever world was chosen to lift off from, its air was taken for Terra's. On Rust there is hardly any to push a nose aside, and on Veil more than enough.</summary>
    [Fact]
    public void SteadinessIsJudgedInTheAirOfTheWorldThatWasChosen()
    {
        using var probe = new ScreenProbe(); using var hangar = Open(probe, Rocket); string InTheAir(string world)
        {
            hangar.Panel.Dismiss(); probe.Step(hangar); Assert.True(probe.Click(hangar, "place")); probe.Frame(hangar, 2); Assert.True(probe.Click(hangar, world), world); probe.Step(hangar, 2); Assert.Equal(world, hangar.Panel.Ground.Name);
            var said = probe.Said.ToList(); int at = said.IndexOf("In the air"); output.WriteLine($"{world}: {(at < 0 ? "not in the air" : said[at + 1])}"); return at < 0 ? "" : said[at + 1];
        }
        Assert.Equal("Unstable", InTheAir("Terra")); Assert.Equal("Steady", InTheAir("Rust")); Assert.Equal("", InTheAir("Luna")); Assert.Equal("Unstable", InTheAir("Veil"));
    }

    /// <summary>The hall stayed empty, invited to begin with a capsule and then refused every one.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void ACraftWithoutItsModIsMendedInTheHall(bool pad)
    {
        var old = Rocket with { Parts = Rocket.Parts.Select(p => p.Id == "pod" ? p with { Part = "warp-pod" } : p).ToArray() };
        using var probe = new ScreenProbe(); using var hangar = Open(probe, old); probe.Step(hangar, 2); if (pad) Press(probe, hangar, PadButton.Right); output.WriteLine(string.Join(" | ", probe.Said)); Assert.Empty(hangar.Bench.Placed); Assert.DoesNotContain("The floor is yours", probe.Said);
        if (pad) { Walk(probe, hangar, "Take out what is missing"); Press(probe, hangar, PadButton.South); } else Assert.True(probe.Click(hangar, "Take out what is missing"));
        probe.Step(hangar, 2); output.WriteLine(string.Join(" | ", probe.Toasts)); Assert.Equal(12, hangar.Bench.Placed.Count); Assert.Contains(probe.Toasts, t => t.Contains("Undo brings")); Assert.DoesNotContain("Take out what is missing", Kit.Seen!.Keys);
        // From here on it is a craft like any other.
        var editor = hangar.Bench.Editor; Assert.True(editor.Remove("chute").Ok); Assert.True(editor.Add("command-S", new("split", DesignSocket.Top)).Ok); Assert.True(editor.Add("chute-S", new("command-S", DesignSocket.Top)).Ok); Assert.DoesNotContain(editor.Issues, i => i.Severity == IssueSeverity.Error);
        for (int i = 0; i < 4; i++) hangar.Bench.Undo(); probe.Step(hangar, 2); Assert.Equal(old.Parts, hangar.Design.Parts); Assert.Contains("Take out what is missing", Kit.Seen!.Keys);
    }

    // ---- what is on the floor ------------------------------------------------

    /// <summary>The work was kept a moment before it was saved, and from then on it was said to be unsaved.</summary>
    [Fact]
    public void ACraftThatWasSavedIsStillSavedOnTheNextVisit()
    {
        using var probe = new ScreenProbe(); using (var hangar = Open(probe, Rocket)) { hangar.Bench.Remove("fin"); probe.Step(hangar, 120); Assert.True(hangar.Changed); hangar.Save(); Assert.False(hangar.Changed); }
        using var again = new HangarScreen(probe.Services, null, null, new(_folder, TestWorld.Content)); Assert.Null(again.Design.Find("fin")); Assert.False(again.Changed); Assert.Equal("little-rocket", again.Work.File);
    }

    /// <summary>Taking another drawing to the hall wrote over the work that was left there, without a word.</summary>
    [Fact]
    public void UnsavedWorkIsNotSweptOffTheFloorWithoutAsking()
    {
        using var probe = new ScreenProbe(); var career = Career.Begin(TestWorld.Content, new CareerStore(Path.Combine(_folder, "careers")), "Meridian", 5); career.MarkSeen("opening"); career.MarkSeen("act-1"); career.Waiting.Clear(); var library = CraftLibrary.For(probe.Services); string slot = CareerFlow.WorkspaceOf(career.Folder);
        string mine = "Halfway " + Guid.NewGuid().ToString("N")[..6]; var work = Rocket with { Name = mine };
        IScreen? Change(bool changed, string? then)
        {
            library.SaveDraft(slot, new(work, null, changed)); using var centre = new SpaceCentreScreen(probe.Services, career); centre.Open(Game.Client.Screens.Centre.Place.Hangar); probe.Frame(centre, 40); Assert.True(probe.Click(centre, "Change it in the hall"));
            if (then is not null) { Assert.Null(probe.Next()); Assert.IsType<UnsavedOverlay>(centre.Overlays.Top); probe.Frame(centre, 20); Assert.True(probe.Click(centre, then), then); } return probe.Next();
        }
        try
        {
            using (var saved = Change(false, null)) Assert.NotEqual(mine, Assert.IsType<HangarScreen>(saved).Design.Name);
            Assert.Null(Change(true, "Cancel")); Assert.False(library.Exists(CraftLibrary.FileFor(mine)));
            using (var dropped = Change(true, "Don't save")) Assert.NotEqual(mine, Assert.IsType<HangarScreen>(dropped).Design.Name); Assert.False(library.Exists(CraftLibrary.FileFor(mine)));
            using (var kept = Change(true, "Save")) Assert.NotEqual(mine, Assert.IsType<HangarScreen>(kept).Design.Name); Assert.Equal(work.Parts, library.Own().Single(e => e.Name == mine).Design!.Parts);
        }
        finally { foreach (var entry in library.Own().Where(e => e.Name == mine)) library.Delete(entry); library.DropDraft(slot); }
    }

    // ---- anything at all -----------------------------------------------------

    /// <summary>The same craft after the mod with some of its parts was switched off.</summary>
    private static CraftDesign WithoutMod(CraftDesign craft, Random random) => craft with { Parts = craft.Parts.Select((p, i) => random.Next(12) == 0 || i == 0 && random.Next(2) == 0 ? p with { Part = "warp-" + p.Part } : p).ToArray() };

    /// <summary>What must hold whatever anybody presses.</summary>
    private static void Sound(HangarScreen hangar, string told)
    {
        var design = hangar.Design; var parts = design.Parts.Select(p => p.Id).ToHashSet(); Assert.True(parts.Count == design.Parts.Count, told); Assert.True(design.Parts.Count == 0 || design.Parts.Count(p => p.Parent is null) == 1, told);
        Assert.True(design.Parts.All(p => p.Parent is null || parts.Contains(p.Parent)), $"{told}: something hangs from nothing"); if (design.Stages is not { } stages) return;
        var staged = stages.SelectMany(s => s).ToArray(); Assert.True(staged.All(parts.Contains), $"{told}: a stage has a part that is gone"); Assert.True(staged.Distinct().Count() == staged.Length, $"{told}: a part is in two stages");
    }

    /// <summary>The screen that was asked for instead is let go of, and the hangar opens again with what was on the floor.</summary>
    private HangarScreen Onward(ScreenProbe probe, HangarScreen hangar, string told)
    {
        if (probe.Next() is not { } other) return hangar; var before = hangar.Design; other.Dispose(); hangar.Dispose(); Focus.Clear(); Typing.Close(false);
        var again = new HangarScreen(probe.Services, null, null, new(_folder, TestWorld.Content)); probe.Step(again, 2); Assert.True(before.Parts.SequenceEqual(again.Design.Parts), $"{told}: the hangar did not keep the craft"); return again;
    }

    // The settings are left at once: some of them reach for the window, and there is none.
    [Fact]
    public void NothingAPadCanDoBreaksTheHangar()
    {
        var stock = Game.Core.Vehicles.PartCatalog.StockCrafts(TestWorld.Content); PadButton[] all = [.. Enum.GetValues<PadButton>()], cross = [PadButton.Up, PadButton.Down, PadButton.Left, PadButton.Right]; var seen = new HashSet<string>(); int lost = 0;
        int runs = int.TryParse(Environment.GetEnvironmentVariable("SPACE_HANGAR_RUNS"), out int asked) ? asked : 6; var clock = System.Diagnostics.Stopwatch.StartNew(); int steps = 0;
        for (int run = 0; run < runs; run++)
        {
            var random = new Random(run); using var probe = new ScreenProbe(width: run % 2 == 0 ? 1600 : 1280, height: run % 2 == 0 ? 900 : 800); var first = run % 4 == 0 ? CraftDesign.Empty() : run % 4 == 1 ? Rocket : stock[random.Next(stock.Count)]; if (run % 4 == 3) first = WithoutMod(first, random); var hangar = Open(probe, first); string did = "";
            try
            {
                probe.Step(hangar, 2); Press(probe, hangar, PadButton.Right);
                for (int step = 0; step < 220; step++, steps++)
                {
                    PadLayer layer = random.Next(5) switch { 0 => PadLayer.Left, 1 when random.Next(2) == 0 => PadLayer.Right, _ => PadLayer.None }; string what;
                    switch (random.Next(20))
                    {
                        case < 9: { var way = cross[random.Next(4)]; what = $"{layer} {way}"; Press(probe, hangar, way, layer, random.Next(5) == 0 ? 40 : 1); break; }
                        case < 13: what = $"{layer} South"; Press(probe, hangar, PadButton.South, layer); break;
                        case < 15:
                            var push = new Vector2(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1); bool left = random.Next(3) > 0; what = $"stick {left} {push}"; if (left) probe.Hands.Left = push; else probe.Hands.Right = push; probe.Step(hangar, random.Next(1, 30)); probe.Hands.Left = probe.Hands.Right = Vector2.Zero; probe.Step(hangar, 2); break;
                        default: { var button = all[random.Next(all.Length)]; what = $"{layer} {button}"; Press(probe, hangar, button, layer); break; }
                    }
                    did = $"run {run}, step {step}, {first.Name}: {what}"; hangar = Onward(probe, hangar, did); Sound(hangar, did); if (hangar.Overlays.Top is { } top) seen.Add(top.GetType().Name); if (hangar.Overlays.Top is SettingsOverlay) hangar.Overlays.Pop(); if (hangar.Panel.Carrying) seen.Add("carrying"); if (Typing.On) seen.Add("typing"); if (hangar.Bench.Held is not null) seen.Add("holding");
                    // The player always knows where he is. Text and pictures alone have nothing to stand on.
                    if (Focus.On && Focus.Loose is null && Focus.Current == 0 && Focus.Spots.Count > 0) lost++;
                    Assert.True(lost == 0, $"{did}: nothing is in focus");
                    if (step % 20 != 19) continue;
                    // From anywhere the same button leads back to the hangar, and then to its menu.
                    if (Typing.On) { Press(probe, hangar, PadButton.East); Assert.False(Typing.On, did); }
                    for (int i = 0; i < 9 && hangar.Overlays.Top is not HangarMenuOverlay; i++) Press(probe, hangar, PadButton.East); Assert.True(hangar.Overlays.Top is HangarMenuOverlay, $"{did}: no way out of {hangar.Details}"); Press(probe, hangar, PadButton.East); Assert.False(hangar.Overlays.Any, did);
                }
            }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException) { throw new InvalidOperationException($"after {did}", e); }
            finally { hangar.Dispose(); }
        }
        output.WriteLine($"{steps} steps in {clock.Elapsed.TotalSeconds:N1} s; {string.Join(", ", seen.Order())}"); foreach (string must in new[] { "carrying", "holding", "typing", nameof(HangarMenuOverlay), nameof(PreflightOverlay), nameof(CraftBrowser) }) Assert.Contains(must, seen);
    }

    [Fact]
    public void NothingAMouseCanDoBreaksTheHangar()
    {
        var stock = Game.Core.Vehicles.PartCatalog.StockCrafts(TestWorld.Content); var seen = new HashSet<string>(); int runs = int.TryParse(Environment.GetEnvironmentVariable("SPACE_HANGAR_RUNS"), out int asked) ? asked : 6, steps = 0; var clock = System.Diagnostics.Stopwatch.StartNew();
        Key[] keys = [Key.Escape, .. KeyMap.Actions.Where(a => a.Hangar).Select(a => a.Default), Key.F1];
        for (int run = 0; run < runs; run++)
        {
            var random = new Random(run); using var probe = new ScreenProbe(); probe.Hands.Plugged = false; var ui = probe.Services.Ui; ui.ScriptedPointer = new(800, 450); var first = run % 4 == 0 ? CraftDesign.Empty() : run % 4 == 1 ? Rocket : stock[random.Next(stock.Count)]; if (run % 4 == 3) first = WithoutMod(first, random); var hangar = Open(probe, first); string did = "";
            void To(Vector2 at, int frames) { var from = ui.ScriptedPointer!.Value; for (int i = 1; i <= frames; i++) { ui.ScriptedPointer = from + (at - from) * i / frames; probe.Step(hangar); if (hangar.Panel.Dragging) seen.Add("dragging"); } }
            Vector2 Anywhere()
            {
                var controls = Focus.Spots; var placed = hangar.Bench.Placed; var ports = hangar.Bench.Ports;
                switch (random.Next(8))
                {
                    case < 4 when controls.Count > 0: var c = controls[random.Next(controls.Count)]; return c.Min + c.Size * new Vector2(random.NextSingle(), random.NextSingle());
                    case < 6 when placed.Count > 0: if (hangar.Bench.Lens.TryProject(placed[random.Next(placed.Count)].Middle, out var part)) return part; break;
                    case 6 or 5 when ports.Count > 0: if (hangar.Bench.Lens.TryProject(ports[random.Next(ports.Count)].Position, out var port)) return port; break;
                }
                return new(random.NextSingle() * 1600, random.NextSingle() * 900);
            }
            try
            {
                probe.Step(hangar, 2);
                for (int step = 0; step < 220; step++, steps++)
                {
                    string what; var at = Anywhere();
                    switch (random.Next(12))
                    {
                        case < 6: what = $"click {at}"; To(at, 2); ui.ScriptedPress = true; probe.Step(hangar); ui.ScriptedPress = false; probe.Step(hangar, 2); break;
                        case < 9: var from = Anywhere(); To(from, 2); what = $"drag {from} to {at}"; ui.ScriptedPress = true; probe.Step(hangar); To(at, 6); ui.ScriptedPress = false; probe.Step(hangar, 2); break;
                        case 9: what = $"wheel at {at}"; To(at, 1); ui.ScriptedWheel = random.Next(2) * 6 - 3; probe.Step(hangar); ui.ScriptedWheel = 0; break;
                        default: var key = keys[random.Next(keys.Length)]; what = $"key {key}"; ((IScreen)hangar).KeyDown(key); probe.Step(hangar, 2); break;
                    }
                    did = $"run {run}, step {step}, {first.Name}: {what}"; hangar = Onward(probe, hangar, did); Sound(hangar, did); if (hangar.Overlays.Top is { } top) seen.Add(top.GetType().Name); if (hangar.Overlays.Top is SettingsOverlay) hangar.Overlays.Pop(); if (hangar.Bench.Held is not null) seen.Add("holding");
                    if (step % 20 != 19) continue;
                    for (int i = 0; i < 9 && hangar.Overlays.Top is not HangarMenuOverlay; i++) { ((IScreen)hangar).KeyDown(Key.Escape); probe.Step(hangar); } Assert.True(hangar.Overlays.Top is HangarMenuOverlay, $"{did}: no way out of {hangar.Details}"); ((IScreen)hangar).KeyDown(Key.Escape); Assert.False(hangar.Overlays.Any, did);
                }
            }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException) { throw new InvalidOperationException($"after {did}", e); }
            finally { hangar.Dispose(); }
        }
        output.WriteLine($"{steps} steps in {clock.Elapsed.TotalSeconds:N1} s; {string.Join(", ", seen.Order())}"); foreach (string must in new[] { "dragging", "holding", nameof(HangarMenuOverlay), nameof(PreflightOverlay), nameof(CraftBrowser) }) Assert.Contains(must, seen);
    }
}
