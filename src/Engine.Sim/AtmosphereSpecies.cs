namespace Engine.Sim;

/// <summary>One atmospheric constituent as authored (Phase 12). The
/// engine consumes only the derived profile; this is game-facing data
/// (display, future resource use).</summary>
/// <param name="Name">Species name as authored (e.g. "N2", "Argon-X").
/// Not validated against the preset table here — an unrecognized name
/// with an explicit <paramref name="MolarMassKgPerMol"/> is fine.</param>
/// <param name="MolarFraction">Mole fraction of this species in the
/// mixture, dimensionless.</param>
/// <param name="MolarMassKgPerMol">Molar mass, kg/mol — either
/// author-supplied or resolved from the preset table at load time.</param>
public readonly record struct AtmosphereSpecies(
    string Name, double MolarFraction, double MolarMassKgPerMol);
