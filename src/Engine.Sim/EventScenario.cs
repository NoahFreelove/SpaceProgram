using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Engine.Core;

namespace Engine.Sim;

/// <summary>Immutable, validated fixed-vocabulary event definitions.</summary>
public sealed partial class EventScenario
{
    internal sealed record Definition(string Id, JsonElement[] Triggers, JsonElement[] Effects, string UnlessFlag, string ExpiresWith);
    internal Definition[] Definitions { get; }
    /// <summary>Stable identities in document order.</summary>
    public IReadOnlyList<string> EventIds { get; }
    /// <summary>Everything that some event here waits for, or is called off by.</summary>
    public IReadOnlySet<string> Flags { get; }
    /// <summary>Canonical definition embedded in saves.</summary>
    public string DefinitionJson { get; }
    private EventScenario(JsonElement root)
    {
        DefinitionJson = JsonSerializer.Serialize(root);
        Definitions = root.GetProperty("events").EnumerateArray().Select(e => new Definition(Text(e, "id"),
            e.TryGetProperty("trigger", out var trigger) ? [trigger.Clone()] : e.GetProperty("triggers").EnumerateArray().Select(t => t.Clone()).ToArray(),
            e.GetProperty("effects").EnumerateArray().Select(t => t.Clone()).ToArray(), Text(e, "unlessFlag"), Text(e, "expiresWith"))).ToArray();
        EventIds = Array.AsReadOnly(Definitions.Select(e => e.Id).ToArray());
        Flags = Definitions.SelectMany(d => d.Triggers.Select(t => Text(t, "flag")).Append(d.UnlessFlag)).Where(f => f.Length > 0).ToHashSet(StringComparer.Ordinal);
    }
    /// <summary>Validates all independent issues without mutating the world.</summary>
    public static SystemValidationReport Validate(string json, StarSystem system) => Parse(json, system).Report;
    /// <summary>Loads a definition, or throws with its aggregate error report.</summary>
    public static EventScenario LoadFromJson(string json, StarSystem system)
    {
        var parsed = Parse(json, system);
        if (parsed.Report.HasErrors) throw new InvalidDataException(parsed.Report.ToString());
        return new EventScenario(parsed.Root);
    }
    /// <summary>One definition holding the events of both, in order. Not validated here.</summary>
    internal static string Merge(EventScenario first, EventScenario second)
    {
        var events = new[] { first, second }.SelectMany(s => { using var doc = JsonDocument.Parse(s.DefinitionJson); return doc.RootElement.GetProperty("events").EnumerateArray().Select(e => e.Clone()).ToArray(); });
        return JsonSerializer.Serialize(new { events });
    }
    internal static string Text(JsonElement e, string name, string fallback = "") =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : fallback;
    internal static double Number(JsonElement e, string name, double fallback = 0) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double n) ? n : fallback;
    internal static Vec3d Vector(JsonElement e, string name)
    {
        var v = e.GetProperty(name);
        return new(v[0].GetDouble(), v[1].GetDouble(), v[2].GetDouble());
    }
    internal static JsonElement[] Resolution(JsonElement effect) => effect.TryGetProperty("resolution", out var r)
        ? r.GetProperty("effects").EnumerateArray().ToArray() : [];

    private static (JsonElement Root, SystemValidationReport Report) Parse(string json, StarSystem system)
    {
        ArgumentNullException.ThrowIfNull(json); ArgumentNullException.ThrowIfNull(system);
        var issues = new List<ValidationIssue>();
        void Error(string path, string rule, string message) => issues.Add(new(ValidationSeverity.Error, path, rule, message));
        JsonElement root;
        try
        {
            if (Encoding.UTF8.GetByteCount(json) > 1048576) { Error("events", "event-limit", "Definition exceeds 1 MiB."); return (default, new(issues)); }
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 32 });
            root = doc.RootElement.Clone();
        }
        catch (JsonException ex) { Error("events", "event-syntax", ex.Message); return (default, new(issues)); }
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("events", out var array) || array.ValueKind != JsonValueKind.Array)
        { Error("events", "event-schema", "Root must contain an events array."); return (root, new(issues)); }
        Properties(root, "events", "events", Error);
        if (array.GetArrayLength() > 256) { Error("events", "event-limit", "At most 256 events are allowed."); return (root, new(issues)); }
        var entries = array.EnumerateArray().ToArray();
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var dependencies = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var outputs = new Dictionary<string, string>(StringComparer.Ordinal);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var impactors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            if (e.ValueKind != JsonValueKind.Object) { Error("events", "event-schema", "Each event must be an object."); continue; }
            string id = Text(e, "id");
            if (string.IsNullOrWhiteSpace(id)) Error("events", "event-schema", "Event id must be nonempty.");
            else if (!ids.TryAdd(id, ids.Count)) Error($"events/{id}", "event-duplicate-id", $"Duplicate id '{id}'.");
            dependencies.TryAdd(id, []);
            foreach (var t in Triggers(e))
                if (t.ValueKind == JsonValueKind.Object && Text(t, "type") == "afterEvent") dependencies[id].Add(Text(t, "eventId"));
            foreach (var f in Effects(e)) CollectOutputs(f, id);
        }
        void CollectOutputs(JsonElement f, string id)
        {
            if (f.ValueKind != JsonValueKind.Object) return;
            string type = Text(f, "type"), name = Text(f, "name");
            if (type is "spawnIntruder" or "formMoon")
            {
                if (!string.IsNullOrWhiteSpace(name) && (!outputs.TryAdd(name, id) || system.Bodies.Any(b => b.Name == name)))
                    Error($"events/{id}", "event-duplicate-output", $"Body output '{name}' already exists.");
            }
            if (type == "spawnImpactor" && !impactors.TryAdd(Text(f, "name", id + "-impactor"), id))
                Error($"events/{id}", "event-duplicate-output", $"Impactor '{Text(f, "name", id + "-impactor")}' already exists.");
            if (type == "spawnDebris" && !string.IsNullOrWhiteSpace(name) && !fields.TryAdd(name, id))
                Error($"events/{id}", "event-duplicate-output", $"Field output '{name}' already exists.");
            if (type == "disrupt" && f.TryGetProperty("fragments", out var fragments))
            {
                string[] names = fragments.ValueKind == JsonValueKind.Array ? fragments.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => Text(x, "name")).ToArray()
                    : fragments.ValueKind == JsonValueKind.Number && fragments.TryGetInt32(out int count) && count is >= 0 and <= 32 ? Enumerable.Range(0, count).Select(i => $"{id}-fragment-{i}").ToArray() : [];
                foreach (string fragment in names)
                    if (!string.IsNullOrWhiteSpace(fragment) && (!outputs.TryAdd(fragment, id) || system.Bodies.Any(b => b.Name == fragment))) Error($"events/{id}", "event-duplicate-output", $"Fragment '{fragment}' already exists.");
            }
            if (f.TryGetProperty("resolution", out var r) && r.ValueKind == JsonValueKind.Object)
                foreach (var nested in Effects(r)) CollectOutputs(nested, id);
        }
        bool Depends(string id, string predecessor, HashSet<string>? seen = null)
        {
            seen ??= [];
            if (!seen.Add(id) || !dependencies.TryGetValue(id, out var next)) return false;
            return next.Contains(predecessor) || next.Any(n => Depends(n, predecessor, seen));
        }
        foreach (var pair in dependencies)
        {
            foreach (string dep in pair.Value)
                if (!ids.ContainsKey(dep)) Error($"events/{pair.Key}", "event-missing-dependency", $"Unknown predecessor '{dep}'.");
            if (Depends(pair.Key, pair.Key)) Error($"events/{pair.Key}", "event-circular-dependency", "Dependency cycle detected.");
        }
        foreach (var e in entries)
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            string id = Text(e, "id"), path = $"events/{id}";
            Properties(e, "id trigger triggers effects unlessFlag expiresWith", path, Error);
            if (e.TryGetProperty("unlessFlag", out var unless) && (unless.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(unless.GetString()))) Error(path, "event-schema", "'unlessFlag' must be nonempty text.");
            if (e.TryGetProperty("expiresWith", out var expiry) && (expiry.ValueKind != JsonValueKind.String || expiry.GetString() == id || !ids.ContainsKey(expiry.GetString()!)))
                Error(path, "event-missing-dependency", $"'expiresWith' must name another event, not '{expiry}'.");
            bool single = e.TryGetProperty("trigger", out var one), multiple = e.TryGetProperty("triggers", out var many);
            if (single == multiple || single && one.ValueKind != JsonValueKind.Object || multiple && many.ValueKind != JsonValueKind.Array)
                Error(path, "event-schema", "Specify one trigger object or a triggers array.");
            var triggers = Triggers(e).ToArray(); var effects = Effects(e).ToArray();
            if (triggers.Length is < 1 or > 8 || effects.Length is < 1 or > 32)
                Error(path, "event-limit", "Require 1–8 triggers and 1–32 effects.");
            foreach (var t in triggers) ValidateNode(t, true, path, id, false);
            foreach (var f in effects) ValidateNode(f, false, path, id, false);
            int openers = effects.Count(f => f.ValueKind == JsonValueKind.Object && (Text(f, "type") == "promoteNBody" || Text(f, "type") == "spawnIntruder" && Text(f, "mode") == "nbody"));
            if (openers == 0 && effects.Any(f => f.ValueKind == JsonValueKind.Object && Text(f, "type") == "collide"))
                Error(path, "event-incompatible-effects", "collide belongs with the window in which two worlds meet: beside promoteNBody, or in its resolution.");
            if (openers > 1 || effects.Length > 1 && effects.Any(f => f.ValueKind == JsonValueKind.Object && Text(f, "type") == "spawnImpactor"))
                Error(path, "event-incompatible-effects", "Only one window opener; spawnImpactor must be a separate event.");
        }
        return (root, new(issues));

        void ValidateNode(JsonElement node, bool trigger, string path, string id, bool resolution)
        {
            if (node.ValueKind != JsonValueKind.Object) { Error(path, "event-schema", "Trigger/effect must be an object."); return; }
            string type = Text(node, "type"); path += "/" + type;
            if (!(trigger ? TriggerFields : EffectFields).TryGetValue(type, out string? allowed))
            { Error(path, trigger ? "event-unknown-trigger" : "event-unknown-effect", $"Unknown type '{type}'."); return; }
            Properties(node, "type " + allowed, path, Error);
            ValidateShape(node, type, path, Error);
            if (resolution && (type is "promoteNBody" or "spawnImpactor" || type == "spawnIntruder" && Text(node, "mode") == "nbody"))
                Error(path, "event-incompatible-effects", "Resolution cannot spawn vessels or open another window.");
            foreach (var p in node.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Number && (!p.Value.TryGetDouble(out double number) || !double.IsFinite(number)))
                    Error(path + "/" + p.Name, "event-invalid-number", "Value must be finite.");
            }
            string[] required = (RequiredFields.GetValueOrDefault(type) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (string key in required) if (!node.TryGetProperty(key, out _)) Error(path, "event-schema", $"Missing '{key}'.");
            foreach (string key in new[] { "target", "parent", "bodyA", "bodyB" })
                if (node.TryGetProperty(key, out var v)) Body(v, path + "/" + key, id, resolution);
            if (node.TryGetProperty("bodies", out var bodies))
            {
                if (bodies.ValueKind != JsonValueKind.Array || bodies.GetArrayLength() is < 1 or > 32) Error(path, "event-limit", "Window needs 1–32 bodies.");
                else { var names = new HashSet<string>(); foreach (var participant in bodies.EnumerateArray()) { Body(participant, path, id, resolution || type == "spawnIntruder" && participant.ToString() == Text(node, "name")); if (!names.Add(participant.ToString())) Error(path, "nbody-duplicate-body", "Duplicate participant."); if (participant.ToString() == system.Root.Name) Error(path, "nbody-root-participant", "Root cannot participate."); } }
            }
            foreach (string key in new[] { "position", "velocity", "direction", "deltaV" })
                if (node.TryGetProperty(key, out var v) && (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 3 || v.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number || !x.TryGetDouble(out double n) || !double.IsFinite(n))))
                    Error(path, "event-schema", $"'{key}' must be three finite SI numbers.");
                else if (v.ValueKind == JsonValueKind.Array && v.EnumerateArray().Any(x => Math.Abs(x.GetDouble()) > Largest(key)))
                    Error(path + "/" + key, "event-invalid-number", $"No component may exceed {Largest(key)}.");
            foreach (string key in NumericFields)
                if (node.TryGetProperty(key, out var v) && (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double n) || !double.IsFinite(n) || n < 0 && key != "seconds" || n == 0 && PositiveFields.Contains(key) || Math.Abs(n) > Largest(key)))
                    Error(path + "/" + key, "event-invalid-number",
                        $"Expected a finite nonnegative number (positive for sizes/mass/scales), at most {Largest(key)}.");
            foreach (string key in new[] { "name", "eventId", "sourceField", "flag", "impactor" })
                if (node.TryGetProperty(key, out var v) && (v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString()))) Error(path, "event-schema", $"'{key}' must be nonempty text.");
            if (Text(node, "impactor") is { Length: > 0 } rock && (!impactors.TryGetValue(rock, out var thrower) || !trigger && !Depends(id, thrower)))
                Error(path, "event-missing-output", $"Impactor '{rock}' must be spawned by {(trigger ? "an event in this definition" : "a predecessor event (use afterEvent)")}.");
            if (node.TryGetProperty("sourceField", out var field) && (!fields.TryGetValue(field.ToString(), out var owner) || !Depends(id, owner))) Error(path, "event-missing-output", "Source field must come from a predecessor event.");
            if (node.TryGetProperty("removeDebrisFields", out var removals) && removals.ValueKind == JsonValueKind.Array)
                foreach (var removal in removals.EnumerateArray())
                    if (!fields.TryGetValue(removal.ToString(), out var fieldOwner) || !Depends(id, fieldOwner))
                        Error(path, "event-missing-output", "Removed fields must come from predecessor events.");
            if (node.TryGetProperty("seed", out var seed) && (seed.ValueKind != JsonValueKind.Number || !seed.TryGetUInt64(out _))) Error(path, "event-invalid-number", "Seed must be an unsigned 64-bit integer.");
            if (node.TryGetProperty("aim", out var course) && course.ValueKind == JsonValueKind.Object)
                foreach (string key in new[] { "body", "at" })
                {
                    if (!course.TryGetProperty(key, out var sent)) continue; Body(sent, path + "/aim", id, false);
                    if (!node.TryGetProperty("bodies", out var inside) || inside.ValueKind != JsonValueKind.Array || !inside.EnumerateArray().Any(b => b.ToString() == sent.ToString())) Error(path + "/aim", "event-schema", $"'{sent}' must be among the bodies of the window.");
                }
            if (type == "spawnIntruder")
            {
                if (node.TryGetProperty("encounter", out var meeting) && meeting.ValueKind == JsonValueKind.Object)
                {
                    if (meeting.TryGetProperty("body", out var met)) Body(met, path + "/encounter", id, false);
                    if (Text(node, "parent") != system.Root.Name) Error(path, "event-schema", "An encounter is flown round the root body; make it the parent.");
                }
                if (Text(node, "mode") is not ("soi" or "nbody")) Error(path, "event-schema", "mode must be soi or nbody.");
                if (NumberSafe(node, "mu") > system.Root.GravitationalParameter) issues.Add(new(ValidationSeverity.Warning, path, "intruder-mass-exceeds-root", "Intruder exceeds root mu; the fixed-root approximation may be poor."));
            }
            if (type == "onProximity" && system.Bodies.FirstOrDefault(b => b.Name == Text(node, "bodyA")) is { } a && system.Bodies.FirstOrDefault(b => b.Name == Text(node, "bodyB")) is { } b)
            {
                if (a.Parent == b.Parent && a.Orbit is { } oa && b.Orbit is { } ob && oa.Eccentricity < 1 && ob.Eccentricity < 1 && Math.Max(oa.PeriapsisRadius - ob.ApoapsisRadius, ob.PeriapsisRadius - oa.ApoapsisRadius) > NumberSafe(node, "distanceMeters"))
                    Error(path, "event-impossible-proximity", "Finite orbital radial ranges are provably disjoint at this distance.");
            }
            if (node.TryGetProperty("resolution", out var r))
            {
                if (r.ValueKind != JsonValueKind.Object) Error(path, "event-schema", "resolution must contain effects.");
                else { Properties(r, "effects", path, Error); var nested = Effects(r).ToArray(); if (nested.Length is < 1 or > 32) Error(path, "event-limit", "Resolution requires 1–32 effects."); foreach (var f in nested) ValidateNode(f, false, path, id, true); }
            }
        }
        void Body(JsonElement value, string path, string id, bool allowOwnOutput)
        {
            string name = value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            if (!system.Bodies.Any(b => b.Name == name) && !(outputs.TryGetValue(name, out var owner) && (Depends(id, owner) || allowOwnOutput && owner == id && entries.Any(e =>
                    e.ValueKind == JsonValueKind.Object && Text(e, "id") == id && Effects(e).Any(f => f.ValueKind == JsonValueKind.Object &&
                    Text(f, "type") == "spawnIntruder" && Text(f, "mode") == "nbody" && Text(f, "name") == name)))))
                Error(path, "event-unknown-body", $"Unknown body '{name}'; use an existing body or a predecessor's output.");
        }
    }
    private static double NumberSafe(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double n) ? n : 0;
    private static IEnumerable<JsonElement> Triggers(JsonElement e) => e.TryGetProperty("trigger", out var one) ? new[] { one } : e.TryGetProperty("triggers", out var many) && many.ValueKind == JsonValueKind.Array ? many.EnumerateArray().ToArray() : [];
    private static IEnumerable<JsonElement> Effects(JsonElement e) => e.TryGetProperty("effects", out var many) && many.ValueKind == JsonValueKind.Array ? many.EnumerateArray().ToArray() : [];
    private static void Properties(JsonElement e, string allowed, string path, Action<string, string, string> error)
    {
        var names = new HashSet<string>(allowed.Split(' ', StringSplitOptions.RemoveEmptyEntries)); var seen = new HashSet<string>();
        foreach (var p in e.EnumerateObject())
        { if (!names.Contains(p.Name)) error(path, "event-unknown-parameter", $"Unknown parameter '{p.Name}'."); if (!seen.Add(p.Name)) error(path, "event-schema", $"Duplicate property '{p.Name}'."); }
    }
    private static readonly Dictionary<string, string> TriggerFields = new()
    {
        ["atTime"] = "seconds",
        ["afterEvent"] = "eventId delaySeconds",
        ["onProximity"] = "bodyA bodyB distanceMeters",
        ["onImpact"] = "target impactor",
        ["onVesselProximity"] = "target distanceMeters",
        ["onFlag"] = "flag"
    };
    private static readonly Dictionary<string, string> EffectFields = new()
    {
        ["spawnImpactor"] = "name target massKg radiusMeters approachSpeed impactLatitude impactLongitude startAltitude dragArea entryAngleDegrees headingDegrees",
        ["spawnIntruder"] = "name parent mu radiusMeters position velocity encounter mode bodies options resolution blackHole",
        ["promoteNBody"] = "bodies options resolution aim",
        ["collide"] = "debrisParticles seed",
        ["disrupt"] = "target fragments debrisParticles seed bandHalfWidthFraction settled",
        ["addCrater"] = "target direction radiusMeters depthMeters rimHeightMeters impactor",
        ["nudgeBody"] = "target deltaV",
        ["setAtmosphere"] = "target atmosphere",
        ["spawnDebris"] = "name parent seed particleCount totalMassKg minPeriapsis maxApoapsis maxInclination meanParticleRadius dragArea",
        ["formMoon"] = "sourceField name density",
        ["removeBody"] = "target removeDebrisFields onlyIfUnbound"
    };
    private static readonly Dictionary<string, string> RequiredFields = new()
    {
        ["atTime"] = "seconds",
        ["afterEvent"] = "eventId delaySeconds",
        ["onProximity"] = "bodyA bodyB distanceMeters",
        ["onImpact"] = "target",
        ["onVesselProximity"] = "target distanceMeters",
        ["onFlag"] = "flag",
        ["nudgeBody"] = "target deltaV",
        ["spawnImpactor"] = "target massKg radiusMeters approachSpeed impactLatitude impactLongitude",
        ["spawnIntruder"] = "name parent mu mode",
        ["promoteNBody"] = "bodies",
        ["disrupt"] = "target fragments debrisParticles seed",
        ["addCrater"] = "target",
        ["setAtmosphere"] = "target atmosphere",
        ["spawnDebris"] = "name parent particleCount totalMassKg minPeriapsis maxApoapsis maxInclination meanParticleRadius",
        ["formMoon"] = "sourceField name density",
        ["removeBody"] = "target"
    };
    private static readonly HashSet<string> NumericFields = new("seconds delaySeconds distanceMeters massKg radiusMeters approachSpeed startAltitude dragArea mu particleCount totalMassKg minPeriapsis maxApoapsis maxInclination meanParticleRadius density depthMeters rimHeightMeters debrisParticles bandHalfWidthFraction".Split(' '));
    /// <summary>Far beyond any world, and small enough that dates stay whole ticks and squares stay finite.</summary>
    private static double Largest(string field) => field switch
    {
        "seconds" or "delaySeconds" => 1e13,
        "approachSpeed" or "velocity" or "deltaV" => 1e9,
        "position" or "distanceMeters" or "startAltitude" or "minPeriapsis" or "maxApoapsis" => 1e20,
        "radiusMeters" or "depthMeters" or "rimHeightMeters" or "meanParticleRadius" => 1e12,
        _ => 1e35,
    };
    private static readonly HashSet<string> PositiveFields = new("distanceMeters massKg radiusMeters approachSpeed startAltitude mu particleCount totalMassKg minPeriapsis maxApoapsis meanParticleRadius density depthMeters debrisParticles bandHalfWidthFraction".Split(' '));
}
