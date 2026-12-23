using System;
using System.IO;
using System.Linq;
using Game.Client;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Scripts;
using Xunit;

namespace Game.Tests;

/// <summary>The folder with the player's own programs: read when asked, never written over, and nothing beside it can be reached.</summary>
public sealed class OwnProgramsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("own-programs-").FullName;
    private string Folder => Path.Combine(_root, "programs");
    private OwnPrograms Mine => new(Folder);
    public void Dispose() => Directory.Delete(_root, true);
    private void Put(string file, string text) { string path = Path.Combine(Folder, file); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    [Fact]
    public void TheFolderIsMadeAndItsProgramsAreFound()
    {
        Assert.Empty(Mine.Look()); Assert.True(Directory.Exists(Folder)); Put("hop.lua", "-- Up and down again.\nship.stage()"); Put("Apex.lua", "wait(1)"); Put(".hidden.lua", ""); Put("notes.txt", ""); Put("lib/part.lua", "");
        var found = Mine.Look(); Assert.Equal(["Apex", "hop"], found.Select(p => p.Name)); Assert.Equal("Up and down again.", found[1].Description); Assert.All(found, p => Assert.True(p.IsOwn));
    }

    [Fact]
    public void OnlyWhatLiesInTheFolderCanBeRead()
    {
        Put("mine.lua", "return 1"); Put("lib/part.lua", "return 2"); File.WriteAllText(Path.Combine(_root, "secret.lua"), "secret"); Directory.CreateDirectory(Path.Combine(_root, "beside")); File.WriteAllText(Path.Combine(_root, "beside", "secret.lua"), "secret");
        File.CreateSymbolicLink(Path.Combine(Folder, "link.lua"), Path.Combine(_root, "secret.lua")); Directory.CreateSymbolicLink(Path.Combine(Folder, "way"), Path.Combine(_root, "beside"));
        var read = Mine.Look().Single().Read; Assert.Equal("return 1", read("mine.lua")); Assert.Equal("return 2", read("lib/part.lua"));
        foreach (string name in new[] { "../secret.lua", "lib/../../secret.lua", Path.Combine(_root, "secret.lua"), "link.lua", "way/secret.lua", "", "/", "lib", "lib//part.lua", "..\\secret.lua", "c:secret.lua", "a\0b.lua" }) Assert.Null(read(name));
    }

    [Fact]
    public void ACopyNeverWritesOverAnything()
    {
        var ascent = ScriptLibrary.Programs(TestWorld.Content).First(p => p.Id == "ascent"); Put("ascent.lua", "mine"); Assert.Equal("ascent-2.lua", Mine.Take(ascent)); Assert.Equal("ascent-3.lua", Mine.Take(ascent));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Folder, "ascent.lua"))); Assert.Equal(ascent.Read(ascent.File), File.ReadAllText(Path.Combine(Folder, "ascent-3.lua")));
    }

    /// <summary>A file that cannot be used stops the program and says so; the flight goes on.</summary>
    [Fact]
    public void AFileThatIsTooLargeOrGoneIsSaidInWords()
    {
        Put("big.lua", "--" + new string('x', ModLimits.ScriptFileBytes)); Put("gone.lua", "wait(1)"); var s = TestWorld.Flight(); var found = Mine.Look(); File.Delete(Path.Combine(Folder, "gone.lua"));
        Assert.Contains("too large", found[0].Description); var scripts = found.Select(s.Computer.Start).ToArray(); s.Tick(); Assert.All(scripts, x => Assert.Equal(ScriptState.Failed, x.State)); Assert.Contains("too large", scripts[0].Problem); Assert.Contains("gone.lua", scripts[1].Problem);
    }
}
