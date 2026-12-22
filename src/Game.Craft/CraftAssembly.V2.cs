using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;

namespace Game.Craft;

/// <summary>Rules of blueprint v2, kept as they were for the sandbox demo and its saves:
/// one axial stack hanging from a pod, plus two or four identical side boosters on one tank.</summary>
public sealed partial class CraftAssembly
{
    private static Vec3d Radial(AttachmentSocket socket) => socket switch {
        AttachmentSocket.Radial0 => Vec3d.UnitX, AttachmentSocket.Radial90 => Vec3d.UnitZ,
        AttachmentSocket.Radial180 => -Vec3d.UnitX, AttachmentSocket.Radial270 => -Vec3d.UnitZ, _ => Vec3d.Zero };

    private IEnumerable<PartInstanceDefinition> Subtree(string root) => _parts.Values.Where(p => IsDescendant(p.Id, root)).OrderBy(p => p.Id, StringComparer.Ordinal);

    private void ValidateV2Root(CraftBlueprint b, PartInstanceDefinition root)
    {
        var kind = Definition(root.Id).Kind;
        Need(kind is PartKind.Command or PartKind.Decoupler or PartKind.RadialDecoupler, "Root must be command or detached separator.");
        Need(b.Parts.Count(p => Definition(p.Id).Kind == PartKind.Command) == (kind == PartKind.Command ? 1 : 0), "Invalid command ownership.");
    }

    private static void ValidateV2Attachment(PartInstanceDefinition p, PartAttachment a, PartDefinition parent, PartDefinition child, HashSet<(string, AttachmentSocket)> sockets)
    {
        Need(a.ChildSocket == AttachmentSocket.Top && a.ParentSocket != AttachmentSocket.Surface, "Invalid attachment: " + p.Id);
        Need(sockets.Add((a.ParentInstanceId, a.ParentSocket)), "Occupied socket: " + p.Id);
        if (a.ParentSocket >= AttachmentSocket.Radial0)
            Need(parent.Kind == PartKind.Tank && child.Kind == PartKind.RadialDecoupler && PartDimensions.Height(parent) >= PartDimensions.Height(child), "Invalid radial mount: " + p.Id);
        else Need(a.ParentSocket == AttachmentSocket.Bottom && parent.Bottom == child.Top && (parent.Kind != PartKind.Engine || child.Kind == PartKind.Decoupler), "Incompatible stack ports: " + p.Id);
    }

    private PartPose PlaceV2(PartInstanceDefinition parent, in PartPose pose, PartInstanceDefinition child)
    {
        var a = child.Attachment!; var d = Definition(child.Id); var p = Definition(parent.Id);
        Vec3d local = a.ParentSocket >= AttachmentSocket.Radial0
            ? Radial(a.ParentSocket) * (PartRules.Diameter(p.Bottom) / 2 + .05) + Vec3d.UnitY * (PartDimensions.Height(p) / 2)
            : -Vec3d.UnitY * PartDimensions.Height(d);
        if (p.Kind == PartKind.RadialDecoupler)
            local += (parent.Attachment is { } mount ? Radial(mount.ParentSocket) : Vec3d.UnitX) * (PartRules.Diameter(d.Top) / 2 + .05);
        return new(child.Id, pose.Position + local, a.ParentSocket >= AttachmentSocket.Radial0
            ? QuatD.FromYawPitchRoll(-((int)a.ParentSocket - (int)AttachmentSocket.Radial0) * Math.PI / 2, 0, 0) : QuatD.Identity);
    }

    private PartInstanceDefinition[] ValidateV2Radials(List<PartInstanceDefinition> ordered)
    {
        var radials = ordered.Where(p => p.Attachment?.ParentSocket >= AttachmentSocket.Radial0).ToArray();
        Need(radials.Length is 0 or 2 or 4, "Use two or four symmetric boosters.");
        if (radials.Length == 0) return radials;
        Need(radials.Select(p => p.Attachment!.ParentInstanceId).Distinct().Count() == 1, "Boosters must share a core mount tank.");
        var ports = radials.Select(p => (int)p.Attachment!.ParentSocket - (int)AttachmentSocket.Radial0).Order().ToArray();
        Need(ports.Length == 4 || ports[1] - ports[0] == 2, "Two boosters must be opposite.");
        string Shape(string id) => string.Join("|", Subtree(id).Select(p => p.DefinitionId));
        Need(radials.Select(p => Shape(p.Id)).Distinct().Count() == 1, "Boosters must have identical structures.");
        var core = ordered.Where(p => !radials.Any(r => IsDescendant(p.Id, r.Id))).ToArray();
        // Mounting brackets overlap their core socket on purpose, so separators are exempt.
        bool Clash(string a, string b, Func<PartDefinition, double> radius)
        {
            var (da, db, pa, pb) = (Definition(a), Definition(b), _poses[a].Position, _poses[b].Position);
            if (da.Kind == PartKind.RadialDecoupler || db.Kind == PartKind.RadialDecoupler) return false;
            if (pa.Y >= pb.Y + PartDimensions.Height(db) || pb.Y >= pa.Y + PartDimensions.Height(da)) return false;
            var d = pa - pb;
            return Math.Sqrt(d.X * d.X + d.Z * d.Z) < radius(da) + radius(db);
        }
        foreach (var r in radials) foreach (var side in Subtree(r.Id)) foreach (var c in core)
            Need(!Clash(side.Id, c.Id, d => PartRules.Diameter(d.Bottom) / 2), "Side branch intersects core.");
        for (int i = 0; i < radials.Length; i++) for (int j = i + 1; j < radials.Length; j++)
            foreach (var a in Subtree(radials[i].Id)) foreach (var c in Subtree(radials[j].Id))
                Need(!Clash(a.Id, c.Id, PartDimensions.Radius), "Side boosters intersect each other.");
        return radials;
    }

    private void ValidateV2Feed(string engine, string tank, HashSet<string> tanks)
    {
        Need(tanks.Add(tank), "Tank shared or unknown: " + tank);
        string cursor = engine;
        while (cursor != tank && _parts[cursor].Attachment is { } a && !Definition(cursor).IsSeparator) cursor = a.ParentInstanceId;
        Need(cursor == tank, "Feed crosses a separator or branch: " + tank);
    }

    private void ValidateV2Stage(StageDefinition s, IReadOnlyList<PartInstanceDefinition> radials)
    {
        if (s.SeparatorInstanceIds.Any(id => Definition(id).Kind == PartKind.RadialDecoupler))
            Need(s.SeparatorInstanceIds.Order().SequenceEqual(radials.Select(p => p.Id).Order()), "Radial staging must cut the whole symmetric set.");
    }
}
