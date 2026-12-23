using System;
using System.IO;
using System.Linq;
using Game.Core.Content;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The last chapter, flown with engines and through air by the test player, from every ending and by both roads.</summary>
public class PostscriptTests(ITestOutputHelper output)
{
    [Fact]
    public void WhatItCarries()
    {
        var content = ContentDatabase.LoadDefault(); var parts = new Game.Core.Vehicles.PartCatalog(content); var craft = parts.Build(CareerPlayer.Postscript(content)); var plumb = parts.Build(content.Get<Game.Craft.CraftDesign>("crafts", "plumb-line"));
        foreach (var c in new[] { craft, plumb }) output.WriteLine($"{c.MassKg:0} kg, {Game.Core.Flight.FlightSession.ComputeDeltaV(c, 1).Total:0} m/s");
    }

    [Theory, InlineData("went to meet it", false, true), InlineData("brought them home", false, false), InlineData("pushed Luna", false, true), InlineData("went to meet it", true, false)]
    public void TheLastChapterCanBeFlown(string ending, bool straight, bool stay)
    {
        string? log = Environment.GetEnvironmentVariable("SPACE_PLAY_CAREER") is { Length: > 0 } folder ? Path.Combine(folder, $"postscript {ending}{(straight ? ", straight" : "")}.txt") : null; if (log is not null) File.Delete(log);
        var p = new CareerPlayer(ContentDatabase.LoadDefault(), saved: SwingTests.Careers[ending]) { Tell = line => { output.WriteLine(line); if (log is not null) File.AppendAllText(log, line + "\n"); } };
        Assert.True(p.Throw(straight)); Assert.True(p.Catch()); Assert.True(p.Bell()); Assert.True(p.Then(stay));
    }
}
