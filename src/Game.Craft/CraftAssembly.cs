using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;

namespace Game.Craft;

/// <summary>Validated attachment tree, resource planner and pure separation planner.</summary>
/// <remarks>Accepts blueprint v2 (axial stack, two or four identical side boosters; rules in
/// CraftAssembly.V2.cs) and v3 (any tree). Everything downstream of validation is shared.</remarks>
public sealed partial class CraftAssembly
{
    public const int MaxParts = 200;
    /// <summary>Several craft docked together may have more parts than one that has to come out of the hangar.</summary>
    public const int MaxDockedParts = 800;
    /// <summary>Defensively copied design in stable tree order: a parent always precedes its children.</summary>
    public CraftBlueprint Blueprint { get; }
    /// <summary>Cached local-meter part placement, matching blueprint part order.</summary>
    public IReadOnlyList<PartPose> Poses { get; }

    private readonly Dictionary<string, PartDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PartInstanceDefinition> _parts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PartPose> _poses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _sectionOf = new(StringComparer.Ordinal);

    // Index form of the same data, for work done every tick.
    private readonly PartDefinition[] _defs;
    private readonly int[] _parents;
    private readonly Vec3d[] _centers;
    private readonly Vec3d[] _axes;
    private readonly bool[] _upright;
    private readonly int[] _tankParts;
    private readonly int[] _tankOfPart;
    private readonly EngineSlot[] _engines;
    private readonly int[][] _pools;

    /// <summary>One engine: its part, its throttle group and the pool of tanks it drinks from (-1 for none).</summary>
    internal readonly record struct EngineSlot(int Part, int Group, int Pool);
    internal ReadOnlySpan<EngineSlot> EngineSlots => _engines;
    internal ReadOnlySpan<int> TankParts => _tankParts;
    internal ReadOnlySpan<int> Pool(int pool) => pool < 0 ? [] : _pools[pool];
    internal int ParentOf(int part) => _parents[part];
    /// <summary>A part's own stack axis in craft axes: straight up for all but the parts of something docked.</summary>
    internal Vec3d AxisOf(int part) => _axes[part];
    internal bool IsUpright(int part) => _upright[part];
    /// <summary>Lowest and highest point of a part along the craft's axis.</summary>
    internal (double Low, double High) SpanOf(int part)
    {
        double y = Poses[part].Position.Y, h = PartDimensions.Height(_defs[part]); if (_upright[part]) return (y, y + h);
        bool surface = PartDimensions.IsSurfacePart(_defs[part]); double lean = _axes[part].Y, middle = _centers[part].Y;
        double half = Math.Abs(lean) * h / 2 + (surface ? PartDimensions.Depth(_defs[part]) / 2 : PartDimensions.Radius(_defs[part])) * Math.Sqrt(Math.Max(0, 1 - lean * lean));
        return (middle - half, middle + half);
    }
    internal PartDefinition DefinitionAt(int part) => _defs[part];
    public int IndexOf(string instanceId) => _index.TryGetValue(instanceId, out int i) ? i : -1;

