using System;
using System.IO;
using System.Linq;
using Game.Core.Content;
using Game.Core.Flight;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>One career played from the first morning by the rules a player has, see <see cref="CareerPlayer"/>. The first act always runs. Whole careers
/// take a minute or two each and run when asked for:
/// <code>SPACE_PLAY_CAREER=/some/folder dotnet test tests/Game.Tests -c Release --filter "FullyQualifiedName~CareerPlaythrough"</code>
/// The folder receives a log of every flight, and a save after each that the game can open.</summary>
public class CareerPlaythroughTests(ITestOutputHelper output)
{
    private const string Folder = "SPACE_PLAY_CAREER";
    private sealed class WholeCareerAttribute : TheoryAttribute
    { public WholeCareerAttribute() { if (Environment.GetEnvironmentVariable(Folder) is null or "") Skip = $"Takes minutes. Set {Folder} to a folder for the logs to play whole careers."; } }

    [Fact]
    public void TheFirstActCanBePlayedFromNothing()
    {
        var p = new CareerPlayer(ContentDatabase.LoadDefault()); bool done = p.Play(c => c.State.Act > 1, 40); foreach (string line in p.Log) output.WriteLine(line);
        Assert.True(done); Assert.InRange(p.Flights.Count, 6, 9); Assert.Equal(0, p.Reliefs); Assert.True(p.Poorest > 20000, $"down to {p.Poorest:N0}");
        // Something to do at once, something new most of the time, and the sky falling in before the evening is over.
        Assert.InRange(p.Flights[0].Hours * 60, 1, 6); Assert.InRange(p.Flights.Sum(f => f.Hours), .5, 2);
        Assert.True(p.Flights.Select(f => f.Craft.Split(' ')[0]).Distinct().Count() >= 5, "the same rocket again and again");
        Assert.All(p.Flights, f => Assert.NotEmpty(f.Missions)); Assert.True(p.Reloads > p.Flights.Count);
    }

    /// <summary>Things go wrong on most flights here. That costs money and time, and never the career.</summary>
    [Fact]
    public void SomebodyClumsyGetsThroughTheFirstActToo()
    {
        var p = new CareerPlayer(ContentDatabase.LoadDefault(), seed: 11, clumsiness: .8); bool done = p.Play(c => c.State.Act > 1, 60); foreach (string line in p.Log) output.WriteLine(line);
        Assert.True(done); Assert.True(p.Flights.Count(f => f.Blunder.Length > 0) >= 2, "nothing went wrong"); Assert.InRange(p.Reliefs, 0, 2);
    }

    [WholeCareer]
    [InlineData("push-luna", 0)] [InlineData("empty-the-hut", 0)] [InlineData("go-and-meet-it", 0)] [InlineData("push-luna", .8)] [InlineData("empty-the-hut", .8)]
    public void ACareerCanBePlayedToTheEpilogue(string answer, double clumsiness)
    {
        string name = answer + (clumsiness > 0 ? "-clumsy" : ""), folder = Directory.CreateDirectory(Path.Combine(Environment.GetEnvironmentVariable(Folder)!, name)).FullName; int saved = 0;
        using var log = new StreamWriter(Path.Combine(folder, "log.txt")) { AutoFlush = true };
        var p = new CareerPlayer(ContentDatabase.LoadDefault(), answer, clumsiness: clumsiness); foreach (string line in p.Log) log.WriteLine(line); p.Tell = log.WriteLine;
        p.Play(c =>
        {
            if (p.Flights.Count > saved) { saved = p.Flights.Count; File.WriteAllText(Path.Combine(folder, $"after-flight-{saved:00}.json"), c.Save()); }
            return p.Told;
        });
        string sum = $"{(p.Told ? "The epilogue" : "Not finished")}: {p.Flights.Count} flights, {p.Today:N0} days, {p.Flights.Sum(f => f.Hours):0.0} h at the controls, {p.Waited:N0} days "
            + $"waited in {p.Waits}, never below {p.Poorest:N0}, {p.Reliefs} times helped out, {p.Flights.Sum(f => f.Lost)} lost, {p.Flights.Count(f => !f.Went)} flights for nothing, "
            + $"{p.Flights.Count(f => f.Blunder.Length > 0)} mistakes";
        log.WriteLine(sum); output.WriteLine(sum); foreach (var (line, times) in p.Heard.OrderByDescending(h => h.Value).Take(20)) log.WriteLine($"  heard {times} times: {line}");
        Assert.True(p.Told, sum); Assert.InRange(p.Reliefs, 0, 2);
    }
}
