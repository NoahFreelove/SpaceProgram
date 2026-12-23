using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Game.Scripting;
using Xunit;

namespace Game.Tests;

/// <summary>Scripts that want to hang the game, fill its memory or bring it down.</summary>
public class ScriptHostileTests
{
    private const long Memory = 4 << 20;
    public static TheoryData<string> Tricks { get { var names = new TheoryData<string>(); foreach (var (name, _) in ScriptTricks.Programs) names.Add(name); return names; } }

    /// <summary>However it goes about it, a script is over when its instructions are used up, it never has more than its memory, and nothing but our own
    /// errors comes out. What is measured is what .NET really handed out, not what the engine says it did.</summary>
    [Theory, MemberData(nameof(Tricks))]
    public void NoTrickGetsPastTheLimits(string name)
    {
        string text = ScriptTricks.Programs.First(t => t.Name == name).Text; const long budget = 400_000; var bench = new ScriptBench(limits: new() { Memory = Memory }); var machine = bench.Machine; machine.Printed = null;
        var task = machine.NewTask("trick"); task.Start(machine.Load("trick.lua", text)); long before = GC.GetAllocatedBytesForCurrentThread(); var watch = Stopwatch.StartNew(); task.Run(budget); watch.Stop();
        long made = GC.GetAllocatedBytesForCurrentThread() - before; Assert.True(task.Status is ScriptStatus.Finished or ScriptStatus.Failed); Assert.NotEqual(ScriptErrorKind.Internal, task.Problem?.Kind);
        // The last thing it does may take more than was left, but never more than something bounded by its memory.
        Assert.InRange(task.Used, 0, budget + 1_000_000); Assert.InRange(machine.MemoryCounted, 0, 2 * Memory + 100_000);
        // About 50 bytes for each instruction, for errors; and a generous time, because the tests run side by side on machines of all sorts.
        Assert.InRange(made, 0, 80 * task.Used + 1_000_000); Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
        // The machine is none the worse for it.
        task.Start(machine.Load("after.lua", "local t = {} for i = 1, 100 do t[i] = i end return #t")); Assert.Equal(ScriptStatus.Finished, task.Run(500_000)); Assert.Equal(100, task.Results[0].AsWhole);
    }

    /// <summary>The same tricks, cut into pieces: saved, loaded and gone on with.</summary>
    [Theory, MemberData(nameof(Tricks))]
    public void NoTrickIsConfusedBySaving(string name)
    {
        string text = ScriptTricks.Programs.First(t => t.Name == name).Text; var limits = new ScriptLimits { Memory = 1 << 20 }; string? Text(string file) => file == "trick.lua" ? text : null;
        var whole = new ScriptMachine(limits: limits, seed: 3); var a = whole.NewTask("trick"); a.Start(whole.Load("trick.lua", text)); var pieces = new ScriptMachine(limits: limits, seed: 3); var b = pieces.NewTask("trick"); b.Start(pieces.Load("trick.lua", text));
        for (int i = 0; i < 4 && a.Status == ScriptStatus.Ready; i++)
        {
            a.Run(20_011, true); b.Run(20_011, true); Assert.Equal(a.Status, b.Status); Assert.Equal(a.Problem?.ToString(), b.Problem?.ToString());
            var loaded = ScriptMachine.Restore(pieces.Save(), Text, limits: limits); Assert.True(loaded.IsExact); pieces = loaded.Machine; b = Assert.Single(pieces.Tasks);
        }
        Assert.Equal(whole.Save(), pieces.Save());
    }

    /// <summary>Runs something on a stack of its own. Whatever this process has not run before needs more of it, because .NET has not made it small yet.
    /// So each of these tests has to pass alone, in a process of its own, and not only after all the others.</summary>
    private static Exception? OnStack(int kilobytes, Action run)
    {
        _ = new ScriptMachine(); // the library is made once, for everybody
        Exception? caught = null; var thread = new Thread(() => { try { run(); } catch (Exception e) { caught = e; } }, kilobytes << 10); thread.Start(); thread.Join(); return caught;
    }

