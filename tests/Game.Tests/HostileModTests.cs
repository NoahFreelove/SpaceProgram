using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Mods that are wrong in every way we know of. Whatever they do is said about them, and the game carries on.</summary>
public abstract class HostileMods : IDisposable
{
    protected string Mods { get; } = Directory.CreateTempSubdirectory("spaceprogram-hostile-").FullName;
    public void Dispose()
    {
        Unlock(new(Mods)); Directory.Delete(Mods, true); GC.SuppressFinalize(this);
        // Some of these mods lock their own folders.
        static void Unlock(DirectoryInfo folder)
        {
            if (folder.LinkTarget is not null) return; if (!OperatingSystem.IsWindows()) folder.UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            foreach (var inner in folder.EnumerateDirectories()) Unlock(inner);
        }
    }

    protected string At(string path) { string full = Path.Combine(Mods, path); Directory.CreateDirectory(Path.GetDirectoryName(full)!); return full; }
    protected void Write(string path, string text) => File.WriteAllText(At(path), text);
    /// <summary>A mod called <c>bad</c>, or another name, with one file in it.</summary>
    protected void Mod(string file, string json, string id = "bad")
    { if (!File.Exists(At($"{id}/pack.json"))) Write($"{id}/pack.json", $$"""{ "id": "{{id}}", "name": "{{id}}", "version": "1" }"""); Write($"{id}/{file}", json); }

    /// <summary>Runs something that must neither throw nor take long.</summary>
    protected static T Soon<T>(Func<T> work, double seconds = 20)
    {
        var task = Task.Factory.StartNew(work, TaskCreationOptions.LongRunning);
        Assert.True(Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds))).Result == task, $"still busy after {seconds} s");
        return task.GetAwaiter().GetResult();
    }
    protected ContentDatabase Load() => Soon(() => ContentDatabase.LoadDefault(Mods));

    protected static ContentIssue Problem(ContentDatabase content, string text, string pack = "bad")
    {
        var issue = content.Issues.FirstOrDefault(i => i.PackId == pack && (i.Path + " " + i.Message).Contains(text, StringComparison.OrdinalIgnoreCase));
        Assert.True(issue is not null, $"Nobody was told about \"{text}\". Said: {string.Join(" | ", content.Issues.Select(i => $"[{i.PackId}] {i.Path}: {i.Message}"))}"); return issue!;
    }
    /// <summary>What the menu and the sandbox do with the content.</summary>
    protected static void Playable(ContentDatabase content)
    {
        var session = new FlightSession(content, content.Get<WorldDefinition>("systems", "sol"), new PartCatalog(content).Assemble(PartSize.S, "starter", 3, true, PartSize.M, "heavy", 2), LaunchKind.Orbit);
        for (int i = 0; i < 5; i++) session.Tick();
        Assert.Equal("core", content.Packs[0].Manifest.Id); Assert.Equal("Space Program", content.Packs[0].Manifest.Name);
    }
}

public sealed class HostileFileTests : HostileMods
{
    [Fact]
    public void AModCannotPassItselfOffAsTheBaseGame()
    {
        Write("core/pack.json", "{ nope"); Write("claims/pack.json", """{ "id": "core", "name": "Not the game", "version": "9" }"""); Write("claims/parts/x.json", "{ nope");
        Write("shouts/pack.json", """{ "id": "CORE", "name": "Not the game", "version": "9" }""");
        var content = Load(); Playable(content);
        Assert.Single(content.Packs); Assert.Equal(3, content.Issues.Count); Assert.DoesNotContain(content.Issues, i => i.PackId == "core");
        Problem(content, "reserved for the base game", "claims"); Problem(content, "reserved for the base game", "shouts");
    }

    [Theory]
    [InlineData("\\u0000")] [InlineData("a b")] [InlineData("../../etc/passwd")] [InlineData("a/b")] [InlineData("é")] [InlineData("...")]
    public void OddIdsAreRefused(string id)
    {
        Mod("sounds/odd.json", $$"""[ { "id": "{{id}}", "seconds": 1, "layers": [ { "source": "White" } ] }, { "id": "fine", "layers": [ { "source": "White" } ] } ]""");
        Write("odd/pack.json", $$"""{ "id": "{{id}}", "name": "Odd", "version": "1" }""");
        var content = Load(); Playable(content);
        Problem(content, "letters, digits"); Problem(content, "letters, digits", "odd"); Assert.NotNull(content.Find("sounds", "fine")); // Its neighbours in the file are unharmed.
        Assert.Null(content.ResolveAsset("sounds/\0.wav"));
    }

