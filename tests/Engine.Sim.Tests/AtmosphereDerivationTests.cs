using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// Phase 12 §4/§8(a): pins Engine.Sim.AtmosphereDerivation (internal —
/// reached via reflection, house pattern, no InternalsVisibleTo; see
/// SystemValidationTests.cs) against tools/gen_atmosphere_reference.py's
/// captured stdlib-Python output (R = 8.314462618, CODATA 2018).
public sealed class AtmosphereDerivationTests
{
    private static readonly Type Derivation =
        typeof(StarSystem).Assembly.GetType("Engine.Sim.AtmosphereDerivation")!;

    private static double MeanMolarMass(params AtmosphereSpecies[] species) =>
        (double)Derivation.GetMethod("MeanMolarMass")!.Invoke(null, [species.ToList()])!;

    private static (double Rho0, double H) Derive(
        double p0, double t, double meanM, double mu, double radius)
    {
        object tuple = Derivation.GetMethod("DeriveExponentialProfile")!
            .Invoke(null, [p0, t, meanM, mu, radius])!;
        return ((double, double))tuple;
    }

    private static AtmosphereSpecies S(string name, double f, double m) => new(name, f, m);

    // Expected values: tools/gen_atmosphere_reference.py footer (Task 1,
    // commit abfc44d), stdlib Python 3, R=8.314462618. These are the
    // generator's REAL repr() doubles, pasted verbatim.
    private const double REF_EARTH_MEANM = 0.028969980000000003;
    private const double REF_EARTH_RHO0 = 1.2258522682283353;
    private const double REF_EARTH_H = 8416.972570227574;

    private const double REF_VENUS_MEANM = 0.043449175;
    private const double REF_VENUS_RHO0 = 65.2330506628095;
    private const double REF_VENUS_H = 15899.899133549352;

    private const double REF_GASGIANT_MEANM = 0.0022147;
    private const double REF_GASGIANT_RHO0 = 0.16143465740486948;
    private const double REF_GASGIANT_H = 23898.123309558832;

    private const double REF_TRACEN2_MEANM = 0.028014;
    private const double REF_TRACEN2_RHO0 = 4.813299648898608e-06;
    private const double REF_TRACEN2_H = 101044.43380830543;

    [Fact]
    public void Derivation_MatchesOfflineReference_EarthLike()
    {
        double meanM = MeanMolarMass(
            S("N2", 0.78, 0.028014), S("O2", 0.21, 0.031998), S("Ar", 0.01, 0.039948));
        // NOTE: the plan skeleton's literal 0.02896998 is 1 ULP off the true
        // double sum (Task 1 report, bit-verified); asserting against the
        // generator's own repr() per the Task 2 correction ruling.
        Assert.Equal(REF_EARTH_MEANM, meanM);
        (double rho0, double h) = Derive(101325.0, 288.0, meanM, 3.986004418e14, 6.371e6);
        Assert.Equal(REF_EARTH_RHO0, rho0);       // generator repr(), bit-exact
        Assert.Equal(REF_EARTH_H, h);
        Assert.True(Math.Abs(rho0 - 1.225) / 1.225 <= 1e-3);   // §8(b) sanity
    }

    [Fact]
    public void Derivation_MatchesOfflineReference_VenusLike()
    {
        double meanM = MeanMolarMass(S("CO2", 0.965, 0.044009), S("N2", 0.035, 0.028014));
        Assert.Equal(REF_VENUS_MEANM, meanM);
        (double rho0, double h) = Derive(9.2e6, 737.0, meanM, 3.24859e14, 6.0518e6);
        Assert.Equal(REF_VENUS_RHO0, rho0);
        Assert.Equal(REF_VENUS_H, h);
    }

    [Fact]
    public void Derivation_MatchesOfflineReference_GasGiant()
    {
        double meanM = MeanMolarMass(S("H2", 0.9, 0.002016), S("He", 0.1, 0.004003));
        Assert.Equal(REF_GASGIANT_MEANM, meanM);
        (double rho0, double h) = Derive(1.0e5, 165.0, meanM, 1.26686534e17, 6.9911e7);
        Assert.Equal(REF_GASGIANT_RHO0, rho0);
        Assert.Equal(REF_GASGIANT_H, h);
    }

    [Fact]
    public void Derivation_MatchesOfflineReference_TraceN2()
    {
        double meanM = MeanMolarMass(S("N2", 1.0, 0.028014));
        Assert.Equal(REF_TRACEN2_MEANM, meanM);
        (double rho0, double h) = Derive(0.3, 210.0, meanM, 8.71e11, 1.1883e6);
        Assert.Equal(REF_TRACEN2_RHO0, rho0);
        Assert.Equal(REF_TRACEN2_H, h);
    }