    private static IReadOnlyList<T> Frozen<T>(IEnumerable<T> items) => Array.AsReadOnly(items.ToArray());
    private static void Need([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
    private PartDefinition Definition(string id) => _definitions[_parts[id].DefinitionId];

    /// <summary>Validates and copies a bounded tree, rejecting ambiguous connections or fuel supplies.</summary>
    public static CraftAssembly Compile(CraftBlueprint blueprint) => new(blueprint);

    private CraftAssembly(CraftBlueprint b)
    {
        Need(b is not null && b.Version is 2 or 3 && b.Definitions is not null && b.Parts is not null && b.EngineGroups is not null && b.Stages is not null, "Expected blueprint v2 or v3.");
        bool v2 = b!.Version == 2, docked = !v2 && b.Docks is { Count: > 0 }; int limit = v2 ? 64 : docked ? MaxDockedParts : MaxParts;
        Need(b.Parts.Count >= 1 && b.Parts.Count <= limit && b.Definitions.Count >= 1 && b.Definitions.Count <= limit && b.EngineGroups.Count <= limit && b.Stages.Count <= (v2 ? 8 : docked ? 512 : 64), "Craft exceeds bounds.");
        foreach (var d in b.Definitions) { PartRules.Validate(d); Need(_definitions.TryAdd(d.Id, d), "Duplicate definition: " + d.Id); }
        foreach (var p in b.Parts)
        {
            Need(p is not null && !string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(p.DefinitionId) && _definitions.ContainsKey(p.DefinitionId), "Invalid part identity.");
            Need(_parts.TryAdd(p!.Id, p), "Duplicate instance: " + p.Id);
        }
        var roots = b.Parts.Where(p => p.Attachment is null).ToArray();
        Need(roots.Length == 1, "Craft needs exactly one root.");
        if (v2) ValidateV2Root(b, roots[0]);
        ValidateAttachments(b, v2); var docks = CopyDocks(b, v2);

        var children = b.Parts.Where(p => p.Attachment is not null).ToLookup(p => p.Attachment!.ParentInstanceId, StringComparer.Ordinal);
        var ordered = new List<PartInstanceDefinition>(); int sections = 0;
        void Visit(PartInstanceDefinition p, in PartPose pose)
        {
            Need(!_poses.ContainsKey(p.Id), "Attachment cycle: " + p.Id);
            _poses.Add(p.Id, pose); ordered.Add(p);
            _sectionOf.Add(p.Id, p.Attachment is null ? 0 : p.Attachment.ParentSocket == AttachmentSocket.Docked ? ++sections : _sectionOf[p.Attachment.ParentInstanceId]);
            foreach (var child in children[p.Id].OrderBy(c => c.Id, StringComparer.Ordinal)) Visit(child, v2 ? PlaceV2(p, pose, child) : Place(pose, child));
        }
        Visit(roots[0], new(roots[0].Id, Vec3d.Zero, QuatD.Identity)); Need(ordered.Count == b.Parts.Count, "Disconnected tree or cycle.");
        // Whatever is docked does not move the origin of the craft it is docked to.
        double bottom = docked ? ordered.Where(p => _sectionOf[p.Id] == 0).Min(p => _poses[p.Id].Position.Y) : _poses.Values.Min(p => p.Position.Y);
        foreach (var id in _poses.Keys.ToArray()) _poses[id] = _poses[id] with { Position = _poses[id].Position - Vec3d.UnitY * bottom };
        var radials = v2 ? ValidateV2Radials(ordered) : [];

        var groups = CopyGroups(b, v2, ordered);
        var stages = CopyStages(b, v2, radials);
        Blueprint = new(b.Version, Frozen(_definitions.Values.OrderBy(d => d.Id, StringComparer.Ordinal)), Frozen(ordered), Frozen(groups), Frozen(stages)) { Docks = docks };
        Poses = Frozen(ordered.Select(p => _poses[p.Id]));

        int count = ordered.Count;
        for (int i = 0; i < count; i++) _index.Add(ordered[i].Id, i);
        _defs = ordered.Select(p => _definitions[p.DefinitionId]).ToArray();
        _parents = ordered.Select(p => p.Attachment is { } a ? _index[a.ParentInstanceId] : -1).ToArray();
        _centers = ordered.Select((p, i) => _poses[p.Id].Position + _poses[p.Id].Orientation.Rotate(new Vec3d(
            PartDimensions.IsSurfacePart(_defs[i]) ? PartDimensions.Depth(_defs[i]) / 2 : 0, PartDimensions.Height(_defs[i]) / 2, 0))).ToArray();
        _axes = ordered.Select(p => _poses[p.Id].Orientation.Rotate(Vec3d.UnitY)).ToArray(); _upright = _axes.Select(a => a == Vec3d.UnitY).ToArray();
        _tankParts = Enumerable.Range(0, count).Where(i => _defs[i].FuelKg > 0).ToArray();
        _tankOfPart = new int[count]; Array.Fill(_tankOfPart, -1);
        for (int t = 0; t < _tankParts.Length; t++) _tankOfPart[_tankParts[t]] = t;
        var engines = new List<EngineSlot>(); var pools = new List<int[]>();
        for (int g = 0; g < groups.Count; g++)
            foreach (var feed in groups[g].Feeds)
            {
                int[] tanks = feed.TankInstanceIds.Select(t => _tankOfPart[_index[t]]).ToArray();
                int pool = tanks.Length == 0 ? -1 : pools.FindIndex(x => x.AsSpan().SequenceEqual(tanks));
                if (pool < 0 && tanks.Length > 0) { pool = pools.Count; pools.Add(tanks); }
                engines.Add(new(_index[feed.EngineInstanceId], g, pool));
            }
        _engines = engines.ToArray(); _pools = pools.ToArray();
    }

    private void ValidateAttachments(CraftBlueprint b, bool v2)
    {
        var sockets = new HashSet<(string, AttachmentSocket)>();
        foreach (var p in b.Parts.Where(p => p.Attachment is not null))
        {
            var a = p.Attachment!;
            Need(!string.IsNullOrWhiteSpace(a.ParentInstanceId) && _parts.ContainsKey(a.ParentInstanceId) && a.ParentInstanceId != p.Id && Enum.IsDefined(a.ParentSocket), "Invalid attachment: " + p.Id);
            var parent = Definition(a.ParentInstanceId); var child = Definition(p.Id);
            if (v2) { ValidateV2Attachment(p, a, parent, child, sockets); continue; }
            if (a.ParentSocket == AttachmentSocket.Docked) { ValidateDocked(b, p, a); continue; }
            if (a.ParentSocket == AttachmentSocket.Surface)
            {
                Need(double.IsFinite(a.Angle) && double.IsFinite(a.Height) && PartRules.AcceptsSideParts(parent) && PartRules.CanMountOnSide(child), "Invalid side mount: " + p.Id);
                continue;
            }
            bool below = a.ParentSocket == AttachmentSocket.Bottom && a.ChildSocket == AttachmentSocket.Top;
            Need(below || (a.ParentSocket == AttachmentSocket.Top && a.ChildSocket == AttachmentSocket.Bottom), "Invalid attachment: " + p.Id);
            Need(sockets.Add((a.ParentInstanceId, a.ParentSocket)) && sockets.Add((p.Id, a.ChildSocket)), "Occupied socket: " + p.Id);
            var (upper, lower) = below ? (parent, child) : (child, parent);
            Need(PartRules.HasPort(upper, false) && PartRules.HasPort(lower, true) && upper.Bottom == lower.Top &&
                (upper.Kind != PartKind.Engine || lower.Kind is PartKind.Decoupler or PartKind.Fairing), "Incompatible stack ports: " + p.Id);
        }
    }

    internal static Vec3d RadialDirection(double angle) => new(Math.Cos(angle), 0, Math.Sin(angle));

    /// <summary>Pose of a v3 child: end to end along the parent's axis, or touching its skin with +X outward.</summary>
    private PartPose Place(in PartPose parentPose, PartInstanceDefinition child) =>
        PoseOn(parentPose, Definition(child.Attachment!.ParentInstanceId), child.Id, Definition(child.Id), child.Attachment);

    /// <summary>Where a part ends up when joined to a parent. Checks nothing, so an editor can show a refused joint too.</summary>
    public static PartPose PoseOn(in PartPose parentPose, PartDefinition parent, string id, PartDefinition part, PartAttachment joint)
    {
        QuatD orientation = parentPose.Orientation; Vec3d local;
        if (joint.ParentSocket == AttachmentSocket.Docked)
            return new(id, parentPose.Position + orientation.Rotate(joint.Offset ?? Vec3d.Zero), (orientation * (joint.Turn ?? QuatD.Identity)).Normalized());
        if (joint.ParentSocket == AttachmentSocket.Top) local = Vec3d.UnitY * PartDimensions.Height(parent);
        else if (joint.ParentSocket == AttachmentSocket.Bottom)
            local = -Vec3d.UnitY * PartDimensions.Height(part);
        else if (parent.Kind == PartKind.RadialDecoupler)
            local = Vec3d.UnitX * (.05 + PartDimensions.StandOff(part)) + Vec3d.UnitY * (joint.Height - PartDimensions.Height(part) / 2);
        else
        {
            double skin = PartDimensions.IsSurfacePart(part) || part.Kind == PartKind.RadialDecoupler ? PartDimensions.SkinRadius(parent, joint.Height) : PartDimensions.Radius(parent);
            local = RadialDirection(joint.Angle) * (skin + PartDimensions.StandOff(part)) + Vec3d.UnitY * (joint.Height - PartDimensions.Height(part) / 2);
            orientation = (orientation * QuatD.FromAxisAngle(Vec3d.UnitY, -joint.Angle)).Normalized();
        }
        return new(id, parentPose.Position + parentPose.Orientation.Rotate(local), orientation);
    }

    private List<EngineGroupDefinition> CopyGroups(CraftBlueprint b, bool v2, List<PartInstanceDefinition> ordered)
    {
        var groups = new List<EngineGroupDefinition>(); var groupIds = new HashSet<string>(StringComparer.Ordinal);
        var engines = new HashSet<string>(StringComparer.Ordinal); var tanks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in b.EngineGroups)
        {
            Need(g is not null && !string.IsNullOrWhiteSpace(g.Id) && groupIds.Add(g.Id) && g.Feeds is { Count: > 0 }, "Invalid engine group.");
            var feeds = new List<EngineFeedDefinition>();
            foreach (var f in g!.Feeds)
            {
                Need(f is not null && !string.IsNullOrWhiteSpace(f.EngineInstanceId) && _parts.ContainsKey(f.EngineInstanceId) && Definition(f.EngineInstanceId).HasEngine && engines.Add(f.EngineInstanceId) && f.TankInstanceIds is not null && (!v2 || f.TankInstanceIds.Count > 0), "Invalid or duplicate engine feed.");
                foreach (string t in f!.TankInstanceIds)
                {
                    Need(!string.IsNullOrWhiteSpace(t) && _parts.ContainsKey(t) && Definition(t).FuelKg > 0, "Unknown tank: " + t);
                    if (v2) ValidateV2Feed(f.EngineInstanceId, t, tanks);
                    else Need(Definition(t).IsSolid ? t == f.EngineInstanceId : !Definition(f.EngineInstanceId).IsSolid, "Solid and liquid fuel cannot be shared: " + t);
                }
                Need(f.TankInstanceIds.Distinct(StringComparer.Ordinal).Count() == f.TankInstanceIds.Count, "Repeated tank: " + f.EngineInstanceId);
                feeds.Add(new(f.EngineInstanceId, Frozen(f.TankInstanceIds)));
            }
            groups.Add(new(g.Id, Frozen(feeds)));
        }
        Need(engines.Count == ordered.Count(p => Definition(p.Id).HasEngine) && (!v2 || tanks.Count == ordered.Count(p => Definition(p.Id).Kind == PartKind.Tank)), "Every engine/tank needs one feed.");
        return groups;
    }

    private List<StageDefinition> CopyStages(CraftBlueprint b, bool v2, IReadOnlyList<PartInstanceDefinition> radials)
    {
        var groupIds = b.EngineGroups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var stages = new List<StageDefinition>(); var stageIds = new HashSet<string>(StringComparer.Ordinal); var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in b.Stages)
        {
            Need(s is not null && !string.IsNullOrWhiteSpace(s.Id) && stageIds.Add(s.Id) && s.SeparatorInstanceIds is not null && (!v2 || s.SeparatorInstanceIds.Count > 0) && s.ArmEngineGroupIds is not null, "Invalid stage.");
            foreach (var id in s!.SeparatorInstanceIds)
                Need(!string.IsNullOrWhiteSpace(id) && _parts.ContainsKey(id) && _parts[id].Attachment is not null && Definition(id).IsSeparator && used.Add(id), "Invalid stage separator: " + id);
            Need(s.ArmEngineGroupIds!.Distinct().Count() == s.ArmEngineGroupIds.Count && s.ArmEngineGroupIds.All(groupIds.Contains), "Unknown armed group.");
            foreach (var id in s.DeployInstanceIds ?? [])
                Need(!v2 && !string.IsNullOrWhiteSpace(id) && _parts.ContainsKey(id) && used.Add(id), "Invalid stage device: " + id);
            if (v2) ValidateV2Stage(s, radials);
            stages.Add(new(s.Id, Frozen(s.SeparatorInstanceIds.Order(StringComparer.Ordinal)), Frozen(s.ArmEngineGroupIds))
            { DeployInstanceIds = s.DeployInstanceIds is { Count: > 0 } d ? Frozen(d.Order(StringComparer.Ordinal)) : null });
        }
        return stages;
    }

