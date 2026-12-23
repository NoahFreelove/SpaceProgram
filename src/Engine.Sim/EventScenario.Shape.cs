using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Engine.Sim;

public sealed partial class EventScenario
{
    private static void ValidateShape(JsonElement node, string type, string path, Action<string, string, string> error)
    {
        void Fail(string message, string rule = "event-schema") => error(path, rule, message);
        void Num(JsonElement e, string key, double minimum, double maximum, bool integer = false)
        {
            if (!e.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double n) || !double.IsFinite(n) || n < minimum || n > maximum || integer && n != Math.Truncate(n))
                Fail($"'{key}' must be {(integer ? "an integer" : "a number")} in [{minimum}, {maximum}].", "event-invalid-number");
        }
        if (node.TryGetProperty("options", out var options))
        {
            if (options.ValueKind != JsonValueKind.Object) Fail("options must be an object.");
            else
            {
                Properties(options, "relativeTolerance absolutePositionToleranceMeters absoluteVelocityToleranceMetersPerSecond maxWindowSimSeconds", path + "/options", error);
                // Below these the rounding of a double is larger than the error asked for, and no step is ever small enough.
                foreach (var p in options.EnumerateObject())
                    Num(options, p.Name, p.Name switch { "relativeTolerance" => 1e-13, "absolutePositionToleranceMeters" => 1e-6,
                        "absoluteVelocityToleranceMetersPerSecond" => 1e-9, _ => double.Epsilon },
                        p.Name == "maxWindowSimSeconds" ? 1e8 : 1e9);
            }
        }
        if (node.TryGetProperty("blackHole", out var bh) && bh.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) Fail("blackHole must be boolean.");
        if (type == "spawnIntruder" && !node.TryGetProperty("radiusMeters", out _) && !(node.TryGetProperty("blackHole", out bh) && bh.ValueKind == JsonValueKind.True)) Fail("Supply radiusMeters or blackHole:true.");
        if (node.TryGetProperty("mode", out var mode) && mode.ValueKind != JsonValueKind.String) Fail("mode must be text.");
        if (type == "spawnIntruder" && Text(node, "mode") == "nbody" && !node.TryGetProperty("bodies", out _)) Fail("nbody intruder requires explicit bodies.");
        if (type == "spawnIntruder")
        {
            bool aimed = node.TryGetProperty("encounter", out var e), placed = node.TryGetProperty("position", out _), moving = node.TryGetProperty("velocity", out _);
            if (aimed ? placed || moving : !(placed && moving)) Fail("Give position and velocity, or an encounter instead of both.");
            if (aimed && e.ValueKind != JsonValueKind.Object) Fail("encounter must be an object.");
            else if (aimed)
            {
                Properties(e, "body afterSeconds missDistance semiMajorAxis approachAngleDegrees inclinationDegrees phaseDegrees", path + "/encounter", error);
                if (string.IsNullOrWhiteSpace(Text(e, "body"))) Fail("encounter needs the body to pass.");
                foreach (string key in new[] { "afterSeconds", "missDistance", "semiMajorAxis" }) Num(e, key, double.Epsilon, 1e20);
                foreach (string key in new[] { "approachAngleDegrees", "inclinationDegrees" }) if (e.TryGetProperty(key, out _)) Num(e, key, -80, 80);
                if (e.TryGetProperty("phaseDegrees", out _)) Num(e, "phaseDegrees", 0, 360);
            }
        }
        if (node.TryGetProperty("aim", out var aim))
        {
            if (aim.ValueKind != JsonValueKind.Object) Fail("aim must be an object.");
            else
            {
                Properties(aim, "body at afterSeconds impactParameter", path + "/aim", error); Num(aim, "afterSeconds", 60, 1e8); if (aim.TryGetProperty("impactParameter", out _)) Num(aim, "impactParameter", 0, .97);
                if (string.IsNullOrWhiteSpace(Text(aim, "body")) || string.IsNullOrWhiteSpace(Text(aim, "at")) || Text(aim, "body") == Text(aim, "at")) Fail("aim needs the body that is sent, and another one that it is sent at.");
            }
        }
        if (type == "collide" && node.TryGetProperty("debrisParticles", out _)) Num(node, "debrisParticles", 8, BodyStateController.MaxDebrisParticles, true);
        if (type == "spawnImpactor")
        {
            Num(node, "impactLatitude", -90, 90); Num(node, "impactLongitude", -180, 180);
            bool angled = node.TryGetProperty("entryAngleDegrees", out _), headed = node.TryGetProperty("headingDegrees", out _);
            if (angled != headed) Fail("entryAngleDegrees and headingDegrees go together.");
            if (angled) { Num(node, "entryAngleDegrees", 5, 85); if (headed) Num(node, "headingDegrees", 0, 360); }
        }
        if (type == "spawnDebris")
        {
            Num(node, "particleCount", 1, BodyStateController.MaxDebrisParticles, true);
            if (node.TryGetProperty("maxInclination", out _)) Num(node, "maxInclination", 0, Math.PI);
            if (NumberSafe(node, "minPeriapsis") >= NumberSafe(node, "maxApoapsis")) Fail("minPeriapsis must be below maxApoapsis.", "event-invalid-number");
        }
        if (type == "addCrater")
        {
            bool where = node.TryGetProperty("direction", out _), who = node.TryGetProperty("impactor", out _);
            int sizes = new[] { "radiusMeters", "depthMeters", "rimHeightMeters" }.Count(k => node.TryGetProperty(k, out _));
            if (where == who) Fail("Give either a direction or the impactor that makes the crater.");
            if (sizes != 3 && !(who && sizes == 0)) Fail("Give radiusMeters, depthMeters and rimHeightMeters; only an impactor's crater may leave all three out.");
        }
        if (type == "removeBody" && node.TryGetProperty("onlyIfUnbound", out var unbound) && unbound.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) Fail("onlyIfUnbound must be boolean.");
        if (type == "addCrater" && node.TryGetProperty("direction", out var direction) && direction.ValueKind == JsonValueKind.Array && direction.GetArrayLength() == 3 && direction.EnumerateArray().All(v => v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double n) && double.IsFinite(n)))
            if (Math.Abs(Vector(node, "direction").Length - 1) > 1e-10) Fail("Crater direction must be a unit vector.", "event-invalid-number");
        if (type == "setAtmosphere" && node.TryGetProperty("atmosphere", out var a))
        {
            if (a.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) Fail("atmosphere must be an object or null.");
            else if (a.ValueKind == JsonValueKind.Object)
            {
                Properties(a, "seaLevelDensity scaleHeight topAltitude composition", path + "/atmosphere", error);
                foreach (string key in new[] { "seaLevelDensity", "scaleHeight", "topAltitude" }) Num(a, key, double.Epsilon, 1e12);
                if (a.TryGetProperty("composition", out var composition) && composition.ValueKind != JsonValueKind.String) Fail("composition must be text.");
            }
        }
        if (node.TryGetProperty("removeDebrisFields", out var fields) && (fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() > 32 || fields.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString())))) Fail("removeDebrisFields must list at most 32 field names.");
        if (type == "disrupt")
        {
            if (node.TryGetProperty("settled", out var settled) && settled.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) Fail("settled must be boolean.");
            Num(node, "debrisParticles", 4, BodyStateController.MaxDebrisParticles, true);
            if (node.TryGetProperty("bandHalfWidthFraction", out _)) Num(node, "bandHalfWidthFraction", double.Epsilon, 1 - 1e-15);
            if (!node.TryGetProperty("fragments", out var fragments)) return;
            if (fragments.ValueKind == JsonValueKind.Number) Num(node, "fragments", 0, 32, true);
            else if (fragments.ValueKind == JsonValueKind.Array)
            {
                if (fragments.GetArrayLength() > 32) Fail("At most 32 massive fragments.", "event-limit");
                double sum = 0; var names = new HashSet<string>();
                foreach (var f in fragments.EnumerateArray())
                {
                    if (f.ValueKind != JsonValueKind.Object) { Fail("Each fragment must be an object."); continue; }
                    Properties(f, "name fraction direction", path + "/fragments", error);
                    Num(f, "fraction", double.Epsilon, 1); sum += NumberSafe(f, "fraction");
                    string name = Text(f, "name"); if (string.IsNullOrWhiteSpace(name) || !names.Add(name)) Fail("Fragment names must be nonempty and unique.");
                    if (!f.TryGetProperty("direction", out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 3 || v.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number || !x.TryGetDouble(out double n) || !double.IsFinite(n))) Fail("Fragment direction requires three finite numbers.");
                }
                if (sum >= 1) Fail("Fragment fractions must leave positive debris mass.", "event-invalid-number");
            }
            else Fail("fragments must be an integer or an array.");
        }
    }
}
