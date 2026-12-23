using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Game.Craft;

/// <summary>Turns a <see cref="CraftDesign"/> into a flyable blueprint and explains whatever is wrong with it.
/// Ordinary mistakes become <see cref="DesignIssue"/>s; nothing here throws for bad player input.</summary>
public static class DesignCompiler
{
    public static CompiledDesign Compile(CraftDesign design, IPartSource parts, double surfaceGravity = 9.80665, AscentAir? air = null)
    {
        var issues = new List<DesignIssue>();
        void Error(string code, string message, string? id = null) => issues.Add(new(IssueSeverity.Error, code, message, id));
        void Warn(string code, string message, string? id = null) => issues.Add(new(IssueSeverity.Warning, code, message, id));
        CompiledDesign Result(CraftBlueprint? b, CraftAssembly? a, IReadOnlyList<IReadOnlyList<string>> stages, Dictionary<string, string> nodes) => new(b, a, issues, stages, nodes);

        if (design.Parts.Count == 0) { Error("empty", "There is nothing here yet. Start with a command pod or a probe core."); return Result(null, null, [], []); }

        if (Resolve(design, parts, issues) is not var (tree, definitions)) return Result(null, null, [], []);

        // Expand symmetry.
        var instances = new List<PartInstanceDefinition>(); var nodeOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var copies = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var byParent = tree.Where(p => p.Parent is not null).ToLookup(p => p.Parent!, StringComparer.Ordinal);
        void Expand(DesignPart p, string? parentInstance, string suffix)
        {
            int count = p.At == DesignSocket.Side && parentInstance is not null ? Math.Max(1, p.Symmetry) : 1;
            for (int k = 1; k <= count; k++)
            {
                if (instances.Count > CraftAssembly.MaxParts) return;
                string tail = count == 1 ? suffix : suffix.Length == 0 ? $"#{k}" : $"{suffix}.{k}", id = p.Id + tail;
                PartAttachment? attachment = parentInstance is null ? null : p.At switch
                {
                    DesignSocket.Bottom => new(parentInstance, AttachmentSocket.Bottom, AttachmentSocket.Top),
                    DesignSocket.Top => new(parentInstance, AttachmentSocket.Top, AttachmentSocket.Bottom),
                    _ => new(parentInstance, AttachmentSocket.Surface, AttachmentSocket.Surface) { Angle = (p.Angle + 360.0 * (k - 1) / count) * Math.PI / 180, Height = p.Height },
                };
                instances.Add(new(id, p.Part, attachment)); nodeOf[id] = p.Id;
                if (!copies.TryGetValue(p.Id, out var list)) copies[p.Id] = list = []; list.Add(id);
                foreach (var child in byParent[p.Id]) Expand(child, id, tail);
            }
        }
        Expand(tree.First(p => p.Parent is null), null, "");
        if (instances.Count > CraftAssembly.MaxParts) { Error("too-many-parts", $"This craft has more than {CraftAssembly.MaxParts} parts. Something has to go."); return Result(null, null, [], nodeOf); }

        // Engines drink from every tank they can reach without crossing a separator.
        var instanceOf = instances.ToDictionary(p => p.Id, StringComparer.Ordinal);
        PartDefinition Def(string instance) => definitions[nodeOf[instance]];
        var segment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in instances) segment[p.Id] = p.Attachment is null || Def(p.Id).IsSeparator ? p.Id : segment[p.Attachment.ParentInstanceId];
        var tanks = instances.Where(p => Def(p.Id).Kind == PartKind.Tank).ToLookup(p => segment[p.Id], p => p.Id, StringComparer.Ordinal);
        var groups = instances.Where(p => Def(p.Id).HasEngine).Select(p => new EngineGroupDefinition(p.Id, [new(p.Id, Def(p.Id).IsSolid ? [p.Id] : tanks[segment[p.Id]].ToArray())])).ToArray();

