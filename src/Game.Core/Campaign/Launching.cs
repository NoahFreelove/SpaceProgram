using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;

namespace Game.Core.Campaigns;

/// <summary>What the player wants to fly.</summary>
/// <param name="Crew">Roster ids; empty for a remote flight.</param>
public sealed record FlightRequest(CraftLoadout Craft, string Name, IReadOnlyList<string>? Crew = null, string? Site = null);

/// <summary>The paperwork before a launch. Launching needs <see cref="Problems"/> to be empty.</summary>
public sealed record FlightPlan(double Cost, double MassKg, double DeltaV, int Stages, int Seats, IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings)
{ public bool CanLaunch => Problems.Count == 0; }

/// <summary>Everything needed to build a craft on its pad.</summary>
public sealed record LaunchOrder(ContentDatabase Content, WorldDefinition World, CraftLoadout Craft, string VesselName, string? Site);

/// <summary>
/// The one world a career happens in, kept as a flight save. Craft left in orbit,
/// craters and broken moons are all still there at the next launch.
/// </summary>
/// <remarks>
/// A <see cref="FlightSession"/> can only be created with one new craft in an untouched
/// world, so craft are carried between worlds by moving their entries from save to save.
/// Nothing but names and the two lists is interpreted here, which keeps this independent
/// of what the flight layer stores about a craft.
/// </remarks>
internal static class Universe
{
    /// <summary>Advance calls spent on catching a world up. Only a craft that cannot coast gets near this.</summary>
    private const int Patience = 400_000;

    /// <summary>A flight save without any craft but the named ones.</summary>
    /// <remarks>The flight lists everything that ever left a hangar, down to the last spent tank. What moves
    /// about up there without being on that list was put there by the world, a rock on its way down for one, and stays.</remarks>
    internal static string Keep(string save, ICollection<string> vessels)
    {
        var (root, world) = Open(save); var swept = Names(root).Except(vessels).ToHashSet(StringComparer.Ordinal);
        Remove(root, "crafts", "vesselName", swept.Contains); Remove(world, "Vessels", "Name", swept.Contains);
        return Close(root, world);
    }

    /// <summary>Puts a craft from its own untouched world onto the pad of this one.</summary>
    /// <param name="world">Null for the first launch of a career: the pad's own world becomes the universe.</param>
    /// <param name="due">Event sets to start now. Those that could be started are returned in <paramref name="started"/>.</param>
    internal static FlightSession Launch(FlightSession pad, string? world, double elapsed, IEnumerable<string> due, out IReadOnlyList<string> started)
    {
        string own = pad.Save(), name = pad.Active.VesselName; var content = pad.Content;
        var (root, padWorld) = Open(own); var (before, universe) = Open(Keep(world ?? own, world is null ? [] : Names(JsonNode.Parse(world)!.AsObject()).Except([name]).ToArray()));
        var sim = Advance(universe, elapsed); long tick = sim.Clock.TickCount; started = Join(sim, due, content, pad.World); universe = Written(sim);
        // It arrives exactly as its own world had it: the same place on its path, at a later date.
        var craft = Take(padWorld, "Vessels", "Name", name); var orbit = craft["Orbit"]!; orbit["Epoch"] = (double)orbit["Epoch"]! + (tick - pad.Clock.TickCount) * FlightSession.TickSeconds;
        Array(universe, "Vessels").Add(craft); var crafts = Array(before, "crafts"); crafts.Add(Take(root, "crafts", "vesselName", name));
        before.Remove("crafts"); root["crafts"] = crafts; root["startTick"] = tick;
        return FlightSession.Load(content, Close(root, universe));
    }

    /// <summary>Opens this world with another of its craft at the controls.</summary>
    internal static FlightSession Resume(ContentDatabase content, string world, string name, double elapsed, double flownSeconds)
    {
        var (root, universe) = Open(world); var sim = Advance(universe, elapsed); long tick = sim.Clock.TickCount; universe = Written(sim);
        var craft = Array(root, "crafts").First(c => (string?)c!["vesselName"] == name)!;
        root["active"] = name; root["plan"] = craft["plan"]?.DeepClone() ?? new JsonArray(); root["target"] = null; root["throttle"] = 0; root["requestedWarp"] = 1; root["paused"] = false;
        root["startTick"] = Math.Max(0, tick - (long)(flownSeconds / FlightSession.TickSeconds));
        if (root.ContainsKey("hold")) root["hold"] = null;
        return FlightSession.Load(content, Close(root, universe));
    }

    /// <summary>Lets time go by in a stored world with nobody at any controls.</summary>
    /// <param name="flags">Raised first: what the story has said by the time the wait begins.</param>
    internal static (string World, SaveGame.LoadResult After, IReadOnlyList<string> Started) Pass(string world, double elapsed, IEnumerable<string> flags,
        IEnumerable<string> due, ContentDatabase content, WorldDefinition definition)
    {
        var (root, universe) = Open(world); var sim = Advance(universe, elapsed, flags); var started = Join(sim, due, content, definition);
        // What a set does on its first day has happened by the time anybody asks.
        if (started.Count > 0) sim.Controller.Advance(1);
        return (Close(root, Written(sim)), sim, started);
    }

