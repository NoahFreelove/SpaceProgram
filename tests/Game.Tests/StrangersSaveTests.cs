using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Client;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Scripts;
using Xunit;

namespace Game.Tests;

/// <summary>A save brings the programs of its flight along. Those that are known on this computer go on as if nothing had happened; those of somebody else wait for a word from the player.</summary>
public sealed class StrangersSaveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("strangers-save-").FullName; public void Dispose() => Directory.Delete(_root, true);
    private OwnPrograms Mine => new(Path.Combine(_root, "programs"), Path.Combine(_root, "known-programs"));
    /// <summary>The game as it starts on the player's computer, or on that of somebody else.</summary>
    private ContentDatabase Here() { var content = ContentDatabase.LoadDefault(); content.Programs = Mine.Known(); return content; }
    private static readonly ContentDatabase Elsewhere = ContentDatabase.LoadDefault();
    private void Put(string file, string text) { string path = Path.Combine(_root, "programs", file); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    private const string Counting = "local step = require 'lib.step' ship.throttle(0.5) n = 0 while true do n = n + step ship.steer(0.1, 0, 0) wait(1) end", Step = "return 1";
    private static readonly Dictionary<string, string> Texts = new() { ["count.lua"] = Counting, ["lib/step.lua"] = Step };
    private static FlightSession Fly(FlightSession s, double seconds) { for (int i = 0; i < seconds * 50; i++) s.Tick(); return s; }
    private static FlightSession Flight(ContentDatabase content, ScriptProgram program)
    { var s = new FlightSession(content, content.Get<WorldDefinition>("systems", "sol"), TestWorld.Launcher(), LaunchKind.Orbit); s.Computer.Start(program); return Fly(s, 5); }
    private static string Theirs() => Flight(Elsewhere, ScriptProgram.Own("count.lua", Texts.GetValueOrDefault)).Save();
    private static RunningScript Only(FlightSession s) => Assert.Single(s.Computer.Scripts);
    private static long N(FlightSession s) => Only(s).Machine!.GetGlobal("n").AsWhole!.Value;

    [Fact]
    public void AStrangersProgramWaitsUntilItIsStarted()
    {
        var content = Here(); var s = FlightSession.Load(content, Theirs()); long n = N(s); var told = new List<ScriptNews>(); s.Computer.Told += told.Add; Fly(s, 5);
        Assert.True(Only(s).IsStranger); Assert.Equal(ScriptState.Aside, Only(s).State); Assert.Equal(n, N(s)); Assert.Null(s.Computer.Pilot); Assert.Equal(0, s.Computer.Stick.Length); Assert.Empty(told);
        // It is still a stranger after saving, and goes on from where it was with the controls as it had them.
        s = FlightSession.Load(content, s.Save()); Assert.True(Only(s).IsStranger); s.Controls.Throttle = 0; s.Computer.GoOn(Only(s)); Assert.False(Only(s).IsStranger); Assert.Equal(.5, s.Controls.Throttle); Fly(s, 3); Assert.InRange(N(s), n + 2, n + 4); Assert.Equal(Only(s), s.Computer.Pilot);
        // From then on it is known, on the next day as well.
        n = N(s); s = Fly(FlightSession.Load(Here(), s.Save()), 3); Assert.False(Only(s).IsStranger); Assert.True(N(s) > n); Assert.NotNull(s.Computer.Pilot);
    }

    /// <summary>The player starts a program, saves, goes on writing, and loads tomorrow.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void NobodyNoticesInTheirOwnFlight(bool restart)
    {
        Put("count.lua", Counting); Put("lib/step.lua", Step); var content = Here(); var s = Flight(content, Mine.Look().Single()); string save = s.Save(); Put("count.lua", "print('something else')"); File.Delete(Path.Combine(_root, "programs", "lib", "step.lua"));
        var again = FlightSession.Load(restart ? Here() : content, save); Assert.Equal(save, again.Save()); Fly(s, 5); Fly(again, 5); Assert.Equal(s.Save(), again.Save()); Assert.Equal(ScriptState.Running, Only(again).State);
    }

    /// <summary>A flight from another computer of the same player, who has brought the programs along.</summary>
    [Fact]
    public void WhatLiesInTheFolderIsKnown()
    {
        string save = Theirs(); Put("count.lua", Counting); Assert.True(Only(FlightSession.Load(Here(), save)).IsStranger); Put("lib/step.lua", Step + " "); Assert.True(Only(FlightSession.Load(Here(), save)).IsStranger);
        Put("lib/step.lua", Step); var s = FlightSession.Load(Here(), save); Assert.False(Only(s).IsStranger); Assert.Equal(save, s.Save());
        // It has run here now, so that changing the file afterwards makes no difference.
        Put("count.lua", "print('something else')"); Assert.False(Only(FlightSession.Load(Here(), save)).IsStranger);
    }

    [Fact]
    public void ACopyOfOneOfTheGamesOwnIsKnown()
    {
        var ascent = ScriptLibrary.Programs(Elsewhere).First(p => p.Id == "ascent"); string text = ascent.Read(ascent.File)!; string save = Flight(Elsewhere, ScriptProgram.Own("mine.lua", f => f == "mine.lua" ? text : null)).Save(); Assert.Contains("mine.lua", save);
        var s = FlightSession.Load(Here(), save); Assert.Single(s.Computer.Scripts); Assert.False(Only(s).IsStranger); Assert.Equal(save, s.Save());
    }

    /// <summary>The list is an ordinary file that may be gone, full of anything, or impossible to write.</summary>
    [Fact]
    public void TheListIsLookedAfter()
    {
        string list = Path.Combine(_root, "known-programs"); File.WriteAllText(list, "nonsense\n" + new string('x', 5000) + "\n\n"); var known = Mine.Known(); known.Remember(["one"]); Assert.True(known.Knows("a.lua", "one")); Assert.False(known.Knows("a.lua", "two"));
        string line = Assert.Single(File.ReadAllLines(list)); Assert.Equal(64, line.Length); Assert.DoesNotContain("one", line);
        known.Remember(Enumerable.Range(0, KnownPrograms.Most + 5).Select(i => $"text {i}")); known = Mine.Known(); Assert.False(known.Knows("a.lua", "one")); Assert.True(known.Knows("a.lua", $"text {KnownPrograms.Most + 4}")); Assert.Equal(KnownPrograms.Most, File.ReadAllLines(list).Length);
        File.Delete(list); Directory.CreateDirectory(list); known = Mine.Known(); known.Remember(["three"]); Assert.True(known.Knows("a.lua", "three")); Directory.Delete(list);
    }
}
