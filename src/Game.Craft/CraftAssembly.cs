using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;

namespace Game.Craft;

/// <summary>Validated attachment tree, resource planner and pure separation planner.</summary>
public sealed class CraftAssembly
{
    /// <summary>Defensively copied design in stable tree order.</summary>
    public CraftBlueprint Blueprint { get; }
    /// <summary>Cached local-meter part placement, matching blueprint part order.</summary>
    public IReadOnlyList<PartPose> Poses { get; }
    private readonly Dictionary<string, PartDefinition> _definitions;
    private readonly Dictionary<string, PartInstanceDefinition> _parts;
    private readonly Dictionary<string, PartPose> _poses;
    private static IReadOnlyList<T> Frozen<T>(IEnumerable<T> items) => Array.AsReadOnly(items.ToArray());
    private static void Need([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
    private PartDefinition Definition(string id) => _definitions[_parts[id].DefinitionId];
    /// <summary>Validates and copies a bounded tree, rejecting ambiguous connections or fuel supplies.</summary>
    public static CraftAssembly Compile(CraftBlueprint blueprint) => new(blueprint);
    private CraftAssembly(CraftBlueprint b)
    {
        Need(b is not null && b.Version == 2 && b.Definitions is not null && b.Parts is not null && b.EngineGroups is not null && b.Stages is not null, "Expected blueprint v2.");
        Need(b!.Parts.Count is >= 1 and <= 64 && b.Definitions.Count is >= 1 and <= 64 && b.EngineGroups.Count <= 64 && b.Stages.Count <= 8, "Craft exceeds bounds.");
        _definitions = new(StringComparer.Ordinal); _parts = new(StringComparer.Ordinal); _poses = new(StringComparer.Ordinal);
        foreach (var d in b.Definitions) { PartRules.Validate(d); Need(_definitions.TryAdd(d.Id, d), "Duplicate definition: " + d.Id); }
        foreach (var p in b.Parts)
        {
            Need(p is not null && !string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(p.DefinitionId) && _definitions.ContainsKey(p.DefinitionId), "Invalid part identity.");
            Need(_parts.TryAdd(p!.Id, p), "Duplicate instance: " + p.Id);
        }
        var roots = b.Parts.Where(p => p.Attachment is null).ToArray();
        Need(roots.Length == 1, "Craft needs exactly one root.");
        var root = roots[0]; var rootKind = Definition(root.Id).Kind;
        Need(rootKind is PartKind.Command or PartKind.Decoupler or PartKind.RadialDecoupler, "Root must be command or detached separator.");
        Need(b.Parts.Count(p => Definition(p.Id).Kind == PartKind.Command) == (rootKind == PartKind.Command ? 1 : 0), "Invalid command ownership.");
        var sockets = new HashSet<(string, AttachmentSocket)>();
        foreach (var p in b.Parts.Where(p => p.Attachment is not null))
        {
            var a = p.Attachment!;
            Need(!string.IsNullOrWhiteSpace(a.ParentInstanceId) && _parts.ContainsKey(a.ParentInstanceId) && Enum.IsDefined(a.ParentSocket) && a.ChildSocket == AttachmentSocket.Top, "Invalid attachment: " + p.Id);
            Need(sockets.Add((a.ParentInstanceId, a.ParentSocket)), "Occupied socket: " + p.Id);
            var parent = Definition(a.ParentInstanceId); var child = Definition(p.Id);
            if (a.ParentSocket >= AttachmentSocket.Radial0)
                Need(parent.Kind == PartKind.Tank && child.Kind == PartKind.RadialDecoupler && PartDimensions.Height(parent) >= PartDimensions.Height(child), "Invalid radial mount: " + p.Id);
            else Need(a.ParentSocket == AttachmentSocket.Bottom && parent.Bottom == child.Top && (parent.Kind != PartKind.Engine || child.Kind == PartKind.Decoupler), "Incompatible stack ports: " + p.Id);
        }
        var ordered = new List<PartInstanceDefinition>();
        void Visit(PartInstanceDefinition p, Vec3d pos)
        {
            Need(!_poses.ContainsKey(p.Id), "Attachment cycle: " + p.Id);
            _poses.Add(p.Id, new(p.Id, pos, p.Attachment?.ParentSocket >= AttachmentSocket.Radial0 ? QuatD.FromYawPitchRoll(-((int)p.Attachment.ParentSocket - (int)AttachmentSocket.Radial0) * Math.PI / 2, 0, 0) : QuatD.Identity)); ordered.Add(p);
            foreach (var child in b.Parts.Where(c => c.Attachment?.ParentInstanceId == p.Id).OrderBy(c => c.Id, StringComparer.Ordinal))
            {
                var a = child.Attachment!; var d = Definition(child.Id);
                Vec3d local = a.ParentSocket >= AttachmentSocket.Radial0
                    ? Radial(a.ParentSocket) * (PartRules.Diameter(Definition(p.Id).Bottom) / 2 + .05)
                        + Vec3d.UnitY * (PartDimensions.Height(Definition(p.Id)) / 2)
                    : -Vec3d.UnitY * PartDimensions.Height(d);
                if (Definition(p.Id).Kind == PartKind.RadialDecoupler)
                    local += (p.Attachment is { } mount ? Radial(mount.ParentSocket) : Vec3d.UnitX)
                        * (PartRules.Diameter(d.Top) / 2 + .05);
                Visit(child, pos + local);
            }
        }
        Visit(root, Vec3d.Zero); Need(ordered.Count == b.Parts.Count, "Disconnected tree or cycle.");
        double bottom = _poses.Values.Min(p => p.Position.Y);
        foreach (var id in _poses.Keys.ToArray()) _poses[id] = _poses[id] with { Position = _poses[id].Position - Vec3d.UnitY * bottom };
        var radialParts = ordered.Where(p => p.Attachment?.ParentSocket >= AttachmentSocket.Radial0).ToArray();
        Need(radialParts.Length is 0 or 2 or 4, "Use two or four symmetric boosters.");
        if (radialParts.Length > 0)
        {
            Need(radialParts.Select(p => p.Attachment!.ParentInstanceId).Distinct().Count() == 1, "Boosters must share a core mount tank.");
            var ports = radialParts.Select(p => (int)p.Attachment!.ParentSocket - (int)AttachmentSocket.Radial0).Order().ToArray();
            Need(ports.Length == 4 || ports[1] - ports[0] == 2, "Two boosters must be opposite.");
            string Shape(string id) => string.Join("|", Subtree(id).Select(p => p.DefinitionId));
            Need(radialParts.Select(p => Shape(p.Id)).Distinct().Count() == 1, "Boosters must have identical structures.");
            var core = ordered.Where(p => !radialParts.Any(r => IsDescendant(p.Id, r.Id))).ToArray();
            foreach (var r in radialParts)
            foreach (var side in Subtree(r.Id))
            foreach (var c in core)
            {
                if (Definition(side.Id).Kind == PartKind.RadialDecoupler) continue; // mounting bracket overlaps its core socket
                var sp = _poses[side.Id].Position; var cp = _poses[c.Id].Position;
                if (sp.Y >= cp.Y + PartDimensions.Height(Definition(c.Id)) || cp.Y >= sp.Y + PartDimensions.Height(Definition(side.Id))) continue;
                var delta = sp - cp;
                Need(Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z) >= (PartRules.Diameter(Definition(side.Id).Bottom) + PartRules.Diameter(Definition(c.Id).Bottom)) / 2, "Side branch intersects core.");
            }
        }
        // Envelope check between separate side branches, including expanded adapters.
        for (int i = 0; i < radialParts.Length; i++)
        for (int j = i + 1; j < radialParts.Length; j++)
        foreach (var a in Subtree(radialParts[i].Id))
        foreach (var c in Subtree(radialParts[j].Id))
        {
            if (Definition(a.Id).Kind == PartKind.RadialDecoupler || Definition(c.Id).Kind == PartKind.RadialDecoupler) continue;
            var ap = _poses[a.Id].Position; var cp = _poses[c.Id].Position;
            if (ap.Y >= cp.Y + PartDimensions.Height(Definition(c.Id)) || cp.Y >= ap.Y + PartDimensions.Height(Definition(a.Id))) continue;
            var d = ap - cp;
            double ra = Math.Max(PartRules.Diameter(Definition(a.Id).Top), PartRules.Diameter(Definition(a.Id).Bottom)) / 2;
            double rc = Math.Max(PartRules.Diameter(Definition(c.Id).Top), PartRules.Diameter(Definition(c.Id).Bottom)) / 2;
            Need(Math.Sqrt(d.X * d.X + d.Z * d.Z) >= ra + rc, "Side boosters intersect each other.");
        }
        var groups = new List<EngineGroupDefinition>(); var groupIds = new HashSet<string>(StringComparer.Ordinal);
        var engines = new HashSet<string>(StringComparer.Ordinal); var tanks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in b.EngineGroups)
        {
            Need(g is not null && !string.IsNullOrWhiteSpace(g.Id) && groupIds.Add(g.Id) && g.Feeds is { Count: > 0 }, "Invalid engine group.");
            var feeds = new List<EngineFeedDefinition>();
            foreach (var f in g!.Feeds)
            {
                Need(f is not null && !string.IsNullOrWhiteSpace(f.EngineInstanceId) && _parts.ContainsKey(f.EngineInstanceId) && Definition(f.EngineInstanceId).Kind == PartKind.Engine && engines.Add(f.EngineInstanceId) && f.TankInstanceIds is { Count: > 0 }, "Invalid or duplicate engine feed.");
                foreach (string t in f!.TankInstanceIds)
                {
                    Need(!string.IsNullOrWhiteSpace(t) && _parts.ContainsKey(t) && Definition(t).Kind == PartKind.Tank && tanks.Add(t), "Tank shared or unknown: " + t);
                    string cursor = f.EngineInstanceId;
                    while (cursor != t && _parts[cursor].Attachment is { } a && Definition(cursor).Kind is not (PartKind.Decoupler or PartKind.RadialDecoupler)) cursor = a.ParentInstanceId;
                    Need(cursor == t, "Feed crosses a separator or branch: " + t);
                }
                feeds.Add(new(f.EngineInstanceId, Frozen(f.TankInstanceIds)));
            }
            groups.Add(new(g.Id, Frozen(feeds)));
        }
        Need(engines.Count == ordered.Count(p => Definition(p.Id).Kind == PartKind.Engine) && tanks.Count == ordered.Count(p => Definition(p.Id).Kind == PartKind.Tank), "Every engine/tank needs one feed.");
        var stages = new List<StageDefinition>(); var stageIds = new HashSet<string>(); var cuts = new HashSet<string>();
        foreach (var s in b.Stages)
        {
            Need(s is not null && !string.IsNullOrWhiteSpace(s.Id) && stageIds.Add(s.Id) && s.SeparatorInstanceIds is { Count: > 0 } && s.ArmEngineGroupIds is not null, "Invalid stage.");
            foreach (var id in s!.SeparatorInstanceIds)
                Need(!string.IsNullOrWhiteSpace(id) && _parts.ContainsKey(id) && _parts[id].Attachment is not null && Definition(id).Kind is PartKind.Decoupler or PartKind.RadialDecoupler && cuts.Add(id), "Invalid stage separator: " + id);
            Need(s.ArmEngineGroupIds!.Distinct().Count() == s.ArmEngineGroupIds.Count && s.ArmEngineGroupIds.All(groupIds.Contains), "Unknown armed group.");
            if (s.SeparatorInstanceIds.Any(id => Definition(id).Kind == PartKind.RadialDecoupler))
                Need(s.SeparatorInstanceIds.Order().SequenceEqual(radialParts.Select(p => p.Id).Order()), "Radial staging must cut the whole symmetric set.");
            stages.Add(new(s.Id, Frozen(s.SeparatorInstanceIds.Order(StringComparer.Ordinal)), Frozen(s.ArmEngineGroupIds)));
        }
        Blueprint = new(2, Frozen(_definitions.Values.OrderBy(d => d.Id, StringComparer.Ordinal)), Frozen(ordered), Frozen(groups), Frozen(stages));
        Poses = Frozen(ordered.Select(p => _poses[p.Id]));
    }
    private static Vec3d Radial(AttachmentSocket socket) => socket switch {
        AttachmentSocket.Radial0 => Vec3d.UnitX, AttachmentSocket.Radial90 => Vec3d.UnitZ,
        AttachmentSocket.Radial180 => -Vec3d.UnitX, AttachmentSocket.Radial270 => -Vec3d.UnitZ, _ => Vec3d.Zero };
    private bool IsDescendant(string id, string ancestor)
    {
        for (int n = 0; n <= _parts.Count; n++) { if (id == ancestor) return true; if (_parts[id].Attachment is not { } a) return false; id = a.ParentInstanceId; }
        throw new InvalidDataException("Cycle.");
    }
    private IEnumerable<PartInstanceDefinition> Subtree(string root) => _parts.Values.Where(p => IsDescendant(p.Id, root)).OrderBy(p => p.Id, StringComparer.Ordinal);
    /// <summary>Full tank state with later-stage groups disarmed.</summary>
    public CraftState CreateInitialState() => new(Frozen(Blueprint.Parts.Where(p => Definition(p.Id).Kind == PartKind.Tank).Select(p => new TankFuel(p.Id, Definition(p.Id).FuelKg))),
        Frozen(Blueprint.EngineGroups.Select(g => new EngineGroupState(g.Id, !Blueprint.Stages.Any(s => s.ArmEngineGroupIds.Contains(g.Id)), 0))), 0);
    /// <summary>Rejects foreign/missing identities, invalid stages and nonfinite resource commands.</summary>
    public void ValidateState(CraftState state)
    {
        Need(state is not null && state.Tanks is not null && state.Engines is not null && state.NextStage >= 0 && state.NextStage <= Blueprint.Stages.Count, "Invalid craft state.");
        var expected = CreateInitialState();
        Need(state!.Tanks.Select(t => t.InstanceId).SequenceEqual(expected.Tanks.Select(t => t.InstanceId)) && state.Engines.Select(e => e.Id).SequenceEqual(expected.Engines.Select(e => e.Id)), "State ownership/order mismatch.");
        foreach (var t in state.Tanks) Need(double.IsFinite(t.MassKg) && t.MassKg >= 0 && t.MassKg <= Definition(t.InstanceId).FuelKg, "Invalid tank fuel: " + t.InstanceId);
        foreach (var e in state.Engines) Need(double.IsFinite(e.Throttle) && e.Throttle >= 0 && e.Throttle <= 1, "Invalid group throttle.");
    }
    /// <summary>Stable-order cylinder approximation and parallel-axis composition.</summary>
    public MassProperties ComputeMass(CraftState state)
    {
        ValidateState(state); var fuel = state.Tanks.ToDictionary(t => t.InstanceId, t => t.MassKg); var parts = new List<MassProperties>();
        foreach (var p in Blueprint.Parts)
        {
            var d = Definition(p.Id); double m = d.DryMassKg + fuel.GetValueOrDefault(p.Id), h = PartDimensions.Height(d), r = Math.Max(PartRules.Diameter(d.Top), PartRules.Diameter(d.Bottom)) / 2;
            double side = m * (3 * r * r + h * h) / 12;
            parts.Add(new(m, _poses[p.Id].Position + Vec3d.UnitY * (h / 2), InertiaTensor.FromPrincipalMoments(side, m * r * r / 2, side)));
        }
        return MassProperties.Combine(parts.ToArray());
    }
    /// <summary>Plans exactly one tick with independent feed cutoffs; does not mutate inputs.</summary>
    public BurnPlan PlanBurn(CraftState state, double fixedDeltaTime, double pressureAtmospheres = 0)
    {
        ValidateState(state); Need(double.IsFinite(fixedDeltaTime) && fixedDeltaTime > 0, "Invalid timestep.");
        Need(double.IsFinite(pressureAtmospheres) && pressureAtmospheres >= 0, "Invalid ambient pressure.");
        double pressure = Math.Min(1, pressureAtmospheres);
        var fuel = state.Tanks.ToDictionary(t => t.InstanceId, t => t.MassKg); var outputs = new List<EngineOutput>();
        for (int i = 0; i < Blueprint.EngineGroups.Count; i++)
        foreach (var f in Blueprint.EngineGroups[i].Feeds)
        {
            var d = Definition(f.EngineInstanceId); var g = state.Engines[i]; double throttle = g.Armed ? g.Throttle : 0;
            double thrust = d.ThrustNewtons * (1 + pressure * (d.SeaLevelThrustFactor - 1));
            double exhaust = d.ExhaustVelocity * (1 + pressure * (d.SeaLevelExhaustFactor - 1));
            double requested = thrust / exhaust * throttle * fixedDeltaTime;
            double available = f.TankInstanceIds.Sum(t => fuel[t]);
            if (requested > available && requested > 0) throttle *= available / requested;
            double debit = Math.Min(available, requested);
            foreach (var t in f.TankInstanceIds) { double take = Math.Min(fuel[t], debit); fuel[t] -= take; debit -= take; }
            outputs.Add(new(f.EngineInstanceId, _poses[f.EngineInstanceId].Position, Vec3d.UnitY, thrust, exhaust, throttle));
        }
        return new(Frozen(outputs), new(Frozen(state.Tanks.Select(t => t with { MassKg = fuel[t.InstanceId] })), Frozen(state.Engines), state.NextStage));
    }
    /// <summary>Compiles every post-cut component before returning a mutation-free plan.</summary>
    public SeparationPlan PlanSeparation(CraftState state)
    {
        ValidateState(state); Need(state.NextStage < Blueprint.Stages.Count, "No stage remains.");
        var stage = Blueprint.Stages[state.NextStage]; var cuts = stage.SeparatorInstanceIds.ToHashSet(StringComparer.Ordinal);
        foreach (var a in cuts) foreach (var b in cuts) Need(a == b || !IsDescendant(a, b), "Stage cuts overlap.");
        var roots = new[] { Blueprint.Parts[0].Id }.Concat(stage.SeparatorInstanceIds).ToArray();
        string Owner(string id) { while (!cuts.Contains(id) && _parts[id].Attachment is { } a) id = a.ParentInstanceId; return id; }
        var components = new List<SeparatedComponent>();
        foreach (string root in roots)
        {
            var selected = Blueprint.Parts.Where(p => Owner(p.Id) == root).Select(p => p.Id == root ? p with { Attachment = null } : p).ToArray();
            var ids = selected.Select(p => p.Id).ToHashSet(); bool player = root == roots[0];
            var groups = Blueprint.EngineGroups.Select(g => new EngineGroupDefinition(g.Id, Frozen(g.Feeds.Where(f => ids.Contains(f.EngineInstanceId))))).Where(g => g.Feeds.Count > 0).ToArray();
            var later = player ? Blueprint.Stages.Skip(state.NextStage + 1).ToArray() : [];
            var blueprint = new CraftBlueprint(2, Frozen(Blueprint.Definitions.Where(d => selected.Any(p => p.DefinitionId == d.Id))), Frozen(selected), Frozen(groups), Frozen(later));
            var assembly = Compile(blueprint); var initial = assembly.CreateInitialState();
            var componentState = new CraftState(Frozen(initial.Tanks.Select(t => state.Tanks.Single(old => old.InstanceId == t.InstanceId))),
                Frozen(initial.Engines.Select(e => { var old = state.Engines.Single(g => g.Id == e.Id); return old with { Armed = player && (old.Armed || stage.ArmEngineGroupIds.Contains(e.Id)), Throttle = 0 }; })), 0);
            Vec3d outward = !player && _parts[root].Attachment!.ParentSocket >= AttachmentSocket.Radial0 ? Radial(_parts[root].Attachment!.ParentSocket) : -Vec3d.UnitY;
            components.Add(new(assembly.Blueprint, componentState, assembly.ComputeMass(componentState), player, outward));
        }
        return new(Frozen(components));
    }
}
