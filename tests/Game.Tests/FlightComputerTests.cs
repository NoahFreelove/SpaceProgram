using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Scripts;
using Game.Core.Vehicles;
using Xunit;

namespace Game.Tests;

/// <summary>What scripts may do to a flight, when they get their turns, and that a flight with them stays repeatable.</summary>
public sealed class FlightComputerTests
{
    private static ContentDatabase Content => TestWorld.Content;
    private static ScriptProgram Own(string text, string name = "mine.lua", params (string File, string Text)[] others) =>
        ScriptProgram.Own(name, file => file == name ? text : others.FirstOrDefault(o => o.File == file).Text);
    private static FlightSession Orbit() => FlightSession.Begin(Content, TestWorld.World, FlightStartTests.Lander(), new("sol", "Terra", StartWay.Orbit)).Session;
    private static FlightSession Load(FlightSession s) => FlightSession.Load(Content, s.Save());
    private static void Fly(FlightSession s, int steps) { for (int i = 0; i < steps; i++) s.Tick(); }

    // ---- time

    /// <summary>Two seconds and a bit, an hour, ten days: each ends at its own tick, however fast time runs and wherever a step of the game happens to end.
    /// Only what is shorter than the time between two turns at that warp takes as long as that.</summary>
    [Theory, InlineData(1), InlineData(10), InlineData(1000), InlineData(100000), InlineData(1000000)]
    public void AWaitEndsAtItsTickAtAnyWarp(long warp)
    {
        var s = Orbit(); long start = s.Clock.TickCount; double[] waits = warp == 1 ? [2.35, 7] : warp == 10 ? [2.35, 100] : [2.35, 3600.01, 216000];
        var script = s.Computer.Start(Own(string.Join('\n', waits.Select(w => $"wait({w.ToString(System.Globalization.CultureInfo.InvariantCulture)}) print(string.format('%.3f', flight.time))"))));
        s.RequestedWarp = warp; for (int i = 0; i < 100000 && script.Machine is not null; i++) s.Tick();
        // The first turn is as soon as the gap between turns at this warp allows.
        Assert.Equal(ScriptState.Finished, script.State); var wanted = new List<string>(); long at = Math.Max(1, warp / 10);
        foreach (double w in waits) { at += Math.Max((long)Math.Ceiling(w / .02 - 1e-6), warp / 10); wanted.Add((at * .02).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)); } Assert.Equal(wanted, script.Lines);
    }

    /// <summary>A script that never rests costs turns, not time: the world goes on as fast as without it.</summary>
    [Theory, InlineData(1), InlineData(1000), InlineData(1000000)]
    public void NobodyHoldsTheClock(long warp)
    {
        FlightSession with = Orbit(), without = Orbit(); for (int i = 0; i < 6; i++) with.Computer.Start(Own("while true do n = (n or 0) + 1 if n % 7 == 0 then wait(0) end end", $"busy-{i}.lua"));
        with.RequestedWarp = without.RequestedWarp = warp; Fly(with, 300); Fly(without, 300); Assert.Equal(without.Clock.TickCount, with.Clock.TickCount);
    }

    /// <summary>What does not fit into one turn goes on in the next, and comes to the same as if there had been room.</summary>
    [Fact]
    public void ALongSumTakesSeveralTurnsAndComesOutRight()
    {
        var s = Orbit(); var script = s.Computer.Start(Own("local sum = 0 for i = 1, 20000 do sum = sum + i end print(sum, flight.time > 0.1)")); int steps = 0; while (script.Machine is not null && steps < 1000) { s.Tick(); steps++; }
        Assert.Equal(["200010000\ttrue"], script.Lines); Assert.InRange(steps, 10, 100);
    }

    /// <summary>Weight over thrust is what everybody writes, and there is no thrust in the moment a stage runs dry. The lever just stops at its end.</summary>
    [Fact]
    public void TheThrottleStopsAtItsEndsEvenForInfinity()
    {
        var s = Orbit(); var script = s.Computer.Start(Own("ship.throttle(1 / 0) wait(1) ship.throttle(-1 / 0) wait(1) ship.throttle(0 / 0)")); Fly(s, 10); Assert.Equal(1, s.Controls.Throttle);
        Fly(s, 50); Assert.Equal(0, s.Controls.Throttle); Fly(s, 60); Assert.Equal(ScriptState.Failed, script.State); Assert.Contains("ship.throttle", script.Problem);
    }

    // ---- the same again

    private const string Restless = """
        storage.n = 0
        on("stageActivated", function(e) print("stage", e.subject) wait(1) say("Me", "Gone, " .. e.time) end)
        ship.hold("prograde")
        ship.plan(flight.clock + 400, 30, 2)
        while true do
          storage.n = storage.n + math.random(3)
          if storage.n % 5 == 0 then ship.steer(math.random() - 0.5, 0.1, 0) else ship.steer(0, 0, 0) ship.point(storage.n % 90, 45) end
          ship.throttle(storage.n % 40 == 0 and 0.3 or 0)
          if storage.n % 200 == 7 then ship.stage() end
          wait(0.1 + math.random() / 3)
        end
        """;

    /// <summary>The same flight twice, once with a save and a load at an awkward moment: identical to the last byte.</summary>
    [Theory, InlineData(1, 7), InlineData(1, 333), InlineData(10, 41), InlineData(50, 90), InlineData(1000, 25)]
    public void ASaveInTheMiddleChangesNothing(long warp, int moment)
    {
        FlightSession a = Orbit(), b = Orbit(); foreach (var s in new[] { a, b }) { s.Computer.Start(Own(Restless)); s.Computer.Start(Own("local sum = 0 while true do sum = sum + flight.altitude % 1 if sum > 1e4 then print(sum) sum = 0 wait(60) end end", "sum.lua")); s.RequestedWarp = warp; }
        Fly(a, moment + 400); Fly(b, moment); b = Load(b); Assert.Equal(b.Save(), Load(b).Save()); Fly(b, 400);
        Assert.Equal(a.Save(), b.Save()); Assert.NotEmpty(a.Computer.Scripts[0].Machine!.Tasks);
    }

    [Fact]
    public void WithoutScriptsASaveIsAsEver() => Assert.DoesNotContain("omputer\"", Orbit().Save());

    // ---- who flies

    [Fact]
    public void AHandOnTheStickWinsAtOnce()
    {
        var s = Orbit(); var news = new List<ScriptNewsKind>(); s.Computer.Told += n => news.Add(n.Kind);
        var script = s.Computer.Start(Own("ship.stage() ship.throttle(0.4) while true do ship.point(20, 90) n = (n or 0) + 1 wait(0.1) end")); Fly(s, 50); Assert.Same(script, s.Computer.Pilot); Assert.Equal(.4, s.Controls.Throttle); Assert.Equal(SasMode.Course, s.Controls.Sas);

        s.Controls.Pitch = 1; s.Tick(); Assert.Null(s.Computer.Pilot); Assert.Equal(ScriptState.Aside, script.State); Assert.Equal(.4, s.Controls.Throttle); Assert.Equal(SasMode.Hold, s.Controls.Sas);
        s.Controls.Pitch = 0; s.Controls.Throttle = 0; Fly(s, 200); Assert.Equal(0, s.Controls.Throttle); Assert.Equal(ScriptState.Aside, script.State);

        s = Load(s); script = s.Computer.Scripts.Single(); s.Computer.GoOn(script); Assert.Same(script, s.Computer.Pilot); Assert.Equal(.4, s.Controls.Throttle); Fly(s, 50); Assert.Equal(ScriptState.Running, script.State); Assert.Equal(SasMode.Course, s.Controls.Sas);
        Assert.Equal([ScriptNewsKind.TookControls, ScriptNewsKind.HandedOver], news);
    }

    [Theory, InlineData("throttle"), InlineData("sas"), InlineData("translate")]
    public void AnyLeverIsAHand(string lever)
    {
        var s = Orbit(); var script = s.Computer.Start(Own("ship.hold('prograde') wait_until(function() return false end)")); Fly(s, 20); Assert.NotNull(s.Computer.Pilot);
        if (lever == "throttle") s.Controls.Throttle = .1; else if (lever == "sas") s.Controls.Sas = SasMode.Off; else s.Controls.Translate = new(0, 0, 1); s.Tick(); Assert.Null(s.Computer.Pilot); Assert.True(script.IsOffControls);
    }

    [Fact]
    public void OnlyOneFliesAndTheOtherIsTold()
    {
        var s = Orbit(); var one = s.Computer.Start(Own("ship.throttle(0) wait(5) ship.let_go() wait(100)", "one.lua")); var two = s.Computer.Start(Own("print(ship.gear(true)) wait(6) print(ship.gear(true)) wait(100)", "two.lua"));
        Fly(s, 400); Assert.Equal(["No controls: one has the controls", "false\tone has the controls", "true"], two.Lines); Assert.Same(two, s.Computer.Pilot); s.Computer.Stop(one); s.Computer.Stop(two); Assert.Null(s.Computer.Pilot);
    }

    /// <summary>Without power nobody aboard obeys, and that goes for the computer too: it stands still, and goes on when there is power again.</summary>
    [Fact]
    public void NoPowerNoProgram()
    {
        var s = new FlightSession(Content, TestWorld.World, new PartCatalog(Content).Build(PartCatalog.StockCrafts(Content).First(c => c.Id == "clydesdale")), LaunchKind.Orbit);
        var script = s.Computer.Start(Own("ship.hold('prograde') while true do n = (n or 0) + 1 wait(0.1) end")); Fly(s, 50); long N() => (long)script.Machine!.GetGlobal("n").AsNumber!.Value; Assert.Equal(10, N());
        void Charge(double share) { for (int i = 0; i < s.Active.Loadout.Parts.Count; i++) s.Active.Loadout.Status[i].ChargeJoules = share * s.Active.Loadout.Parts[i].Definition.ChargeJoules; }
        for (int i = 0; i < 100; i++) { Charge(0); s.Tick(); } Assert.False(s.Active.HasControl); Assert.InRange(N(), 10, 11); long n = N(); Charge(0); s.Tick(); Assert.Equal(n, N()); Charge(1); Fly(s, 50); Assert.InRange(N(), n + 8, n + 10); Assert.Same(script, s.Computer.Pilot);
    }

    /// <summary>The refusals are those of the pilot, and come back to whoever asked instead of going on the screen.</summary>
    [Fact]
    public void AProgramIsRefusedWhatThePilotIsRefused()
    {
        var s = Orbit(); var said = new List<string>(); s.EventRaised += e => { if (e.Kind == FlightEventKind.Message) said.Add(e.Message); };
        var script = s.Computer.Start(Own("""
            ship.stage() ship.throttle(1) wait(0.2)
            print(ship.warp_to(flight.clock + 1000))
            ship.throttle(0)
            print(ship.hold("burn")) print(ship.hold("target")) print(ship.plan(flight.clock - 5, 10)) print(ship.parachutes())
            print(ship.plan(flight.clock + 500, 10)) print(ship.hold("burn")) print(burn.delta_v)
            """)); Fly(s, 60);
        Assert.Equal(ScriptState.Finished, script.State); Assert.StartsWith("false\t", script.Lines[0]); Assert.Equal(["false\tthere is no burn planned", "false\tthere is no target", "false\tthat moment has gone by"], script.Lines.Skip(1).Take(3)); Assert.StartsWith("false\t", script.Lines[4]);
        Assert.Equal(["true", "true", "nil"], script.Lines.Skip(5)); Assert.Empty(said);
    }

    // ---- when it goes wrong

    [Fact]
    public void AFailureLetsGoAndStaysStopped()
    {
        var s = Orbit(); var news = new List<ScriptNews>(); s.Computer.Told += news.Add;
        var script = s.Computer.Start(Own("ship.stage()\nship.throttle(0.3)\nwait(1)\nlocal speed = flight.altitud + 1")); Fly(s, 100);
        Assert.Equal(ScriptState.Failed, script.State); Assert.StartsWith("mine.lua, line 4: ", script.Problem); Assert.Contains("local speed = flight.altitud + 1", script.Details); Assert.Null(s.Computer.Pilot); Assert.Equal(.3, s.Controls.Throttle);
        Assert.Equal(ScriptNewsKind.Failed, news[^1].Kind); s = Load(s); script = s.Computer.Scripts.Single(); Fly(s, 50); Assert.Equal(ScriptState.Failed, script.State); Assert.StartsWith("mine.lua, line 4: ", script.Problem); s.Computer.Dismiss(script); Assert.Empty(s.Computer.Scripts);
    }

    [Theory, InlineData("ship.throttle(", "mine.lua, line 1"), InlineData("career.note('x', 1)", "takes a mod"), InlineData("world.tell('x')", "takes a mod"), InlineData("while true do t = {t} end", "memory"),
        InlineData("on('stageactivated', print)", "'stageActivated'"), InlineData("flight.altitude = 5", "flight"), InlineData("ship.hold('up up')", "surface_retrograde"), InlineData("say('Me')", "text"), InlineData("require('nothing')", "nothing")]
    public void WhatIsWrongIsSaidInWords(string text, string part)
    {
        var s = Orbit(); var script = s.Computer.Start(Own(text)); Fly(s, 1500); Assert.Equal(ScriptState.Failed, script.State); Assert.Contains(part, script.Problem);
    }

    /// <summary>The file may change while a program runs: the flight goes on with what was started, also after loading.</summary>
    [Fact]
    public void OwnFilesAreReadAtTheStart()
    {
        string text = "local a = require('lib/part') while true do print(a.name) wait(1) end"; var texts = new Dictionary<string, string> { ["mine.lua"] = text, ["lib/part.lua"] = "return { name = 'first' }" };
        var s = Orbit(); s.Computer.Start(ScriptProgram.Own("mine.lua", texts.GetValueOrDefault)); Fly(s, 60); texts.Clear(); s = Load(s); Fly(s, 60); var script = s.Computer.Scripts.Single(); Assert.Equal(ScriptState.Running, script.State); Assert.Equal(["first", "first", "first"], script.Lines);
    }

    /// <summary>What a program asks for only later was read only then, and after loading the file was not there: the save had never heard of it.</summary>
    [Fact]
    public void WhatItAsksForLaterIsThereAfterLoading()
    {
        var texts = new Dictionary<string, string>
        {
            ["mine.lua"] = "wait(2) print(require 'lib.late', select(2, pcall(require, \"two\"))) print((pcall(require, 'nothing'))) while true do wait(1) end",
            ["lib/late.lua"] = "local function deeper() return require('lib/deep/er') end return deeper()", ["lib/deep/er.lua"] = "return 'late'", ["two.lua"] = "return 2",
        };
        var s = Orbit(); s.Computer.Start(ScriptProgram.Own("mine.lua", texts.GetValueOrDefault)); Fly(s, 20); texts.Clear(); s = Load(s); Fly(s, 200);
        var script = s.Computer.Scripts.Single(); Assert.Null(script.Problem); Assert.Equal("late\t2", script.Lines[0]); Assert.Equal("false", script.Lines[^1]);
    }

    /// <summary>Which file a name put together on the way leads to cannot be known at the start. Then it is refused at once, and not only after loading.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void ANameThatIsPutTogetherIsRefusedFromTheStart(bool load)
    {
        var s = Orbit(); s.Computer.Start(Own("wait(2) local n = 'one' print((pcall(require, 'lib.' .. n))) while true do wait(1) end", others: ("lib/one.lua", "return 1"))); Fly(s, 20); if (load) s = Load(s); Fly(s, 200);
        var lines = s.Computer.Scripts.Single().Lines; Assert.Equal("false", lines[^1]); Assert.Contains("lib/one.lua was not read", lines[0]);
    }
}
