using System.Collections.Generic;
using System.Text.Json.Serialization;
using Engine.Core;
namespace Game.Craft;

/// <summary>Named socket on a part's physical envelope. The four fixed radial sockets belong to
/// blueprint v2; v3 uses <see cref="Surface"/> with an explicit angle and height. <see cref="Docked"/> joins a whole craft
/// to another in flight.</summary>
public enum AttachmentSocket { Top, Bottom, Radial0, Radial90, Radial180, Radial270, Surface, Docked }

/// <summary>A child socket joined to a parent socket; the compiler derives the pose.</summary>
public sealed record PartAttachment(
    string ParentInstanceId, AttachmentSocket ParentSocket, AttachmentSocket ChildSocket)
{
    /// <summary>Surface mounts: direction around the parent's axis, radians from +X towards +Z.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Angle { get; init; }
    /// <summary>Surface mounts: where the child's middle sits above the parent's bottom port, metres.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Height { get; init; }
    /// <summary>Docked craft: where the child's origin lies in the parent's own frame, and how it is turned.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public Vec3d? Offset { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public QuatD? Turn { get; init; }
}

/// <summary>Stable installed identity, catalog identity and optional parent; only the root has no parent.</summary>
public sealed record PartInstanceDefinition(
    string Id, string DefinitionId, PartAttachment? Attachment);

/// <summary>Engines controlled together; each engine has exactly one explicitly ordered tank supply.</summary>
public sealed record EngineFeedDefinition(string EngineInstanceId, IReadOnlyList<string> TankInstanceIds);

/// <summary>A throttle/arming group. In v3, engines naming the same tanks share them evenly;
/// in v2 no tank may belong to two feeds.</summary>
public sealed record EngineGroupDefinition(string Id, IReadOnlyList<EngineFeedDefinition> Feeds);

/// <summary>What one press of the stage key does: cut separators, arm engine groups, deploy devices.
/// In v3 any of the lists may be empty.</summary>
public sealed record StageDefinition(
    string Id, IReadOnlyList<string> SeparatorInstanceIds, IReadOnlyList<string> ArmEngineGroupIds)
{
    /// <summary>Parachutes to arm and fairings to jettison.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public IReadOnlyList<string>? DeployInstanceIds { get; init; }
}

/// <summary>Versioned design with embedded used catalog definitions; edits to the catalog cannot retune craft in flight.
/// v2 is the sandbox demo's axial stack with identical side boosters; v3 is a general tree.</summary>
public sealed record CraftBlueprint(
    int Version, IReadOnlyList<PartDefinition> Definitions,
    IReadOnlyList<PartInstanceDefinition> Parts,
    IReadOnlyList<EngineGroupDefinition> EngineGroups,
    IReadOnlyList<StageDefinition> Stages)
{
    /// <summary>Craft joined to this one in flight; null for anything that comes out of the hangar.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public IReadOnlyList<DockJoint>? Docks { get; init; }
}

/// <summary>
/// Two ports holding on to each other. The guest keeps the tree it was built with: its own root hangs from the host's port
/// by a <see cref="AttachmentSocket.Docked"/> attachment, wherever on the guest the port that made the connection sits.
/// </summary>
/// <param name="HostName">What the craft on either side is called, so that each gets its name back.</param>
public sealed record DockJoint(string HostPortId, string GuestPortId, string GuestRootId, string HostName, string GuestName);

/// <summary>Resolved part-local to craft-local transform, independent of rendering.</summary>
public readonly record struct PartPose(string InstanceId, Vec3d Position, QuatD Orientation);

/// <summary>Propellant remaining in one installed tank, kilograms.</summary>
public readonly record struct TankFuel(string InstanceId, double MassKg);

/// <summary>Arming and throttle [0,1] of a defined engine group.</summary>
public readonly record struct EngineGroupState(string Id, bool Armed, double Throttle)
{
    /// <summary>Would be armed if its craft were not docked to one that does the flying.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Resting { get; init; }
}

/// <summary>Saved game-owned resource/control state for one connected component.</summary>
public sealed record CraftState(
    IReadOnlyList<TankFuel> Tanks, IReadOnlyList<EngineGroupState> Engines, int NextStage);

/// <summary>One engine's body-frame force application and propellant rate for the next tick.</summary>
public readonly record struct EngineOutput(
    string EngineInstanceId, Vec3d Position, Vec3d Direction,
    double MaxThrustNewtons, double ExhaustVelocity, double Throttle);

/// <summary>Validated resource debit and engine outputs for exactly one fixed simulation tick.</summary>
public sealed record BurnPlan(
    IReadOnlyList<EngineOutput> Engines, CraftState AfterTick);

/// <summary>A connected subtree after cuts; the root-containing component remains player-controlled.</summary>
public sealed record SeparatedComponent(
    CraftBlueprint Blueprint, CraftState State, MassProperties Properties,
    bool IsPlayerComponent, Vec3d OutwardDirection)
{
    /// <summary>This component's own origin and axes, expressed in the frame of the craft it came from.</summary>
    public Vec3d FrameOrigin { get; init; }
    public QuatD FrameOrientation { get; init; } = QuatD.Identity;
    /// <summary>Whether the component carries a command part, so it can be flown.</summary>
    public bool HasCommand { get; init; }
    /// <summary>What the craft at its root was called before it docked, if it ever did.</summary>
    public string? Name { get; init; }
    public Vec3d ToSource(in Vec3d point) => FrameOrigin + FrameOrientation.Rotate(point);
}

/// <summary>Validated whole-tree operation with all resulting components prepared before any engine mutation.</summary>
public sealed record SeparationPlan(IReadOnlyList<SeparatedComponent> Components);
