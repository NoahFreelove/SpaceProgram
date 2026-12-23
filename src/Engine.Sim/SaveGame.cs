using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Full sim-state save/load via System.Text.Json (Phase 5): bodies,
/// vessels, modes, time. Byte-identical round trip guaranteed
/// (acceptance a): System.Text.Json writes doubles in shortest
/// round-trippable form (the modern equivalent of "R" — the contract's
/// converter strategy, satisfied by the serializer's default and pinned by
/// tests; PRECISION.md §19), property order is DTO declaration order, the
/// newline is pinned to '\n', and every collection is ordered.
/// </summary>
/// <remarks>
/// Scope: engine sim state. USER-scheduled events hold arbitrary Actions
/// and are not serializable — game-level persistent events are game-side,
/// later. Engine-internal SOI transition events are NOT saved either:
/// they are re-predicted from the loaded state, deterministically landing
/// on the identical ticks (Invariant 6).
/// </remarks>
public static class SaveGame
{
    /// <summary>The rebuilt world from <see cref="Load"/>.</summary>
    public sealed record LoadResult(
        StarSystem System, SimClock Clock, SimulationModeController Controller,
        // v7 (Phase 13a, Task 8): the second Invariant-7 chokepoint, rebuilt
        // over the loaded system with Generation and MasterSeed restored.
        BodyStateController BodyController);

    /// <summary>Serializes the world to JSON text.</summary>
    /// <param name="bodyController">The body-state chokepoint (Phase 13a)
    /// whose <see cref="BodyStateController.Generation"/> and
    /// <see cref="BodyStateController.MasterSeed"/> are saved alongside the
    /// world (v7). A required parameter, not an overload: every other
    /// parameter here is required too, and a save silently omitting body
    /// state would be exactly the kind of missing-field regression Round 7's
    /// AutoModeSwitching and PhysicsAltitude fixes (both cited above) exist
    /// to prevent.</param>
    public static string Save(
        StarSystem system, SimClock clock, SimulationModeController controller,
        BodyStateController bodyController)
        => JsonSerializer.Serialize(Capture(system, clock, controller, bodyController), Options);

    // Preflight needs an independent, validated world, but never needs the
    // outer save document as text. Share DTO capture/restoration with v10
    // persistence so new persisted fields cannot silently miss this path.
    internal static LoadResult CloneForPreflight(
        StarSystem system, SimClock clock, SimulationModeController controller,
        BodyStateController bodyController)
        => Restore(Capture(system, clock, controller, bodyController));

    private static SaveDto Capture(
        StarSystem system, SimClock clock, SimulationModeController controller,
        BodyStateController bodyController)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(bodyController);
        // 13b hygiene (addendum B6): without this, Save would silently
        // serialize 'system' alongside a DIFFERENT system's Generation and
        // MasterSeed — two save files' body state and mutation counters
        // stitched together with no error anywhere.
        if (!bodyController.Owns(system))
            throw new ArgumentException(
                $"'bodyController' was built over a different StarSystem than 'system' " +
                $"(root '{system.Root.Name}') — Save would silently serialize a body tree " +
                "this controller was never given authority over.", nameof(bodyController));

        var vessels = new List<VesselDto>();
        foreach (Vessel vessel in controller.Vessels)
        {
            vessels.Add(new VesselDto(
                vessel.Name, vessel.Parent.Name, vessel.Mode.ToString(),
                vessel.MassKg, vessel.ExhaustVelocity,
                vessel.ThrustNewtons, ToVec(vessel.ThrustDirection),
                vessel.DragArea,
                vessel.PeakDynamicPressure, vessel.PeakHeatFluxProxy,
                OrbitDto.From(vessel.Orbit),
                vessel.Mode == VesselMode.Physics ? ToVec(vessel.PhysicsPosition) : null,
                vessel.Mode == VesselMode.Physics ? ToVec(vessel.PhysicsVelocity) : null,
                vessel.Mode == VesselMode.Landed ? ToVec(vessel.LandedBodyFixedPosition) : null,
                vessel.Mode == VesselMode.Landed ? vessel.TouchdownSpeed : null,
                vessel.ModeIsEngineManaged,
                // Phase 10: every field below changes how the vessel
                // propagates, so a reload that dropped one would break
                // Invariant 6. Attitude is written for every vessel; the rigid
                // properties and thrusters only when the game gave them.
                ToQuat(vessel.Orientation),
                ToVec(vessel.AngularVelocityBody),
                vessel.Mode == VesselMode.Landed ? ToQuat(vessel.LandedBodyFixedOrientation) : null,
                ToVec(vessel.CenterOfMass),
                vessel.Inertia is { } inertia ? InertiaDto.From(inertia) : null,
                vessel.CenterOfPressure is { } cop ? ToVec(cop) : null,
                ToVec(vessel.ControlTorque),
                ThrusterDto.From(vessel.Thrusters), vessel.ScenarioCollisionRadius,
                vessel.GroundContactPoints.Select(p => ToVec(p)).ToList(),
                AerodynamicsDto.From(vessel.Aerodynamics),
                vessel.RestsOn.Count > 0 ? vessel.RestsOn.Select(v => v.Name).ToList() : null));
        }

        List<DebrisFieldDto>? debrisFields = null;
        if (bodyController.DebrisFields.Count > 0)
        {
            // bodyController.DebrisFields is a List<DebrisField> in spawn/id
            // order (never a Dictionary) — serialized in that same order,
            // never re-sorted, matching the "saved order is authoritative
            // rebuild order" invariant.
            debrisFields = [];
            foreach (DebrisField field in bodyController.DebrisFields)
                debrisFields.Add(DebrisFieldDto.From(field));
        }

