using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Engine.Core;
using Engine.Sim;

namespace Demo.Sandbox;

internal enum FlightStart { Orbit, Surface, Landing }
internal enum BurnDirection { Prograde, Retrograde, RadialOut, RadialIn, Normal, AntiNormal, Pitch }

// Demo/game policy only. Engine modes, contacts, gravity and events remain
// owned by their existing chokepoints; connected parts aggregate into one vessel.
internal sealed partial class SandboxSession
{
    internal CraftLoadout Craft { get; private set; }
    internal List<DetachedCraft> Detached { get; } = [];
    internal sealed record DetachedCraft(string VesselName, CraftLoadout Craft);
    internal int StageCount { get; private set; }
    internal bool GearDeployed { get; private set; } = true;
    internal CraftCondition Condition { get; private set; }
    internal double PitchDegrees { get; set; } = 90;
    internal bool LandingAssist { get; set; }
    internal double PressureAtmospheres => Ship.Parent.Atmosphere is { } a
        ? Math.Max(0, a.DensityAt(Ship.ParentRelativeState(Clock.CurrentSeconds).Position.Length - Ship.Parent.Radius) / 1.225) : 0;
    internal double DryMass => Craft.DryMassKg;
    internal double MaximumThrust => Craft.ActiveEngines.Sum(e => e.ThrustNewtons * (1 + Math.Min(1, PressureAtmospheres) * (e.SeaLevelThrustFactor - 1)));
    internal StarSystem System { get; }
    internal SimClock Clock { get; }
    internal SimulationModeController Controller { get; }
    internal BodyStateController Bodies { get; }
    internal Vessel Ship => Controller.Vessels.First(v => v.Name == "Ranger");
    internal BurnDirection Direction { get; set; } = BurnDirection.Prograde;
    internal double Throttle { get; set; }
    internal long RequestedWarp { get; set; } = 1;
    internal bool Paused { get; set; }
    internal bool MapView { get; set; }
    internal double Fuel => Math.Max(0, Ship.MassKg - DryMass);
    internal double ActiveFuel => Craft.ActiveFuel(Ship.MassKg);
    internal double Altitude
    {
        get { var p = Ship.ParentRelativeState(Clock.CurrentSeconds).Position;
            var fixedPosition = Ship.Parent.Rotation?.ToBodyFixed(p, Clock.CurrentSeconds) ?? p;
            return p.Length - Ship.Parent.SurfaceRadiusAt(fixedPosition.Normalized()); }
    }
    internal double VerticalSpeed
    {
        get { var s = Ship.ParentRelativeState(Clock.CurrentSeconds);
            return Vec3d.Dot(s.Velocity, s.Position.Normalized()); }
    }
    internal string Status { get; private set; } = "Ready";

    internal SandboxSession(FlightStart start = FlightStart.Orbit, PartSize size = PartSize.S, EngineRole role = EngineRole.Starter, CraftLoadout? blueprint = null)
    {
        string directory = ContentDirectory();
        Craft = blueprint is null ? LoadCatalog().Starter(size, role) : new CraftLoadout(blueprint.Assembly.Blueprint);
        System = StarSystem.LoadFromJson(File.ReadAllText(Path.Combine(directory, "system.json")));
        Clock = new(.02); Controller = new(Clock); Bodies = new(System, Clock, Controller, 0x14);
        var body = System["Terra"];
        Vec3d groundDirection = new Vec3d(-1, 0, 1).Normalized();
        Vec3d groundPosition = groundDirection * (body.Radius + (start == FlightStart.Surface ? 1 : 500));
        OrbitalElements orbit = start == FlightStart.Orbit
            ? new(body.Radius + 150000, 0, 0, 0, 0, Math.PI, 0, body.GravitationalParameter)
            : OrbitalMechanics.FromStateVectors(groundPosition,
                (body.Rotation?.SurfaceVelocityAt(groundPosition) ?? Vec3d.Zero) - groundDirection, body.GravitationalParameter, 0);
        Controller.Register(new Vessel("Ranger", body, orbit, Craft.DryMassKg + Craft.FuelKg, Craft.Engine.ExhaustVelocity)
            { DragArea = Craft.DragArea });
        Controller.SetMassProperties(Ship, Craft.MassAt(Ship.MassKg));
        Controller.SetAttitude(Ship, QuatD.FromToRotation(Vec3d.UnitY, Ship.ParentRelativeState(0).Position.Normalized()), Vec3d.Zero);
        Controller.SetGroundContactPoints(Ship, Craft.ContactPoints(GearDeployed));
        if (start != FlightStart.Orbit) Direction = BurnDirection.RadialOut;
        if (start == FlightStart.Surface)
        {
            // Settle through the actual landing path; no private state edits
            // or synthetic save documents to manufacture LANDED state.
            for (int i = 0; i < 1000 && Ship.Mode != VesselMode.Landed; i++) Controller.Advance(1);
            if (Ship.Mode != VesselMode.Landed) throw new InvalidOperationException("Surface start failed to settle.");
        }
        Bodies.InstallEvents(EventScenario.LoadFromJson(File.ReadAllText(Path.Combine(directory, "events.json")), System));
        Attach();
        Status = start == FlightStart.Surface ? "Surface ready: increase throttle to launch." : "Flight ready.";
    }

