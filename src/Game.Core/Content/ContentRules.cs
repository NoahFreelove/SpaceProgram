using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Game.Core.Content;

/// <summary>What each category holds, and what an entry must satisfy before a mod's version of it is let in.
/// Once inside, content is trusted by everything that reads it.</summary>
/// <remarks>Register a category after those its entries refer to.</remarks>
public sealed class ContentRules
{
    private sealed record Kind(Action<JsonElement> Check, Action<ContentDatabase, string>? Fits);
    private readonly Dictionary<string, Kind> _kinds = new(StringComparer.Ordinal);
    private readonly HashSet<(string, string)> _essential = []; private readonly HashSet<string> _decor = [];

    /// <summary>Folder names that mean something.</summary>
    public IReadOnlyCollection<string> Categories => _kinds.Keys;

    /// <param name="check">Throws when the object is wrong whatever else is loaded. Nothing in it is null that should not be.</param>
    /// <param name="fits">Throws when it does not go with the rest of the content.</param>
    public ContentRules Add<T>(string category, Action<T>? check = null, Action<ContentDatabase, T>? fits = null) where T : class
    {
        _kinds.Add(category, new(json =>
        {
            var value = json.Deserialize<T>(GameJson.Options) ?? throw new InvalidDataException("This is empty."); Whole(value, ""); check?.Invoke(value);
        }, fits is null ? null : (content, id) => fits(content, content.Get<T>(category, id))));
        return this;
    }

    /// <summary>Marks categories that are only looked at or listened to: a mod made of nothing else leaves no traces in a career.</summary>
    public ContentRules Decor(params string[] categories) { _decor.UnionWith(categories); return this; }
    internal bool IsDecor(string category) => _decor.Contains(category);

    /// <summary>Marks an entry the game cannot start without: a mod may change it, but not take it away.</summary>
    public ContentRules Keep(string category, params string[] ids) { foreach (string id in ids) _essential.Add((category, id)); return this; }
    public bool IsEssential(string category, string id) => _essential.Contains((category, id));

    /// <summary>Throws unless the entry is good by itself; returns its content.</summary>
    internal JsonObject Check(ContentEntry entry)
    {
        var json = JsonSerializer.SerializeToElement(entry.Json); int values = 0; Size(json, "", ref values);
        if (_kinds.TryGetValue(entry.Category, out var kind)) kind.Check(json);
        return JsonObject.Create(json)!;
    }
    /// <summary>Categories that depend on others, each after those it depends on.</summary>
    internal IEnumerable<string> Linked => _kinds.Where(k => k.Value.Fits is not null).Select(k => k.Key);
    internal void CheckFit(ContentDatabase content, ContentEntry entry) => _kinds[entry.Category].Fits!(content, entry.Id);

    /// <summary>Limits that hold for any content object.</summary>
    private static void Size(JsonElement json, string path, ref int values)
    {
        if (++values > ModLimits.Values) throw new InvalidDataException($"There are more than {ModLimits.Values:N0} values in this.");
        switch (json.ValueKind)
        {
            case JsonValueKind.Object:
                // Names are matched without regard to case, so "Name" beside "name" would make one of them win by accident.
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var member in json.EnumerateObject())
                {
                    string inner = path.Length == 0 ? member.Name : $"{path}.{member.Name}";
                    if (inner.Length > ModLimits.ProblemLength) throw new InvalidDataException("A name in this is too long.");
                    if (!names.Add(member.Name)) throw new InvalidDataException($"\"{inner}\" is given twice.");
                    Size(member.Value, inner, ref values);
                }
                break;
            case JsonValueKind.Array:
                if (json.GetArrayLength() > ModLimits.ListItems) throw new InvalidDataException($"\"{path}\" has more than {ModLimits.ListItems:N0} items.");
                int i = 0; foreach (var item in json.EnumerateArray()) Size(item, $"{path}[{i++}]", ref values); break;
            case JsonValueKind.Number when !(Math.Abs(json.GetDouble()) <= ModLimits.Number):
                throw new InvalidDataException($"\"{path}\" is too large a number.");
            case JsonValueKind.String when json.GetString()!.Length > ModLimits.TextLength:
                throw new InvalidDataException($"\"{path}\" is longer than {ModLimits.TextLength:N0} characters.");
        }
    }

    // ---- nothing missing ------------------------------------------------

    private sealed record Member(PropertyInfo Property, NullabilityInfo Nulls);
    private static readonly Dictionary<Type, Member[]> Known = [];

    /// <summary>The JSON reader leaves null wherever something was left out or written as null, even where the code relies on a value.</summary>
    private static void Whole(object value, string path)
    {
        foreach (var (property, nulls) in MembersOf(value.GetType()))
        {
            string name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            Value(property.GetValue(value), nulls, path.Length == 0 ? name : $"{path}.{name}");
        }
    }
    private static void Value(object? value, NullabilityInfo nulls, string path)
    {
        if (value is null) { if (nulls.ReadState == NullabilityState.NotNull) throw new InvalidDataException($"\"{path}\" is missing."); return; }
        if (value is string or JsonNode or JsonElement || value.GetType().IsPrimitive) return;
        if (value is IDictionary map) { foreach (DictionaryEntry e in map) Value(e.Value, nulls.GenericTypeArguments[1], $"{path}.{e.Key}"); return; }
        if (value is IEnumerable list)
        {
            var item = nulls.ElementType ?? nulls.GenericTypeArguments.FirstOrDefault(); if (item is null) return;
            int i = 0; foreach (object? inner in list) Value(inner, item, $"{path}[{i++}]"); return;
        }
        if (value.GetType() is { IsEnum: false } type && type.Namespace?.StartsWith("Game.", StringComparison.Ordinal) == true) Whole(value, path);
    }
    private static Member[] MembersOf(Type type)
    {
        lock (Known)
        {
            if (Known.TryGetValue(type, out var members)) return members;
            var context = new NullabilityInfoContext();
            // Only what the JSON can set; anything else is worked out from it.
            return Known[type] = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.SetMethod is not null && p.GetIndexParameters().Length == 0)
                .Select(p => new Member(p, context.Create(p))).ToArray();
        }
    }

    // ---- for writing checks ---------------------------------------------

    /// <summary>Throws unless a number lies in a range; NaN never does.</summary>
    public static void Range(string name, double? value, double least, double most)
    {
        if (value is { } v && !(v >= least && v <= most))
            throw new InvalidDataException($"\"{name}\" is {v:G6}; it must lie between {least:G6} and {most:G6}.");
    }
    public static void Count(string name, int count, int most, int least = 0)
    { if (count < least || count > most) throw new InvalidDataException($"\"{name}\" has {count:N0} items; between {least:N0} and {most:N0} are allowed."); }
    public static void Require(bool good, string problem) { if (!good) throw new InvalidDataException(problem); }
}
