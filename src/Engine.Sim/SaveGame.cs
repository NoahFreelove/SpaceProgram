using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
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
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(bodyController);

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
                ThrusterDto.From(vessel.Thrusters)));
        }

        var dto = new SaveDto(
            Version: 7,   // v7 (Phase 13a): craters + generation + masterSeed (v6: attitude)
            new ClockDto(clock.FixedDeltaTime, clock.EpochSeconds, clock.TickCount),
            BodyDto.From(system.Root),
            vessels,
            controller.AutoModeSwitching,
            bodyController.Generation,
            bodyController.MasterSeed);
        return JsonSerializer.Serialize(dto, Options);
    }

    /// <summary>Rebuilds the world from JSON text produced by
    /// <see cref="Save"/>. Rails SOI-transition events are re-predicted on
    /// registration — identical inputs, identical ticks.</summary>
    public static LoadResult Load(string json)
    {
        SaveDto dto = JsonSerializer.Deserialize<SaveDto>(json, Options)
            ?? throw new InvalidDataException("Empty save.");
        // Older versions rejected without migration — same rule and
        // rationale as v1→v2: no shipped saves exist (v4 pre-ratified with
        // the Phase 9b data package, 2026-07-16; v6 with Phase 10's
        // attitude package, 2026-07-25; v7 with Phase 13a's craters,
        // generation, and master seed).
        if (dto.Version != 7)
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

        foreach (VesselDto v in dto.Vessels)
        {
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
        }
        return new LoadResult(system, clock, controller, bodyController);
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
                ValidateCrater(dto.Name, i, crater, body.Radius);
                body.AddCraterInternal(crater);
            }
        }
        if (dto.Children is { } children)
            foreach (BodyDto child in children)
                ApplyCraters(child, system);
    }

    /// <summary>Re-runs <see cref="BodyStateController.AddCrater"/>'s own
    /// validation (unit direction within the 1e-12 band, radius finite,
    /// &gt; 0 and &lt; the body's hemisphere arc π·radius, depth/rim
    /// finite and &gt;= 0) against a crater loaded from JSON, before it ever
    /// reaches <see cref="CelestialBody.AddCraterInternal"/>. Left
    /// unchecked, a zero-direction/zero-radius crater divides by zero in
    /// <see cref="CraterProfile.Evaluate"/> (0/0 = NaN) and poisons
    /// <see cref="CelestialBody.SurfaceRadiusAt"/> with NaN for every
    /// direction on the body, with no exception anywhere (fix round 1,
    /// finding 2).</summary>
    private static void ValidateCrater(string bodyName, int index, in Crater crater, double bodyRadius)
    {
        double directionLengthSquared = crater.BodyFixedDirection.LengthSquared;
        if (!double.IsFinite(directionLengthSquared) || Math.Abs(directionLengthSquared - 1.0) > 1e-12)
            throw new InvalidDataException(
                $"Body '{bodyName}' crater[{index}] direction has ‖d‖² = {directionLengthSquared:R}, " +
                "not unit length (band |‖d‖²−1| ≤ 1e-12).");
        if (!double.IsFinite(crater.RadiusMeters) || crater.RadiusMeters <= 0.0)
            throw new InvalidDataException(
                $"Body '{bodyName}' crater[{index}] radius {crater.RadiusMeters} m must be finite " +
                "and > 0.");
        double maxRadius = Math.PI * bodyRadius;
        if (crater.RadiusMeters >= maxRadius)
            throw new InvalidDataException(
                $"Body '{bodyName}' crater[{index}] radius {crater.RadiusMeters} m reaches or " +
                $"exceeds the body's hemisphere arc (π·radius = {maxRadius:R} m).");
        if (!double.IsFinite(crater.DepthMeters) || crater.DepthMeters < 0.0)
            throw new InvalidDataException(
                $"Body '{bodyName}' crater[{index}] depth {crater.DepthMeters} m must be finite " +
                "and >= 0.");
        if (!double.IsFinite(crater.RimHeightMeters) || crater.RimHeightMeters < 0.0)
            throw new InvalidDataException(
                $"Body '{bodyName}' crater[{index}] rim height {crater.RimHeightMeters} m must be " +
                "finite and >= 0.");
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NewLine = "\n",                      // byte-identity across platforms
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    private static VecDto ToVec(in Vec3d v) => new(v.X, v.Y, v.Z);
    private static Vec3d FromVec(VecDto v) => new(v.X, v.Y, v.Z);
    private static QuatDto ToQuat(in QuatD q) => new(q.X, q.Y, q.Z, q.W);
    private static QuatD FromQuat(QuatDto q) => new(q.X, q.Y, q.Z, q.W);

    private sealed record SaveDto(
        int Version, ClockDto Clock, BodyDto System, List<VesselDto> Vessels,
        // Round 7: the automatic-switching policy is world state. Reloading
        // with it off must not silently switch it back on.
        bool AutoModeSwitching,
        // v7 (Phase 13a): BodyStateController's mutation counter and its
        // seeded randomness source (design record §0.4) — both engine/world
        // state rather than system-definition data, so they sit at the
        // save's top level next to AutoModeSwitching rather than inside the
        // body tree.
        long Generation, ulong MasterSeed);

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
        List<BodyDto>? Children)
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
                body.Orbit is { } o ? OrbitDto.From(o) : null,
                body.Rotation is { } r ? RotationDto.From(r) : null,
                body.Atmosphere is { } a ? AtmosphereDto.From(a) : null,
                body.Terrain is { } t ? TerrainDto.From(t) : null,
                body.SeaLevelAltitude,
                // The RESOLVED threshold, always written: a save is
                // self-describing, so a later change to the default rule
                // cannot silently move an old save's mode boundaries
                // (review wf_a03022bb — the first draft wrote nothing here
                // and an explicit physicsAltitude vanished on reload).
                body.PhysicsAltitude,
                craters,
                children);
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

    // Field names mirror the StarSystem JSON schema: the save's system
    // block round-trips through StarSystem.LoadFromJson on load.
    private sealed record TerrainDto(
        int Seed, double Amplitude, double FeatureScale, int Octaves)
    {
        public static TerrainDto From(in TerrainModel t) => new(
            t.Seed, t.AmplitudeMeters, t.FeatureScale, t.Octaves);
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
        VecDto ControlTorque, List<ThrusterDto> Thrusters);
}
