using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Engine.Core;
using Game.Core.Content;
using Game.Craft;

namespace Game.Core.Vehicles;

/// <summary>One installed part with its resolved definition and craft-local pose.</summary>
public sealed record InstalledPart(string Id, PartDefinition Definition, PartPose Pose);

/// <summary>A compiled design plus its live resource/staging state.</summary>
public sealed class CraftLoadout
{
    public CraftAssembly Assembly { get; }
    public CraftState State { get; set; }
    public IReadOnlyList<InstalledPart> Parts { get; }
    private readonly Dictionary<string, InstalledPart> _byId;

    public CraftLoadout(CraftBlueprint blueprint, CraftState? state = null)
    {
        Assembly = CraftAssembly.Compile(blueprint);
        State = state ?? Assembly.CreateInitialState();
        Assembly.ValidateState(State);
        var definitions = Assembly.Blueprint.Definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        Parts = Assembly.Blueprint.Parts.Select((p, i) => new InstalledPart(p.Id, definitions[p.DefinitionId], Assembly.Poses[i])).ToArray();
        _byId = Parts.ToDictionary(p => p.Id, StringComparer.Ordinal);
    }

    public InstalledPart this[string instanceId] => _byId[instanceId];
    public double DryMassKg => Parts.Sum(p => p.Definition.DryMassKg);
    public double FuelCapacityKg => Parts.Sum(p => p.Definition.FuelKg);
    public double FuelKg => State.Tanks.Sum(t => t.MassKg);
    public double HeightMeters => Parts.Max(p => p.Pose.Position.Y + PartDimensions.Height(p.Definition));
    public double RadiusMeters => Parts.Max(p => Math.Max(PartRules.Diameter(p.Definition.Top), PartRules.Diameter(p.Definition.Bottom)) / 2
        + Math.Sqrt(p.Pose.Position.X * p.Pose.Position.X + p.Pose.Position.Z * p.Pose.Position.Z));
    public double DragArea
    {
        get
        {
            double radius = Parts.Max(p => Math.Max(PartRules.Diameter(p.Definition.Top), PartRules.Diameter(p.Definition.Bottom))) / 2;
            return Math.PI * radius * radius * (1 + Assembly.Blueprint.Parts.Count(p => p.Attachment?.ParentSocket >= AttachmentSocket.Radial0));
        }
    }
    public bool HasNextStage => State.NextStage < Assembly.Blueprint.Stages.Count;
    public bool HasLandingGear => Parts.Any(p => p.Definition.Kind == PartKind.LandingGear);

    /// <summary>Engines whose group is armed right now.</summary>
    public IEnumerable<InstalledPart> ActiveEngines => ArmedFeeds.Select(f => this[f.EngineInstanceId]);
    private IEnumerable<EngineFeedDefinition> ArmedFeeds =>
        Assembly.Blueprint.EngineGroups.Where((_, i) => State.Engines[i].Armed).SelectMany(g => g.Feeds);
    /// <summary>Tanks feeding an armed engine.</summary>
    public IReadOnlySet<string> ActiveTankIds => ArmedFeeds.SelectMany(f => f.TankInstanceIds).ToHashSet(StringComparer.Ordinal);
    public double ActiveFuelKg { get { var ids = ActiveTankIds; return State.Tanks.Where(t => ids.Contains(t.InstanceId)).Sum(t => t.MassKg); } }
    public double ActiveFuelCapacityKg => ActiveTankIds.Sum(id => this[id].Definition.FuelKg);
    public double NominalExhaustVelocity => (ActiveEngines.FirstOrDefault() ?? Parts.FirstOrDefault(p => p.Definition.Kind == PartKind.Engine))?.Definition.ExhaustVelocity ?? 3000;

    /// <summary>Hull corners and, when deployed, gear feet: the engine's ground-contact footprint.</summary>
    public Vec3d[] ContactPoints(bool gearDeployed)
    {
        var points = new List<Vec3d>();
        foreach (var part in Parts)
        {
            double d = Math.Max(PartRules.Diameter(part.Definition.Top), PartRules.Diameter(part.Definition.Bottom));
            foreach (double y in new[] { 0.0, PartDimensions.Height(part.Definition) })
                foreach (double x in new[] { -d / 2, d / 2 })
                    foreach (double z in new[] { -d / 2, d / 2 })
                        points.Add(part.Pose.Position + part.Pose.Orientation.Rotate(new Vec3d(x, y, z)));
            if (part.Definition.Kind == PartKind.LandingGear && gearDeployed)
                foreach (var radial in new[] { Vec3d.UnitX, -Vec3d.UnitX, Vec3d.UnitZ, -Vec3d.UnitZ })
                    points.Add(part.Pose.Position + part.Pose.Orientation.Rotate(radial * (.82 * d) - Vec3d.UnitY * (1.4 * d)));
        }
        return points.ToArray();
    }

    public MassProperties MassAt(double massKg) => Assembly.ComputeMass(State) with { MassKg = massKg };
    public string SaveBlueprint() => JsonSerializer.Serialize(Assembly.Blueprint, GameJson.Indented);
    public static CraftLoadout LoadBlueprint(string json) =>
        new(JsonSerializer.Deserialize<CraftBlueprint>(json, GameJson.Options) ?? throw new InvalidDataException("Empty blueprint."));

    /// <summary>Top-to-bottom single stack: each engine burns the tanks above it, every
    /// decoupler becomes a stage, lowest first.</summary>
    public static CraftLoadout FromStack(IReadOnlyList<PartDefinition> parts)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        string[] ids = parts.Select(p => { int n = counts[p.Id] = counts.GetValueOrDefault(p.Id) + 1; return $"{p.Id}#{n}"; }).ToArray();
        var nodes = parts.Select((p, i) => new PartInstanceDefinition(ids[i], p.Id,
            i == 0 ? null : new PartAttachment(ids[i - 1], AttachmentSocket.Bottom, AttachmentSocket.Top))).ToArray();
        var groups = new List<EngineGroupDefinition>(); var tanks = new List<string>(); var cuts = new List<(string Separator, int UpperGroup)>();
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Kind == PartKind.Tank) tanks.Insert(0, ids[i]);
            if (parts[i].Kind == PartKind.Engine) { groups.Add(new("engine:" + ids[i], [new(ids[i], tanks.ToArray())])); tanks.Clear(); }
            if (parts[i].Kind == PartKind.Decoupler) cuts.Add((ids[i], groups.Count - 1));
        }
        cuts.Reverse();
        var stages = cuts.Select((c, i) => new StageDefinition("stage-" + (i + 1), [c.Separator], c.UpperGroup >= 0 ? [groups[c.UpperGroup].Id] : [])).ToArray();
        return new(new CraftBlueprint(2, parts.Distinct().ToArray(), nodes, groups, stages));
    }
}
