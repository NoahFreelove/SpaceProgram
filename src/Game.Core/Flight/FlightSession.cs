using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

/// <summary>
/// One running flight: the simulated world, the player's craft and everything
/// it has dropped. Headless and deterministic — the same commands on the same
/// ticks give the same result.
/// </summary>
/// <remarks>
/// Vessel mode changes, separation, mass and attitude still go through
/// <see cref="SimulationModeController"/>; this class owns game policy only
/// (fuel, staging, steering, damage). Drive it with <see cref="Controls"/> and
/// <see cref="Tick"/>; read <see cref="Telemetry"/>; react to <see cref="EventRaised"/>.
/// </remarks>
public sealed partial class FlightSession
{
    public const double TickSeconds = .02;
    /// <summary>Highest warp at which thrust and steering keep working.</summary>
    public const long PhysicsWarpLimit = 10;
    public static readonly IReadOnlyList<long> WarpSteps = [1, 2, 4, 10, 50, 100, 1000, 10000, 100000, 1000000];

    private readonly List<FlightCraft> _crafts = [];
    private QuatD? _hold;
    private bool _wasBurning;

    public ContentDatabase Content { get; }
    public WorldDefinition World { get; }
    public string? EventSetId { get; private init; }
    public StarSystem System { get; }
    public SimClock Clock { get; }
    public SimulationModeController Controller { get; }
    public BodyStateController Bodies { get; }
    public IReadOnlyList<FlightCraft> Crafts => _crafts;
    public FlightCraft Active { get; private set; }
    public Vessel Vessel => VesselOf(Active);
    public FlightControls Controls { get; } = new();
    public ManeuverPlan Plan { get; } = new();
    /// <summary>Name of the targeted body or vessel, or null.</summary>
    public string? Target { get; set; }
    public FlightTelemetry Telemetry { get; private set; } = new();
    public long RequestedWarp { get; set; } = 1;
    /// <summary>Ticks actually simulated by the most recent <see cref="Tick"/>.</summary>
    public long AppliedWarp { get; private set; } = 1;
    public bool Paused { get; set; }
    /// <summary>Tick at which this flight's clock started counting mission time.</summary>
    public long StartTick { get; private init; }
    public double MissionSeconds => (Clock.TickCount - StartTick) * Clock.FixedDeltaTime;

    /// <summary>Raised synchronously from <see cref="Tick"/> and commands.</summary>
    public event Action<FlightEvent>? EventRaised;

    public Vessel VesselOf(FlightCraft craft) => Controller.Vessels.First(v => v.Name == craft.VesselName);

