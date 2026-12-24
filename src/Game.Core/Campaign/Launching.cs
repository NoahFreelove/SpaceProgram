using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;

namespace Game.Core.Campaigns;

/// <summary>What the player wants to fly.</summary>
/// <param name="Crew">Roster ids; empty for a remote flight.</param>
public sealed record FlightRequest(CraftLoadout Craft, string Name, IReadOnlyList<string>? Crew = null, string? Site = null);

/// <summary>The paperwork before a launch. Launching needs <see cref="Problems"/> to be empty.</summary>
public sealed record FlightPlan(double Cost, double MassKg, double DeltaV, int Stages, int Seats, IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings)
{ public bool CanLaunch => Problems.Count == 0; }

/// <summary>Everything needed to build a craft on its pad.</summary>
public sealed record LaunchOrder(ContentDatabase Content, WorldDefinition World, CraftLoadout Craft, string VesselName, string? Site);

/// <summary>
/// The one world a career happens in, kept as a flight save. Craft left in orbit,
/// craters and broken moons are all still there at the next launch.
/// </summary>
/// <remarks>
/// A <see cref="FlightSession"/> can only be created with one new craft in an untouched
/// world, so craft are carried between worlds by moving their entries from save to save.
/// Nothing but names and the two lists is interpreted here, which keeps this independent
/// of what the flight layer stores about a craft.
/// </remarks>
internal static class Universe
{
    /// <summary>Advance calls spent on catching a world up. Only a craft that cannot coast gets near this.</summary>
    private const int Patience = 400_000;
    /// <summary>Ticks that may pass before the world is written down again, in case an encounter begins.</summary>
    private const long Stretch = 200_000;

    /// <summary>A flight save without any craft but the named ones.</summary>
    /// <remarks>The flight lists everything that ever left a hangar, down to the last spent tank. What moves
    /// about up there without being on that list was put there by the world, a rock on its way down for one, and stays.</remarks>
    internal static string Keep(string save, ICollection<string> vessels)
    {
        var (root, world) = Open(save); var kept = vessels.ToHashSet(StringComparer.Ordinal); var below = Array(world, "Vessels").Where(v => v!["RestsOn"] is JsonArray)
            .ToLookup(v => (string)v!["Name"]!, v => v!["RestsOn"]!.AsArray().Select(n => (string)n!));
        // A spent stage that one of ours lies on is not litter.
        void Hold(string name) { foreach (string under in below[name].SelectMany(n => n)) if (kept.Add(under)) Hold(under); }
        foreach (string name in vessels) Hold(name);
        Sweep(root, world, Names(root).Except(kept)); return Close(root, world);
    }
    private static void Sweep(JsonObject root, JsonObject world, IEnumerable<string> vessels)
    {
        var swept = vessels.ToHashSet(StringComparer.Ordinal);
        Remove(root, "crafts", "vesselName", swept.Contains); Remove(world, "Vessels", "Name", swept.Contains);
    }

    /// <summary>Puts a craft from its own untouched world onto the pad of this one.</summary>
    /// <param name="world">Null for the first launch of a career: the pad's own world becomes the universe.</param>
    /// <param name="due">Event sets to start now. Those that could be started are returned in <paramref name="started"/>.</param>
    /// <param name="alone">Leaves every other craft out.</param>
    internal static FlightSession Launch(FlightSession pad, string? world, double elapsed, IEnumerable<string> due, out IReadOnlyList<string> started, bool alone = false)
    {
        string own = pad.Save(), name = pad.Active.VesselName; var content = pad.Content;
        // Late in a career this is more than a megabyte of text, so it is taken apart once.
        var (root, padWorld) = Open(own); var (before, universe) = Open(world ?? own); Sweep(before, universe, alone || world is null ? Names(before) : [name]);
        var sim = Advance(universe, elapsed); long tick = sim.Clock.TickCount; started = Join(sim, due, content, pad.World); universe = Written(sim); Forget(before, sim);
        // It arrives exactly as its own world had it: the same place on its path, at a later date.
        var craft = Take(padWorld, "Vessels", "Name", name); var orbit = craft["Orbit"]!; orbit["Epoch"] = (double)orbit["Epoch"]! + (tick - pad.Clock.TickCount) * FlightSession.TickSeconds;
        Array(universe, "Vessels").Add(craft); var crafts = Array(before, "crafts"); crafts.Add(Take(root, "crafts", "vesselName", name));
        before.Remove("crafts"); root["crafts"] = crafts; root["startTick"] = tick;
        // Scripts of mods go on from one flight to the next, and programs wait on the craft they were left on.
        if (world is not null && !alone && before["computer"] is { } computer) { before.Remove("computer"); root["computer"] = computer; }
        var flight = FlightSession.Load(content, Close(root, universe)); flight.NoteOverlaps(); return flight;
    }

