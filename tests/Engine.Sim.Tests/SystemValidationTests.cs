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
}