    public FlightSession(ContentDatabase content, WorldDefinition world, CraftLoadout design,
        LaunchKind launch = LaunchKind.Pad, string craftName = "Pathfinder", string? siteId = null, string? eventSet = null)
    {
        Content = content; World = world; EventSetId = eventSet;
        System = world.Build(); Clock = new(TickSeconds); Controller = new(Clock); Bodies = new(System, Clock, Controller, 0x14);
        var loadout = new CraftLoadout(design.Assembly.Blueprint);
        var site = world.Site(siteId); var body = System[site.Body];
        Vec3d direction = body.Rotation?.ToParentRelative(site.BodyFixedDirection, 0) ?? site.BodyFixedDirection;
        double ground = body.SurfaceRadiusAt(site.BodyFixedDirection);
        Vec3d start = direction * (ground + (launch == LaunchKind.Pad ? 1 : 1500));
        double orbitRadius = Math.Max(body.AtmosphereTopRadius, body.Radius) + Math.Max(30000, body.Radius * .05);
        OrbitalElements orbit = launch == LaunchKind.Orbit
            ? new(orbitRadius, 0, 0, 0, 0, Math.PI, 0, body.GravitationalParameter)
            : OrbitalMechanics.FromStateVectors(start, (body.Rotation?.SurfaceVelocityAt(start) ?? Vec3d.Zero) - direction, body.GravitationalParameter, 0);
        Active = new(craftName, loadout, false); _crafts.Add(Active);
        Controller.Register(new Vessel(craftName, body, orbit, loadout.DryMassKg + loadout.FuelKg, loadout.NominalExhaustVelocity) { DragArea = loadout.DragArea });
        Controller.SetMassProperties(Vessel, loadout.MassAt(Vessel.MassKg));
        Controller.SetAttitude(Vessel, UprightAttitude(Vessel.ParentRelativeState(0).Position, body.Rotation?.SpinAxis ?? Vec3d.UnitY), Vec3d.Zero);
        Controller.SetGroundContactPoints(Vessel, loadout.ContactPoints(Active.GearDeployed));
        if (launch == LaunchKind.Pad)
        {
            for (int i = 0; i < 1000 && Vessel.Mode != VesselMode.Landed; i++) Controller.Advance(1);
            if (Vessel.Mode != VesselMode.Landed) throw new InvalidOperationException("The craft failed to settle on the pad.");
        }
        if (launch == LaunchKind.Orbit) Controls.Frame = SpeedFrame.Orbit;
        if (eventSet is not null) Bodies.InstallEvents(content.Get<WorldEventSet>("events", eventSet).Build(System));
        StartTick = Clock.TickCount;
        Attach(); UpdateTelemetry(true);
    }

    /// <summary>Nose up, body +X east and +Z south, so "yaw right" tips a launching rocket east.</summary>
    internal static QuatD UprightAttitude(in Vec3d position, in Vec3d spinAxis)
    {
        Vec3d up = position.Normalized(), east = Vec3d.Cross(spinAxis, up);
        east = east.LengthSquared > 1e-12 ? east.Normalized() : Vec3d.UnitX;
        QuatD tilt = QuatD.FromToRotation(Vec3d.UnitY, up); Vec3d x = tilt.Rotate(Vec3d.UnitX);
        return (QuatD.FromAxisAngle(up, Math.Atan2(Vec3d.Dot(Vec3d.Cross(x, east), up), Vec3d.Dot(x, east))) * tilt).Normalized();
    }

    private void Attach()
    {
        ListenForWorldEvents();
        Controller.Touchdown += e =>
        {
            var craft = _crafts.FirstOrDefault(c => c.VesselName == e.Vessel.Name);
            if (craft is null) return;
            if (craft == Active) { Controls.Throttle = 0; RequestedWarp = 1; }
            CutThrust(e.Vessel, craft);
            bool supported = HasLandingSupport(craft);
            craft.Condition = craft.Condition == HullCondition.Destroyed || e.TouchdownSpeed > (supported ? 20 : 8) ? HullCondition.Destroyed
                : craft.Condition == HullCondition.Damaged || e.TouchdownSpeed > (supported ? 8 : 3) ? HullCondition.Damaged : HullCondition.Intact;
            Raise(FlightEventKind.Touchdown, craft.VesselName, $"Touchdown at {e.TouchdownSpeed:N1} m/s", e.TouchdownSpeed);
            if (craft.Condition == HullCondition.Damaged) Raise(FlightEventKind.Damaged, craft.VesselName, "Hull damaged", e.TouchdownSpeed);
            if (craft.Condition == HullCondition.Destroyed) Raise(FlightEventKind.Destroyed, craft.VesselName, "Craft destroyed", e.TouchdownSpeed);
        };
    }

    internal void Raise(FlightEventKind kind, string subject, string message, double magnitude = 0)
    {
        var vessel = Controller.Vessels.FirstOrDefault(v => v.Name == subject);
        EventRaised?.Invoke(new(kind, Clock.CurrentSeconds, subject, message, magnitude,
            vessel?.ParentRelativeState(Clock.CurrentSeconds).Position));
    }

