using System.Collections.Generic;
using Engine.Core;
namespace Game.Craft;

/// <summary>Named stack or radial socket on a part's physical envelope.</summary>
public enum AttachmentSocket { Top, Bottom, Radial0, Radial90, Radial180, Radial270 }

/// <summary>A child socket joined to a parent socket; the compiler derives the pose.</summary>
public sealed record PartAttachment(
    string ParentInstanceId, AttachmentSocket ParentSocket, AttachmentSocket ChildSocket);

/// <summary>Stable installed identity, catalog identity and optional parent; only the root has no parent.</summary>
public sealed record PartInstanceDefinition(
    string Id, string DefinitionId, PartAttachment? Attachment);

/// <summary>Engines controlled together; each engine has exactly one explicitly ordered tank supply.</summary>
public sealed record EngineFeedDefinition(string EngineInstanceId, IReadOnlyList<string> TankInstanceIds);

/// <summary>A throttle/arming group. No tank may belong to two engine feeds in this first slice.</summary>
public sealed record EngineGroupDefinition(string Id, IReadOnlyList<EngineFeedDefinition> Feeds);

/// <summary>A tick-boundary cut of named separator connections; arms groups without automatically igniting them.</summary>
public sealed record StageDefinition(
    string Id, IReadOnlyList<string> SeparatorInstanceIds, IReadOnlyList<string> ArmEngineGroupIds);

/// <summary>Versioned design with embedded used catalog definitions; edits to the catalog cannot retune saved designs.</summary>
public sealed record CraftBlueprint(
    int Version, IReadOnlyList<PartDefinition> Definitions,
    IReadOnlyList<PartInstanceDefinition> Parts,
    IReadOnlyList<EngineGroupDefinition> EngineGroups,
    IReadOnlyList<StageDefinition> Stages);

/// <summary>Resolved part-local to craft-local transform, independent of rendering.</summary>
public readonly record struct PartPose(string InstanceId, Vec3d Position, QuatD Orientation);

/// <summary>Propellant remaining in one installed tank, kilograms.</summary>
public readonly record struct TankFuel(string InstanceId, double MassKg);

/// <summary>Arming and throttle [0,1] of a defined engine group.</summary>
public readonly record struct EngineGroupState(string Id, bool Armed, double Throttle);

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
    bool IsPlayerComponent, Vec3d OutwardDirection);

/// <summary>Validated whole-tree operation with all resulting components prepared before any engine mutation.</summary>
public sealed record SeparationPlan(IReadOnlyList<SeparatedComponent> Components);