    /// <summary>Opens this world with another of its craft at the controls.</summary>
    /// <param name="due">Event sets to start now, as for a launch.</param>
    internal static FlightSession Resume(ContentDatabase content, WorldDefinition definition, string world, string name, double elapsed, double flownSeconds, IEnumerable<string> due,
        out IReadOnlyList<string> started)
    {
        var (root, universe) = Open(world); var sim = Advance(universe, elapsed); long tick = sim.Clock.TickCount; started = Join(sim, due, content, definition); universe = Written(sim); Forget(root, sim);
        var craft = Array(root, "crafts").First(c => (string?)c!["vesselName"] == name)!;
        root["active"] = name; root["plan"] = craft["plan"]?.DeepClone() ?? new JsonArray(); root["target"] = null; root["throttle"] = 0; root["requestedWarp"] = 1; root["paused"] = false;
        root["startTick"] = Math.Max(0, tick - (long)(flownSeconds / FlightSession.TickSeconds));
        if (root.ContainsKey("hold")) root["hold"] = null; root.Remove("warpTarget");
        return FlightSession.Load(content, Close(root, universe));
    }

    /// <summary>Takes a craft out of one stored world and puts it into that of another system, where it comes in from outside.</summary>
    /// <param name="there">The world it goes to, or null when it is the first to get there.</param>
    /// <returns>Both worlds, how long that one had to wait for it, and the path it comes in on.</returns>
    internal static (string Left, string World, double Waited, OrbitalElements Path) Carry(ContentDatabase content, WorldDefinition definition, string from, string? there, CraftLoadout design, string name, Arrival arrival)
    {
        var (root, home) = Open(from); var craft = Take(root, "crafts", "vesselName", name); var vessel = Take(home, "Vessels", "Name", name); long tick = (long)Math.Round(arrival.AtSeconds / FlightSession.TickSeconds);
        // Whatever makes warmth out of an isotope is stone cold after all that time. A panel is as good as the light that falls on it.
        for (int i = 0; i < design.Parts.Count; i++) if (design.Parts[i].Definition.GeneratorWatts > 0) { var part = Array(craft.AsObject(), "status")[i]!; part["broken"] = true; part["chargeJoules"] = 0; }
        JsonObject flight, world; double waited = 0;
        if (there is null)
        {
            // Every world goes by its own clock from the first day on, so on whatever day this begins they are where they ought to be.
            (flight, world) = Open(new FlightSession(content, definition, new(design.Assembly.Blueprint), LaunchKind.Orbit, name).Save()); Sweep(flight, world, [name]); world["Clock"]!["TickCount"] = tick;
        }
        else
        {
            (flight, world) = Open(there); long since = (long)world["Clock"]!["TickCount"]!; if (tick < since) throw new ArgumentException("It would arrive before others that are there already.", nameof(arrival));
            waited = (tick - since) * FlightSession.TickSeconds; var sim = Advance(world, waited); world = Written(sim); Forget(flight, sim);
        }
        double now = tick * FlightSession.TickSeconds; var system = Opened(world).System; var middle = arrival.Around is { } around ? system[around] : system.Root; var path = OrbitalMechanics.FromStateVectors(arrival.Coming.Position, arrival.Coming.Velocity, middle.GravitationalParameter, now);
        vessel["Parent"] = middle.Name; vessel["Mode"] = nameof(VesselMode.Rails); vessel["Orbit"] = Elements(path); foreach (string gone in (string[])["Position", "Velocity", "LandedBodyFixed", "LandedOrientation", "TouchdownSpeed"]) vessel[gone] = null;
        vessel["AngularVelocity"] = Vector(Vec3d.Zero); vessel["ThrustNewtons"] = 0; craft["plan"] = new JsonArray(); Array(world, "Vessels").Add(vessel); Array(flight, "crafts").Add(craft); flight["active"] = name; flight["startTick"] = tick;
        return (Close(root, home), Close(flight, world), waited, path);
    }