    /// <summary>Advances the world by one fixed step (or <see cref="RequestedWarp"/> of them).</summary>
    public long Tick()
    {
        if (Paused) return 0;
        string body = Vessel.Parent.Name;
        AppliedWarp = Advance();
        if (Vessel.Parent.Name != body) Raise(FlightEventKind.BodyChanged, Active.VesselName, $"Entered the influence of {Vessel.Parent.Name}");
        ReportWorldEvents();
        UpdateTelemetry();
        return AppliedWarp;
    }

    private long Advance()
    {
        RequestedWarp = Math.Clamp(RequestedWarp, 1, 1000000);
        if (Active.Condition != HullCondition.Intact) Controls.Throttle = 0;
        Controls.Throttle = double.IsFinite(Controls.Throttle) ? Math.Clamp(Controls.Throttle, 0, 1) : 0;
        bool burning = Controls.Throttle > 0 && Active.Loadout.ActiveFuelKg > 1e-9 && (Vessel.Mode != VesselMode.Landed || CanLiftOff());
        if (Controls.Throttle > 0 && !burning && _wasBurning)
            Raise(FlightEventKind.Flameout, Active.VesselName, Active.Loadout.HasNextStage ? "Stage empty" : "Out of fuel");
        bool steering = Vessel.Mode != VesselMode.Landed && RequestedWarp <= PhysicsWarpLimit
            && (Controls.HasRotationInput || NeedsPointing());
        if (burning != _wasBurning)
        { Raise(burning ? FlightEventKind.Ignition : FlightEventKind.Shutdown, Active.VesselName, burning ? "Ignition" : "Engine cutoff"); _wasBurning = burning; }
        if (!burning && !steering)
        {
            CutThrust(Vessel, Active);
            if (Vessel.Mode == VesselMode.Physics && RequestedWarp > 1) TryReturnToRails();
            return Controller.Advance(RequestedWarp);
        }
        long advanced = 0;
        for (long i = 0, count = Math.Min(RequestedWarp, PhysicsWarpLimit); i < count; i++)
        {
            if (Vessel.Mode == VesselMode.Landed)
            {
                Controller.SwitchToPhysics(Vessel);
                Raise(FlightEventKind.Liftoff, Active.VesselName, "Liftoff");
            }
            else if (Vessel.Mode == VesselMode.Rails) Controller.SwitchToPhysics(Vessel);
            burning &= Controls.Throttle > 0 && Active.Loadout.ActiveFuelKg > 1e-9;
            BurnPlan? plan = burning ? Ignite() : null;
            if (plan is null) CutThrust(Vessel, Active);
            Vessel.ControlTorque = SteeringTorque();
            long step = Controller.Advance(1); advanced += step;
            if (plan is not null && step == 1) Consume(plan);
            if (step != 1 || Vessel.Mode == VesselMode.Landed) break;
        }
        return advanced;
    }

    private void TryReturnToRails()
    {
        try { Controller.SetAttitude(Vessel, Vessel.Orientation, Vec3d.Zero); Vessel.ControlTorque = Vec3d.Zero; Controller.SwitchToRails(Vessel); }
        catch (InvalidOperationException) { RequestedWarp = Math.Min(RequestedWarp, Bodies.NBodyWindows.Count > 0 ? SimulationModeController.MaxPhysicsWarpFactor : PhysicsWarpLimit); }
    }

    private bool CanLiftOff()
    {
        var state = Vessel.ParentRelativeState(Clock.CurrentSeconds);
        double thrust = MaxThrust(Active.Loadout, PressureAtm(Vessel)) * Controls.Throttle;
        return thrust > Vessel.MassKg * Vessel.Parent.GravitationalParameter / state.Position.LengthSquared;
    }

    // ---- propulsion -----------------------------------------------------

