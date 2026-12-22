using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Engine.Core;

namespace Game.Craft;

/// <summary>The face of a docking port in craft-local metres.</summary>
/// <param name="Axis">Unit vector out of the face, towards whatever docks there.</param>
/// <param name="Up">Unit vector in the plane of the face that roll is measured from.</param>
public readonly record struct DockFace(Vec3d Position, Vec3d Axis, Vec3d Up);

/// <summary>A craft inside a docked craft: the parts one of them brought along.</summary>
/// <param name="Name">What it was called before; null for the only section of a craft that is not docked.</param>
public sealed record CraftSection(int Index, string? Name, IReadOnlyList<int> Parts);

/// <summary>Result of putting two craft together.</summary>
/// <param name="Renamed">For every part of the guest, the id it goes by now.</param>
public sealed record DockedCraft(CraftAssembly Assembly, CraftState State, IReadOnlyDictionary<string, string> Renamed);

// Craft joined in flight. Both keep the tree they were built with: the guest's root hangs from the host's port at whatever
// place and angle that gives. What holds the pair together is the joint between the ports, so everything that asks what is
// still connected follows the joints and not the tree.
public sealed partial class CraftAssembly
{
    private CraftSection[]? _sections;
    /// <summary>The craft this one consists of, the one being flown first. One entry unless something is docked.</summary>
    public IReadOnlyList<CraftSection> Sections =>
        _sections ??= Enumerable.Range(0, _sectionOf.Values.Max() + 1).Select(s => new CraftSection(s, SectionName(s),
        Enumerable.Range(0, _defs.Length).Where(i => SectionAt(i) == s).ToArray())).ToArray();
    /// <summary>Index into <see cref="Sections"/> of the craft a part came with.</summary>
    public int SectionAt(int part) => _sectionOf[Blueprint.Parts[part].Id];
    private string? SectionName(int section)
    {
        foreach (var j in Blueprint.Docks ?? [])
        { if (_sectionOf[j.GuestPortId] == section) return j.GuestName; if (_sectionOf[j.HostPortId] == section) return j.HostName; }
        return null;
    }
    /// <summary>The joint a port is held by, or null while it is free.</summary>
    public DockJoint? JointAt(string portId) => Blueprint.Docks?.FirstOrDefault(j => j.HostPortId == portId || j.GuestPortId == portId);

    /// <summary>The joint a port is held by, whether it was made in flight or in the hangar, where one port was built onto another; null while the
    /// port is free or holds something that cannot let go. A joint from the hangar has no names yet.</summary>
    public DockJoint? HeldAt(string portId)
    {
        if (JointAt(portId) is { } made) return made; if (!_index.TryGetValue(portId, out int part) || _defs[part].Docking is null) return null;
        bool Onto(int child) => child > 0 && _parents[child] >= 0 && _defs[child].Docking is not null && _defs[_parents[child]].Docking is not null
            && Blueprint.Parts[child].Attachment!.ParentSocket is AttachmentSocket.Top or AttachmentSocket.Bottom;
        int guest = Onto(part) ? part : Enumerable.Range(0, _defs.Length).FirstOrDefault(i => _parents[i] == part && Onto(i), -1); if (guest < 0) return null;
        string id = Blueprint.Parts[guest].Id; return new(Blueprint.Parts[_parents[guest]].Id, id, id, "", "");
    }

