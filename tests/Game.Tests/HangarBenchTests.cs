using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Client.Screens.Hangar;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Moves a made-up mouse over the bench, frame by frame, the way a hand would.</summary>
internal sealed class HangarHand
{
    internal readonly HangarBench Bench; internal readonly List<HangarCue> Cues = []; internal readonly List<string> Said = [];
    private HangarPointer _pointer = new(new(20, 20), OverPanel: true, OverBin: true);

    internal HangarHand(CraftDesign? design = null)
    {
        Bench = new(CraftDesignTests.Catalog, design) { Screen = new(1600, 900) }; Bench.FrameAll(); Bench.Camera.Settle(Bench.Screen);
        Bench.Cue += Cues.Add; Bench.Said += (text, _) => Said.Add(text);
    }
    internal void Wait(int frames = 1) { for (int i = 0; i < frames; i++) Bench.Update(_pointer, 1 / 60.0); }
    internal HangarHand To(Vector2 at) { _pointer = new(at, _pointer.Left, _pointer.Right); Wait(); return this; }
    internal HangarHand To(Vec3d hall) { Assert.True(Bench.Lens.TryProject(hall, out var at)); return To(at); }
    internal HangarHand OverBin() { _pointer = new(new(30, 400), _pointer.Left, OverPanel: true, OverBin: true); Wait(); return this; }
    internal HangarHand Press(bool shift = false) { _pointer = _pointer with { Left = true, Shift = shift }; Wait(); return this; }
    internal HangarHand Release() { _pointer = _pointer with { Left = false }; Wait(); _pointer = _pointer with { Shift = false }; return this; }
    internal HangarHand Click(bool shift = false) => Press(shift).Release();
    internal HangarHand RightClick() { _pointer = _pointer with { Right = true }; Wait(); _pointer = _pointer with { Right = false }; Wait(); return this; }

    /// <summary>What a pad does: it means one part or one place, wherever that is on the screen and whatever is in front of it.</summary>
    internal HangarHand Mean(string node) { Bench.Lens.TryProject(Part(node).Middle, out var at); _pointer = new(at, On: node); Wait(); return this; }
    internal HangarHand Mean(SnapPort joint) { Bench.Lens.TryProject(joint.Position, out var at); _pointer = new(at, Joint: joint); Wait(); return this; }

    /// <summary>Picks a card and clicks the free end the part should join.</summary>
    internal HangarHand Stack(string part, string? onto = null, DesignSocket at = DesignSocket.Bottom)
    {
        Bench.Take(part); Release(); To(new Vector2(700, 300)); Wait(60);
        if (onto is not null) To(Bench.Ports.First(p => p.Node == onto && p.Socket == at).Position); return Click();
    }
    internal PlacedPart Part(string node, int copy = 0) => Bench.Placed.Where(p => p.Node == node).ElementAt(copy);
    internal DesignPart Node(string id) => Bench.Editor.Design.Find(id)!;
}

public class HangarBenchTests
{
    private static HangarHand Rocket() => new HangarHand().Stack("command-S").Stack("tank-S-long", "command-S").Stack("starter-S", "tank-S-long");

    [Fact]
    public void ARocketCanBeBuiltFromNothingWithTheMouse()
    {
        var hand = Rocket(); hand.Stack("chute-S", "command-S", DesignSocket.Top);
        // Four fins low on the tank, placed by pointing at its wall.
        hand.Bench.Symmetry = 4; hand.Bench.Take("fin-S"); hand.Release(); hand.Wait(60); var tank = hand.Part("tank-S-long");
        hand.To(tank.ToHall(new(0, .6, .625))); Assert.True(hand.Bench.Snap.Fits, hand.Bench.Snap.Refusal); hand.Click();

        var editor = hand.Bench.Editor; Assert.True(editor.Compiled.CanFly, string.Join(" ", editor.Issues.Select(i => i.Message)));
        Assert.Equal(["command-S", "tank-S-long", "starter-S", "chute-S", "fin-S"], editor.Design.Parts.Select(p => p.Part));
        Assert.Equal(8, hand.Bench.Placed.Count);
        Assert.Equal((DesignSocket.Side, 4, .55), (hand.Node("fin-S").At, hand.Node("fin-S").Symmetry, hand.Node("fin-S").Height));
        Assert.Equal(5, hand.Cues.Count(c => c == HangarCue.Place)); Assert.DoesNotContain(HangarCue.Reject, hand.Cues); Assert.Empty(hand.Said);
        new Game.Core.Vehicles.PartCatalog(TestWorld.Content).Build(editor.Design);
    }

