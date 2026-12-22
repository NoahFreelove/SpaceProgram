using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Engine.Core;
namespace Demo.Sandbox;

internal sealed class CraftLoadout
{
    internal CraftAssembly Assembly { get; }
    internal CraftState State { get; set; }
    internal IReadOnlyList<PartInstance> Instances { get; }
    internal IReadOnlyList<PartDefinition> Parts { get; }
    internal double DryMassKg => Parts.Sum(p => p.DryMassKg);
    internal double FuelKg => Parts.Sum(p => p.FuelKg);
    internal double ReservedFuelKg => State.Tanks.Where(t => !ActiveTankIds.Contains(t.InstanceId)).Sum(t => t.MassKg);
    internal double Height => Assembly.Poses.Select((p, i) => p.Position.Y + PartDimensions.Height(Parts[i])).Max();
    internal double DragArea => Math.PI * Math.Pow(Parts.Max(p => Math.Max(PartCatalog.Diameter(p.Top), PartCatalog.Diameter(p.Bottom))) / 2, 2)
        * (1 + Assembly.Blueprint.Parts.Count(p => p.Attachment?.ParentSocket >= AttachmentSocket.Radial0));
    internal int SplitIndex => Parts.ToList().FindLastIndex(p => p.Kind == PartKind.Decoupler);
    internal bool CanSeparate => State.NextStage < Assembly.Blueprint.Stages.Count;
    internal PartDefinition Engine => ActiveEngines.FirstOrDefault() ?? Parts.First(p => p.Kind == PartKind.Engine);
    internal IEnumerable<PartDefinition> ActiveEngines => Assembly.Blueprint.EngineGroups.Where(g => State.Engines.Single(e => e.Id == g.Id).Armed)
        .SelectMany(g => g.Feeds).Select(f => Instances.Single(p => p.Id == f.EngineInstanceId).Definition);
    private HashSet<string> ActiveTankIds => Assembly.Blueprint.EngineGroups.Where(g => State.Engines.Single(e => e.Id == g.Id).Armed).SelectMany(g => g.Feeds).SelectMany(f => f.TankInstanceIds).ToHashSet();
    internal CraftLoadout(PartDefinition[] parts) : this(new LegacyAxial(parts)) { }
    internal CraftLoadout(PartInstance[] parts, bool detached = false) : this(new LegacyAxial(parts, detached)) { }
    private CraftLoadout(LegacyAxial legacy) : this(FromAxial(legacy)) { }
    internal CraftLoadout(CraftBlueprint blueprint, CraftState? state = null)
    {
        Assembly = CraftAssembly.Compile(blueprint); State = state ?? Assembly.CreateInitialState(); Assembly.ValidateState(State);
        var defs = Assembly.Blueprint.Definitions.ToDictionary(d => d.Id);
        Instances = Array.AsReadOnly(Assembly.Blueprint.Parts.Select(p => new PartInstance(p.Id, defs[p.DefinitionId])).ToArray());
        Parts = Array.AsReadOnly(Instances.Select(p => p.Definition).ToArray());
        if (!Parts.Any(p => p.Kind == PartKind.Engine)) throw new InvalidDataException("This sandbox requires an engine on each flown component.");
    }
    private static CraftBlueprint FromAxial(LegacyAxial old)
    {
        var parts = old.Instances.Select((p, i) => new PartInstanceDefinition(p.Id, p.Definition.Id,
            i == 0 ? null : new PartAttachment(old.Instances[i - 1].Id, AttachmentSocket.Bottom, AttachmentSocket.Top))).ToArray();
        var groups = new List<EngineGroupDefinition>(); var stages = new List<StageDefinition>(); var tanks = new List<string>();
        foreach (var p in old.Instances)
        {
            if (p.Definition.Kind == PartKind.Tank) tanks.Insert(0, p.Id);
            if (p.Definition.Kind == PartKind.Engine)
            { groups.Add(new("engine-" + p.Id, [new(p.Id, tanks.ToArray())])); tanks.Clear(); }
        }
        if (old.CanSeparate) stages.Add(new("axial", [old.Instances[old.SplitIndex].Id], [groups[0].Id]));
        return new(2, old.Parts.Distinct().ToArray(), parts, groups, stages);
    }
    internal CraftLoadout WithRadials(PartCatalog catalog, int count, PartSize size, EngineRole role, int tanks)
    {
        if (count == 0) return this;
        if (count is not (2 or 4) || tanks is < 1 or > 4) throw new InvalidDataException("Use two/four boosters and one to four tanks.");
        var b = Assembly.Blueprint; var nodes = b.Parts.ToList(); var defs = b.Definitions.ToDictionary(d => d.Id); var groups = b.EngineGroups.ToList(); var cuts = new List<string>();
        var mount = Instances.Last(p => p.Definition.Kind == PartKind.Tank);
        if (size > mount.Definition.Bottom) throw new InvalidDataException("Side boosters must not be wider than the core mount tank.");
        string engineKey = role switch { EngineRole.Starter => "starter", EngineRole.Vacuum => "vacuum", EngineRole.HeavyLift => "heavy", _ => throw new InvalidDataException("Invalid engine role.") };
        var feeds = new List<EngineFeedDefinition>();
        for (int n = 0; n < count; n++)
        {
            int port = count == 2 ? n * 2 : n;
            string id = $"side-{n}-separator"; cuts.Add(id);
            var separator = catalog[$"radial-{size}"]; defs[separator.Id] = separator;
            nodes.Add(new(id, separator.Id, new(mount.Id, (AttachmentSocket)((int)AttachmentSocket.Radial0 + port), AttachmentSocket.Top)));
            var tankIds = new List<string>(); string parent = id;
            for (int t = 0; t < tanks; t++)
            { id = $"side-{n}-tank-{t}"; var tank = catalog[$"tank-{size}"]; defs[tank.Id] = tank; nodes.Add(new(id, tank.Id, new(parent, AttachmentSocket.Bottom, AttachmentSocket.Top))); tankIds.Insert(0, id); parent = id; }
            id = $"side-{n}-engine"; var engine = catalog[$"{engineKey}-{size}"]; defs[engine.Id] = engine;
            nodes.Add(new(id, engine.Id, new(parent, AttachmentSocket.Bottom, AttachmentSocket.Top))); feeds.Add(new(id, tankIds));
        }
        groups.Add(new("side-engines", feeds));
        return new(new CraftBlueprint(2, defs.Values.ToArray(), nodes, groups, new[] { new StageDefinition("radial", cuts, []) }.Concat(b.Stages).ToArray()));
    }
    internal CraftLoadout WithLandingGear(PartCatalog catalog, bool enabled = true)
    {
        if (!enabled) return this;
        var b = Assembly.Blueprint; var nodes = b.Parts.ToList(); var defs = b.Definitions.ToDictionary(d => d.Id);
        // The command stage's engine retains its support ring after every cut.
        var engine = nodes.First(p => Instances.Single(x => x.Id == p.Id).Definition.Kind == PartKind.Engine);
        if (Parts.Any(p => p.Kind == PartKind.LandingGear)) return this;
        var definition = Instances.Single(p => p.Id == engine.Id).Definition;
        var gear = catalog[$"gear-{definition.Top}"]; defs[gear.Id] = gear;
        string id = engine.Id + "-gear";
        nodes.Add(new(id, gear.Id, engine.Attachment));
        nodes[nodes.FindIndex(p => p.Id == engine.Id)] = engine with { Attachment = new(id, AttachmentSocket.Bottom, AttachmentSocket.Top) };
        return new(new CraftBlueprint(2, defs.Values.ToArray(), nodes, b.EngineGroups, b.Stages));
    }
    internal Vec3d[] ContactPoints(bool deployed)
    {
        var points = new List<Vec3d>();
        for (int i = 0; i < Parts.Count; i++)
        {
            var part = Parts[i]; var pose = Assembly.Poses[i];
            double d = Math.Max(PartCatalog.Diameter(part.Top), PartCatalog.Diameter(part.Bottom));
            // Eight corners per hull: a conservative square cylinder envelope.
            foreach (double y in new[] { 0.0, PartDimensions.Height(part) })
            foreach (double x in new[] { -d / 2, d / 2 })
            foreach (double z in new[] { -d / 2, d / 2 })
                points.Add(pose.Position + pose.Orientation.Rotate(new Vec3d(x, y, z)));
            if (part.Kind == PartKind.LandingGear && deployed)
                foreach (var radial in new[] { Vec3d.UnitX, -Vec3d.UnitX, Vec3d.UnitZ, -Vec3d.UnitZ })
                    points.Add(pose.Position + pose.Orientation.Rotate(radial * (.82 * d) - Vec3d.UnitY * (1.4 * d)));
        }
        return points.ToArray();
    }
    internal double ActiveFuel(double mass) => State.Tanks.Where(t => ActiveTankIds.Contains(t.InstanceId)).Sum(t => t.MassKg);
    internal double[] TankFuel(double mass) => Instances.Select(p => State.Tanks.FirstOrDefault(t => t.InstanceId == p.Id).MassKg).ToArray();
    internal IReadOnlyList<double> BottomOffsets => Assembly.Poses.Select(p => p.Position.Y).ToArray();
    internal MassProperties MassAt(double mass) => Assembly.ComputeMass(State) with { MassKg = mass };
    internal void RestoreLegacyFuel(double mass)
    {
        double remaining = Math.Clamp(mass - DryMassKg, 0, FuelKg);
        var fuel = new Dictionary<string, double>();
        foreach (var p in Instances) { double fill = Math.Min(p.Definition.FuelKg, remaining); fuel[p.Id] = fill; remaining -= fill; }
        State = State with { Tanks = State.Tanks.Select(t => t with { MassKg = fuel[t.InstanceId] }).ToArray() };
    }
    internal (CraftLoadout Upper, CraftLoadout Booster) Split()
    { var plan = Assembly.PlanSeparation(State); if (plan.Components.Count != 2) throw new InvalidOperationException("Use grouped staging for radial boosters."); return (new(plan.Components[0].Blueprint, plan.Components[0].State), new(plan.Components[1].Blueprint, plan.Components[1].State)); }
    internal string SaveBlueprint() => JsonSerializer.Serialize(Assembly.Blueprint);
    internal static CraftLoadout LoadBlueprint(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.GetProperty("Version").GetInt32() == 1) return new(LegacyAxial.LoadBlueprint(json));
        return new(JsonSerializer.Deserialize<CraftBlueprint>(json) ?? throw new InvalidDataException("Empty blueprint."));
    }
}
