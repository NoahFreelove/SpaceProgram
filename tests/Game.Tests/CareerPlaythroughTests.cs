using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Game.Client.Screens.Centre;
using Game.Core.Content;
using Game.Core.Flight;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>One career played from the first morning by the rules a player has, see <see cref="CareerPlayer"/>. The first act always runs. Whole careers
/// take a minute or two each and run when asked for:
/// <code>SPACE_PLAY_CAREER=/some/folder dotnet test tests/Game.Tests -c Release --filter "FullyQualifiedName~CareerPlaythrough"</code>
/// The folder receives a log of every flight, and a save after each that the game can open. <c>SPACE_PLAY_FROM</c>, a save or a folder of them, plays those to the end as well.
/// <c>SPACE_PLAY_SEED</c> deals another sky and other luck.</summary>
public class CareerPlaythroughTests(ITestOutputHelper output)
{
    private const string Folder = "SPACE_PLAY_CAREER", Saves = "SPACE_PLAY_FROM", Seed = "SPACE_PLAY_SEED";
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
    [InlineData("push-luna night-school ask-luna the-streets print-it-all open-the-gate we-went", 0)]
    [InlineData("empty-the-hut second-stove sell-the-table the-hill print-the-small-one send-them-home go-outside", 0)]
    [InlineData("go-and-meet-it three-masts ask-both the-streets print-it-all an-ordinary-shift it-will-miss", 0)]
    [InlineData("push-luna night-school ask-luna the-streets print-it-all open-the-gate we-went straight-on", 0)]
    [InlineData("push-luna umbrellas ask-luna the-streets", .8)] [InlineData("empty-the-hut three-masts sell-the-table sell-the-tables the-hill", .8)]
    public void ACareerCanBePlayedToTheEpilogue(string answer, double clumsiness) => PlayToTheEnd(answer.Split(' ')[0] + (clumsiness > 0 ? "-clumsy" : "") + (answer.Contains("straight-on", StringComparison.Ordinal) ? "-straight-on" : ""), answer, clumsiness, null);

    /// <summary>A career somebody has begun, perhaps with an older version, goes on to the end: set the second variable to a save, or to a folder of them.</summary>
    [WholeCareer]
    [InlineData("push-luna night-school ask-luna the-streets print-it-all open-the-gate we-went")]
    public void ASavedCareerCanBePlayedToTheEpilogue(string answer)
    {
        string from = Environment.GetEnvironmentVariable(Saves) ?? ""; string[] files = File.Exists(from) ? [from] : Directory.Exists(from) ? Directory.GetFiles(from, "*.json").Order(StringComparer.Ordinal).ToArray() : [];
        foreach (string file in files) PlayToTheEnd("from-" + Path.GetFileNameWithoutExtension(file), answer, 0, Opened(File.ReadAllText(file)));
    }

    /// <summary>The way a save takes when the game opens it: read by the store, whatever its age, written the way it is written today, and read again.</summary>
    private static string Opened(string save)
    {
        string careers = Path.Combine(Environment.GetEnvironmentVariable(Folder)!, "careers"); Directory.CreateDirectory(Path.Combine(careers, "old")); var content = ContentDatabase.LoadDefault(); var store = new CareerStore(careers);
        var json = JsonNode.Parse(save)!.AsObject(); if (!json.ContainsKey("campaign")) json = new() { ["format"] = 1, ["title"] = "Old", ["savedUtc"] = "2026-12-22T12:00:00Z", ["date"] = "", ["funds"] = 0, ["act"] = 1, ["situation"] = "", ["journal"] = null, ["campaign"] = save };
        File.WriteAllText(store.FileOf("old"), json.ToJsonString()); store.Write(store.Read(content, "old")); return store.Read(content, "old").Campaign.Save();
    }

    private void PlayToTheEnd(string name, string answer, double clumsiness, string? save)
    {
        string folder = Directory.CreateDirectory(Path.Combine(Environment.GetEnvironmentVariable(Folder)!, name)).FullName; int saved = 0;
        using var log = new StreamWriter(Path.Combine(folder, "log.txt")) { AutoFlush = true };
        ulong seed = ulong.TryParse(Environment.GetEnvironmentVariable(Seed), out ulong s) ? s : 7;
        var p = new CareerPlayer(ContentDatabase.LoadDefault(), answer, seed, clumsiness, save); foreach (string line in p.Log) log.WriteLine(line); p.Tell = log.WriteLine;
        p.Play(c =>
        {
            if (p.Flights.Count > saved) { saved = p.Flights.Count; File.WriteAllText(Path.Combine(folder, $"after-flight-{saved:00}.json"), c.Save()); }
            return p.Told;
        });
        string sum = $"{(p.Told ? "The epilogue" : "Not finished")}: {p.Flights.Count} flights, {p.Today:N0} days, {p.Flights.Sum(f => f.Hours):0.0} h at the controls, {p.Waited:N0} days "
            + $"waited in {p.Waits}, never below {p.Poorest:N0}, {p.Reliefs} times helped out, {p.Flights.Sum(f => f.Lost)} lost, {p.Flights.Count(f => !f.Went)} flights for nothing, "
            + $"{p.Flights.Count(f => f.Blunder.Length > 0)} mistakes";
        sum += $"\nStrays: {p.C.State.Statistics.GetValueOrDefault("straysFound"):0} found, the clock stopped {p.Calls} times, {p.Passed.Count} gone by for {p.Passed.Sum(w => w.Quoted):0} m/s and {p.Passed.Sum(w => w.Science):0} science, {p.Passed.Count(w => w.Regretted)} regretted; "
            + $"{p.C.State.Funds:N0} cr and {p.C.State.Science:0} science left, the table: {p.C.State.Flag("table")}, path: {p.C.State.Flag("path")}";
        log.WriteLine(sum); output.WriteLine(sum); foreach (var (line, times) in p.Heard.OrderByDescending(h => h.Value).Take(20)) log.WriteLine($"  heard {times} times: {line}");
        Assert.True(p.Told, sum); Assert.InRange(p.Reliefs, 0, 2);
    }
}
