using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;

namespace Game.Craft;

/// <summary>Where the player wants to put something. Angle in degrees and height in metres matter only for side mounts.</summary>
public sealed record Placement(string? Parent, DesignSocket At = DesignSocket.Bottom, double Angle = 0, double Height = 0, int Symmetry = 1);

/// <param name="Id">The node added or changed, for selecting it.</param>
/// <param name="Message">Why it was refused, in words for the player; empty on success.</param>
public sealed record EditResult(bool Ok, string Message = "", string? Id = null);

/// <summary>A free stack end, for snapping: position and direction are in craft metres.</summary>
public sealed record OpenPort(string PartId, string InstanceId, DesignSocket Socket, PartSize Size, Vec3d Position, Vec3d Outward);

/// <summary>Summary for the hangar's side panel.</summary>
public sealed record CraftStats(double MassKg, double DryMassKg, double Cost, int PartCount, double HeightMeters, double WidthMeters,
    int Crew, double ChargeJoules, double MonopropellantKg, Vec3d CenterOfMass, Vec3d CenterOfPressure, double StabilityMarginMeters,
    double LaunchTwr, double DeltaVSeaLevel, double DeltaVVacuum, IReadOnlyList<StageStats> Stages);

/// <summary>
/// An editing session on one <see cref="CraftDesign"/>. Every operation either replaces <see cref="Design"/> and
/// can be undone, or leaves it alone and says why. Nothing here throws for ordinary mistakes.
/// </summary>
public sealed partial class CraftEditor
{
    private readonly IPartSource _parts; private readonly List<CraftDesign> _undo = [], _redo = [];
    private CompiledDesign? _compiled; private CraftStats? _stats; private AscentStability? _ascent; private DesignPart[]? _missing;

    /// <param name="air">What there is to fly through where it is launched; Terra's when not given.</param>
    public CraftEditor(IPartSource parts, CraftDesign? design = null, double surfaceGravity = 9.80665, AscentAir? air = null)
    { _parts = parts; Design = design ?? CraftDesign.Empty(); SurfaceGravity = surfaceGravity; Air = air; }