        var dto = new SaveDto(
            Version: 11,   // v11: local ground-contact samples; v10 migrates as point contact.
            new ClockDto(clock.FixedDeltaTime, clock.EpochSeconds, clock.TickCount),
            BodyDto.From(system.Root),
            vessels,
            debrisFields,
            controller.AutoModeSwitching,
            bodyController.Generation,
            bodyController.MasterSeed,
            bodyController.NextDebrisFieldIdInternal,
            bodyController.NextNBodyWindowId,
            bodyController.CaptureWindow(), bodyController.Events?.Capture(),
            bodyController.Collisions.Count > 0 ? bodyController.Collisions.ToArray() : null);
        return dto;
    }

    /// <summary>Rebuilds the world from JSON text produced by
    /// <see cref="Save"/>. Rails SOI-transition events are re-predicted on
    /// registration — identical inputs, identical ticks.</summary>
    public static LoadResult Load(string json)
    {
        SaveDto dto = JsonSerializer.Deserialize<SaveDto>(json, ReadOptions)
            ?? throw new InvalidDataException("Empty save.");
        return Restore(dto);
    }

    private static LoadResult Restore(SaveDto dto)
    {
        // v10 has the same physical state except ground samples; absence retains
        // its original point contact. Earlier schemas still lack required state.
        if (dto.Version is not (10 or 11))
            throw new InvalidDataException($"Unsupported save version {dto.Version}.");

        // StarSystem's own BodyDto schema (StarSystem.cs) has no Craters
        // property, so it silently ignores the extra JSON key on this pass —
        // craters are reapplied explicitly below, in order, once the tree
        // (and therefore every body's identity) exists.
        StarSystem system = StarSystem.LoadFromJson(
            JsonSerializer.Serialize(dto.System, Options));
        ApplyCraters(dto.System, system);
        var clock = new SimClock(dto.Clock.FixedDeltaTime, dto.Clock.EpochSeconds);
        clock.Advance(dto.Clock.TickCount);
        var controller = new SimulationModeController(clock)
        {
            AutoModeSwitching = dto.AutoModeSwitching,
        };
        var bodyController = new BodyStateController(system, clock, controller, dto.MasterSeed);
        bodyController.RestoreGenerationInternal(dto.Generation);
        bodyController.RestoreCollisions(dto.Collisions);
        bodyController.RestoreWindow(dto.NBodyWindow, dto.NextNBodyWindowId);
        // BEFORE the vessel loop below (Task 12 carry 3): a vessel's own
        // Register call re-predicts its debris band crossing against
        // whatever field set BodyStateController.DebrisFields returns AT
        // THAT MOMENT (RestoreDebrisInternal's own doc comment), so the
        // fields have to already be wired in before the first vessel
        // registers. RestoreDebrisInternal ALSO calls RepredictDebrisBands
        // itself (review fix round 1, finding 2a), making this ordering a
        // belt-and-suspenders convention rather than the only thing holding
        // carry 3's vessel-side half up — see that method's own remarks.
        List<DebrisField> debrisFields =
            BuildDebrisFields(system, dto.DebrisFields, dto.NextDebrisFieldId);
        foreach (DebrisField field in debrisFields)
            foreach (DebrisParticle particle in field.Particles)
                if (particle.WindowRootStateInternal is { } root)
                {
                    if (dto.NBodyWindow is null)
                        throw new InvalidDataException("Root-frame debris requires an active n-body window.");
                    OrbitalState parent = particle.Parent.AbsoluteState(clock.CurrentSeconds);
                    if (root.Position - parent.Position != particle.PhysicsPosition ||
                        root.Velocity - parent.Velocity != particle.PhysicsVelocity)
                        throw new InvalidDataException("Root-frame debris disagrees with its parent-relative cache.");
                }
        bodyController.RestoreDebrisInternal(debrisFields, dto.NextDebrisFieldId);

        var resting = new Dictionary<Vessel, IReadOnlyList<string>>();
        foreach (VesselDto v in dto.Vessels)
        {
            ValidateVessel(v);
            CelestialBody parent = system[v.Parent];
            var vessel = new Vessel(v.Name, parent, v.Orbit.ToElements(parent.GravitationalParameter),
                v.MassKg, v.ExhaustVelocity)
            {
                ThrustNewtons = v.ThrustNewtons,
                ThrustDirection = FromVec(v.ThrustDirection),
                DragArea = v.DragArea,
            };
            // Rigid properties BEFORE the mode is established: EnterPhysics
            // carries the attitude in, and SetRigidPropertiesInternal zeroes
            // angular velocity when the tensor is null.
            if (v.ScenarioCollisionRadius is { } collisionRadius && (!double.IsFinite(collisionRadius) || collisionRadius <= 0))
                throw new InvalidDataException("Invalid scenario collision radius.");
            vessel.SetScenarioCollisionRadius(v.ScenarioCollisionRadius);
            try { vessel.SetGroundContactPointsInternal(v.GroundContactPoints?.Select(FromVec).ToArray() ?? []); }
            catch (ArgumentOutOfRangeException ex) { throw new InvalidDataException("Invalid ground footprint.", ex); }
            vessel.SetRigidPropertiesInternal(
                FromVec(v.CenterOfMass), v.Inertia?.ToTensor());
            if (v.Thrusters.Count > 0)
            {
                // Deserialization is an entry path like any other, so it owes
                // the same refusals SimulationModeController.SetThrusters
                // makes — otherwise a hand-edited save produces a vessel that
                // is pinned in PHYSICS by CommandedThrustNewtons while the
                // integrator applies no force and burns no propellant
                // (adversarial review, finding 6).
                if (v.Inertia is null)
                    throw new InvalidDataException(
                        $"Vessel '{v.Name}' mounts {v.Thrusters.Count} thruster(s) but has no " +
                        "inertia tensor, so there is nothing for them to torque.");
                if (v.ThrustNewtons != 0.0)
                    throw new InvalidDataException(
                        $"Vessel '{v.Name}' commands {v.ThrustNewtons} N of legacy thrust AND " +
                        "mounts thrusters; the two paths are mutually exclusive (decision 2).");
                List<Thruster> thrusters = ThrusterDto.ToThrusters(v.Thrusters);
                foreach (Thruster thruster in thrusters)
                {
                    try
                    {
                        thruster.Validate();
                    }
                    catch (ArgumentOutOfRangeException ex)
                    {
                        throw new InvalidDataException(
                            $"Vessel '{v.Name}' has an invalid thruster: {ex.Message}", ex);
                    }
                }
                vessel.SetThrustersInternal(thrusters);
            }
            vessel.CenterOfPressure = v.CenterOfPressure is null ? null : FromVec(v.CenterOfPressure);
            vessel.ControlTorque = FromVec(v.ControlTorque);
            try { vessel.Aerodynamics = v.Aerodynamics?.ToShape(); }
            catch (ArgumentOutOfRangeException ex) { throw new InvalidDataException($"Vessel '{v.Name}' has invalid aerodynamics.", ex); }

            var attitude = new AttitudeState(FromQuat(v.Orientation), FromVec(v.AngularVelocity));
            if (v.Mode == nameof(VesselMode.Physics))
            {
                if (v.Position is null || v.Velocity is null)
                    throw new InvalidDataException($"Physics vessel '{v.Name}' lacks state vectors.");
                vessel.EnterPhysics(
                    new OrbitalState(FromVec(v.Position), FromVec(v.Velocity)), attitude);
            }
            else if (v.Mode == nameof(VesselMode.Landed))
            {
                if (v.LandedBodyFixed is null || v.TouchdownSpeed is null)
                    throw new InvalidDataException($"Landed vessel '{v.Name}' lacks surface state.");
                if (v.LandedOrientation is null)
                    throw new InvalidDataException($"Landed vessel '{v.Name}' lacks a body-fixed pose.");
                vessel.EnterLanded(FromVec(v.LandedBodyFixed), v.TouchdownSpeed.Value,
                    FromQuat(v.LandedOrientation));
                vessel.SetAttitudeInternal(attitude.Orientation, attitude.AngularVelocityBody);
            }
            else
            {
                // RAILS: attitude is frozen, and the frozen value is state.
                vessel.SetAttitudeInternal(attitude.Orientation, attitude.AngularVelocityBody);
            }
            // After the mode is established: EnterPhysics zeroes peaks.
            vessel.RestorePeaks(v.PeakDynamicPressure, v.PeakHeatFluxProxy);
            vessel.SetModeAuthority(v.ModeIsEngineManaged);
            controller.Register(vessel);
            if (vessel.Mode == VesselMode.Landed && v.RestsOn is { } below) resting.Add(vessel, below);
        }
        controller.RestoreResting(resting);
        bodyController.RestoreEvents(dto.Events);
        return new LoadResult(system, clock, controller, bodyController);
    }

    /// <summary>
    /// Finite checks on every vessel-side numeric slot <see cref="Load"/>
    /// would otherwise write UNCHECKED — the debris validation's own pattern
    /// (<see cref="RequireFiniteVec"/>), applied to the vessel half of the
    /// save (whole-branch review, finding A).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ReadOptions"/> deliberately accepts a quoted
    /// <c>"NaN"</c>/<c>"Infinity"</c> in ANY numeric slot, so that a corrupted
    /// number REACHES validation instead of dying in the parser with an opaque
    /// <see cref="JsonException"/>. Without this method the vessel half of that
    /// bargain was never held up: a v8 save hand-edited so a PHYSICS vessel's
    /// <c>Position.X</c> reads <c>"NaN"</c> loaded successfully — the mode
    /// branches in <see cref="Load"/> check PRESENCE only,
    /// <see cref="Vessel.EnterPhysics(in OrbitalState, in AttitudeState)"/>
    /// stores exactly what it is handed, and the NaN reached RK4 on the first
    /// <see cref="SimulationModeController.Advance"/>, poisoning the vessel's
    /// trajectory with no exception anywhere.
    /// </para>
    /// <para>
    /// Runs BEFORE the vessel is constructed or registered, so a corrupt
    /// vessel is refused with nothing half-built behind it — the same atomic
    /// shape <see cref="BuildDebrisFields"/> and
    /// <c>BodyStateController.ValidateDebrisSpec</c> already use.
    /// </para>
    /// <para>
    /// <b>What is deliberately NOT repeated here.</b> These slots already pass
    /// through a finiteness guard of their own on the way in, and a duplicate
    /// check could only drift out of step with it:
    /// <see cref="VesselDto.MassKg"/>, <see cref="VesselDto.ExhaustVelocity"/>
    /// and <see cref="VesselDto.Orbit"/> (<see cref="Vessel"/>'s constructor,
    /// which also runs <see cref="OrbitalElements.Validate"/>);
    /// <see cref="VesselDto.ThrustNewtons"/>, <see cref="VesselDto.DragArea"/>,
    /// <see cref="VesselDto.CenterOfPressure"/> and
    /// <see cref="VesselDto.ControlTorque"/> (their own property setters);
    /// <see cref="VesselDto.Inertia"/> (<see cref="InertiaTensor.FromComponents"/>);
    /// and <see cref="VesselDto.Thrusters"/> (<see cref="Thruster.Validate"/>,
    /// already re-run and re-wrapped in <see cref="Load"/>). Those throw
    /// <see cref="ArgumentOutOfRangeException"/>/<see cref="InvalidOperationException"/>
    /// rather than <see cref="InvalidDataException"/> — a difference in
    /// exception TYPE, not in whether the save is refused.
    /// </para>
    /// </remarks>
    private static void ValidateVessel(VesselDto v)
    {
        string where = $"Vessel '{v.Name}'";
        RequireFiniteVec(v.ThrustDirection, $"{where} ThrustDirection");
        RequireFinite(v.PeakDynamicPressure, $"{where} PeakDynamicPressure");
        RequireFinite(v.PeakHeatFluxProxy, $"{where} PeakHeatFluxProxy");
        // Written in every mode (VesselDto's own comment: rails freezes the
        // attitude, and a frozen value is still state), so checked in every
        // mode — not just where the integrator reads it.
        RequireFiniteQuat(v.Orientation, $"{where} Orientation");
        RequireFiniteVec(v.AngularVelocity, $"{where} AngularVelocity");
        RequireFiniteVec(v.CenterOfMass, $"{where} CenterOfMass");
        // Mode-specific slots: PRESENCE is the mode branches' business (they
        // reject a PHYSICS vessel with no state vectors, and a LANDED one
        // with no seat); finiteness is this method's, wherever a value is
        // actually there to check.
        if (v.Position is { } position) RequireFiniteVec(position, $"{where} Position");
        if (v.Velocity is { } velocity) RequireFiniteVec(velocity, $"{where} Velocity");
        if (v.LandedBodyFixed is { } seat) RequireFiniteVec(seat, $"{where} LandedBodyFixed");
        if (v.TouchdownSpeed is { } speed) RequireFinite(speed, $"{where} TouchdownSpeed");
        if (v.LandedOrientation is { } pose) RequireFiniteQuat(pose, $"{where} LandedOrientation");
    }

    /// <summary>Reapplies every body's craters, IN ORDER, straight through
    /// <see cref="CelestialBody.AddCraterInternal"/> — never through
    /// <see cref="BodyStateController.AddCrater"/>, whose <see cref="BodyStateController.Generation"/>
    /// bump would double-count against the value <see cref="Load"/> restores
    /// separately via <see cref="BodyStateController.RestoreGenerationInternal"/>.
    /// Each crater is still re-validated first, by <see cref="ValidateCrater"/> —
    /// the SAME precedent as the thruster re-validation earlier in
    /// <see cref="Load"/> (adversarial review finding 6): deserialization is
    /// an entry path like any other, and <see cref="Load"/> consumes
    /// arbitrary JSON, not necessarily this method's own output (fix round
    /// 1, finding 2 — a prior draft's rationale here, "could only ever
    /// refuse data this same method just wrote," was exactly that fallacy).
    /// Recurses the same DTO tree <see cref="StarSystem.LoadFromJson"/> just
    /// built <paramref name="system"/> from, so every name resolves.</summary>
    private static void ApplyCraters(BodyDto dto, StarSystem system)
    {
        if (dto.Craters is { } craters)
        {
            CelestialBody body = system[dto.Name];
            for (int i = 0; i < craters.Count; i++)
            {
                CraterDto c = craters[i];
                var crater = new Crater(FromVec(c.Direction), c.Radius, c.Depth, c.RimHeight);
                ValidateCrater(dto.Name, i, crater, body.Radius, body.PhysicsAltitude,
                    body.Terrain?.AmplitudeMeters ?? 0.0);
                body.AddCraterInternal(crater);
            }
        }
        if (dto.Children is { } children)
            foreach (BodyDto child in children)
                ApplyCraters(child, system);
    }

    /// <summary>Re-runs <see cref="BodyStateController.AddCrater"/>'s own
    /// validation — <see cref="CraterValidation.FirstViolation"/>, the SAME
    /// shared predicate (13b hygiene, addendum B4/B6), so load can never
    /// accept a crater AddCrater would refuse or vice versa — against a
    /// crater loaded from JSON, before it ever reaches
    /// <see cref="CelestialBody.AddCraterInternal"/>. Left unchecked, a
    /// zero-direction/zero-radius crater divides by zero in
    /// <see cref="CraterProfile.Evaluate"/> (0/0 = NaN) and poisons
    /// <see cref="CelestialBody.SurfaceRadiusAt"/> with NaN for every
    /// direction on the body, with no exception anywhere (fix round 1,
    /// finding 2).</summary>
    private static void ValidateCrater(
        string bodyName, int index, in Crater crater, double bodyRadius,
        double physicsAltitude, double terrainAmplitude)
    {
        string? violation = CraterValidation.FirstViolation(
            crater, bodyRadius, physicsAltitude, terrainAmplitude);
        if (violation is not null)
            throw new InvalidDataException($"Body '{bodyName}' crater[{index}]: {violation}.");
    }

    /// <summary>
    /// Rebuilds every saved <see cref="DebrisField"/>, IN SAVED ORDER, straight
    /// through <see cref="DebrisField"/>'s and <see cref="DebrisParticle"/>'s
    /// own restore-only constructors — never through
    /// <see cref="BodyStateController.SpawnFieldInternal"/> (which draws a
    /// FRESH population from a seed rather than restoring a saved one) or any
    /// other public/internal spawn path (B7: the public
    /// <see cref="BodyStateController"/> API is not the load path here, same
    /// as vessels and craters). Returns an empty list for a save with no
    /// debris fields (<paramref name="dtoFields"/> null — v8's "null means
    /// none" convention, matching <see cref="BodyDto.Craters"/>).
    /// </summary>
    /// <remarks>
    /// Also validates the id invariants the cull comparator's strict total
    /// order (<see cref="BodyStateController"/>'s own remarks on that
    /// tie-break) depends on (review fix round 1, fold-in 1): every field id
    /// is unique, every particle id is unique WITHIN its own field, and
    /// <paramref name="nextDebrisFieldId"/> is strictly greater than every
    /// saved field id — catching, among other things, a hand-edited save
    /// that simply OMITS the <c>NextDebrisFieldId</c> property (System.Text.Json
    /// silently defaults a missing int to 0 rather than throwing, which
    /// would otherwise re-issue a live id already held by a saved field).
    /// </remarks>
    private static List<DebrisField> BuildDebrisFields(
        StarSystem system, List<DebrisFieldDto>? dtoFields, int nextDebrisFieldId)
    {
        var fields = new List<DebrisField>();
        if (dtoFields is null)
            return fields;

        // The system-wide cap, BEFORE a single particle is rebuilt (atomic
        // refusal, and a 10,000-particle save is refused without allocating
        // 10,000 particles to do it). Every live entry path enforces this —
        // BodyStateController.CullDebrisToCapInternal runs at the end of both
        // spawn paths — and load enforced nothing at all, so a hand-edited
        // save simply held as many particles as it liked, permanently, since
        // nothing re-culls a field that is merely restored.
        int totalParticles = 0;
        foreach (DebrisFieldDto fieldDto in dtoFields)
            totalParticles += fieldDto.Particles.Count;
        if (totalParticles > BodyStateController.MaxDebrisParticles)
            throw new InvalidDataException(
                $"Debris save holds {totalParticles} particles, over the system-wide cap of " +
                $"{BodyStateController.MaxDebrisParticles} — refused rather than culled down: " +
                "a load may not silently change the world it claims to restore (the cull " +
                "order is a spawn-time decision, not a load-time one).");

        var seenFieldIds = new HashSet<int>();
        int maxFieldId = -1;
        foreach (DebrisFieldDto fieldDto in dtoFields)
        {
            if (!seenFieldIds.Add(fieldDto.Id))
                throw new InvalidDataException(
                    $"Debris field[{fieldDto.Id}]: duplicate field id — every saved field's Id " +
                    "must be unique (the cap-cull tie-break depends on it).");
            if (fieldDto.Id > maxFieldId) maxFieldId = fieldDto.Id;

            CelestialBody parent = ResolveDebrisBody(
                system, fieldDto.Parent, $"field[{fieldDto.Id}]");
            ValidateDebrisBand(fieldDto);

            var seenParticleIds = new HashSet<int>();
            var particles = new List<DebrisParticle>(fieldDto.Particles.Count);
            foreach (DebrisParticleDto particleDto in fieldDto.Particles)
            {
                if (!seenParticleIds.Add(particleDto.Id))
                    throw new InvalidDataException(
                        $"Debris field[{fieldDto.Id}] particle[{particleDto.Id}]: duplicate " +
                        "particle id — every particle's Id must be unique WITHIN its own field " +
                        "(the cap-cull tie-break depends on it).");
                DebrisParticle particle = ToDebrisParticle(system, fieldDto, particleDto);
                ValidateBandCovers(fieldDto, parent, particle);
                particles.Add(particle);
            }

            fields.Add(new DebrisField(
                fieldDto.Id, parent, fieldDto.Seed, particles,
                fieldDto.MinRadius, fieldDto.MaxRadius, fieldDto.MaxInclination) { Scattered = fieldDto.Scattered });
        }

        if (nextDebrisFieldId <= maxFieldId)
            throw new InvalidDataException(
                $"Debris NextDebrisFieldId ({nextDebrisFieldId}) must be greater than every " +
                $"saved field id (max {maxFieldId}) — a post-load spawn would otherwise reuse " +
                "an id a saved field already holds.");

        return fields;
    }

    /// <summary>The band's own finite/ordering checks — deliberately separate
    /// from <see cref="ToDebrisParticle"/>'s per-particle checks so a bad
    /// band and a bad particle name distinct violations.</summary>
    private static void ValidateDebrisBand(DebrisFieldDto fieldDto)
    {
        if (!double.IsFinite(fieldDto.MinRadius) || fieldDto.MinRadius <= 0.0)
            throw new InvalidDataException(
                $"Debris field[{fieldDto.Id}]: MinRadius must be finite and > 0, was " +
                $"{fieldDto.MinRadius}.");
        if (!double.IsFinite(fieldDto.MaxRadius) || fieldDto.MaxRadius < fieldDto.MinRadius)
            throw new InvalidDataException(
                $"Debris field[{fieldDto.Id}]: MaxRadius must be finite and >= MinRadius " +
                $"({fieldDto.MinRadius}), was {fieldDto.MaxRadius}.");
        if (!double.IsFinite(fieldDto.MaxInclination)
            || fieldDto.MaxInclination < 0.0 || fieldDto.MaxInclination > Math.PI)
            throw new InvalidDataException(
                $"Debris field[{fieldDto.Id}]: MaxInclination must be finite and in [0, pi], " +
                $"was {fieldDto.MaxInclination}.");
    }

    /// <summary>
    /// The saved band must COVER the particle it is saved with — the
    /// invariant every LIVE path already holds and load held nothing to
    /// (whole-branch review, finding B).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why it matters.</b> <see cref="DebrisField"/>'s own remarks state
    /// the property outright: "the band is a superset of every live particle's
    /// radial interval at all times" — exact at spawn (the band IS the hull of
    /// the drawn population), preserved by removal, and preserved by mutation
    /// because <c>DebrisField.AbsorbIntoBand</c> widens before returning. That
    /// band feeds the broadphase's first, cheapest reject filter AND the
    /// debris warp clamp, so a band narrower than reality is, in that type's
    /// own words, "unsafe, not merely loose": a hand-narrowed save makes a
    /// particle permanently collision-invisible and leaves warp unclamped
    /// through a live field, with nothing anywhere ever widening the band back
    /// (a restored field is never re-hulled — <see cref="DebrisField"/>'s
    /// restore-only constructor takes the saved band verbatim, deliberately,
    /// because a restored PHYSICS particle has no orbit to hull).
    /// </para>
    /// <para>
    /// <b>The predicate MIRRORS <c>AbsorbIntoBand</c></b>, term for term, so
    /// live and load can never disagree about what "covered" means: the
    /// periapsis and the SOI-capped apoapsis of the particle's own cached
    /// radial interval, plus its inclination (checked "even though 13b's
    /// broadphase does not read it: a band that is a superset in two of three
    /// components is not a superset"). <c>MaxParticleRadiusInternal</c> is NOT
    /// checked here because it is not saved at all — the restore constructor
    /// recomputes it exactly from the restored population.
    /// </para>
    /// <para>
    /// A restored PHYSICS particle is skipped: it carries no orbit (its cached
    /// interval is zeroed by construction), which is exactly why the band is
    /// saved rather than recomputed in the first place. Refused, never
    /// silently widened — the same loud-refusal stance as the crater and
    /// thruster re-validation: widening on load would hand back a world
    /// different from the one saved, and would paper over whatever wrote the
    /// bad band.
    /// </para>
    /// </remarks>
    private static void ValidateBandCovers(
        DebrisFieldDto fieldDto, CelestialBody parent, DebrisParticle particle)
    {
        if (particle.Mode != DebrisMode.Rails)
            return;

        string where = $"Debris field[{fieldDto.Id}] particle[{particle.Id}]";
        // Negated comparisons throughout, so a NaN on either side FAILS
        // rather than comparing quietly false — the same phrasing, for the
        // same reason, as DebrisField.CollectRadialCandidatesInternal's own
        // NaN guard.
        double periapsis = particle.CachedPeriapsisRadius;
        if (!(periapsis >= fieldDto.MinRadius))
            throw new InvalidDataException(
                $"{where}: periapsis {periapsis} lies inside the saved band's MinRadius " +
                $"{fieldDto.MinRadius} — the band must cover every RAILS particle's radial " +
                "interval, or the broadphase silently rejects a field a vessel is inside.");
        // Capped at the parent's SOI exactly as AbsorbIntoBand caps it when
        // widening (see DebrisField.MaxRadius for that cap's proof), so the
        // two agree bit for bit — including on an open conic, whose apoapsis
        // is +infinity.
        double apoapsis = Math.Min(particle.CachedApoapsisRadius, parent.SoiRadius);
        if (!(apoapsis <= fieldDto.MaxRadius))
            throw new InvalidDataException(
                $"{where}: apoapsis {apoapsis} (capped at parent '{parent.Name}'s SOI " +
                $"{parent.SoiRadius}) lies outside the saved band's MaxRadius " +
                $"{fieldDto.MaxRadius} — the band must cover every RAILS particle's radial " +
                "interval, or the broadphase silently rejects a field a vessel is inside.");
        double inclination = particle.Orbit.Inclination;
        if (!(inclination <= fieldDto.MaxInclination))
            throw new InvalidDataException(
                $"{where}: inclination {inclination} exceeds the saved band's MaxInclination " +
                $"{fieldDto.MaxInclination} — a band that is a superset in two of three " +
                "components is not a superset.");
    }

    /// <summary>
    /// Validates, then rebuilds, one saved particle — the crater/thruster
    /// precedent applied to debris (finite/positive mass and radius,
    /// named-field messages), plus the mode-specific checks Task 12 adds:
    /// exactly one of (Orbit) / (Position, Velocity, PreviousPosition) may be
    /// present, matching <paramref name="particleDto"/>'s own Mode.
    /// </summary>
    private static DebrisParticle ToDebrisParticle(
        StarSystem system, DebrisFieldDto fieldDto, DebrisParticleDto particleDto)
    {
        string where = $"field[{fieldDto.Id}] particle[{particleDto.Id}]";
        if ((particleDto.RootPosition is null) != (particleDto.RootVelocity is null) ||
            (particleDto.RootPosition is not null && particleDto.Mode != nameof(DebrisMode.Physics)))
            throw new InvalidDataException($"Debris {where}: root-frame state requires both vectors and PHYSICS mode.");

        // A particle cannot belong to a different body than the field that
        // holds it — no per-particle reparenting exists, by ruling rather than
        // by omission (DebrisParticle.Parent's own doc comment: §9.6's escape
        // branch 13b takes is REMOVAL, precisely because this refusal means a
        // particle cannot outlive its field's frame), so a mismatch can only be
        // hand-edited data, refused loudly rather than silently resolved
        // against one name or the other.
        if (particleDto.Parent != fieldDto.Parent)
            throw new InvalidDataException(
                $"Debris {where}: parent '{particleDto.Parent}' does not match its field's " +
                $"parent '{fieldDto.Parent}'.");
        CelestialBody parent = ResolveDebrisBody(system, particleDto.Parent, where);

        if (!double.IsFinite(particleDto.MassKg) || particleDto.MassKg <= 0.0)
            throw new InvalidDataException(
                $"Debris {where}: MassKg must be finite and > 0, was {particleDto.MassKg}.");
        if (!double.IsFinite(particleDto.RadiusMeters) || particleDto.RadiusMeters < 0.0)
            throw new InvalidDataException(
                $"Debris {where}: RadiusMeters must be finite and >= 0, was " +
                $"{particleDto.RadiusMeters}.");
        if (!double.IsFinite(particleDto.DragArea) || particleDto.DragArea < 0.0)
            throw new InvalidDataException(
                $"Debris {where}: DragArea must be finite and >= 0, was {particleDto.DragArea}.");

        if (particleDto.Mode == nameof(DebrisMode.Rails))
        {
            if (particleDto.Orbit is null)
                throw new InvalidDataException(
                    $"Debris {where}: RAILS particle has no Orbit.");
            if (particleDto.Position is not null || particleDto.Velocity is not null
                || particleDto.PreviousPosition is not null)
                throw new InvalidDataException(
                    $"Debris {where}: RAILS particle carries PHYSICS state vectors as well as " +
                    "Orbit elements — exactly one representation may be present per mode.");
            OrbitalElements elements = particleDto.Orbit.ToElements(parent.GravitationalParameter);
            try
            {
                return new DebrisParticle(
                    particleDto.Id, parent, elements, particleDto.MassKg,
                    particleDto.RadiusMeters, particleDto.DragArea);
            }
            catch (ArgumentException ex)
            {
                // Unreachable through THIS path today — elements are always
                // derived under parent.GravitationalParameter above, so the
                // constructor's own mu-match guard can never fire from a
                // legitimately saved state (Task 12 brief) — kept as the same
                // defensive wrap the crater/thruster precedent uses, in case
                // that composition ever changes.
                throw new InvalidDataException($"Debris {where}: {ex.Message}", ex);
            }
        }
        if (particleDto.Mode == nameof(DebrisMode.Physics))
        {
            if (particleDto.Orbit is not null)
                throw new InvalidDataException(
                    $"Debris {where}: PHYSICS particle carries Orbit elements as well as " +
                    "PHYSICS state vectors — exactly one representation may be present per mode.");
            if (particleDto.Position is null || particleDto.Velocity is null
                || particleDto.PreviousPosition is null)
                throw new InvalidDataException(
                    $"Debris {where}: PHYSICS particle lacks a full state (Position, Velocity " +
                    "and PreviousPosition are all required).");
            // Finite check (fold-in 2): with ReadOptions now accepting a
            // quoted "NaN"/"Infinity" in ANY numeric slot (Important 1's
            // fix), a presence-only check here would let a hand-corrupted
            // NaN reach the integrator through PHYSICS state vectors. The
            // vessel-side analogue is ValidateVessel, run at the top of
            // Load's vessel loop — the same predicate over every vessel slot
            // this path would otherwise write unchecked (whole-branch review,
            // finding A; an earlier draft of this comment deferred that half
            // to a REVIEW-QUEUE.md line that was never written).
            RequireFiniteVec(particleDto.Position, $"Debris {where}: Position");
            RequireFiniteVec(particleDto.Velocity, $"Debris {where}: Velocity");
            RequireFiniteVec(particleDto.PreviousPosition, $"Debris {where}: PreviousPosition");
            var particle = new DebrisParticle(
                particleDto.Id, parent, particleDto.MassKg, particleDto.RadiusMeters,
                particleDto.DragArea, FromVec(particleDto.Position), FromVec(particleDto.Velocity),
                FromVec(particleDto.PreviousPosition));
            if (particleDto.RootPosition is not null)
            {
                RequireFiniteVec(particleDto.RootPosition, $"Debris {where}: RootPosition");
                RequireFiniteVec(particleDto.RootVelocity!, $"Debris {where}: RootVelocity");
                particle.SetWindowRootStateInternal(new OrbitalState(
                    FromVec(particleDto.RootPosition), FromVec(particleDto.RootVelocity!)));
            }
            return particle;
        }
        throw new InvalidDataException($"Debris {where}: unrecognized Mode '{particleDto.Mode}'.");
    }

    /// <summary>Resolves a debris field/particle's saved parent NAME against
    /// the ALREADY-LOADED tree (post-transaction hierarchies round-trip
    /// through <see cref="BodyDto"/> — recon: <see cref="BodyDto.From"/> walks
    /// the LIVE, post-commit tree, so a body a transaction removed is
    /// legitimately absent here) — loudly, with field/particle context,
    /// rather than letting <see cref="StarSystem"/>'s indexer's bare
    /// <see cref="KeyNotFoundException"/> propagate unexplained. Can only fire
    /// on hand-edited data: a field can never legitimately outlive the body it
    /// is parented to (removing a body with live debris is not a scenario any
    /// spawn or transaction path produces today).</summary>
    private static CelestialBody ResolveDebrisBody(StarSystem system, string name, string where)
    {
        try
        {
            return system[name];
        }
        catch (KeyNotFoundException ex)
        {
            throw new InvalidDataException(
                $"Debris {where}: parent '{name}' does not exist in this save.", ex);
        }
    }

    /// <summary>Finite check on one loaded vector — a debris PHYSICS state
    /// vector (fold-in 2) or any of the vessel-side vectors
    /// <see cref="ValidateVessel"/> guards (whole-branch review, finding A).
    /// With <see cref="ReadOptions"/> accepting a quoted "NaN"/"Infinity" in
    /// any numeric slot (Important 1's fix), a presence-only check would
    /// otherwise let a hand-corrupted NaN/Infinity reach the integrator.
    /// <paramref name="where"/> carries the full context ("Debris field[0]
    /// particle[3]: Position", "Vessel 'Ares' CenterOfMass") so one message
    /// shape serves both halves of the save.</summary>
    private static void RequireFiniteVec(VecDto v, string where)
    {
        if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z))
            throw new InvalidDataException(
                $"{where} must be finite, was ({v.X}, {v.Y}, {v.Z}).");
    }

    /// <summary>The <see cref="RequireFiniteVec"/> rule for a loaded
    /// quaternion — a vessel's <see cref="Vessel.Orientation"/> or its
    /// <see cref="Vessel.LandedBodyFixedOrientation"/>, neither of which is
    /// validated by the mutator that stores it.</summary>
    private static void RequireFiniteQuat(QuatDto q, string where)
    {
        if (!double.IsFinite(q.X) || !double.IsFinite(q.Y)
            || !double.IsFinite(q.Z) || !double.IsFinite(q.W))
            throw new InvalidDataException(
                $"{where} must be finite, was ({q.X}, {q.Y}, {q.Z}, {q.W}).");
    }

    /// <summary>The <see cref="RequireFiniteVec"/> rule for a loaded
    /// scalar.</summary>
    private static void RequireFinite(double value, string where)
    {
        if (!double.IsFinite(value))
            throw new InvalidDataException($"{where} must be finite, was {value}.");
    }

    /// <summary>
    /// Serialize-side options — STRICT (default <see cref="JsonSerializerOptions.NumberHandling"/>):
    /// a NaN or Infinity double throws at <see cref="JsonSerializer.Serialize"/>
    /// time, exactly as before Task 12.
    /// </summary>
    /// <remarks>
    /// <b>Deliberately NOT shared with <see cref="ReadOptions"/></b> (13b Task
    /// 12 review fix round 1, finding 1): a single options instance handed to
    /// both <c>Serialize</c> and <c>Deserialize</c> would legalize NaN on the
    /// WRITE side too the moment <see cref="ReadOptions"/>'s
    /// <see cref="JsonNumberHandling.AllowNamedFloatingPointLiterals"/>
    /// relaxation was added — a world holding a NaN double (a bug, always;
    /// never legitimate sim state) would silently write <c>"NaN"</c> and
    /// succeed instead of throwing, and byte-identity does not depend on the
    /// write side being lenient at all. <see cref="Save"/> uses ONLY this
    /// instance; <see cref="Load"/>'s one <c>Deserialize</c> call is the only
    /// caller of <see cref="ReadOptions"/>.
    /// </remarks>
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NewLine = "\n",                      // byte-identity across platforms
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>
    /// Deserialize-side options — identical to <see cref="Options"/> except
    /// for <see cref="JsonNumberHandling.AllowNamedFloatingPointLiterals"/>.
    /// </summary>
    /// <remarks>
    /// Inert for every legitimate save (a finite double never touches this
    /// path) — added so <see cref="Load"/> can be handed a hand-corrupted
    /// quoted <c>"NaN"</c> in a numeric slot (the only valid JSON spelling)
    /// and REACH the finite/positive validation below, rather than fail
    /// earlier with an opaque <see cref="JsonException"/> (Task 12 RED test).
    /// NEVER used for <see cref="JsonSerializer.Serialize"/> — see
    /// <see cref="Options"/>'s own doc comment for why the two must not share
    /// an instance (review fix round 1, finding 1).
    /// </remarks>
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private static VecDto ToVec(in Vec3d v) => new(v.X, v.Y, v.Z);
    private static Vec3d FromVec(VecDto v) => new(v.X, v.Y, v.Z);
    private static QuatDto ToQuat(in QuatD q) => new(q.X, q.Y, q.Z, q.W);
    private static QuatD FromQuat(QuatDto q) => new(q.X, q.Y, q.Z, q.W);

    private sealed record SaveDto(
        int Version, ClockDto Clock, BodyDto System, List<VesselDto> Vessels,
        // v8 (Phase 13b, Task 12): explicit debris persistence — a sibling of
        // Vessels, not nested in the body tree (a field's Parent is just a
        // name, resolved against System like a vessel's Parent already is).
        // Null (not an empty list) when this save holds no debris fields at
        // all — the same "null means none" convention BodyDto.Craters uses.
        List<DebrisFieldDto>? DebrisFields,
        // Round 7: the automatic-switching policy is world state. Reloading
        // with it off must not silently switch it back on.
        bool AutoModeSwitching,
        // v7 (Phase 13a): BodyStateController's mutation counter and its
        // seeded randomness source (design record §0.4) — both engine/world
        // state rather than system-definition data, so they sit at the
        // save's top level next to AutoModeSwitching rather than inside the
        // body tree.
        long Generation, ulong MasterSeed,
        // v8 (Phase 13b, Task 12 carry 1): the debris field id counter,
        // saved EXPLICITLY — see BodyStateController.RestoreDebrisInternal's
        // doc comment for why max(saved field ids) + 1 would be unsound.
        int NextDebrisFieldId,
        int NextNBodyWindowId,
        BodyStateController.WindowSnapshot? NBodyWindow, ScenarioEventController.Snapshot? Events,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldCollision[]? Collisions = null);

    private sealed record ClockDto(double FixedDeltaTime, double EpochSeconds, long TickCount);

    private sealed record VecDto(double X, double Y, double Z);

    private sealed record QuatDto(double X, double Y, double Z, double W);

    private sealed record InertiaDto(
        double Ixx, double Iyy, double Izz, double Ixy, double Ixz, double Iyz)
    {
        public static InertiaDto From(in InertiaTensor t) =>
            new(t.Ixx, t.Iyy, t.Izz, t.Ixy, t.Ixz, t.Iyz);

        public InertiaTensor ToTensor() =>
            InertiaTensor.FromComponents(Ixx, Iyy, Izz, Ixy, Ixz, Iyz);
    }

    private sealed record ThrusterDto(
        VecDto Position, VecDto Direction, double MaxThrustNewtons,
        double ExhaustVelocity, double Throttle)
    {
        public static List<ThrusterDto> From(IReadOnlyList<Thruster> thrusters)
        {
            var list = new List<ThrusterDto>(thrusters.Count);
            foreach (Thruster t in thrusters)
                list.Add(new ThrusterDto(ToVec(t.Position), ToVec(t.Direction),
                    t.MaxThrustNewtons, t.ExhaustVelocity, t.Throttle));
            return list;
        }

        public static List<Thruster> ToThrusters(List<ThrusterDto> dtos)
        {
            var list = new List<Thruster>(dtos.Count);
            foreach (ThrusterDto d in dtos)
                list.Add(new Thruster(FromVec(d.Position), FromVec(d.Direction),
                    d.MaxThrustNewtons, d.ExhaustVelocity, d.Throttle));
            return list;
        }
    }

    private sealed record OrbitDto(
        double A, double E, double I, double Raan, double ArgPe,
        double MeanAnomalyAtEpoch, double Epoch)
    {
        public static OrbitDto From(in OrbitalElements el) => new(
            el.SemiMajorAxis, el.Eccentricity, el.Inclination,
            el.LongitudeOfAscendingNode, el.ArgumentOfPeriapsis,
            el.MeanAnomalyAtEpoch, el.EpochSeconds);

        public OrbitalElements ToElements(double mu) =>
            new(A, E, I, Raan, ArgPe, MeanAnomalyAtEpoch, Epoch, mu);
    }

    // Axis as a 3-array: this DTO round-trips through StarSystem's JSON
    // schema on load, so the shapes must match exactly.
    private sealed record RotationDto(
        double Period, double EpochAngle, double[] Axis, double Epoch)
    {
        public static RotationDto From(in BodyRotation r) => new(
            r.SiderealPeriodSeconds, r.AngleAtEpochRadians,
            [r.SpinAxis.X, r.SpinAxis.Y, r.SpinAxis.Z], r.EpochSeconds);
    }

    private sealed record AtmosphereDto(
        double SeaLevelDensity, double ScaleHeight, double TopAltitude, string Composition)
    {
        public static AtmosphereDto From(in AtmosphereModel a) => new(
            a.SeaLevelDensity, a.ScaleHeight, a.TopAltitude, a.Composition);
    }

    private sealed record BodyDto(
        string Name, double Mu, double Radius, OrbitDto? Orbit,
        RotationDto? Rotation, AtmosphereDto? Atmosphere,
        TerrainDto? Terrain, double? SeaLevel, double? PhysicsAltitude,
        // v7 (Phase 13a): impact craters, ORDERED — composition is
        // order-sensitive wherever two craters overlap (Crater.cs), so a
        // load must reapply them via AddCraterInternal in this exact
        // sequence, never re-sorted or re-batched.
        List<CraterDto>? Craters,
        List<BodyDto>? Children,
        // Written only where they say something, so that saves of a system with one sun stay as they were.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Luminosity = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OrbitDto? Barycentre = null)
    {
        public static BodyDto From(CelestialBody body)
        {
            List<BodyDto>? children = null;
            if (body.Children.Count > 0)
            {
                children = [];
                foreach (CelestialBody child in body.Children)
                    children.Add(From(child));
            }
            List<CraterDto>? craters = null;
            if (body.Craters.Count > 0)
            {
                craters = [];
                foreach (Crater crater in body.Craters)
                    craters.Add(CraterDto.From(crater));
            }
            return new BodyDto(
                body.Name, body.GravitationalParameter, body.Radius,
                // One of a pair follows from the orbit its parent holds.
                body.Orbit is { } o && !body.IsOfPair ? OrbitDto.From(o) : null,
                body.Rotation is { } r ? RotationDto.From(r) : null,
                body.Atmosphere is { } a ? AtmosphereDto.From(a) : null,
                body.Terrain is { } t ? TerrainDto.From(t) : null,
                body.SeaLevelAltitude,
                // The RESOLVED threshold, always written: a save is
                // self-describing, so a later change to the default rule
                // cannot silently move an old save's mode boundaries
                // (review wf_a03022bb — the first draft wrote nothing here
                // and an explicit physicsAltitude vanished on reload).
                body.IsBarycentre ? null : body.PhysicsAltitude,
                craters,
                children,
                body.Luminosity == (body.Parent is null && !body.IsBarycentre ? 1 : 0) ? null : body.Luminosity,
                body.Pair is { } pair ? OrbitDto.From(pair) : null);
        }
    }

    /// <summary>One saved crater (v7). Reuses the existing <see cref="VecDto"/>
    /// rather than inventing a parallel shape, and the same round-trippable
    /// double serialization every other numeric field on this DTO gets.</summary>
    private sealed record CraterDto(VecDto Direction, double Radius, double Depth, double RimHeight)
    {
        public static CraterDto From(in Crater crater) => new(
            ToVec(crater.BodyFixedDirection), crater.RadiusMeters,
            crater.DepthMeters, crater.RimHeightMeters);
    }

    /// <summary>One saved <see cref="DebrisField"/> (v8, Task 12, §9.7 "save
    /// explicitly"). <see cref="MinRadius"/>/<see cref="MaxRadius"/>/
    /// <see cref="MaxInclination"/> are the field's own broadphase band,
    /// saved VERBATIM rather than recomputed on load: recomputing would mean
    /// hulling every particle's <see cref="DebrisParticle.Orbit"/>, and a
    /// PHYSICS particle has none (see <see cref="DebrisParticleDto"/>'s own
    /// mode-split doc comment) — the band would either be wrong or need its
    /// own special-cased derivation, when the value already sitting in
    /// memory is simpler and exact.</summary>
    private sealed record DebrisFieldDto(
        int Id, string Parent, ulong Seed, double MinRadius, double MaxRadius,
        double MaxInclination, List<DebrisParticleDto> Particles,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Scattered = false)
    {
        public static DebrisFieldDto From(DebrisField field)
        {
            var particles = new List<DebrisParticleDto>(field.Particles.Count);
            foreach (DebrisParticle particle in field.Particles)
                particles.Add(DebrisParticleDto.From(particle));
            return new DebrisFieldDto(
                field.Id, field.Parent.Name, field.Seed,
                field.MinRadius, field.MaxRadius, field.MaxInclination, particles, field.Scattered);
        }
    }

    /// <summary>
    /// One saved <see cref="DebrisParticle"/> (v8, Task 12). The nullable
    /// slots encode the RAILS/PHYSICS mode split (§9.7 "save explicitly", as
    /// ruled): a RAILS particle carries <see cref="Orbit"/> and leaves
    /// <see cref="Position"/>/<see cref="Velocity"/>/<see cref="PreviousPosition"/>
    /// null; a PHYSICS particle carries the three parent-relative vectors
    /// and leaves <see cref="Orbit"/> null. During an n-body window, v9 also
    /// stores authoritative RootPosition/RootVelocity; the current relative
    /// vectors are derived caches, validated against the restored parent —
    /// a promoted particle's <see cref="DebrisParticle.Orbit"/> is stale the
    /// instant it is promoted (kept only as "the state it would come home
    /// to"), and saving a value that is not authoritative would invite a
    /// future reader to treat it as if it were. <see cref="SaveGame.Load"/>
    /// validates that EXACTLY one representation is present, per
    /// <see cref="Mode"/>, and rejects anything else loudly.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><see cref="PreviousPosition"/> is write-only today</b> (fold-in 4):
    /// nothing in the sim or renderer reads a restored
    /// <see cref="DebrisParticle.PreviousPhysicsPosition"/> back — unlike
    /// <c>Vessel</c>'s own analogue, which render-side interpolation
    /// consumes. It is carried here purely for shape parity with
    /// <c>VesselDto</c> and because <see cref="DebrisParticle"/>'s restore
    /// constructor takes it as a required parameter; a future reader is free
    /// to start using it without another schema bump.
    /// </para>
    /// <para>
    /// <b><see cref="DebrisParticle.Consumed"/> is deliberately NOT part of
    /// this DTO</b> (fold-in 6). Correct at the chunk boundaries
    /// <see cref="Save"/> is meant to run at:
    /// <see cref="DebrisField.RemoveConsumedInternal"/> already drops a
    /// consumed particle from its field's list at end of chunk (Task 10),
    /// so by the time an ordinary <see cref="Save"/> call reads
    /// <see cref="DebrisField.Particles"/>, a truly-consumed particle is
    /// simply absent — there is nothing left to flag. This assumption would
    /// NOT hold for a <see cref="Save"/> issued from inside a
    /// <c>DebrisImpact</c> handler mid-chunk (a still-present particle with
    /// <see cref="DebrisParticle.Consumed"/> already <c>true</c> but not yet
    /// compacted out would serialize and resurrect on load) — not a
    /// supported entry point today, and not one any shipped call site uses.
    /// </para>
    /// </remarks>
    private sealed record DebrisParticleDto(
        int Id, string Parent, string Mode, OrbitDto? Orbit,
        VecDto? Position, VecDto? Velocity, VecDto? PreviousPosition,
        double MassKg, double RadiusMeters, double DragArea,
        VecDto? RootPosition = null, VecDto? RootVelocity = null)
    {
        public static DebrisParticleDto From(DebrisParticle particle)
        {
            bool physics = particle.Mode == DebrisMode.Physics;
            return new DebrisParticleDto(
                particle.Id, particle.Parent.Name, particle.Mode.ToString(),
                physics ? null : OrbitDto.From(particle.Orbit),
                physics ? ToVec(particle.PhysicsPosition) : null,
                physics ? ToVec(particle.PhysicsVelocity) : null,
                physics ? ToVec(particle.PreviousPhysicsPosition) : null,
                particle.MassKg, particle.RadiusMeters, particle.DragArea,
                particle.WindowRootStateInternal is { } root ? ToVec(root.Position) : null,
                particle.WindowRootStateInternal is { } rootVelocity ? ToVec(rootVelocity.Velocity) : null);
        }
    }

    // Field names mirror the StarSystem JSON schema: the save's system
    // block round-trips through StarSystem.LoadFromJson on load.
    private sealed record TerrainDto(
        int Seed, double Amplitude, double FeatureScale, int Octaves,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TerrainShape? Shape = null)
    {
        public static TerrainDto From(in TerrainModel t) => new(
            t.Seed, t.AmplitudeMeters, t.FeatureScale, t.Octaves, t.Shape);
    }

    private sealed record VesselDto(
        string Name, string Parent, string Mode,
        double MassKg, double ExhaustVelocity,
        double ThrustNewtons, VecDto ThrustDirection,
        double DragArea,
        double PeakDynamicPressure, double PeakHeatFluxProxy,
        OrbitDto Orbit, VecDto? Position, VecDto? Velocity,
        VecDto? LandedBodyFixed, double? TouchdownSpeed,
        // Round 7: who owns the mode. Saved because otherwise a reload would
        // hand a deliberately-flown vessel back to automatic switching (§38).
        bool ModeIsEngineManaged,
        // Phase 10 (schema v6): attitude and the rigid properties that drive
        // it. Orientation and angular velocity are written in every mode —
        // rails freezes them, and a frozen value is still state.
        QuatDto Orientation, VecDto AngularVelocity, QuatDto? LandedOrientation,
        VecDto CenterOfMass, InertiaDto? Inertia, VecDto? CenterOfPressure,
        VecDto ControlTorque, List<ThrusterDto> Thrusters, double? ScenarioCollisionRadius, List<VecDto>? GroundContactPoints = null,
        // Additive and omitted when absent, so v11 text without it is unchanged.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AerodynamicsDto? Aerodynamics = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<string>? RestsOn = null);

    private sealed record AerodynamicsDto(
        double ForwardArea, double BackwardArea, double CrossflowArea, double LiftSlopeX, double LiftSlopeZ,
        VecDto AxialCenter, VecDto CrossflowCenter, VecDto LiftCenter,
        double PitchDamping, double RollDamping, double TrailingArea, VecDto TrailingPoint)
    {
        public static AerodynamicsDto? From(in AerodynamicShape? shape) => shape is not { } s ? null : new(
            s.ForwardArea, s.BackwardArea, s.CrossflowArea, s.LiftSlopeX, s.LiftSlopeZ,
            ToVec(s.AxialCenter), ToVec(s.CrossflowCenter), ToVec(s.LiftCenter),
            s.PitchDamping, s.RollDamping, s.TrailingArea, ToVec(s.TrailingPoint));
        public AerodynamicShape ToShape() => new(ForwardArea, BackwardArea, CrossflowArea, LiftSlopeX, LiftSlopeZ,
            FromVec(AxialCenter), FromVec(CrossflowCenter), FromVec(LiftCenter),
            PitchDamping, RollDamping, TrailingArea, FromVec(TrailingPoint));
    }
}
