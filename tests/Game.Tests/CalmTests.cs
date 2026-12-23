using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Core;
using Engine.Sim;
using Game.Client.Capture;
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
    private static bool IsPanel(string name) => name.Length > 0 && name is not ("trip-open" or "strays");

    [Fact]
    public void HowMuchIsOnTheScreen()
    {
        output.WriteLine($"{"",-18}{"panels",8}{"words",8}");
        foreach (var (name, session, map, burn) in Parts())
        {
            using var probe = new ScreenProbe(); using var screen = new FlightScreen(probe.Services, session); if (map) screen.ToggleMap(); if (burn) screen.Map.SelectedNode = 0;
            probe.Frame(screen, 40); var panels = Kit.Laid!.Where(l => IsPanel(l.Name)).Select(l => l.Name).ToList(); var words = probe.Said.SelectMany(s => s.Split(' ', '\n')).Count(w => Regex.IsMatch(w, @"[\p{L}\p{N}]"));
            output.WriteLine($"{name,-18}{panels.Count,8}{words,8}   {string.Join(", ", panels)}   {session.Telemetry.Situation} {session.Telemetry.AltitudeTerrain:0} m"); output.WriteLine("    " + string.Join(" | ", probe.Said));
        }
    }
}
