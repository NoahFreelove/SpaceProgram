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

    [Fact]
    public void Validate_SeaLevelAtOrBelowNegativeRadius_IsSeaLevelInvalid()
    {
        ValidationIssue i = SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "seaLevel": -2.0e6 }
            """)), "sea-level-invalid");
        Assert.Equal("Root/P", i.BodyPath);
        Assert.Contains("-2000000", i.Message);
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
        Assert.Contains("-1", i.Message);
    }

    [Fact]
    public void Validate_ParabolicBand_IsOrbitDomain()   // |e-1| < 1e-9, reused band
    {
        SingleError(V(Sys("""
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 1.0000000001, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """)), "orbit-domain");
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
        Assert.Equal("Root/P/Skimmer", SingleWarning(r, "periapsis-in-atmosphere").BodyPath);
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
        SingleWarning(r, "soi-exceeds-parent");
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
