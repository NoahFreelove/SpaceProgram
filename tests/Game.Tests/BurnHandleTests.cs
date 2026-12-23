using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>A planned burn wins on the map: whatever is open, in whatever window, each of its handles can be seen and taken hold of.
/// The first person who planned one by hand found the handles under the panels.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class BurnHandleTests(ITestOutputHelper output)
{
    private static readonly Vector4[] Inks = [Theme.Prograde, Theme.Prograde, Theme.Normal, Theme.Normal, Theme.Radial, Theme.Radial];

    /// <summary>An orbit with one burn on the map, and as much round it as a flight can have.</summary>
    private sealed class Table : IDisposable
    {
        internal ScreenProbe Probe { get; } internal FlightScreen Screen { get; } internal FlightSession Session { get; } = TestWorld.Flight(LaunchKind.Orbit);
        internal MapView Map => Screen.Map;
        internal Table(int width, int height, float preference, string open)
        {
            Probe = new(width: width, height: height, preference: preference); Screen = new(Probe.Services, Session); Screen.ToggleMap(); Session.Target = "Luna"; Session.Tick(); if (open == "nothing") return;
            var hud = Screen.Hud; HudLayoutTests.Clutter(hud); hud.Panels.Everything = true; hud.Coach = new(TestWorld.Content, []); if (open == "trip") Map.ShowTrip(true); else hud.ToggleDrawer(Drawer.Craft);
        }
        internal void Burn(double share, double distance, double yaw)
        {
            Session.Plan.Clear(); Session.Plan.Add(new(Session.Clock.TickCount + 500 + (long)(Session.Telemetry.Orbit!.Elements.Period * share / FlightSession.TickSeconds), new Vec3d(60, 0, 0)));
            Map.SelectedNode = 0; Map.Camera.Pitch = .8; Map.Camera.Yaw = yaw; Map.Frame(Session); Map.Settle(distance); Step(4, 8);
        }
        /// <summary>Frames of the game; <paramref name="pace"/> makes them longer, for what only takes time.</summary>
        internal void Step(int frames = 1, int pace = 1) { ImGui.GetIO().DeltaTime = pace / 60f; for (int i = 0; i < frames; i++) { Map.Frame(Session, pace / 60.0); Probe.Step(Screen); } ImGui.GetIO().DeltaTime = 1 / 60f; }
        internal void Point(Vector2 at, bool press = false) { Probe.Services.Ui.ScriptedPointer = at; Probe.Services.Ui.ScriptedPress = press; }
        internal Vec3d DeltaV => Session.Plan.Nodes[0].DeltaVPnr;
        public void Dispose() { Screen.Dispose(); Probe.Dispose(); }
    }

    public static TheoryData<int, int, float> Windows() => new()
    { { 1280, 720, 1 }, { 1280, 720, 1.25f }, { 1600, 900, 1 }, { 1920, 1080, 1.25f }, { 2560, 1080, 1 }, { 3440, 1440, 1.25f }, { 3840, 2160, 1 }, { 3840, 2160, 1.5f } };

    private static string? Covering(Vector2 at, float radius, bool tooltip = true) => Kit.Laid!.Where(l => l.Name != "tooltip" || tooltip).Where(l => Vector2.Distance(at, Vector2.Clamp(at, l.Min, l.Max)) < radius).Select(l => l.Name).FirstOrDefault();

    [Theory, MemberData(nameof(Windows))]
    public void EveryHandleCanBeSeenAndPulledWhateverIsOpen(int width, int height, float preference)
    {
        var wrong = new List<string>(); int looked = 0;
        foreach (string open in new[] { "nothing", "trip", "drawer" })
        {
            using var table = new Table(width, height, preference, open); var map = table.Map; var room = ImGui.GetIO().DisplaySize; int turn = 0;
            foreach (var (distance, yaw) in new[] { (1.25e6, .3), (2.6e6, 1.9), (6e6, 4.0) })
                for (int k = 0; k < 8; k++)
                {
                    string where = $"{open}, {distance:0} m away, burn {k} of 8"; void Wrong(string what) => wrong.Add($"{where}: {what}");
                    table.Point(new(-50, -50)); table.Burn(k / 8.0, distance, yaw); if (map.BurnSpot is not { } marker) continue; looked++;
                    if (map.HandleSpots.Count != 6) { Wrong("no handles"); continue; }
                    foreach (var (at, h) in map.HandleSpots.Select((p, i) => (p, i)))
                    {
                        if (at.X < 12 || at.Y < 12 || at.X > room.X - 12 || at.Y > room.Y - 12) Wrong($"handle {h} leaves the window");
                        if (Covering(at, 12) is { } name) Wrong($"{name} covers handle {h}");
                    }
                    if (Covering(marker, 12) is { } over) Wrong($"{over} covers the burn");
                    if (Painted(table.Probe, map, marker) is { } hidden) Wrong(hidden);

                    // Every one of them answers to the pointer, and its help hides none of the others.
                    for (int h = 0; h < 6; h++)
                    {
                        table.Point(map.HandleSpots[h]); table.Step(2); if (!map.OnHandle) { Wrong($"handle {h} does not feel the pointer"); continue; }
                        if (Kit.Laid!.All(l => l.Name != "tooltip")) Wrong($"handle {h} does not say what it is"); foreach (var at in map.HandleSpots) if (Covering(at, 12) is { } name) Wrong($"{name} covers a handle while the pointer is on {h}");
                    }

                    // One is pulled, and nothing moves meanwhile.
                    int pull = turn++ % 6; var from = map.HandleSpots[pull]; var way = Vector2.Normalize(from - (map.HandleSpots[0] + map.HandleSpots[1]) / 2); var before = table.DeltaV; table.Point(from); table.Step(6, 8); var stood = Stand();
                    table.Point(from, true); table.Step(2); for (int i = 1; i <= 8; i++) { table.Point(from + way * i * 6, true); table.Step(); } if (Covering(from + way * 48, 12) is { } lies) Wrong($"{lies} covers handle {pull} while it is pulled");
                    foreach (var (name, at) in Stand()) if (!stood.Any(s => s.Name == name && Vector2.Distance(s.Min, at) <= 1)) Wrong($"{name} came back or moved while handle {pull} was being pulled");
                    table.Point(from + way * 48); table.Step(); var change = table.DeltaV - before; double along = (pull / 2) switch { 0 => change.X, 1 => change.Y, _ => change.Z } * (pull % 2 == 0 ? 1 : -1); if (along < .5) Wrong($"pulling handle {pull} changed the burn by {along:0.0} m/s");

                    // The burn itself is taken along its orbit.
                    if (map.BurnSpot is not { } now) { Wrong("the burn is gone"); continue; }
                    long tick = table.Session.Plan.Nodes[0].Tick; table.Point(now); table.Step(2); table.Point(now, true); table.Step(2); var aside = now + Vector2.Normalize(map.HandleSpots[0] - map.HandleSpots[1]) * 40;
                    table.Point(aside, true); table.Step(3); if (map.BurnSpot is { } moved && Covering(moved, 12) is { } lid) Wrong($"{lid} covers the burn while it is moved"); table.Point(aside); table.Step(); if (table.Session.Plan.Nodes[0].Tick == tick) Wrong($"the burn cannot be moved from {now} to {aside}");
                }
        }
        foreach (string w in wrong.Take(40)) output.WriteLine(w); output.WriteLine($"{looked} burns looked at"); Assert.Empty(wrong); Assert.True(looked > 40, $"only {looked} burns were in the picture");
    }
    /// <summary>Panels that stand at full strength, and where.</summary>
    private static List<(string Name, Vector2 Min)> Stand() => [.. Kit.Laid!.Where(l => l.Name != "tooltip").Select(l => (l.Name, l.Min))];

    /// <summary>What is seen at the rim of each handle is that handle: nothing is painted over it.</summary>
    private static string? Painted(ScreenProbe probe, MapView map, Vector2 marker)
    {
        const uint rgb = 0xFFFFFF;
        for (int h = 0; h < 6; h++)
            if (!Enumerable.Range(0, 8).Any(i => probe.Over(map.HandleSpots[h] + 12 * new Vector2(MathF.Cos(i * .785f), MathF.Sin(i * .785f))).FirstOrDefault() is var top && (top & rgb) == (Theme.Color(Inks[h]) & rgb))) return $"something is painted over handle {h}";
        return Enumerable.Range(0, 8).Any(i => (probe.Over(marker + 12 * new Vector2(MathF.Cos(i * .785f), MathF.Sin(i * .785f))).FirstOrDefault() & rgb) == (Theme.Color(Theme.Plan) & rgb)) ? null : "something is painted over the burn";
    }

    /// <summary>With a pad the stick pushes a pointer: it gets to every handle, and holding the button and pushing on pulls it.</summary>
    [Theory, InlineData(1280, 720, 1.25f), InlineData(1600, 900, 1), InlineData(3440, 1440, 1)]
    public void AStickGetsToEveryHandle(int width, int height, float preference)
    {
        var wrong = new List<string>(); int looked = 0;
        foreach (string open in new[] { "trip", "drawer" })
        {
            using var table = new Table(width, height, preference, open); var (map, hands, ui) = (table.Map, table.Probe.Hands, table.Probe.Services.Ui); table.Probe.Services.Pad.InUse = true; table.Step(2);
            void Push(Vector2 to, int most, float close) { for (int i = 0; i < most && ui.PadPointer is { } at && Vector2.Distance(at, to) > close; i++) { var d = to - at; float speed = Math.Clamp(d.Length() / 70, .3f, 1); d = Vector2.Normalize(d) * speed; hands.Left = new(d.X, -d.Y); table.Step(); } hands.Left = default; table.Step(); }
            for (int k = 0; k < 12; k++)
            {
                table.Burn(k / 12.0, 2.6e6, 1.9); if (map.BurnSpot is null) continue; looked++; int h = k % 6; var before = table.DeltaV; var spot = map.HandleSpots[h];
                Push(spot, 200, 6); table.Step(12); if (!map.OnHandle) { wrong.Add($"{open}, burn {k}: the stick does not get to handle {h} at {spot}, it is at {ui.PadPointer}"); continue; }
                foreach (var at in map.HandleSpots) if (Covering(at, 12) is { } name) wrong.Add($"{open}, burn {k}: {name} covers a handle");
                var middle = (map.HandleSpots[0] + map.HandleSpots[1]) / 2; hands.Down.Add(PadButton.South); table.Step(3); Push(spot + Vector2.Normalize(spot - middle) * 40, 12, 4); table.Step(6); hands.Down.Clear(); table.Step(2);
                if ((table.DeltaV - before).Length < .5) wrong.Add($"{open}, burn {k}: pulling handle {h} with the stick did nothing");
            }
        }
        foreach (string w in wrong) output.WriteLine(w); output.WriteLine($"{looked} burns"); Assert.Empty(wrong); Assert.True(looked > 12);
    }
}