    [Fact]
    public void PresetTable_HasExactlyTheElevenRatifiedGases()
    {
        var presets = (IReadOnlyDictionary<string, double>)
            Derivation.GetField("PresetMolarMasses")!.GetValue(null)!;
        Assert.Equal(11, presets.Count);
        Assert.Equal(0.028014, presets["N2"]);
        Assert.Equal(0.002016, presets["H2"]);
        Assert.Equal(0.064058, presets["SO2"]);
        Assert.False(presets.ContainsKey("n2"));  // exact-name, case-sensitive
    }

    [Fact]
    public void PresetTable_EveryValueMatchesTheOfflineGenerator()
    {
        // Adversarial review wf_42fa8434 (C7 + dropped D1/D5): six of the
        // eleven presets were pinned by nothing at all (a one-digit typo in
        // CO2 changed the demo's Venera atmosphere with the whole suite
        // green), and the one value that WAS pinned — SO2 — contradicted the
        // table's own IUPAC 2021 provenance. Expected values are the footer
        // of tools/gen_atmosphere_reference.py, which now DERIVES each one
        // from the IUPAC 2021 atomic weights (conventional value where the
        // element has an interval) rather than restating the finished
        // numbers — so this pin and the C# table have a common, checkable
        // source instead of quoting each other.
        var presets = (IReadOnlyDictionary<string, double>)
            Derivation.GetField("PresetMolarMasses")!.GetValue(null)!;
        Assert.Equal(
            new Dictionary<string, double>
            {
                ["H2"] = 0.002016,     // 2 × H 1.008
                ["He"] = 0.004003,     // He 4.002602
                ["CH4"] = 0.016043,    // C 12.011 + 4 × H 1.008
                ["NH3"] = 0.017031,    // N 14.007 + 3 × H 1.008
                ["H2O"] = 0.018015,    // 2 × H 1.008 + O 15.999
                ["Ne"] = 0.020180,     // Ne 20.1797
                ["N2"] = 0.028014,     // 2 × N 14.007
                ["O2"] = 0.031998,     // 2 × O 15.999
                ["Ar"] = 0.039948,     // Ar 39.948 (conventional)
                ["CO2"] = 0.044009,    // C 12.011 + 2 × O 15.999
                ["SO2"] = 0.064058,    // S 32.06 + 2 × O 15.999
            },
            presets);
    }

