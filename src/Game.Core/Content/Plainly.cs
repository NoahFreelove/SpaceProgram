using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Game.Core.Content;

/// <summary>Says what went wrong to somebody editing a file, who has never heard of our classes.</summary>
internal static partial class Plainly
{
    /// <param name="place">Whether line numbers mean anything: only while a file is parsed as it was written.</param>
    internal static string Say(Exception ex, bool place = false)
    {
        string message = ex switch
        {
            JsonException or ArgumentException or InvalidOperationException or FormatException => Json(ex.Message, place),
            InvalidDataException or IOException => ex.Message, UnauthorizedAccessException => "This file cannot be read.",
            _ => $"This cannot be used ({ex.GetType().Name}: {ex.Message})",
        };
        message = new string(message.Select(c => char.IsControl(c) && c != '\n' ? ' ' : c).ToArray()).Trim();
        return message.Length <= ModLimits.ProblemLength ? message : message[..ModLimits.ProblemLength] + "...";
    }

    private static string Json(string message, bool place)
    {
        if (Unknown().Match(message) is { Success: true } unknown) return $"unknown property \"{unknown.Groups[1].Value}\".";
        if (Twice().Match(message) is { Success: true } twice) return $"\"{twice.Groups[1].Value}\" is given twice.";
        if (Mapped().Match(message) is { Success: true } wrong)
            return $"{(wrong.Groups["path"].Value is { Length: > 0 } path ? $"\"{path}\"" : "this")} should be {Kind(wrong.Groups["type"].Value)}.";
        var at = Where().Match(message); if (!at.Success) return message;
        return message[..at.Index].TrimEnd() + (place ? $" (line {int.Parse(at.Groups["line"].Value) + 1}, column {int.Parse(at.Groups["column"].Value) + 1})" : "");
    }

    private static string Kind(string type)
    {
        type = type.StartsWith("System.Nullable`1[", StringComparison.Ordinal) ? type["System.Nullable`1[".Length..^1] : type;
        var found = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Game.", StringComparison.Ordinal) == true).Select(a => a.GetType(type)).FirstOrDefault(t => t is not null);
        if (found?.IsEnum == true) return "one of " + string.Join(", ", Enum.GetNames(found));
        return type switch
        {
            "System.Double" or "System.Single" => "a number", "System.Int32" or "System.Int64" => "a whole number", "System.UInt64" => "a whole number, zero or more",
            "System.Boolean" => "true or false", "System.String" => "text in quotes",
            _ when type.EndsWith("[]", StringComparison.Ordinal) || type.Contains("List`1", StringComparison.Ordinal) || type.Contains("JsonArray", StringComparison.Ordinal) => "a list in [ ]",
            _ => "an object in { }",
        };
    }

    [GeneratedRegex(@"The JSON property '([^']*)' could not be mapped to any \.NET member")] private static partial Regex Unknown();
    [GeneratedRegex(@"An item with the same key has already been added\. Key: (.*?)( \(Parameter|$)")] private static partial Regex Twice();
    [GeneratedRegex(@"could not be converted to (?<type>\S+)\. Path: \$\.?(?<path>[^|]*?) \|")] private static partial Regex Mapped();
    [GeneratedRegex(@"(Path: [^|]* \| )?LineNumber: (?<line>\d+) \| BytePositionInLine: (?<column>\d+)\.?")] private static partial Regex Where();
}
