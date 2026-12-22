namespace Game.Craft;

/// <summary>Nominal attachment diameter class, XS through XL.</summary>
public enum PartSize { XS, S, M, L, XL }
/// <summary>Fixed game-owned part capability; persisted enum values are append-only.</summary>
public enum PartKind { Command, Tank, Engine, Decoupler, Adapter, LandingGear, RadialDecoupler }
/// <summary>Engine specialization independent of attachment size.</summary>
public enum EngineRole { None, Starter, Vacuum, HeavyLift }

/// <summary>Immutable catalog specifications in kilograms, newtons and meters per second.</summary>
public sealed record PartDefinition(string Id, string Name, PartKind Kind,
    PartSize Top, PartSize Bottom, double DryMassKg, double FuelKg = 0,
    EngineRole Role = EngineRole.None, double ThrustNewtons = 0, double ExhaustVelocity = 0,
    double SeaLevelThrustFactor = 1, double SeaLevelExhaustFactor = 1);