    // ------------------------------------------------------------------
    // Task 3: loader physical form — parsed, derived, exposed.
    // ------------------------------------------------------------------
    private const string PhysicalTerra = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "Terra2", "mu": 3.986004418e14, "radius": 6.371e6,
            "orbit": { "a": 1.5e11, "e": 0.01, "i": 0, "raan": 0, "argPe": 0,
                       "meanAnomalyAtEpoch": 0, "epoch": 0 },
            "atmosphere": { "surfacePressure": 101325.0, "temperature": 288.0,
              "topAltitude": 1.4e5,
              "species": [ { "name": "N2", "molarFraction": 0.78 },
                           { "name": "O2", "molarFraction": 0.21 },
                           { "name": "Ar", "molarFraction": 0.01 } ] } } ] }
        """;

    [Fact]
    public void Loader_PhysicalForm_DerivesBitEqualToDerivationCall()
    {
        StarSystem sys = StarSystem.LoadFromJson(PhysicalTerra);
        AtmosphereModel atm = sys["Terra2"].Atmosphere!.Value;
        double meanM = MeanMolarMass(
            S("N2", 0.78, 0.028014), S("O2", 0.21, 0.031998), S("Ar", 0.01, 0.039948));
        (double rho0, double h) = Derive(101325.0, 288.0, meanM, 3.986004418e14, 6.371e6);
        Assert.Equal(BitConverter.DoubleToInt64Bits(rho0),
                     BitConverter.DoubleToInt64Bits(atm.SeaLevelDensity));
        Assert.Equal(BitConverter.DoubleToInt64Bits(h),
                     BitConverter.DoubleToInt64Bits(atm.ScaleHeight));
        Assert.Equal("N2/O2/Ar", atm.Composition);           // fraction-descending
        Assert.Equal(1.4e5, atm.TopAltitude);
    }

    // ------------------------------------------------------------------
    // Adversarial review wf_42fa8434 (C1): the VALIDATOR duplicates the
    // loader's step-4 orchestration, and its derived (ρ₀, H) are locals —
    // observable only through the atmosphere-invalid message. Nothing
    // pinned them, so mu and radius could be swapped in its
    // DeriveExponentialProfile call with the whole solution green (g =
    // μ/R² ≈ 9.82 vs R/μ² ≈ 4e-23: still finite, still > 0, still
    // "valid"). The message is the only observation point, so the pin
    // lives there — same fixture as the underflow fact in
    // SystemValidationTests, asserted against THIS file's reflection
    // helper (the same function the loader pin uses).
    // ------------------------------------------------------------------

    /// Root + one body (mu 1e12, radius 1e6 → g = 1.0 m/s²) carrying the
    /// given atmosphere block. Mirrors SystemValidationTests.BodyWith.
    private static string ValidatorBody(string atmosphereJson) => $$"""
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
            "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                       "meanAnomalyAtEpoch": 0, "epoch": 0 },
            "atmosphere": { {{atmosphereJson}} } } ] }
        """;

    private static string SoleAtmosphereInvalidMessage(string atmosphereJson)
    {
        SystemValidationReport r = StarSystem.Validate(ValidatorBody(atmosphereJson));
        return r.Errors.Single(i => i.Rule == "atmosphere-invalid").Message;
    }

    [Fact]
    public void Validator_PhysicalForm_DerivedMessageIsBitEqualToTheDerivationCall()
    {
        // P₀ = 1e-320 underflows ρ₀ to exactly 0, which is what puts the
        // derived numbers into a message at all; H is unaffected by P₀ and
        // is the number that pins the argument ORDER (it is the only
        // derived value that consumes mu and radius).
        string message = SoleAtmosphereInvalidMessage("""
            "surfacePressure": 1e-320, "temperature": 288.0, "topAltitude": 140000,
            "species": [ { "name": "N2", "molarFraction": 0.78, "molarMass": 0.028014 },
                         { "name": "O2", "molarFraction": 0.21, "molarMass": 0.031998 },
                         { "name": "Ar", "molarFraction": 0.01, "molarMass": 0.039948 } ]
            """);
        double meanM = MeanMolarMass(
            S("N2", 0.78, 0.028014), S("O2", 0.21, 0.031998), S("Ar", 0.01, 0.039948));
        (double rho0, double h) = Derive(1e-320, 288.0, meanM, 1.0e12, 1.0e6);
        Assert.Contains($"derived: seaLevelDensity {rho0} kg/m³", message);
        Assert.Contains($"derived: scaleHeight {h} m", message);
    }

    [Fact]
    public void Validator_ExplicitMolarMass_BeatsPreset_InTheDerivedMessage()
    {
        // The validator resolves masses itself (sp.MolarMass ?? preset). The
        // resolution ORDER was unpinned: flipping it to preset-first left the
        // suite green. "N2" is a preset name AND carries an explicit mass, so
        // the two orders derive visibly different scale heights.
        string message = SoleAtmosphereInvalidMessage("""
            "surfacePressure": 1e-320, "temperature": 288.0, "topAltitude": 140000,
            "species": [ { "name": "N2", "molarFraction": 1.0, "molarMass": 0.05 } ]
            """);
        (double overridden, double presetBased) =
            (Derive(1e-320, 288.0, 0.05, 1.0e12, 1.0e6).H,
             Derive(1e-320, 288.0, 0.028014, 1.0e12, 1.0e6).H);
        Assert.NotEqual(overridden, presetBased);
        Assert.Contains($"derived: scaleHeight {overridden} m", message);
        Assert.DoesNotContain($"derived: scaleHeight {presetBased} m", message);
    }

    [Fact]
    public void MeanMolarMass_DividesByTheFractionSum_NotByOne()
    {
        // Adversarial review wf_42fa8434 (C4): every mixture in the suite
        // summed to bit-exactly 1.0, so `fm / fs` and `fm / 1.0` were
        // indistinguishable — while the whole point of the divisor (design
        // record decision 4, PRECISION §42) is the in-band non-unit sum,
        // which is LEGAL authoring input: 0.5 + 0.5000000001 sits
        // 1.0000000827e-10 from 1.0, inside the validator's 1e-9 band.
        // Expected values computed offline (stdlib Python 3, same op order:
        // fm = Σ sequential, fs = Σ sequential, then fm/fs).
        double mean = MeanMolarMass(S("N2", 0.5, 0.028014), S("O2", 0.5000000001, 0.031998));
        Assert.Equal(0.0300060000001992, mean);          // fm / fs — as shipped
        Assert.NotEqual(0.0300060000031998, mean);       // fm / 1.0 — the mutant
    }

    [Fact]
    public void Loader_PhysicalForm_ExposesSpeciesWithResolvedPresetMasses()
    {
        StarSystem sys = StarSystem.LoadFromJson(PhysicalTerra);
        IReadOnlyList<AtmosphereSpecies> sp = sys["Terra2"].AtmosphereSpecies!;
        Assert.Equal(3, sp.Count);
        Assert.Equal(new AtmosphereSpecies("N2", 0.78, 0.028014), sp[0]);  // preset resolved
        Assert.Null(sys["Root"].AtmosphereSpecies);                        // airless: null
    }

    [Fact]
    public void Loader_ExplicitMolarMass_BeatsPreset()
    {
        string json = PhysicalTerra.Replace(
            "{ \"name\": \"N2\", \"molarFraction\": 0.78 }",
            "{ \"name\": \"N2\", \"molarFraction\": 0.78, \"molarMass\": 0.05 }");
        Assert.Equal(0.05, StarSystem.LoadFromJson(json)["Terra2"].AtmosphereSpecies![0].MolarMassKgPerMol);
    }

    [Fact]
    public void Loader_LegacyForm_IsBitIdenticalToBefore_AndSpeciesNull()
    {
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "testdata", "helios-phase2.json"));
        StarSystem sys = StarSystem.LoadFromJson(json);
        Assert.Equal(1.225, sys["Terra"].Atmosphere!.Value.SeaLevelDensity);  // untouched
        Assert.Null(sys["Terra"].AtmosphereSpecies);
    }

    [Fact]
    public void SaveLoad_PhysicalFormBody_ResolvedFieldsRoundTrip_SpeciesNullByDesign()
    {
        // SaveGameTests.cs does not exist as a standalone file; the
        // save/load helper pattern lives inline in Phase5Tests.cs
        // (World() building StarSystem+SimClock+SimulationModeController,
        // then SaveGame.Save/Load/Save for byte-identity). Reused verbatim
        // here rather than in a new file, per the brief's fallback.
        StarSystem system = StarSystem.LoadFromJson(PhysicalTerra);
        var clock = new SimClock(0.02);
        var controller = new SimulationModeController(clock);
        var bodyController = new BodyStateController(system, clock, controller, 0UL);

        string save1 = SaveGame.Save(system, clock, controller, bodyController);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        string save2 = SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);

        Assert.Equal(save1, save2);   // byte-identical save -> load -> save

        AtmosphereModel original = system["Terra2"].Atmosphere!.Value;
        AtmosphereModel reloaded = loaded.System["Terra2"].Atmosphere!.Value;
        Assert.Equal(BitConverter.DoubleToInt64Bits(original.SeaLevelDensity),
                     BitConverter.DoubleToInt64Bits(reloaded.SeaLevelDensity));
        Assert.Equal(BitConverter.DoubleToInt64Bits(original.ScaleHeight),
                     BitConverter.DoubleToInt64Bits(reloaded.ScaleHeight));
        Assert.Equal(original.TopAltitude, reloaded.TopAltitude);
        Assert.Equal(original.Composition, reloaded.Composition);

        // Ratified decision 11: species are system-definition data, not sim
        // state — this null is BY DESIGN, pinned here, never "fixed".
        Assert.Null(loaded.System["Terra2"].AtmosphereSpecies);
    }

    // ------------------------------------------------------------------
    // Task 4 (Task 3 review, addition 3): the composition tag orders
    // fraction-descending regardless of authored order, ties broken by
    // document order (LINQ OrderByDescending is a documented stable sort).
    // ------------------------------------------------------------------

    private static string SystemWith(string bodyName, string speciesJson) => $$"""
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "{{bodyName}}", "mu": 3.986004418e14, "radius": 6.371e6,
            "orbit": { "a": 1.5e11, "e": 0.01, "i": 0, "raan": 0, "argPe": 0,
                       "meanAnomalyAtEpoch": 0, "epoch": 0 },
            "atmosphere": { "surfacePressure": 101325.0, "temperature": 288.0,
              "topAltitude": 1.4e5, "species": [ {{speciesJson}} ] } } ] }
        """;

    [Fact]
    public void Loader_CompositionTag_AuthoredAscending_OrdersFractionDescending()
    {
        // Ar 0.01, O2 0.21, N2 0.78 — authored in ASCENDING fraction order,
        // the reverse of PhysicalTerra's fixture above. The tag must still
        // read fraction-descending: "N2/O2/Ar", not the authored order.
        string json = SystemWith("Terra3", """
            { "name": "Ar", "molarFraction": 0.01 },
            { "name": "O2", "molarFraction": 0.21 },
            { "name": "N2", "molarFraction": 0.78 }
            """);
        StarSystem sys = StarSystem.LoadFromJson(json);
        Assert.Equal("N2/O2/Ar", sys["Terra3"].Atmosphere!.Value.Composition);
    }

    [Fact]
    public void Loader_CompositionTag_ExactFractionTie_KeepsDocumentOrder()
    {
        // Two species at the exact same fraction (0.5/0.5): OrderByDescending
        // must not reorder them — the tag keeps the authored, document order.
        string json = SystemWith("Terra4", """
            { "name": "O2", "molarFraction": 0.5 },
            { "name": "N2", "molarFraction": 0.5 }
            """);
        StarSystem sys = StarSystem.LoadFromJson(json);
        Assert.Equal("O2/N2", sys["Terra4"].Atmosphere!.Value.Composition);
    }
}
