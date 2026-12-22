using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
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

/// <summary>Everything needed to put a craft on the pad of the current universe.</summary>
/// <param name="EventSet">Story events due to play out, or null.</param>
/// <param name="UniverseSeconds">Campaign time at launch.</param>
/// <param name="WorldSave">Newest saved world that still has craft of ours in it, for a launcher that can add to one.</param>
public sealed record LaunchOrder(ContentDatabase Content, WorldDefinition World, CraftLoadout Craft, string VesselName, string? Site, string? EventSet, double UniverseSeconds, string? WorldSave);

public static class Launchers
{
    /// <summary>
    /// Launches into a fresh copy of the world whose clock matches the campaign, so
    /// planets are where the calendar says. Craft left in other flights are not
    /// present; that needs a launcher that can add a craft to <see cref="LaunchOrder.WorldSave"/>.
    /// </summary>
    public static FlightSession FreshWorld(LaunchOrder order)
    {
        // Event sets are authored against the positions at time zero, so those flights start there.
        if (order.EventSet is not null) return new(order.Content, order.World, order.Craft, LaunchKind.Pad, order.VesselName, order.Site, order.EventSet);
        var session = new FlightSession(order.Content, order.World, order.Craft, LaunchKind.Pad, order.VesselName, order.Site);
        CatchUp(session, order.UniverseSeconds);
        // The mission clock starts at construction and has no setter, but the save carries it.
        var save = JsonNode.Parse(session.Save())!.AsObject();
        if (!save.ContainsKey("startTick")) return session;
        save["startTick"] = session.Clock.TickCount;
        return FlightSession.Load(order.Content, save.ToJsonString());
    }

    /// <summary>Warps a parked session forward to a universe time.</summary>
    internal static void CatchUp(FlightSession session, double universeSeconds)
    {
        long target = (long)(universeSeconds / session.Clock.FixedDeltaTime); bool paused = session.Paused; session.Paused = false;
        while (target - session.Clock.TickCount is > 0 and var left)
        {
            session.RequestedWarp = Math.Min(left, 1000000);
            if (session.Tick() == 0) break;
        }
        session.RequestedWarp = 1; session.Paused = paused;
    }
}