    /// <summary>Lets time go by in a stored world with nobody at any controls.</summary>
    /// <param name="flags">Raised first: what the story has said by the time the wait begins.</param>
    /// <param name="last">What the previous call returned. Late in a career a world is a megabyte of text,
    /// and time at the desk goes by in small steps, so one that nobody has touched since is not put away and taken out again.</param>
    internal static (Passed World, IReadOnlyList<string> Started) Pass(string world, double elapsed, IEnumerable<string> flags,
        IEnumerable<string> due, ContentDatabase content, WorldDefinition definition, Passed? last)
    {
        JsonObject root; SaveGame.LoadResult sim;
        if (last is not null && ReferenceEquals(last.Text, world)) (root, sim) = (last.Root, last.Sim);
        else { (root, var universe) = Open(world); sim = Opened(universe); }
        sim = Advance(sim, elapsed, flags); var started = Join(sim, due, content, definition);
        // What a set does on its first day has happened by the time anybody asks.
        if (started.Count > 0) sim.Controller.Advance(1);
        Forget(root, sim); return (new(Close(root, Written(sim)), root, sim), started);
    }
    /// <summary>A stored world together with the running one it was written from.</summary>
    internal sealed record Passed(string Text, JsonObject Root, SaveGame.LoadResult Sim);

    private static SaveGame.LoadResult Advance(JsonObject world, double seconds) => Advance(Opened(world), seconds);
    private static SaveGame.LoadResult Advance(SaveGame.LoadResult sim, double seconds, IEnumerable<string>? flags = null)
    {
        if (sim.BodyController.Events is { } events) foreach (string flag in flags ?? []) if (!events.HasFlag(flag)) events.SetFlag(flag);
        long target = sim.Clock.TickCount + (long)Math.Round(seconds / sim.Clock.FixedDeltaTime);
        if (sim.Clock.TickCount < target && sim.BodyController.NBodyWindows.Count > 0) sim = Through(Text(sim), target);
        string? before = null; long written = 0;
        for (int n = 0; n < Patience && sim.Clock.TickCount < target; n++)
        {
            bool closed = sim.BodyController.Events is not null && sim.BodyController.NBodyWindows.Count == 0 && sim.Controller.Vessels.Any(v => v.Mode == VesselMode.Rails);
            // Writing the world down costs far more than a short step.
            if (!closed) before = null; else if (before is null || sim.Clock.TickCount - written >= Stretch) (before, written) = (Text(sim), sim.Clock.TickCount);
            if (Step(sim, target) == 0) break;
            if (before is not null && sim.BodyController.NBodyWindows.Count > 0) { sim = Through(before, target); before = null; }
        }
        return sim;
    }

