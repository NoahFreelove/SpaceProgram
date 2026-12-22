using System;
using System.IO;
using System.Linq;
using Game.Core.Content;
using Game.Craft;
using Xunit;

namespace Game.Tests;

public sealed class ContentDatabaseTests : IDisposable
{
    private readonly string _mods = Directory.CreateTempSubdirectory("spaceprogram-mods-").FullName;
    public void Dispose() => Directory.Delete(_mods, true);
    private void Write(string path, string text)
    { string full = Path.Combine(_mods, path); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, text); }
    private ContentDatabase Load() => ContentDatabase.LoadDefault(_mods);

    [Fact]
    public void ShippedContentHasNoIssues()
    {
        var content = ContentDatabase.LoadDefault();
        Assert.Empty(content.Issues);
        Assert.NotEmpty(new Game.Core.Vehicles.PartCatalog(content).Parts);
    }

    [Fact]
    public void AModCanAddReplacePatchAndRemove()
    {
        Write("a/pack.json", """{ "id": "a", "name": "A", "version": "1" }""");
        Write("a/parts/mine.json", """
            [ { "id": "tank-huge", "name": "Huge", "kind": "Tank", "top": "XL", "bottom": "XL", "dryMassKg": 9000, "fuelKg": 90000 },
              { "id": "tank-S", "$patch": true, "fuelKg": 2500 },
              { "id": "gear-XL", "$remove": true } ]
            """);
        var content = Load();
        Assert.Empty(content.Issues);
        Assert.Equal(90000, content.Get<PartDefinition>("parts", "tank-huge").FuelKg);
        var patched = content.Get<PartDefinition>("parts", "tank-S");
        Assert.Equal((2500, 400), (patched.FuelKg, patched.DryMassKg));
        Assert.Null(content.Find("parts", "gear-XL"));
        Assert.Equal("a", content.Find("parts", "tank-S")!.PackId);
    }

    [Fact]
    public void TwoModsCanWorkOnTheSameList()
    {
        Write("a/pack.json", """{ "id": "a", "name": "A", "version": "1" }""");
        Write("a/systems/sol.json", """
            { "id": "sol", "$patch": true, "root": { "children": {
              "$append": [ { "name": "Crouton", "mu": 1e9, "radius": 40000, "orbit": { "a": 4.6e10, "e": 0.01, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] } } }
            """);
        Write("b/pack.json", """{ "id": "b", "name": "B", "version": "1" }""");
        Write("b/systems/sol.json", """
            { "id": "sol", "$patch": true, "root": { "children": {
              "$items": { "Terra": { "children": {
                "$append": [ { "name": "Biscuit", "mu": 1e7, "radius": 9000, "orbit": { "a": 4e6, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] } } },
              "$remove": [ "Hush" ] } } }
            """);
        var content = Load(); Assert.Empty(content.Issues);
        var system = content.Get<Game.Core.Flight.WorldDefinition>("systems", "sol").Build();
        Assert.Equal("Sun", system["Crouton"].Parent!.Name); Assert.Equal("Terra", system["Biscuit"].Parent!.Name); Assert.Equal("Terra", system["Luna"].Parent!.Name);
        Assert.DoesNotContain(system.Bodies, b => b.Name == "Hush");
    }

    [Theory]
    [InlineData("""{ "$append": "one" }""", "$append needs a list")]
    [InlineData("""{ "$add": [ 1 ] }""", "\"$add\" is not one of them")]
    [InlineData("""{ "$remove": [ "Nowhere" ] }""", "no item \"Nowhere\"")]
    [InlineData("""{ "$items": [ 1 ] }""", "$items needs an object")]
    public void AMistakenListEditIsExplained(string edit, string expected)
    {
        Write("a/pack.json", """{ "id": "a", "name": "A", "version": "1" }""");
        Write("a/systems/sol.json", $$"""{ "id": "sol", "$patch": true, "root": { "children": {{edit}} } }""");
        var content = Load(); Assert.Contains(expected, Assert.Single(content.Issues).Message, StringComparison.Ordinal);
        Assert.Contains(content.Get<Game.Core.Flight.WorldDefinition>("systems", "sol").Build().Bodies, b => b.Name == "Luna");
    }

    [Fact]
    public void ListEditsKeepTheirOrder() => Assert.Equal("""["z","a","C","d","e"]""", ContentDatabase.MergePatch(
        System.Text.Json.Nodes.JsonNode.Parse("""["a","b","C"]"""),
        System.Text.Json.Nodes.JsonNode.Parse("""{ "$append": ["d","e"], "$prepend": ["z"], "$remove": ["b"] }"""))!.ToJsonString());

    [Fact]
    public void ABrokenModIsReportedWithoutBreakingTheGame()
    {
        Write("bad/pack.json", """{ "id": "bad", "name": "Bad", "version": "1" }""");
        Write("bad/parts/broken.json", "{ nope");
        Write("bad/parts/typo.json", """{ "id": "x", "name": "X", "kind": "Tank", "top": "S", "bottom": "S", "dryMass": 5 }""");
        Write("orphan/pack.json", """{ "id": "orphan", "name": "O", "version": "1", "dependencies": ["missing"] }""");
        var content = Load();
        var catalog = new Game.Core.Vehicles.PartCatalog(content);
        Assert.True(catalog.TryGet("tank-S", out _));
        Assert.Contains(content.Issues, i => i.PackId == "bad" && i.Path.EndsWith("broken.json", StringComparison.Ordinal));
        Assert.Contains(content.Issues, i => i.PackId == "bad" && i.Message.Contains("dryMass", StringComparison.Ordinal));
        Assert.Contains(content.Issues, i => i.PackId == "orphan");
    }

    [Fact]
    public void DependenciesLoadFirstAndLastPackWinsAssets()
    {
        Write("a/pack.json", """{ "id": "zeta", "name": "Z", "version": "1" }""");
        Write("a/assets/note.txt", "zeta");
        Write("b/pack.json", """{ "id": "alpha", "name": "A", "version": "1", "dependencies": ["zeta"] }""");
        Write("b/assets/note.txt", "alpha");
        var content = Load();
        Assert.Equal(["core", "zeta", "alpha"], content.Packs.Select(p => p.Manifest.Id));
        Assert.Equal("alpha", File.ReadAllText(content.ResolveAsset("note.txt")!));
        Assert.Null(content.ResolveAsset("../pack.json"));
    }
}
