using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

public sealed partial class FlightSession
{
    private const int SaveVersion = 1;
    private sealed record CraftSnapshot(string VesselName, CraftBlueprint Blueprint, CraftState State, bool IsDebris, HullCondition Condition, bool GearDeployed);
    private sealed record Snapshot(int Version, string WorldId, string? EventSetId, string Simulation, CraftSnapshot[] Crafts, string Active,
        long StartTick, long RequestedWarp, bool Paused, double Throttle, SasMode Sas, SpeedFrame Frame, bool Rcs, bool Lights,
        PlannedManeuver[] Plan, string? Target);

    /// <summary>Exact snapshot: loading and saving again produces the same text.</summary>
    public string Save() => JsonSerializer.Serialize(new Snapshot(SaveVersion, World.Id, EventSetId, SaveGame.Save(System, Clock, Controller, Bodies),
        _crafts.Select(c => new CraftSnapshot(c.VesselName, c.Loadout.Assembly.Blueprint, c.Loadout.State, c.IsDebris, c.Condition, c.GearDeployed)).ToArray(),
        Active.VesselName, StartTick, RequestedWarp, Paused, Controls.Throttle, Controls.Sas, Controls.Frame, Controls.Rcs, Controls.Lights, Plan.Nodes.ToArray(), Target), GameJson.Options);

    public static FlightSession Load(ContentDatabase content, string json)
    {
        var s = JsonSerializer.Deserialize<Snapshot>(json, GameJson.Options) ?? throw new InvalidDataException("Empty save.");
        if (s.Version != SaveVersion || s.Crafts is not { Length: > 0 }) throw new InvalidDataException("Unsupported save version.");
        return new(content, content.Get<WorldDefinition>("systems", s.WorldId), SaveGame.Load(s.Simulation), s);
    }

    private FlightSession(ContentDatabase content, WorldDefinition world, SaveGame.LoadResult loaded, Snapshot s)
    {
        Content = content; World = world; EventSetId = s.EventSetId;
        System = loaded.System; Clock = loaded.Clock; Controller = loaded.Controller; Bodies = loaded.BodyController;
        foreach (var c in s.Crafts)
        {
            var craft = new FlightCraft(c.VesselName, new(c.Blueprint, c.State), c.IsDebris) { Condition = c.Condition, GearDeployed = c.GearDeployed };
            var vessel = Controller.Vessels.SingleOrDefault(v => v.Name == c.VesselName) ?? throw new InvalidDataException($"Save has no vessel '{c.VesselName}'.");
            if (Math.Abs(vessel.MassKg - craft.Loadout.Assembly.ComputeMass(c.State).MassKg) > 1e-9 * (craft.Loadout.DryMassKg + craft.Loadout.FuelCapacityKg))
                throw new InvalidDataException($"Fuel and vessel mass disagree for '{c.VesselName}'.");
            _crafts.Add(craft);
        }
        Active = _crafts.SingleOrDefault(c => c.VesselName == s.Active) ?? throw new InvalidDataException("Save has no active craft.");
        StartTick = s.StartTick; RequestedWarp = s.RequestedWarp; Paused = s.Paused;
        Controls.Throttle = s.Throttle; Controls.Sas = s.Sas; Controls.Frame = s.Frame; Controls.Rcs = s.Rcs; Controls.Lights = s.Lights; Controls.Gear = Active.GearDeployed;
        Plan.Set(s.Plan ?? []); Target = s.Target;
        _wasBurning = Vessel.CommandedThrustNewtons > 0;
        Attach(); UpdateTelemetry(true);
    }
}
