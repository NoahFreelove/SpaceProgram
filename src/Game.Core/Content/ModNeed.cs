using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Game.Core.Content;

/// <summary>Another mod that has to be there as well, or the base game itself. In a manifest it may be written as the id alone.</summary>
/// <param name="From">The oldest version that will do. Empty when any will.</param>
/// <param name="Name">What the mod is called, for whoever does not have it yet.</param>
[JsonConverter(typeof(Converter))]
public sealed record ModNeed(string Id, string From = "", string Name = "")
{
    /// <summary>Whether a pack with the right id is also new enough.</summary>
    public bool IsMetBy(LoadedPack pack) => From.Length == 0 || ModVersion.Compare(pack.Manifest.Version, From) >= 0;
    /// <summary>"Better Capsules 2.4 or newer". The id only when nobody knows a name.</summary>
    /// <param name="here">The mod itself, if there is one.</param>
    public string Said(LoadedPack? here) => (here?.Manifest.Name ?? (Name.Length > 0 ? Name : $"\"{Id}\"")) + (From.Length > 0 ? $" {From} or newer" : "");

    /// <exception cref="InvalidDataException">It is not said which mod, or since when.</exception>
    internal ModNeed Checked()
    {
        if (string.IsNullOrWhiteSpace(Id)) throw new InvalidDataException("Something in \"dependencies\" has no \"id\".");
        if (!string.IsNullOrEmpty(From) && !ModVersion.IsOne(From)) throw new InvalidDataException($"\"{FoundMods.Printable(From, 40)}\" in \"dependencies\" is not a version. Write numbers, such as \"1.2\".");
        return new(FoundMods.Printable(Id, ModLimits.IdLength), FoundMods.Printable(From, 40), FoundMods.Printable(Name, 100));
    }

    private sealed record Written(string Id, string? From = null, string? Name = null);
    private sealed class Converter : JsonConverter<ModNeed>
    {
        public override ModNeed? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String) return new(reader.GetString()!);
            if (reader.TokenType != JsonTokenType.StartObject) throw new InvalidDataException("Each mod in \"dependencies\" is given by its id, such as \"better-capsules\", or as { \"id\": \"better-capsules\", \"from\": \"2.0\" }.");
            return JsonSerializer.Deserialize<Written>(ref reader, options) is { } w ? new(w.Id ?? "", w.From ?? "", w.Name ?? "") : null;
        }
        public override void Write(Utf8JsonWriter writer, ModNeed value, JsonSerializerOptions options)
        {
            if (value.From.Length == 0 && value.Name.Length == 0) writer.WriteStringValue(value.Id); else JsonSerializer.Serialize(writer, new Written(value.Id, value.From, value.Name), options);
        }
    }
}

/// <summary>Versions, as far as they are numbers: 1.10 is newer than 1.9, and 1.2 is the same as 1.2.0. What follows the numbers, as in "2.0-beta", does not count.</summary>
public static class ModVersion
{
    private static string[] Numbers(string version)
    {
        string text = version.Trim(); if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        return string.Concat(text.TakeWhile(c => char.IsAsciiDigit(c) || c == '.')).Split('.').Select(n => n.TrimStart('0')).ToArray();
    }
    /// <summary>Whether something can be compared with. The version of a mod itself may be anything; one without numbers is older than every other.</summary>
    public static bool IsOne(string version) => version.Trim().TrimStart('v', 'V') is { Length: > 0 } text && char.IsAsciiDigit(text[0]);
    /// <summary>Below zero when the first is older, zero when they are the same. Of any length: the numbers are never worked out.</summary>
    public static int Compare(string one, string other)
    {
        string[] a = Numbers(one), b = Numbers(other);
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            string x = i < a.Length ? a[i] : "", y = i < b.Length ? b[i] : ""; int order = x.Length != y.Length ? x.Length - y.Length : string.CompareOrdinal(x, y); if (order != 0) return order;
        }
        return 0;
    }
}