    /// <summary>Takes a world through an encounter between its bodies with nobody at any controls.</summary>
    /// <remarks>
    /// While bodies pull each other about, the engine integrates every free craft fifty times a second: seconds of
    /// somebody's life for each day of it. Nobody is looking at these, so craft that merely coast sit it out, and
    /// go on round the same world on the same path. One whose world did not survive is lost with it. In flight,
    /// every craft goes through it for real, and one that is left behind in the middle of it coasts on from there.
    /// </remarks>
    /// <param name="before">With the encounter about to begin, or already under way.</param>
    private static SaveGame.LoadResult Through(string before, long target)
    {
        var sim = SaveGame.Load(before); var world = JsonNode.Parse(before)!.AsObject(); double now = sim.Clock.CurrentSeconds;
        var coasting = sim.Controller.Vessels.Select(v => (v.Name, Path: v.CommandedThrustNewtons != 0 ? null : SafePath(v, now))).Where(c => c.Path is not null).Select(c => (Craft: Take(world, "Vessels", "Name", c.Name), Path: c.Path!.Value)).ToArray();
        sim = Opened(world);
        for (bool met = sim.BodyController.NBodyWindows.Count > 0; sim.Clock.TickCount < target && !(met && sim.BodyController.NBodyWindows.Count == 0); met |= sim.BodyController.NBodyWindows.Count > 0)
            if (Step(sim, target) == 0) break;
        world = Written(sim); now = sim.Clock.CurrentSeconds;
        foreach (var (craft, old) in coasting)
        {
            if (sim.System.Bodies.FirstOrDefault(b => b.Name == (string)craft["Parent"]!) is not { } parent) continue; var path = old;
            if (parent.GravitationalParameter != old.GravitationalParameter)
            {
                // Something came down on the world it goes round. The place and the motion are what they were; the pull is not. Low down it was roasted.
                var there = OrbitalMechanics.ToStateVectors(old, now); path = OrbitalMechanics.FromStateVectors(there.Position, there.Velocity, parent.GravitationalParameter, now);
                if (path.IsHyperbolic || path.PeriapsisRadius < parent.ClearRadius || path.ApoapsisRadius >= parent.SoiRadius || parent.Remade && there.Position.Length < 3 * parent.Radius) continue;
                craft["Orbit"] = Elements(path);
            }
            if ((string)craft["Mode"]! == nameof(VesselMode.Physics)) { var at = OrbitalMechanics.ToStateVectors(path, now); craft["Position"] = Vector(at.Position); craft["Velocity"] = Vector(at.Velocity); }
            Array(world, "Vessels").Add(craft);
        }
        sim = Opened(world);
        if (sim.BodyController.NBodyWindows.Count == 0)
            foreach (var v in sim.Controller.Vessels.Where(v => v.Mode == VesselMode.Physics && coasting.Any(c => (string)c.Craft["Name"]! == v.Name)).ToArray()) sim.Controller.SwitchToRails(v);
        return sim;
    }
    private static SaveGame.LoadResult Opened(JsonObject world)
    {
        var sim = SaveGame.Load(world.ToJsonString()); sim.BodyController.GivesUpHopelessWindows = true; foreach (var v in sim.Controller.Vessels) v.Unattended = true;
        var lost = Lost.GetOrCreateValue(sim.Controller); sim.BodyController.WorldsCollided += e =>
        {
            foreach (var (vessel, world) in e.OnTheGround) if (e.Collision is var c && (world == c.Larger ? c.NewGround || c.LargerIsGone : c.FarNewGround || c.SmallerIsGone)) lost.Add(vessel);
        };
        return sim;
    }
    /// <summary>Craft that stood on a world when it melted or broke up. They went with it; whoever was aboard saw it coming and left in time.</summary>
    private static readonly ConditionalWeakTable<SimulationModeController, List<Vessel>> Lost = [];
    private static long Step(SaveGame.LoadResult sim, long target)
    {
        long advanced = sim.Controller.Advance(Math.Min(target - sim.Clock.TickCount, 1_000_000)); if (!Lost.TryGetValue(sim.Controller, out var lost)) return advanced;
        foreach (var vessel in lost) if (sim.Controller.Vessels.Contains(vessel)) sim.Controller.Remove(vessel); lost.Clear(); return advanced;
    }

    /// <summary>The path of a craft that will come to no harm if nobody looks at it for a day or two, or null.
    /// Also in an encounter, where the instruments show no orbit because none is strictly true.</summary>
    internal static OrbitalElements? SafePath(Vessel v, double now)
    {
        if (v.Mode == VesselMode.Rails) return v.Orbit;
        return PathOf(v, now) is { } path && !path.IsHyperbolic && path.PeriapsisRadius > v.Parent.ClearRadius && path.SemiMajorAxis * (1 + path.Eccentricity) < v.Parent.SoiRadius ? path : null;
    }