    private bool IsDescendant(string id, string ancestor)
    {
        for (int n = 0; n <= _parts.Count; n++) { if (id == ancestor) return true; if (_parts[id].Attachment is not { } a) return false; id = a.ParentInstanceId; }
        throw new InvalidDataException("Cycle.");
    }

    // ---- live state ----------------------------------------------------

    /// <summary>Full tank state with later-stage groups disarmed.</summary>
    public CraftState CreateInitialState() => new(Frozen(_tankParts.Select(i => new TankFuel(Blueprint.Parts[i].Id, _defs[i].FuelKg))),
        Frozen(Blueprint.EngineGroups.Select(g => new EngineGroupState(g.Id, !Blueprint.Stages.Any(s => s.ArmEngineGroupIds.Contains(g.Id)), 0))), 0);

    /// <summary>Rejects foreign/missing identities, invalid stages and nonfinite resource commands.</summary>
    public void ValidateState(CraftState state)
    {
        Need(state is not null && state.Tanks is not null && state.Engines is not null && state.NextStage >= 0 && state.NextStage <= Blueprint.Stages.Count, "Invalid craft state.");
        bool owned = state!.Tanks.Count == _tankParts.Length && state.Engines.Count == Blueprint.EngineGroups.Count;
        for (int i = 0; owned && i < _tankParts.Length; i++) owned = state.Tanks[i].InstanceId == Blueprint.Parts[_tankParts[i]].Id;
        for (int i = 0; owned && i < state.Engines.Count; i++) owned = state.Engines[i].Id == Blueprint.EngineGroups[i].Id;
        Need(owned, "State ownership/order mismatch.");
        for (int i = 0; i < _tankParts.Length; i++)
        { double m = state.Tanks[i].MassKg; Need(double.IsFinite(m) && m >= 0 && m <= _defs[_tankParts[i]].FuelKg, "Invalid tank fuel: " + state.Tanks[i].InstanceId); }
        foreach (var e in state.Engines) Need(double.IsFinite(e.Throttle) && e.Throttle >= 0 && e.Throttle <= 1, "Invalid group throttle.");
    }

