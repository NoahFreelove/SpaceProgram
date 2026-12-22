using System.Text.Json;
using System.Text.Json.Serialization;

namespace Game.Core.Content;

/// <summary>The one JSON dialect used by content packs, settings and saves:
/// camelCase, string enums, comments and trailing commas allowed, unknown
/// properties rejected so a typo in a mod is an error message rather than a
/// silently ignored setting.</summary>
public static class GameJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        IncludeFields = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public static readonly JsonSerializerOptions Indented = new(Options) { WriteIndented = true };

    public static readonly JsonDocumentOptions Document = new()
    { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
}