        // Staging.
        var stages = design.Stages ?? AutoStage(tree, definitions);
        var staged = new HashSet<string>(StringComparer.Ordinal); var definitionsOfStages = new List<StageDefinition>();
        for (int i = 0; i < stages.Count; i++)
        {
            var cut = new List<string>(); var arm = new List<string>(); var deploy = new List<string>();
            foreach (string item in stages[i])
            {
                if (!copies.TryGetValue(item, out var ids)) { if (design.Find(item) is null) Warn("stage-unknown", "A stage still lists a part that is no longer on the craft."); continue; }
                var d = definitions[item];
                if (!CanStage(d)) { Warn("stage-useless", $"{d.Name} does nothing when staged.", item); continue; }
                if (!staged.Add(item)) { Warn("stage-duplicate", $"{d.Name} is in more than one stage; only the first counts.", item); continue; }
                (d.IsSeparator ? cut : d.HasEngine ? arm : deploy).AddRange(ids);
            }
            cut.RemoveAll(id => instanceOf[id].Attachment is null);
            if (cut.Count + arm.Count + deploy.Count == 0) { if (design.Stages is not null) Warn("stage-empty", "One stage is empty and will be skipped."); continue; }
            definitionsOfStages.Add(new($"stage-{i + 1}", cut, arm) { DeployInstanceIds = deploy.Count > 0 ? deploy : null });
        }
        foreach (var p in tree.Where(p => CanStage(definitions[p.Id]) && !staged.Contains(p.Id)))
        {
            var d = definitions[p.Id];
            Warn("not-staged", d.HasEngine ? $"{d.Name} is not in any stage, so it is live from the moment you launch." : $"{d.Name} is not in any stage, so it will never fire.", p.Id);
        }

