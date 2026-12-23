using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Engine.Core;

namespace Engine.Sim;

public sealed partial class ScenarioEventController
{
    private bool _preflight;
    private string? _outcomeDetail;
    private void Start(int index)
    {
        _outcomeDetail = null;
        var effects = Scenario.Definitions[index].Effects;
        var opener = effects.FirstOrDefault(IsOpener);
        if (opener.ValueKind != JsonValueKind.Undefined)
        {
            // Replay on an isolated snapshot before publishing a new body
            // plus its window. The actual commit/promotion sees identical data.
            if (!_preflight)
            {
                var clone = SaveGame.CloneForPreflight(_system, _clock, _vessels, _bodies);
                var preview = clone.BodyController.Events!;
                preview._preflight = true; preview.Start(index);
            }
            if (EventScenario.Text(opener, "type") == "spawnIntruder") ApplyBodyEffects(index, [opener], null);
            var names = opener.TryGetProperty("bodies", out var list) ? list.EnumerateArray().Select(x => x.GetString()!).ToList() : [];
            if (EventScenario.Text(opener, "type") == "spawnIntruder" && !names.Contains(EventScenario.Text(opener, "name"))) names.Add(EventScenario.Text(opener, "name"));
            var bodies = names.Select(n => _system[n]).ToArray(); var window = _bodies.PromoteToNBody(bodies, Options(opener), Course(opener, bodies));
            _windowOwners.Add(_states[index].Id, window.Id);
            SetState(index, ScenarioEventPhase.Running); return;
        }
        if (effects.Length == 1 && EventScenario.Text(effects[0], "type") == "spawnImpactor")
        {
            var effect = effects[0]; var parent = _system[EventScenario.Text(effect, "target")];
            double latitude = EventScenario.Number(effect, "impactLatitude") * Math.PI / 180;
            double longitude = EventScenario.Number(effect, "impactLongitude") * Math.PI / 180;
            Vec3d normal = new(Math.Cos(latitude) * Math.Cos(longitude), Math.Sin(latitude), Math.Cos(latitude) * Math.Sin(longitude));
            if (parent.Rotation is { } rotation) normal = rotation.ToParentRelative(normal, _clock.CurrentSeconds);
            double radius = EventScenario.Number(effect, "radiusMeters"), start = EventScenario.Number(effect, "startAltitude", parent.Radius);
            if (effect.TryGetProperty("entryAngleDegrees", out _))
            {
                Vec3d site = new(Math.Cos(latitude) * Math.Cos(longitude), Math.Sin(latitude), Math.Cos(latitude) * Math.Sin(longitude));
                _vessels.SpawnScenarioImpactor(EventScenario.Text(effect, "name", _states[index].Id + "-impactor"), parent,
                    ImpactApproach.StateBefore(parent, site, EventScenario.Number(effect, "approachSpeed"), EventScenario.Number(effect, "entryAngleDegrees") * Math.PI / 180,
                        EventScenario.Number(effect, "headingDegrees") * Math.PI / 180, start, _clock.CurrentSeconds),
                    EventScenario.Number(effect, "massKg"), radius, EventScenario.Number(effect, "dragArea", 0));
                SetState(index, ScenarioEventPhase.Resolved); return;
            }
            _vessels.SpawnScenarioImpactor(EventScenario.Text(effect, "name", _states[index].Id + "-impactor"), parent,
                new(normal * (parent.Radius + start),
                    -normal * EventScenario.Number(effect, "approachSpeed")),
                EventScenario.Number(effect, "massKg"), radius, EventScenario.Number(effect, "dragArea", 0));
        }
        else ApplyBodyEffects(index, effects, null);
        SetState(index, ScenarioEventPhase.Resolved, detail: _outcomeDetail);
    }
    /// <summary>In how many steps an aimed event may be put off, up to twice the time it asked for.</summary>
    private const int Delays = 16;
    private (CelestialBody, OrbitalState)? Course(JsonElement opener, CelestialBody[] bodies)
    {
        if (!opener.TryGetProperty("aim", out var a)) return null; CelestialBody body = _system[EventScenario.Text(a, "body")], at = _system[EventScenario.Text(a, "at")];
        // Where two moons stand is a matter of the date, and from some places the way in that time would lead through their planet. Then it takes a little longer.
        double after = EventScenario.Number(a, "afterSeconds"), sine = EventScenario.Number(a, "impactParameter", 0); var rehearse = _bodies.Rehearse(bodies, Options(opener), body, at);
        for (int later = 0; ; later++)
            try { return (body, new CollisionCourse(after * (1 + later / (double)Delays), sine).Aim(body, at, _clock.CurrentSeconds, rehearse)); }
            catch (InvalidOperationException) when (later < Delays) { }
    }
    private static NBodyWindowOptions Options(JsonElement e)
    {
        // One that is aimed and still misses is not waited for for years.
        double longest = e.TryGetProperty("aim", out var aim) ? Math.Min(1e8, 3 * EventScenario.Number(aim, "afterSeconds") + 21600) : 1e8;
        if (!e.TryGetProperty("options", out var o)) return new(MaxWindowSimSeconds: longest);
        return new(EventScenario.Number(o, "relativeTolerance", 1e-10), EventScenario.Number(o, "absolutePositionToleranceMeters", 1e-3),
            EventScenario.Number(o, "absoluteVelocityToleranceMetersPerSecond", 1e-6), EventScenario.Number(o, "maxWindowSimSeconds", longest));
    }
    private ulong Seed(JsonElement effect, string id)
    {
        if (effect.ValueKind == JsonValueKind.Object && effect.TryGetProperty("seed", out var s)) return s.GetUInt64();
        ulong seed = _bodies.MasterSeed;
        foreach (char c in id) seed = unchecked((seed ^ c) * 1099511628211UL);
        return seed;
    }
    private void ApplyBodyEffects(int index, JsonElement[] effects, NBodyWindow? window, BodyImpactEventArgs? contact = null)
    {
        BodyStateController.CollisionPlan? collision = null;
        _outcomeDetail = null;
        var tx = _bodies.BeginTransaction();
        var bindings = new List<(string Name, int Id)>();
        var spent = new List<Vessel>();
        string id = _states[index].Id;
        int nextField = _bodies.NextDebrisFieldIdInternal;
        foreach (var effect in effects)
        {
            string type = EventScenario.Text(effect, "type");
            switch (type)
            {
                case "addCrater" when EventScenario.Text(effect, "impactor") is { Length: > 0 } rock:
                    var struck = _system[EventScenario.Text(effect, "target")];
                    var impactor = _vessels.Vessels.FirstOrDefault(v => v.Name == rock && v.Mode == VesselMode.Landed && ReferenceEquals(v.Parent, struck))
                        ?? throw new KeyNotFoundException($"Impactor '{rock}' has not struck {struck.Name}.");
                    Vec3d spot = impactor.LandedBodyFixedPosition.Normalized();
                    tx.AddCrater(struck, effect.TryGetProperty("radiusMeters", out _)
                        ? new Crater(spot, EventScenario.Number(effect, "radiusMeters"), EventScenario.Number(effect, "depthMeters"), EventScenario.Number(effect, "rimHeightMeters"))
                        : CraterScaling.FromImpact(spot, impactor.MassKg, impactor.TouchdownSpeed, struck.GravitationalParameter / (struck.Radius * struck.Radius)));
                    spent.Add(impactor); break;
                case "nudgeBody":
                    var pushed = _system[EventScenario.Text(effect, "target")];
                    var before = pushed.ParentRelativeState(_clock.CurrentSeconds); Vec3d push = EventScenario.Vector(effect, "deltaV");
                    Vec3d ahead = before.Velocity.Normalized(), across = Vec3d.Cross(before.Position, before.Velocity).Normalized();
                    tx.SetState(pushed, new(before.Position, before.Velocity + ahead * push.X + across * push.Y + Vec3d.Cross(ahead, across) * push.Z));
                    break;
                case "addCrater":
                    tx.AddCrater(_system[EventScenario.Text(effect, "target")], new Crater(EventScenario.Vector(effect, "direction"), EventScenario.Number(effect, "radiusMeters"), EventScenario.Number(effect, "depthMeters"), EventScenario.Number(effect, "rimHeightMeters")));
                    break;
                case "setAtmosphere":
                    var atmosphere = effect.GetProperty("atmosphere");
                    tx.SetAtmosphere(_system[EventScenario.Text(effect, "target")], atmosphere.ValueKind == JsonValueKind.Null ? null :
                        new AtmosphereModel(EventScenario.Number(atmosphere, "seaLevelDensity"), EventScenario.Number(atmosphere, "scaleHeight"), EventScenario.Number(atmosphere, "topAltitude"), EventScenario.Text(atmosphere, "composition")));
                    break;
                case "removeBody" when effect.TryGetProperty("onlyIfUnbound", out var condition) && condition.GetBoolean() && Bound(_system[EventScenario.Text(effect, "target")]):
                    break;
                case "removeBody":
                    if (effect.TryGetProperty("removeDebrisFields", out var fields))
                        foreach (var name in fields.EnumerateArray()) tx.RemoveDebrisField(Field(name.GetString()!));
                    tx.RemoveBody(_system[EventScenario.Text(effect, "target")]); break;
                case "spawnDebris":
                    tx.SpawnDebris(new DebrisFieldSpec(_system[EventScenario.Text(effect, "parent")], Seed(effect, id), checked((int)EventScenario.Number(effect, "particleCount")),
                        EventScenario.Number(effect, "totalMassKg"), EventScenario.Number(effect, "minPeriapsis"), EventScenario.Number(effect, "maxApoapsis"), EventScenario.Number(effect, "maxInclination"),
                        EventScenario.Number(effect, "meanParticleRadius"), EventScenario.Number(effect, "dragArea")));
                    bindings.Add((EventScenario.Text(effect, "name"), nextField++)); break;
                case "spawnIntruder":
                    double mu = EventScenario.Number(effect, "mu");
                    double radius = EventScenario.Number(effect, "radiusMeters", 2 * (mu / 299792458) / 299792458);
                    tx.AddBody(new BodySpec(EventScenario.Text(effect, "name"), _system[EventScenario.Text(effect, "parent")], mu, radius, IntruderState(effect)));
                    break;
                case "formMoon":
                    var field = Field(EventScenario.Text(effect, "sourceField"));
                    double mass = 0; Vec3d angular = Vec3d.Zero, barycentre = Vec3d.Zero;
                    foreach (var particle in field.Particles)
                    {
                        var state = particle.Mode == DebrisMode.Physics ? new OrbitalState(particle.PhysicsPosition, particle.PhysicsVelocity) : OrbitalMechanics.ToStateVectors(particle.Orbit, _clock.CurrentSeconds);
                        mass += particle.MassKg; angular += Vec3d.Cross(state.Position, state.Velocity) * particle.MassKg; barycentre += state.Position * particle.MassKg;
                    }
                    double density = EventScenario.Number(effect, "density");
                    var disk = MoonFormation.Resolve(field.Parent, mass, angular, density);
                    _outcomeDetail = $"Disk outcome: {disk.Outcome}.";
                    if (disk.Outcome == DiskOutcome.Moon)
                    {
                        Vec3d normal = angular.Normalized();
                        Vec3d radial = barycentre - normal * Vec3d.Dot(barycentre, normal);
                        if (radial.Length < mass * 1e-6) radial = Vec3d.Cross(normal, Math.Abs(normal.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX);
                        radial = radial.Normalized();
                        tx.RemoveDebrisField(field);
                        tx.AddBody(new BodySpec(EventScenario.Text(effect, "name"), field.Parent, mass * DisruptionPlanner.GravitationalConstant,
                            Math.Cbrt(3 * mass / (4 * Math.PI * density)), new(radial * disk.CircularRadiusMeters,
                                Vec3d.Cross(normal, radial) * Math.Sqrt(field.Parent.GravitationalParameter / disk.CircularRadiusMeters))));
                    }
                    break;
                case "collide": break; // Below, once it is known what else is asked for.
                case "disrupt":
                    StageDisruption(tx, effect, id); nextField++; break;
                default: throw new InvalidOperationException($"event-unknown-effect: {type}");
            }
        }
        // Two worlds that touch collide, unless the author has said what becomes of one of them.
        if (contact is { } hit && !tx.Touches(hit.BodyA) && !tx.Touches(hit.BodyB))
        {
            var asked = effects.FirstOrDefault(e => EventScenario.Text(e, "type") == "collide"); bool set = asked.ValueKind == JsonValueKind.Object;
            collision = _bodies.StageCollision(tx, hit, set ? Seed(asked, id) : Seed(default, id), set ? (int)EventScenario.Number(asked, "debrisParticles", BodyStateController.CollisionDebris) : BodyStateController.CollisionDebris);
            _outcomeDetail = $"{collision.Record.Smaller} and {collision.Record.Larger}: {collision.Record.Kind}.";
        }
        if (window is not null) _bodies.ResolveWindow(window, tx);
        else if (!tx.IsEmpty) _bodies.Commit(tx);
        if (collision is not null) _bodies.FinishCollision(collision);
        foreach (var binding in bindings) _fieldOutputs.Add(binding.Name, binding.Id);
        foreach (var vessel in spent) if (_vessels.Vessels.Contains(vessel)) _vessels.Remove(vessel);
    }
    private OrbitalState IntruderState(JsonElement effect)
    {
        if (!effect.TryGetProperty("encounter", out var e)) return new(EventScenario.Vector(effect, "position"), EventScenario.Vector(effect, "velocity"));
        var (state, at) = new EncounterApproach(EventScenario.Number(e, "afterSeconds"), EventScenario.Number(e, "missDistance"), EventScenario.Number(e, "semiMajorAxis"),
            EventScenario.Number(e, "approachAngleDegrees", 0) * Math.PI / 180, EventScenario.Number(e, "inclinationDegrees", 0) * Math.PI / 180,
            e.TryGetProperty("phaseDegrees", out var phase) ? phase.GetDouble() * Math.PI / 180 : null).Aim(_system[EventScenario.Text(e, "body")], _clock.CurrentSeconds);
        _outcomeDetail = $"Closest approach to {EventScenario.Text(e, "body")} at t = {at:F0} s.";
        return state;
    }
    private bool Bound(CelestialBody body)
    {
        var state = body.ParentRelativeState(_clock.CurrentSeconds);
        return state.Velocity.LengthSquared / 2 < body.Parent!.GravitationalParameter / state.Position.Length;
    }
    private DebrisField Field(string name) => _fieldOutputs.TryGetValue(name, out int id)
        ? _bodies.DebrisFields.FirstOrDefault(f => f.Id == id) ?? throw new KeyNotFoundException($"Field '{name}' was consumed.")
        : throw new KeyNotFoundException($"Field output '{name}' is not available.");
    private void StageDisruption(BodyTransaction tx, JsonElement effect, string eventId)
    {
        var target = _system[EventScenario.Text(effect, "target")];
        if (target.Parent is null) throw new InvalidOperationException("Root cannot be disrupted.");
        var plan = DisruptionPlanner.PlanRing(target, checked((int)EventScenario.Number(effect, "debrisParticles")), Seed(effect, eventId), EventScenario.Number(effect, "bandHalfWidthFraction", .3), _clock.CurrentSeconds,
            effect.TryGetProperty("settled", out var settled) && settled.GetBoolean());
        var source = target.ParentRelativeState(_clock.CurrentSeconds);
        var fragments = effect.GetProperty("fragments");
        int count = fragments.ValueKind == JsonValueKind.Array ? fragments.GetArrayLength() : fragments.GetInt32();
        var fractions = new double[count]; var directions = new Vec3d[count]; var names = new string[count];
        double fraction = 0; Vec3d centre = Vec3d.Zero;
        for (int i = 0; i < count; i++)
        {
            fractions[i] = fragments.ValueKind == JsonValueKind.Array ? EventScenario.Number(fragments[i], "fraction") : .5 / count;
            directions[i] = fragments.ValueKind == JsonValueKind.Array ? EventScenario.Vector(fragments[i], "direction") : new(Math.Cos(Math.Tau * i / count), Math.Sin(Math.Tau * i / count), 0);
            names[i] = fragments.ValueKind == JsonValueKind.Array ? EventScenario.Text(fragments[i], "name") : $"{eventId}-fragment-{i}";
            fraction += fractions[i]; centre += directions[i] * fractions[i];
        }
        if (fraction >= 1) throw new ArgumentException("Fragment fractions must leave positive debris mass.");
        if (count > 0) centre /= fraction;
        double spread = Math.Max(target.Radius * 4, target.SoiRadius * 2);
        for (int i = 0; i < count; i++)
            tx.AddBody(new BodySpec(names[i], target.Parent, target.GravitationalParameter * fractions[i], target.Radius * Math.Cbrt(fractions[i]),
                new(source.Position + (directions[i] - centre) * spread, source.Velocity)));
        tx.RemoveBody(target);
        double remainder = 1 - fraction;
        tx.SpawnDebrisFromPlan(new DisruptionPlan(plan.FieldSpec with { TotalMassKg = plan.PlannedTotalMass * remainder },
            plan.ParticleMasses.Select(m => m * remainder).ToArray(), plan.ParticleOrbits, plan.PlannedTotalMass * remainder, plan.PlannedAngularMomentum * remainder));
    }
}