    /// <summary>The craft used to vanish from the hall with the first part too many, and nothing was left to take off again.</summary>
    [Fact]
    public void AStackThatWouldMakeTooManyPartsIsRefusedAndTheCraftStays()
    {
        var hand = Rocket(); var bench = hand.Bench; var editor = bench.Editor; string core = "tank-S-long";
        Assert.True(editor.Add("radial-S", new(core, DesignSocket.Side, 0, 1, 8)).Ok); string held = editor.Design.Parts[^1].Id; Assert.True(editor.Add("tank-S", new(held, DesignSocket.Side)).Ok); string last = editor.Design.Parts[^1].Id;
        for (int i = 0; i < 22; i++) { Assert.True(editor.Add("tank-S", new(last, DesignSocket.Bottom)).Ok); last = editor.Design.Parts[^1].Id; }
        // 3 in the middle and 8 times 24 around them make 195. Eight more are too many, one more is not.
        bench.Edit(e => new(true)); Assert.Equal(195, bench.Placed.Count); var before = editor.Design;
        Assert.Contains("200", editor.Check(editor.Take("tank-S")!, new(last, DesignSocket.Bottom))); Assert.False(editor.Add("tank-S", new(last, DesignSocket.Bottom)).Ok); Assert.False(editor.SetSymmetry(editor.Add("fin-S", new(core, DesignSocket.Side)).Id!, 8).Ok); editor.Undo();
        bench.Take("tank-S"); hand.Release(); hand.Mean(bench.Ports.First(p => p.Node == last)); Assert.False(bench.Snap.Fits); hand.Click(); Assert.Contains(hand.Said, t => t.Contains("200", StringComparison.Ordinal)); bench.Cancel();
        Assert.Same(before, editor.Design); Assert.Equal(195, bench.Placed.Count); Assert.True(editor.Add("chute-S", new("command-S", DesignSocket.Top)).Ok);
    }

    /// <summary>With a pad a part comes off its shelf without a button being held, so letting go of the button that attaches it is not the end of a drag.</summary>
    [Fact]
    public void AttachingOneAndKeepingOneWithAPadAttachesOne()
    {
        var hand = new HangarHand().Stack("command-S").Stack("tank-S-long", "command-S"); var bench = hand.Bench; hand.Wait(5);
        bench.Take("tank-S"); hand.Mean(bench.Ports.Single(p => p.Node == "tank-S-long" && p.Socket == DesignSocket.Bottom)); hand.Click(shift: true);
        Assert.Equal(["command-S", "tank-S-long", "tank-S"], bench.Editor.Design.Parts.Select(p => p.Part)); Assert.Equal("tank-S", bench.Held?.First.Part);
    }

