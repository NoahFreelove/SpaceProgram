using System;

namespace Engine.Sim;

/// <summary>
/// Per-body atmosphere (Phase 7): exponential density profile
/// ρ(h) = ρ₀·e^(−h/H), treated as exactly zero at and above
/// <see cref="TopAltitude"/>. The engine does no chemistry —
/// <see cref="Composition"/> is an opaque tag for game-side display.
/// Rails propagation is permitted only above the top (drag cannot be
/// represented analytically); the mode controller enforces that.
/// Design record: docs/PROPOSAL-ATMOSPHERES-LANDING.md.
/// </summary>
/// <param name="SeaLevelDensity">ρ₀ at zero altitude (body radius), kg/m³.</param>
/// <param name="ScaleHeight">H, meters.</param>
/// <param name="TopAltitude">Altitude where the atmosphere legally ends,
/// meters; density is zero from here up.</param>
/// <param name="Composition">Opaque display tag (e.g. "N2/O2").</param>
public readonly record struct AtmosphereModel(
    double SeaLevelDensity,
    double ScaleHeight,
    double TopAltitude,
    string Composition)
{
    /// <summary>Density at an altitude above the body's radius, kg/m³.
    /// Zero at/above <see cref="TopAltitude"/>; below zero altitude the
    /// sea-level profile continues (the surface, not this model, stops
    /// vessels).</summary>
    public double DensityAt(double altitudeMeters) =>
        altitudeMeters >= TopAltitude
            ? 0.0
            : SeaLevelDensity * Math.Exp(-altitudeMeters / ScaleHeight);

    /// <summary>Throws when outside the supported domain: non-positive or
    /// non-finite ρ₀/H/top.</summary>
    public void Validate()
    {
        if (!double.IsFinite(SeaLevelDensity) || SeaLevelDensity <= 0.0)
            throw new ArgumentException("SeaLevelDensity must be finite and > 0.");
        if (!double.IsFinite(ScaleHeight) || ScaleHeight <= 0.0)
            throw new ArgumentException("ScaleHeight must be finite and > 0.");
        if (!double.IsFinite(TopAltitude) || TopAltitude <= 0.0)
            throw new ArgumentException("TopAltitude must be finite and > 0.");
    }
}
