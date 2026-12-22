using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Game.Core.Content;

namespace Game.Core.Campaigns;

/// <summary>Reads one authored object property by property and explains what is wrong
/// in the author's own terms, including properties nobody asked for.</summary>
internal sealed class Fields(JsonObject json, string path, List<string> errors)
{
    private readonly HashSet<string> _read = new(StringComparer.Ordinal);
    internal string Path => path;
    internal bool Has(string name) => json.ContainsKey(name);
    internal void Error(string message) => errors.Add($"{path}: {message}");

    private T? Read<T>(string name, string expected, Func<JsonNode, T?> convert)
    {
        _read.Add(name);
        if (!json.TryGetPropertyValue(name, out var node) || node is null) return default;
        try { if (convert(node) is { } value) return value; }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or JsonException) { }
        Error($"\"{name}\" must be {expected}, not {node.ToJsonString()}.");
        return default;
    }
    internal double? Number(string name) => Read<double?>(name, "a number", n => n.GetValueKind() == JsonValueKind.Number ? n.GetValue<double>() : null);
    internal double Number(string name, double otherwise) => Number(name) ?? otherwise;
    internal string? Text(string name) => Read(name, "a string", n => n.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null);
    internal bool Flag(string name) => Read<bool?>(name, "true or false", n => n.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? n.GetValue<bool>() : null) ?? false;
    internal JsonObject? Object(string name) => Read(name, "an object", n => n as JsonObject);
    internal JsonObject[] Objects(string name) => Read(name, "a list of objects", n => n is JsonArray a && a.All(i => i is JsonObject) ? a.Select(i => (JsonObject)i!).ToArray() : null) ?? [];
    internal T? As<T>(string name) where T : class => Read(name, $"a valid {typeof(T).Name}", n => n.Deserialize<T>(GameJson.Options));
    internal string? OneOf(string name, params string[] allowed)
    {
        var value = Text(name);
        if (value is null || allowed.Contains(value)) return value;
        Error($"\"{name}\" is \"{value}\"; expected one of {string.Join(", ", allowed)}."); return null;
    }

    /// <summary>Reads <c>min</c>/<c>max</c>, or <c>minThing</c>/<c>maxThing</c>.</summary>
    internal Bounds Range(string suffix = "")
    {
        var b = new Bounds(Number("min" + suffix), Number("max" + suffix));
        if (b is { Min: { } a, Max: { } c } && a > c) Error($"\"min{suffix}\" is larger than \"max{suffix}\".");
        return b;
    }
    internal string Need(string name) { if (!Has(name)) Error($"needs \"{name}\"."); return Text(name) ?? ""; }

    /// <summary>Reports leftovers, with a guess at what was meant.</summary>
    internal void Finish()
    {
        foreach (var (name, _) in json)
            if (!_read.Contains(name) && name != "type") Error($"unknown property \"{name}\"{Guess(name, _read)}.");
    }

    internal static string Guess(string word, IEnumerable<string> known)
    {
        if (word.Length > 60) return "";
        var best = known.Select(k => (k, d: Edits(word.ToLowerInvariant(), k.ToLowerInvariant()))).OrderBy(p => p.d).ThenBy(p => p.k, StringComparer.Ordinal).FirstOrDefault();
        return best.k is not null && best.d <= Math.Max(2, word.Length / 3) ? $" (did you mean \"{best.k}\"?)" : "";
    }
    private static int Edits(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0]; row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            { int up = row[j]; row[j] = Math.Min(Math.Min(up, row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)); corner = up; }
        }
        return row[^1];
    }
}
