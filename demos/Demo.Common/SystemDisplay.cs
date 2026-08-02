using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;

namespace Demo.Common;

/// <summary>Per-body display fields from a system definition (Phase 11
/// design record §7). The sim loader ignores these by design; this is the
/// demo-side reader. Tolerant: syntax-broken or missing files yield an
/// empty map, sim-side-invalid files yield whatever is syntactically
/// present — the validation report panel owns error display.</summary>
internal sealed record BodyDisplay(string? TexturePath, Vector3? Tint);

internal static class SystemDisplay
{
    private static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static IReadOnlyDictionary<string, BodyDisplay> Load(string jsonPath)
    {
        var result = new Dictionary<string, BodyDisplay>(StringComparer.Ordinal);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(jsonPath), Options);
            Walk(doc.RootElement, result);
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        return result;
    }

    private static void Walk(JsonElement body, Dictionary<string, BodyDisplay> result)
    {
        if (body.ValueKind != JsonValueKind.Object) return;
        string? name = body.TryGetProperty("name", out JsonElement n) &&
            n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        if (name is { Length: > 0 })
        {
            string? texture = body.TryGetProperty("texture", out JsonElement t) &&
                t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            Vector3? tint = body.TryGetProperty("tint", out JsonElement c) &&
                c.ValueKind == JsonValueKind.Array && c.GetArrayLength() == 3 &&
                c[0].ValueKind == JsonValueKind.Number &&
                c[1].ValueKind == JsonValueKind.Number &&
                c[2].ValueKind == JsonValueKind.Number
                ? new Vector3((float)c[0].GetDouble(), (float)c[1].GetDouble(),
                              (float)c[2].GetDouble())
                : null;
            if (texture is not null || tint is not null)
                result[name] = new BodyDisplay(texture, tint);   // duplicate names: last wins
        }
        if (body.TryGetProperty("children", out JsonElement kids) &&
            kids.ValueKind == JsonValueKind.Array)
            foreach (JsonElement kid in kids.EnumerateArray()) Walk(kid, result);
    }
}
