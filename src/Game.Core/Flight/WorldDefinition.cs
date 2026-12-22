using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;

namespace Game.Core.Flight;

/// <summary>A place to launch from. Longitude is geographic: east-positive in the direction of spin.</summary>
public sealed record LaunchSite(string Id, string Name, string Body, double Latitude, double Longitude)
{
    /// <summary>Unit direction in the body-fixed frame. (The engine's event JSON uses the
    /// opposite longitude sign; this is the only conversion the game needs.)</summary>
    public Vec3d BodyFixedDirection => Geography.Direction(Latitude, Longitude);
}

public static class Geography
{
    public static Vec3d Direction(double latitudeDegrees, double longitudeDegrees)
    {
        double lat = latitudeDegrees * Math.PI / 180, lon = longitudeDegrees * Math.PI / 180;
        return new(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Sin(lon));
    }
    public static (double Latitude, double Longitude) FromDirection(in Vec3d bodyFixed)
    {
        var d = bodyFixed.Normalized();
        return (Math.Asin(Math.Clamp(d.Y, -1, 1)) * 180 / Math.PI, Math.Atan2(-d.Z, d.X) * 180 / Math.PI);
    }
}

/// <summary>A star system from the <c>systems</c> category: an engine body tree plus launch sites.</summary>
public sealed record WorldDefinition(string Id, string Name, JsonObject Root, LaunchSite[] LaunchSites, string Description = "")
{
    public StarSystem Build() => StarSystem.LoadFromJson(Root.ToJsonString());
    public LaunchSite Site(string? id = null) => id is null ? LaunchSites[0]
        : LaunchSites.FirstOrDefault(s => s.Id == id) ?? throw new InvalidDataException($"Unknown launch site: {id}.");
}

/// <summary>A set of authored universe events from the <c>events</c> category (docs/EVENT-AUTHORING.md).</summary>
public sealed record WorldEventSet(string Id, string Name, JsonArray Events, string Description = "", string? World = null)
{
    public EventScenario Build(StarSystem system) =>
        EventScenario.LoadFromJson(new JsonObject { ["events"] = Events.DeepClone() }.ToJsonString(), system);
}
