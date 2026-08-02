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
}
