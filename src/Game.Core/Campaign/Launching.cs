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
    internal static string Keep(string save, ICollection<string> vessels)
    {
        var (root, world) = Open(save);
        Remove(root, "crafts", "vesselName", n => !vessels.Contains(n)); Remove(world, "Vessels", "Name", n => !vessels.Contains(n));
        return Close(root, world);
    }

    /// <summary>Puts a craft from its own untouched world onto the pad of this one.</summary>
    /// <param name="world">Null for the first launch of a career: the pad's own world becomes the universe.</param>
    /// <param name="due">Event sets to start now. Those that could be started are returned in <paramref name="started"/>.</param>
    internal static FlightSession Launch(FlightSession pad, string? world, double elapsed, IEnumerable<string> due, out IReadOnlyList<string> started)
    {
        string own = pad.Save(), name = pad.Active.VesselName; var content = pad.Content;
        var (root, padWorld) = Open(own); var (before, universe) = Open(Keep(world ?? own, world is null ? [] : Names(world).Except([name]).ToArray()));
        universe = Advance(universe, elapsed, due, content, pad.World, out started, out long tick);
        // It arrives exactly as its own world had it: the same place on its path, at a later date.
        var craft = Take(padWorld, "Vessels", "Name", name); var orbit = craft["Orbit"]!; orbit["Epoch"] = (double)orbit["Epoch"]! + (tick - pad.Clock.TickCount) * FlightSession.TickSeconds;
        Array(universe, "Vessels").Add(craft); var crafts = Array(before, "crafts"); crafts.Add(Take(root, "crafts", "vesselName", name));
        before.Remove("crafts"); root["crafts"] = crafts; root["startTick"] = tick;
        return FlightSession.Load(content, Close(root, universe));
    }

    /// <summary>Opens this world with another of its craft at the controls.</summary>
    internal static FlightSession Resume(ContentDatabase content, WorldDefinition definition, string world, string name, double elapsed, double flownSeconds)
    {
        var (root, universe) = Open(world); universe = Advance(universe, elapsed, [], content, definition, out _, out long tick);
        var craft = Array(root, "crafts").First(c => (string?)c!["vesselName"] == name)!;
        root["active"] = name; root["plan"] = craft["plan"]?.DeepClone() ?? new JsonArray(); root["target"] = null; root["throttle"] = 0; root["requestedWarp"] = 1; root["paused"] = false;
        root["startTick"] = Math.Max(0, tick - (long)(flownSeconds / FlightSession.TickSeconds));
        if (root.ContainsKey("hold")) root["hold"] = null;
        return FlightSession.Load(content, Close(root, universe));
    }

    private static JsonObject Advance(JsonObject world, double seconds, IEnumerable<string> due, ContentDatabase content, WorldDefinition definition, out IReadOnlyList<string> started, out long tick)
    {
        var sim = SaveGame.Load(world.ToJsonString());
        long target = sim.Clock.TickCount + (long)Math.Round(seconds / sim.Clock.FixedDeltaTime);
        for (int n = 0; n < Patience && sim.Clock.TickCount < target; n++) if (sim.Controller.Advance(Math.Min(target - sim.Clock.TickCount, 1_000_000)) == 0) break;
        var joined = new List<string>(); foreach (string id in due) if (Join(ref sim, content.Get<WorldEventSet>("events", id))) joined.Add(id);
        started = joined; tick = sim.Clock.TickCount;
        return JsonNode.Parse(SaveGame.Save(sim.System, sim.Clock, sim.Controller, sim.BodyController))!.AsObject();
    }

    /// <summary>Starts an event set in a running world, with its dates counted from now. A world holds one
    /// set at a time, so a new one waits until the last has nothing left to do.</summary>
    private static bool Join(ref SaveGame.LoadResult sim, WorldEventSet set)
    {
        if (sim.BodyController.NBodyWindows.Count > 0) return false;
        if (sim.BodyController.Events is { } running)
        {
            if (running.States.Any(s => s.Phase is ScenarioEventPhase.Running or ScenarioEventPhase.Armed)) return false;
            var world = JsonNode.Parse(SaveGame.Save(sim.System, sim.Clock, sim.Controller, sim.BodyController))!.AsObject();
            world["Events"] = null; sim = SaveGame.Load(world.ToJsonString());
        }
        var events = (JsonArray)set.Events.DeepClone(); double now = sim.Clock.CurrentSeconds;
        foreach (var trigger in events.OfType<JsonObject>().SelectMany(e => (e["triggers"] as JsonArray ?? []).Append(e["trigger"])).OfType<JsonObject>())
            if ((string?)trigger["type"] == "atTime") trigger["seconds"] = (double)trigger["seconds"]! + now;
        sim.BodyController.InstallEvents((set with { Events = events }).Build(sim.System));
        return true;
    }

    // ---- the save as text -------------------------------------------------

    private static (JsonObject Root, JsonObject World) Open(string save)
    { var root = JsonNode.Parse(save)!.AsObject(); return (root, JsonNode.Parse((string)root["simulation"]!)!.AsObject()); }
    private static string Close(JsonObject root, JsonObject world) { root["simulation"] = world.ToJsonString(); return root.ToJsonString(); }
    private static JsonArray Array(JsonObject o, string name) => o[name]!.AsArray();
    private static IEnumerable<string> Names(string save) => Array(JsonNode.Parse(save)!.AsObject(), "crafts").Select(c => (string)c!["vesselName"]!);
    private static void Remove(JsonObject o, string list, string key, Func<string, bool> which)
    { var array = Array(o, list); for (int i = array.Count - 1; i >= 0; i--) if (which((string)array[i]![key]!)) array.RemoveAt(i); }
    private static JsonNode Take(JsonObject o, string list, string key, string name)
    { var array = Array(o, list); var item = array.First(x => (string?)x![key] == name)!; array.Remove(item); return item; }
}
