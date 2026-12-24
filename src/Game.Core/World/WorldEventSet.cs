using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>What the newsroom says when an authored event happens.</summary>
/// <param name="StopWarp">Drop to real time first, for things worth watching.</param>
public sealed record WorldHeadline(string Text, bool StopWarp = false);

/// <summary>A set of authored universe events from the <c>events</c> category (docs/EVENT-AUTHORING.md).</summary>
/// <param name="Headlines">By event id, announced when that event happens.</param>
/// <param name="LocalTime">Dates count from the start of a day at the launch site, for things meant to be seen at dusk.</param>
/// <param name="OnTheCalendar">Dates count from the first day of the calendar as long as they are still ahead, for things composed for one evening: the worlds stand where they should, whatever hour the flight began at.</param>
/// <param name="World">The system the set was written for; null for any.</param>
public sealed record WorldEventSet(string Id, string Name, JsonArray Events, string Description = "", string? World = null, Dictionary<string, WorldHeadline>? Headlines = null, bool LocalTime = false, bool OnTheCalendar = false)
{
    /// <summary>The set as an engine scenario. <c>atTime</c> triggers count from <paramref name="startSeconds"/>,
    /// so one set can be used at the start of a new game or years into one.</summary>
    public EventScenario Build(StarSystem system, double startSeconds = 0)
    {
        var events = (JsonArray)Events.DeepClone();
        if (startSeconds != 0)
            foreach (var trigger in Triggers(events)) trigger["seconds"] = (double)trigger["seconds"]! + startSeconds;
        return EventScenario.LoadFromJson(new JsonObject { ["events"] = events }.ToJsonString(), system);
    }

    private static IEnumerable<JsonObject> Triggers(JsonArray events) => events.OfType<JsonObject>().SelectMany(e => (e["triggers"] as JsonArray ?? []).Append(e["trigger"]))
        .OfType<JsonObject>().Where(t => (string?)t["type"] == "atTime");

    /// <summary>When dates begin if the set is added at <paramref name="nowSeconds"/>. A day is counted from
    /// midday to midday as the sun stands, not by the stars; time zero of a new game starts one.</summary>
    public double StartFor(CelestialBody home, double nowSeconds)
    {
        if (OnTheCalendar) return nowSeconds + 600 <= Triggers(Events).Select(t => (double)t["seconds"]!).DefaultIfEmpty(0).Min() ? 0 : nowSeconds;
        if (!LocalTime || home.Rotation is not { } spin || home.Orbit is not { } orbit) return nowSeconds;
        double day = 1 / (1 / spin.SiderealPeriodSeconds - orbit.MeanMotion / (2 * Math.PI));
        double start = Math.Floor(nowSeconds / day) * day, first = Triggers(Events).Select(t => (double)t["seconds"]!).DefaultIfEmpty(0).Min();
        return start + first < nowSeconds + 600 ? start + day : start;   // today, unless it is too late to look up
    }

    /// <summary>Headlines must belong to events of this set.</summary>
    public void Validate()
    {
        var ids = Events.OfType<JsonObject>().Select(e => (string?)e["id"]).ToHashSet();
        if (Headlines?.Keys.FirstOrDefault(k => !ids.Contains(k)) is { } stray) throw new InvalidDataException($"Event set '{Id}' has a headline for unknown event '{stray}'.");
    }
}