    /// <summary>Stable-order cylinder approximation and parallel-axis composition. The state only tracks main propellant, so
    /// every other consumable counts as full.</summary>
    public MassProperties ComputeMass(CraftState state)
    {
        ValidateState(state);
        var masses = new double[_defs.Length];
        for (int i = 0; i < masses.Length; i++) masses[i] = PartRules.LoadedMass(_defs[i]);
        for (int t = 0; t < _tankParts.Length; t++) masses[_tankParts[t]] += state.Tanks[t].MassKg;
        return ComputeMass(masses);
    }

    /// <summary>Rigid properties for the given per-part total masses, in one pass. Parts are cylinders about
    /// their own axis, which is the craft's own unless they belong to something docked to it.</summary>
    internal MassProperties ComputeMass(ReadOnlySpan<double> partMasses)
    {
        double mass = 0, mx = 0, my = 0, mz = 0, ixx = 0, iyy = 0, izz = 0, ixy = 0, ixz = 0, iyz = 0;
        for (int i = 0; i < partMasses.Length; i++)
        {
            double m = partMasses[i]; Vec3d c = _centers[i]; var (rr, hh) = Envelope(i);
            mass += m; mx += m * c.X; my += m * c.Y; mz += m * c.Z;
            double side = m * (3 * rr + hh) / 12;
            if (_upright[i]) { ixx += side + m * (c.Y * c.Y + c.Z * c.Z); iyy += m * rr / 2 + m * (c.X * c.X + c.Z * c.Z); izz += side + m * (c.X * c.X + c.Y * c.Y); }
            else
            {
                Vec3d a = _axes[i]; double less = side - m * rr / 2;
                ixx += side - less * a.X * a.X + m * (c.Y * c.Y + c.Z * c.Z); iyy += side - less * a.Y * a.Y + m * (c.X * c.X + c.Z * c.Z); izz += side - less * a.Z * a.Z + m * (c.X * c.X + c.Y * c.Y);
                ixy += less * a.X * a.Y; ixz += less * a.X * a.Z; iyz += less * a.Y * a.Z;
            }
            ixy += m * c.X * c.Y; ixz += m * c.X * c.Z; iyz += m * c.Y * c.Z;
        }
        double x = mx / mass, y = my / mass, z = mz / mass;
        return new(mass, new(x, y, z), InertiaTensor.FromComponents(ixx - mass * (y * y + z * z), iyy - mass * (x * x + z * z), izz - mass * (x * x + y * y),
            ixy - mass * x * y, ixz - mass * x * z, iyz - mass * y * z));
    }