    private static SaveGame.LoadResult Advance(JsonObject world, double seconds, IEnumerable<string>? flags = null)
    {
        var sim = Opened(world);
        if (sim.BodyController.Events is { } events) foreach (string flag in flags ?? []) if (!events.HasFlag(flag)) events.SetFlag(flag);
        long target = sim.Clock.TickCount + (long)Math.Round(seconds / sim.Clock.FixedDeltaTime);
        for (int n = 0; n < Patience && sim.Clock.TickCount < target; n++)
        {
            string? before = sim.BodyController.Events is not null && sim.BodyController.NBodyWindows.Count == 0 && sim.Controller.Vessels.Any(v => v.Mode == VesselMode.Rails)
                ? SaveGame.Save(sim.System, sim.Clock, sim.Controller, sim.BodyController) : null;
            if (sim.Controller.Advance(Math.Min(target - sim.Clock.TickCount, 1_000_000)) == 0) break;
            if (before is not null && sim.BodyController.NBodyWindows.Count > 0) sim = Through(before, target);
        }
        return sim;
    }

    /// <summary>Takes a world through an encounter between its bodies with nobody at any controls.</summary>
    /// <remarks>
    /// While bodies pull each other about, the engine integrates every free craft fifty times a second: half a minute
    /// of somebody's life for each day of it. Nobody is looking at these, so craft that merely coast sit it out, and
    /// go on round the same world on the same path. One whose world did not survive is lost with it. In flight,
    /// every craft goes through it for real.
    /// </remarks>
    private static SaveGame.LoadResult Through(string before, long target)
    {
        var world = JsonNode.Parse(before)!.AsObject(); var coasting = Array(world, "Vessels").Where(v => (string)v!["Mode"]! == nameof(VesselMode.Rails)).Select(v => v!.DeepClone()).ToArray();
        Remove(world, "Vessels", "Name", n => coasting.Any(c => (string)c["Name"]! == n));
        var sim = Opened(world);
        for (bool met = false; sim.Clock.TickCount < target && !(met && sim.BodyController.NBodyWindows.Count == 0); met |= sim.BodyController.NBodyWindows.Count > 0)
            if (sim.Controller.Advance(Math.Min(target - sim.Clock.TickCount, 1_000_000)) == 0) break;
        world = Written(sim); foreach (var craft in coasting) if (sim.System.Bodies.Any(b => b.Name == (string)craft["Parent"]!)) Array(world, "Vessels").Add(craft);
        return Opened(world);
    }
    private static SaveGame.LoadResult Opened(JsonObject world)
    {
        var sim = SaveGame.Load(world.ToJsonString()); sim.BodyController.GivesUpHopelessWindows = true; return sim;
    }
    private static JsonObject Written(SaveGame.LoadResult sim) => JsonNode.Parse(SaveGame.Save(sim.System, sim.Clock, sim.Controller, sim.BodyController))!.AsObject();

    /// <summary>Starts event sets in a running world, with their dates counted from now. Returns those that could be:
    /// none can while an n-body encounter is under way.</summary>
    private static List<string> Join(SaveGame.LoadResult sim, IEnumerable<string> due, ContentDatabase content, WorldDefinition definition)
    {
        var joined = new List<string>();
        foreach (string id in due)
        {
            if (sim.BodyController.NBodyWindows.Count > 0) break;
            if (content.Find("events", id) is not { } entry) continue;   // waits for its mod to come back
            try
            {
                var set = content.Get<WorldEventSet>("events", id);
                sim.BodyController.AddEvents(set.Build(sim.System, set.StartFor(sim.System[definition.Site().Body], sim.Clock.CurrentSeconds)));
            }
            // This world may lack what the set needs, or be full. The calendar goes on, as if nothing had come of it.
            catch (Exception ex) when (content.Packs.Count > 1) { content.ReportIssue(entry, $"This could not begin: {ex.Message}"); }
            joined.Add(id);
        }
        return joined;
    }

    // ---- the save as text -------------------------------------------------

    private static (JsonObject Root, JsonObject World) Open(string save)
    { var root = JsonNode.Parse(save)!.AsObject(); return (root, JsonNode.Parse((string)root["simulation"]!)!.AsObject()); }
    private static string Close(JsonObject root, JsonObject world) { root["simulation"] = world.ToJsonString(); return root.ToJsonString(); }
    private static JsonArray Array(JsonObject o, string name) => o[name]!.AsArray();
    private static string[] Names(JsonObject root) => Array(root, "crafts").Select(c => (string)c!["vesselName"]!).ToArray();
    private static void Remove(JsonObject o, string list, string key, Func<string, bool> which)
    { var array = Array(o, list); for (int i = array.Count - 1; i >= 0; i--) if (which((string)array[i]![key]!)) array.RemoveAt(i); }
    private static JsonNode Take(JsonObject o, string list, string key, string name)
    { var array = Array(o, list); var item = array.First(x => (string?)x![key] == name)!; array.Remove(item); return item; }
}
