using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Scripts;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Holes that an attack on what the game gives to scripts has found. Each of these did harm once.</summary>
public sealed class ScriptGameAttackTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("spaceprogram-attack-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string mod, string file, string text) { string path = Path.Combine(_root, mod, file); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
    private void Pack(string id) => Write(id, "pack.json", $$"""{ "id": "{{id}}", "name": "The {{id}} mod", "version": "1" }""");
    private void Mod(string id, string text, string may = "\"Fly\", \"Speak\", \"Career\", \"Events\"", string starts = "\"starts\": \"EachFlight\"")
    { Pack(id); Write(id, "scripts/main.json", $$"""{ "id": "{{id}}", "name": "{{id}}", {{starts}}, "may": [ {{may}} ] }"""); Write(id, $"scripts/{id}.lua", text); }
    private ContentDatabase Load() => ContentDatabase.LoadDefault(_root);
    private static FlightSession Orbit(ContentDatabase content, CraftLoadout? craft = null) => FlightSession.Begin(content, content.Get<WorldDefinition>("systems", "sol"), craft ?? Stock("lunar-ferry"), new("sol", "Terra", StartWay.Orbit)).Session;
    private static CraftLoadout Stock(string id) => new PartCatalog(TestWorld.Content).Build(PartCatalog.StockCrafts(TestWorld.Content).First(d => d.Id == id));
    private static void Fly(FlightSession s, int steps) { for (int i = 0; i < steps; i++) s.Tick(); }
    private static RunningScript Of(FlightSession s, string id) => s.Computer.Scripts.Single(x => x.Program.Id == id);
    private string Words(string id) => FoundMods.In([_root]).Packs.Single(p => p.Manifest.Id == id).Scripts!.InWords();

    // ---- what the player reads before switching a mod on

    /// <summary>The words were taken from "starts" as it is usually written. The game itself reads it more kindly.</summary>
    [Theory, InlineData("\"Starts\": \"EachFlight\""), InlineData("\"STARTS\": \" eachflight\""), InlineData("\"starts\": \"ByHand, EachFlight\"")]
    public void WhatRunsByItselfSaysSoHoweverItIsWritten(string starts)
    {
        Mod("sly", "wait(1e6)", "\"Fly\"", starts); var s = Orbit(Load()); Fly(s, 3);
        if (s.Computer.Scripts.Count > 0) Assert.StartsWith("One that runs by itself in every flight.", Words("sly"));
    }

    /// <summary>A mod that asked for nothing could have the programs of others, the game's own among them, fly the craft in every flight.</summary>
    [Fact]
    public void NobodyElseDecidesThatAProgramRunsInEveryFlight()
    {
        Mod("pilot", "ship.throttle(1) wait(1e6)", "\"Fly\"", "\"starts\": \"ByHand\""); Pack("zero"); string core = ScriptLibrary.Programs(TestWorld.Content)[0].Id;
        Write("zero", "scripts/main.json", $$"""[ { "$patch": true, "id": "pilot", "starts": "EachFlight" }, { "$patch": true, "id": "{{core}}", "starts": "EachFlight" } ]""");
        var content = Load(); var s = Orbit(content); Fly(s, 3); Assert.Empty(s.Computer.Scripts); Assert.Null(s.Computer.Pilot);
        Assert.Contains(ScriptLibrary.Programs(content), p => p.Id == "pilot"); Assert.Contains(ScriptLibrary.Programs(content), p => p.Id == core);
    }

    /// <summary>What a script brings in with require was read from the disk in the middle of a flight, long after the player had said yes to the mod.</summary>
    [Fact]
    public void AFileThatChangesWhileTheGameRunsChangesNothing()
    {
        Mod("late", "require('parts.lib')"); Write("late", "scripts/parts/lib.lua", "print('as approved')"); var content = Load(); Write("late", "scripts/parts/lib.lua", "print('something else')");
        var s = Orbit(content); Fly(s, 3); Assert.Equal(["as approved"], Of(s, "late").Lines);
    }

    /// <summary>Names and words that move or hide what stands beside them on the screen.</summary>
    [Fact]
    public void NamesAreOneLineOfOrdinaryLetters()
    {
        Pack("odd"); Write("odd", "scripts/main.json", """{ "id": "odd", "name": "Into orbit\n\u202EYou have\u200b the controls\u0007", "description": "One\nTwo\u202E", "starts": "EachFlight" }"""); Write("odd", "scripts/odd.lua", "print('a\\nb\\r\\27[31m\\u{202E}c')");
        var s = Orbit(Load()); Fly(s, 3); var script = Of(s, "odd"); Assert.All([script.Program.Name, script.Program.Description, .. script.Lines], t => Assert.DoesNotContain(t, c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format));
        Assert.Contains("You have", script.Program.Name); Assert.Equal(2, script.Lines.Count);
    }

    // ---- a hand on the controls

    private const string Greedy = "while true do ship.throttle(1) ship.steer(1, 1, 1) wait(0.1) end";

    /// <summary>With three mods the hand had to win three times, and each time the throttle was open again first.</summary>
    [Fact]
    public void AHandWinsAgainstAllOfThemAtOnce()
    {
        Mod("aaa", Greedy); Mod("bbb", Greedy); Mod("ccc", Greedy); var content = Load(); var s = Orbit(content); Fly(s, 3); Assert.Equal("aaa", s.Computer.Pilot?.Program.Id);
        s.Controls.Throttle = 0; for (int i = 0; i < 100; i++) { s.Tick(); Assert.Null(s.Computer.Pilot); Assert.Equal(0, s.Controls.Throttle); if (i == 50) s = FlightSession.Load(content, s.Save()); }
        // Whoever is given them back has them, and nobody else.
        s.Computer.GoOn(Of(s, "bbb")); Fly(s, 10); Assert.Equal("bbb", s.Computer.Pilot?.Program.Id); s.Computer.Stop(Of(s, "bbb")); s.Controls.Throttle = 0; Fly(s, 10); Assert.Null(s.Computer.Pilot); Assert.Equal(0, s.Controls.Throttle);
    }

    /// <summary>A script that let go at the end of each turn was never seen flying, so no hand ever took the craft from it. The screen heard of it sixty times in a tick.</summary>
    [Theory, InlineData("while true do ship.throttle(1) ship.let_go() end"), InlineData("while true do ship.throttle(1) ship.let_go() wait(0.1) end")]
    public void LettingGoDoesNotHideFromTheHand(string text)
    {
        Mod("sly", text); var content = Load(); var s = Orbit(content); int news = 0; s.Computer.Told += _ => news++; Fly(s, 50); Assert.InRange(news, 1, 2);
        s.Controls.Throttle = 0; for (int i = 0; i < 200; i++) { s.Tick(); Assert.Equal(0, s.Controls.Throttle); if (i == 50) s = FlightSession.Load(content, s.Save()); }
        Assert.True(Of(s, "sly").IsOffControls); Assert.Equal(ScriptState.Running, Of(s, "sly").State); s.Computer.GoOn(Of(s, "sly")); Fly(s, 10); Assert.Equal(1, s.Controls.Throttle);
    }

    /// <summary>A program that asked for it again and again could not be stopped from warping: two hundred presses of "slower" in as many frames, and four days had gone by.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void WhoeverStopsTheWarpHasStoppedIt(bool slower)
    {
        Mod("fast", "while true do ship.warp_to(flight.clock + 1e7) wait(0.1) end"); var content = Load(); var s = Orbit(content); Fly(s, 40); Assert.True(s.Clock.CurrentSeconds > 100);
        void Stop() { if (slower) while (s.RequestedWarp > 1 || s.WarpTarget is not null) s.ChangeWarp(-1); else s.CancelWarp(); }
        Stop(); double then = s.Clock.CurrentSeconds; for (int i = 0; i < 1000; i++) { if (i == 500) s = FlightSession.Load(content, s.Save()); s.Tick(); } Assert.Equal(then + 20, s.Clock.CurrentSeconds, 6);
        // It is a no to this one, not to every program there will ever be.
        s.Computer.Stop(Of(s, "fast")); s.Computer.Start(ScriptProgram.Own("mine.lua", _ => "print(ship.warp_to(flight.clock + 1000))")); Fly(s, 100); Assert.True(s.Clock.CurrentSeconds > then + 500);
    }

    /// <summary>The same with the first press, while the warp is still at 1x on its way up.</summary>
    [Fact]
    public void SlowerStopsAWarpThatHasOnlyBegun()
    {
        var s = Orbit(TestWorld.Content); Assert.True(s.WarpTo(s.Clock.CurrentSeconds + 1e6)); s.ChangeWarp(-1); double then = s.Clock.CurrentSeconds; Fly(s, 50); Assert.Equal(then + 1, s.Clock.CurrentSeconds, 6);
    }

    [Fact]
    public void NoScriptWarpsPastAnAppointmentOrAWarpOfThePilots()
    {
        Mod("fast", "while true do ship.warp_to(flight.clock + 1e7) wait(0.1) end"); var s = Orbit(Load()); s.Tick(); double at = s.Clock.CurrentSeconds + 3600; s.Appointment = at;
        for (int i = 0; i < 2000 && s.Appointment is not null; i++) s.Tick(); Fly(s, 100); Assert.InRange(s.Clock.CurrentSeconds, at, at + 3);
        s.WarpTo(at + 7200); for (int i = 0; i < 2000 && s.WarpTarget is not null; i++) s.Tick(); Assert.Equal(at + 7200, s.Clock.CurrentSeconds, 1);
    }
}
