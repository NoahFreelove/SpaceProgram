using System;
using System.IO;
using System.Linq;
using Game.Core.Content;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The last chapter, flown with engines and through air by the test player, from every ending and by both roads. Two of the four are flown every time,
/// all of them when <c>SPACE_PLAY_CAREER</c> names a folder for what they write.</summary>
public class PostscriptTests(ITestOutputHelper output)
{
    private static bool All => Environment.GetEnvironmentVariable("SPACE_PLAY_CAREER") is { Length: > 0 };
    public static TheoryData<string, bool, bool, bool> Ways()
    {
        var ways = new TheoryData<string, bool, bool, bool> { { "pushed Luna", false, true, false }, { "brought them home", false, false, true } };
        if (All) { ways.Add("went to meet it", false, true, false); ways.Add("went to meet it", true, false, false); } return ways;
    }

    /// <param name="straight">On its own engine instead of past the Visitor.</param>
    /// <param name="stay">Whether the ship stays with the bell or goes on.</param>
    /// <param name="program">Whether the burns of the way out are flown by the program that comes with the game.</param>
    [Theory, MemberData(nameof(Ways))]
    public void TheLastChapterCanBeFlown(string ending, bool straight, bool stay, bool program)
    {
        string? log = Environment.GetEnvironmentVariable("SPACE_PLAY_CAREER") is { Length: > 0 } folder ? Path.Combine(folder, $"postscript {ending}{(straight ? ", straight" : "")}.txt") : null; if (log is not null) File.Delete(log);
        var p = new CareerPlayer(ContentDatabase.LoadDefault(), saved: SwingTests.Careers[ending]) { ByProgram = program, Tell = line => { output.WriteLine(line); if (log is not null) File.AppendAllText(log, line + "\n"); } };
        if (log is not null) p.Kept = (name, save) => File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("SPACE_PLAY_CAREER")!, $"{ending.Split(' ')[0]}{(straight ? "-straight" : "")}-{name}.json"), save);
        Assert.True(p.Throw(straight)); Assert.True(p.Catch()); Assert.True(p.Bell()); Assert.True(p.Then(stay));
    }
}
