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
    private OwnPrograms Mine => new(Folder, Path.Combine(_root, "known"));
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

    /// <summary>A pipe looks like an empty file, and reading from one waits until somebody writes into it. The game stood still as soon as the page was opened.</summary>
    [Fact]
    public void APipeDoesNotHoldUpTheGame()
    {
        if (OperatingSystem.IsWindows()) return; Put("mine.lua", "return 1"); using (var made = System.Diagnostics.Process.Start("mkfifo", Path.Combine(Folder, "pipe.lua"))) made.WaitForExit();
        var look = System.Threading.Tasks.Task.Run(() => Mine.Look()); bool came = look.Wait(5000); if (!came) File.OpenWrite(Path.Combine(Folder, "pipe.lua")).Dispose(); Assert.True(came); Assert.Equal(["mine", "pipe"], look.Result.Select(p => p.Name)); Assert.Equal("", look.Result[1].Read("pipe.lua"));
    }

    /// <summary>With more files than the list has room for, it was up to the disk which of them were there.</summary>
    [Fact]
    public void WithTooManyFilesTheListStillBeginsAtTheBeginning()
    {
        for (int i = 0; i < 450; i++) Put($"p{(i * 7) % 450:000}.lua", ""); Assert.Equal(Enumerable.Range(0, 200).Select(i => $"p{i:000}.lua"), Mine.Look().Select(p => p.Id));
    }

    /// <summary>A link that leads nowhere counts as something, and so does a folder.</summary>
    [Fact]
    public void ACopyStepsAsideForLinksAndFoldersToo()
    {
        var ascent = ScriptLibrary.Programs(TestWorld.Content).First(p => p.Id == "ascent"); Directory.CreateDirectory(Path.Combine(Folder, "ascent-2.lua")); File.CreateSymbolicLink(Path.Combine(Folder, "ascent.lua"), Path.Combine(_root, "nowhere.lua"));
        Assert.Equal("ascent-3.lua", Mine.Take(ascent)); Assert.False(File.Exists(Path.Combine(_root, "nowhere.lua"))); Assert.NotNull(new FileInfo(Path.Combine(Folder, "ascent.lua")).LinkTarget);
    }

    /// <summary>A program can ask for files that are not there for as long as it likes. Each question went to the disk, and each name was kept.</summary>
    [Fact]
    public void AskingForFilesThatAreNotThereComesToAnEnd()
    {
        Put("ask.lua", "part = require 'lib.part' n = 0 while true do pcall(require, 'x' .. n) n = n + 1 end"); Put("lib/part.lua", "return 2"); var s = TestWorld.Flight(); var script = s.Computer.Start(Mine.Look().Single(p => p.Id == "ask.lua")); for (int i = 0; i < 400; i++) s.Tick();
        Assert.Equal(ScriptState.Running, script.State); Assert.True(script.Machine!.GetGlobal("n").AsWhole > 1000); Assert.InRange(script.Texts.Count, 2, 300); Assert.Equal(2, script.Machine.GetGlobal("part").AsWhole);
    }
}