    public CraftDesign Design { get; private set; }
    public double SurfaceGravity { get; }
    public AscentAir? Air { get; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// <summary>Checked and expanded form of the current design, computed when first asked for.</summary>
    public CompiledDesign Compiled => _compiled ??= DesignCompiler.Compile(Design, _parts, SurfaceGravity, Air);
    public IReadOnlyList<DesignIssue> Issues => Compiled.Issues;
    /// <summary>Null until there is something that can be measured.</summary>
    public CraftStats? Stats => _stats ??= Compiled.Assembly is { } a ? Measure(a, SurfaceGravity) : null;

    /// <summary>The number the flight display gives a stage: it counts down to 0 for the last one. Null for an empty stage, which flight leaves out.</summary>
    public int? StageNumber(int index) => Stages[index].Count == 0 ? null : Stages.Skip(index + 1).Count(s => s.Count > 0);

    /// <summary>How it keeps its nose forward in the air; null when it does not get that far.</summary>
    public AscentStability? Ascent => _ascent ??= Compiled.Assembly is { } a ? AscentStability.Of(a, SurfaceGravity, Air) : null;

    private void Set(CraftDesign design) { Design = design; _compiled = null; _stats = null; _ascent = null; _missing = null; }
    /// <summary>What changes nothing is no step to undo, and leaves what can be redone alone.</summary>
    private EditResult Commit(CraftDesign design, string? id = null)
    {
        bool same = design.Name == Design.Name && design.Description == Design.Description && (ReferenceEquals(design.Parts, Design.Parts) || design.Parts.SequenceEqual(Design.Parts))
            && (design.Stages is null ? Design.Stages is null : Design.Stages is not null && Alike(design.Stages, Design.Stages));
        if (!same) { _undo.Add(Design); _redo.Clear(); Set(design); }
        return new(true, "", id);
    }
    private static bool Alike(IReadOnlyList<IReadOnlyList<string>> a, IReadOnlyList<IReadOnlyList<string>> b) => a.Count == b.Count && a.Zip(b).All(s => s.First.SequenceEqual(s.Second));
    /// <summary>Stages in a new order. If it is the order there is, automatic staging stays automatic.</summary>
    private EditResult Restaged(IEnumerable<IReadOnlyList<string>> stages, string? id = null)
    {
        var next = stages.ToArray(); return Alike(next, Stages) ? new(true, "", id) : Commit(Design with { Stages = next }, id);
    }
    private static EditResult Refuse(string why) => new(false, why);
    public bool Undo() { if (_undo.Count == 0) return false; _redo.Add(Design); Set(_undo[^1]); _undo.RemoveAt(_undo.Count - 1); return true; }
    public bool Redo() { if (_redo.Count == 0) return false; _undo.Add(Design); Set(_redo[^1]); _redo.RemoveAt(_redo.Count - 1); return true; }

    // ---- parts ---------------------------------------------------------

    /// <summary>Adds one catalog part. The first part of a craft needs no parent.</summary>
    public EditResult Add(string partId, Placement? where = null) => Attach([new(partId, partId)], where ?? new(null));

    /// <summary>Attaches a branch taken from <see cref="CraftDesign.Branch"/> (a copy, a saved subassembly, or
    /// something just removed). Ids that are already in use are renamed.</summary>
    public EditResult Attach(IReadOnlyList<DesignPart> branch, Placement where)
    {
        if (branch.Count == 0) return Refuse("There is nothing to attach.");
        if ((Check(branch[0].Part, where, null) ?? TooMany(branch, where)) is { } why) return Refuse(why);
        var design = Joined(branch, where, out string id);
        return Commit(design, id);
    }

    private CraftDesign Joined(IReadOnlyList<DesignPart> branch, Placement where, out string id)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal); var used = Design.Parts.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var p in branch) { string name = Unused(p.Id, used); used.Add(name); names[p.Id] = name; }
        var added = branch.Select((p, i) => i == 0 ? Placed(p with { Id = names[p.Id] }, where) : p with { Id = names[p.Id], Parent = p.Parent is not null && names.TryGetValue(p.Parent, out var q) ? q : names[branch[0].Id] }).ToArray();
        var design = Design with { Parts = [.. Design.Parts, .. added] };
        foreach (var p in added) design = Restage(design, p.Id);
        id = added[0].Id; return design;
    }

    /// <summary>Removes a part and everything attached to it.</summary>
    public EditResult Remove(string id)
    {
        if (Design.Find(id) is null) return Refuse("That part is not on this craft.");
        var branch = Design.Branch(id).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        return Commit(Design with
        {
            Parts = Design.Parts.Where(p => !branch.Contains(p.Id)).ToArray(),
            Stages = Design.Stages?.Select(s => (IReadOnlyList<string>)s.Where(p => !branch.Contains(p)).ToArray()).Where(s => s.Count > 0).ToArray(),
        });
    }

    /// <summary>Moves a part, with everything attached to it, to a new place. Also how angle, height and symmetry are changed.</summary>
    public EditResult Move(string id, Placement where)
    {
        if (Design.Find(id) is not { } part) return Refuse("That part is not on this craft.");
        if (part.Parent is null) return Refuse("Everything hangs from this part. Choose another root first, then move it.");
        if (where.Parent is not null && Design.Branch(id).Any(p => p.Id == where.Parent)) return Refuse("A part cannot be attached to itself.");
        if (Check(part.Part, where, id) is { } why) return Refuse(why);
        var moved = Design.Parts.Select(p => p.Id == id ? Placed(p, where) : p).ToArray();
        return TooMany(Built(moved), Built(Design.Parts)) is { } many ? Refuse(many) : Commit(Design with { Parts = moved }, id);
    }

    /// <summary>The part whose copies decide how often another is there: the part itself or, for what a side separator holds, the separator.</summary>
    public DesignPart? Copied(string id) => Design.Find(id) is not { } p ? null : p is { At: DesignSocket.Side, Parent: { } on } && Definition(on)?.Kind == PartKind.RadialDecoupler ? Design.Find(on) : p;

    public EditResult SetSymmetry(string id, int copies)
    {
        if (Copied(id) is not { } p) return Refuse("That part is not on this craft.");
        var result = Move(p.Id, new(p.Parent, p.At, p.Angle, p.Height, copies)); return result.Ok ? result with { Id = id } : result;
    }

    /// <summary>Exchanges a part for another that fits the same connections, keeping what is attached to it.</summary>
    public EditResult Replace(string id, string partId)
    {
        if (Design.Find(id) is not { } part) return Refuse("That part is not on this craft.");
        if (_parts.Find(partId) is not { } next) return Refuse($"\"{partId}\" is not installed.");
        if (part.Parent is not null && Definition(part.Parent) is { } parent && DesignCompiler.WhyNot(next, parent, part.At, part.Height) is { } a) return Refuse(a);
        foreach (var child in Design.Parts.Where(p => p.Parent == id))
            if (Definition(child.Id) is { } c && DesignCompiler.WhyNot(c, next, child.At, child.Height) is { } b) return Refuse(b);
        return Commit(Restage(Design with { Parts = Design.Parts.Select(p => p.Id == id ? p with { Part = partId } : p).ToArray() }, id), id);
    }

    /// <summary>Parts that are not installed, most likely because their mod is not in use. There is nothing of them to show or to take hold of.</summary>
    public IReadOnlyList<DesignPart> Missing => _missing ??= Design.Parts.Where(p => _parts.Find(p.Part) is null).ToArray();

    /// <summary>Takes out every part that is not installed and closes the gaps in a stack where the ends fit. What hung from one and fits nowhere else goes with it.</summary>
    public EditResult TakeOutMissing()
    {
        var gone = Missing.Select(p => p.Id).ToHashSet(StringComparer.Ordinal); if (gone.Count == 0) return Refuse("Every part of this craft is installed.");
        var left = Design with { Parts = Design.Parts.Where(p => _parts.Find(p.Part) is not null).ToArray() }; var loose = left.Parts.Where(p => p.Parent is not null && gone.Contains(p.Parent)).ToArray();
        // Without its first part, the piece with the pod carries on, or else the largest. A fin cannot carry anything.
        int Command(DesignPart p) => left.Branch(p.Id).Any(q => _parts.Find(q.Part)!.IsCommand) ? 1 : 0;
        var root = left.Root ?? loose.Where(p => PartRules.CanStack(_parts.Find(p.Part)!)).OrderByDescending(Command).ThenByDescending(p => left.Branch(p.Id).Count).FirstOrDefault();
        var joined = new Dictionary<string, DesignPart>(StringComparer.Ordinal); if (root is not null && root.Parent is not null) joined[root.Id] = root with { Parent = null, At = DesignSocket.Bottom, Angle = 0, Height = 0, Symmetry = 1 };
        foreach (var p in loose)
        {
            // Through everything that is gone, as long as it leads on in the same direction.
            string? onto = p.Parent; bool straight = p.At != DesignSocket.Side;
            for (int steps = gone.Count; onto is not null && gone.Contains(onto) && steps-- > 0;) { var between = Design.Find(onto)!; straight &= between.Parent is null || between.At == p.At; onto = between.Parent; }
            // Where the first part was, its upper and its lower neighbour meet.
            if (onto is null && root is { Parent: not null } && p != root && root.At != DesignSocket.Side && root.At != p.At) onto = root.Id;
            if (straight && p != root && left.Find(onto) is { } above && DesignCompiler.WhyNot(_parts.Find(p.Part)!, _parts.Find(above.Part)!, p.At) is null) joined[p.Id] = p with { Parent = onto };
        }
        left = left with { Parts = left.Parts.Select(p => joined.GetValueOrDefault(p.Id, p)).ToArray() }; var kept = root is null ? [] : left.Branch(root.Id).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        return Commit(left with
        {
            Parts = left.Parts.Where(p => kept.Contains(p.Id)).ToArray(),
            Stages = left.Stages?.Select(s => (IReadOnlyList<string>)s.Where(kept.Contains).ToArray()).Where(s => s.Count > 0).ToArray(),
        });
    }

    /// <summary>Makes another part of the main stack the one everything hangs from. The craft does not change shape.</summary>
    public EditResult Reroot(string id)
    {
        if (Design.Find(id) is null) return Refuse("That part is not on this craft.");
        return DesignCompiler.Reroot(Design.Parts, id) is { } parts ? Commit(Design with { Parts = parts }, id) : Refuse("Only a part of the main stack can be the root.");
    }

    public void Rename(string name, string? description = null) => Commit(Design with { Name = string.IsNullOrWhiteSpace(name) ? Design.Name : name.Trim(), Description = description ?? Design.Description });

    /// <summary>Why a part cannot go somewhere, or null when it can. Cheap enough to call while dragging.</summary>
    public string? Check(string partId, Placement where, string? moving = null)
    {
        if (_parts.Find(partId) is not { } part) return $"\"{partId}\" is not installed.";
        if (where.Parent is null) return Design.Parts.Count == 0 ? null : "Attach it to something on the craft.";
        if (Design.Find(where.Parent) is not { } parent || Definition(parent.Id) is not { } onto) return "That part is not on this craft.";
        if (where.At == DesignSocket.Side)
        {
            if (where.Symmetry is not (1 or 2 or 3 or 4 or 6 or 8)) return "Choose 1, 2, 3, 4, 6 or 8 copies.";
            return DesignCompiler.WhyNot(part, onto, where.At, where.Height);
        }
        if (Design.Parts.Any(p => p.Id != moving && p.Parent == parent.Id && p.At == where.At) || (parent.Parent is not null && parent.At != DesignSocket.Side && parent.At != where.At))
            return $"Something is already attached to the {(where.At == DesignSocket.Top ? "top" : "bottom")} of {onto.Name}.";
        return DesignCompiler.WhyNot(part, onto, where.At);
    }

    /// <summary>Why a branch is more than the craft can take, or null. A craft that cannot be built is not shown either, so it must not come to that.</summary>
    private string? TooMany(IReadOnlyList<DesignPart> branch, Placement where, int before = 0)
    {
        int here = Built(Design.Parts); var first = Placed(branch[0], where); int times = first.At == DesignSocket.Side && first.Parent is not null ? first.Symmetry : 1;
        if (first.Parent is not null) times *= Copies(Design.Parts.ToLookup(p => p.Id, StringComparer.Ordinal), first.Parent);
        return TooMany(here + Built(branch) * times, Math.Max(here, before));
    }
    /// <summary>One that has too many already may still get smaller.</summary>
    private static string? TooMany(int after, int before) => after <= CraftAssembly.MaxParts || after <= before ? null
        : $"That would make more than {CraftAssembly.MaxParts} parts, which is all that one craft can have.";

    /// <summary>How many parts there are once the copies around the middle are counted.</summary>
    private static int Built(IReadOnlyList<DesignPart> parts)
    {
        var known = parts.ToLookup(p => p.Id, StringComparer.Ordinal); int all = 0;
        foreach (var p in parts) all += Copies(known, p.Id); return all;
    }
    /// <summary>How often a part is there: its own copies, times those of everything it hangs from.</summary>
    private static int Copies(ILookup<string, DesignPart> parts, string id)
    {
        int times = 1, steps = parts.Count;
        for (var p = parts[id].FirstOrDefault(); p?.Parent is not null && steps-- > 0; p = parts[p.Parent].FirstOrDefault())
            if (p.At == DesignSocket.Side) times = Math.Min(times * Math.Max(1, p.Symmetry), 10 * CraftAssembly.MaxParts);
        return times;
    }

    private PartDefinition? Definition(string id) => Design.Find(id) is { } p ? _parts.Find(p.Part) : null;
    private DesignPart Placed(DesignPart p, Placement w)
    {
        bool side = w.At == DesignSocket.Side && w.Parent is not null; double angle = side ? (w.Angle % 360 + 360) % 360 : 0;
        // A side separator has one outward face, so symmetry belongs to the separator and not to what it holds.
        bool single = side && Definition(w.Parent!)?.Kind == PartKind.RadialDecoupler;
        return p with { Parent = w.Parent, At = w.Parent is null ? DesignSocket.Bottom : w.At, Angle = single ? 0 : angle, Height = side ? w.Height : 0, Symmetry = side && !single ? w.Symmetry : 1 };
    }
    private static string Unused(string wanted, HashSet<string> used)
    {
        if (!used.Contains(wanted)) return wanted;
        int dash = wanted.LastIndexOf('~'); string stem = dash > 0 && int.TryParse(wanted[(dash + 1)..], out _) ? wanted[..dash] : wanted;
        for (int n = 2; ; n++) if (!used.Contains($"{stem}~{n}")) return $"{stem}~{n}";
    }

    /// <summary>Free stack ends of the current craft. Copies made by symmetry each report their own.</summary>
    public IReadOnlyList<OpenPort> OpenPorts()
    {
        if (Compiled.Assembly is not { } a) return [];
        var taken = new HashSet<(string, AttachmentSocket)>();
        foreach (var p in a.Blueprint.Parts) if (p.Attachment is { ParentSocket: AttachmentSocket.Top or AttachmentSocket.Bottom } at) { taken.Add((at.ParentInstanceId, at.ParentSocket)); taken.Add((p.Id, at.ChildSocket)); }
        var ports = new List<OpenPort>();
        for (int i = 0; i < a.Blueprint.Parts.Count; i++)
        {
            var d = a.DefinitionAt(i); string id = a.Blueprint.Parts[i].Id; var pose = a.Poses[i];
            if (PartRules.HasPort(d, true) && !taken.Contains((id, AttachmentSocket.Top)))
                ports.Add(new(Compiled.NodeOf[id], id, DesignSocket.Top, d.Top, pose.Position + Vec3d.UnitY * PartDimensions.Height(d), Vec3d.UnitY));
            if (PartRules.HasPort(d, false) && !taken.Contains((id, AttachmentSocket.Bottom)))
                ports.Add(new(Compiled.NodeOf[id], id, DesignSocket.Bottom, d.Bottom, pose.Position, -Vec3d.UnitY));
        }
        return ports;
    }

    // ---- staging -------------------------------------------------------

    /// <summary>The staging in effect, whether typed in or automatic.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Stages => Design.Stages ?? Compiled.Stages;

    public EditResult SetStages(IReadOnlyList<IReadOnlyList<string>> stages) =>
        Commit(Design with { Stages = stages.Select(s => (IReadOnlyList<string>)s.ToArray()).ToArray() });
    /// <summary>Goes back to automatic staging, which follows the craft as it changes.</summary>
    public EditResult AutoStage() => Commit(Design with { Stages = null });

    /// <summary>Moves one item into a stage. Index equal to the stage count makes a new last stage.</summary>
    public EditResult MoveToStage(string id, int index)
    {
        if (Definition(id) is not { } d) return Refuse("That part is not on this craft.");
        if (!DesignCompiler.CanStage(d)) return Refuse($"{d.Name} does nothing when staged.");
        if (index >= 0 && index < Stages.Count && Stages[index].Contains(id) && Stages.Count(s => s.Contains(id)) == 1) return new(true, "", id);
        var stages = Stages.Select(s => s.Where(x => x != id).ToList()).ToList(); index = Math.Clamp(index, 0, stages.Count);
        if (index == stages.Count) stages.Add([id]); else stages[index].Add(id);
        return Restaged(stages.Where(s => s.Count > 0), id);
    }

    /// <summary>Gives an item a stage of its own before the one at <paramref name="index"/>.</summary>
    public EditResult InsertStage(string id, int index)
    {
        if (Definition(id) is not { } d) return Refuse("That part is not on this craft.");
        if (!DesignCompiler.CanStage(d)) return Refuse($"{d.Name} does nothing when staged.");
        var stages = Stages.Select(s => s.Where(x => x != id).ToList()).ToList(); stages.Insert(Math.Clamp(index, 0, stages.Count), [id]);
        return Restaged(stages.Where(s => s.Count > 0), id);
    }

    public EditResult MoveStage(int from, int to)
    {
        var stages = Stages.ToList(); if (from < 0 || from >= stages.Count) return Refuse("There is no such stage.");
        var moved = stages[from]; stages.RemoveAt(from); stages.Insert(Math.Clamp(to, 0, stages.Count), moved);
        return Restaged(stages);
    }

    /// <summary>Hand-made staging keeps its order; a new item joins the stage automatic staging would give it.</summary>
    private CraftDesign Restage(CraftDesign design, string id)
    {
        if (design.Stages is null || design.Find(id) is not { } p || _parts.Find(p.Part) is not { } d || !DesignCompiler.CanStage(d) || design.Stages.Any(s => s.Contains(id))) return design;
        var automatic = DesignCompiler.AutoStage(design, _parts);
        int at = automatic.ToList().FindIndex(s => s.Contains(id)); var stages = design.Stages.Select(s => s.ToList()).ToList();
        int join = at < 0 ? -1 : stages.FindIndex(s => s.Any(automatic[at].Contains));
        if (join >= 0) stages[join].Add(id);
        else
        {
            int after = -1; for (int i = 0; i < at; i++) after = Math.Max(after, stages.FindLastIndex(s => s.Any(automatic[i].Contains)));
            stages.Insert(at < 0 ? stages.Count : after + 1, [id]);
        }
        return design with { Stages = stages.Select(s => (IReadOnlyList<string>)s).ToArray() };
    }

    // ---- numbers -------------------------------------------------------

    public static CraftStats Measure(CraftAssembly a, double gravity = 9.80665)
    {
        int n = a.Blueprint.Parts.Count; double dry = 0, wet = 0, cost = 0, charge = 0, mono = 0; int crew = 0; var masses = new double[n];
        for (int i = 0; i < n; i++)
        {
            var d = a.DefinitionAt(i); double loaded = PartRules.LoadedMass(d);
            masses[i] = loaded + d.FuelKg; dry += loaded - d.MonopropellantKg; wet += masses[i]; cost += d.Cost; charge += d.ChargeJoules; mono += d.MonopropellantKg; crew += PartRules.Crew(d);
        }
        var stages = StagePlanner.Plan(a, gravity); var aero = new AeroGeometry(a); Vec3d com = a.ComputeMass(masses).CenterOfMass;
        return new(wet, dry, cost, n, aero.Length, aero.MaxRadius * 2, crew, charge, mono, com, aero.LiftCenter, aero.StabilityMargin(com.Y),
            stages.FirstOrDefault(s => s.ThrustSeaLevel > 0)?.TwrSeaLevel ?? 0, stages.Sum(s => s.DeltaVSeaLevel), stages.Sum(s => s.DeltaVVacuum), stages);
    }
}
