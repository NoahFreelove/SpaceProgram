using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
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
            JsonException or ArgumentException or InvalidOperationException or FormatException => Json(ex.Message, (ex as JsonException)?.Path, place),
            InvalidDataException or IOException => ex.Message, UnauthorizedAccessException => "This file cannot be read.",
            _ => $"This cannot be used ({ex.GetType().Name}: {ex.Message})",
        };
        message = new string(message.Select(c => char.IsControl(c) && c != '\n' ? ' ' : c).ToArray()).Trim();
        return message.Length <= ModLimits.ProblemLength ? message : message[..ModLimits.ProblemLength] + "...";
    }

    /// <summary>Works on the words of a library, so it has to expect the unexpected: an error about an error helps nobody.</summary>
    private static string Json(string message, string? found, bool place)
    {
        try { return Reworded(message, found, place); } catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or FormatException)
        {
            return message;
        }
    }
    private static string Reworded(string message, string? found, bool place)
    {
        if (Unknown().Match(message) is { Success: true } unknown) return $"unknown property \"{unknown.Groups[1].Value}\".";
        if (Twice().Match(message) is { Success: true } twice) return $"\"{twice.Groups[1].Value}\" is given twice.";
        if (Mapped().Match(message) is { Success: true } wrong)
        {
            string path = wrong.Groups["path"].Value;
            return $"{(path.Length > 0 ? $"\"{path}\"" : "this")} should be {Kind(Wanted(Named(wrong.Groups["type"].Value), path))}.";
        }
        var at = Where().Match(message); if (!at.Success) return found is { Length: > 2 } ? $"\"{found[2..]}\": {message}" : message;
        return message[..at.Index].TrimEnd() + (place
            ? $" (line {int.Parse(at.Groups["line"].Value) + 1}, column {int.Parse(at.Groups["column"].Value) + 1})" : "");
    }

    private static Type? Named(string type) => type.StartsWith("System.Nullable`1[", StringComparison.Ordinal) ? Named(type["System.Nullable`1[".Length..^1])
        : AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(type)).FirstOrDefault(t => t is not null);
    /// <summary>The reader often names the object a wrong value sits in rather than what the value should have been.</summary>
    private static Type? Wanted(Type? type, string path)
    {
        string last = path[(path.LastIndexOf('.') + 1)..]; int bracket = last.IndexOf('['); bool item = bracket >= 0; if (item) last = last[..bracket];
        if (type?.Namespace?.StartsWith("Game.", StringComparison.Ordinal) != true || type.IsEnum
            || type.GetProperty(last, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)?.PropertyType is not { } member) return type;
        return item && member.IsArray ? member.GetElementType() : Nullable.GetUnderlyingType(member) ?? member;
    }
    private static string Kind(Type? type)
    {
        if (type is null) return "something else"; if (type.IsEnum) return "one of " + string.Join(", ", Enum.GetNames(type));
        if (type == typeof(double) || type == typeof(float)) return "a number"; if (type == typeof(int) || type == typeof(long)) return "a whole number";
        if (type == typeof(ulong)) return "a whole number, zero or more";
        if (type == typeof(bool)) return "true or false"; if (type == typeof(string)) return "text in quotes";
        bool map = typeof(IDictionary).IsAssignableFrom(type) || type.Name.Contains("Dictionary", StringComparison.Ordinal);
        return !map && (typeof(IEnumerable).IsAssignableFrom(type) && type != typeof(JsonObject)) ? "a list in [ ]" : "an object in { }";
    }

    [GeneratedRegex(@"The JSON property '([^']*)' could not be mapped to any \.NET member")] private static partial Regex Unknown();
    [GeneratedRegex(@"An item with the same key has already been added\. Key: (.*?)( \(Parameter|$)")] private static partial Regex Twice();
    [GeneratedRegex(@"could not be converted to (?<type>\S+)\. Path: \$\.?(?<path>[^|]*?) \|")] private static partial Regex Mapped();
    [GeneratedRegex(@"(Path: [^|]* \| )?LineNumber: (?<line>\d+) \| BytePositionInLine: (?<column>\d+)\.?")] private static partial Regex Where();
}
