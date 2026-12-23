using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Scripts;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

public sealed partial class FlightSession
{
    /// <summary>Version 3 added the flight history; version 2 differs in nothing else and is still read.</summary>
    private const int SaveVersion = 3, OldestReadable = 2;
    private sealed record CraftSnapshot(string VesselName, CraftBlueprint Blueprint, CraftState State, PartStatus[] Status, bool IsDebris, HullCondition Condition, bool GearDeployed,
        bool HasControl, bool Clamped, bool Afloat, bool Settled, int SettleTicks, Vec3d Topple, bool WasInAir, bool ReachedOrbit, bool HotWarned, bool StressWarned, bool Ignited,
        Vec3d SunDirection, double Sunlight, PlannedManeuver[] Plan, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SunSeen[]? MoreSuns = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FlightCraft.Contact? Touch = null);
    private sealed record Snapshot(int Version, string WorldId, string? EventSetId, string Simulation, CraftSnapshot[] Crafts, string Active,
        long StartTick, long RequestedWarp, bool Paused, double Throttle, SasMode Sas, SpeedFrame Frame, bool Rcs, bool Lights,
        PlannedManeuver[] Plan, string? Target, QuatD? Hold, bool Connected, double AntennaWatts, FlightHistory.Snapshot? History = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Company[]? Company = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StoreTransfer? Transfer = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Port = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TargetPort = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? WarpTarget = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FlightStart? Start = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double[]? Course = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ComputerSave? Computer = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Blast[]? Blasts = null);

    /// <summary>Exact snapshot: loading and saving again produces the same text.</summary>
    public string Save() => JsonSerializer.Serialize(new Snapshot(SaveVersion, World.Id, EventSetId, SaveGame.Save(System, Clock, Controller, Bodies),
        _crafts.Select(c => new CraftSnapshot(c.VesselName, c.Loadout.Assembly.Blueprint, c.Loadout.State, c.Loadout.Status, c.IsDebris, c.Condition, c.GearDeployed,
            c.HasControl, c.Clamped, c.Afloat, c.Settled, c.SettleTicks, c.Topple, c.WasInAir, c.ReachedOrbit, c.HotWarned, c.StressWarned, c.Ignited, c.SunDirection, c.Sunlight, c.StoredPlan.ToArray(), c.MoreSuns.Length > 0 ? c.MoreSuns : null, c.Touch)).ToArray(),
        Active.VesselName, StartTick, RequestedWarp, Paused, Controls.Throttle, Controls.Sas, Controls.Frame, Controls.Rcs, Controls.Lights, Plan.Nodes.ToArray(), Target,
        _hold, _connected, _antennaWatts, History.Save(), _company.Count > 0 ? _company.ToArray() : null, Transfer, _port, _targetPort, RequestedWarp == _autoWarp ? WarpTarget : null, Start,
        Controls.Sas == SasMode.Course ? [Controls.CoursePitch, Controls.CourseHeading] : null, _computer?.Save(), _blasts.Count > 0 ? _blasts.ToArray() : null), GameJson.Options);

    public static FlightSession Load(ContentDatabase content, string json)
    {
        // Read the version on its own first: an older shape would otherwise fail with a message about some missing field.
        int version;
        try { using var document = JsonDocument.Parse(json); version = document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("version", out var v) && v.TryGetInt32(out int n) ? n : 0; }
        catch (JsonException ex) { throw new InvalidDataException("This is not a flight save.", ex); }
        if (version is < OldestReadable or > SaveVersion) throw new InvalidDataException(version is > 0 and < OldestReadable ? $"This flight was saved by an older version of the game (format {version}; this version reads {SaveVersion}) and cannot be continued."
            : version > SaveVersion ? "This flight was saved by a newer version of the game." : "This is not a flight save.");
        var s = JsonSerializer.Deserialize<Snapshot>(json, GameJson.Options) ?? throw new InvalidDataException("Empty save.");
        if (s.Crafts is not { Length: > 0 }) throw new InvalidDataException("The save has no craft in it.");
        var world = content.Get<WorldDefinition>("systems", s.WorldId); var loaded = SaveGame.Load(s.Simulation);
        if (NewGround.Of(world, loaded, s.Simulation) is { } drawn)
        {
            var moved = new FlightSession(content, world, SaveGame.Load(drawn), s, loaded.System); if (moved._allStand) return moved;
            // Somebody would have fallen over or into the sea. They keep the ground they stand on; what was tried is forgotten.
            s = JsonSerializer.Deserialize<Snapshot>(json, GameJson.Options)!;
        }
        return new(content, world, loaded, s);
    }

