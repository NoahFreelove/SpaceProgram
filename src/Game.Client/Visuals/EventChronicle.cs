using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Client.Visuals;

/// <summary>A rock that has come, is coming or will come down.</summary>
internal sealed class Strike
{
    internal required string Name; internal required CelestialBody Body;
    /// <summary>When it enters the simulation. Before that its path is known but nothing is there yet.</summary>
    internal double Spawned;
    /// <summary>Unpowered path around the body, valid before and after <see cref="Spawned"/>.</summary>
    internal OrbitalElements Path;
    /// <summary>Moment it reaches the ground; from the simulation once that has happened.</summary>
    internal double Landing;
    internal bool Landed;
    /// <summary>Body-fixed unit vectors: the spot, and the way the rock was travelling over the ground there.</summary>
    internal Vec3d Site, Along;
    internal double RockRadius, Mass, Speed, CraterRadius, Gravity; internal float Seed;
    internal double Energy => .5 * Mass * Speed * Speed;
    internal Vec3d Ground(double time) {
        Vec3d p = Site * Body.SurfaceRadiusAt(Site); return Body.AbsolutePosition(time) + (Body.Rotation?.ToParentRelative(p, time) ?? p); }
    internal Vec3d Turned(in Vec3d bodyFixed, double time) => Body.Rotation?.ToParentRelative(bodyFixed, time) ?? bodyFixed;
}

/// <summary>A moon that has broken up, or is due to.</summary>
internal sealed class Breakup
{
    internal required string Moon; internal required string[] Fragments;
    /// <summary>When it happened, or infinity.</summary>
    internal double Broken = double.PositiveInfinity;
    /// <summary>When it is due if the calendar decides it, or infinity.</summary>
    internal double Due = double.PositiveInfinity;
}

/// <summary>What the installed universe events mean for the eye: which rock lands where and when, which moon broke up.</summary>
/// <remarks>Everything is derived from the definitions and their recorded ticks, so it is the same after loading a save
/// or warping past the moment. It is only worked out again when an event changes state.</remarks>
internal sealed class EventChronicle
{
    private static readonly ConditionalWeakTable<FlightSession, EventChronicle> All = [];
    /// <summary>The one chronicle of a session, shared by everything that asks.</summary>
    internal static EventChronicle Of(FlightSession session) => All.GetValue(session, static _ => new());

    private object? _source; private int _phase; private long _generation = -1;
    internal List<Strike> Strikes { get; } = [];
    internal List<Breakup> Breakups { get; } = [];
    /// <summary>Every body, in an array that is only rebuilt when one appears or goes.</summary>
    internal CelestialBody[] Bodies { get; private set; } = [];
    private StarSystem? _system;
    internal CelestialBody? Find(string name) { foreach (var b in Bodies) if (b.Name == name) return b; return null; }

    internal void Update(FlightSession session)
    {
        if (!ReferenceEquals(_system, session.System) || _generation != session.Bodies.Generation) { _system = session.System; Bodies = [.. session.System.Bodies]; }
        var events = session.Bodies.Events;
        if (events is null) { if (_source is not null || Strikes.Count + Breakups.Count > 0) {
            _source = null; Strikes.Clear(); Breakups.Clear(); } _generation = session.Bodies.Generation; return; }
        int phase = 17; var states = events.States;
        for (int i = 0; i < states.Count; i++) phase = HashCode.Combine(phase, (int)states[i].Phase, states[i].FinishedTick?.Ticks ?? -1);
        if (ReferenceEquals(_source, events.Scenario) && phase == _phase && _generation == session.Bodies.Generation) return;
        _source = events.Scenario; _phase = phase; _generation = session.Bodies.Generation; Strikes.Clear(); Breakups.Clear();
        using var document = JsonDocument.Parse(events.Scenario.DefinitionJson); int index = 0;
        foreach (var e in document.RootElement.GetProperty("events").EnumerateArray())
        {
            var state = states[index++]; if (!e.TryGetProperty("effects", out var effects)) continue;
            foreach (var effect in effects.EnumerateArray())
            {
                string type = Text(effect, "type");
                if (type == "spawnImpactor" && effect.TryGetProperty("entryAngleDegrees", out _)) AddStrike(session, e, effect, state);
                else if (type == "disrupt") AddBreakup(session, e, effect, state);
            }
        }
        index = 0;
        foreach (var e in document.RootElement.GetProperty("events").EnumerateArray())
        {
            var state = states[index++];
            if (state.Phase != ScenarioEventPhase.Resolved || state.FinishedTick is not { } done || !e.TryGetProperty("effects", out var effects)) continue;
            foreach (var effect in effects.EnumerateArray())
                if (Text(effect, "type") == "addCrater" && Text(effect, "impactor") is { Length: > 0 } rock && Strikes.Find(s => s.Name == rock) is {
                    } strike) Land(session, strike, Seconds(session, done));
        }
    }

    private static double Seconds(FlightSession session, SimTime tick) => session.Clock.EpochSeconds + tick.Ticks * session.Clock.FixedDeltaTime;
    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static double Number(JsonElement e, string name, double missing = 0) => e.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : missing;
    private static double Date(JsonElement e) => e.TryGetProperty("trigger", out var t) && Text(t, "type") == "atTime" ? Number(t, "seconds")
        : double.PositiveInfinity;