    private (double RadiusSquared, double HeightSquared)[]? _envelopes;
    private (double RadiusSquared, double HeightSquared) Envelope(int part)
    {
        if (_envelopes is null)
        {
            // Finished before anybody sees it: the climb on paper runs on another thread.
            var made = new (double, double)[_defs.Length];
            for (int i = 0; i < _defs.Length; i++)
            {
                double r = PartDimensions.IsSurfacePart(_defs[i]) ? PartDimensions.Depth(_defs[i]) / 2 : PartDimensions.Radius(_defs[i]), h = PartDimensions.Height(_defs[i]);
                made[i] = (r * r, h * h);
            }
            _envelopes = made;
        }
        return _envelopes[part];
    }

    /// <summary>Plans exactly one tick with independent feed cutoffs; does not mutate inputs.</summary>
    public BurnPlan PlanBurn(CraftState state, double fixedDeltaTime, double pressureAtmospheres = 0)
    {
        ValidateState(state); Need(double.IsFinite(fixedDeltaTime) && fixedDeltaTime > 0, "Invalid timestep.");
        Need(double.IsFinite(pressureAtmospheres) && pressureAtmospheres >= 0, "Invalid ambient pressure.");
        var fuel = state.Tanks.Select(t => t.MassKg).ToArray(); var throttles = new double[_engines.Length];
        for (int e = 0; e < _engines.Length; e++) { var g = state.Engines[_engines[e].Group]; throttles[e] = !g.Armed ? 0 : _defs[_engines[e].Part].IsSolid ? 1 : g.Throttle; }
        var outputs = new EngineOutput[_engines.Length];
        Burn(fuel, throttles, fixedDeltaTime, pressureAtmospheres, outputs);
        return new(Frozen(outputs), new(Frozen(state.Tanks.Select((t, i) => t with { MassKg = fuel[i] })), Frozen(state.Engines), state.NextStage));
    }