    /// <summary>Whoever calls has to have some room left. If not, that is an exception and never the end of the process, wherever it happens.</summary>
    [Theory]
    [InlineData(140)] [InlineData(160)] [InlineData(180)] [InlineData(200)] [InlineData(220)] [InlineData(240)] [InlineData(260)] [InlineData(300)] [InlineData(400)]
    public void TooLittleStackIsAnException(int kilobytes)
    {
        int refused = 0;
        Assert.Null(OnStack(kilobytes, () =>
        {
            foreach (var (_, text) in ScriptTricks.Sources(20_000)) try { new ScriptMachine().Load("source.lua", text); } catch (ScriptException) { } catch (InsufficientExecutionStackException) { refused++; }
            foreach (var (_, text) in ScriptTricks.Programs)
            {
                var machine = new ScriptMachine(); var task = machine.NewTask("trick");
                try { task.Start(machine.Load("trick.lua", text)); task.Run(50_000); } catch (InsufficientExecutionStackException) { refused++; Assert.NotEqual(ScriptStatus.Ready, task.Status); }
            }
        }));
        if (kilobytes <= 160) Assert.True(refused > 0);
    }

    /// <summary>The texts are as long as they may be. The stack is smaller than that of any thread .NET makes: how deep the parser and the compiler go must not depend on the text.</summary>
    [Fact]
    public void NoSourceTextGetsPastTheLimits()
    {
        Assert.Null(OnStack(1024, () =>
        {
            foreach (var (name, text) in ScriptTricks.Sources(200_000))
            {
                var machine = new ScriptMachine(); long before = GC.GetAllocatedBytesForCurrentThread(); ScriptProblem? problem = null; var watch = Stopwatch.StartNew();
                try { machine.Load("source.lua", text); } catch (ScriptException e) { problem = e.Problem; }
                long made = GC.GetAllocatedBytesForCurrentThread() - before; Assert.True(problem is null or { Kind: ScriptErrorKind.Syntax, Message.Length: < 300 }, $"{name}: {problem}"); Assert.True(made < 250L * text.Length, $"{name}: {made:N0} bytes"); Assert.True(watch.Elapsed.TotalSeconds < 5, name);
            }
        }));
    }

    /// <summary>The deepest that everything goes, on a stack smaller than that of any thread .NET makes: whatever is written in C# must not go deeper because a script does.</summary>
    [Fact]
    public void ADeepScriptNeedsNoDeepStack()
    {
        var deep = ScriptTricks.Programs.Where(t => t.Name.Contains("recursion") || t.Name.Contains("tower") || t.Name.Contains("inside") || t.Name.Contains("deep") || t.Name.Contains("themselves") || t.Name.Contains("itself") || t.Name.Contains("pcall of") || t.Name.Contains("chain") || t.Name.Contains("round")).ToArray(); Assert.InRange(deep.Length, 12, 40);
        Assert.Null(OnStack(1024, () =>
        {
            foreach (var (name, text) in deep) { var bench = new ScriptBench(limits: new() { Memory = 64 << 20, Coroutines = 5000 }); var task = bench.Run(text, 1_000_000); Assert.NotEqual(ScriptErrorKind.Internal, task.Problem?.Kind); ScriptMachine.Restore(bench.Machine.Save(), _ => text, limits: bench.Machine.Limits); }
        }));
    }