    /// <param name="before">The system with its old ground, if the craft have to be set down on new ground.</param>
    private FlightSession(ContentDatabase content, WorldDefinition world, SaveGame.LoadResult loaded, Snapshot s, StarSystem? before = null)
    {
        Content = content; World = WithPad(world, s.Start); Start = s.Start; EventSetId = s.EventSetId;
        System = loaded.System; Clock = loaded.Clock; Controller = loaded.Controller; Bodies = loaded.BodyController; Bodies.GivesUpHopelessWindows = true;
        History = FlightHistory.Load(s.History);
        foreach (var c in s.Crafts)
        {
            var vessel = Controller.Vessels.SingleOrDefault(v => v.Name == c.VesselName) ?? throw new InvalidDataException($"Save has no vessel '{c.VesselName}'.");
            var craft = new FlightCraft(c.VesselName, new(c.Blueprint, c.State, c.Status), c.IsDebris)
            {
                Vessel = vessel, Condition = c.Condition, GearDeployed = c.GearDeployed, HasControl = c.HasControl, Clamped = c.Clamped, Afloat = c.Afloat, Settled = c.Settled,
                SettleTicks = c.SettleTicks, Topple = c.Topple, WasInAir = c.WasInAir, ReachedOrbit = c.ReachedOrbit, HotWarned = c.HotWarned, StressWarned = c.StressWarned, Ignited = c.Ignited,
                SunDirection = c.SunDirection, Sunlight = c.Sunlight, MoreSuns = c.MoreSuns ?? [], Touch = c.Touch, StoredPlan = c.Plan ?? [],
            };
            if (Math.Abs(vessel.MassKg - craft.Loadout.MassKg) > 1e-9 * (craft.Loadout.DryMassKg + craft.Loadout.FuelCapacityKg))
                throw new InvalidDataException($"Fuel and vessel mass disagree for '{c.VesselName}'.");
            // Before anything floated, a craft stood on the water as on a floor.
            if (craft.Afloat && vessel.Mode == VesselMode.Landed && vessel.RestsOn.Count == 0 && !IsHeldByWater(vessel)) { craft.Settled = false; craft.SettleTicks = 0; }
            _crafts.Add(craft);
        }
        Active = _crafts.SingleOrDefault(c => c.VesselName == s.Active) ?? throw new InvalidDataException("Save has no active craft.");
        if (before is not null) _allStand = StandOnNewGround(before);
        StartTick = s.StartTick; RequestedWarp = _autoWarp = s.RequestedWarp; WarpTarget = s.WarpTarget; Paused = s.Paused;
        Controls.Throttle = s.Throttle; Controls.Sas = s.Sas; Controls.Frame = s.Frame; Controls.Rcs = s.Rcs; Controls.Lights = s.Lights; Controls.Gear = Active.GearDeployed;
        if (s.Course is [var pitch, var heading]) (Controls.CoursePitch, Controls.CourseHeading) = (pitch, heading);
        Plan.Set(s.Plan ?? []); Target = s.Target; _hold = s.Hold; _connected = s.Connected; _antennaWatts = s.AntennaWatts;
        _company.AddRange((s.Company ?? []).Where(c => c?.A is not null && c.B is not null)); Transfer = s.Transfer; _port = s.Port; _targetPort = s.TargetPort;
        if (Transfer is { } pump && (pump.From == pump.To || Math.Min(pump.From, pump.To) < 0 || Math.Max(pump.From, pump.To) >= Active.Loadout.Assembly.Sections.Count)) Transfer = null;
        _blasts.AddRange((s.Blasts ?? []).Where(b => b?.Felt is not null && System.Bodies.Any(x => x.Name == b.Body)));
        ListenForWorldEvents(); Controller.Touchdown += OnTouchdown; NoteOverlaps(); UpdateTelemetry(true); if (s.Computer is { } computer) _computer = new(this, computer);
    }
}
