using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Demo.Phase2;

/// <summary>
/// Demo-side reader of the OPTIONAL per-body "texture" fields in
/// system.json. The headless sim loader ignores unknown properties
/// (test-pinned round 5), so visual fields live in the same
/// system-definition file without Engine.Sim ever knowing — one source of
/// truth, no schema version, no sim/rendering coupling. Paths resolve
/// relative to the json file's directory.
/// </summary>
internal static class SystemVisuals
{
    /// <summary>body name → absolute texture path (only entries whose file
    /// exists after generation).</summary>
    public static Dictionary<string, string> LoadTexturePaths(string systemJsonPath)
    {
        var result = new Dictionary<string, string>();
        using JsonDocument doc = JsonDocument.Parse(
            File.ReadAllText(systemJsonPath),
            new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        Walk(doc.RootElement, Path.GetDirectoryName(Path.GetFullPath(systemJsonPath))!, result);
        return result;
    }

    private static void Walk(JsonElement body, string baseDir, Dictionary<string, string> result)
    {
        if (body.TryGetProperty("name", out JsonElement name)
            && body.TryGetProperty("texture", out JsonElement texture)
            && name.ValueKind == JsonValueKind.String
            && texture.ValueKind == JsonValueKind.String)
        {
            result[name.GetString()!] = Path.Combine(baseDir, texture.GetString()!);
        }
        if (body.TryGetProperty("children", out JsonElement children)
            && children.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in children.EnumerateArray())
                Walk(child, baseDir, result);
        }
    }
}