    private SandboxSession(SaveGame.LoadResult loaded, CraftLoadout craft)
    { Craft = craft; System = loaded.System; Clock = loaded.Clock; Controller = loaded.Controller; Bodies = loaded.BodyController; Attach(); }
    private void Attach() => Controller.Touchdown += e =>
    {
        if (e.Vessel != Ship) return;
        Throttle = 0; CutThrust(); RequestedWarp = 1;
        LandingAssist = false;
        bool supported = HasLandingSupport();
        double safe = supported ? 8 : 2;
        if (e.TouchdownSpeed > safe) Condition = e.TouchdownSpeed <= (supported ? 20 : 6) ? CraftCondition.Damaged : CraftCondition.Wrecked;
        Status = $"Touchdown: {e.TouchdownSpeed:N1} m/s. {Condition}.";
        UpdateMission();
    };
    internal static PartCatalog LoadCatalog() => PartCatalog.Load(File.ReadAllText(Path.Combine(ContentDirectory(), "parts.json")));
    private static string ContentDirectory()
    {
        for (var p = new DirectoryInfo(AppContext.BaseDirectory); p is not null; p = p.Parent)
        {
            string source = Path.Combine(p.FullName, "demos", "Demo.Sandbox");
            if (File.Exists(Path.Combine(source, "system.json"))) return source;
        }
        return AppContext.BaseDirectory;
    }

