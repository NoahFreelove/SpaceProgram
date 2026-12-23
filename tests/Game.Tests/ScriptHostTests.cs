using System;
using System.Collections.Generic;
using System.Linq;
using Game.Scripting;
using Xunit;

namespace Game.Tests;

/// <summary>The side of the script engine that the game sees.</summary>
public class ScriptHostTests
{
    private double _throttle; private int _calls;
    private ScriptHost Ship() => new ScriptHost()
        .Function("ship.set_throttle", 20, c => { _calls++; _throttle = c.Number(0); }, ScriptParameter.Number("throttle", 0, 1))
        .Function("ship.stage", 20, c => { _calls++; if (c.Whole(0) > 3) throw c.Fail($"there is no stage {c.Whole(0)}"); c.Return(c.Whole(0) * 2); c.Return(c.Text(1) + "!"); c.Return(c.Boolean(2)); }, ScriptParameter.Whole("stage", 1, 9), ScriptParameter.Text("reason", 5).Optional(), ScriptParameter.Boolean("now").Optional())
        .WaitingFunction("wait", 5, c => c.Wait((long)(c.Number(0) * 50)), ScriptParameter.Number("seconds", 0))
        .Function("broken", 1, _ => throw new InvalidOperationException("our own mistake"))
        .Table("flight", "altitude", "speed");

    [Fact]
    public void FunctionsGetWhatTheyAskedFor()
    {
        var bench = new ScriptBench(Ship()); Assert.Null(bench.Run("ship.set_throttle(0.5) ship.set_throttle(1 / 4) print(ship.stage(2, 'go', true)) print(ship.stage(3)) print(ship.stage(3.0, nil))").Problem);
        Assert.Equal(0.25, _throttle); Assert.Equal("4\tgo!\ttrue\n6\t!\tfalse\n6\t!\tfalse\n", bench.Printed.ToString());
    }

    [Theory]
    [InlineData("ship.set_throttle(2)", "ship.set_throttle: 'throttle' should be a number from 0 to 1, but got 2")]
    [InlineData("ship.set_throttle()", "ship.set_throttle: 'throttle' should be a number from 0 to 1, but nothing was given for it")]
    [InlineData("ship.set_throttle(0/0)", "ship.set_throttle: 'throttle' should be a number from 0 to 1, but got nan")]
    [InlineData("local power ship.set_throttle(power)", "ship.set_throttle: 'throttle' should be a number from 0 to 1, but 'power' is nil")]
    [InlineData("ship.stage(1.5)", "ship.stage: 'stage' should be a whole number from 1 to 9, but got 1.5")]
    [InlineData("ship.stage(1, 'much too long')", "ship.stage: 'reason' should be a text of at most 5 bytes, but got the text \"much too long\"")]
    [InlineData("ship.stage(1, {})", "ship.stage: 'reason' should be a text of at most 5 bytes, but got a table")]
    [InlineData("ship.stage(1, 'a', 1)", "ship.stage: 'now' should be true or false, but got 1")]
    public void WrongArgumentsNeverArrive(string text, string message)
    {
        var task = new ScriptBench(Ship()).Run(text); Assert.Equal(message, task.Problem!.Message); Assert.Equal(0, _calls);
    }

    [Fact]
    public void AFunctionCanRefuseAndTheScriptCanCatchIt()
    {
        var bench = new ScriptBench(Ship()); var task = bench.Run("print(pcall(ship.stage, 4))\nship.stage(5)");
        Assert.Equal("false\ttest.lua:1: there is no stage 4\n", bench.Printed.ToString()); Assert.Equal("there is no stage 5", task.Problem!.Message); Assert.Equal(2, task.Problem.Line);
    }

    [Fact]
    public void AMistakeOfTheGameComesOutAndTheMachineIsStillWell()
    {
        var bench = new ScriptBench(Ship()); var task = bench.Machine.NewTask("a"); task.Start(bench.Machine.Load("a.lua", "pcall(broken)"));
        Assert.Throws<InvalidOperationException>(() => task.Run(1000)); Assert.Equal(ScriptStatus.Failed, task.Status); Assert.Null(bench.Run("print(1)").Problem); Assert.Equal("1\n", bench.Printed.ToString());
    }