    /// <summary>Walking from part to part and from joint to joint: what is meant is what is taken, and where it is put is where it was led.</summary>
    [Fact]
    public void APadTakesWhatItMeansAndPutsItWhereItWalkedTo()
    {
        var stock = Game.Core.Vehicles.PartCatalog.StockCrafts(TestWorld.Content); string[] shelf = CraftDesignTests.Catalog.Parts.Select(p => p.Id).ToArray(); int taken = 0, put = 0, away = 0;
        for (int run = 0; run < 24; run++)
        {
            var random = new Random(run); var first = stock[run % stock.Count]; var hand = new HangarHand(first); var bench = hand.Bench; T Any<T>(IReadOnlyList<T> of) => of[random.Next(of.Count)];
            for (int step = 0; step < 30; step++)
            {
                string what = $"{first.Name}, run {run}, step {step}"; var before = bench.Editor.Design;
                if (bench.Held is null)
                {
                    if (before.Parts.Count == 0 || random.Next(3) == 0) { bench.Take(Any(shelf)); hand.Release(); Assert.NotNull(bench.Held); continue; }
                    string node = Any(before.Parts).Id; Assert.True(bench.Placed.Any(p => p.Node == node), $"{what}: {node} is not in the hall"); hand.Mean(node); Assert.True(bench.Hovered == node, what); if (random.Next(6) == 0) { bench.Discard(); Assert.Null(bench.Editor.Design.Find(node)); away++; continue; }
                    bool copy = random.Next(3) == 0 && before.Parts.Count < 60; hand.Click(copy); Assert.True(bench.Held is not null, what); taken++;
                    if (copy) Assert.Same(before, bench.Editor.Design); else { Assert.Equal(node, bench.Held!.First.Id); Assert.Null(bench.Editor.Design.Find(node)); }
                    continue;
                }
                if (random.Next(8) == 0) { var old = bench.Held.Before; bench.Cancel(); if (old is not null) Assert.Same(old, bench.Editor.Design); continue; }
                if (before.Parts.Count == 0) { hand.To(new Vector2(800, 450)); bool fits = bench.Snap.Fits; hand.Click(); Assert.Equal(fits, bench.Held is null); if (!fits) { Assert.NotNull(bench.Snap.Refusal); bench.Cancel(); } continue; }
                var free = bench.Ports.Where(p => p.Refusal is null).ToArray(); if (free.Length == 0) { bench.Cancel(); continue; }
                var joint = Any(free); int parts = before.Parts.Count + bench.Held.Parts.Count; hand.Mean(joint); what += $", {bench.Held.First.Part} on {joint.Node} {joint.Socket}";
                Assert.True(bench.Snap.Fits && (bench.Snap.Where!.Parent, bench.Snap.Where.At) == (joint.Node, joint.Socket), $"{what}: {bench.Snap}");
                bool again = random.Next(4) == 0; hand.Click(again); var now = bench.Editor.Design.Find(bench.LastPlaced!); put++;
                Assert.True(now is not null && (now.Parent, now.At) == (joint.Node, joint.Socket), $"{what}: {now}"); Assert.Equal(parts, bench.Editor.Design.Parts.Count); Assert.Equal(again, bench.Held is not null);
            }
            if (bench.Held is not null) bench.Cancel(); while (bench.Undo()) { } Assert.Same(first, bench.Editor.Design);
        }
        Assert.True(taken > 100 && put > 100 && away > 10, $"{taken} {put} {away}");
    }

    [Fact]
    public void AimingWhereThePartShouldEndUpWorksAsWellAsAimingAtTheJoint()
    {
        var hand = Rocket(); hand.Bench.Cancel(); hand.Bench.PickUp("starter-S"); hand.Wait(60);
        var joint = hand.Bench.Ports.Single(p => p.Socket == DesignSocket.Bottom); double reach = PartDimensions.Height(CraftDesignTests.Catalog["starter-S"]);
        foreach (double down in new[] { 0, reach * .5, reach * .9 })
        {
            hand.To(joint.Position - Vec3d.UnitY * down); Assert.True(hand.Bench.Snap.Fits);
            Assert.Equal("tank-S-long", hand.Bench.Snap.Where!.Parent);
        }
        // What is shown is exactly what is built.
        hand.Wait(40); var shown = hand.Bench.HeldParts.Single().Position - hand.Part("tank-S-long").Position; hand.Click();
        Assert.True((hand.Part("starter-S").Position - hand.Part("tank-S-long").Position - shown).Length < 1e-3);
    }

    [Fact]
    public void PlacingAndPickingUpNeverMakesTheRestOfTheCraftJump()
    {
        var hand = Rocket(); hand.Wait(90); Assert.Equal(0, hand.Bench.Placed.Min(p => p.Position.Y), 6);
        void Steady(Action act)
        {
            double before = hand.Part("command-S").Position.Y; act(); Assert.InRange(hand.Part("command-S").Position.Y - before, -.4, .4);
        }
        Steady(() => hand.Bench.PickUp("starter-S")); hand.Wait(90);
        // With an engine in hand the craft is hoisted so that there is room underneath.
        Assert.True(hand.Bench.Ports.Single(p => p.Socket == DesignSocket.Bottom).Position.Y > PartDimensions.Height(CraftDesignTests.Catalog["starter-S"]));
        hand.To(hand.Bench.Ports.Single(p => p.Socket == DesignSocket.Bottom).Position); Steady(() => hand.Click()); hand.Wait(120);
        Assert.Equal(0, hand.Bench.Placed.Min(p => p.Position.Y), 3);
    }

