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
