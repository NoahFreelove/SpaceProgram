using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public sealed class SystemValidationTests
{
    private static readonly ValidationIssue Err = new(
        ValidationSeverity.Error, "Root/P", "mu-invalid", "mu -5 must be finite and > 0");
    private static readonly ValidationIssue Warn = new(
        ValidationSeverity.Warning, "Root/P/M", "periapsis-in-atmosphere", "periapsis skims the air");

    // SystemValidationReport's constructor is internal by design (Engine.Sim
    // stays compile-time sealed from the test assembly — no InternalsVisibleTo).
    // Reach it via reflection instead.
    private static SystemValidationReport Report(params ValidationIssue[] issues) =>
        (SystemValidationReport)typeof(SystemValidationReport)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single()
            .Invoke([issues.AsEnumerable()]);

    // Format is internal static too (no InternalsVisibleTo — same reasoning
    // as Report() above). Reach it the same way.
    private static string Format(ValidationIssue issue) =>
        (string)typeof(SystemValidationReport)
            .GetMethod("Format", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [issue])!;

    [Fact]
    public void Report_SplitsSeveritiesAndPreservesDocumentOrder()
    {
        var r = Report(Err, Warn);
        Assert.True(r.HasErrors);
        Assert.Equal(["mu-invalid"], r.Errors.Select(i => i.Rule));
        Assert.Equal(["periapsis-in-atmosphere"], r.Warnings.Select(i => i.Rule));
        Assert.Equal(2, r.Issues.Count);
    }

    [Fact]
    public void Report_FormatsOneLinePerIssue_AndValidWhenEmpty()
    {
        var r = Report(Err, Warn);
        Assert.Equal(
            "ERROR Root/P — mu -5 must be finite and > 0 [mu-invalid]\n" +
            "WARNING Root/P/M — periapsis skims the air [periapsis-in-atmosphere]",
            r.ToString());
        Assert.Equal("system definition valid.", Report().ToString());
        Assert.False(Report().HasErrors);
    }

    [Fact]
    public void Report_FileLevelIssueFormatsWithFileMarker()
    {
        var issue = new ValidationIssue(ValidationSeverity.Error, "", "json-syntax", "bad token");
        Assert.Equal("ERROR (file) — bad token [json-syntax]",
            Report(issue).ToString());
    }

    // CelestialBody.LaplaceSoiRadius is internal static (no InternalsVisibleTo
    // — same reasoning as Report() above). Reach it by reflection: the whole
    // point of pin (f) is that both call sites run the SAME function, so a
    // test that re-implemented the formula would prove nothing.
    private static double LaplaceSoiRadius(double a, double mu, double parentMu) =>
        (double)typeof(CelestialBody)
            .GetMethod("LaplaceSoiRadius", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [a, mu, parentMu])!;

    private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static SystemValidationReport V(string json) => StarSystem.Validate(json);

    /// Asserts exactly one ERROR with this rule id exists (warnings may coexist),
    /// and returns it.
    private static ValidationIssue SingleError(SystemValidationReport r, string rule)
    {
        ValidationIssue[] hits = r.Errors.Where(i => i.Rule == rule).ToArray();
        Assert.Single(hits);
        return hits[0];
    }

    private static ValidationIssue SingleWarning(SystemValidationReport r, string rule)
    {
        ValidationIssue[] hits = r.Warnings.Where(i => i.Rule == rule).ToArray();
        Assert.Single(hits);
        return hits[0];
    }

    /// Minimal valid root wrapping the given children JSON (root: mu 1e20, radius 5e8).
    private static string Sys(string childrenJson) => $$"""
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [ {{childrenJson}} ] }
        """;

    /// A fully valid child ("P": mu 1e12, radius 1e6, a 1e10, e 0.1 → SOI ≈ 6.31e6 m).
    private const string ValidChild = """
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } }
        """;

    [Fact]
    public void Validate_JsonSyntaxError_IsOneFileLevelIssue_NeverThrows()
    {
        SystemValidationReport r = V("{ \"name\": \"Root\", ");
        ValidationIssue i = Assert.Single(r.Issues);
        Assert.Equal(("json-syntax", "", ValidationSeverity.Error), (i.Rule, i.BodyPath, i.Severity));
    }

    [Fact]
    public void Validate_EmptyDocument_IsJsonSyntax()
    {
        Assert.Equal("json-syntax", Assert.Single(V("null").Issues).Rule);
    }

    [Fact]
    public void Validate_CleanMinimalSystem_HasNoIssues()
    {
        Assert.Empty(V(Sys(ValidChild)).Issues);
    }

    [Fact]
    public void Validate_NullChildElement_IsBodyNull_NeverThrows()
    {
        // Adversarial review wf_84063d2e (C1/C2): System.Text.Json happily
        // materialises a JSON `null` array element as a null BodyDto. The
        // walk must report it, not dereference it — Validate never throws.
        SystemValidationReport r = V(Sys("null"));
        ValidationIssue i = SingleError(r, "body-null");
        Assert.Equal("Root/(null)", i.BodyPath);
        Assert.Contains("children[]", i.Message);
        Assert.Single(r.Issues);
    }

    [Fact]
    public void Validate_NullChildBesideValidSibling_ReportsOnlyTheNull()
    {
        SystemValidationReport r = V(Sys($"{ValidChild}, null"));
        ValidationIssue i = SingleError(r, "body-null");
        Assert.Equal("Root/(null)", i.BodyPath);
        // The valid sibling is walked normally and contributes nothing.
        Assert.Single(r.Issues);
        Assert.DoesNotContain(r.Issues, x => x.BodyPath == "Root/P");
    }

    [Fact]
    public void Validate_NestedNullChild_IsBodyNullAtTheParentsPath()
    {
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [ null ] }
            """));
        ValidationIssue i = SingleError(r, "body-null");
        Assert.Equal("Root/P/(null)", i.BodyPath);
        Assert.Single(r.Issues);
    }

    [Theory]
    [InlineData("null")]
    [InlineData(ValidChild + ", null")]
    public void LoadFromJson_NullChildElement_IsInvalidDataException(string children)
    {
        // Acceptance (e): LoadFromJson throws iff Validate reports ≥ 1 error —
        // and the type it throws is the documented one, never an NRE.
        var ex = Assert.Throws<InvalidDataException>(
            () => StarSystem.LoadFromJson(Sys(children)));
        Assert.Contains("body-null", ex.Message);
    }

    [Fact]
    public void Validate_RootWithOrbit_ChildWithoutOrbit_MissingAndDuplicateNames()
    {
        SystemValidationReport r = V("""
            { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
              "orbit": { "a": 1, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "NoOrbit", "mu": 1.0e12, "radius": 1.0e6 },
                { "mu": 1.0e12, "radius": 1.0e6,
                  "orbit": { "a": 2.0e10, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } },
                { "name": "NoOrbit", "mu": 1.0e12, "radius": 1.0e6,
                  "orbit": { "a": 3.0e10, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """);
        Assert.Equal("root-has-orbit", SingleError(r, "root-has-orbit").Rule);
        Assert.Equal("Root/NoOrbit", SingleError(r, "child-missing-orbit").BodyPath);
        Assert.Equal("Root/(unnamed)", SingleError(r, "name-missing").BodyPath);
        Assert.Contains("NoOrbit", SingleError(r, "name-duplicate").Message);
        Assert.Equal(4, r.Issues.Count);   // aggregation: all four, one pass
    }

    [Fact]
    public void Validate_NegativeMu_IsMuInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": -5.0, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """)), "mu-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("-5", i.Message);
    }

    [Fact]
    public void Validate_NonFiniteMu_IsMuInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1e400, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """)), "mu-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("Infinity", i.Message);
    }

    [Fact]
    public void Validate_ZeroRadius_IsRadiusInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 0.0,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """)), "radius-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("radius 0 m must be finite and > 0", i.Message);
    }

    [Fact]
    public void Validate_NegativeAtmosphereSeaLevelDensity_IsAtmosphereInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "atmosphere": { "seaLevelDensity": -1.2, "scaleHeight": 8500, "topAltitude": 140000 } }
            """)), "atmosphere-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("-1.2", i.Message);
    }

    [Fact]
    public void Validate_ZeroAtmosphereScaleHeight_IsAtmosphereInvalid()
    {
        // Adversarial review wf_84063d2e (C7): every atmosphere fixture in the
        // suite broke seaLevelDensity, so the scaleHeight and topAltitude
        // clauses of the same rule were deletable with the suite green.
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 0, "topAltitude": 140000 } }
            """)), "atmosphere-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("scaleHeight 0 m", i.Message);
    }

    [Fact]
    public void Validate_ZeroAtmosphereTopAltitude_IsAtmosphereInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8500, "topAltitude": 0 } }
            """)), "atmosphere-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("topAltitude 0 m", i.Message);
    }

    [Fact]
    public void Validate_ZeroRotationPeriod_IsRotationInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "rotation": { "period": 0, "epochAngle": 0, "epoch": 0 } }
            """)), "rotation-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("rotation period 0 s must be finite and nonzero", i.Message);
    }

    [Fact]
    public void Validate_NonUnitRotationAxis_IsRotationInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "rotation": { "period": 86400, "epochAngle": 0, "axis": [0, 0, 2], "epoch": 0 } }
            """)), "rotation-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("normalize", i.Message);
        Assert.Contains("omit", i.Message);
    }

    [Fact]
    public void Validate_RotationAxisWrongComponentCount_IsRotationInvalid()
    {
        // PRECISION.md §41: a deliberate divergence from the constructor,
        // which silently normalizes any non-3-component axis to +Y. The
        // validator does not mirror that leniency — it reports and names
        // the actual count, pointing at the fix ("needs exactly 3").
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "rotation": { "period": 86400, "epochAngle": 0, "axis": [0, 1], "epoch": 0 } }
            """)), "rotation-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("3", i.Message);
    }

    [Theory]
    [InlineData("epochAngle")]
    [InlineData("epoch")]
    public void Validate_NonFiniteRotationAngleOrEpoch_IsRotationInvalid(string field)
    {
        // Adversarial review wf_84063d2e (C9): no fixture reached the
        // epochAngle/epoch half of the rule, so it was deletable with the
        // suite green. JSON '1e400' parses to Infinity — the same live,
        // reachable input mu-invalid's own message already names.
        ValidationIssue i = SingleError(V(Sys($$"""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "rotation": { "period": 86400,
                            "epochAngle": {{(field == "epochAngle" ? "1e400" : "0")}},
                            "epoch": {{(field == "epoch" ? "1e400" : "0")}} } }
            """)), "rotation-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("angle/epoch finite", i.Message);
    }

    [Fact]
    public void Validate_RotationAxisJustOutsideUnitTolerance_IsRotationInvalid()
    {
        // The ratified 1e-9 tolerance itself (§5): |‖axis‖ − 1| ≈ 2e-9 here,
        // just outside it. The length-2 axis above is caught by ANY tolerance
        // below 1, so it cannot tell 1e-9 from 1e-6; this one can.
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "rotation": { "period": 86400, "epochAngle": 0,
                            "axis": [0, 0, 1.000000002], "epoch": 0 } }
            """)), "rotation-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("1.000000002", i.Message);
        Assert.Contains("normalize", i.Message);
    }

    [Fact]
    public void Validate_NegativeTerrainAmplitude_IsTerrainInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "terrain": { "seed": 7, "amplitude": -2000, "featureScale": 0.05, "octaves": 6 } }
            """)), "terrain-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("-2000", i.Message);
    }

    /// One body with a valid orbit and whatever extra fields the caller needs.
    private static string BodyWith(string extraFields) => Sys($$"""
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 },
          {{extraFields}} }
        """);

    [Fact]
    public void Validate_TerrainFeatureScaleAbovePi_IsTerrainInvalid()
    {
        // Adversarial review wf_84063d2e (C5): only `amplitude <= 0` was ever
        // reached, so the other four terrain branches were deletable with the
        // whole solution green — silently diverging Validate() from the
        // constructor checks that still catch them at load (acceptance (e)).
        ValidationIssue i = SingleError(V(BodyWith(
            """ "terrain": { "seed": 7, "amplitude": 2000, "featureScale": 4.0, "octaves": 6 } """)),
            "terrain-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("feature scale 4 rad", i.Message);
        Assert.Contains("(0, π]", i.Message);
    }

    [Fact]
    public void Validate_TerrainOctavesOutOfRange_IsTerrainInvalid()
    {
        ValidationIssue i = SingleError(V(BodyWith(
            """ "terrain": { "seed": 7, "amplitude": 2000, "featureScale": 0.05, "octaves": 13 } """)),
            "terrain-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("octaves 13 must be in [1, 12]", i.Message);
    }

    [Fact]
    public void Validate_TerrainFrequencyBeyondLatticeCap_IsTerrainInvalid()
    {
        // 2^(12−1)/1e-4 = 2.048e7 ≥ 2^24: the finest lattice coordinate would
        // saturate int32 (mirrors TerrainModel.cs).
        ValidationIssue i = SingleError(V(BodyWith(
            """ "terrain": { "seed": 7, "amplitude": 2000, "featureScale": 1e-4, "octaves": 12 } """)),
            "terrain-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("too small for 12 octaves", i.Message);
        Assert.Contains("2^24", i.Message);
    }

    [Fact]
    public void Validate_TerrainFrequencyExactlyAtLatticeCap_IsError_Inclusive()
    {
        // The `>=` boundary itself, with zero rounding slop: octaves 1 makes
        // the numerator exactly 2^0 = 1 and featureScale is exactly 2^-24, so
        // the quotient is exactly 16777216.
        ValidationIssue i = SingleError(V(BodyWith(
            """ "terrain": { "seed": 7, "amplitude": 2000, "featureScale": 5.9604644775390625e-8, "octaves": 1 } """)),
            "terrain-invalid");
        Assert.Contains("2^24", i.Message);
    }

    [Fact]
    public void Validate_TerrainAmplitudeAboveAtmosphereTop_IsTerrainInvalid()
    {
        ValidationIssue i = SingleError(V(BodyWith("""
            "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8500, "topAltitude": 140000 },
            "terrain": { "seed": 7, "amplitude": 200000, "featureScale": 0.05, "octaves": 6 }
            """)), "terrain-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("amplitude 200000 m must stay below the atmosphere top 140000 m", i.Message);
    }

    [Fact]
    public void Validate_SeaLevelAtOrBelowNegativeRadius_IsSeaLevelInvalid()
    {
        // seaLevel EXACTLY −radius: the inclusive edge the constructor also
        // rejects (`sea <= -radius`), so the `>` in the validator's mirror is
        // pinned, not just some value under it (wf_84063d2e, C6).
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "seaLevel": -1.0e6 }
            """)), "sea-level-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("sea level -1000000 m", i.Message);
        Assert.Contains("greater than -radius (-1000000 m)", i.Message);
    }

    [Fact]
    public void Validate_SeaLevelAtOrAboveAtmosphereTop_IsSeaLevelInvalid()
    {
        // Adversarial review wf_84063d2e (C6): the atmosphere-top clause of
        // §5's sea-level rule was deletable with the whole solution green,
        // even though CelestialBody's constructor throws on it. seaLevel sits
        // EXACTLY at the top here, the inclusive edge the constructor rejects
        // too (`sl >= a.TopAltitude`), so the `<` mirror is pinned as well.
        ValidationIssue i = SingleError(V(BodyWith("""
            "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8500, "topAltitude": 140000 },
            "seaLevel": 140000
            """)), "sea-level-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("sea level 140000 m", i.Message);
        Assert.Contains("below the atmosphere top (140000 m)", i.Message);
    }

    [Fact]
    public void Validate_InvalidRadius_SuppressesTheSeaLevelRule()
    {
        // Cascade suppression (§5): with the radius already reported invalid,
        // "greater than −radius" has no meaning, so sea level −5 m must NOT
        // produce a second line derived from the first mistake.
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 0.0,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "seaLevel": -5.0 }
            """));
        Assert.Equal("Root/P", SingleError(r, "radius-invalid").BodyPath);
        Assert.DoesNotContain(r.Issues, i => i.Rule == "sea-level-invalid");
        Assert.Single(r.Issues);
    }

    [Fact]
    public void Validate_NegativePhysicsAltitude_IsPhysicsAltitudeInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "physicsAltitude": -100 }
            """)), "physics-altitude-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("-100", i.Message);
    }

    [Fact]
    public void Validate_PhysicsAltitudeBelowAtmosphereTop_IsPhysicsAltitudeInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8500, "topAltitude": 140000 },
              "physicsAltitude": 100000 }
            """)), "physics-altitude-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("100000", i.Message);
        Assert.Contains("140000", i.Message);
        Assert.Contains("could never take effect", i.Message);
    }

    [Fact]
    public void Validate_EllipticWithNegativeA_IsOrbitDomain()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": -1.0e10, "e": 0.5, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """)), "orbit-domain");
        // The path and the offending number, not just the digits "-1"
        // (acceptance (a); adversarial review wf_84063d2e, D5).
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("elliptic orbit (e = 0.5) requires a > 0, got -10000000000 m", i.Message);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("e")]
    [InlineData("i")]
    [InlineData("raan")]
    [InlineData("argPe")]
    [InlineData("meanAnomalyAtEpoch")]
    [InlineData("epoch")]
    public void Validate_NonFiniteOrbitMember_IsOrbitDomain(string member)
    {
        // Adversarial review wf_84063d2e (D3): individual members could be
        // dropped from the non-finite sweep with the suite green. One case per
        // member; JSON '1e400' parses to Infinity, exactly as for mu.
        string[] names = ["a", "e", "i", "raan", "argPe", "meanAnomalyAtEpoch", "epoch"];
        double[] good = [1.0e10, 0.1, 0.0, 0.0, 0.0, 0.0, 0.0];
        string orbit = string.Join(", ", names.Select((n, k) =>
            $"\"{n}\": {(n == member ? "1e400" : R(good[k]))}"));
        ValidationIssue i = SingleError(V(Sys($$"""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6, "orbit": { {{orbit}} } }
            """)), "orbit-domain");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("orbit contains non-finite values", i.Message);
    }

    [Fact]
    public void Validate_NegativeEccentricity_IsOrbitDomain()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": -0.5, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """)), "orbit-domain");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("eccentricity -0.5 must be ≥ 0", i.Message);
    }

    [Fact]
    public void Validate_ParabolicBand_IsOrbitDomain()   // |e-1| < 1e-9, reused band
    {
        // a < 0 is the CONSISTENT sign for e > 1, so the hyperbolic a-sign
        // branch cannot fire on this fixture: only the parabolic band can
        // produce an orbit-domain error here. (The old fixture used a > 0,
        // which tripped both branches at once — deleting the band left the
        // fact green. Adversarial review wf_84063d2e, C3.)
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": -1.0e10, "e": 1.0000000001, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """)), "orbit-domain");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("eccentricity 1.0000000001 is in the unsupported parabolic band", i.Message);
    }

    [Fact]
    public void Validate_HyperbolicBody_IsBodyOrbitOpen_AndNoDerivedSoiVerdict()
    {
        SystemValidationReport r = V(Sys("""
            { "name": "Comet", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": -1.0e10, "e": 1.5, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """));
        SingleError(r, "body-orbit-open");
        Assert.DoesNotContain(r.Issues, i => i.Rule == "child-outside-soi");  // suppressed: apo is meaningless
    }

    [Fact]
    public void Validate_RootWithHyperbolicOrbit_IsOnlyRootHasOrbit()
    {
        // The root already gets one report line (root-has-orbit) for having
        // an orbit at all; the orbit-domain/body-orbit-open rules must not
        // ALSO fire for it — one mistake, one report line.
        SystemValidationReport r = V("""
            { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
              "orbit": { "a": -1.0e10, "e": 1.5, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """);
        ValidationIssue i = Assert.Single(r.Issues);
        Assert.Equal("root-has-orbit", i.Rule);
    }

    [Fact]
    public void Validate_PeriapsisAtParentRadius_IsError_Inclusive()
    {
        // Root radius 5e8; a 5.5e8, e 0.1 → periapsis 4.95e8 < 5e8.
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "Grazer", "mu": 1.0e12, "radius": 1.0e5,
              "orbit": { "a": 5.5e8, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """)), "periapsis-below-surface");
        Assert.Contains("Root", i.Message);
    }

    [Fact]
    public void Validate_PeriapsisExactlyAtParentRadius_IsError_ExercisesTheBoundary()
    {
        // The `<=` boundary itself (PRECISION.md §41), not just a value under
        // it: root radius 5e8; a 5.0e8, e 0 → periapsis exactly 5.0e8 m, a
        // perfect double (no rounding slop). Root's ctx.SoiRadius is +∞, so
        // nothing else fires alongside it — mutating <= to < in the
        // validator's periapsis check turns this fact red on its own.
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "Grazer", "mu": 1.0e12, "radius": 1.0e5,
              "orbit": { "a": 5.0e8, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """)), "periapsis-below-surface");
        Assert.Contains("Root", i.Message);
    }

    [Fact]
    public void Validate_MoonApoapsisBeyondParentSoi_IsChildOutsideSoi()
    {
        // P: a 1e10, mu 1e12 under Root mu 1e20 → SOI = 1e10·(1e-8)^0.4 ≈ 6.31e6 m.
        // Moon apo 8.8e6 > SOI → error (plus the soi-exceeds-parent warning, by design).
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Runaway", "mu": 1.0e6, "radius": 1.0e3,
                  "orbit": { "a": 8.0e6, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """));
        ValidationIssue i = SingleError(r, "child-outside-soi");
        Assert.Equal("Root/P/Runaway", i.BodyPath);
        Assert.Contains("sphere of influence", i.Message);
        // The offending numbers, not just the shared phrase (acceptance (a);
        // adversarial review wf_84063d2e, D5): apoapsis and the SOI it beats.
        Assert.Contains("apoapsis 8800000", i.Message);
        Assert.Contains($"{LaplaceSoiRadius(1.0e10, 1.0e12, 1.0e20)} m", i.Message);
    }

    [Fact]
    public void Validate_BadParentMu_SuppressesSoiRulesInSubtree()
    {
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": -1.0, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "M", "mu": 1.0e6, "radius": 1.0e3,
                  "orbit": { "a": 8.0e6, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """));
        SingleError(r, "mu-invalid");
        Assert.DoesNotContain(r.Issues, i => i.Rule is "child-outside-soi" or "soi-exceeds-parent");
    }

    [Fact]
    public void Validate_ZeroParentMu_SuppressesSoiRulesInSubtree()
    {
        // mu = 0 is the discriminating value the mu = −1 fact above cannot
        // see (adversarial review wf_84063d2e, C4). Without the `muValid &&`
        // gate, LaplaceSoiRadius(a, 0, parentMu) = a·0^0.4 = 0 — a finite,
        // perfectly comparable zero SOI, and the moon below picks up a
        // child-outside-soi line derived entirely from its parent's mistake.
        // mu = −1 hides that: Math.Pow(negative, 0.4) is NaN and every NaN
        // comparison is false, so the cascade suppresses itself by accident.
        // It also pins mu-invalid's own `> 0.0` against a `>= 0.0` relaxation.
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 0.0, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "M", "mu": 1.0e6, "radius": 1.0e3,
                  "orbit": { "a": 8.0e6, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """));
        ValidationIssue i = SingleError(r, "mu-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("mu 0 must be finite and > 0", i.Message);
        Assert.DoesNotContain(r.Issues, x => x.Rule is "child-outside-soi" or "soi-exceeds-parent");
        Assert.Single(r.Issues);   // one mistake, one report line
    }

    [Fact]
    public void Validate_PhysicsAltitudeReachingSoi_IsError()
    {
        // P SOI ≈ 6.31e6 m; exit radius 1e6 + 1e7·1.1 = 1.2e7 ≥ SOI → stuck in physics forever.
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6, "physicsAltitude": 1.0e7,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """)), "physics-altitude-invalid");
        Assert.Contains("sphere of influence", i.Message);
    }

    [Fact]
    public void Validate_PhysicsAltitudeBelowAirAndBeyondSoi_IsExactlyOneLine()
    {
        // Adversarial review wf_84063d2e (D2): both the atmosphere clause and
        // the SOI clause are true for this moon (exit radius 1e3 + 2e4·1.1 =
        // 23000 m ≥ its SOI 5e6·(1e-6)^0.4 ≈ 19905 m, and 2e4 < the 5e4 air
        // top), and the rule used to emit TWO lines for the one field where
        // CelestialBody's constructor throws exactly one. §5 order also puts
        // physics-altitude last, after the atmosphere rule, not before it.
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "M", "mu": 1.0e6, "radius": 1.0e3, "physicsAltitude": 2.0e4,
                  "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 5000, "topAltitude": 50000 },
                  "orbit": { "a": 5.0e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """));
        ValidationIssue i = SingleError(r, "physics-altitude-invalid");
        Assert.Equal("Root/P/M", i.BodyPath);
        Assert.Contains("already forces physics", i.Message);   // the constructor's own verdict
        Assert.Single(r.Issues);
    }

    [Fact]
    public void Validate_PhysicsExitRadiusExactlyAtSoi_IsError_Inclusive()
    {
        // The `>=` boundary itself (adversarial review wf_84063d2e, D6). With
        // the body's mu equal to its parent's, (mu/parentMu)^0.4 is exactly
        // 1.0, so SOI == a to the bit and `a` can be set to the exact exit
        // radius — no rounding slop between the two sides of the comparison.
        const double radius = 1.0e6, physAlt = 1.0e6;
        double exitRadius = radius + physAlt * CelestialBody.PhysicsExitMargin;
        SystemValidationReport r = V($$"""
            { "name": "Root", "mu": 1.0e20, "radius": 1.0e3, "children": [
              { "name": "P", "mu": 1.0e20, "radius": {{R(radius)}},
                "physicsAltitude": {{R(physAlt)}},
                "orbit": { "a": {{R(exitRadius)}}, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """);
        ValidationIssue i = SingleError(r, "physics-altitude-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains($"out to {exitRadius} m", i.Message);
        Assert.Contains($"({exitRadius} m)", i.Message);   // the SOI, the same number
        Assert.Single(r.Issues);
    }

    [Fact]
    public void Validate_PeriapsisInsideParentAtmosphere_IsWarningOnly()
    {
        // P radius 1e6 + top 1e5 = 1.1e6; moon circular at 1.08e6 — above the surface, in the air.
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8000, "topAltitude": 100000 },
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Skimmer", "mu": 1.0e6, "radius": 1.0e3,
                  "orbit": { "a": 1.08e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """));
        Assert.False(r.HasErrors);
        ValidationIssue w = SingleWarning(r, "periapsis-in-atmosphere");
        Assert.Equal("Root/P/Skimmer", w.BodyPath);
        Assert.Contains("periapsis 1080000 m", w.Message);   // the offending number (D5)
    }

    [Fact]
    public void Validate_PeriapsisExactlyAtParentSurface_IsErrorWithoutTheAirWarning()
    {
        // The lower bound of periapsis-in-atmosphere is `>`, not `>=`, on
        // purpose (StarSystemValidator's own comment): periapsis-below-surface
        // has already reported the worse fact, and the warning must not stack
        // on top of it. periapsis == parent radius exactly (a 1e6, e 0) is
        // that edge. Adversarial review wf_84063d2e, C8.
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8000, "topAltitude": 100000 },
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Grounded", "mu": 1.0e6, "radius": 1.0e3,
                  "orbit": { "a": 1.0e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """));
        Assert.Equal("Root/P/Grounded", SingleError(r, "periapsis-below-surface").BodyPath);
        Assert.DoesNotContain(r.Issues, i => i.Rule == "periapsis-in-atmosphere");
        Assert.Single(r.Issues);
    }

    [Fact]
    public void Validate_PeriapsisExactlyAtAtmosphereTop_IsWarning_Inclusive()
    {
        // The upper bound is `<=`: a periapsis exactly at radius + top
        // (1e6 + 1e5 = 1.1e6, every value a perfect double) is still in the
        // air. Adversarial review wf_84063d2e, C8.
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8000, "topAltitude": 100000 },
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Grazer", "mu": 1.0e6, "radius": 1.0e3,
                  "orbit": { "a": 1.1e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """));
        Assert.False(r.HasErrors);
        ValidationIssue w = SingleWarning(r, "periapsis-in-atmosphere");
        Assert.Equal("Root/P/Grazer", w.BodyPath);
        Assert.Contains("periapsis 1100000 m", w.Message);
    }

    [Fact]
    public void Validate_ChildSoiPokingPastParents_IsWarningOnly()
    {
        // Moon mu 1e10 under P mu 1e12: ratio^0.4 ≈ 0.158. a 5.5e6 → apo 5.5e6 < P SOI 6.31e6,
        // but apo + moon SOI ≈ 5.5e6 + 8.7e5 = 6.37e6 > 6.31e6.
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Edge", "mu": 1.0e10, "radius": 1.0e4,
                  "orbit": { "a": 5.5e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """));
        Assert.False(r.HasErrors);
        ValidationIssue w = SingleWarning(r, "soi-exceeds-parent");
        // Path and numbers, not just the rule id (acceptance (a);
        // adversarial review wf_84063d2e, D5).
        Assert.Equal("Root/P/Edge", w.BodyPath);
        double edgeSoi = LaplaceSoiRadius(5.5e6, 1.0e10, 1.0e12);
        Assert.Contains("apoapsis 5500000 m", w.Message);
        Assert.Contains($"{edgeSoi} m", w.Message);
        Assert.Contains($"{5.5e6 + edgeSoi} m", w.Message);
        Assert.Contains($"{LaplaceSoiRadius(1.0e10, 1.0e12, 1.0e20)} m", w.Message);
    }

    [Fact]
    public void Validate_SiblingSoiAnnuliOverlap_WarnsOnLaterSibling()
    {
        // Two moons of P at a 3.0e6 / 3.1e6, mu 1e8 → SOI ≈ 7.5e4 each; annuli intersect.
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Inner", "mu": 1.0e8, "radius": 1.0e4,
                  "orbit": { "a": 3.0e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } },
                { "name": "Outer", "mu": 1.0e8, "radius": 1.0e4,
                  "orbit": { "a": 3.1e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """));
        Assert.False(r.HasErrors);
        ValidationIssue w = SingleWarning(r, "sibling-soi-overlap");
        Assert.Equal("Root/P/Outer", w.BodyPath);
        Assert.Contains("Inner", w.Message);
        // The annulus bounds themselves (acceptance (a); wf_84063d2e, D5).
        Assert.Contains($"[{3.1e6 - LaplaceSoiRadius(3.1e6, 1.0e8, 1.0e12)} m", w.Message);
        Assert.Contains($"{3.0e6 + LaplaceSoiRadius(3.0e6, 1.0e8, 1.0e12)} m]", w.Message);
    }

    [Fact]
    public void Validate_SiblingAnnuliTouchingExactly_IsWarning_Inclusive()
    {
        // The intersection test is `<=`: annuli that touch at a single radius
        // still overlap (adversarial review wf_84063d2e, D6). mu 1e-300 makes
        // each moon's own SOI ~1e-119 m — far under one ULP of 1.5e6 m — so
        // Inner's annulus is exactly the point [1.5e6, 1.5e6] and Outer's
        // starts at exactly 1.5e6: max(starts) == min(ends), to the bit.
        SystemValidationReport r = V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Inner", "mu": 1.0e-300, "radius": 1.0e3,
                  "orbit": { "a": 1.5e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } },
                { "name": "Outer", "mu": 1.0e-300, "radius": 1.0e3,
                  "orbit": { "a": 3.0e6, "e": 0.5, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """));
        Assert.False(r.HasErrors);
        ValidationIssue w = SingleWarning(r, "sibling-soi-overlap");
        Assert.Equal("Root/P/Outer", w.BodyPath);
        Assert.Contains("[1500000 m, 4500000 m]", w.Message);
        Assert.Contains("[1500000 m, 1500000 m]", w.Message);
    }

    [Fact]
    public void Validate_NamesDifferingOnlyInCase_AreNotDuplicates()
    {
        // §5: name-duplicate is an ORDINAL comparison, matching StarSystem's
        // own ordinal name dictionary — "luna" and "Luna" are two bodies, and
        // an OrdinalIgnoreCase comparer would reject a legitimate system
        // the loader itself is happy to build (wf_84063d2e, D7).
        string json = Sys("""
            { "name": "luna", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "Luna", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 5.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """);
        Assert.Empty(V(json).Issues);
        StarSystem sys = StarSystem.LoadFromJson(json);
        Assert.NotSame(sys["luna"], sys["Luna"]);
    }

    [Theory]
    [InlineData("helios-phase2.json")]
    [InlineData("helios-phase9b.json")]
    [InlineData("phase11-system.json")]
    public void Validate_ExistingRepoSystems_AreCleanWithZeroWarnings(string file)   // pin (c)
    {
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", file));
        SystemValidationReport r = StarSystem.Validate(json);
        Assert.Empty(r.Issues);   // decision 11: if this fails, STOP and surface to Noah.
    }

    [Fact]
    public void Validate_Phase11BrokenSystem_HitsEveryContentErrorRuleAndBothWarnings()
    {
        // demos/Demo.Phase11/system-broken.json (design record §8): the
        // demo's own acceptance-script UAT corpus, trips every content
        // error rule at least once plus both warnings. rotation-invalid
        // fires twice on the same body (bad period AND a non-unit axis),
        // which is why 16 error LINES map to 15 DISTINCT error RULES.
        string json = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "testdata", "phase11-broken.json"));
        SystemValidationReport r = StarSystem.Validate(json);

        Assert.Equal(16, r.Errors.Count());
        string[] expectedRules =
        [
            "name-missing", "name-duplicate", "root-has-orbit", "child-missing-orbit",
            "mu-invalid", "radius-invalid", "orbit-domain", "body-orbit-open",
            "periapsis-below-surface", "child-outside-soi", "atmosphere-invalid",
            "rotation-invalid", "terrain-invalid", "sea-level-invalid", "physics-altitude-invalid",
        ];
        Assert.Equal(expectedRules.Length,
            r.Errors.Select(i => i.Rule).Distinct().Count());
        Assert.Equal([.. expectedRules.Order()],
            r.Errors.Select(i => i.Rule).Distinct().Order());

        Assert.Equal(2, r.Warnings.Count());
        Assert.Equal(["periapsis-in-atmosphere", "soi-exceeds-parent"],
            r.Warnings.Select(i => i.Rule).Distinct().Order());
    }

    [Fact]
    public void LoadFromJson_AggregatesAllErrors_InOneException()   // pins (b), (e)
    {
        string json = Sys("""
            { "name": "A", "mu": -1.0, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "B", "mu": 1.0e12, "radius": 0.0,
              "orbit": { "a": 2.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "C", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": -3.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "D", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 4.0e10, "e": 1.5, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "D", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 5.5e8, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """);
        var ex = Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(json));
        SystemValidationReport r = StarSystem.Validate(json);
        Assert.True(r.Errors.Count() >= 5);
        foreach (ValidationIssue e in r.Errors)                       // pin (e): every line verbatim
            Assert.Contains(Format(e), ex.Message);
    }

    [Fact]
    public void LoadFromJson_WarningsOnly_LoadsAndHierarchyIsIntact()   // pin (d)
    {
        string json = Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Edge", "mu": 1.0e10, "radius": 1.0e4,
                  "orbit": { "a": 5.5e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """);
        StarSystem sys = StarSystem.LoadFromJson(json);
        Assert.Equal(3, sys.Bodies.Count);
        Assert.Same(sys["P"], sys["Edge"].Parent);
    }

    [Fact]
    public void Validator_SoiThreshold_IsBitIdenticalToCelestialBody()   // pin (f)
    {
        StarSystem sys = StarSystem.LoadFromJson(Sys(ValidChild));
        double soi = sys["P"].SoiRadius;
        string MoonAt(double a) => Sys($$"""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "M", "mu": 1.0e6, "radius": 1.0e3,
                  "orbit": { "a": {{a.ToString("R", CultureInfo.InvariantCulture)}}, "e": 0, "i": 0,
                             "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """);
        // apo == SoiRadius exactly: strict comparison → no error (the warning fires instead).
        SystemValidationReport atThreshold = StarSystem.Validate(MoonAt(soi));
        Assert.DoesNotContain(atThreshold.Issues, i => i.Rule == "child-outside-soi");
        SingleWarning(atThreshold, "soi-exceeds-parent");
        // One ULP above: the error fires. The validator's threshold IS CelestialBody's number.
        SingleError(StarSystem.Validate(MoonAt(Math.BitIncrement(soi))), "child-outside-soi");
    }

    [Fact]
    public void SoiRadius_IsTheOneFormula_ForEveryBodyOfALoadedSystem()   // pin (f), full sweep
    {
        // §10(f) is stated over EVERY body of a loaded system; the knife-edge
        // pin above exercises one (wf_84063d2e, D1). Walk a real corpus and
        // compare each body's SoiRadius with the single internal formula,
        // bit-for-bit — no tolerance, so a rewritten call site cannot hide.
        StarSystem sys = StarSystem.LoadFromJsonFile(
            Path.Combine(AppContext.BaseDirectory, "testdata", "helios-phase2.json"));
        int compared = 0;
        foreach (CelestialBody body in sys.Bodies)
        {
            if (body.Parent is not { } parent)
            {
                Assert.Equal(double.PositiveInfinity, body.SoiRadius);   // the root
                continue;
            }
            double expected = LaplaceSoiRadius(
                body.Orbit!.Value.SemiMajorAxis,
                body.GravitationalParameter,
                parent.GravitationalParameter);
            Assert.True(expected == body.SoiRadius,
                $"{body.Name}: expected {R(expected)}, got {R(body.SoiRadius)}");
            compared++;
        }
        Assert.Equal(sys.Bodies.Count - 1, compared);
        Assert.True(compared >= 5, $"corpus too small to be a sweep: {compared} bodies");
    }

    [Fact]
    public void LoadFromJson_ErrorMessage_PointsAtValidateForWarnings()   // decision 7
    {
        // With P's mu invalid, SOI-dependent warnings are suppressed (they need
        // the parent's mu to compute a child's SOI), so the warning here comes
        // from atmosphere instead: P gets a valid atmosphere alongside its bad
        // mu, and moon "M" sits at a periapsis inside that atmosphere — a check
        // that depends only on the parent's radius + atmosphere top, not its mu.
        string json = Sys("""
            { "name": "P", "mu": -1.0, "radius": 1.0e6,
              "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8000, "topAltitude": 100000 },
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "M", "mu": 1.0e6, "radius": 1.0e3,
                  "orbit": { "a": 1.08e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """);
        var ex = Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(json));
        Assert.Contains("1 warning", ex.Message);
        Assert.Contains("StarSystem.Validate", ex.Message);
        Assert.DoesNotContain("WARNING", ex.Message);
    }
}