    /// <summary>Thrust and exhaust velocity at an ambient pressure in atmospheres.</summary>
    public static (double Thrust, double ExhaustVelocity) Performance(PartDefinition engine, double pressureAtmospheres)
    {
        double p = Math.Min(1, pressureAtmospheres);
        return (engine.ThrustNewtons * (1 + p * (engine.SeaLevelThrustFactor - 1)), engine.ExhaustVelocity * (1 + p * (engine.SeaLevelExhaustFactor - 1)));
    }

    /// <summary>Allocation-free core of <see cref="PlanBurn"/>. Debits <paramref name="fuel"/> (one entry per tank)
    /// and lowers a throttle when its pool cannot cover the whole step.</summary>
    internal void Burn(Span<double> fuel, Span<double> throttles, double dt, double pressure, Span<EngineOutput> outputs)
    {
        Span<double> flow = stackalloc double[_engines.Length];
        for (int e = 0; e < _engines.Length; e++)
        {
            var (thrust, exhaust) = Performance(_defs[_engines[e].Part], pressure);
            flow[e] = thrust / exhaust * throttles[e] * dt;
            if (_engines[e].Pool < 0) { flow[e] = 0; throttles[e] = 0; }
            outputs[e] = new(Blueprint.Parts[_engines[e].Part].Id, Poses[_engines[e].Part].Position, _axes[_engines[e].Part], thrust, exhaust, 0);
        }
        for (int p = 0; p < _pools.Length; p++)
        {
            double requested = 0, available = 0;
            for (int e = 0; e < _engines.Length; e++) if (_engines[e].Pool == p) requested += flow[e];
            if (requested <= 0) continue;
            foreach (int t in _pools[p]) available += fuel[t];
            if (requested > available) for (int e = 0; e < _engines.Length; e++) if (_engines[e].Pool == p) throttles[e] *= available / requested;
            double debit = Math.Min(available, requested);
            if (Blueprint.Version == 2)
                foreach (int t in _pools[p]) { double take = Math.Min(fuel[t], debit); fuel[t] -= take; debit -= take; }
            else
                // Draining every tank at the same fraction keeps symmetric craft balanced.
                foreach (int t in _pools[p]) fuel[t] = debit >= available ? 0 : Math.Max(0, fuel[t] - debit * (fuel[t] / available));
        }
        for (int e = 0; e < _engines.Length; e++) outputs[e] = outputs[e] with { Throttle = throttles[e] };
    }

