using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core.Content;
using Game.Scripting;
using Xunit;

namespace Game.Tests;

/// <summary>That scripts mean what they mean in Lua.</summary>
public class ScriptLanguageTests
{
    /// <summary>Somewhere a comma stands in 1.5, somewhere else there is another minus sign. A script must not notice where it runs.</summary>
    [Theory, MemberData(nameof(Files))]
    public void ItPrintsTheSameInEveryCountry(string name)
    {
        var before = CultureInfo.CurrentCulture; var odd = (CultureInfo)CultureInfo.GetCultureInfo("tr-TR").Clone(); odd.NumberFormat = new() { NumberDecimalSeparator = "#", NumberGroupSeparator = "_", NegativeSign = "~", NaNSymbol = "?", PositiveInfinitySymbol = "!" };
        var usual = new ScriptBench(); usual.Run(ScriptBench.File(name + ".lua") + Messages);
        try { CultureInfo.CurrentCulture = odd; var here = new ScriptBench(); here.Run(ScriptBench.File(name + ".lua") + Messages); Assert.Equal(usual.Printed.ToString(), here.Printed.ToString()); }
        finally { CultureInfo.CurrentCulture = before; }
    }
    private const string Messages = "\nprint(pcall(string.rep, 'x', 1e9)) print(pcall(string.rep, 'x', -1.5)) print(pcall(string.rep, 'x', {}, -1.5)) print(pcall(string.find, ('a'):rep(400), ('a*'):rep(20) .. 'b')) print(tostring(-1.5), -7, 1e300, -1/0, tonumber('-1.5'), ('%5.2f'):format(-3.25), 'I' == ('i'):upper())";

