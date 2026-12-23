using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Engine.Core;
using Engine.Platform;
using Engine.Sim;
using Game.Client;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Client.Ui;
using Game.Core.Content;
using Game.Core.Flight;
using ImGuiNET;
using Silk.NET.Input;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Instruments step back when they are not needed, and are there when they are: by themselves, for the pointer, for a pin, for a key and for a pad.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class InstrumentsTests(ITestOutputHelper output)
{
    private static FlightSession Part(string name) => name switch { "before lighting" => Stock("perch", LaunchKind.Pad), "under a parachute" => Sinking(), "engine cold" => FlightSession.Begin(TestWorld.Content, TestWorld.World, FlightStartTests.Lander(), new("sol", "Luna", StartWay.Descent)).Session, _ => CalmTests.Parts().First(p => p.Name == name).Session };
    private static FlightSession Stock(string id, LaunchKind launch) { var f = new FlightSession(TestWorld.Content, TestWorld.World, new Game.Core.Vehicles.PartCatalog(TestWorld.Content).Build(TestWorld.Content.Get<Game.Craft.CraftDesign>("crafts", id)), launch); f.Tick(); return f; }
    /// <summary>A few kilometres up and slow enough for the parachute.</summary>
    private static FlightSession Sinking()
    {
        var f = Stock("perch", LaunchKind.Orbit); var body = f.Vessel.Parent; Vec3d up = f.Telemetry.Up;
        f.Controller.SetRailsOrbit(f.Vessel, OrbitalMechanics.FromStateVectors(up * (body.Radius + 6000), f.Telemetry.East * 20 - up * 90, body.GravitationalParameter, f.Clock.CurrentSeconds)); for (int i = 0; i < 20; i++) f.Tick(); return f;
    }
    private static void Rest(ScreenProbe probe, FlightScreen screen, Vector2 at, int frames = 40) { ImGui.GetIO().AddMousePosEvent(at.X, at.Y); probe.Frame(screen, frames); }
    private static void Tap(ScreenProbe probe, FlightScreen screen, PadButton button) { probe.Hands.Down.Add(button); probe.Step(screen, 3); probe.Hands.Down.Clear(); probe.Step(screen, 3); }
    private static bool Laid(string name) => Kit.Laid!.Any(l => l.Name == name);

    /// <summary>Full shows all of it, calm less and bare least, whatever goes on. And what a lesson speaks of is there in all three.</summary>
    [Fact]
    public void LessIsNeverMore()
    {
        var hints = TestWorld.Content.All<CoachHint>("hints").Select(h => (string?)h.Id).Append(null).ToArray(); bool[] both = [false, true];
        foreach (var what in Enum.GetValues<Instrument>()) foreach (var phase in Enum.GetValues<FlightPhase>()) foreach (bool map in both) foreach (bool a in both) foreach (bool b in both) foreach (string? hint in hints)
        {
            var m = new Moment(phase, map, false, a, b, !b, a, b, a, b, a, hint); Extent full = Instruments.Wanted(HowMuch.Full, what, m), calm = Instruments.Wanted(HowMuch.Calm, what, m), bare = Instruments.Wanted(HowMuch.Bare, what, m);
            Assert.True(bare <= calm && calm <= full, $"{what}, {m}: {bare} {calm} {full}"); if (Instruments.Taught(hint) is { } lesson && lesson.What == what) Assert.True(bare >= lesson.Least, $"{hint} speaks of {what}, which is {bare}");
        }
    }

    /// <summary>Every lesson names a control or a figure. It has to be on the screen at that moment, whichever of the three steps is set.</summary>
    [Theory, InlineData("Calm"), InlineData("Bare"), InlineData("Full")]
    public void WhatALessonSpeaksOfIsOnTheScreen(string setting)
    {
        var much = Enum.Parse<HowMuch>(setting);
        // What to look for, among the words or the controls.
        var named = new Dictionary<string, (string Part, bool Map, string[] Words, string[] Controls)>
        {
            ["throttle"] = ("on the pad", false, ["0%"], []), ["ignition"] = ("before lighting", false, [], ["press1", "Ignition"]), ["wake-engine"] = ("engine cold", false, [], ["press1", "Ignition"]), ["turn-east"] = ("climbing", false, ["°"], []), ["stage"] = ("in a burn", false, [], ["Separate"]),
            ["coast"] = ("climbing", false, ["Ap"], []), ["circularize"] = ("coasting", false, ["Ap", "Pe"], ["sas" + (int)SasMode.Prograde]), ["warp"] = ("in orbit", false, ["1×"], ["warp3"]), ["map"] = ("in orbit", false, [], []),
            ["plan"] = ("on the map", true, [], []), ["trip"] = ("on the map", true, [], ["Plan a trip"]), ["drop-stages"] = ("coming down", false, [], ["Separate"]), ["shield-first"] = ("coming down", false, [], ["sas" + (int)SasMode.Retrograde]),
            ["parachute-wait"] = ("under a parachute", false, [], ["Chute"]), ["parachute"] = ("under a parachute", false, [], ["Chute"]), ["measure"] = ("in orbit", false, ["2 readings to take"], []), ["land"] = ("landing", false, ["Drift"], ["Gear", "sas" + (int)SasMode.Retrograde]),
            ["instruments"] = ("in orbit", false, [], []),
        };
        var hints = TestWorld.Content.All<CoachHint>("hints"); Assert.Equal(hints.Select(h => h.Id).Order(StringComparer.Ordinal), named.Keys.Order(StringComparer.Ordinal)); var missing = new List<string>();
        foreach (var hint in hints)
        {
            var (part, map, words, controls) = named[hint.Id]; using var probe = new ScreenProbe(settings: new() { Instruments = much }); using var screen = new FlightScreen(probe.Services, Part(part)); if (map) screen.ToggleMap(); screen.Hud.Programme = new("Science", () => 300, (_, _) => { }); screen.Hud.Readings = 2;
            // The coach teaches this and nothing else.
            screen.Hud.Coach!.Current = hint; probe.Frame(screen, 90); Assert.Equal(hint.Id, screen.Hud.Lesson?.Id);
            foreach (string w in words) if (!probe.Said.Any(s => s.Contains(w, StringComparison.Ordinal))) missing.Add($"{hint.Id}: no \"{w}\" among {string.Join(" | ", probe.Said)}");
            foreach (string c in controls) if (!Kit.Seen!.Keys.Any(k => k == c || k.EndsWith(' ' + c))) missing.Add($"{hint.Id}: no {c} among {string.Join(" ", Kit.Seen!.Keys)}");
        }
        foreach (string m in missing) output.WriteLine(m); Assert.Empty(missing);
    }

    [Fact]
    public void ThePointerOpensWhatHasSteppedBackAndAPinKeepsIt()
    {
        var settings = new GameSettings(); var probe = new ScreenProbe(settings: settings); var screen = new FlightScreen(probe.Services, Part("in orbit")); probe.Frame(screen, 30); Assert.False(Laid("systems")); Assert.False(Laid("stages"));
        // The sign at the top right.
        var corner = new Vector2(1600 - 14 - 12, 14 + 12); Rest(probe, screen, corner, 5); Assert.False(Laid("systems")); Rest(probe, screen, corner); Assert.True(Laid("systems")); Assert.Contains("Total mass", probe.Said);
        Rest(probe, screen, new(800, 300), 20); Assert.True(Laid("systems")); Rest(probe, screen, new(800, 300), 60); Assert.False(Laid("systems"));
        Rest(probe, screen, corner); Assert.True(probe.Click(screen, "pinSystems")); Rest(probe, screen, new(800, 300), 90); Assert.True(Laid("systems")); Assert.Equal(["Systems"], settings.PinnedInstruments);
        // Another flight, another day.
        var kept = JsonSerializer.Deserialize<GameSettings>(JsonSerializer.Serialize(settings, GameJson.Options), GameJson.Options)!; screen.Dispose(); probe.Dispose(); using var later = new ScreenProbe(settings: kept); using var next = new FlightScreen(later.Services, Part("climbing")); later.Frame(next, 30); Assert.True(Laid("systems"));
        Assert.True(later.Click(next, "pinSystems")); Rest(later, next, new(800, 300), 90); Assert.False(Laid("systems")); Assert.Empty(kept.PinnedInstruments);
    }

    /// <summary>The staging button opens right under its sign: a click meant for the sign dropped a stage.</summary>
    [Theory, InlineData(4), InlineData(40)]
    public void AClickOnASignKeepsItOpenAndDoesNothingElse(int wait)
    {
        var settings = new GameSettings { Instruments = HowMuch.Bare }; var flight = Part("in orbit"); int stages = flight.Stages.Count; Assert.True(stages > 1); using var probe = new ScreenProbe(settings: settings); using var screen = new FlightScreen(probe.Services, flight); probe.Frame(screen, 30);
        var signs = Kit.Laid!.Where(l => l.Name == "mark").Select(l => (l.Min + l.Max) / 2).ToArray(); Assert.True(signs.Length > 4); var io = ImGui.GetIO(); var (sas, fine, gear, frame) = (flight.Controls.Sas, screen.Hud.FineControl, flight.Active.GearDeployed, flight.Controls.Frame);
        foreach (var at in signs)
        {
            int pinned = settings.PinnedInstruments.Count; Rest(probe, screen, at, wait); io.AddMouseButtonEvent(0, true); probe.Frame(screen, 2); io.AddMouseButtonEvent(0, false); probe.Frame(screen, 30); Assert.True(settings.PinnedInstruments.Count == pinned + 1, $"{at}: {string.Join(" ", settings.PinnedInstruments)}");
        }
        Assert.Equal((stages, false, sas, fine, gear, frame), (flight.Stages.Count, flight.Paused, flight.Controls.Sas, screen.Hud.FineControl, flight.Active.GearDeployed, flight.Controls.Frame));
        // Once the pointer has been elsewhere the button is a button.
        Rest(probe, screen, new(800, 300), 5); Assert.True(probe.Click(screen, "Separate")); flight.Tick(); Assert.Equal(stages - 1, flight.Stages.Count);
    }

    [Fact]
    public void OneKeyBringsEverythingAndTakesItAwayAgain()
    {
        using var probe = new ScreenProbe(); using var screen = new FlightScreen(probe.Services, Part("in orbit")); probe.Frame(screen, 30); int before = Kit.Laid!.Count; screen.KeyDown(Key.F4); probe.Frame(screen, 60);
        foreach (string name in new[] { "time", "stages", "systems", "orbit", "speed", "altitude" }) Assert.True(Laid(name), name); Assert.Contains("Eccentricity", probe.Said); Assert.Contains("Over", probe.Said); screen.KeyDown(Key.F4); probe.Frame(screen, 60); Assert.Equal(before, Kit.Laid!.Count);
        // Hiding all of it still hides all of it.
        screen.KeyDown(Key.F2); probe.Frame(screen, 5); Assert.Empty(Kit.Laid!); screen.KeyDown(Key.F4); probe.Frame(screen, 60); Assert.True(Laid("systems"));
    }

    [Fact]
    public void APadFindsAllOfItAndCanPinIt()
    {
        var settings = new GameSettings(); using var probe = new ScreenProbe(settings: settings); using var screen = new FlightScreen(probe.Services, Part("in orbit")); probe.Services.Pad.InUse = true; probe.Step(screen, 20); Assert.False(Laid("systems"));
        Tap(probe, screen, PadButton.Back); probe.Step(screen, 60); Assert.True(Laid("systems")); Assert.True(Laid("stages")); Assert.Contains("pinSystems", Kit.Seen!.Keys);
        Tap(probe, screen, PadButton.East); probe.Step(screen, 90); Assert.False(Laid("systems"));
    }

    /// <summary>A switch that is there is always at the same spot, so that a hand learns the way.</summary>
    [Fact]
    public void ASwitchIsWhereItWasLastTime()
    {
        foreach (string id in new[] { "SAS", "RCS", "Fine", "Gear", "Solar", "Chute" })
        {
            var places = new HashSet<Vector2>();
            foreach (bool all in new[] { false, true })
            {
                var flight = Part("in orbit"); using var probe = new ScreenProbe(); using var screen = new FlightScreen(probe.Services, flight); screen.Hud.Panels.Everything = all; probe.Frame(screen, 40); if (Kit.Seen!.TryGetValue(id, out var at)) places.Add(at.Min);
                flight.Controls.Rcs = true; probe.Frame(screen, 40); if (Kit.Seen!.TryGetValue(id, out at)) places.Add(at.Min);
            }
            Assert.True(places.Count <= 1, $"{id}: {string.Join(" ", places)}");
        }
    }

    /// <summary>The first rockets have no antenna. "No link" stood in the corner through every one of their flights.</summary>
    [Fact]
    public void WhatACraftHasNeverHadIsNotMissed()
    {
        foreach (bool all in new[] { false, true })
        {
            using var probe = new ScreenProbe(); using var screen = new FlightScreen(probe.Services, Stock("firefly", LaunchKind.Orbit)); screen.Hud.Panels.Everything = all; probe.Frame(screen, 40); Assert.Equal(all, probe.Said.Contains("No link"));
        }
    }

    /// <summary>Nobody has to go looking for a flat battery.</summary>
    [Fact]
    public void WhatRunsOutComesForwardByItself()
    {
        var flight = Part("in orbit"); using var probe = new ScreenProbe(); using var screen = new FlightScreen(probe.Services, flight); probe.Frame(screen, 30); Assert.DoesNotContain("Charge", probe.Said);
        flight.Active.Loadout.SetCharge(flight.Active.Loadout.ChargeCapacityJoules * .2); flight.Tick(); probe.Frame(screen, 60); Assert.Contains("Charge", probe.Said); Assert.DoesNotContain("Total mass", probe.Said);
    }
}