    [Fact]
    public void FoldersNobodyMayReadAreReported()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        Mod("parts/fine.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2500 }"""); Mod("missions/hidden/x.json", "{}"); Mod("sounds/x.json", "{}", "shut");
        File.SetUnixFileMode(At("bad/missions/hidden"), UnixFileMode.None); File.SetUnixFileMode(Path.Combine(Mods, "shut"), UnixFileMode.None);
        var content = Load(); Playable(content);
        Problem(content, "hidden"); Problem(content, "cannot be read", "shut"); Assert.Equal(2500, content.Get<PartDefinition>("parts", "tank-S").FuelKg);
        File.SetUnixFileMode(Mods, UnixFileMode.None); content = Load(); Playable(content); Assert.Contains(content.Issues, i => i.Path == Mods);
    }

    [Fact]
    public void LinksAreNotFollowed()
    {
        if (OperatingSystem.IsWindows()) return;
        string secret = At("secret.txt"); File.WriteAllText(secret, "hunter2 is the password");
        Mod("parts/fine.json", "[]");
        File.CreateSymbolicLink(At("bad/parts/outside.json"), secret); File.CreateSymbolicLink(At("bad/parts/zero.json"), "/dev/zero");
        File.CreateSymbolicLink(At("bad/assets/sounds/ui.click.wav"), secret); File.CreateSymbolicLink(At("bad/assets/dangling.png"), At("nowhere"));
        Directory.CreateSymbolicLink(At("bad/parts/again"), At("bad/parts")); Directory.CreateSymbolicLink(At("bad/parts/loop"), Path.Combine(Mods, "bad"));
        Directory.CreateSymbolicLink(At("linked"), Path.Combine(Mods, "bad"));
        Directory.CreateDirectory(At("manifest/x")); File.CreateSymbolicLink(At("manifest/pack.json"), "/dev/zero");
        var content = Load(); Playable(content);
        foreach (string name in new[] { "outside.json", "zero.json", "ui.click.wav", "dangling.png", "again", "loop" }) Assert.Contains("link", Problem(content, name).Message, StringComparison.Ordinal);
        Problem(content, "link", "linked"); Problem(content, "link", "manifest"); Assert.DoesNotContain(content.Issues, i => i.Message.Contains("hunter2", StringComparison.Ordinal));
        Assert.Null(content.ResolveAsset("sounds/ui.click.wav"));
    }

    [Fact]
    public void PipesAndDevicesAreNotOpened()
    {
        if (OperatingSystem.IsWindows()) return;
        Mod("parts/fine.json", "[]"); Mod("assets/note.txt", "x"); Directory.CreateDirectory(At("piped/x"));
        foreach (string path in new[] { "bad/parts/pipe.json", "bad/assets/pipe.wav", "piped/pack.json" }) Process.Start("mkfifo", At(path)).WaitForExit();
        var content = Load(); Playable(content);
        Problem(content, "pipe.json"); Problem(content, "pack.json", "piped"); Assert.Null(content.ResolveAsset("pipe.wav")); Assert.NotNull(content.ResolveAsset("note.txt"));
    }

    [Fact]
    public void AHugeFileIsNotRead()
    {
        Mod("parts/fine.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2500 }""");
        foreach (string path in new[] { "bad/parts/huge.json", "bad/assets/huge.wav", "vast/pack.json" }) using (var file = File.Create(At(path))) file.SetLength(3L << 30);
        long before = GC.GetTotalAllocatedBytes(); var content = Load(); Playable(content);
        Assert.InRange(GC.GetTotalAllocatedBytes() - before, 0, 500L << 20);
        Problem(content, "huge.json"); Problem(content, "huge.wav"); Problem(content, "too large", "vast"); Assert.Null(content.ResolveAsset("huge.wav"));
        Assert.Equal(2500, content.Get<PartDefinition>("parts", "tank-S").FuelKg);
    }

    [Fact]
    public void AModWithTooMuchInItIsLeftOut()
    {
        Mod("parts/fine.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2500 }""", "many"); Directory.CreateDirectory(At("many/notes/x"));
        for (int i = 0; i <= ModLimits.Files; i++) File.Create(At($"many/notes/{i}")).Dispose();
        Mod("parts/fine.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2600 }""", "heavy"); string filler = new(' ', ModLimits.JsonFileBytes - 10);
        for (int i = 0; i <= ModLimits.JsonBytes / ModLimits.JsonFileBytes; i++) Write($"heavy/parts/{i}.json", "[]" + filler);
        string deep = "bad/parts/" + string.Concat(Enumerable.Repeat("d/", 40)) + "x.json"; Mod("parts/fine.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2700 }"""); Write(deep, "[]");
        var content = Load(); Playable(content);
        Problem(content, "files", "many"); Problem(content, "MB", "heavy"); Problem(content, "deep"); Assert.Equal(2700, content.Get<PartDefinition>("parts", "tank-S").FuelKg);
        Assert.Equal(["core", "bad"], content.Packs.Select(p => p.Manifest.Id));
    }

    [Theory]
    [InlineData("""{ "id": "bad", "name": "Bad", "version": "1", "dependencies": [null, "", "x"], "loadAfter": [null] }""")]
    [InlineData("""{ "id": "bad", "name": null, "version": null, "author": null, "description": null, "dependencies": null }""")]
    [InlineData("""{ "id": "bad" }""")] [InlineData("""{ "id": 7 }""")] [InlineData("null")] [InlineData("[]")] [InlineData("")] [InlineData("""{ "id": "bad", "format": 2 }""")]
    public void AnyManifestIsSurvived(string manifest)
    {
        Write("bad/pack.json", manifest); var content = Load(); Playable(content);
        Assert.All(content.Packs, p => { Assert.NotNull(p.Manifest.Name); Assert.NotNull(p.Manifest.Version); Assert.NotNull(p.Manifest.Author); Assert.NotNull(p.Manifest.Description); });
    }
}