        CraftAssembly assembly; var blueprint = new CraftBlueprint(3, tree.Select(p => definitions[p.Id]).DistinctBy(d => d.Id).ToArray(), instances, groups, definitionsOfStages);
        try { assembly = CraftAssembly.Compile(blueprint); }
        catch (InvalidDataException ex) { Error("invalid", "This craft cannot be built: " + ex.Message); return Result(null, null, stages, nodeOf); }
        Review(assembly, tree, definitions, nodeOf, stages, surfaceGravity, air, issues);
        return Result(assembly.Blueprint, assembly, stages, nodeOf);
    }

    /// <summary>The parts that are installed and hang together, described from the pod the player flies, and what is wrong with the rest.</summary>
    private static (DesignPart[] Tree, Dictionary<string, PartDefinition> Definitions)? Resolve(CraftDesign design, IPartSource parts, List<DesignIssue> issues)
    {
        void Error(string code, string message, string? id = null) => issues.Add(new(IssueSeverity.Error, code, message, id));
        // Resolve definitions and the tree, keeping every part that is still usable.
        var definitions = new Dictionary<string, PartDefinition>(StringComparer.Ordinal);
        foreach (var p in design.Parts)
            if (parts.Find(p.Part) is not { } d) Error("missing-part", $"This craft uses \"{p.Part}\", which is not installed.", p.Id);
            else if (string.IsNullOrWhiteSpace(p.Id) || !definitions.TryAdd(p.Id, d)) Error("duplicate-id", $"Two parts are both called \"{p.Id}\".", p.Id);
        var root = design.Parts.FirstOrDefault(p => p.Parent is null && definitions.ContainsKey(p.Id));
        if (root is null) { Error("no-root", "No part is the starting point of this craft."); return null; }
        foreach (var loose in design.Parts.Where(p => p.Parent is null && p != root)) Error("loose", $"{Name(loose.Id)} is not attached to anything.", loose.Id);
        string Name(string id) => definitions.TryGetValue(id, out var d) ? d.Name : id;

        var nodes = new List<DesignPart> { root }; var kept = new HashSet<string>(StringComparer.Ordinal) { root.Id };
        var ports = new HashSet<(string, DesignSocket)>();
        for (int i = 0; i < nodes.Count; i++)
            foreach (var p in design.Parts.Where(p => p.Parent == nodes[i].Id && definitions.ContainsKey(p.Id)))
            {
                if (!kept.Add(p.Id)) continue;
                if (WhyNot(definitions[p.Id], definitions[nodes[i].Id], p.At, p.Height) is { } reason) { Error("attachment", reason, p.Id); continue; }
                if (p.At != DesignSocket.Side)
                {
                    var above = nodes[i];
                    bool taken = !ports.Add((above.Id, p.At)) || (above.Parent is not null && above.At != DesignSocket.Side && above.At != p.At);
                    if (taken) { Error("occupied", $"Something is already attached to the {(p.At == DesignSocket.Top ? "top" : "bottom")} of {Name(above.Id)}.", p.Id); continue; }
                    if (p.Symmetry != 1) Error("symmetry", $"{Name(p.Id)} is stacked, so it cannot be copied around the craft.", p.Id);
                }
                else if (p.Symmetry is not (1 or 2 or 3 or 4 or 6 or 8)) { Error("symmetry", $"{Name(p.Id)} uses {p.Symmetry}-fold symmetry; choose 1, 2, 3, 4, 6 or 8.", p.Id); continue; }
                nodes.Add(p);
            }
        foreach (var p in design.Parts.Where(p => p.Parent is not null && !kept.Contains(p.Id) && definitions.ContainsKey(p.Id)))
            Error("loose", $"{Name(p.Id)} is not attached to the rest of the craft.", p.Id);

        // The piece that keeps flying after a separation is the one holding the root, so root the tree at a pod.
        var tree = nodes.ToArray();
        var command = tree.Where(p => definitions[p.Id].IsCommand).OrderByDescending(p => PartRules.Crew(definitions[p.Id]) > 0).FirstOrDefault(p => OnMainStack(tree, p));
        if (command is not null) tree = Reroot(tree, command.Id)!;
        else if (tree.Any(p => definitions[p.Id].IsCommand)) Error("command-on-side", "Put at least one command pod or probe core in the main stack; side-mounted ones cannot fly the craft.");
        else Error("no-command", "Nobody is flying this. Add a command pod or a probe core.");
        return (tree, definitions);
    }

    /// <summary>Automatic staging of whatever part of a design can be built.</summary>
    internal static IReadOnlyList<IReadOnlyList<string>> AutoStage(CraftDesign design, IPartSource parts) =>
        Resolve(design, parts, []) is var (tree, definitions) ? AutoStage(tree, definitions) : [];

    /// <summary>Reason a part cannot go on a parent's socket, or null when it can. Does not know whether the socket is free.</summary>
    public static string? WhyNot(PartDefinition child, PartDefinition parent, DesignSocket at, double height = double.NaN)
    {
        if (at == DesignSocket.Side)
        {
            if (!PartRules.CanMountOnSide(child)) return $"{child.Name} only fits at the end of a stack.";
            if (!PartRules.AcceptsSideParts(parent)) return $"Nothing can be fixed to the side of {parent.Name}.";
            if (child.Kind == PartKind.RadialDecoupler && parent.Kind == PartKind.RadialDecoupler) return "A side separator cannot hang from another side separator.";
            // A separator holds its load at any height a craft can have; a wall only where there is wall.
            var (low, high) = parent.Kind == PartKind.RadialDecoupler ? (-MaxReach, MaxReach) : (0, PartDimensions.Height(parent));
            if (height < low - 1e-9 || height > high + 1e-9) return $"{child.Name} is mounted beyond the end of {parent.Name}.";
            return null;
        }
        if (!PartRules.CanStack(child)) return $"{child.Name} mounts on the side of something, not at the end of a stack.";
        if (!PartRules.CanStack(parent)) return $"Nothing can be stacked on {parent.Name}.";
        bool onTop = at == DesignSocket.Top; var (upper, lower) = onTop ? (child, parent) : (parent, child);
        if (!PartRules.HasPort(lower, true)) return onTop ? $"Nothing fits on top of {parent.Name}." : $"{child.Name} only fits at the top of a stack.";
        if (upper.Bottom != lower.Top) return $"{child.Name} is size {(onTop ? child.Bottom : child.Top)} and that end of {parent.Name} is size {(onTop ? parent.Top : parent.Bottom)}. An adapter joins them.";
        if (upper.Kind == PartKind.Engine && lower.Kind is not (PartKind.Decoupler or PartKind.Fairing)) return $"{lower.Name} would sit in the exhaust of {upper.Name}. Put a separator between them.";
        return null;
    }

    private const double MaxReach = 1000;

    public static bool CanStage(PartDefinition d) => d.IsSeparator || d.HasEngine || d.Parachute is not null || d.Fairing is not null;

    private static bool OnMainStack(DesignPart[] tree, DesignPart p)
    {
        for (var c = p; c.Parent is not null; c = tree.First(x => x.Id == c.Parent)) if (c.At == DesignSocket.Side) return false;
        return true;
    }

    /// <summary>The same craft described from another part; null when that part is on a side branch.</summary>
    internal static DesignPart[]? Reroot(IReadOnlyList<DesignPart> tree, string id)
    {
        // A damaged craft may hold two parts of one name, a parent that is gone, or a ring.
        var map = new Dictionary<string, DesignPart>(StringComparer.Ordinal); foreach (var p in tree) map.TryAdd(p.Id, p);
        if (!map.TryGetValue(id, out var node)) return null;
        string? parent = null; var at = DesignSocket.Bottom; var changed = new Dictionary<string, DesignPart>(StringComparer.Ordinal);
        while (true)
        {
            if (node.Parent is not null && (node.At == DesignSocket.Side || !map.ContainsKey(node.Parent) || changed.ContainsKey(node.Id))) return null;
            changed[node.Id] = node with { Parent = parent, At = parent is null ? DesignSocket.Bottom : at, Angle = 0, Height = 0, Symmetry = 1 };
            if (node.Parent is null) break;
            // If I hung from my parent's bottom, my parent now stands on my top.
            at = node.At == DesignSocket.Bottom ? DesignSocket.Top : DesignSocket.Bottom; parent = node.Id; node = map[node.Parent];
        }
        return tree.Select(p => ReferenceEquals(map[p.Id], p) ? changed.GetValueOrDefault(p.Id, p) : p).OrderBy(p => p.Parent is null ? 0 : 1).ToArray();
    }

    /// <summary>A sensible firing order: light the bottom, drop side boosters as they run dry, separate and light
    /// the next stage up, shed the fairing before its payload is let go, parachutes last. A side booster with stages or boosters
    /// of its own goes through them by the same rules while the middle burns.</summary>
    private static IReadOnlyList<IReadOnlyList<string>> AutoStage(IReadOnlyList<DesignPart> tree, IReadOnlyDictionary<string, PartDefinition> definitions)
    {
        var segment = new Dictionary<string, string>(StringComparer.Ordinal);
        string SegmentOf(DesignPart p) => segment.TryGetValue(p.Id, out var s) ? s : segment[p.Id] = p.Parent is null || definitions[p.Id].IsSeparator ? p.Id : SegmentOf(tree.First(x => x.Id == p.Parent));
        foreach (var p in tree) SegmentOf(p);
        IEnumerable<DesignPart> In(string s) => tree.Where(p => segment[p.Id] == s);
        IEnumerable<DesignPart> Below(string s) => tree.Where(p => p.Parent is not null && definitions[p.Id].IsSeparator && segment[p.Parent] == s);
        bool Drives(string s) => In(s).Any(p => definitions[p.Id].HasEngine) || Below(s).Any(b => Drives(b.Id));
        double BurnTime(string s) { double fuel = 0, flow = 0; foreach (var p in In(s)) { var d = definitions[p.Id]; fuel += d.FuelKg; if (d.HasEngine) flow += d.ThrustNewtons / d.ExhaustVelocity; } return flow > 0 ? fuel / flow : double.PositiveInfinity; }
        IEnumerable<string> Engines(string s) => In(s).Where(p => definitions[p.Id].HasEngine).Select(p => p.Id);
        IEnumerable<string> Shrouds(string s, DesignPart[] stacked) => stacked.SelectMany(b => In(b.Id)).Concat(stacked.Length > 0 ? In(s) : []).Where(p => definitions[p.Id].Fairing is not null).Select(p => p.Id);
        // Pieces without engines, from the outside in.
        IEnumerable<string> Carried(string s) => Below(s).Where(b => !Drives(b.Id)).SelectMany(b => Carried(b.Id).Append(b.Id));

        var stages = new List<List<string>>(); var late = new List<string>(); bool Listed(string id) => stages.Any(x => x.Contains(id));

        // The side boosters of a segment that lights now: what burns at once joins that stage, the rest follows in the order in which things run dry.
        double Boosters(string s, double lit, List<string> fire, List<(double At, List<string> Stage)> then)
        {
            var found = new List<(double Dry, string Id, List<(double, List<string>)> Then)>();
            foreach (var b in Below(s).Where(b => b.At == DesignSocket.Side && Drives(b.Id)))
            {
                var own = new List<(double, List<string>)>(); double dry = Burn(b.Id, lit, fire, own); own.Add((dry, [.. Carried(b.Id).Prepend(b.Id)])); found.Add((dry, b.Id, own));
            }
            foreach (var b in found.OrderBy(b => b.Dry).ThenBy(b => b.Id, StringComparer.Ordinal)) then.AddRange(b.Then);
            return found.Select(b => b.Dry).Append(lit).Max();
        }
        // One booster from the moment it lights; the answer is when nothing on it burns anymore.
        double Burn(string s, double lit, List<string> fire, List<(double At, List<string> Stage)> then)
        {
            var stacked = Below(s).Where(b => b.At != DesignSocket.Side && Drives(b.Id)).ToArray();
            if (stacked.Length > 0)
            {
                double start = lit; foreach (var b in stacked) lit = Math.Max(lit, Burn(b.Id, start, fire, then));
                var shrouds = Shrouds(s, stacked).Where(id => !then.Any(t => t.Stage.Contains(id))).ToList(); if (shrouds.Count > 0) then.Add((lit, shrouds));
                fire = [.. stacked.SelectMany(b => Carried(b.Id).Prepend(b.Id))]; then.Add((lit, fire));
            }
            fire.AddRange(Engines(s)); double dry = Boosters(s, lit, fire, then);
            return Engines(s).Any() ? Math.Max(dry, lit + BurnTime(s)) : dry;
        }
        void Emit(string s)
        {
            var below = Below(s).ToArray(); var stacked = below.Where(b => b.At != DesignSocket.Side && Drives(b.Id)).ToArray();
            foreach (var b in stacked) Emit(b.Id);
            var fire = new List<string>(stacked.Select(b => b.Id)); fire.AddRange(Engines(s)); var then = new List<(double At, List<string> Stage)>(); Boosters(s, 0, fire, then);
            // Carried pieces without engines (a lander's descent module, a heat shield) are let go by hand order at the end.
            late.AddRange(Carried(s));
            var shrouds = Shrouds(s, stacked).Where(id => !Listed(id)).ToList(); if (shrouds.Count > 0) stages.Add(shrouds);
            if (fire.Count > 0) stages.Add(fire);
            stages.AddRange(then.OrderBy(t => t.At).Select(t => t.Stage));
        }
        string root = tree.First(p => p.Parent is null).Id; Emit(root);
        var fairings = tree.Where(p => definitions[p.Id].Fairing is not null && !Listed(p.Id)).Select(p => p.Id).ToList(); if (fairings.Count > 0) stages.Add(fairings);
        foreach (string id in late) stages.Add([id]);
        var chutes = tree.Where(p => definitions[p.Id].Parachute is not null).Select(p => p.Id).ToList(); if (chutes.Count > 0) stages.Add(chutes);
        return stages;
    }

    /// <summary>Advice that needs the finished geometry.</summary>
    private static void Review(CraftAssembly a, DesignPart[] tree, Dictionary<string, PartDefinition> definitions, Dictionary<string, string> nodeOf,
        IReadOnlyList<IReadOnlyList<string>> stages, double gravity, AscentAir? air, List<DesignIssue> issues)
    {
        void Add(IssueSeverity s, string code, string message, string? id = null) => issues.Add(new(s, code, message, id));
        var defs = tree.Select(p => definitions[p.Id]).ToArray();
        if (!defs.Any(d => d.HasEngine)) Add(IssueSeverity.Warning, "no-engine", "There is no engine, which makes the launch rather short.");
        foreach (var g in a.Blueprint.EngineGroups.Where(g => g.Feeds.All(f => f.TankInstanceIds.Count == 0)))
            Add(IssueSeverity.Warning, "no-fuel", $"{definitions[nodeOf[g.Id]].Name} has no tank it can draw from. Fuel does not cross separators.", nodeOf[g.Id]);
        foreach (var p in tree.Where(p => definitions[p.Id].IsSeparator && p.Parent is not null && !tree.Any(c => c.Parent == p.Id)))
            Add(IssueSeverity.Info, "separator-empty", $"{definitions[p.Id].Name} has nothing on its far side.", p.Id);
        if (defs.All(d => PartRules.Crew(d) == 0) && defs.Any(d => d.Command is { IdleWatts: > 0 }) && defs.All(d => d.Solar is null) &&
            defs.Sum(d => d.GeneratorWatts) < defs.Sum(d => d.Command?.IdleWatts ?? 0))
        {
            double joules = defs.Sum(d => d.ChargeJoules), watts = defs.Sum(d => d.Command?.IdleWatts ?? 0) - defs.Sum(d => d.GeneratorWatts);
            Add(IssueSeverity.Info, "battery-only", $"No solar panels: the probe core sleeps for good after about {joules / watts / 3600:N1} hours.");
        }
        if (defs.Any(d => PartRules.Crew(d) > 0) && defs.All(d => d.Parachute is null)) Add(IssueSeverity.Info, "no-parachute", "There are people aboard and no parachute. They have noticed.");

        for (int i = 1; i < a.Blueprint.Parts.Count; i++)
        {
            if (a.HeldAt(a.Blueprint.Parts[i].Id) is not { } joint || joint.GuestPortId != a.Blueprint.Parts[i].Id) continue;
            int[] leaving = Enumerable.Range(i, a.Blueprint.Parts.Count - i).Where(x => IsUnder(a, a.Blueprint.Parts[x].Id, joint.GuestPortId)).ToArray();
            string? seat = leaving.Select(a.DefinitionAt).Where(d => d.IsCommand).OrderByDescending(PartRules.Crew).FirstOrDefault()?.Name; int rest = leaving.Length - 1; bool one = rest == 1, above = a.Blueprint.Parts[i].Attachment!.ParentSocket == AttachmentSocket.Top;
            string what = rest == 0 ? $"The {(above ? "upper" : "lower")} one" : $"The {(one ? "part" : $"{rest} parts")} {(above ? "above" : "below")} them";
            Add(IssueSeverity.Info, "ports-joined", "These two docking ports can let go of each other in flight. " + (seat is null
                ? $"{what} would then drift off. Nobody can fly that: there is no pod and no probe core." : $"{what} then {(one ? "flies on its" : "fly on their")} own, with {seat}."), nodeOf[joint.GuestPortId]);
        }

        var plan = StagePlanner.Plan(a, gravity);
        if (plan.FirstOrDefault(s => s.ThrustSeaLevel > 0) is { } first && first.TwrSeaLevel < 1)
            Add(IssueSeverity.Warning, "too-heavy", $"Launch thrust-to-weight is {first.TwrSeaLevel:N2}. Below 1 it burns fuel and stays on the pad.");
        for (int i = 0; i < a.Blueprint.Stages.Count - 1; i++)
            if (a.Blueprint.Stages[i].SeparatorInstanceIds.Count > 0 && a.Blueprint.Stages[i].ArmEngineGroupIds.Count == 0 &&
                a.Blueprint.Stages.Skip(i + 1).SelectMany(s => s.ArmEngineGroupIds).Any(e => a.Blueprint.Stages[i].SeparatorInstanceIds.Any(c => IsUnder(a, e, c))))
                Add(IssueSeverity.Warning, "stage-order", $"Stage {a.Blueprint.Stages.Count - 1 - i} drops an engine that a later stage is meant to light.");
        if (AscentStability.Of(a, gravity, air) is { Manner: not AscentManner.Steady } nose) Balance(a, nose, nodeOf, Add);
        var aero = new AeroGeometry(a);
        foreach (var (x, y) in Overlaps(a).Select(o => (nodeOf[a.Blueprint.Parts[o.A].Id], nodeOf[a.Blueprint.Parts[o.B].Id])).Distinct().Take(4))
            Add(IssueSeverity.Warning, "overlap", $"{definitions[x].Name} overlaps {definitions[y].Name}.", x);
        foreach (var f in a.Blueprint.Parts.Where(p => definitions[nodeOf[p.Id]].Fairing is not null))
            if (aero.Protruding(a.IndexOf(f.Id)) is { } stick) Add(IssueSeverity.Warning, "fairing-too-small", $"{definitions[nodeOf[a.Blueprint.Parts[stick].Id]].Name} does not fit inside the fairing.", nodeOf[f.Id]);
    }

    private static void Balance(CraftAssembly a, AscentStability nose, Dictionary<string, string> nodeOf, Action<IssueSeverity, string, string, string?> add)
    {
        var stages = a.Blueprint.Stages;
        // Whatever left before that moment took its fins along, so the advice belongs to the stage that is flying then.
        bool later = nose.Stage >= 0 && stages.Take(nose.Stage).Any(s => s.ArmEngineGroupIds.Count > 0);
        string? engine = nose.Stage < 0 ? null : stages[nose.Stage].ArmEngineGroupIds.Select(id => nodeOf[id]).FirstOrDefault();
        string number = $"stage {stages.Count - 1 - nose.Stage}";
        if (nose.Manner == AscentManner.Steered)
            add(IssueSeverity.Info, "nose-heavy", $"The air pushes the nose aside{(later ? " in " + number : "")}. The engines can hold it; steer gently and do not "
                + "throttle back low down.", engine);
        else if (later)
            add(IssueSeverity.Warning, "unstable", $"Once {number} flies on its own, a small slip in thick air turns it around. Give that stage fins too, or stage higher up.", engine);
        else
            add(IssueSeverity.Warning, "unstable", "A small slip in thick air turns it around: the centre of pressure is ahead of the centre of mass. Larger fins at "
                + "the bottom fix that.", engine);
    }

    private static bool IsUnder(CraftAssembly a, string part, string ancestor)
    { int stop = a.IndexOf(ancestor); for (int i = a.IndexOf(part); i >= 0; i = a.ParentOf(i)) if (i == stop) return true; return false; }

    /// <summary>Body parts whose cylinders intersect and that are not directly joined.</summary>
    private static IEnumerable<(int A, int B)> Overlaps(CraftAssembly a)
    {
        int n = a.Blueprint.Parts.Count;
        for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++)
        {
            var (x, y) = (a.DefinitionAt(i), a.DefinitionAt(j));
            if (a.ParentOf(j) == i || a.ParentOf(i) == j || PartDimensions.IsSurfacePart(x) || PartDimensions.IsSurfacePart(y) || x.Kind == PartKind.RadialDecoupler || y.Kind == PartKind.RadialDecoupler) continue;
            var (p, q) = (a.Poses[i].Position, a.Poses[j].Position);
            if (p.Y + PartDimensions.Height(x) <= q.Y + .01 || q.Y + PartDimensions.Height(y) <= p.Y + .01) continue;
            double dx = p.X - q.X, dz = p.Z - q.Z;
            if (Math.Sqrt(dx * dx + dz * dz) < PartDimensions.Radius(x) + PartDimensions.Radius(y) - .01) yield return (i, j);
        }
    }
}
