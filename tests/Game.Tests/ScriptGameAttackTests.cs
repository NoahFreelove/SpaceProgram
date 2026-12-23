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

    /// <summary>Events are made by the data of the mod, and they can take a world apart. Somebody who reads "events" thinks of something smaller.</summary>
    [Fact]
    public void TheWorstThatEventsCanDoIsSaid()
    {
        Mod("stone", "wait(1)", "\"Events\""); Assert.Equal("One that runs by itself in every flight. It can set off events in the world, such as an asteroid strike, and nothing else.", Words("stone"));
        Mod("both", "wait(1)", "\"Speak\", \"Events\""); Assert.Contains("It can speak on the radio and set off events in the world, such as an asteroid strike, and nothing else.", Words("both"));
    }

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

    // ---- the career and the world

    private static (Campaign Career, FlightSession Flight) Launch(ContentDatabase content)
    { var c = Campaign.New(content, 3); c.State.Funds = 1e6; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id); return (c, c.BeginFlight(new(Stock("firefly"), "Hop"))); }
    private static void Fly(Campaign c, FlightSession s, int steps, long warp = 1) { for (int i = 0; i < steps; i++) { s.RequestedWarp = warp; s.Tick(); c.Observe(s); } }

    /// <summary>The game writes down which worlds are gone as lost.Luna. A mod that was called "lost" could do that too, and no mission to the moon was ever offered again.</summary>
    [Theory, InlineData("lost"), InlineData("found"), InlineData("seen")]
    public void AModIsNotCalledLikeTheNotesOfTheGame(string id)
    {
        Mod(id, "career.note('Luna', true)"); var content = Load(); var (c, s) = Launch(content); Fly(c, s, 5); Assert.DoesNotContain($"{id}.Luna", c.State.Flags.Keys); Assert.Contains(content.Issues, i => i.PackId == id && i.Message.Contains($"\"{id}\"", StringComparison.Ordinal));
    }

    /// <summary>With a dot in the name of a note, the mod "john" could write the notes of the mod "john.moons".</summary>
    [Fact]
    public void NotesStayUnderTheNameOfTheirMod()
    {
        Mod("john", "print(pcall(career.note, 'moons.secret', 1))"); var (c, s) = Launch(Load()); Fly(c, s, 5); Assert.StartsWith("false", Of(s, "john").Lines[0]); Assert.DoesNotContain(c.State.Flags.Keys, k => k.StartsWith("john", StringComparison.Ordinal));
    }

    [Fact]
    public void ANoteIsAnOrdinaryNumberOrOneLine()
    {
        Mod("odd", "for i, v in ipairs({0/0, 1/0, -1/0, 'one\\ntwo', '\\u{202E}', '\\27[1m', 1.5, -7, 'Größe'}) do print((pcall(career.note, 'n' .. i, v))) end"); var (c, s) = Launch(Load()); Fly(c, s, 5);
        Assert.Equal(["false", "false", "false", "false", "false", "false", "true", "true", "true"], Of(s, "odd").Lines); Assert.Equal(["1.5", "-7", "Größe"], c.State.Flags.Where(f => f.Key.StartsWith("odd.", StringComparison.Ordinal)).Select(f => f.Value));
    }

    /// <summary>What is said was measured in seconds of the flight. At full warp four seconds were enough for ninety-six thousand lines.</summary>
    [Theory, InlineData(1), InlineData(1000), InlineData(1_000_000)]
    public void MoreThanAFewLinesInAMinuteAreLeftOut(long warp)
    {
        string talk = "while true do while say('okafor', 'x') do end wait(0.1) end"; Mod("aaa", talk); Mod("bbb", talk); var content = Load(); var (c, s) = Launch(content); int lines = 0; const int steps = 3000;
        for (int i = 0; i < steps; i++) { if (i == 200) { string save = c.Save(s); c = Campaign.Load(content, save, out var again); s = again!; Assert.Equal(save, c.Save(s)); } Fly(c, s, 1, warp); lines += c.TakeLines().Count(l => l.Text == "x"); }
        Assert.InRange(lines, 10, 2 * 2 * 10); foreach (string mod in new[] { "aaa", "bbb" }) Assert.Contains(Of(s, mod).Lines, l => l.StartsWith("Not said: ", StringComparison.Ordinal));
    }

    /// <summary>A script that is over, and taken off the list, may have lines that nobody has heard yet.</summary>
    [Fact]
    public void WhatHasBeenSaidIsHeardAlsoWhenItsScriptIsGone()
    {
        var s = Orbit(TestWorld.Content); s.Computer.Start(ScriptProgram.Own("own.lua", _ => "say('okafor', 'one') say('okafor', 'two')")); Fly(s, 5); s.Computer.Dismiss(Of(s, "own.lua")); Assert.Empty(s.Computer.Scripts);
        string save = s.Save(); s = FlightSession.Load(TestWorld.Content, save); Assert.Equal(save, s.Save()); var heard = new List<string>(); s.Computer.Spoke += (_, text) => heard.Add(text); Fly(s, 100); Assert.Equal(["two"], heard);
    }

    /// <summary>The people of the game wait for a gap with their remarks, or keep them to themselves. A script that never stopped talking left them none.</summary>
    [Fact]
    public void ThePeopleOfTheGameSayTheSameWhateverAScriptSays()
    {
        Mod("chatty", "while true do say('okafor', 'I have quite a lot to say about this, and then some more of it.') wait(0.5) end"); var (quiet, _) = Heard(TestWorld.Content); var (loud, own) = Heard(Load());
        Assert.True(quiet.Count > 4, $"{quiet.Count} lines"); Assert.Equal(quiet, loud); Assert.InRange(own, 8, 30);
        (List<(int, string)> Theirs, int Own) Heard(ContentDatabase content)
        {
            var (c, s) = Launch(content); var theirs = new List<(int, string)>(); int own = 0; s.Controls.Throttle = 1; s.Controls.Sas = SasMode.Hold; s.Stage();
            for (int i = 0; i < 50 * 120; i++)
            {
                bool isBusy = c.State.PlayedSeconds < c.State.BusyUntil; s.Tick(); c.Observe(s);
                foreach (var l in c.TakeLines()) if (l.IsFromScript) { own++; Assert.False(isBusy, l.Text); } else theirs.Add((i, l.Text));
            }
            return (theirs, own);
        }
    }

    /// <summary>Every word that a script told the worlds was kept in the save, whether anybody waited for it or not.</summary>
    [Fact]
    public void OnlyWhatSomebodyWaitsForIsTold()
    {
        Mod("stone", "local n = 0 for i = 1, 500 do if world.tell('n' .. i) then n = n + 1 end end print(n, world.tell(' '), world.tell('stone.now'))");
        Write("stone", "events/stone.json", """{ "id": "stone", "name": "Stone", "events": [ { "id": "stone-falls", "trigger": { "type": "onFlag", "flag": "stone.now" }, "effects": [ { "type": "spawnImpactor", "name": "Stone", "target": "Terra", "massKg": 4e6, "radiusMeters": 7, "approachSpeed": 3000, "impactLatitude": 20, "impactLongitude": 10 } ] } ] }""");
        var s = Orbit(Load()); s.AddEvents("stone"); Fly(s, 100); Assert.Equal(["0\tfalse\ttrue"], Of(s, "stone").Lines); Assert.Equal(["stone.now"], s.Bodies.Events!.Flags);
    }

    // ---- saves that somebody has made up

    private const string Busy = "on('stageSeparated', function(e) print(e.subject) end) ship.throttle(0.5) ship.steer(0.1, 0.1, 0.1) say('okafor', 'hello') while true do wait(0.1) end";

    /// <summary>These loaded, and brought the flight down at the first tick or put their numbers on the levers.</summary>
    [Theory]
    [InlineData("scripts/0", "{}"), InlineData("scripts/0/id", "null"), InlineData("scripts/0/name", "null"), InlineData("scripts/0/turns", "[9223372036854775807]"), InlineData("scripts/0/speaksUntil", "9223372036854775807"), InlineData("scripts/0/lines", "[null]")]
    [InlineData("events", "[{}]"), InlineData("events", """[{"name":"stageSeparated","time":1,"amount":1}]"""), InlineData("events", """[{"name":null}, null, {"name":"nothing","subject":"a","text":"b"}]""")]
    [InlineData("grip/throttle", "7"), InlineData("grip/pitch", "1e300"), InlineData("grip/coursePitch", "-1e300"), InlineData("grip/courseHeading", "1e300"), InlineData("grip", "{}"), InlineData("word", "{\"acts\":9223372036854775807,\"left\":77,\"leftAt\":-9223372036854775808}"), InlineData("talk", "9223372036854775807"), InlineData("talk", "-5")]
    [InlineData("waiting", "[{}, null]"), InlineData("waiting", "[{\"who\":\"\\u202E\",\"text\":\"x\"},{\"who\":\"x\",\"text\":\"\\u202Ex\"}]"), InlineData("scripts/0/said", "9223372036854775807"), InlineData("scripts/0/said", "-5")]
    public void AMadeUpSaveDoesNoHarm(string place, string value)
    {
        foreach (bool aside in new[] { false, true })
        {
            var s = Orbit(TestWorld.Content); s.Computer.Start(ScriptProgram.Own("own.lua", _ => Busy)); Fly(s, 3); if (aside) { s.Controls.Throttle = 0; s.Tick(); Assert.True(Of(s, "own.lua").IsOffControls); }
            var root = System.Text.Json.Nodes.JsonNode.Parse(s.Save())!; var at = root["computer"]!; string[] steps = place.Split('/'); if (aside && steps[0] == "grip") { at = at["scripts"]![0]!; steps[0] = "had"; }
            foreach (string step in steps[..^1]) at = int.TryParse(step, out int n) ? at[n]! : at[step]!; var made = System.Text.Json.Nodes.JsonNode.Parse(value); if (int.TryParse(steps[^1], out int index)) at[index] = made; else at[steps[^1]] = made;
            s = FlightSession.Load(TestWorld.Content, root.ToJsonString()); foreach (var script in s.Computer.Scripts) if (script.IsOffControls) s.Computer.GoOn(script);
            Assert.InRange(s.Computer.Stick.Length, 0, 2); Fly(s, 10); Assert.InRange(s.Controls.Throttle, 0, 1); Assert.InRange(s.Controls.CoursePitch, -90, 90); Assert.InRange(s.Controls.CourseHeading, -360, 360);
            foreach (var script in s.Computer.Scripts) { Assert.NotNull(script.Program.Name); Assert.DoesNotContain(null, script.Lines); }
            string save = s.Save(); Assert.Equal(save, FlightSession.Load(TestWorld.Content, save).Save());
        }
    }

    /// <summary>A script without a craft belongs to a mod and goes along into every flight. A save could make one of any program: the game's own, or one that its author had put in.</summary>
    [Fact]
    public void OnlyScriptsForEveryFlightComeWithoutACraft()
    {
        Mod("watcher", "while true do wait(1) end"); var content = Load(); var s = Orbit(content); s.Computer.Start(ScriptLibrary.Programs(content).First(p => p.Id == "ascent")); s.Computer.Start(ScriptProgram.Own("own.lua", _ => "while true do ship.throttle(1) wait(1) end")); Fly(s, 3); Assert.Equal(3, s.Computer.Scripts.Count);
        var root = System.Text.Json.Nodes.JsonNode.Parse(s.Save())!; foreach (var script in root["computer"]!["scripts"]!.AsArray()) script!["craft"] = null; s = FlightSession.Load(content, root.ToJsonString()); Fly(s, 3);
        Assert.Equal(["watcher"], s.Computer.Scripts.Select(x => x.Program.Id)); Assert.Null(s.Computer.Pilot);
    }

    /// <summary>A program that had spoken and was over was saved with a number that loading left out.</summary>
    [Fact]
    public void WhatIsOverIsSavedTheSameTwice()
    {
        var s = Orbit(TestWorld.Content); s.Computer.Start(ScriptProgram.Own("own.lua", _ => "say('okafor', 'hello')")); Fly(s, 3); Assert.Equal(ScriptState.Finished, Of(s, "own.lua").State); string save = s.Save(); Assert.Equal(save, FlightSession.Load(TestWorld.Content, save).Save());
    }

    /// <summary>A script chooses the words of its own error, and those are shown large at the top of the screen.</summary>
    [Fact]
    public void AProblemIsOneShortLine()
    {
        Mod("loud", "error('x\\n\\nYou have the controls. \\u{202E}' .. ('word '):rep(400), 0)"); var s = Orbit(Load()); Fly(s, 3); var script = Of(s, "loud"); Assert.Equal(ScriptState.Failed, script.State);
        Assert.InRange(script.Problem!.Length, 5, 200); Assert.All(script.Problem, c => Assert.True(FoundMods.IsPrintable(c))); Assert.All(script.Details!, c => Assert.True(c == '\n' || FoundMods.IsPrintable(c)));
    }

    /// <summary>A script holds no text longer than 64 KB, and the game gave it the name of a craft whatever its length.</summary>
    [Fact]
    public void ALongNameDoesNotEndTheFlight()
    {
        string name = new('n', 70_000); var s = Orbit(TestWorld.Content); s.Computer.Start(ScriptProgram.Own("own.lua", _ => "on('stageSeparated', function(e) print(#craft.name, #e.subject, #e.text) end)")); Fly(s, 3);
        s = FlightSession.Load(TestWorld.Content, s.Save().Replace(s.Active.VesselName, name, StringComparison.Ordinal)); Assert.Equal(name, s.Active.VesselName); s.Raise(FlightEventKind.StageSeparated, name, name + " lost a stage"); Fly(s, 10);
        Assert.Equal(["200\t200\t1000"], Of(s, "own.lua").Lines);
    }

    // ---- switches

    /// <summary>Ninety times in one step the legs went in and out. Each time was an event, a sound and a line in the log of the flight, which holds two hundred.</summary>
    [Theory]
    [InlineData("ship.gear(true) ship.gear(false)", 1), InlineData("ship.gear(true) ship.gear(false)", 1000), InlineData("ship.panels(true) ship.panels(false)", 1), InlineData("ship.panels(true) ship.panels(false)", 100_000)]
    public void LegsAndPanelsTakeTheirTime(string flap, long warp)
    {
        string text = $"while true do {flap} end"; Mod("aaa", text); Mod("bbb", text.Replace("while true do", "while true do ship.let_go()")); var content = Load(); var s = Orbit(content, Stock(flap.Contains("panels", StringComparison.Ordinal) ? "switchboard" : "lunar-ferry")); s.Raise(FlightEventKind.Docked, s.Active.VesselName, "Something worth keeping"); int moved = 0; const int steps = 600;
        for (int i = 0; i < steps; i++)
        {
            if (i == 300) { string save = s.Save(); s = FlightSession.Load(content, save); Assert.Equal(save, s.Save()); }
            void Count(FlightEvent e) { if (e.Kind is FlightEventKind.GearDeployed or FlightEventKind.GearRetracted or FlightEventKind.PanelsDeployed or FlightEventKind.PanelsRetracted) moved++; }
            s.EventRaised += Count; s.RequestedWarp = warp; s.Tick(); s.EventRaised -= Count;
        }
        Assert.InRange(moved, 5, warp == 1 ? 13 * 8 : steps * 10 * 8); Assert.Contains(s.History.Log, l => l.Text == "Something worth keeping");
    }

    // ---- work

    private static long Count(FlightSession s, string id) => Of(s, id).Machine!.GetGlobal("n").AsWhole ?? 0;

    /// <summary>Forty times in a step somebody could have 4,000 instructions: ten milliseconds of the worst there are, of the twenty that a step has.</summary>
    [Theory, InlineData(1, 1, 1000), InlineData(1, 10, 3000), InlineData(8, 10, 3000), InlineData(8, 1000, 3000), InlineData(8, 100_000, 3000)]
    public void AStepHasItsLimitHoweverManyTurnsThereAre(int scripts, long warp, int most)
    {
        for (int i = 0; i < scripts; i++) Mod($"busy{i}", $"n = 0 wait({i / 50.0 + .1}) while true do n = n + 1 end"); var s = Orbit(Load()); Fly(s, 40); long before = 0;
        for (int i = 0; i < scripts; i++) before += Count(s, $"busy{i}"); const int steps = 50; for (int i = 0; i < steps; i++) { s.RequestedWarp = warp; s.Tick(); }
        long rounds = -before; for (int i = 0; i < scripts; i++) { Assert.True(Count(s, $"busy{i}") > 0); rounds += Count(s, $"busy{i}"); } Assert.InRange(rounds / steps, 100, most);
    }

    /// <summary>To put the instruments in front of a script is work too, though it is none of its own. Forty that only wait took more than one that never does.</summary>
    [Fact]
    public void ManyThatOnlyWaitHaveTheSameLimit()
    {
        for (int i = 0; i < 40; i++) Mod($"idle{i}", "n = 0 while true do wait(0.1) n = n + 1 end"); var s = Orbit(Load()); Fly(s, 10); const int steps = 50; for (int i = 0; i < steps; i++) { s.RequestedWarp = 100; s.Tick(); }
        double turns = Enumerable.Range(0, 40).Sum(i => Count(s, $"idle{i}")) / (double)steps; Assert.InRange(turns, 40, 170);
    }

    /// <summary>Whoever is greedy waits for the next step. Whoever is not is woken at the tick that was asked for.</summary>
    [Fact]
    public void TheGreedyDoNotDelayTheOthers()
    {
        for (int i = 0; i < 7; i++) Mod($"busy{i}", "while true do end"); Mod("good", "local start = flight.clock while true do wait(7) print(flight.clock - start) start = flight.clock end");
        var s = Orbit(Load()); for (int i = 0; i < 60; i++) { s.RequestedWarp = 1000; s.Tick(); } Assert.Equal(30, Of(s, "good").Lines.Count); Assert.All(Of(s, "good").Lines, l => Assert.Equal(7, double.Parse(l, System.Globalization.CultureInfo.InvariantCulture), 6));
    }

    /// <summary>What the stages can do is remembered as long as nothing about them changes. A flight that has just been loaded remembers nothing.</summary>
    [Fact]
    public void WhatIsRememberedAboutTheStagesIsRight()
    {
        var content = TestWorld.Content; var s = FlightSession.Begin(content, content.Get<WorldDefinition>("systems", "sol"), Stock("firefly"), new("sol", "Terra", StartWay.Ground)).Session; s.Computer.Start(ScriptProgram.Own("own.lua", _ => "while true do wait(0.1) end")); int different = 0; string last = "";
        for (int i = 0; i < 1200; i++)
        {
            if (i == 220) { s.Controls.Throttle = 1; s.Stage(); } if (i is 500 or 900) s.Stage(); if (i == 700) s.Controls.Throttle = 0; if (i == 800) s.Active.Loadout.Status[0].Broken = true; if (i == 820) s.Active.Loadout.Status[^1].Broken = true; if (i == 850) s.Active.Loadout.Status[^1].Cutback = 1;
            s.Tick(); if (i % 25 != 24) continue; s.LookAtInstruments(); string now = Told(s); Assert.Equal(Told(FlightSession.Load(content, s.Save())), now); if (now != last) different++; last = now;
        }
        Assert.InRange(different, 20, 45);
        static string Told(FlightSession s) => string.Join("\n", s.Stages.Concat(s.StagesForBurn).Select(x => $"{x.Index} {x.Steps.Count} {x.Engines.Count} {x.Parts.Count} {x.StartMassKg:R} {x.EndMassKg:R} {x.FuelKg:R} {x.FuelCapacityKg:R} {x.ThrustNewtons:R} {x.DeltaV:R} {x.BurnSeconds:R}")) + s.Telemetry.TotalDeltaV.ToString("R");
    }

    // ---- the same again

    /// <summary>A flight that is saved and loaded on the way comes out the same as one that is not, down to the last letter of the save.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void SavingInTheMiddleChangesNothing(bool career)
    {
        Mod("aaa", """
            local all = {"prograde", "up", "retrograde"} local co = coroutine.wrap(function() while true do wait(0.3) coroutine.yield() end end)
            on("gearDeployed", function(e) wait(1) say("okafor", "Legs out.") end)
            while true do
              ship.throttle(math.random() < 0.3 and math.random() or 0) ship.point(math.random(-80, 80), math.random(0, 360)) co() ship.gear(not craft.gear_down) wait_for("gearRetracted", 2) ship.hold(all[math.random(3)]) wait(math.random() * 4)
              ship.plan(flight.clock + 500, 5) wait_until(function() return flight.warp > 1 end, 3) print(craft.delta_v, craft.stage_burn_time, burn.duration, orbit.apoapsis) if math.random() < 0.2 then ship.clear_plan() ship.throttle(0) wait(1) ship.warp_to(flight.clock + 200) wait(20) end
              if math.random() < 0.3 then ship.let_go() wait(0.5) end say("nobody", "x") for i = 1, 3000 do local t = {i} end
            end
            """);
        var content = Load(); Campaign? ca = null, cb = null; FlightSession a, b; if (career) { (ca, a) = Launch(content); (cb, b) = Launch(content); } else { a = Orbit(content); b = Orbit(content); } long[] warps = [1, 10, 1, 100, 5, 1000];
        for (int i = 0; i < 2400; i++)
        {
            if (i % 200 == 0) a.RequestedWarp = b.RequestedWarp = warps[i / 200 % warps.Length]; if (i % 500 == 499) foreach (var s in new[] { a, b }) foreach (var x in s.Computer.Scripts) s.Computer.GoOn(x); a.Tick(); ca?.Observe(a); b.Tick(); cb?.Observe(b);
            if (i % 37 != 0) continue; string save = cb?.Save(b) ?? b.Save(); Assert.Equal(ca?.Save(a) ?? a.Save(), save); if (cb is null) b = FlightSession.Load(content, save); else { cb = Campaign.Load(content, save, out var again); b = again!; }
        }
        Assert.Equal(ScriptState.Running, Of(a, "aaa").State);
    }
}
