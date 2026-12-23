using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Scripts;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>What docs/SCRIPTING.md says about the game is so.</summary>
public sealed class ScriptGuideTests(ITestOutputHelper output)
{
    internal static string Guide => File.ReadAllText(Path.Combine(ContentDatabase.FindShippedContent(), "..", "docs", "SCRIPTING.md")).ReplaceLineEndings("\n");
    /// <summary>Examples that ask the game for something need a craft to run on.</summary>
    internal static bool NeedsAFlight(string text) => Regex.IsMatch(text, @"\b(ship|flight|craft|orbit|body|burn|target|career|world)\.|\b(wait|wait_for|wait_until|on|say)\(");
    internal static IEnumerable<string> Examples => Regex.Matches(Guide, "```lua\n(.*?)```", RegexOptions.Singleline).Select(m => m.Groups[1].Value);

    private (FlightSession Flight, RunningScript Script) Fly(string text, string craft, int seconds)
    {
        var parts = new PartCatalog(TestWorld.Content); var s = new FlightSession(TestWorld.Content, TestWorld.World, parts.Build(PartCatalog.StockCrafts(TestWorld.Content).First(d => d.Id == craft)));
        var script = s.Computer.Start(ScriptProgram.Own("first.lua", f => f == "first.lua" ? text : null)); for (int i = 0; i < seconds * 50 && script.State == ScriptState.Running; i++) s.Tick();
        output.WriteLine($"{craft}: {script.State} {script.Details} at {s.MissionSeconds:N0} s, {s.Telemetry.Situation}, {s.Active.Condition}"); foreach (string line in script.Lines) output.WriteLine("  " + line); return (s, script);
    }

    /// <summary>Whoever types it in and presses Start gets what the page promises.</summary>
    [Theory, InlineData("first-light"), InlineData("calling-card"), InlineData("perch"), InlineData("lunar-ferry")]
    public void TheFirstProgramGoesUpAndComesHome(string craft)
    {
        string first = Examples.First(NeedsAFlight); Assert.InRange(first.Trim().Split('\n').Length, 8, 12);
        var (s, script) = Fly(first, craft, 900); Assert.Equal(ScriptState.Finished, script.State); Assert.Contains(s.Telemetry.Situation, new[] { FlightSituation.Landed, FlightSituation.Splashed }); Assert.Equal(HullCondition.Intact, s.Active.Condition);
    }

    /// <summary>Fifty metres is fifty metres, and it comes down whole.</summary>
    [Fact]
    public void TheSecondOneHovers()
    {
        string hover = Examples.Where(NeedsAFlight).ElementAt(1); var (s, _) = Fly(hover, "first-light", 25); Assert.InRange(s.Telemetry.AltitudeTerrain, 45, 55); Assert.InRange(s.Telemetry.VerticalSpeed, -1, 1);
        (s, var script) = Fly(hover, "first-light", 200); Assert.Equal(ScriptState.Finished, script.State); Assert.Equal(HullCondition.Intact, s.Active.Condition); Assert.Equal(0, s.Controls.Throttle);
    }

    /// <summary>The others need a situation of their own; they start, and find everything they ask for.</summary>
    [Fact]
    public void NoExampleStumbles()
    {
        foreach (string text in Examples.Where(NeedsAFlight).Skip(2))
        {
            var s = TestWorld.Flight(LaunchKind.Orbit); var script = s.Computer.Start(new("guide", "Guide", "", "guide", "guide.lua", Enum.GetValues<ScriptRight>(), f => f == "guide.lua" ? text : null)); s.RequestedWarp = 100;
            for (int i = 0; i < 5000; i++) s.Tick(); Assert.True(script.State is ScriptState.Running or ScriptState.Finished, script.Details);
        }
    }

    /// <summary>The tables are what the game really has. With SCRIPT_GUIDE=write this test writes them into the page instead of comparing.</summary>
    [Fact]
    public void TheTablesAreComplete()
    {
        static string Table(string head, IEnumerable<string> rows) => $"{head}\n{string.Join('\n', rows)}\n"; var guide = Guide;
        string readings = string.Join('\n', GameInterface.Readings.GroupBy(r => r.Name.Split('.')[0]).Select(g => Table($"| `{g.Key}` | | |\n| --- | --- | --- |", g.Select(r => $"| `{r.Name}` | {r.Unit} | {r.Meaning} |"))));
        string commands = Table("| | What it does | Needs |\n| --- | --- | --- |", GameInterface.Commands.Select(c => $"| `{c.Call}` | {c.Meaning} | {c.Needs} |"))
            + $"\nDirections for `ship.hold`: {string.Join(", ", GameInterface.DirectionNames.Select(d => $"`{d}`"))}. *Up* is away from the world, *surface* counts the speed over the ground, and *burn* is the next planned one.\n"
            + $"\nEvents for `on` and `wait_for`, explained in [the modding guide](MODDING.md#triggers): {string.Join(", ", GameInterface.Events.Select(e => $"`{e}`"))}.\n"
            + "\nThey come every time, except `orbit`, which comes once for each craft. Two are known to scripts alone: `craftSwitched`, when you fly another craft from now on, and `monopropellantGone`.\n";
        // Whoever writes a mission and a script should need one word for one thing.
        Assert.Equal(["craftSwitched", "monopropellantGone"], GameInterface.Events.Where(e => !Triggers.IsKnown(e)).Order());
        foreach (var (name, table) in new[] { ("readings", readings), ("commands", commands) })
        {
            string begin = $"<!-- {name}: written by ScriptGuideTests -->\n"; int from = guide.IndexOf(begin, StringComparison.Ordinal) + begin.Length, to = guide.IndexOf("<!-- end -->", from, StringComparison.Ordinal);
            if (Environment.GetEnvironmentVariable("SCRIPT_GUIDE") == "write") guide = guide[..from] + table + guide[to..]; else Assert.Equal(table, guide[from..to]);
        }
        if (Environment.GetEnvironmentVariable("SCRIPT_GUIDE") == "write") File.WriteAllText(Path.Combine(ContentDatabase.FindShippedContent(), "..", "docs", "SCRIPTING.md"), guide);
    }
}
