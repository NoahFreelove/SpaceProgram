using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Core.World;

namespace Game.Core.Flight;

/// <summary>
/// A save carries the ground of every world with it. When the game has drawn the dunes of a world anew, a save from before
/// gets the new ones too, and whatever stands there is set down on them.
/// </summary>
/// <remarks>
/// This is done for one change only: dune fields that had straight edges and now have the ones of <see cref="DuneShape.Ragged"/>.
/// Ground that differs in anything else, because something came down there or a pad was put up, is left as the save has it.
/// </remarks>
internal static class NewGround
{
    /// <summary>Whoever flies lower than this has chosen where to land, metres. The ground waits until they stand on it.</summary>
    internal const double Low = 5000;

    /// <summary>The simulation with today's ground, or null if it has it already.</summary>
    internal static string? Of(WorldDefinition world, SaveGame.LoadResult loaded, string simulation)
    {
        StarSystem? today = null; double time = loaded.Clock.CurrentSeconds; var changed = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var body in loaded.System.Bodies)
        {
            if (body.Terrain?.Shape is not { Dunes: { Ragged: 0 } dunes } shape || body.Remade) continue;
            if ((today ??= world.Build()).Bodies.FirstOrDefault(b => b.Name == body.Name)?.Terrain is not { Shape.Dunes: { Ragged: > 0 } drawn } fresh) continue;
            if (Text(body.Terrain.Value with { Shape = shape with { Dunes = dunes with { Ragged = drawn.Ragged } } }) != Text(fresh)) continue;
            if (!loaded.Controller.Vessels.Any(v => v.Mode == VesselMode.Physics && v.Parent == body && Height(v, time) < Low)) changed[body.Name] = drawn.Ragged;
        }
        if (changed.Count == 0) return null; var root = JsonNode.Parse(simulation)!; Draw(root, changed); return root.ToJsonString();
    }
    private static string Text(in TerrainModel ground) => JsonSerializer.Serialize(ground);
    private static double Height(Vessel v, double time) { Vec3d at = v.ParentRelativeState(time).Position; return at.Length - v.Parent.SurfaceRadiusAt(v.Parent.Rotation?.ToBodyFixed(at, time) ?? at); }
    private static void Draw(JsonNode? node, Dictionary<string, double> changed)
    {
        if (node is JsonArray list) { foreach (var item in list) Draw(item, changed); return; }
        if (node is not JsonObject body) return;
        if (body["Terrain"]?["Shape"]?["Dunes"] is JsonObject dunes && (string?)body["Name"] is { } name && changed.TryGetValue(name, out double ragged)) dunes["Ragged"] = ragged;
        foreach (var (_, inner) in body) if (inner is JsonObject or JsonArray) Draw(inner, changed);
    }
}

public sealed partial class FlightSession
{
    /// <summary>While craft are being set down on new ground nobody is told what happens to them.</summary>
    private bool _placing;
    /// <summary>Whether everything stood on the new ground as it had stood on the old.</summary>
    private bool _allStand = true;

    /// <summary>Sets down on the ground as it is now whatever stood on the ground as it was.</summary>
    private bool StandOnNewGround(StarSystem before)
    {
        double time = Clock.CurrentSeconds; foreach (var body in System.Bodies) if (body.Terrain?.Shape?.Dunes?.Ragged != before[body.Name].Terrain?.Shape?.Dunes?.Ragged) Controller.ReseatLandedVessels(body);
        foreach (var craft in _crafts.Where(c => c.Vessel.Mode == VesselMode.Landed))
        {
            var v = craft.Vessel; var body = v.Parent; var was = before[body.Name]; if (body.Terrain?.Shape?.Dunes?.Ragged == was.Terrain?.Shape?.Dunes?.Ragged) continue;
            Vec3d spot = v.LandedBodyFixedPosition.Normalized(); if (StartSpots.IsWater(was, spot) != StartSpots.IsWater(body, spot)) return false;
            if (craft.Afloat) continue;
            // Turned with the ground, it rests on the same feet as before. What is left to rock into place does so here.
            Vec3d old = Ground.NormalAt(was, spot), now = Ground.NormalAt(body, spot); if ((old - now).Length < 1e-9 && was.SurfaceRadiusAt(spot) == body.SurfaceRadiusAt(spot)) continue;
            Vec3d Turned(in Vec3d v) => body.Rotation?.ToParentRelative(v, time) ?? v;
            double Upright(in Vec3d ground) => Math.Acos(Math.Clamp(Vec3d.Dot(v.ParentRelativeAttitude(time).Orientation.Rotate(Vec3d.UnitY), Turned(ground)), -1, 1));
            Vec3d up = v.ParentRelativeState(time).Position.Normalized(); double Lean() => Math.Acos(Math.Clamp(Vec3d.Dot(v.ParentRelativeAttitude(time).Orientation.Rotate(Vec3d.UnitY), up), -1, 1));
            double leaned = Upright(old), most = Math.Max(Lean() + .02, .35); int broken = craft.Loadout.Status.Count(p => p.Broken);
            Controller.SetAttitude(v, (QuatD.FromToRotation(Turned(old), Turned(now)) * v.ParentRelativeAttitude(time).Orientation).Normalized(), Vec3d.Zero);
            craft.Settled = false; craft.SettleTicks = 0; craft.Topple = Vec3d.Zero; _placing = true; while (!craft.Settled) Settle(craft, TickSeconds); _placing = false; craft.SettleTicks = 0;
            if (!craft.IsDebris && (Math.Abs(Upright(now) - leaned) > .2 || Lean() > most || craft.Loadout.Status.Count(p => p.Broken) > broken)) return false;
        }
        return true;
    }
}