    [Fact]
    public void ABranchComesAwayWholeAndCancellingLeavesNoTrace()
    {
        var hand = Rocket(); var before = hand.Bench.Editor.Design; hand.Wait(90);
        hand.To(hand.Part("tank-S-long").Middle).Click(); Assert.Equal(["tank-S-long", "starter-S"], hand.Bench.Held!.Parts.Select(p => p.Id));
        Assert.Single(hand.Bench.Placed);
        hand.RightClick(); Assert.Null(hand.Bench.Held); Assert.Same(before, hand.Bench.Editor.Design); Assert.Equal(3, hand.Bench.Placed.Count);
        // Undo while holding means put it back, too.
        hand.Bench.PickUp("starter-S"); Assert.True(hand.Bench.Undo()); Assert.Same(before, hand.Bench.Editor.Design); Assert.Null(hand.Bench.Held);
        Assert.True(hand.Bench.Undo()); Assert.Equal(2, hand.Bench.Editor.Design.Parts.Count); Assert.True(hand.Bench.Redo());
        Assert.Equal(3, hand.Bench.Editor.Design.Parts.Count);
    }

    [Fact]
    public void DroppingAPartAwayFromTheCraftOrOnTheShelfThrowsItAwayButUndoBringsItBack()
    {
        var hand = Rocket(); hand.Wait(90); hand.Bench.PickUp("starter-S"); hand.To(new Vector2(1500, 120)).Click();
        Assert.Null(hand.Bench.Held); Assert.Equal(2, hand.Bench.Editor.Design.Parts.Count); Assert.Contains("Undo", hand.Said.Single());
        Assert.True(hand.Bench.Undo()); Assert.Equal(3, hand.Bench.Editor.Design.Parts.Count);
        hand.Bench.PickUp("tank-S-long"); hand.OverBin().Click(); Assert.Single(hand.Bench.Editor.Design.Parts); hand.Bench.Undo();
        // A near miss is not a throw.
        hand.Bench.Take("fin-S"); hand.Release(); hand.Bench.Symmetry = 1; hand.Wait(60); var engine = hand.Part("starter-S").Middle; hand.To(engine).Click();
        Assert.NotNull(hand.Bench.Held); Assert.Equal(HangarCue.Reject, hand.Cues[^1]);
        // Delete with an empty hand removes what the pointer is on.
        hand.Bench.Cancel(); hand.To(hand.Part("starter-S").Middle); Assert.Equal("starter-S", hand.Bench.Hovered); hand.Bench.Discard();
        Assert.Equal(2, hand.Bench.Editor.Design.Parts.Count);
    }

    [Fact]
    public void DraggingWorksAsWellAsClicking()
    {
        var hand = Rocket(); hand.Wait(90);
        // Straight off the shelf with the button held.
        hand.OverBin(); hand.Press(); hand.Bench.Take("chute-S"); hand.Wait(); hand.To(new Vector2(700, 300));
        hand.To(hand.Bench.Ports.Single(p => p.Socket == DesignSocket.Top).Position).Release();
        Assert.Null(hand.Bench.Held); Assert.Equal("command-S", hand.Node("chute-S").Parent);
        // And off the craft: the drag starts only after a few units, then ends where the button is let go.
        hand.Wait(90); var at = hand.Part("chute-S").Middle; hand.To(at).Press(); Assert.Null(hand.Bench.Held); hand.OverBin();
        Assert.NotNull(hand.Bench.Held); hand.Release(); Assert.Null(hand.Bench.Editor.Design.Find("chute-S"));
    }

    [Fact]
    public void ShiftClickCopiesABranchAndKeepsHandingOutMore()
    {
        var hand = new HangarHand().Stack("command-M").Stack("tank-M-long", "command-M"); hand.Bench.Symmetry = 2;
        hand.Bench.Take("radial-S"); hand.Release(); hand.Wait(60); hand.To(hand.Part("tank-M-long").ToHall(new(0, 4, 1.25))).Click();
        hand.Bench.Take("solid-S"); hand.Release(); hand.Wait(60); hand.To(hand.Bench.Ports.First(p => p.Socket == DesignSocket.Side).Position).Click();
        Assert.Equal(2, hand.Bench.Placed.Count(p => p.Part.Id == "solid-S")); Assert.Equal("radial-S", hand.Node("solid-S").Parent);
        // The booster stands level with the tank it is strapped to, not dangling at an odd height.
        hand.Wait(90); hand.To(hand.Part("radial-S").ToHall(new(.05, .1, 0))); hand.Bench.PickUp("radial-S", copy: true);
        Assert.Equal(2, hand.Bench.Held!.Parts.Count); Assert.Equal(6, hand.Bench.Placed.Count);
        hand.Wait(60); hand.To(hand.Part("tank-M-long").ToHall(new(1.25 * Math.Cos(1.2), 4, 1.25 * Math.Sin(1.2))));
        Assert.True(hand.Bench.Snap.Fits); hand.Press(shift: true).Release();
        Assert.NotNull(hand.Bench.Held); Assert.Equal(10, hand.Bench.Placed.Count);
        Assert.Equal(["radial-S", "solid-S", "radial-S~2", "solid-S~2"], hand.Bench.Editor.Design.Parts.Skip(2).Select(p => p.Id));
    }