    [Theory]
    [InlineData("flight.altitude = 5", "'flight' belongs to the game and can only be read")]
    [InlineData("flight.new = 5", "'flight' belongs to the game and can only be read")]
    [InlineData("rawset(flight, 'altitude', 5)", null)] [InlineData("ship.stage = print", null)] [InlineData("table.insert(flight, 1)", null)] [InlineData("setmetatable(flight, {})", null)] [InlineData("table.sort(flight)", "")] [InlineData("table.move({1}, 1, 1, 1, flight)", null)] [InlineData("table.remove(flight)", "")]
    [InlineData("flight, ship.x = {}, 1", null)] [InlineData("next(flight) flight['altitude'] = nil", null)]
    public void TablesOfTheGameCannotBeChanged(string text, string? message)
    {
        var bench = new ScriptBench(Ship()); var flight = bench.Machine.Fields("flight"); flight[0] = 1200.5; flight[1] = 80; var before = bench.Machine.GetGlobal("flight"); var task = bench.Run(text);
        if (message != "") Assert.Contains(message ?? "belongs to the game", task.Problem!.Message); // sorting nothing changes nothing
        Assert.Equal(1200.5, flight[0].AsNumber); Assert.Equal(1200.5, bench.Machine.Get(before, "altitude").AsNumber); Assert.Equal(0, bench.Machine.Length(before));
        Assert.Null(bench.Run("local names = {} for k, v in pairs(flight or {}) do names[#names + 1] = k .. '=' .. v end print(table.concat(names, ' '))").Problem);
    }

    [Fact]
    public void FieldsAreReadInTheirOrder()
    {
        var bench = new ScriptBench(Ship()); var flight = bench.Machine.Fields("flight"); var task = bench.Machine.NewTask("t"); var main = bench.Machine.Load("t.lua", "for k, v in pairs(flight) do print(k, v) end");
        for (int i = 0; i < 2; i++) { flight[1] = i; flight[0] = i + 0.5; task.Start(main); task.Run(1000); }
        Assert.Equal("altitude\t0.5\nspeed\t0\naltitude\t1.5\nspeed\t1\n", bench.Printed.ToString());
    }

    [Fact]
    public void AScriptCanWait()
    {
        var bench = new ScriptBench(Ship()); var task = bench.Run("""
            local function countdown(n) for i = n, 1, -1 do print(i) print('answer', wait(0.5)) end end
            local ok = pcall(countdown, 2) -- a wait goes through everything around it
            coroutine.wrap(function() wait(3) coroutine.yield() end)()
            return 'done', ok
            """);
        Assert.Equal(ScriptStatus.Waiting, task.Status); Assert.Equal("wait", task.WaitingFor); Assert.Equal(25, task.WaitNote); Assert.Equal("2\n", bench.Printed.ToString());
        Assert.Equal(ScriptStatus.Waiting, task.Run(1000)); // nothing happens before the answer
        task.Answer(7, bench.Machine.Text("seconds")); Assert.Equal(ScriptStatus.Ready, task.Status); task.Run(1000); Assert.Equal("2\nanswer\t7\tseconds\n1\n", bench.Printed.ToString());
        task.Answer(); task.Run(1000); Assert.Equal(150, task.WaitNote); task.Answer(); Assert.Equal(ScriptStatus.Finished, task.Run(1000)); Assert.Equal("done", task.Results[0].AsText); Assert.True(task.Results[1].IsTrue);
        Assert.Throws<InvalidOperationException>(() => task.Answer());
    }

    [Fact]
    public void SeveralTasksShareTheVariables()
    {
        var bench = new ScriptBench(Ship()); Assert.Null(bench.Run("local heard = 0 function on_event(name, n) heard = heard + n return name .. heard end while_waiting = 0").Problem);
        var main = bench.Run("while true do wait(1) while_waiting = while_waiting + 1 end"); var handler = bench.Machine.NewTask("event");
        for (int i = 1; i <= 3; i++) { handler.Start(bench.Machine.GetGlobal("on_event"), bench.Machine.Text("n"), i); Assert.Equal(ScriptStatus.Finished, handler.Run(1000)); main.Answer(); main.Run(1000); }
        Assert.Equal("n6", handler.Results[0].AsText); Assert.Equal(3, bench.Machine.GetGlobal("while_waiting").AsWhole); Assert.Equal(ScriptStatus.Waiting, main.Status); main.Stop(); Assert.Equal(ScriptStatus.Idle, main.Status);
    }

    [Fact]
    public void WhenTheBudgetIsSpentTheScriptFailsOrGoesOnNextTime()
    {
        const string text = "local n = 0 for i = 1, 100000 do n = n + i end return n"; var bench = new ScriptBench(); var task = bench.Run(text, 5000); Assert.Equal(ScriptErrorKind.Budget, task.Problem!.Kind); Assert.Contains("5,000", task.Problem.Message); Assert.InRange(task.Used, 5000, 5600); // and what the message costs
        bench = new(); var piece = bench.Machine.NewTask("long"); piece.Start(bench.Machine.Load("long.lua", text)); int runs = 1; long used = 0; while (piece.Run(5000, true) == ScriptStatus.Ready) { runs++; used += piece.Used; Assert.InRange(piece.Used, 4999, 5000); }
        Assert.Equal(5000050000, piece.Results[0].AsWhole); var whole = bench.Run(text); Assert.Equal(whole.Used, used + piece.Used); Assert.Equal((whole.Used + 4999) / 5000, runs);
    }