    private IReadOnlyList<DockJoint>? CopyDocks(CraftBlueprint b, bool v2)
    {
        if (b.Docks is not { Count: > 0 } docks)
        { Need(b.Parts.All(p => p.Attachment?.ParentSocket != AttachmentSocket.Docked), "A docked craft without a joint."); return null; }
        Need(!v2 && docks.Count < b.Parts.Count, "Invalid docking.");
        var ports = new HashSet<string>(StringComparer.Ordinal); var roots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var j in docks)
        {
            Need(j is not null && !string.IsNullOrWhiteSpace(j.HostName) && !string.IsNullOrWhiteSpace(j.GuestName) && IsPort(j.HostPortId)
                && IsPort(j.GuestPortId), "Invalid docking joint.");
            Need(ports.Add(j!.HostPortId) && ports.Add(j.GuestPortId) && roots.Add(j.GuestRootId), "A port can only hold one craft: " + j.HostPortId);
            Need(Definition(j.HostPortId).Top == Definition(j.GuestPortId).Top, "Docked ports of different sizes: " + j.HostPortId);
            Need(_parts.TryGetValue(j.GuestRootId, out var root) && root.Attachment is { ParentSocket: AttachmentSocket.Docked } a
                && a.ParentInstanceId == j.HostPortId, "Invalid docking joint: " + j.HostPortId);
        }
        Need(b.Parts.Count(p => p.Attachment?.ParentSocket == AttachmentSocket.Docked) == docks.Count, "A docked craft without a joint.");
        return Frozen(docks);
        bool IsPort(string id) => id is not null && _parts.ContainsKey(id) && Definition(id).Docking is not null;
    }

    private static void ValidateDocked(CraftBlueprint b, PartInstanceDefinition p, PartAttachment a)
    {
        static bool Finite(double v) => double.IsFinite(v);
        Need(b.Docks is not null && a.ChildSocket == AttachmentSocket.Docked && a.Offset is { } o && Finite(o.X) && Finite(o.Y) && Finite(o.Z)
            && o.Length < 1e4 &&
            a.Turn is { } t && Math.Abs(t.LengthSquared - 1) < 1e-6, "Invalid docked craft: " + p.Id);
    }

    // ---- ports ---------------------------------------------------------

    /// <summary>Where a part docks. A port in the stack does so at whichever end is free, the upper one if both are.</summary>
    /// <returns>Null for parts that are no port, and for ports with something on both ends.</returns>
    public DockFace? FaceOf(int part)
    {
        var d = _defs[part]; if (d.Docking is null) return null;
        var pose = Poses[part]; double h = PartDimensions.Height(d); bool side = PartDimensions.IsSurfacePart(d); Vec3d at, axis;
        if (side) { at = new(PartDimensions.Depth(d), h / 2, 0); axis = Vec3d.UnitX; }
        else
        {
            var own = Blueprint.Parts[part].Attachment; string id = Blueprint.Parts[part].Id;
            bool Taken(AttachmentSocket end) => own?.ChildSocket == end
                || Blueprint.Parts.Any(p => p.Attachment is { } a && a.ParentInstanceId == id && a.ParentSocket == end);
            bool top = !Taken(AttachmentSocket.Top); if (!top && Taken(AttachmentSocket.Bottom)) return null;
            at = top ? new(0, h, 0) : Vec3d.Zero; axis = top ? Vec3d.UnitY : -Vec3d.UnitY;
        }
        return new(pose.Position + pose.Orientation.Rotate(at), pose.Orientation.Rotate(axis), pose.Orientation.Rotate(side ? Vec3d.UnitY : Vec3d.UnitX));
    }

    /// <summary>How far the up vector of one face is turned from that of another facing it, radians in (-π, π], about the first one's axis.</summary>
    /// <param name="turn">Rotation from the second craft's frame to the first one's.</param>
    public static double RollBetween(in DockFace host, in DockFace guest, in QuatD turn)
    {
        Vec3d up = turn.Rotate(guest.Up); up -= host.Axis * Vec3d.Dot(up, host.Axis);
        return Math.Atan2(Vec3d.Dot(Vec3d.Cross(host.Up, up), host.Axis), Vec3d.Dot(host.Up, up));
    }

    // ---- joining -------------------------------------------------------

    /// <summary>Puts a guest on a host's port, face to face. Fuel and staging of both carry on where they were; the guest's
    /// engines rest until its own crew flies again.</summary>
    /// <param name="roll">As measured by <see cref="RollBetween"/>.</param>
    /// <exception cref="System.IO.InvalidDataException">The ports do not fit, are taken, or the pair would be too large.</exception>
    public static DockedCraft Dock(CraftAssembly host, CraftState hostState, string hostPort, string hostName,
        CraftAssembly guest, CraftState guestState, string guestPort, string guestName, double roll)
    {
        host.ValidateState(hostState); guest.ValidateState(guestState);
        Need(host.IndexOf(hostPort) >= 0 && guest.IndexOf(guestPort) >= 0 && host.JointAt(hostPort) is null && guest.JointAt(guestPort) is null,
            "That port is taken.");
        Need(host.FaceOf(host.IndexOf(hostPort)) is not null && guest.FaceOf(guest.IndexOf(guestPort)) is not null, "That is not a free docking port.");
        DockFace mine = host.FaceOf(host.IndexOf(hostPort))!.Value, theirs = guest.FaceOf(guest.IndexOf(guestPort))!.Value;
        QuatD facing = QuatD.FromToRotation(theirs.Axis, -mine.Axis),
            turn = (QuatD.FromAxisAngle(mine.Axis, roll - RollBetween(mine, theirs, facing)) * facing).Normalized();
        Vec3d origin = mine.Position - turn.Rotate(theirs.Position);

        // Two craft from the same hangar bring the same ids along.
        var taken = host._parts.Keys.ToHashSet(StringComparer.Ordinal); var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        static string Free(HashSet<string> taken, string id) { string found = id; for (int n = 2; !taken.Add(found); n++) found = $"{id}~{n}"; return found; }
        foreach (var p in guest.Blueprint.Parts) renamed[p.Id] = Free(taken, p.Id);
        var definitions = host._definitions.Values.ToList(); var kinds = host._definitions.Keys.ToHashSet(StringComparer.Ordinal);
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var d in guest.Blueprint.Definitions)
        {
            // The catalogue may have changed between the two launches; each craft keeps the parts it was built from.
            string json = JsonSerializer.Serialize(d);
            var twin = definitions.FirstOrDefault(h => (h.Id == d.Id || h.Id.StartsWith(d.Id + "~", StringComparison.Ordinal))
                && JsonSerializer.Serialize(h with { Id = d.Id }) == json);
            if (twin is not null) { known[d.Id] = twin.Id; continue; }
            known[d.Id] = Free(kinds, d.Id); definitions.Add(d with { Id = known[d.Id] });
        }
        PartPose port = host._poses[hostPort], root = guest.Poses[0]; QuatD back = port.Orientation.Conjugate();
        var hold = new PartAttachment(hostPort, AttachmentSocket.Docked, AttachmentSocket.Docked)
        { Offset = back.Rotate(origin + turn.Rotate(root.Position) - port.Position), Turn = (back * turn * root.Orientation).Normalized() };
        var parts = host.Blueprint.Parts.Concat(guest.Blueprint.Parts.Select(p => new PartInstanceDefinition(renamed[p.Id], known[p.DefinitionId],
            p.Attachment is { } a ? a with { ParentInstanceId = renamed[a.ParentInstanceId] } : hold)));

        var groupIds = host.Blueprint.EngineGroups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var groupNames = guest.Blueprint.EngineGroups.ToDictionary(g => g.Id, g => Free(groupIds, g.Id), StringComparer.Ordinal);
        var groups = host.Blueprint.EngineGroups.Concat(guest.Blueprint.EngineGroups.Select(g => new EngineGroupDefinition(groupNames[g.Id],
            g.Feeds.Select(f => new EngineFeedDefinition(renamed[f.EngineInstanceId], f.TankInstanceIds.Select(t => renamed[t]).ToArray())).ToArray())));
        var stageIds = new HashSet<string>(StringComparer.Ordinal);
        var stages = host.Blueprint.Stages.Skip(hostState.NextStage).Select(s => s with { Id = Free(stageIds, s.Id) }).ToList();
        stages.AddRange(guest.Blueprint.Stages.Skip(guestState.NextStage).Select(s =>
            new StageDefinition(Free(stageIds, s.Id), s.SeparatorInstanceIds.Select(i => renamed[i]).ToArray(),
            s.ArmEngineGroupIds.Select(g => groupNames[g]).ToArray()) { DeployInstanceIds = s.DeployInstanceIds?.Select(i => renamed[i]).ToArray() }));
        var docks = (host.Blueprint.Docks ?? []).Append(new DockJoint(hostPort, renamed[guestPort], renamed[guest.Blueprint.Parts[0].Id],
            host.SectionName(host._sectionOf[hostPort]) ?? hostName, guest.SectionName(guest._sectionOf[guestPort]) ?? guestName))
            .Concat((guest.Blueprint.Docks ?? []).Select(j =>
                new DockJoint(renamed[j.HostPortId], renamed[j.GuestPortId], renamed[j.GuestRootId], j.HostName, j.GuestName)));

        var assembly = Compile(new(3, definitions, parts.ToArray(), groups.ToArray(), stages) { Docks = docks.ToArray() });
        var fuel = hostState.Tanks.Concat(guestState.Tanks.Select(t => new TankFuel(renamed[t.InstanceId], t.MassKg))).ToDictionary(t =>
            t.InstanceId, StringComparer.Ordinal);
        var engines = hostState.Engines.Concat(guestState.Engines.Select(e =>
            new EngineGroupState(groupNames[e.Id], false, 0) { Resting = e.Armed || e.Resting })).ToDictionary(e => e.Id, StringComparer.Ordinal);
        var fresh = assembly.CreateInitialState();
        return new(assembly, new(Frozen(fresh.Tanks.Select(t => fuel[t.InstanceId])), Frozen(fresh.Engines.Select(e => engines[e.Id])), 0), renamed);
    }

    // ---- coming apart --------------------------------------------------

    /// <summary>Lets go of the craft held by a port. The first component is the one that holds the part at the root.</summary>
    public SeparationPlan PlanUndock(CraftState state, string portId)
    {
        ValidateState(state); var joint = JointAt(portId); if (joint is null && HeldAt(portId) is { } built) return PlanSplit(state, [built.GuestPortId], [], state.NextStage);
        Need(joint is not null, "Nothing is docked there.");
        return PlanDockedSplit(state, [], [], state.NextStage, [joint!]);
    }

    /// <summary>What remains of a docked group when a part is gone, one of its craft has no working command part left, or both. The part is cut
    /// out on its own, and wrecks let go of the others at the ports. The first component is the one to fly on: with the craft that was being
    /// flown if that is still possible, otherwise the heaviest one somebody can fly.</summary>
    /// <param name="lostId">Null when nothing is missing.</param>
    /// <param name="broken">Parts that no longer work, the lost one included.</param>
    public SeparationPlan PlanLoss(CraftState state, string? lostId, IReadOnlySet<int> broken)
    {
        ValidateState(state); bool Works(int i) => _defs[i].IsCommand && !broken.Contains(i); Need(Enumerable.Range(0, _defs.Length).Any(Works), "Nobody is left to fly it.");
        var wrecks = Sections.Where(s => s.Parts.Any(i => _defs[i].IsCommand) && !s.Parts.Any(Works)).Select(s => s.Index).ToHashSet();
        bool Tied(int i) => Blueprint.Parts[i].Attachment is { ParentSocket: not AttachmentSocket.Docked };
        int lost = lostId is null ? -1 : _index[lostId]; var cuts = new List<string>(); if (lost >= 0 && Tied(lost)) cuts.Add(lostId!);
        for (int i = 1; lost >= 0 && i < _defs.Length; i++) if (_parents[i] == lost && Tied(i)) cuts.Add(Blueprint.Parts[i].Id);
        var released = (Blueprint.Docks ?? []).Where(j => j.HostPortId == lostId || j.GuestPortId == lostId
            || wrecks.Contains(_sectionOf[j.HostPortId]) != wrecks.Contains(_sectionOf[j.GuestPortId])).ToArray();
        // With its root gone, the craft being flown can still have another seat further down.
        int seat = lost == 0 ? Sections[0].Parts.FirstOrDefault(Works, -1) : -1; while (seat >= 0 && !cuts.Contains(Blueprint.Parts[seat].Id)) seat = _parents[seat];
        var pieces = PlanDockedSplit(state, cuts, [], state.NextStage, released, seat).Components;
        int Rank(SeparatedComponent c)
        {
            var own = c.Blueprint.Parts.Select(p => _index[p.Id]).Where(Works).ToArray();
            return own.Length == 0 ? 0 : own.Any(i => SectionAt(i) == 0) ? c.Blueprint.Parts.Any(p => _index[p.Id] == 0) ? 3 : 2 : 1;
        }
        return new(Frozen(pieces.OrderByDescending(Rank).ThenByDescending(c => c.Properties.MassKg)));
    }

    /// <summary>The same craft seen from another section: that one's root becomes the root, its engines and stages come first.</summary>
    public SeparatedComponent PlanFlyFrom(CraftState state, int section)
    {
        ValidateState(state); Need(section >= 0 && section < Sections.Count && Blueprint.Docks is not null, "There is no such craft here.");
        return Assemble(state, Enumerable.Range(0, _defs.Length).ToArray(), Sections[section].Parts[0], new HashSet<int>(), [], state.NextStage, [], true,
            Vec3d.UnitY, section);
    }

    /// <summary>Parts that lose their connection to the root when the given ones are cut from their parents.</summary>
    internal HashSet<int> Severed(IReadOnlySet<int> cuts, bool[] gone)
    {
        var lost = new HashSet<int>();
        if (Blueprint.Docks is null)
        {
            // Parents come first in part order, so one pass reaches every descendant.
            for (int i = 0; i < gone.Length; i++) if (!gone[i] && (cuts.Contains(i) || lost.Contains(_parents[i]))) lost.Add(i);
            return lost;
        }
        int[] piece = Pieces(cuts, [], gone);
        for (int i = 0; i < gone.Length; i++) if (!gone[i] && piece[i] != piece[0]) lost.Add(i);
        return lost;
    }

    /// <summary>For every part, the lowest part index it is still connected to: along the tree and through docking joints.</summary>
    private int[] Pieces(IReadOnlySet<int> cuts, IReadOnlyCollection<DockJoint> undocked, bool[]? gone)
    {
        int n = _defs.Length; var up = new int[n]; for (int i = 0; i < n; i++) up[i] = i;
        int Find(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        void Join(int a, int b) { if (gone is not null && (gone[a] || gone[b])) return; a = Find(a); b = Find(b); if (a < b) up[b] = a; else up[a] = b; }
        for (int i = 1; i < n; i++) if (!cuts.Contains(i) && Blueprint.Parts[i].Attachment!.ParentSocket != AttachmentSocket.Docked) Join(i, _parents[i]);
        foreach (var j in Blueprint.Docks ?? []) if (!undocked.Contains(j)) Join(_index[j.HostPortId], _index[j.GuestPortId]);
        for (int i = 0; i < n; i++) up[i] = Find(i);
        return up;
    }

    /// <param name="undock">Joints that open.</param>
    /// <param name="seat">Part at which its piece is rooted, if it is not the root of the whole. Must be one of the cuts.</param>
    private SeparationPlan PlanDockedSplit(CraftState state, IReadOnlyList<string> cutIds, IReadOnlyList<string> arm, int firstStage,
        IReadOnlyCollection<DockJoint> undock, int seat = -1)
    {
        var cuts = cutIds.Select(id => _index[id]).ToHashSet(); int[] piece = Pieces(cuts, undock, null); var components = new List<SeparatedComponent>();
        foreach (var group in Enumerable.Range(0, piece.Length).GroupBy(i => piece[i]).OrderBy(g => g.Key))
        {
            int[] parts = group.ToArray(); bool player = parts[0] == 0; Vec3d outward = -Vec3d.UnitY;
            if (!player)
            {
                int cut = cutIds.Select(id => _index[id]).FirstOrDefault(c => parts.Contains(c), -1);
                if (cut >= 0) outward = Outward(Blueprint.Parts[cut].Id);
                else if (undock.FirstOrDefault(j => parts.Contains(_index[j.GuestPortId])) is { } held) outward = FaceOf(_index[held.HostPortId])?.Axis ?? Vec3d.UnitY;
                else if (undock.FirstOrDefault(j => parts.Contains(_index[j.HostPortId])) is { } holding) outward = FaceOf(_index[holding.GuestPortId])?.Axis ?? Vec3d.UnitY;
                else outward = -Outward(cutIds.First(id => parts.Contains(_parents[_index[id]])));
            }
            // A piece is flown from where its own craft was flown, if that is still part of it.
            int root = player ? 0 : parts.Contains(seat) ? seat : parts.FirstOrDefault(i => Blueprint.Parts[i].Attachment is { ParentSocket: AttachmentSocket.Docked }
                && _defs[i].IsCommand, parts.FirstOrDefault(i => cuts.Contains(i) || Blueprint.Parts[i].Attachment!.ParentSocket == AttachmentSocket.Docked,
                parts[0]));
            components.Add(Assemble(state, parts, root, cuts, arm, firstStage, undock, player, outward, SectionAt(root)));
        }
        return new(Frozen(components));
    }

    /// <summary>Builds one connected piece as a craft of its own, hanging every docked craft in it from the ports that lead away from its root.</summary>
    private SeparatedComponent Assemble(CraftState state, int[] members, int root, HashSet<int> cuts, IReadOnlyList<string> arm, int firstStage,
        IReadOnlyCollection<DockJoint> undock, bool player, in Vec3d outward, int first)
    {
        var parts = Blueprint.Parts;
        int Top(int i) { while (!cuts.Contains(i) && _parents[i] >= 0
            && parts[i].Attachment!.ParentSocket != AttachmentSocket.Docked) i = _parents[i]; return i; }
        var joints = new Dictionary<int, (DockJoint Joint, PartAttachment Hold)>(); var reached = new Queue<int>(); var seen = new HashSet<int> { root };
        reached.Enqueue(root);
        var inside = members.ToHashSet();
        var links = (Blueprint.Docks ?? []).Where(j => !undock.Contains(j) && inside.Contains(_index[j.HostPortId])
            && inside.Contains(_index[j.GuestPortId])).ToArray();
        while (reached.TryDequeue(out int here))
            foreach (var j in links)
                for (int side = 0; side < 2; side++)
                {
                    var (host, guest, hostName, guestName) = side == 0 ? (j.HostPortId, j.GuestPortId, j.HostName, j.GuestName)
                        : (j.GuestPortId, j.HostPortId, j.GuestName, j.HostName);
                    int there = Top(_index[guest]); if (Top(_index[host]) != here || !seen.Add(there)) continue;
                    PartPose port = _poses[host], hung = Poses[there]; QuatD back = port.Orientation.Conjugate(); var own = parts[there].Attachment;
                    // Keep the numbers of a joint that did not change sides, so that nothing creeps however often it is rebuilt.
                    var hold = side == 0 && own is { ParentSocket: AttachmentSocket.Docked } ? own
                        : new PartAttachment(host, AttachmentSocket.Docked, AttachmentSocket.Docked)
                    { Offset = back.Rotate(hung.Position - port.Position), Turn = (back * hung.Orientation).Normalized() };
                    joints.Add(there, (new(host, guest, parts[there].Id, hostName, guestName), hold)); reached.Enqueue(there);
                }

        var selected = members.Select(i => i == root ? parts[i] with { Attachment = null } : joints.TryGetValue(i, out var held)
            ? parts[i] with { Attachment = held.Hold } : parts[i]).ToArray();
        var ids = selected.Select(p => p.Id).ToHashSet(StringComparer.Ordinal); bool command = members.Any(i => _defs[i].IsCommand), live = player || command;
        var groups = Blueprint.EngineGroups.Select(g => new EngineGroupDefinition(g.Id, Frozen(g.Feeds.Where(f => ids.Contains(f.EngineInstanceId))
            .Select(f => f with { TankInstanceIds = Frozen(f.TankInstanceIds.Where(ids.Contains)) })))).Where(g => g.Feeds.Count > 0).ToArray();
        int SectionOfStage(StageDefinition s) => s.SeparatorInstanceIds.Concat(s.DeployInstanceIds
            ?? []).Concat(s.ArmEngineGroupIds.Select(g => groups.First(x => x.Id == g).Feeds[0].EngineInstanceId)).Select(id => _sectionOf[id]).First();
        var stages = !live ? [] : KeepStages(firstStage, ids, groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal)).OrderBy(s =>
            SectionOfStage(s) == first ? 0 : 1).ToArray();
        var blueprint = new CraftBlueprint(3, Frozen(Blueprint.Definitions.Where(d => selected.Any(p => p.DefinitionId == d.Id))), selected, groups, stages)
        { Docks = joints.Count > 0 ? joints.Values.Select(j => j.Joint).ToArray() : null };
        var assembly = Compile(blueprint); var fresh = assembly.CreateInitialState();

        var tanks = state.Tanks.ToDictionary(t => t.InstanceId, StringComparer.Ordinal);
        var engines = state.Engines.ToDictionary(e => e.Id, StringComparer.Ordinal);
        bool Own(string group) => _sectionOf[groups.First(g => g.Id == group).Feeds[0].EngineInstanceId] == first;
        var states = fresh.Engines.Select(e => engines[e.Id] with { Armed = live && (engines[e.Id].Armed || arm.Contains(e.Id)), Throttle = 0 }).ToArray();
        // Whoever flies the piece now uses the engines of the craft it is flown from.
        bool changed = !states.Any(e => e.Armed && Own(e.Id));
        for (int i = 0; changed && i < states.Length; i++)
        {
            bool ready = states[i].Armed || states[i].Resting, own = Own(states[i].Id);
            states[i] = states[i] with { Armed = live && ready && own, Resting = ready && !own };
        }
        var now = new CraftState(Frozen(fresh.Tanks.Select(t => tanks[t.InstanceId])), Frozen(states), 0);
        string rootId = parts[root].Id; PartPose before = _poses[rootId], after = assembly._poses[rootId];
        QuatD frame = (before.Orientation * after.Orientation.Conjugate()).Normalized();
        return new(assembly.Blueprint, now, assembly.ComputeMass(now), player, outward)
        { FrameOrientation = frame, FrameOrigin = before.Position - frame.Rotate(after.Position), HasCommand = command, Name = SectionName(first) };
    }
}
