using System;
using System.Collections.Generic;
using System.Text;
using Game.Scripting;
using Xunit;

namespace Game.Tests;

/// <summary>That saving and loading in the middle of anything changes nothing, and that a made-up save can do no harm.</summary>
public class ScriptSaveTests
{
    /// <summary>Runs a program in short pieces, each time in a new machine made from a save of the last. The pieces have different lengths, so over
    /// the programs in Scripts every kind of instruction and every part of the library is interrupted.</summary>
    [Theory, MemberData(nameof(ScriptLanguageTests.Files), MemberType = typeof(ScriptLanguageTests))]
    public void AProgramThatIsSavedAndLoadedAllTheTimeDoesTheSame(string name)
    {
        string text = ScriptBench.File(name + ".lua"); var output = new StringBuilder(); var plain = new ScriptBench(); var whole = plain.Machine.NewTask("main"); whole.Start(plain.Machine.Load("main.lua", text)); whole.Run(10_000_000); Assert.Null(whole.Problem);
        var machine = new ScriptMachine(seed: 1) { Printed = line => output.Append(line).Append('\n') }; var task = machine.NewTask("main"); task.Start(machine.Load("main.lua", text));
        long used = 0; int saves = 0; byte[] last = [];
        for (int piece = 1; task.Run(piece, true) == ScriptStatus.Ready; piece = saves < 500 ? saves % 7 + 1 : 60 + saves % 211 * (saves / 500))
        {
            used += task.Used; last = machine.Save(); saves++; var loaded = ScriptMachine.Restore(last, n => n == "main.lua" ? text : null); Assert.True(loaded.IsExact, loaded.Reason);
            machine = loaded.Machine; machine.Printed = line => output.Append(line).Append('\n'); task = Assert.Single(machine.Tasks); Assert.Equal(last, machine.Save());
        }
        used += task.Used; Assert.Null(task.Problem); Assert.Equal(plain.Printed.ToString(), output.ToString());
        Assert.Equal(whole.Used, used); Assert.Equal(plain.Machine.MemoryCounted, machine.MemoryCounted); Assert.Equal(plain.Machine.Save(), machine.Save());
    }

    private const string Pilot = """
        storage.flights = 0
        local shared, list = 10, {}
        function add(n) shared = shared + n return shared end
        function get() return shared end
        list.me = list list.again = {list, get}
        local waiting = coroutine.create(function(a) local b = coroutine.yield(a + 1) while true do b = b + coroutine.yield(b) end end)
        coroutine.resume(waiting, 1)
        function step(n) local ok, sum = coroutine.resume(waiting, n) return ok, sum, add(1), get(), list.me == list, list.again[2] == get, tostring(list) end
        while true do storage.flights = storage.flights + 1 storage.last = wait(1) end
        """;
    private static ScriptHost Host() => new ScriptHost().WaitingFunction("wait", 1, c => c.Wait((long)c.Number(0) * 50), ScriptParameter.Number("seconds")).Function("ship.stage", 1, _ => { }).Function("ship.gear", 1, _ => { }).Table("flight", "altitude");
    private static ScriptMachine Flying(string text = Pilot) { var machine = new ScriptMachine(Host(), seed: 3); machine.Fields("flight")[0] = 700; var task = machine.NewTask("main"); task.Start(machine.Load("pilot.lua", text)); task.Run(10_000); Assert.Equal(ScriptStatus.Waiting, task.Status); return machine; }
    private static string Step(ScriptMachine machine) { var task = machine.NewTask("step"); task.Start(machine.GetGlobal("step"), 5); task.Run(10_000); Assert.Null(task.Problem); var all = new List<string>(); foreach (var v in task.Results) all.Add(v.AsText ?? v.ToString()); return string.Join(" ", all); }

    [Fact]
    public void WhatIsSharedStaysSharedAndWhatWaitsStillWaits()
    {
        var machine = Flying(); var loaded = ScriptMachine.Restore(machine.Save(), _ => Pilot, Host()); Assert.True(loaded.IsExact, loaded.Reason); var copy = loaded.Machine;
        string first = Step(machine); Assert.StartsWith("true 5 11 11 true true table: ", first); Assert.Equal(first, Step(copy)); Assert.Equal(Step(machine), Step(copy)); Assert.Equal(700, copy.Fields("flight")[0].AsNumber);
        var task = copy.Tasks[0]; Assert.Equal(("main", ScriptStatus.Waiting, "wait", 50L), (task.Name, task.Status, task.WaitingFor, task.WaitNote)); task.Answer(8); task.Run(1000); Assert.Equal(ScriptStatus.Waiting, task.Status);
        var storage = copy.GetGlobal("storage"); Assert.Equal(2, copy.Get(storage, "flights").AsWhole); Assert.Equal(8, copy.Get(storage, "last").AsWhole);
    }