    /// <summary>What the guide shows is what people type in first. Every example prints what stands behind its arrows, every function is in the lists, and the limits are the real ones.</summary>
    [Fact]
    public void TheGuideIsRight()
    {
        string guide = File.ReadAllText(Path.Combine(ContentDatabase.FindShippedContent(), "..", "docs", "SCRIPTING.md")); int examples = 0;
        foreach (Match m in Regex.Matches(guide, "```lua\n(.*?)```", RegexOptions.Singleline))
        {
            if (ScriptGuideTests.NeedsAFlight(m.Groups[1].Value)) continue; var bench = new ScriptBench(); var task = bench.Run(m.Groups[1].Value); Assert.True(task.Status == ScriptStatus.Finished, task.Problem?.ToString()); examples++;
            Assert.Equal(string.Join('\n', Regex.Matches(m.Groups[1].Value, "--> (.*)").Select(a => a.Groups[1].Value)), bench.Printed.ToString().TrimEnd('\n'));
        }
        Assert.True(examples >= 4);
        string there = ScriptBench.Result("local names = {} for _, where in ipairs{'_G', 'string', 'table', 'math', 'utf8', 'coroutine'} do for name in pairs(_G[where]) do names[#names + 1] = name end end return table.concat(names, ' ')");
        foreach (string name in there.Split(' ')) if (name != "_VERSION" && name != "_G") Assert.Contains($"`{name}`", guide);
        var limits = Game.Core.Scripts.FlightComputer.Limits; static string Whole(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
        foreach (string row in new[] { $"| Memory | {limits.Memory >> 20} MB", $"| Coroutines | {limits.Coroutines} ", $"| One text | {limits.TextLength >> 10} KB", $"| Functions inside each other | {Whole(limits.Calls)} deep",
            $"| Values on the stack | {Whole(limits.StackValues)},", $"| One search with a pattern | {Whole(limits.PatternSteps)} steps", $"| Source text | {limits.SourceLength >> 10} K " }) Assert.Contains(row, guide);
    }

    internal static readonly string[] Names = ["numbers", "texts", "tables", "functions", "metatables", "coroutines", "errors"];
    public static TheoryData<string> Files => [.. Names];

    /// <summary>The programs in Scripts are ours. What they print was written down once by running them with Lua 5.4.8 (liblua5.4, from its authors),
    /// so our engine has to agree with the real one to the letter.</summary>
    [Theory, MemberData(nameof(Files))]
    public void AProgramPrintsWhatItPrintsInLua(string name)
    {
        var bench = new ScriptBench(); var task = bench.Machine.NewTask("main"); task.Start(bench.Machine.Load(name + ".lua", ScriptBench.File(name + ".lua"))); task.Run(10_000_000);
        Assert.Null(task.Problem); Assert.Equal(ScriptBench.File(name + ".txt"), bench.Printed.ToString());
    }

    [Theory]
    [InlineData("local t = {z = 1, a = 2, 10, 20} t.m = 3 t.a = nil t.b = 4 t.a = 5 local s = '' for k in pairs(t) do s = s .. k end return s", "12zamb")] // numbers from 1 first, then in the order they came; one that comes back finds its old place
    [InlineData("local t = {} for i = 9, 1, -1 do t['k' .. i] = i end local s = '' for k, v in pairs(t) do s = s .. v if v % 2 == 0 then t[k] = nil end end for k, v in pairs(t) do s = s .. v end return s", "98765432197531")]
    [InlineData("local a, b = tostring({}), tostring({}) return #a, a:match('^table: 0x%x+$') ~= nil, a ~= b, tostring(print)", "17 true true function: builtin: print")]
    [InlineData("return io, os, package, debug, load, loadstring, dofile, loadfile, collectgarbage, string.dump", "nil nil nil nil nil nil nil nil nil nil")]
    [InlineData("local t = {5, 4, 3, 2, 1} table.sort(t, function() return true end) return #t, t[1] + t[2] + t[3] + t[4] + t[5]", "5 15")] // a comparison that contradicts itself
    [InlineData("local t = {} for i = 1, 50 do t[i] = {i % 3, i} end table.sort(t, function(a, b) return a[1] < b[1] end) for i = 2, 50 do if t[i - 1][1] == t[i][1] then assert(t[i - 1][2] < t[i][2]) end end return 'in order'", "in order")]
    [InlineData("return pcall(string.format, '%a', 1)", "false test.lua:1: string.format: '%a' is not something it can write. There are %d %x %o %c %f %e %g %s %q, and %% for the sign itself")]
    [InlineData("return string.format('%q', 1 / 3), string.format('%q', 0.1), math.type(storage)", "0.3333333333333333 0.1 nil")]
    public void SomeThingsAreOurOwnWay(string text, string result) => Assert.Equal(result, ScriptBench.Result(text));

    /// <summary>.NET asks the C library of the platform for these functions, and those differ in the last digit from one to the next, so the engine has its
    /// own. Reference values: mpmath 1.3.0 at 300 bits, rounded to the nearest double. Compared with mpmath at 100,000 random places (angles
    /// up to 1e15), the worst error was 0.8 units in the last place for exp, log, sin, cos and powers, and 2 for the others.</summary>
    [Theory]
    [InlineData("math.sin(0.5)", 0.479425538604203)] [InlineData("math.sin(1e6)", -0.34999350217129294)] [InlineData("math.cos(2.25)", -0.6281736227227391)] [InlineData("math.cos(-100.75)", 0.9761075679972009)]
    [InlineData("math.tan(1.5)", 14.101419947171719)] [InlineData("math.asin(0.75)", 0.848062078981481)] [InlineData("math.acos(-0.25)", 1.8234765819369754)] [InlineData("math.atan(3)", 1.2490457723982544)]
    [InlineData("math.atan(-2, -5)", -2.761086276477428)] [InlineData("math.exp(1)", 2.718281828459045)] [InlineData("math.exp(-10.5)", 2.7536449349747158e-05)] [InlineData("math.log(10)", 2.302585092994046)]
    [InlineData("math.log(0.001953125, 2)", -9.0)] [InlineData("math.log(1000, 10)", 3.0)] [InlineData("math.log(5, 3)", 1.464973520717927)] [InlineData("2 ^ 0.5", 1.4142135623730951)]
    [InlineData("1.5 ^ 37", 3276246.6136118555)] [InlineData("10 ^ -3", 0.001)] [InlineData("7.25 ^ 2.75", 232.23598685007573)] [InlineData("600000 ^ 1.5", 464758001.54489005)]
    public void TheMathematicsIsOurOwnAndRight(string text, double value)
    {
        double got = new ScriptBench().Run("return " + text).Results[0].AsNumber!.Value; Assert.InRange(Math.Abs(got - value), 0, 2 * Math.BitIncrement(Math.Abs(value)) - 2 * Math.Abs(value));
    }

    [Fact]
    public void ChanceComesFromTheSeedAlone()
    {
        string Numbers(long seed) { var bench = new ScriptBench(seed: seed); var t = bench.Run("local s = '' for i = 1, 20 do s = s .. math.random(6) .. ' ' .. math.random() .. ' ' end return s"); return t.Results[0].AsText!; }
        Assert.Equal(Numbers(5), Numbers(5)); Assert.NotEqual(Numbers(5), Numbers(6));
        Assert.Equal("true", ScriptBench.Result("local n = {} for i = 1, 6000 do local d = math.random(6) n[d] = (n[d] or 0) + 1 end for d = 1, 6 do if n[d] < 850 or n[d] > 1150 then return n[d] end end return #n == 6"));
    }
}