    /// <summary>The orbit a craft is on, also right after a burn, when <see cref="Vessel.Orbit"/> still holds the one before it. Null on the ground.</summary>
    internal static OrbitalElements? PathOf(Vessel v, double now)
    {
        if (v.Mode == VesselMode.Rails) return v.Orbit;
        if (v.Mode != VesselMode.Physics) return null;
        var at = v.ParentRelativeState(now);
        try { return OrbitalMechanics.FromStateVectors(at.Position, at.Velocity, v.Parent.GravitationalParameter, now); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; } // straight up or exactly parabolic
    }
    private static JsonObject Elements(in OrbitalElements o) => new()
    { ["A"] = o.SemiMajorAxis, ["E"] = o.Eccentricity, ["I"] = o.Inclination, ["Raan"] = o.LongitudeOfAscendingNode, ["ArgPe"] = o.ArgumentOfPeriapsis, ["MeanAnomalyAtEpoch"] = o.MeanAnomalyAtEpoch, ["Epoch"] = o.EpochSeconds };
    private static JsonObject Vector(Vec3d v) => new() { ["X"] = v.X, ["Y"] = v.Y, ["Z"] = v.Z };
    /// <summary>Takes craft off the flight's list that did not live to see the present, such as those that were on a moon when it was lost.</summary>
    private static void Forget(JsonObject root, SaveGame.LoadResult sim)
    { var left = sim.Controller.Vessels.Select(v => v.Name).ToHashSet(StringComparer.Ordinal); Remove(root, "crafts", "vesselName", name => !left.Contains(name)); }
    private static string Text(SaveGame.LoadResult sim) => SaveGame.Save(sim.System, sim.Clock, sim.Controller, sim.BodyController);
    private static JsonObject Written(SaveGame.LoadResult sim) => JsonNode.Parse(Text(sim))!.AsObject();

    /// <summary>Starts event sets in a running world, with their dates counted from now. Returns those that could be:
    /// none can while an n-body encounter is under way.</summary>
    private static List<string> Join(SaveGame.LoadResult sim, IEnumerable<string> due, ContentDatabase content, WorldDefinition definition)
    {
        var joined = new List<string>();
        foreach (string id in due)
        {
            if (sim.BodyController.NBodyWindows.Count > 0) break;
            if (content.Find("events", id) is not { } entry) continue;   // waits for its mod to come back
            try
            {
                var set = content.Get<WorldEventSet>("events", id);
                sim.BodyController.AddEvents(set.Build(sim.System, set.StartFor(sim.System[definition.Site().Body], sim.Clock.CurrentSeconds)));
            }
            // What was to happen to a moon does not, once the moon is gone.
            catch (Exception) when (Outlived(content.Get<WorldEventSet>("events", id), sim.System, definition)) { }
            // This world may lack what the set needs, or be full. The calendar goes on, as if nothing had come of it.
            catch (Exception ex) when (content.Packs.Count > 1) { content.ReportIssue(entry, $"This could not begin: {ex.Message}"); }
            joined.Add(id);
        }
        return joined;
    }
    /// <summary>Whether a set is about a world that was there on the first day of the career and is not there now.</summary>
    private static bool Outlived(WorldEventSet set, StarSystem now, WorldDefinition definition)
    {
        var lost = definition.Build().Bodies.Select(b => b.Name).Except(now.Bodies.Select(b => b.Name)).ToHashSet(StringComparer.Ordinal);
        return set.Events.OfType<JsonObject>().SelectMany(e => (e["effects"] as JsonArray ?? []).OfType<JsonObject>()).Any(e => e["target"] is JsonValue v && v.TryGetValue(out string? name) && lost.Contains(name));
    }

    // ---- the save as text -------------------------------------------------

    private static (JsonObject Root, JsonObject World) Open(string save)
    { var root = JsonNode.Parse(save)!.AsObject(); return (root, JsonNode.Parse((string)root["simulation"]!)!.AsObject()); }
    private static string Close(JsonObject root, JsonObject world) { root["simulation"] = world.ToJsonString(); return root.ToJsonString(); }
    private static JsonArray Array(JsonObject o, string name) => o[name]!.AsArray();
    private static string[] Names(JsonObject root) => Array(root, "crafts").Select(c => (string)c!["vesselName"]!).ToArray();
    private static void Remove(JsonObject o, string list, string key, Func<string, bool> which)
    { var array = Array(o, list); for (int i = array.Count - 1; i >= 0; i--) if (which((string)array[i]![key]!)) array.RemoveAt(i); }
    private static JsonNode Take(JsonObject o, string list, string key, string name)
    { var array = Array(o, list); var item = array.First(x => (string?)x![key] == name)!; array.Remove(item); return item; }
}