    private void CutThrust()
    {
        Ship.ThrustNewtons = 0;
        for (int i = 0; i < Ship.Thrusters.Count; i++) Ship.SetThrottle(i, 0);
        Craft.State = Craft.State with { Engines = Craft.State.Engines.Select(e => e with { Throttle = 0 }).ToArray() };
    }
    private void PointForBurn()
    {
            var state = Ship.ParentRelativeState(Clock.CurrentSeconds);
            Vec3d radial = state.Position.Normalized();
            Vec3d prograde = state.Velocity.LengthSquared > 1e-12 ? state.Velocity.Normalized() : radial;
            Vec3d cross = Vec3d.Cross(state.Position, state.Velocity);
            Vec3d normal = cross.LengthSquared > 1e-12 ? cross.Normalized() : Vec3d.UnitY;
            Ship.ThrustDirection = Direction switch {
                BurnDirection.Prograde => prograde, BurnDirection.Retrograde => -prograde,
                BurnDirection.RadialOut => radial, BurnDirection.RadialIn => -radial,
                BurnDirection.Normal => normal, BurnDirection.AntiNormal => -normal,
                BurnDirection.Pitch => radial * Math.Sin(PitchDegrees * Math.PI / 180) + East(radial) * Math.Cos(PitchDegrees * Math.PI / 180),
                _ => throw new InvalidOperationException("Unknown burn direction.") };
        if (LandingAssist) Ship.ThrustDirection = LandingDirection;
        if (Ship.Mode == VesselMode.Landed) Controller.SwitchToPhysics(Ship);
        Controller.SetAttitude(Ship, QuatD.FromToRotation(Vec3d.UnitY, Ship.ThrustDirection), Vec3d.Zero);
    }
    private void Mount(Vessel vessel, CraftLoadout craft, BurnPlan plan)
    {
        vessel.ThrustNewtons = 0;
        Controller.SetThrusters(vessel, plan.Engines.Select(e => new Thruster(e.Position, e.Direction, e.MaxThrustNewtons, e.ExhaustVelocity, e.Throttle)).ToArray());
    }
    internal long Tick()
    {
        long result = AdvanceFlight();
        UpdateMission();
        return result;
    }
    private long AdvanceFlight()
    {
        if (Paused) return 0;
        if (Condition != CraftCondition.Intact) { Throttle = 0; LandingAssist = false; }
        if (!double.IsFinite(PitchDegrees) || PitchDegrees < -90 || PitchDegrees > 90) throw new InvalidOperationException("Invalid pitch.");
        if (LandingAssist) GuideLanding();
        if (!double.IsFinite(Throttle) || Throttle < 0 || Throttle > 1 || RequestedWarp < 1 || RequestedWarp > 1000000)
            throw new InvalidOperationException("Invalid flight controls.");
        if (Throttle == 0) { CutThrust(); return Controller.Advance(RequestedWarp); }
        long advanced = 0;
        for (long i = 0, count = Math.Min(RequestedWarp, 100); i < count; i++)
        {
            if (LandingAssist) GuideLanding();
            Craft.State = Craft.State with { Engines = Craft.State.Engines.Select(e => e with { Throttle = e.Armed ? Throttle : 0 }).ToArray() };
            var plan = Craft.Assembly.PlanBurn(Craft.State, Clock.FixedDeltaTime, PressureAtmospheres);
            if (!plan.Engines.Any(e => e.Throttle * e.MaxThrustNewtons > 1e-8))
            { Throttle = 0; CutThrust(); Status = Craft.CanSeparate ? "Active engines empty: G to stage, then raise throttle." : "Fuel exhausted; coasting."; break; }
            PointForBurn(); Mount(Ship, Craft, plan);
            long step = Controller.Advance(1); advanced += step;
            if (step != 1) break;
            Craft.State = plan.AfterTick;
            double expected = Craft.Assembly.ComputeMass(Craft.State).MassKg;
            double residual = Ship.MassKg - expected;
            if (Math.Abs(residual) > 1e-9 * (Craft.DryMassKg + Craft.FuelKg)) throw new InvalidOperationException("Engine/resource mass disagreement.");
            // Only adjust roundoff in an active, nonempty feed. Never refill an empty engine.
            var fuel = Craft.State.Tanks.ToArray();
            var active = Craft.Assembly.Blueprint.EngineGroups.Where(g => Craft.State.Engines.Single(e => e.Id == g.Id).Armed).SelectMany(g => g.Feeds).SelectMany(f => f.TankInstanceIds).ToHashSet();
            for (int t = 0; t < fuel.Length && residual != 0; t++)
            {
                double capacity = Craft.Instances.Single(p => p.Id == fuel[t].InstanceId).Definition.FuelKg;
                if (active.Contains(fuel[t].InstanceId) && fuel[t].MassKg > 0 && fuel[t].MassKg + residual >= 0 && fuel[t].MassKg + residual <= capacity)
                { fuel[t] = fuel[t] with { MassKg = fuel[t].MassKg + residual }; residual = 0; }
            }
            Craft.State = Craft.State with { Tanks = fuel };
            Controller.SetMassProperties(Ship, Craft.MassAt(Ship.MassKg));
            if (Throttle == 0 || ActiveFuel < 1e-9) { Throttle = 0; CutThrust(); break; }
        }
        if (advanced == 0 && Throttle == 0) return Controller.Advance(RequestedWarp);
        return advanced;
    }

    internal void Coast()
    {
        Throttle = 0; CutThrust();
        if (Ship.Mode == VesselMode.Physics)
        {
            try { Controller.SwitchToRails(Ship); Status = "Coasting on rails."; }
            catch (InvalidOperationException) { Status = "Coasting; atmosphere, altitude or encounter still requires physics."; }
        }
    }

