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
    [Theory, InlineData("went to meet it", false, true), InlineData("brought them home", false, false), InlineData("pushed Luna", false, true), InlineData("went to meet it", true, false)]
    public void TheLastChapterCanBeFlown(string ending, bool straight, bool stay)
    {
        string? log = Environment.GetEnvironmentVariable("SPACE_PLAY_CAREER") is { Length: > 0 } folder ? Path.Combine(folder, $"postscript {ending}{(straight ? ", straight" : "")}.txt") : null; if (log is not null) File.Delete(log);
        var p = new CareerPlayer(ContentDatabase.LoadDefault(), saved: SwingTests.Careers[ending]) { Tell = line => { output.WriteLine(line); if (log is not null) File.AppendAllText(log, line + "\n"); } };
        if (log is not null) p.Kept = (name, save) => File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("SPACE_PLAY_CAREER")!, $"{ending.Split(' ')[0]}{(straight ? "-straight" : "")}-{name}.json"), save);
        Assert.True(p.Throw(straight)); Assert.True(p.Catch()); Assert.True(p.Bell()); Assert.True(p.Then(stay));
    }
}