    private double PressureAtm(Vessel vessel) => vessel.Parent.Atmosphere is { } a
        ? Math.Max(0, a.DensityAt(vessel.ParentRelativeState(Clock.CurrentSeconds).Position.Length - vessel.Parent.Radius) / 1.225) : 0;
    private static double MaxThrust(CraftLoadout loadout, double pressure) =>
        loadout.ActiveEngines.Sum(e => e.Definition.ThrustNewtons * (1 + Math.Min(1, pressure) * (e.Definition.SeaLevelThrustFactor - 1)));

    private BurnPlan Ignite()
    {
        var loadout = Active.Loadout;
        loadout.State = loadout.State with { Engines = loadout.State.Engines.Select(e => e with { Throttle = e.Armed ? Controls.Throttle : 0 }).ToArray() };
        var plan = loadout.Assembly.PlanBurn(loadout.State, Clock.FixedDeltaTime, PressureAtm(Vessel));
        Vessel.ThrustNewtons = 0;
        Controller.SetThrusters(Vessel, plan.Engines.Select(e => new Thruster(e.Position, e.Direction, e.MaxThrustNewtons, e.ExhaustVelocity, e.Throttle)).ToArray());
        Active.Engines = plan.Engines.Where(e => e.Throttle > 0)
            .Select(e => new EngineReadout(loadout[e.EngineInstanceId], e.Position, e.Direction, e.Throttle, e.Throttle * e.MaxThrustNewtons)).ToArray();
        return plan;
    }

    private void Consume(BurnPlan plan)
    {
        var loadout = Active.Loadout;
        loadout.State = plan.AfterTick;
        // The integrator owns the vessel's mass; fold its last-bit rounding into an active tank.
        double residual = Vessel.MassKg - loadout.Assembly.ComputeMass(loadout.State).MassKg;
        if (Math.Abs(residual) > 1e-9 * (loadout.DryMassKg + loadout.FuelCapacityKg)) throw new InvalidOperationException("Engine and tank mass disagree.");
        var active = loadout.ActiveTankIds; var tanks = loadout.State.Tanks.ToArray();
        for (int i = 0; i < tanks.Length && residual != 0; i++)
        {
            double mass = tanks[i].MassKg + residual;
            if (tanks[i].MassKg > 0 && active.Contains(tanks[i].InstanceId) && mass >= 0 && mass <= loadout[tanks[i].InstanceId].Definition.FuelKg)
            { tanks[i] = tanks[i] with { MassKg = mass }; residual = 0; }
        }
        loadout.State = loadout.State with { Tanks = tanks };
        if (Vessel.Mode != VesselMode.Landed) Controller.SetMassProperties(Vessel, loadout.MassAt(Vessel.MassKg));
    }

    private static void CutThrust(Vessel vessel, FlightCraft craft)
    {
        vessel.ThrustNewtons = 0; vessel.ControlTorque = Vec3d.Zero;
        for (int i = 0; i < vessel.Thrusters.Count; i++) vessel.SetThrottle(i, 0);
        craft.Engines = [];
        craft.Loadout.State = craft.Loadout.State with { Engines = craft.Loadout.State.Engines.Select(e => e with { Throttle = 0 }).ToArray() };
    }

    // ---- steering -------------------------------------------------------

    /// <summary>Inertial direction the current SAS mode wants the nose to face, or null for hold/off.</summary>
    private Vec3d? SasDirection()
    {
        var state = Vessel.ParentRelativeState(Clock.CurrentSeconds);
        Vec3d velocity = Controls.Frame == SpeedFrame.Surface
            ? state.Velocity - Vec3d.Cross(Vessel.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero, state.Position) : state.Velocity;
        Vec3d normal = Vec3d.Cross(state.Position, state.Velocity), radial = state.Position.Normalized();
        Vec3d? Unit(Vec3d v) => v.LengthSquared > 1e-6 ? v.Normalized() : null;
        return Controls.Sas switch
        {
            SasMode.Prograde => Unit(velocity), SasMode.Retrograde => Unit(-velocity),
            SasMode.Normal => Unit(normal), SasMode.AntiNormal => Unit(-normal),
            SasMode.RadialOut => radial, SasMode.RadialIn => -radial,
            SasMode.Maneuver => Telemetry.Orbit is { } o && Plan.NextBurnVector(o.Elements, Clock) is { } burn ? Unit(burn) : null,
            SasMode.Target => Unit(TargetOffset(state.Position)), SasMode.AntiTarget => Unit(-TargetOffset(state.Position)),
            _ => null,
        };
    }

