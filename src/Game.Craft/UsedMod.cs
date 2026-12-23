using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Game.Craft;

/// <summary>A mod as a save or a drawing remembers it, to be able to say later which one is gone, and whether the one that is there is the same.</summary>
/// <param name="Name">For people: a mod that is not installed any more cannot be asked for it.</param>
/// <param name="Version">What its author calls it. Says little; two different mods can both be 1.0.</param>
/// <param name="Fingerprint">Tells the files themselves apart. Empty in saves from before there were fingerprints.</param>
[JsonConverter(typeof(UsedModJson))]
public sealed record UsedMod(string Id, string Name = "", string Version = "", string Fingerprint = "")
{
    /// <summary>Nothing but sights and sounds. Without it everything goes on as before, so nobody has to be asked.</summary>
    public bool OnlySeen { get; init; }
    [JsonIgnore] public string Title => Name.Length > 0 ? Name : Id;
}

/// <summary>Reads the bare id of older saves as well, and takes whatever else it finds for what it is: a note that must not keep a save from opening.</summary>
internal sealed class UsedModJson : JsonConverter<UsedMod>
{
    public override UsedMod Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var node = JsonNode.Parse(ref reader);
        string Text(string name) => node is JsonObject o && o[name] is JsonValue v && v.TryGetValue(out string? text) ? text ?? "" : "";
        return node is JsonValue id && id.TryGetValue(out string? bare) ? new(bare ?? "") : new(Text("id"), Text("name"), Text("version"), Text("fingerprint"))
            { OnlySeen = node is JsonObject all && all["onlySeen"] is JsonValue seen && seen.TryGetValue(out bool only) && only };
    }
    public override void Write(Utf8JsonWriter writer, UsedMod value, JsonSerializerOptions options)
    {
        writer.WriteStartObject(); writer.WriteString("id", value.Id); writer.WriteString("name", value.Name); writer.WriteString("version", value.Version);
        writer.WriteString("fingerprint", value.Fingerprint);
        if (value.OnlySeen) writer.WriteBoolean("onlySeen", true); writer.WriteEndObject();
    }
}