    /// <summary>One of each kind of thing, made twenty thousand times and kept: the engine must have counted at least what .NET handed out for it.</summary>
    [Theory]
    [InlineData("{}")] [InlineData("{1}")] [InlineData("{1, 2, 3, 4, 5}")] [InlineData("{x = 1}")] [InlineData("{a = 1, b = 2, c = 3, d = 4, e = 5, f = 6, g = 7, h = 8, i = 9}")] [InlineData("{[1.5] = i, i}")]
    [InlineData("'k' .. i")] [InlineData("i .. ''")] [InlineData("i + 0.5 .. ''")] [InlineData("('abc'):rep(i % 50)")] [InlineData("('abcdef'):upper() .. i")] [InlineData("(('a'):rep(20):gsub('a', 'bb'))")] [InlineData("(('a'):rep(20):gsub('a', function() return 'bb' end))")] [InlineData("('%d %s'):format(i, 'x')")]
    [InlineData("table.concat({i, i, i}, ', ')")] [InlineData("table.pack(i, i, i)")] [InlineData("{('a b c d'):match('(%w) (%w) (%w)')}")] [InlineData("utf8.char(8364, i)")]
    [InlineData("function() return i end")] [InlineData("function() return t, i end")] [InlineData("coroutine.create(print)")] [InlineData("coroutine.wrap(function() end)")] [InlineData("(function() local c = coroutine.create(function() coroutine.yield() end) coroutine.resume(c) return c end)()")]
    [InlineData("setmetatable({}, {})")] [InlineData("string.gmatch('abc', '.')")] [InlineData("(function() local u = {1, 2, 3, 4} table.sort(u) return u end)()")] [InlineData("(function() local u = {3, 2, 1} table.sort(u, function(a, b) return a < b end) return u end)()")]
    public void EverythingIsCountedInFull(string value)
    {
        var bench = new ScriptBench(limits: new() { Memory = 1L << 32, Coroutines = 1_000_000 }); var task = bench.Machine.NewTask("count"); var text = bench.Machine.Load("count.lua", $"local t = {{}} for i = 1, 20000 do t[i] = {value} end return t");
        task.Start(text); task.Run(1000, true); // whatever .NET prepares the first time
        long counted = bench.Machine.MemoryCounted, before = GC.GetAllocatedBytesForCurrentThread(); task.Run(100_000_000); long made = GC.GetAllocatedBytesForCurrentThread() - before; counted = bench.Machine.MemoryCounted - counted;
        Assert.Equal(ScriptStatus.Finished, task.Status); Assert.InRange(made, 100_000, counted + counted / 50 + 5_000);
    }

    /// <summary>What becomes garbage is not taken off the count at once, but it does not count for ever either.</summary>
    [Fact]
    public void GarbageIsForgottenInTheEnd()
    {
        var bench = new ScriptBench(limits: new() { Memory = 1 << 20 }); var task = bench.Run("for i = 1, 100000 do local t = {i, tostring(i)} end return 'done'"); Assert.Null(task.Problem);
        task = bench.Run("kept = {} for i = 1, 100000 do kept[i % 1000 + 1] = {i, tostring(i)} end return 'done'"); Assert.Null(task.Problem);
        task = bench.Run("for i = 1, 100000 do kept[i] = {i, tostring(i)} end"); Assert.Equal(ScriptErrorKind.Memory, task.Problem!.Kind);
        // It was the script's own table that was too large. Without it there is room again.
        bench.Machine.SetGlobal("kept", ScriptValue.Nil); Assert.Null(bench.Run("local t = {} for i = 1, 1000 do t[i] = {} end").Problem);
    }

    [Theory]
    [InlineData("pcall(function() while true do end end) return 'free'")]
    [InlineData("xpcall(function() while true do end end, function() return 1 end) return 'free'")]
    [InlineData("coroutine.resume(coroutine.create(function() while true do end end)) return 'free'")]
    [InlineData("pcall(coroutine.wrap(function() pcall(string.rep, 'x', 100000) while true do end end)) return 'free'")]
    [InlineData("pcall(string.find, ('a'):rep(400000), ('a*'):rep(20) .. 'b') return 'free'")]
    [InlineData("pcall(table.sort, {3, 2, 1}, function() while true do end end) return 'free'")]
    [InlineData("pcall(string.gsub, 'abc', '.', function() while true do end end) return 'free'")]
    [InlineData("pcall(tostring, setmetatable({}, {__tostring = function() while true do end end})) return 'free'")]
    public void ASpentBudgetCannotBeCaught(string text) => Assert.Equal(ScriptErrorKind.Budget, ScriptBench.Problem(text, budget: 100_000).Kind);

    [Theory]
    [InlineData("local t = {} pcall(function() while true do t[#t + 1] = {} end end) return 'free'")]
    [InlineData("local s = {} pcall(function() while true do s[#s + 1] = ('x'):rep(100000 + #s) end end) return 'free'")]
    [InlineData("local t = {} pcall(function() while true do t[#t + 1] = coroutine.create(print) end end) return 'free'")]
    public void NeitherCanSpentMemory(string text) => Assert.Equal(ScriptErrorKind.Memory, ScriptBench.Problem(text, new() { Memory = 2 << 20 }).Kind);
}
