using System;
using System.IO;
using System.IO.Compression;
using Game.Client;
using Game.Core.Content;
using Xunit;

namespace Game.Tests;

/// <summary>What a modder reads after asking the game to look over a mod.</summary>
public sealed class ContentCheckTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("spaceprogram-check-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    private static (int Code, string Text) Check(string folder) { var text = new StringWriter(); int code = ContentCheck.Run(folder, text); return (code, text.ToString()); }
    private string Mod(string id, string file, string json)
    {
        string root = Path.Combine(_folder, id), path = Path.Combine(root, file); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(Path.Combine(root, "pack.json"), $$"""{ "id": "{{id}}", "name": "{{id}} mod", "version": "1.0.0", "author": "Tests" }""");
        File.WriteAllText(path, json); return root;
    }

    [Fact]
    public void TheShippedExamplesAreSound()
    {
        var (code, text) = Check(Path.Combine(ContentDatabase.FindShippedContent(), "..", "examples", "mods"));
        Assert.Equal(0, code); Assert.EndsWith("No problems found." + Environment.NewLine, text);
    }

    [Fact]
    public void ProblemsAreListedUnderTheirFileAndOneModCanBeCheckedAlone()
    {
        const string wrong = """[{ "id": "pip", "name": "Pip", "colour": "#fff" }]""";
        string bad = Mod("bad", "characters/pip.json", wrong), good = Mod("good", "characters/pop.json", """[{ "id": "pop", "name": "Pop", "color": "#ffffff" }]""");
        var (code, text) = Check(_folder); Assert.Equal(1, code);
        Assert.Contains(Path.Combine("bad", "characters", "pip.json"), text); Assert.Contains("unknown property \"colour\"", text); Assert.DoesNotContain(".NET", text);
        Assert.Equal(1, Check(bad).Code); Assert.DoesNotContain("pip.json", Check(good).Text);
    }

    /// <summary>Whatever the game would refuse at any point is found here, before a player finds it.</summary>
    [Theory]
    [InlineData("sounds/x.json", """{ "id": "ui.click", "layers": [ { "source": "Sine", "repeat": 2147483647 } ] }""", "\"repeat\"")]
    [InlineData("music/x.json", """{ "id": "x", "chords": [ { "notes": "1" } ], "parts": [ { "play": "Phrase", "notes": "nobody-wrote-this" } ] }""",
        "nobody-wrote-this")]
    [InlineData("planets/x.json", """{ "id": "terra", "$patch": true, "lowColor": [1, 2] }""", "\"lowColor\" needs three numbers")]
    [InlineData("credits/x.json", """{ "id": "x", "title": "X" }""", "\"lines\" is missing")]
    [InlineData("parts/x.json", """{ "id": "tank-S", "$patch": true, "lengthMeters": 3e8 }""", "lengthMeters")]
    [InlineData("crafts/x.json", """{ "id": "x", "name": "X", "parts": [ { "id": "a", "part": "tank-S" } ] }""", "Nobody is flying this")]
    [InlineData("crafts/x.json", """{ "id": "x", "name": "X", "parts": [ { "id": "a", "part": "command-S" }, { "id": "b", "part": "warp-core", "parent": "a" } ] }""", "\"warp-core\", which is not installed")]
    [InlineData("campaign/x.json", """{ "id": "meridian", "$patch": true, "monthDays": 0 }""", "\"monthDays\"")]
    [InlineData("partz/x.json", """{ "id": "x" }""", "\"partz\" is not a kind of content the game knows (did you mean \"parts\"?)")]
    [InlineData("assets/textures/x.png", "png", "only assets/sounds is used")]
    [InlineData("assets/fonts/Inter-Regular.ttf", "ttf", "only takes its own fonts")]
    [InlineData("assets/sounds/ui.click.ogg", "ogg", "Only .wav files")]
    [InlineData("assets/sounds/ui.click.wav", "RIFF", "RIFF")]
    public void EverythingTheGameWouldRefuseIsReported(string file, string json, string expected)
    {
        var (code, text) = Check(Mod("bad", file, json)); Assert.Equal(1, code); Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(file), text, StringComparison.Ordinal);
        Assert.Contains("1 problem found.", text, StringComparison.Ordinal); Assert.DoesNotContain("Exception", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AZipIsCheckedAsItsFolderWouldBe()
    {
        string folder = Mod("good", "characters/pop.json", """[{ "id": "pop", "name": "Pop", "role": "Tester", "color": "#ffffff" }]"""), zip = Path.Combine(_folder, "packed", "good.zip"); Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
        ZipFile.CreateFromDirectory(folder, zip); var (code, text) = Check(zip); Assert.Equal(0, code); Assert.Contains("good mod 1.0.0 (good)", text); Assert.Equal(Check(folder).Text, text); Assert.Matches("fingerprint [0-9a-fA-F]{64}", text);
        File.WriteAllText(zip, "not a zip"); (code, text) = Check(zip); Assert.Equal(1, code); Assert.Contains("good.zip", text);
        File.WriteAllText(Path.Combine(_folder, "good.rar"), "x"); Assert.Equal(2, Check(Path.Combine(_folder, "good.rar")).Code);
    }

    [Fact] public void AFolderThatIsNotThereIsSaidSo() { var (code, text) = Check(Path.Combine(_folder, "nope")); Assert.Equal(2, code); Assert.Contains("nope", text); }
}
