using System.Collections.Generic;
using System.Linq;

namespace Engine.Sim;

/// <summary>Severity of a system-definition validation issue.
/// Errors block loading; warnings never do.</summary>
public enum ValidationSeverity
{
    /// <summary>Suspicious but simulable; the system still loads.</summary>
    Warning,

    /// <summary>The sim would misbehave; <see cref="StarSystem.LoadFromJson"/>
    /// refuses the file.</summary>
    Error,
}

/// <summary>One issue found in a system definition.</summary>
/// <param name="Severity">Whether this blocks loading.</param>
/// <param name="BodyPath">Slash-joined path from the root, e.g.
/// "Helios/Terra/Luna". Empty for file-level issues (JSON syntax,
/// empty document).</param>
/// <param name="Rule">Stable kebab-case rule id, e.g. "child-outside-soi".
/// Ids are API: tests and tooling may match on them.</param>
/// <param name="Message">One human sentence naming the offending value,
/// the violated constraint, and — where it is not obvious — the fix.</param>
public readonly record struct ValidationIssue(
    ValidationSeverity Severity,
    string BodyPath,
    string Rule,
    string Message);

/// <summary>The full result of validating one system definition.</summary>
public sealed class SystemValidationReport
{
    private readonly ValidationIssue[] _issues;

    internal SystemValidationReport(IEnumerable<ValidationIssue> issues)
        => _issues = issues.ToArray();

    /// <summary>All issues in document order (the order an author
    /// reading the file top to bottom would meet them).</summary>
    public IReadOnlyList<ValidationIssue> Issues => _issues;

    /// <summary>True when at least one issue is an error.</summary>
    public bool HasErrors => _issues.Any(i => i.Severity == ValidationSeverity.Error);

    /// <summary>Errors only, document order.</summary>
    public IEnumerable<ValidationIssue> Errors =>
        _issues.Where(i => i.Severity == ValidationSeverity.Error);

    /// <summary>Warnings only, document order.</summary>
    public IEnumerable<ValidationIssue> Warnings =>
        _issues.Where(i => i.Severity == ValidationSeverity.Warning);

    /// <summary>One line per issue, document order:
    /// "ERROR Helios/Terra/Luna — apoapsis 4.5e8 m exceeds Terra's SOI
    /// 6.62e7 m; a moon must orbit inside its parent's sphere of
    /// influence [child-outside-soi]". An issue-free report formats as
    /// "system definition valid." (the demo appends the body count from
    /// the loaded system; the report does not know it).</summary>
    public override string ToString() =>
        _issues.Length == 0
            ? "system definition valid."
            : string.Join("\n", _issues.Select(Format));

    internal static string Format(ValidationIssue i) =>
        $"{(i.Severity == ValidationSeverity.Error ? "ERROR" : "WARNING")} " +
        $"{(i.BodyPath.Length == 0 ? "(file)" : i.BodyPath)} — {i.Message} [{i.Rule}]";
}
