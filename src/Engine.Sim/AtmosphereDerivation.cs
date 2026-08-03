using System;
using System.Collections.Generic;

namespace Engine.Sim;

/// <summary>Derives Phase 7's exponential-profile parameters from physical
/// authoring inputs via the ideal gas law (Phase 12, design record §4).
/// One implementation; both the loader and the validator call it, so
/// results are bit-identical wherever consumed (the
/// <c>CelestialBody.LaplaceSoiRadius</c> pattern).</summary>
internal static class AtmosphereDerivation
{
    /// <summary>Ideal gas constant, J/(mol·K). CODATA 2018 value, exact by
    /// definition since the 2019 SI redefinition — not a measured
    /// quantity.</summary>
    public const double GasConstant = 8.314462618;

    /// <summary>The eleven common-gas molar-mass presets (Phase 12, design
    /// record §6), kg/mol. Each value is DERIVED — not restated — by
    /// <c>tools/gen_atmosphere_reference.py</c>, which carries the IUPAC 2021
    /// standard atomic weights (conventional value for the elements that
    /// have an interval: H 1.008, C 12.011, N 14.007, O 15.999, S 32.06,
    /// Ar 39.948) and sums each formula, rounded to 3 decimals in g/mol.
    /// Its footer prints all eleven; <c>PresetTable_EveryValueMatchesTheOffline
    /// Generator</c> pins them here. (SO2 was 0.064066 until the wf_42fa8434
    /// adversarial review: that figure comes from superseded atomic weights
    /// and contradicts this table's own stated source — S 32.06 + 2×O 15.999
    /// = 64.058 g/mol. PRECISION.md §42.) Exact-name, case-sensitive lookup
    /// (<see cref="System.StringComparer.Ordinal"/>); an author-supplied
    /// molar mass always overrides this table. Data, not chemistry — it
    /// grows only by ruling (design record §6).</summary>
    public static readonly IReadOnlyDictionary<string, double> PresetMolarMasses =
        new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["H2"] = 0.002016,
            ["He"] = 0.004003,
            ["CH4"] = 0.016043,
            ["NH3"] = 0.017031,
            ["H2O"] = 0.018015,
            ["Ne"] = 0.020180,
            ["N2"] = 0.028014,
            ["O2"] = 0.031998,
            ["Ar"] = 0.039948,
            ["CO2"] = 0.044009,
            ["SO2"] = 0.064058,
        };

    /// <summary>Mean molar mass of a species mixture, M = Σ(fᵢ·Mᵢ)/Σfᵢ,
    /// summed sequentially in list order (matches the offline reference
    /// generator's op order exactly — this is a bit-exactness pin, not
    /// just a formula).</summary>
    public static double MeanMolarMass(IReadOnlyList<AtmosphereSpecies> species)
    {
        double fm = 0.0;
        double fs = 0.0;
        for (int i = 0; i < species.Count; i++)
        {
            fm += species[i].MolarFraction * species[i].MolarMassKgPerMol;
            fs += species[i].MolarFraction;
        }
        return fm / fs;
    }

    /// <summary>Derives the Phase 7 exponential-profile parameters from
    /// physical authoring inputs via the ideal gas law (Phase 12, design
    /// record §4): mean molar mass M = Σ(fᵢ·Mᵢ)/Σfᵢ, surface gravity
    /// g = μ/R², scale height H = R_gas·T/(M·g), sea-level density
    /// ρ₀ = P₀·M/(R_gas·T). Isothermal by construction — the only
    /// self-consistent choice for a single scale height. R_gas =
    /// 8.314462618 J/(mol·K) (CODATA 2018, exact by definition since the
    /// 2019 SI). One implementation; bit-identical wherever consumed.</summary>
    public static (double SeaLevelDensity, double ScaleHeight) DeriveExponentialProfile(
        double surfacePressure, double temperature, double meanMolarMass,
        double gravitationalParameter, double radius)
    {
        double g = gravitationalParameter / (radius * radius);
        double h = GasConstant * temperature / (meanMolarMass * g);
        double rho0 = surfacePressure * meanMolarMass / (GasConstant * temperature);
        return (rho0, h);
    }
}