    /// <summary>What is not installed is carried along unseen, and putting it down again brought the hangar to a stop.</summary>
    [Fact]
    public void ABranchWithAPartOfAModThatIsGoneCanBeMoved()
    {
        var design = new CraftDesign("old", "Old", [new("pod", "command-S"), new("drum", "tank-S-long", "pod"), new("ring", "warp-ring", "drum"), new("fin", "warp-fin", "drum", DesignSocket.Side, 0, .5, 4)]);
        var hand = new HangarHand(design); hand.Wait(60); hand.Mean("drum").Click(); Assert.NotNull(hand.Bench.Held); hand.Wait(60); hand.Mean(hand.Bench.Ports.First(p => p.Socket == DesignSocket.Bottom)); Assert.True(hand.Bench.Snap.Fits); hand.Click();
        Assert.Null(hand.Bench.Held); Assert.Equal(design.Parts, hand.Bench.Editor.Design.Parts); Assert.Equal(PartDimensions.Height(CraftDesignTests.Catalog["tank-S-long"]), hand.Bench.LastPlacedSize);
    }

    /// <summary>With a booster at a side separator the number of copies went up on the strip and nowhere else.</summary>
    [Fact]
    public void CopiesAreRefusedInWordsWhereASeparatorDecides()
    {
        var hand = new HangarHand().Stack("command-M").Stack("tank-M-long", "command-M"); hand.Bench.Symmetry = 2; hand.Bench.Take("radial-S"); hand.Release(); hand.Wait(60); hand.To(hand.Part("tank-M-long").Middle).Click();
        hand.Bench.Take("solid-S"); hand.Release(); hand.Wait(60); hand.Mean(hand.Bench.Ports.First(p => p.Socket == DesignSocket.Side)); Assert.True(hand.Bench.Snap.Fits); Assert.True(hand.Bench.OnSideSeparator); hand.Said.Clear();
        hand.Bench.CycleSymmetry(1); Assert.Contains("separator", Assert.Single(hand.Said)); Assert.Equal(2, hand.Bench.Symmetry); hand.Click(); Assert.Equal(2, hand.Bench.Placed.Count(p => p.Node == "solid-S"));
        hand.Bench.CycleSymmetry(1); Assert.Equal(3, hand.Bench.Symmetry);
    }