    /// <summary>A mod that was updated gets its <c>storage</c> back and nothing else: its other variables belong to a program that no longer exists.</summary>
    [Theory]
    [InlineData("pilot.lua has changed")] [InlineData("pilot.lua is no longer there")] [InlineData("the game no longer has 'ship.stage'")] [InlineData("the game no longer has 'flight'")]
    public void WhenTheProgramHasChangedOnlyTheStorageIsKept(string reason)
    {
        string pilot = Pilot.Replace("storage.flights = 0", "storage.flights = 0 storage.crew = {'Ada', {hours = 1.5}} storage.crew.back = storage.crew storage.odd = {get = print, step = ship.stage, data = setmetatable({5}, {__index = print})} mine = {ship, flight}");
        string? text = reason.Contains("changed") ? "return 1" : reason.Contains("there") ? null : pilot; var host = new ScriptHost().WaitingFunction("wait", 1, c => c.Wait()).Function("ship.gear", 1, _ => { });
        if (!reason.Contains("ship.stage")) host.Function("ship.stage", 1, _ => { }); if (!reason.Contains("'flight'")) host.Table("flight", "altitude");
        var loaded = ScriptMachine.Restore(Flying(pilot).Save(), _ => text, host); Assert.False(loaded.IsExact); Assert.Equal(reason, loaded.Reason); Assert.Empty(loaded.Machine.Tasks);
        var bench = new ScriptBench(loaded.Machine); Assert.Null(bench.Run("local s = storage print(s.flights, s.crew[1], s.crew[2].hours, s.crew.back == s.crew, s.odd.get, s.odd.step, s.odd.data[1], getmetatable(s.odd.data), mine, step)").Problem);
        Assert.Equal("1\tAda\t1.5\ttrue\tnil\tnil\t5\tnil\tnil\tnil\n", bench.Printed.ToString()); loaded.Machine.Save();
    }

    [Fact]
    public void WhatIsNotASaveIsRefused()
    {
        byte[] save = Flying().Save(); string Why(byte[] bytes) => Assert.Throws<ScriptSaveException>(() => ScriptMachine.Restore(bytes, _ => Pilot, Host())).Message;
        Assert.Contains("not the save of a script", Why([])); Assert.Contains("not the save of a script", Why([.. "{\"a\": 1, \"b\": 2}"u8])); byte[] other = [.. save]; other[0]++; Assert.Contains("another version", Why(other));
        for (int i = 4; i < save.Length; i += 7) { byte[] damaged = [.. save]; damaged[i] ^= 4; Assert.Contains("checksum", Why(damaged)); } Assert.Contains("checksum", Why(save[..^1]));
    }

    /// <summary>A save that says it holds a thousand million things gets no memory for them.</summary>
    [Fact]
    public void InventedNumbersDoNotCostMemory()
    {
        byte[] save = Flying().Save(); long before = GC.GetAllocatedBytesForCurrentThread(); int refused = 0;
        for (int i = 12; i < save.Length; i++)
        {
            byte[] made = [.. save.AsSpan(0, i), 0xff, 0xff, 0xff, 0xff, 0x07, .. save.AsSpan(i + 1)]; BitConverter.TryWriteBytes(made.AsSpan(4), ScriptMachine.Checksum(made.AsSpan(12)));
            try { ScriptMachine.Restore(made, _ => Pilot, Host()); } catch (ScriptSaveException) { refused++; }
        }
        Assert.InRange(refused, save.Length / 2, save.Length); Assert.InRange((GC.GetAllocatedBytesForCurrentThread() - before) / save.Length, 0, 4_000_000);
    }

    /// <summary>The program in a save is only ever named, never carried: a save cannot bring instructions with it.</summary>
    [Fact]
    public void TheProgramIsReadFromTheModAgain()
    {
        var asked = new List<string>(); ScriptMachine.Restore(Flying().Save(), name => { asked.Add(name); return Pilot; }, Host()); Assert.Equal(["pilot.lua"], asked);
        string bytes = Encoding.Latin1.GetString(Flying().Save()); Assert.DoesNotContain("while true do", bytes); Assert.DoesNotContain("shared + n", bytes);
    }
}
