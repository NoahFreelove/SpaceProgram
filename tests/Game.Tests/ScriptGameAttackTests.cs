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
}