    /// <summary>Vector from the craft to the target in inertial axes; zero without a valid target.</summary>
    private Vec3d TargetOffset(in Vec3d position)
    {
        double time = Clock.CurrentSeconds;
        Vec3d? target = System.Bodies.FirstOrDefault(b => b.Name == Target)?.AbsolutePosition(time) ?? Controller.Vessels.FirstOrDefault(v => v.Name == Target)?.AbsolutePosition(time);
        return target is { } t ? t - Vessel.Parent.AbsolutePosition(time) - position : Vec3d.Zero;
    }

    private bool NeedsPointing()
    {
        if (Vessel.Inertia is null || Controls.Sas == SasMode.Off) return false;
        var attitude = Vessel.ParentRelativeAttitude(Clock.CurrentSeconds);
        if (attitude.AngularVelocityBody.Length > 1e-5) return true;
        return SasDirection() is { } d && AttitudeControl.NoseError(attitude.Orientation, d).Length > .004;
    }

    private Vec3d SteeringTorque()
    {
        if (Vessel.Inertia is not { } inertia) return Vec3d.Zero;
        var attitude = Vessel.ParentRelativeAttitude(Clock.CurrentSeconds);
        Vec3d authority = ControlAuthority();
        var command = new Vec3d(Math.Clamp(Controls.Pitch, -1, 1), Math.Clamp(Controls.Roll, -1, 1), Math.Clamp(Controls.Yaw, -1, 1));
        if (Controls.HasRotationInput)
        {
            _hold = null;
            return new(command.X * authority.X, command.Y * authority.Y, command.Z * authority.Z);
        }
        if (Controls.Sas == SasMode.Off) { _hold = null; return Vec3d.Zero; }
        Vec3d error;
        if (SasDirection() is { } direction) { _hold = null; error = AttitudeControl.NoseError(attitude.Orientation, direction); }
        else
        {
            // Brake first, then latch: holding the attitude at key release would swing back.
            if (_hold is null && attitude.AngularVelocityBody.Length < .01) _hold = attitude.Orientation;
            error = _hold is { } hold ? AttitudeControl.AttitudeError(attitude.Orientation, hold) : Vec3d.Zero;
        }
        return AttitudeControl.Torque(error, attitude.AngularVelocityBody, inertia, authority, Clock.FixedDeltaTime);
    }

    /// <summary>Available torque about body X/Y/Z: reaction wheels in the pod plus engine gimbal.</summary>
    private Vec3d ControlAuthority()
    {
        double wheels = Active.Loadout.Parts.Where(p => p.Definition.Kind == PartKind.Command).Sum(p => p.Definition.DryMassKg * 12);
        double gimbal = Active.Engines.Sum(e => e.ThrustNewtons * Math.Abs(Vessel.CenterOfMass.Y - e.Position.Y) * .06);
        return new(wheels + gimbal, wheels * .6 + gimbal * .05, wheels + gimbal);
    }

    // ---- commands -------------------------------------------------------

    public void ToggleGear()
    {
        if (!Active.Loadout.HasLandingGear || Active.Condition != HullCondition.Intact) { Raise(FlightEventKind.Message, Active.VesselName, "No working landing gear"); return; }
        Active.GearDeployed = Controls.Gear = !Active.GearDeployed;
        Controller.SetGroundContactPoints(Vessel, Active.Loadout.ContactPoints(Active.GearDeployed));
        Raise(Active.GearDeployed ? FlightEventKind.GearDeployed : FlightEventKind.GearRetracted, Active.VesselName, Active.GearDeployed ? "Gear down" : "Gear up");
    }