    // ---- separation ----------------------------------------------------

    /// <summary>Compiles every post-cut component before returning a mutation-free plan.</summary>
    public SeparationPlan PlanSeparation(CraftState state)
    {
        ValidateState(state); Need(state.NextStage < Blueprint.Stages.Count, "No stage remains.");
        var stage = Blueprint.Stages[state.NextStage];
        if (Blueprint.Version == 2)
            foreach (var a in stage.SeparatorInstanceIds) foreach (var b in stage.SeparatorInstanceIds) Need(a == b || !IsDescendant(a, b), "Stage cuts overlap.");
        return PlanSplit(state, stage.SeparatorInstanceIds, stage.ArmEngineGroupIds, state.NextStage + 1);
    }

    /// <summary>Breaks the craft above each named part, for example because a joint failed, without firing a stage.</summary>
    public SeparationPlan PlanBreak(CraftState state, IReadOnlyList<string> cutAbove)
    {
        ValidateState(state);
        Need(cutAbove is { Count: > 0 } && cutAbove.All(id => _parts.TryGetValue(id, out var p) && p.Attachment is not null), "Cannot break the craft there.");
        return PlanSplit(state, cutAbove, [], state.NextStage);
    }

    private SeparationPlan PlanSplit(CraftState state, IReadOnlyList<string> cutIds, IReadOnlyList<string> arm, int firstStage)
    {
        if (Blueprint.Docks is not null) return PlanDockedSplit(state, cutIds, arm, firstStage, []);
        var cuts = cutIds.ToHashSet(StringComparer.Ordinal); bool v2 = Blueprint.Version == 2;
        string[] roots = [Blueprint.Parts[0].Id, .. cutIds];
        var owner = new string[_defs.Length];
        for (int i = 0; i < owner.Length; i++) owner[i] = _parents[i] < 0 || cuts.Contains(Blueprint.Parts[i].Id) ? Blueprint.Parts[i].Id : owner[_parents[i]];
        var components = new List<SeparatedComponent>();
        foreach (string root in roots)
        {
            var selected = Blueprint.Parts.Where((_, i) => owner[i] == root).Select(p => p.Id == root ? p with { Attachment = null } : p).ToArray();
            var ids = selected.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            bool player = root == roots[0], command = selected.Any(p => _definitions[p.DefinitionId].IsCommand), live = player || (!v2 && command);
            var groups = Blueprint.EngineGroups.Select(g => new EngineGroupDefinition(g.Id, Frozen(g.Feeds.Where(f => ids.Contains(f.EngineInstanceId))
                .Select(f => v2 ? f : f with { TankInstanceIds = Frozen(f.TankInstanceIds.Where(ids.Contains)) })))).Where(g => g.Feeds.Count > 0).ToArray();
            var later = !live ? [] : v2 ? Blueprint.Stages.Skip(firstStage).ToArray() : KeepStages(firstStage, ids, groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal));
            var blueprint = new CraftBlueprint(Blueprint.Version, Frozen(Blueprint.Definitions.Where(d => selected.Any(p => p.DefinitionId == d.Id))), Frozen(selected), Frozen(groups), Frozen(later));
            var assembly = Compile(blueprint); var initial = assembly.CreateInitialState();
            var tanks = state.Tanks.ToDictionary(t => t.InstanceId, StringComparer.Ordinal); var engines = state.Engines.ToDictionary(e => e.Id, StringComparer.Ordinal);
            var componentState = new CraftState(Frozen(initial.Tanks.Select(t => tanks[t.InstanceId])),
                Frozen(initial.Engines.Select(e => engines[e.Id] with { Armed = live && (engines[e.Id].Armed || arm.Contains(e.Id)), Throttle = 0 })), 0);
            PartPose here = _poses[root], there = assembly._poses[root];
            QuatD frame = (here.Orientation * there.Orientation.Conjugate()).Normalized();
            components.Add(new(assembly.Blueprint, componentState, assembly.ComputeMass(componentState), player, player ? -Vec3d.UnitY : Outward(root))
            { FrameOrientation = frame, FrameOrigin = here.Position - frame.Rotate(there.Position), HasCommand = command });
        }
        return new(Frozen(components));
    }

    /// <summary>Which way a cut part is pushed: away from its parent along the joint.</summary>
    private Vec3d Outward(string id)
    {
        var a = _parts[id].Attachment!;
        if (Blueprint.Version == 2) return a.ParentSocket >= AttachmentSocket.Radial0 ? Radial(a.ParentSocket) : -Vec3d.UnitY;
        return a.ParentSocket switch { AttachmentSocket.Surface => _poses[id].Orientation.Rotate(Vec3d.UnitX), AttachmentSocket.Top => Vec3d.UnitY, _ => -Vec3d.UnitY };
    }

    private StageDefinition[] KeepStages(int first, HashSet<string> parts, HashSet<string> groups) => Blueprint.Stages.Skip(first).Select(s => s with
    {
        // A separator that has become the root of its own piece has nothing left to cut.
        SeparatorInstanceIds = Frozen(s.SeparatorInstanceIds.Where(id => parts.Contains(id) && parts.Contains(_parts[id].Attachment!.ParentInstanceId))),
        ArmEngineGroupIds = Frozen(s.ArmEngineGroupIds.Where(groups.Contains)),
        DeployInstanceIds = s.DeployInstanceIds?.Where(parts.Contains).ToArray() is { Length: > 0 } devices ? Frozen(devices) : null,
    }).Where(s => s.SeparatorInstanceIds.Count + s.ArmEngineGroupIds.Count + (s.DeployInstanceIds?.Count ?? 0) > 0).ToArray();
}
