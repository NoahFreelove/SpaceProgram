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
    [InlineData("local s = ('b'):rep(524288)", "string.find('a', s)", 524288 / 8)]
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

    /// <summary>Finding good words for a mistake can take longer than the script did: a search for a name like the wrong one, or for a line far down a long file. Each took
    /// three milliseconds, and a script can make a mistake at every event.</summary>
    [Fact]
    public void GoodWordsForAMistakeArePaidFor()
    {
        static long Used(string text, string? says) { var task = new ScriptBench().Run(text, 10_000_000); Assert.NotNull(task.Problem); if (says is not null) Assert.Contains(says, task.Problem.ToString()); return task.Used; }
        string names = string.Join(" ", Enumerable.Range(1000, 500).Select(i => $"{new string('b', 34)}_{i} = 1")); long start = new ScriptBench().Run(names).Used;
        Assert.InRange(Used($"{names} local x = {new string('a', 39)}.y", "is nil") - start, 500 * 180, 1_000_000); Assert.InRange(Used(new string('\n', 300_000) + "error('here')", "300001"), 100_000, 1_000_000);
        // What a script of ordinary size pays.
        Assert.InRange(Used("altitude = 5 speed = 7 heading = 90 local x = altitud.y", "Did you mean 'altitude'?"), 500, 700);
    }

    /// <summary>The bytes of a text that is not UTF-8 came out changed when an error got its place put before it.</summary>
    [Fact]
    public void AnErrorKeepsItsBytes() => Assert.Equal("test.lua:1: 255 1 254", ScriptBench.Result("local _, e = pcall(function() error('\\xff\\1\\xfe') end) return e:sub(1, 12) .. table.concat({e:byte(13, -1)}, ' ')"));

    // ---- memory that was not counted

    /// <summary>A program was only counted once it was finished, and by then the count had often begun anew without it.</summary>
    [Fact]
    public void AProgramCountsWhileItIsCompiled()
    {
        var machine = new ScriptMachine(); machine.Load("many.lua", string.Concat(Enumerable.Repeat("function a()end ", 15_000))); Assert.InRange(machine.MemoryCounted, 15_000 * 290, 8 << 20);
        var e = Assert.Throws<ScriptException>(() => new ScriptMachine(limits: new() { Memory = 4 << 20 }).Load("more.lua", string.Concat(Enumerable.Repeat("function a()end ", 32_000)))); Assert.Contains("memory", e.Message);
    }

    /// <summary>A function is called by what it is put in. That can be half the program, and with functions inside functions it was kept once for each: fifty megabytes for one text.</summary>
    [Fact]
    public void AFunctionHasAShortName()
    {
        string text = string.Concat(Enumerable.Repeat("a[function() ", 40)) + "--[[" + new string('x', 400_000) + "]] error('here')" + string.Concat(Enumerable.Repeat(" end] = function() end", 40)); var machine = new ScriptMachine();
        long before = GC.GetAllocatedBytesForCurrentThread(); machine.Load("names.lua", text); Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 10_000_000);
        var problem = ScriptBench.Problem("local t = {} t[ [[" + new string('x', 5000) + "]] ] = function() error('here') end for _, f in pairs(t) do f() end"); Assert.All(problem.Trace, step => Assert.InRange(step.Length, 0, 200));
    }

    /// <summary>A script that ended with more than it may hold cost the game a look through all of its memory for every text that the game made for it.</summary>
    [Fact]
    public void TheGameDoesNotPayForAScriptThatHoldsTooMuch()
    {
        const string fill = "K = {} function idle() end for i = 1, count do K[i] = function() return i end end"; int low = 1000, high = 30_000; var limits = new ScriptLimits { Memory = 1 << 20 };
        (ScriptMachine, ScriptTask) Fill(int count) { var m = new ScriptMachine(limits: limits); m.SetGlobal("count", count); var t = m.NewTask("fill"); t.Start(m.Load("fill.lua", fill)); t.Run(100_000_000); return (m, t); }
        while (high - low > 1) { int middle = (low + high) / 2; if (Fill(middle).Item2.Status == ScriptStatus.Finished) low = middle; else high = middle; }
        var (machine, task) = Fill(low); Assert.True(machine.MemoryCounted > limits.Memory); int counts = machine.Counts;
        for (int i = 0; i < 1000; i++) machine.Text("something the game has to say"); Assert.InRange(machine.Counts - counts, 0, 1);
        // The script finds out as soon as it runs again, and once it lets go, it goes on.
        task.Start(machine.GetGlobal("idle")); task.Run(1000); Assert.Equal(ScriptErrorKind.Memory, task.Problem!.Kind); machine.SetGlobal("K", ScriptValue.Nil); task.Start(machine.GetGlobal("idle")); Assert.Equal(ScriptStatus.Finished, task.Run(100_000));
    }

    /// <summary>A script that was stopped while it held too much is refused at its first step ever after. To find that out everything is gone through, which took a few
    /// milliseconds for every event and counted as five hundred instructions.</summary>
    [Theory]
    [InlineData("function event() local t = {1, 2, 3, 4, 5, 6, 7, 8} end while true do local last = K K = function() return last end end")]
    [InlineData("function event() coroutine.create(print) end all = {} for i = 1, 60000 do local last = K K = function() return last end end for i = 1, 1000 do all[i] = coroutine.create(print) end")]
    public void BeingRefusedForTooMuchIsPaidFor(string fill)
    {
        var machine = new ScriptMachine(); var task = machine.NewTask("fill"); task.Start(machine.Load("fill.lua", fill)); task.Run(100_000_000); Assert.Equal(ScriptErrorKind.Memory, task.Problem!.Kind);
        int counts = machine.Counts; long used = 0; for (int i = 0; i < 100; i++) { task.Start(machine.GetGlobal("event")); task.Run(10_000); Assert.Equal(ScriptStatus.Failed, task.Status); used += task.Used; }
        Assert.InRange(machine.Counts - counts, 1, used / 50_000 + 2);
    }

    /// <summary>A script that makes nothing itself and only keeps what the game gives it could keep as much as it liked.</summary>
    [Fact]
    public void WhatTheGameGivesIsLimitedToo()
    {
        var machine = new ScriptMachine(limits: new() { Memory = 1 << 20 }); var task = machine.NewTask("keep"); task.Start(machine.Load("keep.lua", "local t, i = {}, 0 for n = 1, 1000 do t[n] = true end function keep(s) i = i + 1 t[i] = s end")); task.Run(100_000); var keep = machine.GetGlobal("keep"); int kept = 0;
        for (; kept < 1000 && task.Status == ScriptStatus.Finished; kept++) { task.Start(keep, machine.Text(new string('x', 10_000))); task.Run(1000); }
        Assert.Equal(ScriptErrorKind.Memory, task.Problem!.Kind); Assert.InRange(kept, 100, 220);
    }

    // ---- the same everywhere

    /// <summary>In some countries the sign of a negative number is another one, and a script can read its error messages.</summary>
    [Fact]
    public void MessagesDoNotDependOnTheCountry()
    {
        const string text = "local all = {} for _, f in ipairs{function() table.insert({}, -5, 1) end, function() table.remove({}, -5) end, function() table.concat({}, '', -5, -4) end, function() math.random(-3, -5) end} do all[#all + 1] = select(2, pcall(f)) end return table.concat(all, ' ')";
        string here = ScriptBench.Result(text); var culture = CultureInfo.CurrentCulture; Assert.Contains("-5", here);
        try { var other = (CultureInfo)CultureInfo.InvariantCulture.Clone(); other.NumberFormat.NegativeSign = "minus "; CultureInfo.CurrentCulture = other; Assert.Equal(here, ScriptBench.Result(text)); } finally { CultureInfo.CurrentCulture = culture; }
    }

    /// <summary>Compared with a real Lua over 56,000 random patterns, formats and numbers: a place is not a text, so nothing is the same as it again.</summary>
    [Fact]
    public void APlaceDoesNotComeAgain() => Assert.Equal("nil 0 1 2 a 2", ScriptBench.Result("return tostring(string.find('b-](', '()%1')), select(2, string.gsub('aa', '()%1', 'x')), string.find('aa', '(a)()%1')"));

    /// <summary>The bits of a nan differ between processors. If one is a constant of a program, a save from another computer looks like one of another program.</summary>
    [Fact]
    public void NoProgramHasANanAmongItsConstants()
    {
        var machine = new ScriptMachine(); foreach (string sum in new[] { "0/0", "-(0/0)", "0.0 % 0", "1e999 - 1e999", "2 * (0/0)" }) Assert.DoesNotContain(((Closure)machine.Load("nan.lua", $"return {sum}").Tag!).Code.Constants, k => k.AsNumber is double.NaN);
        Assert.Equal("nan nan", ScriptBench.Result("return tostring(0/0), tostring(-(0/0))"));
    }

    /// <summary>Two texts with the same hash, the longer sort, in a small table: finding the second one was charged or not, depending on whether it had been looked for before. A save forgets that.</summary>
    [Fact]
    public void ASaveDoesNotChangeWhatCollisionsCost()
    {
        static ulong Mix(ulong h) { h *= 0xFF51AFD7ED558CCD; return h ^ h >> 32; }
        static ulong State(string text) { ulong h = unchecked(72UL * 0x9E3779B97F4A7C15) ^ 0x5851F42D4C957F2D; foreach (var part in Encoding.ASCII.GetBytes(text).Chunk(8)) h = Mix(h ^ BitConverter.ToUInt64(part)); return h; }
        string one = new('a', 64), two = new('b', 64); byte[] last = BitConverter.GetBytes(BitConverter.ToUInt64(Encoding.ASCII.GetBytes("12345678")) ^ State(one) ^ State(two)); string lastOfTwo = string.Concat(last.Select(b => $"\\x{b:x2}"));
        string text = $"local t = {{}} t['{one}12345678'] = 1 t['{two}{lastOfTwo}'] = 2 local n = 0 for i = 1, 1000 do n = n + t['{two}{lastOfTwo}'] end return n"; var whole = new ScriptBench().Run(text); Assert.Equal(2000, whole.Results[0].AsWhole);
        var machine = new ScriptMachine(seed: 1); var task = machine.NewTask("test"); task.Start(machine.Load("test.lua", text)); long used = 0;
        while (task.Run(50, true) == ScriptStatus.Ready) { used += task.Used; machine = ScriptMachine.Restore(machine.Save(), _ => text).Machine; task = machine.Tasks[0]; }
        Assert.Equal(whole.Used, used + task.Used);
    }

    /// <summary><c>type(nil)</c> and <c>tostring(nil)</c> gave two texts that became one in a save.</summary>
    [Fact]
    public void ASaveOfASaveIsTheSame()
    {
        const string text = "a, b, c = type(nil), tostring(nil), tostring(true) while true do end"; var machine = new ScriptMachine(); var task = machine.NewTask("main"); task.Start(machine.Load("main.lua", text)); task.Run(1000, true);
        byte[] save = machine.Save(); Assert.Equal(save, ScriptMachine.Restore(save, _ => text).Machine.Save());
    }

    // ---- made-up saves

    private const string Waiter = "local m = setmetatable({}, {__concat = function() return wait(1) end}) storage.t = {} function go() end local s = m .. 'x' return s";
    private static ScriptHost Waits() => new ScriptHost().WaitingFunction("wait", 1, c => c.Wait(7), ScriptParameter.Any("what")).Function("quick", 1, _ => { });
    private static (ScriptMachine Machine, ScriptTask Task) Waiting() { var machine = new ScriptMachine(Waits()); var task = machine.NewTask("main"); task.Start(machine.Load("main.lua", Waiter)); task.Run(10_000); Assert.Equal(ScriptStatus.Waiting, task.Status); return (machine, task); }

    /// <summary>Changes a machine from the inside, as somebody who writes a save by hand would, and gives what the save makes of it.</summary>
    private static ScriptMachine Forged(Action<ScriptMachine, ScriptTask> change) { var (machine, task) = Waiting(); change(machine, task); var loaded = ScriptMachine.Restore(machine.Save(), _ => Waiter, Waits()); Assert.True(loaded.IsExact, loaded.Reason); return loaded.Machine; }

    [Fact]
    public void AnAnswerToAForgedTaskIsNoExceptionForTheGame()
    {
        var machine = Forged((_, task) => { var co = task.Current!; ref var frame = ref co.Frames[co.Depth - 1]; frame.After = After.Concat; frame.Return = co.Stack.Length; }); var task = machine.Tasks[0]; task.Answer(1); Assert.Equal((ScriptStatus.Failed, ScriptErrorKind.Internal), (task.Status, task.Problem!.Kind));
    }

    [Fact]
    public void AForgedTaskIsWhatItSaysItIs()
    {
        Assert.Throws<ScriptSaveException>(() => Forged((_, task) => { task.Stop(); task.Status = ScriptStatus.Failed; })); // failed without a problem
        Assert.Throws<ScriptSaveException>(() => Forged((_, task) => task.WaitingFor = null));
        Assert.Throws<ScriptSaveException>(() => Forged((_, task) => task.WaitingFor = "quick")); // that one never waits
        Assert.Throws<ScriptSaveException>(() => Forged((_, task) => task.WaitingFor = "nothing"));
        Assert.Equal("wait", Forged((_, _) => { }).Tasks[0].WaitingFor);
    }

    /// <summary>Whether a register holds a variable that functions share is known only to the program. A save can put one where a plain value belongs, and then the game gets to see it.</summary>
    [Fact]
    public void TheGameCanLookAtWhateverAForgedScriptGivesIt()
    {
        var odd = new ScriptValue(new Cell()); Assert.Equal(ScriptKind.Nil, odd.Kind); Assert.Null(odd.AsText); Assert.Null(odd.AsNumber); Assert.Null(odd.AsBoolean); _ = odd.ToString();
    }

    /// <summary>When the program has changed, only the storage is read, and there nobody counted the steps past keys that collide: a save of a few megabytes took minutes.</summary>
    [Fact]
    public void KeysThatCollideInASaveAreNotGoneThroughForEver()
    {
        const int Many = 60_000; ulong inverse = 1; for (int i = 0; i < 6; i++) inverse = unchecked(inverse * (2 - 0x9E3779B97F4A7C15 * inverse));
        var (machine, _) = Waiting(); var table = (Table)machine.Get(machine.GetGlobal("storage"), "t").Tag!; table.Nodes = new Table.Node[65536]; table.Used = Many; // written without laying them out
        for (int i = 0; i < Many; i++) { table.Nodes[i].Key = unchecked((long)(((ulong)i << 48) * inverse)); table.Nodes[i].Value = 1; }
        Assert.Equal(1, table.Nodes.AsSpan(0, Many).ToArray().Select(n => Table.HashOf(n.Key.Bits) & 0xFFFF).Distinct().Count());
        Assert.Throws<ScriptSaveException>(() => ScriptMachine.Restore(machine.Save(), _ => "return 1", Waits())); Assert.Throws<ScriptSaveException>(() => ScriptMachine.Restore(machine.Save(), _ => Waiter, Waits()));
    }

    /// <summary>The number of things in a save was believed before the first of them was read, and every byte of a long save got sixteen. Tasks were not counted at all.</summary>
    [Fact]
    public void AForgedSaveGetsNoMoreMemoryThanAScript()
    {
        byte[] real = new ScriptMachine().Save(); static byte[] Number(int n) { var all = new List<byte>(); for (; n > 127; n >>= 7) all.Add((byte)(n | 128)); all.Add((byte)n); return [.. all]; }
        long Made(byte[] save) { BitConverter.TryWriteBytes(save.AsSpan(4), ScriptMachine.Checksum(save.AsSpan(12))); long before = GC.GetAllocatedBytesForCurrentThread(); Assert.Throws<ScriptSaveException>(() => ScriptMachine.Restore(save, _ => null)); return GC.GetAllocatedBytesForCurrentThread() - before; }
        // The magic number, the checksum and the library's fingerprint are real. Then no files, a seed, seven zeros, and eight million things.
        Assert.InRange(Made([.. real[..20], 0, .. new byte[8], .. new byte[7], .. Number(8_000_000), .. new byte[8_000_000]]), 0, 10_000_000);
        Assert.InRange(Made([.. real, .. new byte[40_000_000]]), 0, 10_000_000);
        var machine = new ScriptMachine(); for (int i = 0; i < 300_000; i++) machine.NewTask(""); Assert.Throws<ScriptSaveException>(() => ScriptMachine.Restore(machine.Save(), _ => null));
    }

    /// <summary>Texts that belong to the program are not counted, so a save must not be able to bring its own.</summary>
    [Fact]
    public void ASaveCannotBringTextsThatDoNotCount()
    {
        var machine = Forged((m, _) => m.Globals.Put(ScriptString.Constant("mine"), ScriptValue.Of(ScriptString.Constant(new string('x', 100_000))))); var text = (ScriptString)machine.GetGlobal("mine").Tag!; Assert.False(text.Fixed); Assert.Equal(100_000, text.Length);
    }

    // ---- the game's side

    /// <summary>What goes wrong in the game's own code comes out of <c>Run</c>. It was called a mistake of the script engine, and nobody would have looked for it.</summary>
    [Fact]
    public void AMistakeInPrintedIsTheGames()
    {
        var machine = new ScriptMachine { Printed = _ => throw new FormatException("ours") }; var task = machine.NewTask("print"); task.Start(machine.Load("print.lua", "pcall(print, 1) return 1")); Assert.Throws<FormatException>(() => task.Run(1000)); Assert.Equal(ScriptStatus.Failed, task.Status);
    }

    /// <summary>A game that has overdrawn its own account gives less than nothing. That must not become a debt of the script.</summary>
    [Fact]
    public void LessThanNothingIsNothing()
    {
        var machine = new ScriptMachine(); var task = machine.NewTask("count"); task.Start(machine.Load("count.lua", "local n = 0 for i = 1, 10 do n = n + i end return n")); for (int i = 0; i < 5; i++) Assert.Equal(ScriptStatus.Ready, task.Run(-1_000_000, true)); Assert.Equal(ScriptStatus.Ready, task.Run(long.MinValue, true));
        Assert.Equal(ScriptStatus.Finished, task.Run(1000, true)); Assert.Equal(55, task.Results[0].AsWhole);
    }

    /// <summary>Whole numbers whose two halves cancel out had the same place in a dictionary of the compiler. A program of nothing but those took two seconds to read, and no budget covers that.</summary>
    [Fact]
    public void ConstantsThatCollideAreReadAsFast()
    {
        double Time(Func<uint, uint> low) { string text = "return {" + string.Concat(Enumerable.Range(0, 20_000).Select(i => $"0x{i:x8}{low((uint)i):x8},")) + "}"; double best = double.MaxValue; for (int i = 0; i < 3; i++) { var watch = System.Diagnostics.Stopwatch.StartNew(); new ScriptMachine().Load("constants.lua", text); best = Math.Min(best, watch.Elapsed.TotalSeconds); } return best; }
        Assert.InRange(Time(i => i ^ 0x5a5a5a5a), 0, 20 * Time(i => i * 77_777) + .1);
    }
}