    internal bool Stage()
    {
        if (Condition != CraftCondition.Intact) { Status = "Damaged craft cannot stage."; return false; }
        if (!Craft.CanSeparate) { Status = "No separator remains."; return false; }
        if (Ship.Mode == VesselMode.Landed || Bodies.NBodyWindows.Count != 0)
        { Status = "Separate in flight, outside an active encounter."; return false; }
        var plan = Craft.Assembly.PlanSeparation(Craft.State);
        var next = new CraftLoadout(plan.Components[0].Blueprint, plan.Components[0].State);
        var sections = plan.Components.Skip(1).Select(c => (Plan: c, Craft: new CraftLoadout(c.Blueprint, c.State))).ToArray();
        var names = sections.Select((_, i) => $"Ranger-Booster-{Detached.Count + i + 1}").ToArray();
        if (names.Any(n => Controller.Vessels.Any(v => v.Name == n))) throw new InvalidOperationException("Stage name already exists.");
        foreach (var section in sections)
            if (section.Plan.Properties.InertiaAboutCom is not { IsInvertible: true }) throw new InvalidOperationException("Invalid separated inertia.");
        double totalDropped = sections.Sum(c => c.Plan.Properties.MassKg);
        if (totalDropped >= Ship.MassKg) throw new InvalidOperationException("Invalid separated mass.");
        if (Ship.Mode == VesselMode.Rails) Controller.SwitchToPhysics(Ship);
        Vec3d velocity = Ship.ParentRelativeState(Clock.CurrentSeconds).Velocity;
        var orientation = Ship.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation;
        double originalMass = Ship.MassKg;
        CutThrust(); Controller.SetThrusters(Ship, []);
        for (int i = 0; i < sections.Length; i++)
        {
            var section = sections[i]; double mass = section.Plan.Properties.MassKg;
            double kick = sections.Length == 1 ? 2 * (originalMass - mass) / originalMass : 2;
            Vec3d target = velocity + orientation.Rotate(section.Plan.OutwardDirection) * kick;
            Vec3d current = Ship.ParentRelativeState(Clock.CurrentSeconds).Velocity;
            Vec3d relative = (target - current) * (Ship.MassKg / (Ship.MassKg - mass));
            var vessel = Controller.Separate(Ship, names[i], mass, relative, section.Craft.DragArea, section.Craft.Engine.ExhaustVelocity, section.Plan.Properties);
            // A detached radial component is compiled in its own +X mount frame.
            var oldRootPose = Craft.Assembly.Poses.Single(p => p.InstanceId == section.Craft.Instances[0].Id);
            Controller.SetAttitude(vessel, orientation * oldRootPose.Orientation, oldRootPose.Orientation.Conjugate().Rotate(Ship.AngularVelocityBody));
            Mount(vessel, section.Craft, section.Craft.Assembly.PlanBurn(section.Craft.State, Clock.FixedDeltaTime));
            Controller.SetGroundContactPoints(vessel, section.Craft.ContactPoints(false));
            Detached.Add(new(vessel.Name, section.Craft));
        }
        Craft = next; Throttle = 0; RequestedWarp = 1;
        Controller.SetMassProperties(Ship, Craft.MassAt(Ship.MassKg), Craft.Engine.ExhaustVelocity);
        Ship.DragArea = Craft.DragArea;
        Controller.SetGroundContactPoints(Ship, Craft.ContactPoints(GearDeployed));
        Mount(Ship, Craft, Craft.Assembly.PlanBurn(Craft.State, Clock.FixedDeltaTime));
        StageCount++;
        Status = "Stage separated. Raise throttle to ignite the remaining armed engines.";
        return true;
    }