    [Fact]
    public void ModulesComeFromTheGameOnly()
    {
        var asked = new List<string>(); string? Find(string name) { asked.Add(name); return name switch { "lib.maths" => "local m = {} function m.twice(x) return 2 * x end print('read', ...) return m", "a" => "return require('b')", "b" => "return require('a')", "bad" => "return 1 +", _ => null }; }
        var bench = new ScriptBench(modules: Find); Assert.Null(bench.Run("local m = require 'lib.maths' print(m.twice(21), require('lib.maths') == m)").Problem); Assert.Equal("read\tlib.maths\n42\ttrue\n", bench.Printed.ToString()); Assert.Equal(["lib.maths"], asked);
        Assert.Contains("no module 'other'", bench.Run("require 'other'").Problem!.Message); Assert.Contains("'a'", bench.Run("require 'a'").Problem!.Message);
        var bad = bench.Run("require 'bad'").Problem!; Assert.Contains("bad", bad.ToString()); Assert.Contains("expected a value", bad.ToString());
        asked.Clear(); foreach (string name in new[] { "../secret", "/etc/passwd", "a//b", "..", "", "C:\\x", "a b", "a\\0b", ".hidden", "a/../b", "a/" }) Assert.NotNull(bench.Run($"require '{name.Replace("\\", "\\\\")}'").Problem); Assert.Empty(asked);
    }

    [Fact]
    public void ChanceComesFromTheGame()
    {
        string Numbers(long seed) => ((Func<string>)(() => { var bench = new ScriptBench(seed: seed); bench.Run("math.randomseed() for i = 1, 5 do print(math.random(100), math.random()) end"); return bench.Printed.ToString(); }))();
        Assert.Equal(Numbers(5), Numbers(5)); Assert.NotEqual(Numbers(5), Numbers(6));
    }

    [Fact]
    public void WhatTheGameMakesIsCountedButNeverRefused()
    {
        var machine = new ScriptMachine(limits: new() { Memory = 256 << 10 }); var task = machine.NewTask("t"); var main = machine.Load("t.lua", "local t = {} return 5"); var list = machine.EmptyTable(); machine.SetGlobal("list", list); for (int i = 1; i <= 100; i++) machine.Set(list, i, machine.Text(new string('x', 5000)));
        task.Start(main); task.Run(1000); Assert.Equal(ScriptErrorKind.Memory, task.Problem!.Kind);
        machine.SetGlobal("list", default); task.Start(main); task.Run(1000); Assert.Null(task.Problem);
        Assert.Throws<ArgumentException>(() => machine.Text(new string('x', 1 << 20)));
    }

    [Fact]
    public void AFunctionOfTheGameCannotRunTheScriptAgain()
    {
        ScriptTask? task = null; var tried = new List<Action>(); var host = new ScriptHost().Function("again", 1, _ => { foreach (var a in tried) Assert.Throws<InvalidOperationException>(a); }); var machine = new ScriptMachine(host); task = machine.NewTask("t"); var main = machine.Load("t.lua", "again() return 1");
        tried.AddRange([() => task.Run(100), () => task.Start(main), task.Stop, () => machine.Save(), () => machine.Load("x.lua", ""), () => machine.Remove(task)]); task.Start(main); Assert.Equal(ScriptStatus.Finished, task.Run(1000));
    }

    /// <summary>A guidance loop runs many times a frame. If each run left something behind, .NET would stop the game now and then to clean up.</summary>
    [Fact]
    public void ACallLeavesNoGarbage()
    {
        var bench = new ScriptBench(Ship()); Assert.Null(bench.Run("""
            local target, sum = 0.5, 0
            local gains = {p = 0.8, i = 0.1}
            function guide(dt)
              for i = 1, 20 do
                local wrong = target - math.sin(flight.altitude * 1e-3) * math.max(flight.speed, 1) / 100
                sum = math.min(math.max(sum + wrong * dt, -1), 1)
                ship.set_throttle(math.min(1, math.max(0, gains.p * wrong + gains.i * sum)))
              end
              return sum
            end
            """).Problem);
        var guide = bench.Machine.GetGlobal("guide"); var flight = bench.Machine.Fields("flight"); var task = bench.Machine.NewTask("guide");
        void Step(int i) { flight[0] = i * 10.0; flight[1] = i * 0.5; task.Start(guide, 0.02); task.Run(5000); }
        for (int i = 0; i < 50; i++) Step(i); long before = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 200; i++) Step(i); Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        Assert.Null(task.Problem); Assert.InRange(task.Used, 1000, 2500); Assert.InRange(_throttle, 0, 1);
    }
}
