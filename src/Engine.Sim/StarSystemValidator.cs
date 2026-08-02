using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Engine.Sim;

/// <summary>Aggregating validator for system-definition JSON (Phase 11,
/// design record §3–§5). Walks the DTO tree BEFORE any CelestialBody is
/// constructed so every issue in the file is reported in one pass; the
/// constructor checks remain as belt-and-braces for direct construction.
/// Rule ids are API and stable.</summary>
internal static class StarSystemValidator
{
    public static SystemValidationReport Validate(string json)
    {
        var issues = new List<ValidationIssue>();
        StarSystem.BodyDto? root;
        try
        {
            root = JsonSerializer.Deserialize<StarSystem.BodyDto>(json, StarSystem.JsonOptions);
        }
        catch (JsonException e)
        {
            return new SystemValidationReport(
                [new(ValidationSeverity.Error, "", "json-syntax", e.Message)]);
        }
        if (root is null)
            return new SystemValidationReport(
                [new(ValidationSeverity.Error, "", "json-syntax", "Empty system definition.")]);

        if (root.Orbit is not null)
            issues.Add(new(ValidationSeverity.Error, DisplayName(root), "root-has-orbit",
                "the root body must not have an orbit; it is the fixed origin of the hierarchy"));

        var seen = new HashSet<string>(StringComparer.Ordinal);
        WalkBody(root, parentPath: null, isRoot: true, seen, issues);
        return new SystemValidationReport(issues);
    }

    private static string DisplayName(StarSystem.BodyDto dto) =>
        string.IsNullOrWhiteSpace(dto.Name) ? "(unnamed)" : dto.Name;

    private static void WalkBody(StarSystem.BodyDto dto, string? parentPath,
        bool isRoot, HashSet<string> seen, List<ValidationIssue> issues)
    {
        string path = parentPath is null ? DisplayName(dto) : $"{parentPath}/{DisplayName(dto)}";

        if (string.IsNullOrWhiteSpace(dto.Name))
            issues.Add(new(ValidationSeverity.Error, path, "name-missing",
                "body has no name; every body needs a unique one"));
        else if (!seen.Add(dto.Name))
            issues.Add(new(ValidationSeverity.Error, path, "name-duplicate",
                $"the name '{dto.Name}' is already used by another body; names must be unique"));

        if (!isRoot && dto.Orbit is null)
            issues.Add(new(ValidationSeverity.Error, path, "child-missing-orbit",
                "non-root body has no orbit; every child orbits its parent"));

        foreach (StarSystem.BodyDto child in dto.Children ?? [])
            WalkBody(child, path, isRoot: false, seen, issues);
    }
}
