using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Core;
using Engine.Sim;
using Game.Client.Capture;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Client.Ui;
using Game.Core.Flight;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>How much the instruments ask of whoever flies: how many panels stand round the craft and how many words are on them, in every part of a flight.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class CalmTests(ITestOutputHelper output)
{
    /// <summary>A flight in each of its parts, as it is in play.</summary>
    internal static IEnumerable<(string Name, FlightSession Session, bool Map, bool Burn)> Parts()
    {
        yield return ("on the pad", TestWorld.Flight(), false, false);
        yield return ("climbing", Climb(1500), false, false);
        yield return ("coasting", Coast(), false, false);
        yield return ("in orbit", Orbit(), false, false);
        yield return ("in a burn", Burning(), false, false);
        yield return ("coming down", Entry(), false, false);
        yield return ("landing", CockpitTests.AboveLuna(1800, 40, 12), false, false);
        yield return ("docking", DockingFlightTests.Meet("top", 12, 1), false, false);
        yield return ("landed", Landed(), false, false);
        yield return ("on the map", Orbit(), true, false);
        yield return ("planning a burn", Planned(), true, true);
    }
    private static FlightSession Climb(int ticks) { var f = TestWorld.Flight(); for (int i = 0; i < ticks; i++) { CaptureScenes.Ascend(f); f.Tick(); } return f; }
    private static FlightSession Orbit() { var f = TestWorld.Flight(LaunchKind.Orbit); f.Tick(); return f; }
    /// <summary>Out of the air with the engine off, on a path that comes down again.</summary>
    private static FlightSession Coast()
    {
        var f = TestWorld.Flight(LaunchKind.Orbit); var body = f.Vessel.Parent; Vec3d up = f.Telemetry.Up;
        f.Controller.SetRailsOrbit(f.Vessel, OrbitalMechanics.FromStateVectors(up * (body.Radius + 85000), f.Telemetry.East * 1500 + up * 300, body.GravitationalParameter, f.Clock.CurrentSeconds)); f.Tick(); return f;
    }
    private static FlightSession Planned() { var f = TestWorld.Flight(LaunchKind.Orbit); f.Plan.Add(new(f.Clock.TickCount + 30000, new Vec3d(180, 60, 0))); f.Tick(); return f; }
    private static FlightSession Burning()
    {
        var f = TestWorld.Flight(LaunchKind.Orbit); f.Plan.Add(new(f.Clock.TickCount + 60, new Vec3d(600, 0, 0))); f.Controls.Sas = SasMode.Maneuver; for (int i = 0; i < 100; i++) f.Tick();
        f.Controls.Throttle = 1; for (int i = 0; i < 20; i++) f.Tick(); return f;
    }
    private static FlightSession Entry()
    {
        var f = TestWorld.Flight(LaunchKind.Orbit); var body = f.Vessel.Parent; Vec3d up = f.Telemetry.Up;
        f.Controller.SetRailsOrbit(f.Vessel, OrbitalMechanics.FromStateVectors(up * (body.Radius + 40000), f.Telemetry.East * 2100 - up * 250, body.GravitationalParameter, f.Clock.CurrentSeconds));
        f.Controls.Sas = SasMode.Retrograde; for (int i = 0; i < 50; i++) f.Tick(); return f;
    }
    private static FlightSession Landed() { var f = TestWorld.Flight(); f.Controls.Throttle = .01; f.Stage(); for (int i = 0; i < 100; i++) f.Tick(); f.Controls.Throttle = 0; for (int i = 0; i < 50; i++) f.Tick(); return f; }

    /// <summary>Things that are drawn without glass, or are only there to catch the mouse.</summary>
    private static bool IsPanel(string name) => name.Length > 0 && name is not ("trip-open" or "strays" or "mark" or "lamp");
    private static int Words(IEnumerable<string> said) => said.SelectMany(s => s.Split(' ', '\n')).Count(w => Regex.IsMatch(w, @"[\p{L}\p{N}]"));

    /// <summary>What a second's look finds: a craft and a world, or an instrument panel. Whoever adds to the screen has to take something away.</summary>
    [Theory, InlineData("Calm"), InlineData("Bare"), InlineData("Full")]
    public void ThePictureBelongsToTheCraft(string setting)
    {
        var much = Enum.Parse<HowMuch>(setting);
        output.WriteLine($"{much,-18}{"panels",8}{"words",8}{"glass",8}"); var over = new List<string>();
        foreach (var (name, session, map, burn) in Parts())
        {
            using var probe = new ScreenProbe(settings: new() { Instruments = much }); using var screen = new FlightScreen(probe.Services, session); if (map) screen.ToggleMap(); if (burn) screen.Map.SelectedNode = 0;
            probe.Frame(screen, 60); var panels = Kit.Laid!.Where(l => IsPanel(l.Name)).ToList(); int words = Words(probe.Said); double glass = panels.Sum(p => (p.Max.X - p.Min.X) * (double)(p.Max.Y - p.Min.Y)) / (1600 * 900) * 100;
            output.WriteLine($"{name,-18}{panels.Count,8}{words,8}{glass,7:0.0}%   {screen.Hud.Phase}: {string.Join(", ", panels.Select(p => p.Name))}"); output.WriteLine("    " + string.Join(" | ", probe.Said));
            var (most, talk) = much switch { HowMuch.Calm => name == "planning a burn" ? (4, 60) : (7, 50), HowMuch.Bare => name == "planning a burn" ? (4, 60) : (6, 45), _ => (10, 125) }; if (panels.Count > most || words > talk) over.Add($"{name}: {panels.Count} panels, {words} words");
        }
        Assert.Empty(over);
    }

    [Fact]
    public void EveryPartOfAFlightIsKnownForWhatItIs()
    {
        var expected = new Dictionary<string, FlightPhase>
        {
            ["on the pad"] = FlightPhase.Pad, ["climbing"] = FlightPhase.Ascent, ["coasting"] = FlightPhase.Coast, ["in orbit"] = FlightPhase.Orbit, ["in a burn"] = FlightPhase.Burn, ["coming down"] = FlightPhase.Descent, ["landing"] = FlightPhase.Landing,
            ["docking"] = FlightPhase.Docking, ["landed"] = FlightPhase.Landed, ["on the map"] = FlightPhase.Orbit, ["planning a burn"] = FlightPhase.Orbit,
        };
        foreach (var (name, session, _, _) in Parts()) Assert.Equal((name, expected[name]), (name, FlightPhases.At(session)));
    }

    /// <summary>An engine that stops for a moment while a stage drops does not turn the cockpit over.</summary>
    [Fact]
    public void AMomentIsNotAPartOfTheFlight()
    {
        var flight = Burning(); var phases = new FlightPhases(); phases.Update(flight, .02); Assert.Equal(FlightPhase.Burn, phases.Current); flight.Controls.Throttle = 0; flight.Tick(); Assert.Equal(FlightPhase.Orbit, FlightPhases.At(flight));
        for (int i = 0; i < 100; i++) phases.Update(flight, .02); Assert.Equal(FlightPhase.Burn, phases.Current); for (int i = 0; i < 40; i++) phases.Update(flight, .02); Assert.Equal(FlightPhase.Orbit, phases.Current);
        var pad = TestWorld.Flight(); phases.Reset(); phases.Update(pad, .02); Assert.Equal(FlightPhase.Pad, phases.Current);
    }
}
