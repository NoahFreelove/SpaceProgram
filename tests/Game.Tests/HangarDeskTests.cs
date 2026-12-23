using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Client;
using Game.Client.Screens.Hangar;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Silk.NET.Input;
using Xunit;

namespace Game.Tests;

/// <summary>Everything in the hangar that is not the bench: shelf, figures, stage list, files and preflight.</summary>
public sealed class HangarDeskTests : IDisposable
{
    private static PartCatalog Parts => CraftDesignTests.Catalog;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "hangar-tests-" + Guid.NewGuid().ToString("N"));
    private CraftLibrary Library => new(_folder, TestWorld.Content);
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private static readonly CraftDesign Capsule = new("capsule", "Capsule", [new("pod", "command-S")]);
    private static readonly CraftDesign Rocket = new("rocket", "Little Rocket",
    [
        new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top), new("split", "decoupler-S", "pod"),
            new("tank", "tank-S-long", "split"), new("engine", "starter-S", "tank"),
        new("fin", "fin-S", "tank", DesignSocket.Side, 0, .6, 4),
    ]);

    // ---- the shelf -------------------------------------------------------------

    [Fact]
    public void EveryPartIsOnExactlyOneShelfAndHasSomethingToSay()
    {
        var shelves = Enum.GetValues<PartCategory>().SelectMany(c => Catalogue.Find(Parts.Parts, new(c))).ToArray();
        Assert.Equal(Parts.Parts.Count, shelves.Length); Assert.Equal(Parts.Parts.Count, shelves.Distinct().Count());
        foreach (var part in Parts.Parts)
        {
            Assert.False(string.IsNullOrWhiteSpace(PartFacts.KeyFigure(part)), part.Id); Assert.InRange(PartFacts.Details(part).Count, 3, 12);
            Assert.All(PartFacts.Details(part), row => Assert.False(row.Value.Contains("NaN") || row.Value.Contains('∞') || row.Value.Length == 0,
                $"{part.Id}: {row.Label} {row.Value}"));
        }
    }

    [Theory]
    [InlineData("chute", PartKind.Parachute)]
    [InlineData("booster", PartKind.SolidBooster)]
    [InlineData("srb", PartKind.SolidBooster)]
    [InlineData("gyro", PartKind.ReactionWheel)]
    [InlineData("lander leg", PartKind.LandingLeg)]
    [InlineData("vacuum engine", PartKind.Engine)]
    public void WordsPeopleTypeLeadToTheRightPart(string words, PartKind kind) => Assert.Equal(kind, Catalogue.Find(Parts.Parts, new(Search: words))[0].Kind);

    [Fact]
    public void FindingAPartByItsNamePutsItFirst()
    {
        foreach (var part in Parts.Parts) Assert.Equal(part.Name, Catalogue.Find(Parts.Parts, new(Search: part.Name))[0].Name);
        Assert.Empty(Catalogue.Find(Parts.Parts, new(Search: "trebuchet")));
    }

    [Fact]
    public void FiltersNarrowAndSortsSort()
    {
        var medium = Catalogue.Find(Parts.Parts, new(PartCategory.Tanks, PartSize.M)); Assert.NotEmpty(medium);
        Assert.All(medium, p => Assert.Equal(PartSize.M, p.Bottom));
        // An adapter is wanted from either end.
        Assert.Contains(Parts["adapter-S-M"], Catalogue.Find(Parts.Parts, new(Size: PartSize.S)));
        Assert.Contains(Parts["adapter-S-M"], Catalogue.Find(Parts.Parts, new(Size: PartSize.M)));
        var byMass = Catalogue.Find(Parts.Parts, new(Sort: PartSort.Mass)).Select(PartFacts.WetMass).ToArray(); Assert.Equal(byMass.Order(), byMass);
        var byCost = Catalogue.Find(Parts.Parts, new(Sort: PartSort.Cost)).Select(p => p.Cost).ToArray(); Assert.Equal(byCost.Order(), byCost);
        var engines = Catalogue.Find(Parts.Parts, new(PartCategory.Engines)); var tags = Catalogue.Tags(engines); Assert.Contains("Vacuum", tags);
        Assert.Contains("Solid", tags);
        foreach (string tag in tags) Assert.InRange(Catalogue.Find(Parts.Parts, new(PartCategory.Engines, Tag: tag)).Count, 1, engines.Count - 1);
    }

    [Fact]
    public void EveryPartCanBePainted()
    {
        // One of each kind; the rest differ only in size.
        foreach (var part in Parts.Parts.GroupBy(p => p.Kind).Select(g => g.First()))
        {
            var picture = PartPainter.Paint(part, 48); int covered = 0; for (int i = 3; i < picture.Length; i += 4) if (picture[i] > 128) covered++;
            Assert.True(covered > 48 * 48 / 60, $"{part.Id} covers {covered} pixels");
        }
    }

    // ---- figures ------------------------------------------------------------------

    [Fact]
    public void FiguresAgreeWithTheEditorAndChangeWithThePlace()
    {
        var editor = new CraftEditor(Parts, Rocket); var craft = editor.Compiled.Assembly!;
        Ground terra = new("Terra", editor.SurfaceGravity, 1), luna = new("Luna", 1.62, 0);
        var pad = CraftFigures.Of(craft, terra, false); Assert.Equal(editor.Stats!.LaunchTwr, pad.LaunchTwr, 9);
        Assert.Equal(editor.Stats.DeltaVSeaLevel, pad.DeltaV, 6);
        var high = CraftFigures.Of(craft, terra, true); Assert.Equal(editor.Stats.DeltaVVacuum, high.DeltaV, 6); Assert.Equal(pad.LaunchTwr, high.LaunchTwr);
        // Without air there is only one answer, and the craft is far lighter.
        var moon = CraftFigures.Of(craft, luna, false); Assert.Equal(high.DeltaV, moon.DeltaV, 6); Assert.True(moon.LaunchTwr > pad.LaunchTwr * 5);
        Assert.Equal(pad.LaunchTwr, pad.Stages.First(s => s.DeltaV > 0).Twr);
    }

    /// <summary>What the hangar says about standing on another world is what the engines give there in flight. Rust has a fourteenth of Terra's air.</summary>
    [Fact]
    public void ThrustIsReckonedInTheAirOfTheWorldItStandsOn()
    {
        var design = new CraftDesign("ascender", "Ascender", [new("pod", "command-S"), new("tank", "tank-S", "pod"), new("engine", "vacuum-S", "tank")]);
        var loadout = new PartCatalog(TestWorld.Content).Build(design); var system = TestWorld.World.Build(); var craft = loadout.Assembly;
        loadout.AdvanceStage(loadout.RemainingStages[0]);
        foreach (var ground in Ground.Of(system, "Terra"))
        {
            var body = system[ground.Name]; double air = Game.Core.World.BodyInfo.SurfacePressureAtm(body), weight = loadout.MassKg * ground.Gravity;
            Assert.Equal(loadout.ThrustAt(1, air) / weight, CraftFigures.Of(craft, ground, vacuum: false).LaunchTwr, 6);
            Assert.Equal(loadout.PlanStages(air)[0].DeltaVSeaLevel, CraftFigures.Of(craft, ground, vacuum: false).DeltaV, 6);
        }
    }

    [Fact]
    public void FiguresStayWithTheirStageWhenAnotherIsEmpty()
    {
        var editor = new CraftEditor(Parts, Rocket); Assert.True(editor.SetStages([[], ["engine"], ["split"], ["chute"]]).Ok);
        var figures = CraftFigures.Of(editor.Compiled.Assembly!, new("Terra", 9.80665, 1), true);
        Assert.Equal(1, figures.Stages.Single(s => s.DeltaV > 100).Index);
    }

    [Fact]
    public void ThrustPointsUpThroughTheMiddleOfASymmetricCraft()
    {
        var (at, push) = CraftFigures.LiftOff(new CraftEditor(Parts, TestWorld.Content.Get<CraftDesign>("crafts", "lunar-ferry")).Compiled)!.Value;
        Assert.InRange(Math.Sqrt(at.X * at.X + at.Z * at.Z), 0, 1e-6); Assert.True((push - Vec3d.UnitY).Length < 1e-9);
        Assert.Null(CraftFigures.LiftOff(new CraftEditor(Parts, Capsule).Compiled));
    }

    // ---- stages ----------------------------------------------------------------------

    [Fact]
    public void DroppingOnAStageJoinsItAndDroppingBetweenMakesANewOne()
    {
        // As drawn: the last stage on top.
        StageCard[] cards = [new(2, 100, 170), new(1, 178, 248), new(0, 256, 326)];
        Assert.Equal(new StageDrop(3, true), StageDrop.Find(cards, 90, true));
        Assert.Equal(new StageDrop(2, false), StageDrop.Find(cards, 135, true));
        Assert.Equal(new StageDrop(2, true), StageDrop.Find(cards, 174, true));
        Assert.Equal(new StageDrop(0, false), StageDrop.Find(cards, 290, true));
        Assert.Equal(new StageDrop(0, true), StageDrop.Find(cards, 400, true)); Assert.Null(StageDrop.Find([], 100, true));
        // A whole stage never joins another by being dropped on it.
        for (float y = 80; y < 350; y += 3) Assert.True(StageDrop.Find(cards, y, false)!.Value.Between);

        var editor = new CraftEditor(Parts, Rocket); Assert.True(editor.SetStages([["engine"], ["split"], ["chute"]]).Ok);
        Assert.True(new StageDrop(3, true).Apply(editor, 0)!.Ok); Assert.Equal(["split", "chute", "engine"], editor.Stages.Select(s => s.Single()));
        Assert.Null(new StageDrop(3, true).Apply(editor, 2));
        Assert.True(new StageDrop(0, true).Apply(editor, 2)!.Ok); Assert.Equal(["engine", "split", "chute"], editor.Stages.Select(s => s.Single()));
        Assert.True(new StageDrop(1, false).Apply(editor, "chute").Ok);
        Assert.Equal(["split", "chute"], editor.Stages[1].Order(StringComparer.Ordinal).Reverse());
    }

    /// <summary>The line of thrust drawn in the hall has to be that of the engines that burn on the pad, and one in no stage burns from the start.</summary>
    [Fact]
    public void TheLineOfThrustIsThatOfTheEnginesThatBurnAtLiftOff()
    {
        foreach (var design in PartCatalog.StockCrafts(TestWorld.Content))
        {
            var staged = new CraftEditor(Parts, design).Stages; var engines = design.Parts.Where(p => Parts.Find(p.Part) is { HasEngine: true }).Select(p => p.Id).ToArray();
            foreach (string? loose in engines.Prepend(null))
            {
                var made = DesignCompiler.Compile(design with { Stages = staged.Select(s => (IReadOnlyList<string>)s.Where(p => p != loose).ToArray()).Where(s => s.Count > 0).ToArray() }, Parts); if (!made.CanFly) continue;
                var craft = new CraftLoadout(made.Blueprint!); while (craft.HasNextStage && craft.RemainingStages[0].ArmEngineGroupIds.Count == 0) craft.AdvanceStage(craft.RemainingStages[0]); if (craft.HasNextStage) craft.AdvanceStage(craft.RemainingStages[0]);
                var live = craft.ActiveEngines.ToArray(); if (live.Length == 0) continue; double all = 0; Vec3d at = Vec3d.Zero;
                foreach (var e in live) { double thrust = craft.Assembly.DefinitionAt(e.Index).ThrustNewtons; all += thrust; at += craft.Assembly.Poses[e.Index].Position * thrust; }
                Assert.True((CraftFigures.LiftOff(made)!.Value.At - at / all).Length < 1e-6, $"{design.Name} without {loose ?? "nothing"} in a stage");
            }
        }
    }

    [Fact]
    public void StagesCarryTheNumbersOfTheFlightDisplay()
    {
        foreach (var design in PartCatalog.StockCrafts(TestWorld.Content))
        {
            var editor = new CraftEditor(Parts, design); int presses = editor.Compiled.Blueprint!.Stages.Count;
            // The first press has the highest number and the last one is 0, with one entry for every stage that does something.
            Assert.Equal(Enumerable.Range(0, presses).Reverse(), Enumerable.Range(0, editor.Stages.Count).Select(editor.StageNumber).OfType<int>());
            // Its first entry is the craft waiting on the pad.
            var display = StageAnalysis.Stages(Parts.Build(design)).Skip(1).ToArray(); int next = 0;
            for (int i = 0; i < editor.Stages.Count; i++)
            {
                if (editor.StageNumber(i) is not { } number) continue;
                var marks = StageMarks.Of(editor.Stages[i].Select(id => (Parts[design.Find(id)!.Part], editor.Compiled.NodeOf.Count(n => n.Value == id))));
                Assert.Equal(display[next].Index, number); Assert.Equal(display[next].Steps.Select(x => x.Parts.Count), marks.Select(m => m.Parts)); next++;
            }
        }
        var gap = new CraftEditor(Parts, Rocket); Assert.True(gap.SetStages([["engine"], [], ["split"], ["chute"]]).Ok);
        Assert.Equal([2, null, 1, 0], Enumerable.Range(0, 4).Select(gap.StageNumber));
    }

    [Fact]
    public void AStageIsDescribedByWhatItDoes()
    {
        IReadOnlyList<StageMark> Of(params (string Part, int Copies)[] items) => StageMarks.Of(items.Select(i => (Parts[i.Part], i.Copies)));
        var release = Of(("starter-M", 1), ("radial-M", 2)); Assert.Equal([new(PartKind.RadialDecoupler, 2), new(PartKind.Engine, 1)], release);
        Assert.Equal("Release boosters", StageMarks.Name(release)); Assert.Equal("Separate", StageMarks.Name(Of(("starter-S", 1), ("decoupler-S", 1))));
        Assert.Equal([new StageMark(PartKind.SolidBooster, 4)], Of(("solid-M", 4)));
        Assert.Equal([new StageMark(PartKind.Engine, 3)], Of(("solid-M", 2), ("heavy-L", 1)));
        Assert.Equal("Ignition", StageMarks.Name(Of(("solid-M", 4)))); Assert.Equal("Open parachutes", StageMarks.Name(Of(("chute-S", 1))));
        Assert.Equal("Jettison fairing", StageMarks.Name(Of(("fairing-M", 1)))); Assert.Equal("Empty", StageMarks.Name([]));
    }

    [Fact]
    public void WeightIsReckonedAtTheLaunchSiteUnlessAskedOtherwise()
    {
        var grounds = Ground.Of(TestWorld.World.Build(), TestWorld.World.Site().Body); Assert.Equal("Terra", grounds[0].Name);
        Assert.Equal(9.8, grounds[0].Gravity, 1);
        Assert.Contains(grounds, g => g.Name == "Luna" && !g.HasAir); Assert.Equal(grounds.Count, grounds.Select(g => g.Name).Distinct().Count());
    }

    // ---- files -------------------------------------------------------------------------

    [Fact]
    public void ACraftComesBackFromItsFileExactlyAsItWas()
    {
        var library = Library; Assert.Empty(library.Own()); string file = library.Save(Rocket with { Name = "Über Rocket / 2" });
        Assert.Equal("über-rocket-2", file); Assert.True(library.Exists(file));
        var entry = library.Own().Single(); Assert.Equal(("Über Rocket / 2", file, false), (entry.Name, entry.File, entry.Stock));
        Assert.Equal(Rocket.Parts, entry.Design!.Parts);
        library.Save(entry.Design with { Description = "Changed" }); Assert.Equal("Changed", library.Own().Single().Design!.Description);
        library.Delete(entry); Assert.Empty(library.Own());
        Assert.All(new[] { "", "///", "..", "../../etc/passwd", new string('x', 300) }, name =>
            Assert.Matches("^[a-z][a-z-]{0,59}$", CraftLibrary.FileFor(name)));
    }

    [Fact]
    public void ReadyMadeCraftAreListedButCannotBeDeletedAndDamagedFilesAreShownLast()
    {
        var library = Library; library.Save(Rocket); File.WriteAllText(Path.Combine(_folder, "broken.json"), "{ \"name\":");
        File.WriteAllText(Path.Combine(_folder, "other.json"), "[]");
        var own = library.Own(); Assert.Equal(3, own.Count); Assert.Null(own[0].Problem); Assert.All(own.Skip(1), e => Assert.NotNull(e.Problem));
        var stock = library.Stock(); Assert.NotEmpty(stock); Assert.All(stock, e => Assert.True(e.Stock)); library.Delete(stock[0]);
        Assert.Equal(stock.Count, library.Stock().Count);
    }

    /// <summary>One bad file must not keep the player from the others, whatever is missing from it.</summary>
    [Theory]
    [InlineData("{\"name\":\"X\",\"parts\":[{\"part\":\"command-S\"}]}")]
    [InlineData("{\"name\":\"X\",\"parts\":[{\"id\":\"a\"}]}")]
    [InlineData("{\"name\":\"X\",\"parts\":[null]}")]
    [InlineData("{\"name\":\"X\",\"parts\":[{\"id\":\"a\",\"part\":\"command-S\"}],\"stages\":[null]}")]
    [InlineData("{\"name\":\"X\",\"parts\":[{\"id\":\"a\",\"part\":\"command-S\"}],\"stages\":[[null]]}")]
    public void ACraftFileWithAHoleInItIsShownAsDamaged(string text)
    {
        var library = Library; library.Save(Rocket); File.WriteAllText(Path.Combine(_folder, "x.json"), text); File.WriteAllText(Path.Combine(_folder, ".sandbox.json"), $"{{\"design\":{text}}}");
        var own = library.Own(); Assert.Equal(2, own.Count); Assert.Null(own[0].Problem); Assert.NotNull(own[1].Problem); Assert.Null(own[1].Design); Assert.Null(library.LoadDraft("sandbox"));
    }

    [Fact]
    public void WorkInProgressIsKeptPerWorkspaceAndOutOfTheBrowser()
    {
        var library = Library; Assert.Null(library.LoadDraft("sandbox")); library.SaveDraft("sandbox", new(Rocket, "little-rocket", true));
        library.SaveDraft("career", new(Capsule));
        var back = library.LoadDraft("sandbox")!; Assert.Equal(("little-rocket", true), (back.File, back.Changed));
        Assert.Equal(Rocket.Parts, back.Design.Parts);
        Assert.Equal("Capsule", library.LoadDraft("career")!.Design.Name); Assert.Empty(library.Own());
        foreach (string damage in new[] { "", "{", "null", "{}", "{\"design\":{}}" })
        {
            File.WriteAllText(Path.Combine(_folder, ".sandbox.json"), damage); Assert.Null(library.LoadDraft("sandbox"));
        }
    }

    // ---- preflight ------------------------------------------------------------------------

    private static IReadOnlyList<PreflightNote> Check(CraftDesign design, HangarRequest? request = null)
    { var editor = new CraftEditor(Parts, design); return Preflight.Check(design, editor.Compiled, editor.Stats, Parts, request ?? new()); }

    [Fact]
    public void OnlyWhatCannotFlyIsHeldBack()
    {
        Assert.Contains(Check(CraftDesign.Empty()), n => n.Blocks);
        // No engine and no parachute are silly, not impossible.
        var capsule = Check(Capsule); Assert.NotEmpty(capsule); Assert.DoesNotContain(capsule, n => n.Blocks);
        var heavy = new CraftDesign("heavy", "Heavy", [new("pod", "command-M"), new("tank", "tank-M-long", "pod"), new("engine", "vacuum-M", "tank")]); bool Weight(PreflightNote n) => !n.Blocks && n.Text.Contains("thrust", StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Check(heavy, new() { Launch = (_, _) => { } }), Weight);
        // The sandbox does not know yet where it goes; its start screen reckons with the weight there.
        Assert.DoesNotContain(Check(heavy), Weight); Assert.True(new Game.Client.Screens.Start.StartChoice(TestWorld.Content, Parts.Build(heavy), null).Verdict(StartWay.Pad, true) is { Bad: true });
        foreach (var stock in PartCatalog.StockCrafts(TestWorld.Content)) Assert.DoesNotContain(Check(stock), n => n.Blocks);
    }

    [Fact]
    public void MissingPartsAndMoneyAreExplainedInWords()
    {
        var locked = Check(Rocket, new() { Availability = p => p.HasEngine ? (false, "Needs the propulsion laboratory.") : (true, null) });
        var note = locked.Single(n => n.Blocks); Assert.Contains("propulsion laboratory", note.Text);
        Assert.Contains(Parts["starter-S"].Name, note.Text); Assert.Equal("engine", note.PartId);
        double cost = new CraftEditor(Parts, Rocket).Stats!.Cost; Assert.DoesNotContain(Check(Rocket, new() { Funds = cost }), n => n.Blocks);
        Assert.Contains(Check(Rocket, new() { Funds = cost - 1 }), n => n.Blocks);
    }

    // ---- keys and view ----------------------------------------------------------------------

    [Fact]
    public void HangarAndFlightKeysDoNotGetInEachOthersWay()
    {
        var keys = new KeyMap(new GameSettings()); Assert.False(keys.HasConflicts);
        Assert.Equal(GameAction.HangarSymmetry, keys.HangarActionFor(Key.X, false)); Assert.Equal(GameAction.ThrottleCut, keys.ActionFor(Key.X));
        Assert.Equal(GameAction.HangarSave, keys.HangarActionFor(Key.S, true));
        Assert.Equal(GameAction.HangarLower, keys.HangarActionFor(Key.S, false)); Assert.Null(keys.HangarActionFor(Key.X, true));
        Assert.Equal("Ctrl+Z", keys.NameOf(GameAction.HangarUndo));
        Assert.All(KeyMap.Actions.Where(a => !a.Hangar), a =>
            Assert.Null(keys.HangarActionFor(a.Default, false) is { } same && same == a.Action ? same : null));
    }

    [Fact]
    public void AHullGoesAroundEverything()
    {
        var random = new Random(5);
        var points = Enumerable.Range(0, 200).Select(_ => new Vector2(random.NextSingle() * 100, random.NextSingle() * 60)).ToArray();
        var hull = PartOutline.Hull(points);
        Assert.InRange(hull.Length, 4, 40);
        for (int i = 0; i < hull.Length; i++)
        {
            Vector2 a = hull[i], b = hull[(i + 1) % hull.Length];
            Assert.All(points, p => Assert.True((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X) > -1e-2));
        }
    }

    [Fact]
    public void TheViewStepsBackAsTheCraftGrowsButLeavesAChosenViewAlone()
    {
        bool Shows(HangarHand hand, double height) => hand.Bench.Lens.TryProject(Vec3d.UnitY * height, out var at) && at.Y is > 0 and < 900;
        var hand = new HangarHand().Stack("command-S").Stack("decoupler-S", "command-S").Stack("tank-S-long", "decoupler-S").Stack("starter-S",
            "tank-S-long");
        hand.Wait(90);
        Assert.True(Shows(hand, hand.Bench.TopOfCraft) && Shows(hand, 0));
        // Moving in on a fin and then picking something up must not throw the view back out.
        hand.Bench.LookAt("starter-S"); hand.Wait(90); double near = hand.Bench.Camera.Distance; hand.Bench.Take("fin-S"); hand.Release();
        hand.Wait(60); Assert.Equal(near, hand.Bench.Camera.Distance);
        hand.Bench.Cancel(); hand.Bench.FrameAll(); hand.Wait(90); Assert.True(Shows(hand, hand.Bench.TopOfCraft));
    }
}