    internal string Save() => JsonSerializer.Serialize(new Snapshot3(4,
        SaveGame.Save(System, Clock, Controller, Bodies), Craft.Assembly.Blueprint, Craft.State, Direction, Throttle, RequestedWarp, Paused, MapView,
        Detached.Select(d => new ComponentSnapshot(d.VesselName, d.Craft.Assembly.Blueprint, d.Craft.State)).ToArray(), StageCount, GearDeployed, Condition, PitchDegrees, LandingAssist, Mission));
    private static SandboxSession LoadLegacy(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("Version", out var version)) throw new InvalidDataException("Missing sandbox save version.");
        Snapshot s;
        if (version.GetInt32() == 1)
        {
            var legacy = JsonSerializer.Deserialize<LegacySnapshot>(json) ?? throw new InvalidDataException("Empty sandbox save.");
            var legacyCraft = new CraftLoadout(legacy.Parts);
            s = new(2, legacy.World, legacyCraft.Instances.ToArray(), legacy.Direction, legacy.Throttle, legacy.RequestedWarp, legacy.Paused, legacy.MapView, [], 0);
        }
        else s = JsonSerializer.Deserialize<Snapshot>(json) ?? throw new InvalidDataException("Empty sandbox save.");
        if (s.Version != 2 || !Enum.IsDefined(s.Direction) || !double.IsFinite(s.Throttle) ||
            s.Throttle < 0 || s.Throttle > 1 || s.RequestedWarp < 1 || s.RequestedWarp > 1000000 || string.IsNullOrWhiteSpace(s.World) ||
            s.Detached is null || s.Detached.Length > 1 || s.StageCount != s.Detached.Length)
            throw new InvalidDataException("Unsupported or invalid sandbox save.");
        var craft = new CraftLoadout(s.Parts);
        var loaded = SaveGame.Load(s.World);
        var ship = loaded.Controller.Vessels.SingleOrDefault(v => v.Name == "Ranger");
        craft.RestoreLegacyFuel(ship?.MassKg ?? 0);
        ValidateCraft(ship, craft);
        if (loaded.BodyController.Events is null || !loaded.System.Bodies.Any(b => b.Name == "Terra"))
            throw new InvalidDataException("Sandbox world must contain Terra and its event scenario.");
        var result = new SandboxSession(loaded, craft) { Direction = s.Direction, Throttle = s.Throttle, RequestedWarp = s.RequestedWarp,
            Paused = s.Paused, MapView = s.MapView, Status = "Save restored.", StageCount = s.StageCount };
        var ids = craft.Instances.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var d in s.Detached)
        {
            if (d is null || d.VesselName != "Ranger-Booster-1" || craft.CanSeparate) throw new InvalidDataException("Invalid detached stage.");
            var section = new CraftLoadout(d.Parts, true);
            section.State = section.State with { Engines = section.State.Engines.Select(e => e with { Armed = false, Throttle = 0 }).ToArray() };
            section.RestoreLegacyFuel(loaded.Controller.Vessels.SingleOrDefault(v => v.Name == d.VesselName)?.MassKg ?? 0);
            ValidateCraft(loaded.Controller.Vessels.SingleOrDefault(v => v.Name == d.VesselName), section);
            if (section.Instances.Any(p => !ids.Add(p.Id))) throw new InvalidDataException("Part instances cannot belong to two vessels.");
            result.Detached.Add(new(d.VesselName, section));
        }
        if (version.GetInt32() == 1) loaded.Controller.SetMassProperties(ship!, craft.MassAt(ship!.MassKg));
        result.MigrateFootprints(true);
        return result;
    }
    private static void ValidateCraft(Vessel? vessel, CraftLoadout craft)
    {
        // Separation subtraction may move the last bit across the dry/wet endpoint.
        double tolerance = 1e-9 * (craft.DryMassKg + craft.FuelKg);
        if (vessel is null || vessel.MassKg < craft.DryMassKg + craft.ReservedFuelKg - tolerance ||
            vessel.MassKg > craft.DryMassKg + craft.FuelKg + tolerance || vessel.ExhaustVelocity != craft.Engine.ExhaustVelocity)
            throw new InvalidDataException("Saved craft and vessel mass/engine disagree.");
    }
    internal static SandboxSession Load(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("Version", out var version)) throw new InvalidDataException("Missing sandbox version.");
        if (version.GetInt32() is 1 or 2) return LoadLegacy(json);
        var s = JsonSerializer.Deserialize<Snapshot3>(json) ?? throw new InvalidDataException("Empty save.");
        if (s.Version is not (3 or 4) || s.Blueprint is null || s.State is null || s.Detached is null || s.Detached.Length > 5 || s.StageCount < 0 || s.StageCount > 2 ||
            !Enum.IsDefined(s.Direction) || !double.IsFinite(s.Throttle) || s.Throttle < 0 || s.Throttle > 1 || s.RequestedWarp < 1 || s.RequestedWarp > 1000000)
            throw new InvalidDataException("Invalid sandbox state.");
        if ((s.StageCount, s.Detached.Length) is not ((0, 0) or (1, 1) or (1, 2) or (1, 4) or (2, 3) or (2, 5))) throw new InvalidDataException("Stage count and components disagree.");
        if (!Enum.IsDefined(s.Condition) || !double.IsFinite(s.PitchDegrees) || s.PitchDegrees < -90 || s.PitchDegrees > 90)
            throw new InvalidDataException("Invalid landing controls.");
        var craft = new CraftLoadout(s.Blueprint, s.State);
        if (craft.Parts[0].Kind != PartKind.Command) throw new InvalidDataException("Ranger needs its command root.");
        var loaded = SaveGame.Load(s.World);
        var ship = loaded.Controller.Vessels.SingleOrDefault(v => v.Name == "Ranger"); ValidateCraft(ship, craft);
        if (loaded.BodyController.Events is null || !loaded.System.Bodies.Any(b => b.Name == "Terra")) throw new InvalidDataException("Missing sandbox world.");
        var result = new SandboxSession(loaded, craft) { Direction = s.Direction, Throttle = s.Throttle, RequestedWarp = s.RequestedWarp,
            Paused = s.Paused, MapView = s.MapView, StageCount = s.StageCount, Status = "Save restored.",
            GearDeployed = s.GearDeployed, Condition = s.Condition, PitchDegrees = s.PitchDegrees, LandingAssist = s.LandingAssist, Mission = s.Mission };
        var ids = craft.Instances.Select(p => p.Id).ToHashSet();
        for (int i = 0; i < s.Detached.Length; i++)
        {
            var d = s.Detached[i]; if (d is null || d.VesselName != $"Ranger-Booster-{i + 1}") throw new InvalidDataException("Invalid stage identity.");
            var section = new CraftLoadout(d.Blueprint, d.State);
            if (section.State.Engines.Any(e => e.Armed || e.Throttle != 0) || section.Parts.Any(p => p.Kind == PartKind.Command) || section.Instances.Any(p => !ids.Add(p.Id))) throw new InvalidDataException("Conflicting stage ownership.");
            ValidateCraft(loaded.Controller.Vessels.SingleOrDefault(v => v.Name == d.VesselName), section);
            result.Detached.Add(new(d.VesselName, section));
        }
        if (loaded.Controller.Vessels.Count(v => v.Name.StartsWith("Ranger-Booster-", StringComparison.Ordinal)) != result.Detached.Count)
            throw new InvalidDataException("Untracked detached vessel.");
        foreach (var pair in new[] { new DetachedCraft("Ranger", craft) }.Concat(result.Detached))
        {
            var vessel = loaded.Controller.Vessels.Single(v => v.Name == pair.VesselName);
            if (Math.Abs(vessel.MassKg - pair.Craft.Assembly.ComputeMass(pair.Craft.State).MassKg) > 1e-9 * (pair.Craft.DryMassKg + pair.Craft.FuelKg)) throw new InvalidDataException("Fuel and vessel mass disagree.");
        }
        result.MigrateFootprints(s.Version < 4);
        result.ValidateMission();
        return result;
    }
    private sealed record ComponentSnapshot(string VesselName, CraftBlueprint Blueprint, CraftState State);
    private sealed record Snapshot3(int Version, string World, CraftBlueprint Blueprint, CraftState State, BurnDirection Direction, double Throttle,
        long RequestedWarp, bool Paused, bool MapView, ComponentSnapshot[] Detached, int StageCount,
        bool GearDeployed = true, CraftCondition Condition = CraftCondition.Intact, double PitchDegrees = 90,
        bool LandingAssist = false, MissionProgress? Mission = null);
    internal void SaveToDisk(string path)
    { string temporary = path + ".tmp"; File.WriteAllText(temporary, Save()); File.Move(temporary, path, true); }
    private sealed record LegacySnapshot(int Version, string World, PartDefinition[] Parts, BurnDirection Direction, double Throttle, long RequestedWarp, bool Paused, bool MapView);
    private sealed record DetachedSnapshot(string VesselName, PartInstance[] Parts);
    private sealed record Snapshot(int Version, string World, PartInstance[] Parts, BurnDirection Direction, double Throttle,
        long RequestedWarp, bool Paused, bool MapView, DetachedSnapshot[] Detached, int StageCount);
}
