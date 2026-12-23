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
/// This is done for one change only: dune fields that had straight edges and are now drawn with <see cref="DuneShape.Ragged"/> ones.
/// Ground that differs in anything but its dunes, because something came down there or a pad was put up, is left as the save has it.
/// </remarks>
internal static class NewGround
{
    /// <summary>Whoever flies lower than this has chosen where to land, metres. The ground waits until they stand on it.</summary>
    internal const double Low = 5000;

    /// <summary>The simulation with today's ground, or null if it has it already.</summary>
    internal static string? Of(WorldDefinition world, SaveGame.LoadResult loaded, string simulation)
    {
        StarSystem? today = null; double time = loaded.Clock.CurrentSeconds; var changed = new Dictionary<string, DuneShape>(StringComparer.Ordinal);
        foreach (var body in loaded.System.Bodies)
        {
            if (body.Terrain?.Shape is not { Dunes.Ragged: 0 } shape || body.Remade) continue;
            if ((today ??= world.Build()).Bodies.FirstOrDefault(b => b.Name == body.Name)?.Terrain is not { Shape.Dunes: { Ragged: > 0 } drawn } fresh) continue;
            if (Text(body.Terrain.Value with { Shape = shape with { Dunes = drawn } }) != Text(fresh)) continue;
            if (!loaded.Controller.Vessels.Any(v => v.Mode == VesselMode.Physics && v.Parent == body && Height(v, time) < Low)) changed[body.Name] = drawn;
        }
        if (changed.Count == 0) return null; var root = JsonNode.Parse(simulation)!; Draw(root, changed); return root.ToJsonString();
    }
    private static string Text(in TerrainModel ground) => JsonSerializer.Serialize(ground);
    private static double Height(Vessel v, double time) { Vec3d at = v.ParentRelativeState(time).Position; return at.Length - v.Parent.SurfaceRadiusAt(v.Parent.Rotation?.ToBodyFixed(at, time) ?? at); }
    private static void Draw(JsonNode? node, Dictionary<string, DuneShape> changed)
    {
        if (node is JsonArray list) { foreach (var item in list) Draw(item, changed); return; }
        if (node is not JsonObject body) return;
        if (body["Terrain"]?["Shape"] is JsonObject shape && (string?)body["Name"] is { } name && changed.TryGetValue(name, out var dunes)) shape["Dunes"] = JsonSerializer.SerializeToNode(dunes);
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
        double time = Clock.CurrentSeconds; bool Changed(CelestialBody body) => body.Terrain?.Shape?.Dunes != before[body.Name].Terrain?.Shape?.Dunes;
        foreach (var body in System.Bodies) if (Changed(body)) Controller.ReseatLandedVessels(body);
        var piles = _crafts.Where(c => c.Vessel.RestsOn.Count > 0 && Changed(c.Vessel.Parent)).Select(c => new Pile(c, c.Vessel.RestsOn, PoseOn(c.Vessel, c.Vessel.RestsOn[0]), Leaning(c.Vessel))).ToList();
        foreach (var craft in _crafts.Where(c => c.Vessel.Mode == VesselMode.Landed && c.Vessel.RestsOn.Count == 0).ToArray())
        {
            var v = craft.Vessel; var body = v.Parent; var was = before[body.Name]; if (!Changed(body)) continue;
            Vec3d spot = v.LandedBodyFixedPosition.Normalized(); if (StartSpots.IsWater(was, spot) != StartSpots.IsWater(body, spot)) return false;
            if (craft.Afloat) continue;
            // Turned with the ground, it rests on the same feet as before. What is left to rock into place does so here.
            Vec3d old = Ground.NormalAt(was, spot), now = Ground.NormalAt(body, spot); if ((old - now).Length < 1e-9 && was.SurfaceRadiusAt(spot) == body.SurfaceRadiusAt(spot)) continue;
            Vec3d Turned(in Vec3d v) => body.Rotation?.ToParentRelative(v, time) ?? v;
            double Upright(in Vec3d ground) => Math.Acos(Math.Clamp(Vec3d.Dot(v.ParentRelativeAttitude(time).Orientation.Rotate(Vec3d.UnitY), Turned(ground)), -1, 1));
            double leaned = Upright(old), most = MayLean(Leaning(v)); int broken = craft.Loadout.Status.Count(p => p.Broken);
            Controller.SetAttitude(v, (QuatD.FromToRotation(Turned(old), Turned(now)) * v.ParentRelativeAttitude(time).Orientation).Normalized(), Vec3d.Zero);
            craft.Settled = false; craft.SettleTicks = 0; craft.Topple = Vec3d.Zero; _placing = true; while (!craft.Settled) Settle(craft, TickSeconds); _placing = false; craft.SettleTicks = 0;
            if (!craft.IsDebris && (Math.Abs(Upright(now) - leaned) > .2 || Leaning(v) > most || craft.Loadout.Status.Count(p => p.Broken) > broken)) return false;
        }
        return PutBack(piles);
    }

    /// <summary>A craft that lay on others: how it lay on the first of them, and how far it leaned.</summary>
    private sealed record Pile(FlightCraft Craft, IReadOnlyList<Vessel> On, (Vec3d Position, QuatD Orientation) Pose, double Leaned);

    /// <summary>What lay on something that was turned with the ground is turned with it. From the ground up.</summary>
    private bool PutBack(List<Pile> piles)
    {
        while (piles.Count > 0)
        {
            var pile = piles.First(p => piles.All(other => !p.On.Contains(other.Craft.Vessel))); piles.Remove(pile); var v = pile.Craft.Vessel; if (v.Mode == VesselMode.Landed) continue;
            // Across several hulls that no longer lie as they did there is no right place. A wreck falls into one, anybody else keeps the old ground.
            if (pile.On.Count > 1) { if (!pile.Craft.IsDebris) return false; continue; }
            double time = Clock.CurrentSeconds, speed = v.TouchdownSpeed; var on = pile.On[0]; QuatD turn = on.ParentRelativeAttitude(time).Orientation, own = (turn * pile.Pose.Orientation).Normalized();
            Vec3d place = on.ParentRelativeState(time).Position + turn.Rotate(pile.Pose.Position - on.CenterOfMass) + own.Rotate(v.CenterOfMass);
            Controller.SetAttitude(v, own, Vec3d.Zero); Controller.MoveApart(v, null, place - v.PhysicsPosition); Controller.SettleOn(v, pile.On, speed);
            if (!pile.Craft.IsDebris && Leaning(v) > MayLean(pile.Leaned)) return false;
        }
        return true;
    }
    /// <summary>Where the hull of one craft is in the axes of another.</summary>
    private (Vec3d Position, QuatD Orientation) PoseOn(Vessel v, Vessel on)
    {
        double time = Clock.CurrentSeconds; QuatD own = v.ParentRelativeAttitude(time).Orientation, back = on.ParentRelativeAttitude(time).Orientation.Conjugate();
        return (back.Rotate(v.ParentRelativeState(time).Position - own.Rotate(v.CenterOfMass) - on.ParentRelativeState(time).Position) + on.CenterOfMass, (back * own).Normalized());
    }
    private double Leaning(Vessel v)
    {
        double time = Clock.CurrentSeconds; return Math.Acos(Math.Clamp(Vec3d.Dot(v.ParentRelativeAttitude(time).Orientation.Rotate(Vec3d.UnitY), v.ParentRelativeState(time).Position.Normalized()), -1, 1));
    }
    private static double MayLean(double before) => Math.Max(before + .02, .35);
}
