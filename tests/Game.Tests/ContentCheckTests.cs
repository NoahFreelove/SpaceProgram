using System;
using System.IO;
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

    [Fact] public void AFolderThatIsNotThereIsSaidSo() { var (code, text) = Check(Path.Combine(_folder, "nope")); Assert.Equal(2, code); Assert.Contains("nope", text); }
}