    private bool HasLandingSupport(FlightCraft craft)
    {
        if (!craft.GearDeployed || !craft.Loadout.HasLandingGear) return false;
        var vessel = VesselOf(craft); double time = Clock.CurrentSeconds;
        return Vec3d.Dot(vessel.ParentRelativeAttitude(time).Orientation.Rotate(Vec3d.UnitY), vessel.ParentRelativeState(time).Position.Normalized()) > .85;
    }

    /// <summary>Fires the next stage: cuts its separators and arms the engines it releases.</summary>
    public bool Stage()
    {
        if (Active.Condition != HullCondition.Intact || !Active.Loadout.HasNextStage || Vessel.Mode == VesselMode.Landed || Bodies.NBodyWindows.Count != 0)
        { Raise(FlightEventKind.Message, Active.VesselName, "Cannot stage now"); return false; }
        var ship = Vessel; var loadout = Active.Loadout;
        var plan = loadout.Assembly.PlanSeparation(loadout.State);
        var dropped = plan.Components.Skip(1).ToArray();
        if (ship.Mode == VesselMode.Rails) Controller.SwitchToPhysics(ship);
        Vec3d velocity = ship.ParentRelativeState(Clock.CurrentSeconds).Velocity;
        QuatD orientation = ship.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation;
        double originalMass = ship.MassKg;
        CutThrust(ship, Active); Controller.SetThrusters(ship, []);
        foreach (var part in dropped)
        {
            var section = new CraftLoadout(part.Blueprint, part.State); double mass = part.Properties.MassKg;
            double kick = dropped.Length == 1 ? 2 * (originalMass - mass) / originalMass : 2;
            Vec3d target = velocity + orientation.Rotate(part.OutwardDirection) * kick;
            Vec3d relative = (target - ship.ParentRelativeState(Clock.CurrentSeconds).Velocity) * (ship.MassKg / (ship.MassKg - mass));
            string name = Enumerable.Range(1, 1000).Select(n => $"{Active.VesselName} debris {n}").First(n => Controller.Vessels.All(v => v.Name != n));
            var vessel = Controller.Separate(ship, name, mass, relative, section.DragArea, section.NominalExhaustVelocity, part.Properties);
            var rootPose = loadout[section.Parts[0].Id].Pose;
            Controller.SetAttitude(vessel, orientation * rootPose.Orientation, rootPose.Orientation.Conjugate().Rotate(ship.AngularVelocityBody));
            var craft = new FlightCraft(name, section, true) { GearDeployed = false };
            Controller.SetGroundContactPoints(vessel, section.ContactPoints(false));
            _crafts.Add(craft);
        }
        Active.Loadout = new(plan.Components[0].Blueprint, plan.Components[0].State);
        Controller.SetMassProperties(ship, Active.Loadout.MassAt(ship.MassKg), Active.Loadout.NominalExhaustVelocity);
        ship.DragArea = Active.Loadout.DragArea;
        Controller.SetGroundContactPoints(ship, Active.Loadout.ContactPoints(Active.GearDeployed));
        _deltaVTick = long.MinValue;
        Raise(FlightEventKind.StageSeparated, Active.VesselName, "Stage separated", dropped.Sum(d => d.Properties.MassKg));
        return true;
    }

    /// <summary>Steps the requested warp up or down through <see cref="WarpSteps"/>.</summary>
    public void ChangeWarp(int direction)
    {
        RequestedWarp = direction > 0 ? WarpSteps.FirstOrDefault(w => w > RequestedWarp, WarpSteps[^1]) : WarpSteps.LastOrDefault(w => w < RequestedWarp, 1);
        Raise(FlightEventKind.WarpChanged, Active.VesselName, $"Warp {RequestedWarp:N0}x", RequestedWarp);
    }
}
