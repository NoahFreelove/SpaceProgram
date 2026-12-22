using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>Poses of a held branch relative to its first part, worked out by the same compiler that builds the craft.</summary>
internal sealed class HeldModel
{
    internal HeldBranch Branch { get; }
    internal PartDefinition First { get; }
    /// <summary>Parts in the axes of the first one.</summary>
    internal IReadOnlyList<PlacedPart> Parts { get; }
    internal double Low { get; }
    internal double High { get; }
    internal double Radius { get; }
    /// <summary>Middle of the whole branch in the same axes.</summary>
    internal Vec3d Middle { get; }

    internal HeldModel(HeldBranch branch, IPartSource source)
    {
        Branch = branch; First = source.Find(branch.First.Part)!;
        Parts = Relative(PlacedParts(DesignCompiler.Compile(new("held", "held", branch.Parts), source)), branch.First.Id)
            ?? [new(branch.First.Id, branch.First.Id, First, Vec3d.Zero, QuatD.Identity)];
        Low = Parts.Min(p => p.Position.Y); High = Parts.Max(p => p.Position.Y + PartDimensions.Height(p.Part));
        Radius = Parts.Max(p => Math.Sqrt(p.Middle.X * p.Middle.X + p.Middle.Z * p.Middle.Z) + (PartBounds.IsBox(p.Part) ? 0 : PartDimensions.Radius(p.Part)));
        Middle = Parts.Count == 1 ? PartBounds.Middle(First) : new(0, (Low + High) / 2, 0);
    }

    /// <summary>Distance from a joint to the middle of the branch when it hangs there.</summary>
    internal double Reach(DesignSocket socket) => socket switch
    {
        DesignSocket.Bottom => (PartDimensions.Height(First) - Low) / 2, DesignSocket.Top => High / 2,
        _ => .05 + PartDimensions.StandOff(First),
    };

    internal IEnumerable<PlacedPart> At(Vec3d position, QuatD orientation) =>
        Parts.Select(p => p with { Position = position + orientation.Rotate(p.Position), Orientation = orientation * p.Orientation });

    /// <summary>Every copy that a placement would add, the one on <paramref name="instance"/> first.</summary>
    internal IReadOnlyList<PartPose> Joints(IReadOnlyList<PlacedPart> craft, Placement where, string? instance)
    {
        var joints = new List<PartPose>(); if (where.Parent is null) return [new(First.Id, Vec3d.Zero, QuatD.Identity)];
        foreach (var parent in craft.Where(p => p.Node == where.Parent).OrderBy(p => p.Instance == instance ? 0 : 1))
        {
            int copies = where.At == DesignSocket.Side && parent.Part.Kind != PartKind.RadialDecoupler ? Math.Max(1, where.Symmetry) : 1;
            for (int k = 0; k < copies; k++)
            {
                var socket = where.At switch { DesignSocket.Top => AttachmentSocket.Top, DesignSocket.Bottom => AttachmentSocket.Bottom, _ =>
                    AttachmentSocket.Surface };
                var joint = new PartAttachment(parent.Instance, socket, socket) { Angle = (where.Angle + 360.0 * k / copies) * Math.PI / 180, Height =
                    where.Height };
                joints.Add(CraftAssembly.PoseOn(new(parent.Instance, parent.Position, parent.Orientation), parent.Part, First.Id, First, joint));
            }
        }
        return joints;
    }

    internal static IReadOnlyList<PlacedPart> PlacedParts(CompiledDesign compiled)
    {
        if (compiled.Assembly is not { } craft) return [];
        var definitions = craft.Blueprint.Definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        return craft.Blueprint.Parts.Select((p, i) => new PlacedPart(p.Id, compiled.NodeOf[p.Id], definitions[p.DefinitionId],
            craft.Poses[i].Position, craft.Poses[i].Orientation)).ToArray();
    }
    private static IReadOnlyList<PlacedPart>? Relative(IReadOnlyList<PlacedPart> parts, string first)
    {
        int at = parts.ToList().FindIndex(p => p.Node == first); if (at < 0) return null;
        var (origin, turn) = (parts[at].Position, parts[at].Orientation.Conjugate());
        return parts.Select(p => p with { Position = turn.Rotate(p.Position - origin), Orientation = turn * p.Orientation }).ToArray();
    }
}