    [Fact]
    public void RefusalsAreExplainedAtThePointer()
    {
        var hand = Rocket(); hand.Wait(90); hand.Bench.Take("tank-M"); hand.Release(); hand.Wait(60);
        hand.To(hand.Bench.Ports.Single(p => p.Socket == DesignSocket.Top).Position);
        // The wall next to the joint would take it, so ask at the joint of something that never goes on a wall.
        hand.Bench.Cancel(); hand.Bench.Take("starter-M"); hand.Release(); hand.Wait(60);
        hand.To(hand.Bench.Ports.Single(p => p.Socket == DesignSocket.Bottom).Position);
        Assert.False(hand.Bench.Snap.Fits); Assert.Contains("adapter", hand.Bench.Snap.Refusal, StringComparison.OrdinalIgnoreCase); hand.Click();
        Assert.NotNull(hand.Bench.Held); Assert.Contains("adapter", hand.Said[^1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HeldStacksJoinWithWhicheverEndFits()
    {
        // A capsule on a tank, picked up by the capsule, still stands on an adapter by its lower end.
        var editor = new CraftEditor(CraftDesignTests.Catalog);
        foreach (var r in new[] { editor.Add("tank-M"), editor.Add("adapter-S-M", new("tank-M", DesignSocket.Top)) }) Assert.True(r.Ok, r.Message);
        DesignPart[] upper = [new("pod", "command-S"), new("drum", "tank-S", "pod"), new("gear", "gear-S", "drum")]; var held = new HeldBranch(upper);
        Assert.Null(editor.Check(held, new("adapter-S-M", DesignSocket.Top)));
        var placed = editor.SetDown(held, new("adapter-S-M", DesignSocket.Top)); Assert.True(placed.Ok, placed.Message);
        Assert.Equal("adapter-S-M", editor.Design.Find("gear")!.Parent); Assert.Equal((string?)"gear", editor.Design.Find("drum")!.Parent);
        Assert.True(editor.Compiled.CanFly, string.Join(" ", editor.Issues.Select(i => i.Message)));
        Assert.NotNull(editor.Check(held, new("tank-M", DesignSocket.Bottom)));
    }

    /// <summary>Holding shift while putting something down hands out a copy of all of it, also when it was turned round to fit.</summary>
    [Fact]
    public void ACopyOfWhatWasJustMovedHasEveryPartOfIt()
    {
        // Two tanks and a gyroscope below the pod, taken off by the upper tank and set down on top of the pod by their lower end.
        var hand = new HangarHand().Stack("probe-S").Stack("tank-S", "probe-S").Stack("wheel-S", "tank-S"); hand.Wait(90);
        hand.Bench.PickUp("tank-S", copy: false); Assert.Equal(2, hand.Bench.Held!.Parts.Count); hand.Wait(60);
        hand.To(hand.Bench.Ports.Single(p => p.Socket == DesignSocket.Top).Position); Assert.True(hand.Bench.Snap.Fits, hand.Bench.Snap.Refusal); hand.Press(shift: true).Release();
        Assert.Equal(("probe-S", "wheel-S"), (hand.Node("wheel-S").Parent, hand.Node("tank-S").Parent)); Assert.Equal(2, hand.Bench.Held!.Parts.Count);
    }

    [Fact]
    public void MovingAPartKeepsHandMadeStaging()
    {
        var hand = Rocket(); hand.Stack("chute-S", "command-S", DesignSocket.Top); var editor = hand.Bench.Editor;
        Assert.True(editor.SetStages([["chute-S"], ["starter-S"]]).Ok);
        var held = editor.Lift("starter-S")!; Assert.Single(editor.Stages); Assert.True(editor.SetDown(held, new("tank-S-long")).Ok);
        Assert.Equal([["chute-S"], ["starter-S"]], editor.Stages.Select(s => s.ToArray()));
        Assert.True(editor.Undo()); Assert.Null(editor.Design.Stages);
    }

    [Fact]
    public void KeysNudgeAPlacementUntilThePointerMovesOn()
    {
        var hand = Rocket(); hand.Bench.Symmetry = 1; hand.Bench.Take("fin-S"); hand.Release(); hand.Wait(60);
        hand.To(hand.Part("tank-S-long").ToHall(new(0, 2, .625))); var first = hand.Bench.Snap.Where!;
        Assert.True(hand.Bench.Nudge(1, 0)); hand.Wait(3); Assert.Equal((first.Angle + 15) % 360, hand.Bench.Snap.Where!.Angle, 6);
        Assert.True(hand.Bench.Nudge(0, 2)); hand.Wait(3); Assert.Equal(first.Height + .2, hand.Bench.Snap.Where!.Height, 6);
        hand.To(hand.Part("tank-S-long").ToHall(new(0, 1, .625))); Assert.NotEqual(first.Height + .2, hand.Bench.Snap.Where!.Height, 3);
        hand.Bench.Cancel(); Assert.False(hand.Bench.Nudge(1, 0));
    }

    [Theory, InlineData("charabanc"), InlineData("lunar-ferry"), InlineData("dray-horse"), InlineData("switchboard"), InlineData("long-letter")]
    public void EveryPartOfAStockCraftCanBeLiftedAndPutBackWhereItWas(string id)
    {
        var design = TestWorld.Content.Get<CraftDesign>("crafts", id); var hand = new HangarHand(design); hand.Wait(30);
        foreach (var part in design.Parts)
        {
            hand.Bench.PickUp(part.Id); hand.Wait(3); hand.Bench.Cancel(); hand.Wait(2); Assert.Same(design, hand.Bench.Editor.Design);
            if (part.Parent is null) continue;
            var held = hand.Bench.Editor.Lift(part.Id)!;
            var back = hand.Bench.Editor.SetDown(held, new(part.Parent, part.At, part.Angle, part.Height, part.Symmetry));
            Assert.True(back.Ok, back.Message);
            Assert.Equal(design.Parts.ToHashSet(), hand.Bench.Editor.Design.Parts.ToHashSet());
        }
    }
}