    private void AddStrike(FlightSession session, JsonElement e, JsonElement effect, in ScenarioEventState state)
    {
        if (state.Phase is ScenarioEventPhase.Skipped or ScenarioEventPhase.Failed || Find(Text(effect, "target")) is not { } body) return;
        if (state.Phase != ScenarioEventPhase.Resolved && Text(e, "unlessFlag") is { Length: > 0 } flag && session.Bodies.Events!.HasFlag(flag)) return;
        double spawned = state.Phase == ScenarioEventPhase.Resolved && state.FinishedTick is { } tick ? Seconds(session, tick) : Date(e);
        if (!double.IsFinite(spawned)) return;
        double latitude = Number(effect, "impactLatitude") * Math.PI / 180, longitude = Number(effect, "impactLongitude") * Math.PI / 180,
            speed = Number(effect, "approachSpeed"), mass = Number(effect, "massKg"), gravity = body.GravitationalParameter / (body.Radius * body.Radius);
        Vec3d site = new(Math.Cos(latitude) * Math.Cos(longitude), Math.Sin(latitude), Math.Cos(latitude) * Math.Sin(longitude)); OrbitalState start;
        try { start = ImpactApproach.StateBefore(body, site, speed, Number(effect, "entryAngleDegrees") * Math.PI / 180,
            Number(effect, "headingDegrees") * Math.PI / 180, Number(effect, "startAltitude", body.Radius), spawned); }
        catch (InvalidOperationException) { return; }   // the event itself will be refused for the same reason
        string name = Text(effect, "name") is { Length: > 0 } given ? given : state.Id + "-impactor";
        var strike = new Strike
        {
            Name = name, Body = body, Spawned = spawned, Path = OrbitalMechanics.FromStateVectors(start.Position, start.Velocity,
                body.GravitationalParameter, spawned), RockRadius = Number(effect, "radiusMeters", 10), Mass = mass, Speed = speed, Gravity = gravity,
            CraterRadius = CraterScaling.FromImpact(site, mass, speed, gravity).RadiusMeters, Seed = (StableHash(name) & 1023) / 1024f,
        };
        // Follow the path down to whatever ground is there.
        double t = spawned; while (t < spawned + 200000 && Height(strike, t) > 0) t += 2; double low = t - 2, high = t;
        for (int i = 0; i < 40; i++) { double mid = (low + high) / 2; if (Height(strike, mid) > 0) low = mid; else high = mid; }
        strike.Landing = high; Settle(strike, high); Strikes.Add(strike);
    }

    private static double Height(Strike s, double time) {
        var p = OrbitalMechanics.ToStateVectors(s.Path, time).Position;
        return p.Length - s.Body.SurfaceRadiusAt((s.Body.Rotation?.ToBodyFixed(p, time) ?? p).Normalized()); }

    private static void Settle(Strike s, double time)
    {
        var state = OrbitalMechanics.ToStateVectors(s.Path, time);
        Vec3d up = state.Position.Normalized(), air = state.Velocity - (s.Body.Rotation?.SurfaceVelocityAt(state.Position) ?? Vec3d.Zero),
            along = (air - up * Vec3d.Dot(air, up)).Normalized();
        s.Site = (s.Body.Rotation?.ToBodyFixed(state.Position, time) ?? state.Position).Normalized(); s.Along = s.Body.Rotation?.ToBodyFixed(along, time) ?? along;
    }

    /// <summary>Takes over what the simulation recorded: the tick of the strike and the crater nearest to where it was due.</summary>
    private static void Land(FlightSession session, Strike s, double time)
    {
        s.Landed = true; s.Landing = Math.Min(s.Landing, time); double best = .999;
        for (int i = 0; i < s.Body.Craters.Count; i++) { var c = s.Body.Craters[i]; double near = Vec3d.Dot(c.BodyFixedDirection, s.Site);
            if (near > best) { best = near; s.Site = c.BodyFixedDirection; s.CraterRadius = c.RadiusMeters; } }
        if (time - s.Landing > 5) s.Landing = time;
    }

    private void AddBreakup(FlightSession session, JsonElement e, JsonElement effect, in ScenarioEventState state)
    {
        if (state.Phase is ScenarioEventPhase.Skipped or ScenarioEventPhase.Failed) return;
        var fragments = new List<string>();
        if (effect.TryGetProperty("fragments", out var list)) foreach (var f in list.EnumerateArray()) fragments.Add(Text(f, "name"));
        var made = new Breakup { Moon = Text(effect, "target"), Fragments = [.. fragments] };
        if (state.Phase == ScenarioEventPhase.Resolved && state.FinishedTick is { } tick) made.Broken = Seconds(session, tick); else made.Due = Date(e);
        Breakups.Add(made);
    }

    private static int StableHash(string text) { uint h = 2166136261; foreach (char c in text) h = (h ^ c) * 16777619; return (int)(h & 0x3fffffff); }
}
