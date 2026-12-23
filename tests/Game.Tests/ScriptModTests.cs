using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Scripts;
using Xunit;

namespace Game.Tests;

/// <summary>Scripts that come with mods: what they are allowed, what the player is told beforehand, and what becomes of them when a mod changes or goes.</summary>
public sealed class ScriptModTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("spaceprogram-scripts-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string mod, string file, string text) { string path = Path.Combine(_root, mod, file); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
    /// <summary>A mod with one script that runs in every flight.</summary>
    private void Mod(string id, string text, string may = "\"Speak\", \"Career\"", string starts = "EachFlight")
    {
        Write(id, "pack.json", $$"""{ "id": "{{id}}", "name": "The {{id}} mod", "version": "1" }"""); Write(id, $"scripts/{id}.json", $$"""{ "id": "{{id}}", "name": "{{id}}", "starts": "{{starts}}", "may": [ {{may}} ] }"""); Write(id, $"scripts/{id}.lua", text);
    }
    private ContentDatabase Load() => ContentDatabase.LoadDefault(_root);
    private static FlightSession Orbit(ContentDatabase content) => FlightSession.Begin(content, content.Get<Game.Core.Flight.WorldDefinition>("systems", "sol"), FlightStartTests.Lander(), new("sol", "Terra", StartWay.Orbit)).Session;
    private static void Fly(FlightSession s, int steps) { for (int i = 0; i < steps; i++) s.Tick(); }
    private static RunningScript Of(FlightSession s, string pack) => s.Computer.Scripts.Single(x => x.Program.Pack == pack);
    private string Words(string id) => FoundMods.In([_root]).Packs.Single(p => p.Manifest.Id == id).Scripts!.InWords();

    [Fact]
    public void ThePlayerReadsBeforehandWhatItMayDo()
    {
        Mod("story", "wait(1)"); Mod("pilot", "wait(1)", "\"Fly\"", "ByHand"); Mod("gauge", "wait(1)", ""); Mod("all", "wait(1)", "\"Fly\", \"Speak\", \"Career\", \"Events\""); Write("all", "scripts/more.json", """[ { "id": "a", "name": "a" }, { "id": "b", "name": "b" } ]"""); Write("all", "scripts/a.lua", "print(1)"); Write("all", "scripts/b.lua", "print(1)"); Write("plain", "pack.json", """{ "id": "plain", "name": "p", "version": "1" }""");
        Assert.Equal("One that runs by itself in every flight. It can speak on the radio and change your career, and nothing else.", Words("story"));
        Assert.Equal("A program that you can start on your craft. It can fly your craft, and nothing else. A hand on the stick always wins.", Words("pilot"));
        Assert.Equal("One that runs by itself in every flight. It reads the instruments and does nothing else.", Words("gauge"));
        Assert.Equal("One that runs by itself in every flight, and 2 programs for your craft. They can fly your craft, speak on the radio, change your career and set off events in the world, such as an asteroid strike, and nothing else. A hand on the stick always wins.", Words("all"));
        Write("words", "pack.json", """{ "id": "words", "name": "w", "version": "1" }"""); Write("words", "scripts/words.json", """{ "$patch": true, "id": "pilot", "name": "Pilote", "starts": "EachFlight", "may": [ "Career" ] }""");
        Assert.Equal("Changes to scripts that came with the game or with another mod. It has none of its own.", Words("words"));
        var found = FoundMods.In([_root]).Packs.ToDictionary(p => p.Manifest.Id); Assert.Equal([ModLabel.Scripts], found["story"].Labels); Assert.Empty(found["plain"].Labels);
        // Somebody who has said yes to one script has not said yes to another.
        string before = found["story"].Fingerprint; Write("story", "scripts/story.lua", "print('something else')"); Assert.NotEqual(before, found["story"].FingerprintNow());
    }

    [Theory, InlineData("ship.throttle(1)", "Fly"), InlineData("say('Me', 'Hello')", "Speak"), InlineData("career.note('x', 1)", "Career"), InlineData("world.tell('x')", "Events")]
    public void WhatItDidNotAskForIsRefused(string call, string right)
    {
        Mod("bold", call, ""); var s = Orbit(Load()); Fly(s, 5); var script = Of(s, "bold"); Assert.Equal(ScriptState.Failed, script.State); Assert.Contains($"\"may\": [\"{right}\"]", script.Problem);
        Mod("bold", call, $"\"{right}\""); s = Orbit(Load()); Fly(s, 5); Assert.Equal(ScriptState.Finished, Of(s, "bold").State);
    }

    /// <summary>One mod can change an entry of another. That gives nobody rights which the mod with the script never asked for.</summary>
    [Fact]
    public void NobodyIsGivenRightsByAnotherMod()
    {
        Mod("aaa", "career.note('x', 1)", ""); Write("bbb", "pack.json", """{ "id": "bbb", "name": "b", "version": "1" }"""); Write("bbb", "scripts/aaa.json", """{ "$patch": true, "id": "aaa", "may": [ "Career" ] }""");
        var s = Orbit(Load()); Fly(s, 5); Assert.Equal(ScriptState.Failed, Of(s, "aaa").State);
    }

    [Theory, InlineData("local = 3", "scripts/broken.lua, line 1", false), InlineData("print(1)", "already runs in every flight", true)]
    public void WhatCannotRunIsLeftOutAndSaid(string text, string part, bool second)
    {
        Mod("broken", text); if (second) { Write("broken", "scripts/two.json", """{ "id": "two", "name": "two", "starts": "EachFlight" }"""); Write("broken", "scripts/two.lua", "print(2)"); }
        var content = Load(); Assert.Contains(content.Issues, i => i.PackId == "broken" && i.Message.Contains(second ? part : "line 1", StringComparison.Ordinal)); Fly(Orbit(content), 5);
    }

    [Fact]
    public void AMissingFileIsAProblemOfTheMod()
    {
        Mod("empty", ""); File.Delete(Path.Combine(_root, "empty", "scripts", "empty.lua")); var content = Load(); Assert.Contains(content.Issues, i => i.Message.Contains("There is no scripts/empty.lua", StringComparison.Ordinal)); Assert.Empty(Orbit(content).Computer.Here);
    }

    // ---- saves

    private const string Counting = "storage.n = storage.n or 0\nwhile true do storage.n = storage.n + 1 wait(1) end";
    private static long N(FlightSession s) => (long)Of(s, "count").Machine!.Get(Of(s, "count").Machine!.GetGlobal("storage"), "n").AsNumber!.Value;

    /// <summary>With a new version there is no place to go on from, so it begins again and keeps what it put into storage.</summary>
    [Fact]
    public void AnUpdatedScriptBeginsAgainWithItsStorage()
    {
        Mod("count", Counting); var s = Orbit(Load()); Fly(s, 500); Assert.Equal(10, N(s)); string save = s.Save();
        Mod("count", Counting.Replace("+ 1", "+ 2")); s = FlightSession.Load(Load(), save); Fly(s, 500); Assert.Equal(30, N(s)); Assert.Contains("began again", Of(s, "count").Lines[0]);
    }

    /// <summary>A script that failed is started again by hand, perhaps after its mod was put right and several flights later. What it had put into storage is still there.</summary>
    [Theory, InlineData(false, false), InlineData(true, false), InlineData(true, true)]
    public void AFailedScriptBeginsAgainWithItsStorage(bool saved, bool corrected)
    {
        Mod("count", Counting.Replace("wait(1)", "if storage.n == 5 then error('no more') end wait(1)")); var content = Load(); var s = Orbit(content); Fly(s, 500); Assert.Equal(ScriptState.Failed, Of(s, "count").State);
        if (corrected) { Mod("count", Counting); content = Load(); }
        if (saved) s = FlightSession.Load(content, FlightSession.Load(content, s.Save()).Save()); Assert.Equal(ScriptState.Failed, Of(s, "count").State);
        s.Computer.StartAgain(Of(s, "count")); Fly(s, 1); Assert.Equal(6, N(s)); s.Computer.Stop(Of(s, "count")); s.Computer.StartAgain(Of(s, "count")); Fly(s, 1); Assert.Equal(7, N(s));
        s.Computer.Stop(Of(s, "count")); s.Computer.StartAgain(Of(s, "count"), fromNothing: true); Fly(s, 1); Assert.Equal(1, N(s));
    }

    /// <summary>A save from somebody else, with a program of theirs in the middle of something and a script of a mod that has stopped. The program goes on
    /// from where it was, with everything it knew; the script begins at its top and has its storage. Neither gets what is the other's.</summary>
    [Fact]
    public void AStrangersProgramKeepsItsStateAndAScriptItsStorage()
    {
        Mod("count", Counting.Replace("wait(1)", "if storage.n == 5 then error('no more') end wait(1)")); var theirs = Orbit(Load()); theirs.Computer.Start(ScriptProgram.Own("watch.lua", _ => "storage.kept = 7 local seen = 0 while true do seen = seen + 1 total = seen wait(1) end")); Fly(theirs, 500);
        var s = FlightSession.Load(Load(), theirs.Save()); RunningScript Own() => s.Computer.Scripts.Single(x => x.Program.IsOwn); long Total() => Own().Machine!.GetGlobal("total").AsWhole!.Value; long before = Total(); Assert.True(before > 5); Fly(s, 200); Assert.Equal(before, Total());
        s = FlightSession.Load(Load(), s.Save()); Assert.True(Own().IsStranger); Assert.Equal(ScriptState.Aside, Own().State); Assert.Equal(before, Total()); Assert.Equal(ScriptState.Failed, Of(s, "count").State); Assert.True(Of(s, "count").HasStored);
        s.Computer.StartAgain(Of(s, "count")); Assert.True(Own().IsStranger); s.Computer.GoOn(Own()); Assert.False(Own().IsStranger); Fly(s, 101); Assert.InRange(Total(), before + 2, before + 3); Assert.InRange(N(s), 7, 8);
        Assert.Equal(7, Own().Machine!.Get(Own().Machine!.GetGlobal("storage"), "kept").AsWhole); string save = s.Save(); Assert.Equal(save, FlightSession.Load(s.Content, save).Save());
        // Stopped, it is over like any other program of a player's own, and nothing of it is left for the next one of that name.
        s.Computer.Stop(Own()); Assert.False(Own().HasStored); s.Computer.Start(ScriptProgram.Own("watch.lua", _ => "print(storage.kept)")); Fly(s, 5); Assert.Equal("nil", Own().Lines[^1]);
    }

    /// <summary>However it ends, with all its memory full or with a storage that somebody has written into the save, the flight goes on.</summary>
    [Theory, InlineData("local t = {} while true do t[#t + 1] = ('x'):rep(1000) .. #t end"), InlineData("while true do storage[#storage + 1] = ('x'):rep(1000) .. #storage end"), InlineData("on('touchdown', print) storage.f = print storage.c = coroutine.create(print) local function deep() return 1 + deep() end deep()")]
    public void NoEndIsTooBadToBeKept(string text)
    {
        Mod("count", "storage.n = (storage.n or 0) + 1 " + text); var content = Load(); var s = Orbit(content); Fly(s, 50 * 60); Assert.Equal(ScriptState.Failed, Of(s, "count").State); Assert.True(Of(s, "count").HasStored); string save = s.Save();
        s = FlightSession.Load(content, save); Assert.Equal(save, s.Save()); s.Computer.StartAgain(Of(s, "count")); var again = Of(s, "count");
        // One that has filled its storage to the brim would only fail again. It begins with nothing, and says so.
        if (text.Contains("#storage")) Assert.Contains("cannot be read", again.Lines[^1]); else Assert.Equal(1, N(s)); Fly(s, 1);
        var node = System.Text.Json.Nodes.JsonNode.Parse(save)!; node["computer"]!["scripts"]![0]!["storage"] = "AAECAwQFBgcICQoLDA0ODw=="; s = FlightSession.Load(content, node.ToJsonString()); s.Computer.StartAgain(Of(s, "count")); Assert.Contains("cannot be read", Of(s, "count").Lines[^1]); Fly(s, 1);
    }

    /// <summary>A mod is updated, the update cannot be read, and the next one can. Nothing is lost on the way.</summary>
    [Fact]
    public void AMistakeInAnUpdateCostsNoStorage()
    {
        Mod("count", Counting); var s = Orbit(Load()); Fly(s, 500); string save = s.Save(); Mod("count", "nonsense(" ); s = FlightSession.Load(Load(), save); save = s.Save();
        Mod("count", Counting); s = FlightSession.Load(Load(), save); if (Of(s, "count").IsOver) s.Computer.StartAgain(Of(s, "count")); Fly(s, 1); Assert.Equal(11, N(s));
    }

    /// <summary>A flight without the mod keeps what the script was doing, for when it comes back.</summary>
    [Fact]
    public void AScriptWaitsForItsMod()
    {
        Mod("count", Counting); var with = Load(); var s = Orbit(with); Fly(s, 500); long before = N(s); s = FlightSession.Load(TestWorld.Content, s.Save());
        Fly(s, 500); Assert.Equal(ScriptState.Away, Of(s, "count").State); s = FlightSession.Load(with, s.Save()); Assert.Equal(before, N(s)); Fly(s, 500); Assert.True(N(s) > before);
    }

    // ---- the world and the career

    [Fact]
    public void AScriptCanSetOffWhatTheDataHasPlanned()
    {
        Mod("stone", "wait(10) print(world.tell('stone.now'))", "\"Events\"");
        Write("stone", "events/stone.json", """{ "id": "stone", "name": "Stone", "events": [ { "id": "stone-falls", "trigger": { "type": "onFlag", "flag": "stone.now" }, "effects": [ { "type": "spawnImpactor", "name": "Stone", "target": "Terra", "massKg": 4e6, "radiusMeters": 7, "approachSpeed": 3000, "impactLatitude": 20, "impactLongitude": 10 } ] } ] }""");
        var content = Load(); var s = Orbit(content); s.AddEvents("stone"); Fly(s, 400); Assert.DoesNotContain(s.Controller.Vessels, b => b.Name == "Stone"); Fly(s, 200); Assert.Equal(["true"], Of(s, "stone").Lines); Assert.Contains(s.Controller.Vessels, b => b.Name == "Stone");
        s = Orbit(content); Fly(s, 600); Assert.Equal(["false"], Of(s, "stone").Lines);
    }

    /// <summary>One story over several flights: the script goes on where it was, hears of missions, and its notes carry the name of its mod.</summary>
    [Fact]
    public void AScriptGoesOnThroughACareer()
    {
        Mod("diary", """
            on("missionCompleted", function(e) career.note("done", e.subject) end)
            print(career.here, career.flag("nothing"), career.pilot)
            local flights = 0
            while true do flights = flights + 1 career.note("flights", flights) wait(1) local before = flight.time wait_until(function() return flight.time < before end) end
            """);
        var content = Load(); var c = Campaign.New(content, 3); c.State.Funds = 1e6; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        FlightSession Hop() { var s = c.BeginFlight(new(new Game.Core.Vehicles.PartCatalog(content).Build(Game.Core.Vehicles.PartCatalog.StockCrafts(content).First(d => d.Id == "firefly")), "Hop")); var pilot = new TestPilot(c, s); s.Controls.Throttle = 1; s.Stage(); for (int i = 0; i < 100; i++) pilot.Step(); return s; }
        var s = Hop(); Assert.Equal("1", c.State.Flags["diary.flights"]); Assert.Equal(["true\tnil\tnil"], Of(s, "diary").Lines);
        // The mission is counted when the flight is over, and the next one begins with the news.
        var pilot = new TestPilot(c, s); Assert.True(pilot.Until(() => pilot.T.AltitudeDatum > 1500, 60)); c.EndFlight(s); Assert.Contains("first-hop", c.State.Completed.Keys); Assert.DoesNotContain("diary.done", c.State.Flags.Keys);
        s = Hop(); Assert.Equal("first-hop", c.State.Flags["diary.done"]); Assert.Equal("2", c.State.Flags["diary.flights"]); c = Campaign.Load(content, c.Save(s), out var again); Assert.Equal(s.Save(), again!.Save());
    }
}
