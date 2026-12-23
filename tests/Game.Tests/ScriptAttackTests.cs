using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Game.Scripting;
using Xunit;

namespace Game.Tests;

/// <summary>Holes that were found by attacking the script engine on 23 December 2026, each of them once open. Where a script made the game work without paying, the test
/// looks at what was charged and at what .NET handed out, not at the clock.</summary>
public class ScriptAttackTests
{
    /// <summary>Runs <paramref name="setup"/>, then <paramref name="body"/> as a function of its own, and says what that alone was charged and what .NET handed out for it.</summary>
    private static (long Used, long Made, ScriptTask Task) Measure(string setup, string body, Func<string, string?>? modules = null)
    {
        var machine = new ScriptMachine(findModule: modules); var task = machine.NewTask("attack"); task.Start(machine.Load("attack.lua", $"{setup} return function() {body} end")); Assert.Equal(ScriptStatus.Finished, task.Run(100_000_000));
        var attack = task.Results[0]; task.Start(attack); task.Run(100_000_000); task.Start(attack); long before = GC.GetAllocatedBytesForCurrentThread(); task.Run(100_000_000); return (task.Used, GC.GetAllocatedBytesForCurrentThread() - before, task);
    }

    // ---- work that was not paid for

    /// <summary>Every one of these looks at half a million bytes or a quarter of a million entries. At most 64 bytes, or one entry, may come with an instruction.</summary>
    [Theory]
    [InlineData("local s = ('b'):rep(524288)", "string.find('a', s)", 524288 / 64)]
    [InlineData("local s, w = ('a'):rep(524288), ('b'):rep(33)", "string.find(s, w, 1, true)", 524288 / 64)]
    [InlineData("local s = '[' .. ('b'):rep(500000)", "pcall(string.find, 'a', s)", 500000 / 64)]
    [InlineData("local t = {} for i = 1, 250000 do t[i] = '' end", "pcall(table.concat, t, '', 1, #t + 1)", 250000)]
    [InlineData("local s = ('a'):rep(100000)", "string.gsub(s, '', '')", 300000)]
    [InlineData("local s = ('\\xff'):rep(524288)", "print(s)", 524288)]
    public void WhateverIsLookedAtIsPaidFor(string setup, string body, long least) => Assert.InRange(Measure(setup, body).Used, least, 100_000_000);

    /// <summary>A number of three hundred digits takes a hundred times as long to write as one of three, the rest of a division of the largest by the smallest as well.</summary>
    [Theory]
    [InlineData("local x = 1.7976931348623157e308", "string.format('%.0f', x)", 600)]
    [InlineData("local x = 5.5", "string.format('%.0f', x)", 0)]
    [InlineData("local a, b = 1.7e308, 2.3e-308", "local x = a % b", 30)]
    [InlineData("local a, b = 1.7e308, 2.3e-308", "local x = math.fmod(a, b)", 30)]
    public void LongNumbersCostMore(string setup, string body, long least) => Assert.InRange(Measure(setup, body).Used, least, least + 200);

    /// <summary>These made whole new texts out of a text of half a megabyte, only to say in forty letters that something is wrong with it. The first two charged nothing for it at all.</summary>
    [Theory]
    [InlineData("local s = ('\\xff'):rep(524288)", "pcall(function() local a return a[s] end)")]
    [InlineData("local s = ('\\xff'):rep(524288)", "pcall(require, s)")]
    [InlineData("local s = ('\\xff'):rep(524288)", "pcall(function() error(s) end)")]
    [InlineData("local s = ('a'):rep(524288)", "tonumber(s, 36)")]
    public void AMistakeWithALongTextMakesNoLongTexts(string setup, string body) => Assert.InRange(Measure(setup, body).Made, 0, 50_000);

    /// <summary>What stops a script is described after its budget is spent, so nobody pays for it. This one took minutes: each "main.lua:1: " at the front was taken off by copying all the rest.</summary>
    [Fact]
    public void TheLastWordsOfAScriptAreShort()
    {
        var machine = new ScriptMachine(); var task = machine.NewTask("words"); task.Start(machine.Load("main.lua", new string('\n', 2000) + "error(('main.lua:1999: '):rep(20000) .. ('x'):rep(100000), 0)")); long before = GC.GetAllocatedBytesForCurrentThread();
        task.Run(1_000_000); Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4_000_000); Assert.InRange(task.Problem!.Message.Length, 1, 2_100); Assert.Equal(("main.lua", 1999), (task.Problem.File, task.Problem.Line));
        // What it says at the beginning is what counts, and a short one is left as it is.
        Assert.Equal("only this", ScriptBench.Problem("error('only this')").Message); Assert.StartsWith("so it begins xxx", ScriptBench.Problem("error('so it begins ' .. ('x'):rep(400000))").Message);
    }

    /// <summary>The bytes of a text that is not UTF-8 came out changed when an error got its place put before it.</summary>
    [Fact]
    public void AnErrorKeepsItsBytes() => Assert.Equal("test.lua:1: 255 1 254", ScriptBench.Result("local _, e = pcall(function() error('\\xff\\1\\xfe') end) return e:sub(1, 12) .. table.concat({e:byte(13, -1)}, ' ')"));
}
