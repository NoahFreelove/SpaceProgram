using System;
using System.Collections.Generic;
using System.Linq;
using Game.Client.Screens;
using Game.Client.Screens.Start;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Capture;

/// <summary>Choosing where a flight of the sandbox begins, and what the player sees when it has begun.</summary>
internal static partial class CaptureScenes
{
    [CaptureGroup]
    private static IEnumerable<CaptureScene> StartScenes()
    {
        StartScreen Choosing(GameServices s, FlightStart last, string craft = "lunar-ferry", bool own = true)
        {
            s.Settings.LastStart = last; var design = craft == "ferry" ? Ferry(s) : PartCatalog.StockCrafts(s.Content).First(d => d.Id == craft); return new(s, new(s.Parts.Build(design), design.Name, () => { }, own ? "Back to the hangar" : "Back to the title", (_, _) => { }, own ? null : _ => { }));
        }
        FlightStart On(GameServices s, string body, StartWay way) => new(StartPlan.Home(s.Content).Id, body, way);
        CaptureScene Page(string name, string body, StartWay way, Action<GameServices, StartScreen>? then = null, string craft = "lunar-ferry") =>
            new("start-" + name, s => { var screen = Choosing(s, On(s, body, way), craft); then?.Invoke(s, screen); return screen; });
        yield return Page("terra", "Terra", StartWay.Pad); yield return Page("luna", "Luna", StartWay.Ground); yield return Page("rust", "Rust", StartWay.Orbit); yield return Page("goliath", "Goliath", StartWay.Orbit); yield return Page("sun", "Sun", StartWay.Orbit);
        yield return Page("veil", "Veil", StartWay.Descent); yield return Page("pebble", "Pebble", StartWay.Ground); yield return Page("weak", "Veil", StartWay.Pad, craft: "ferry"); yield return Page("short", "Terra", StartWay.Pad, craft: "firefly");
        yield return Page("spot", "Rust", StartWay.Ground, (_, screen) => screen.Open(StartWay.Ground));
        yield return Page("spot-sea", "Terra", StartWay.Ground, (_, screen) => { screen.Choice.PointAt(20, -150); screen.Open(StartWay.Ground); });
        yield return Page("spot-pad", "Luna", StartWay.Pad, (_, screen) => screen.Open(StartWay.Pad));
        yield return Page("height", "Rust", StartWay.Orbit, (_, screen) => { screen.Choice.Altitude = 1.2e6; screen.Choice.Inclination = 60; screen.Open(StartWay.Orbit); });
        yield return Page("events", "Terra", StartWay.Pad, (_, screen) => { screen.Choice.Events.Add(screen.Choice.Sets()[0].Id); screen.Overlays.Push(new StartEventsOverlay(screen.Choice)); });
        // A world, or a sun, of any other system: SPACE_START=kitchen,Elevenses,Orbit.
        yield return new("start-any", s => { string[] asked = (Environment.GetEnvironmentVariable("SPACE_START") ?? "kitchen,Elevenses,Pad").Split(','); return Choosing(s, new(asked[0], asked[1], Enum.Parse<StartWay>(asked[2]))); });
        yield return new("start-stock", s => Choosing(s, On(s, "Murk", StartWay.Descent), own: false));

        void Fly(IScreen screen, int _) => ((FlightScreen)screen).FixedTick();
        FlightScreen Begun(GameServices s, string body, StartWay way, string craft, Action<FlightScreen> frame, bool hud = false)
        {
            var design = craft == "ferry" ? Ferry(s) : craft == "probe" ? Probe(s) : PartCatalog.StockCrafts(s.Content).First(d => d.Id == craft); var flight = FlightSession.Begin(s.Content, StartPlan.Home(s.Content), s.Parts.Build(design), On(s, body, way), design.Name).Session;
            var screen = new FlightScreen(s, flight); for (int i = 0; i < 5; i++) screen.FixedTick(); screen.Hud.Visible = hud; frame(screen); return screen;
        }
        foreach (var (name, body, craft, distance) in new[] { ("luna", "Luna", "lunar-ferry", 52), ("rust", "Rust", "lunar-ferry", 52), ("rust-far", "Rust", "ferry", 190), ("murk", "Murk", "ferry", 40), ("near", "Luna", "ferry", 24) })
            yield return new("field-pad-" + name, s => Begun(s, body, StartWay.Pad, craft, f => FromSun(f, name == "near" ? 60 : 125, distance, name == "near" ? 16 : 9)), Fly, 20);
        yield return new("field-pad-hud", s => Begun(s, "Luna", StartWay.Pad, "ferry", f => { FromSun(f, 125, 40, 9); f.Hud.Visible = true; }, true), Fly, 20);
        yield return new("field-pad-night", s => { var design = Ferry(s); var flight = FlightSession.Begin(s.Content, StartPlan.Home(s.Content), s.Parts.Build(design), On(s, "Luna", StartWay.Pad) with { Hour = StartHour.Night }, design.Name).Session; var screen = new FlightScreen(s, flight); for (int i = 0; i < 5; i++) screen.FixedTick(); FromSun(screen, 60, 34, 14); return screen; }, Fly, 20);
        // The pad of any world: SPACE_PAD=kitchen,Teatime, then how far to turn from the sun, the distance and the height of the camera.
        yield return new("pad-any", s =>
        {
            var w = (Environment.GetEnvironmentVariable("SPACE_PAD") ?? "piccadilly,Haymarket,125,300,9").Split(','); double N(int i) => double.Parse(w[i], System.Globalization.CultureInfo.InvariantCulture); var design = PartCatalog.StockCrafts(s.Content).First(d => d.Id == "lunar-ferry");
            var screen = new FlightScreen(s, FlightSession.Begin(s.Content, s.Content.Get<WorldDefinition>("systems", w[0]), s.Parts.Build(design), new(w[0], w[1], StartWay.Pad), design.Name).Session); for (int i = 0; i < 5; i++) screen.FixedTick(); FromSun(screen, N(2), N(3), N(4)); return screen;
        }, Fly, 20);
        yield return new("begun-goliath", s => Begun(s, "Goliath", StartWay.Orbit, "sandpiper", f => { FromSun(f, 150, 26, 12); f.Hud.Visible = true; }, true), Fly, 20);
        yield return new("begun-descent", s => Begun(s, "Rust", StartWay.Descent, "ferry", f => { FromSun(f, 140, 30, 14); f.Hud.Visible = true; }, true), Fly, 20);
    }
}
