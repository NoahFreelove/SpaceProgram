using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Scripts;
using Game.Core.Vehicles;

namespace Game.Core.Flight;

/// <summary>
/// One running flight: the simulated world, the player's craft and everything
/// it has dropped. Headless and deterministic — the same commands on the same
/// ticks give the same result.
/// </summary>
/// <remarks>
/// Vessel mode changes, separation, mass and attitude still go through
/// <see cref="SimulationModeController"/>; this class owns game policy only.
/// Drive it with <see cref="Controls"/> and <see cref="Tick"/>; read
/// <see cref="Telemetry"/>; react to <see cref="EventRaised"/>.
/// <para>Files: this one steps time; Propulsion, Attitude, Air (aerodynamics, parachutes, heat, structure),
/// Power, Ground, Crafts (staging, breaking up, switching, clean-up), Telemetry and Saves hold one rule set each.</para>
/// </remarks>
public sealed partial class FlightSession
{
    public const double TickSeconds = .02;
    /// <summary>Highest warp at which thrust, steering and air are simulated.</summary>
    public const long PhysicsWarpLimit = 10;
    public static readonly IReadOnlyList<long> WarpSteps = [1, 2, 4, 10, 50, 100, 1000, 10000, 100000, 1000000];

    private readonly List<FlightCraft> _crafts = [];
    private QuatD? _hold;

    public ContentDatabase Content { get; }
    public WorldDefinition World { get; }
    public string? EventSetId { get; private init; }
    /// <summary>How this flight of the sandbox was asked to begin; null for a career and for flights from before there was a choice.</summary>
    public FlightStart? Start { get; private init; }
    public StarSystem System { get; }
    public SimClock Clock { get; }
    public SimulationModeController Controller { get; }
    public BodyStateController Bodies { get; }
    public IReadOnlyList<FlightCraft> Crafts => _crafts;
    public FlightCraft Active { get; private set; }
    public Vessel Vessel => Active.Vessel;
    public FlightControls Controls { get; } = new();
    public ManeuverPlan Plan { get; } = new();
    /// <summary>Log, extremes and failures of this flight.</summary>
    public FlightHistory History { get; private init; } = new();
    /// <summary>Name of the targeted body or vessel, or null.</summary>
    public string? Target { get => _target; set { if (_target != value) _port = _targetPort = null; _target = value; } }
    private string? _target;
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

    public Vessel VesselOf(FlightCraft craft) => craft.Vessel;

    public FlightSession(ContentDatabase content, WorldDefinition world, CraftLoadout design,
        LaunchKind launch = LaunchKind.Pad, string craftName = "Pathfinder", string? siteId = null, string? eventSet = null)
    {
        Content = content; World = world; EventSetId = eventSet;
        System = world.Build(); Clock = new(TickSeconds); Controller = new(Clock);
        Bodies = new(System, Clock, Controller, 0x14) { GivesUpHopelessWindows = true };
        var loadout = new CraftLoadout(design.Assembly.Blueprint);
        var site = world.Site(siteId); var body = System[site.Body];
        Vec3d direction = body.Rotation?.ToParentRelative(site.BodyFixedDirection, 0) ?? site.BodyFixedDirection;
        double ground = body.SurfaceRadiusAt(site.BodyFixedDirection);
        Vec3d start = direction * (ground + (launch == LaunchKind.Pad ? 1 : 1500));
        double orbitRadius = Math.Max(body.AtmosphereTopRadius, body.Radius) + Math.Max(30000, body.Radius * .05);
        OrbitalElements orbit = launch == LaunchKind.Orbit
            ? new(orbitRadius, 0, 0, 0, 0, Math.PI, 0, body.GravitationalParameter)
            : OrbitalMechanics.FromStateVectors(start, (body.Rotation?.SurfaceVelocityAt(start) ?? Vec3d.Zero) - direction, body.GravitationalParameter, 0);
        var mass = loadout.Mass();
        Active = new(craftName, loadout, false)
        {
            Vessel = new(craftName, body, orbit, mass.MassKg, loadout.NominalExhaustVelocity) { DragArea = loadout.DragArea },
            Clamped = launch == LaunchKind.Pad, Settled = launch == LaunchKind.Pad, ReachedOrbit = launch == LaunchKind.Orbit,
            WasInAir = launch != LaunchKind.Orbit && body.Atmosphere is not null,
        };
        _crafts.Add(Active); Controller.Register(Vessel);
        Controller.SetMassProperties(Vessel, mass); Shape(Active, 0);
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
        Look(Active); ListenForWorldEvents(); Controller.Touchdown += OnTouchdown; UpdateTelemetry(true);
    }

    /// <summary>Nose up, body +X east and +Z south, so "yaw right" tips a launching rocket east.</summary>
    internal static QuatD UprightAttitude(in Vec3d position, in Vec3d spinAxis)
    {
        Vec3d up = position.Normalized(), east = Vec3d.Cross(spinAxis, up);
        east = east.LengthSquared > 1e-12 ? east.Normalized() : Vec3d.UnitX;
        QuatD tilt = QuatD.FromToRotation(Vec3d.UnitY, up); Vec3d x = tilt.Rotate(Vec3d.UnitX);
        return (QuatD.FromAxisAngle(up, Math.Atan2(Vec3d.Dot(Vec3d.Cross(x, east), up), Vec3d.Dot(x, east))) * tilt).Normalized();
    }

    internal void Raise(FlightEventKind kind, string subject, string message, double magnitude = 0, string? data = null, Vec3d? position = null)
    {
        if (_placing) return; FlightCraft? about = null; foreach (var c in _crafts) if (c.VesselName == subject) { about = c; break; }
        double time = Clock.CurrentSeconds; var e = new FlightEvent(kind, time, subject, message, magnitude, about?.Vessel.ParentRelativeState(time).Position ?? position, data);
        History.On(e, MissionSeconds, Telemetry, about == Active, about?.Vessel.Mode == VesselMode.Landed, _packedChutes);
        _computer?.Hear(e, about is not null && about != Active); EventRaised?.Invoke(e);
    }
    private void Refuse(string why) { if (_isAsked) _refusal = char.ToLowerInvariant(why[0]) + why[1..]; else Raise(FlightEventKind.Message, Active.VesselName, why); }

    /// <summary>Advances the world by one fixed step (or <see cref="RequestedWarp"/> of them).</summary>
    public long Tick()
    {
        if (Paused) return 0;
        Computer.Begin(); string body = Vessel.Parent.Name; SteerWarp(); var motion = BeforeManeuverTick();
        AppliedWarp = Advance(); Aftermath(); Shelter(); Swelter(AppliedWarp); LetGoOfWrecks();
        if (Vessel.Parent.Name != body) Raise(FlightEventKind.BodyChanged, Active.VesselName, $"Entered the influence of {Vessel.Parent.Name}", data: Vessel.Parent.Name);
        ReportWorldEvents(); CleanUp(AppliedWarp); UpdateTelemetry(); History.Sample(Telemetry, DistanceHome()); AfterManeuverTick(motion); Milestones(); Computer.End();
        return AppliedWarp;
    }

    /// <summary>Metres from the active craft to the surface of the world the flight began on.</summary>
    private double DistanceHome() => Origin is var origin && Vessel.Parent == origin ? Telemetry.AltitudeDatum
        : (Vessel.AbsolutePosition(Clock.CurrentSeconds) - origin.AbsolutePosition(Clock.CurrentSeconds)).Length - origin.Radius;

    /// <summary>Whether the active craft obeys commands right now.</summary>
    private bool Operable => Active.HasControl && Active.Condition != HullCondition.Destroyed;

    /// <summary>One step of the game: <see cref="RequestedWarp"/> ticks, or fewer. Scripts have their turns in between.</summary>
    private long Advance()
    {
        long done = 0; if (Computer.IsIdle) return Advance(long.MaxValue, long.MaxValue, false);
        for (int stops = 1; ; stops++)
        {
            long advanced = Advance(done == 0 ? long.MaxValue : RequestedWarp - done, stops < FlightComputer.StopsPerStep ? Computer.Next(RequestedWarp) - Clock.TickCount : long.MaxValue, done > 0); done += advanced;
            // Only a coast that was cut short for a script goes on. Whoever lit an engine in the middle of it flies from the next step on.
            if (advanced == 0 || !_isCutShort || _met.Count > 0 || done >= RequestedWarp) return done;
        }
    }
    private bool _isCutShort;

    /// <param name="most">Ticks that may still go by in this step.</param>
    /// <param name="wake">Ticks until a script wants its turn.</param>
    /// <param name="goesOn">The first part of this step was a coast. What has to be flown closely waits for the next one.</param>
    private long Advance(long most, long wake, bool goesOn)
    {
        _isCutShort = false; RequestedWarp = Math.Clamp(RequestedWarp, 1, WarpSteps[^1]);
        if (!Operable) Controls.Throttle = 0;
        Controls.Throttle = double.IsFinite(Controls.Throttle) ? Math.Clamp(Controls.Throttle, 0, 1) : 0;
        bool thrusting = Active.Loadout.ThrustAt(Controls.Throttle, PressureAtm(Vessel)) > 0;
        bool steering = Vessel.Mode != VesselMode.Landed && RequestedWarp <= PhysicsWarpLimit && Operable && (HandsOn || Translating || NeedsPointing());
        bool close = thrusting || steering || (Vessel.Mode == VesselMode.Landed && !Active.Settled);
        if (BeforeContact() is var contact && RequestedWarp > contact) { RequestedWarp = WarpSteps.Last(w => w <= contact); if (WarpTarget is not null) _autoWarp = RequestedWarp; }
        long ahead = close ? long.MaxValue : Math.Min(LookAhead(RequestedWarp), Before(Appointment)), room = Room(RequestedWarp); close |= room < Notice / TickSeconds;
        if (!close && Vessel.Mode == VesselMode.Physics) close = RequestedWarp == 1 || !TryReturnToRails();
        if (close && goesOn) return 0;
        if (!close)
        {
            SetIgnited(false); Quiet(Active);
            // The warning itself is given when it is due; on the way there the clock only slows down.
            if (RequestedWarp > ahead) { RequestedWarp = WarpSteps.Last(w => w <= ahead); if (WarpTarget is not null) _autoWarp = RequestedWarp; }
            if (RequestedWarp > room) HoldWarp(WarpSteps.Last(w => w <= room), $"this close to {_beside}");
            foreach (var craft in _crafts) craft.Vessel.Unattended = craft != Active; // left in a ring of debris, it would hold every later voyage to 100x
            long free = Math.Min(most, ClearTheWay(RequestedWarp)), coasted = Controller.Advance(Math.Min(free, wake));
            Coast(coasted); _isCutShort = coasted == wake && wake < free; if (coasted >= wake) Computer.Turn(RequestedWarp);
            return coasted;
        }
        if (RequestedWarp > PhysicsWarpLimit) LimitWarp(thrusting);
        long advanced = 0;
        for (long i = 0, count = RequestedWarp; i < count; i++)
        {
            long step = Step(); advanced += step; Computer.Turn(1);
            if (step != 1 || _met.Count > 0 || (Vessel.Mode == VesselMode.Landed && Active.Settled && !Active.Ignited)) break;
        }
        return advanced;
    }

    private long _warpExplained = long.MinValue / 2;
    private void LimitWarp(bool thrusting)
    {
        string why = thrusting ? "while the engines are running" : Vessel.Mode == VesselMode.Landed ? "until the craft has stopped moving"
            : PressureAtm(Vessel) > 0 ? $"in {Vessel.Parent.Name}'s atmosphere"
            : Bodies.NBodyWindows.Count > 0 ? "while worlds pull each other about" : $"this close to {(Room(PhysicsWarpLimit) < Relief / TickSeconds ? _beside : Vessel.Parent.Name)}";
        HoldWarp(CoastLimit(thrusting), why);
    }
    private void HoldWarp(long limit, string why)
    {
        if (RequestedWarp <= limit) return;
        RequestedWarp = limit;
        if (Clock.TickCount - _warpExplained < 250 && Clock.TickCount >= _warpExplained) return;
        _warpExplained = Clock.TickCount;
        Raise(FlightEventKind.WarpLimited, Active.VesselName, $"Time warp is held at {limit}x {why}", limit);
    }
    /// <summary>An encounter between bodies integrates every craft for weeks, so a coasting one may go faster.</summary>
    private long CoastLimit(bool thrusting) => !thrusting && Vessel.Mode == VesselMode.Physics && PressureAtm(Vessel) <= 0 && Bodies.NBodyWindows.Count > 0
        ? SimulationModeController.MaxPhysicsWarpFactor : PhysicsWarpLimit;

    /// <summary>One fully simulated tick of the active craft.</summary>
    private long Step()
    {
        var craft = Active; var vessel = craft.Vessel; var loadout = craft.Loadout; double dt = Clock.FixedDeltaTime, pressure = PressureAtm(vessel);
        double throttle = Operable ? Controls.Throttle : 0;
        bool thrusting = loadout.ThrustAt(throttle, pressure) > 0; SetIgnited(thrusting);
        if (thrusting) Ignite(craft, throttle, dt, pressure); else Quiet(craft);

        if (vessel.Mode == VesselMode.Landed && !(thrusting && CanLiftOff(craft)))
        {
            // Too little thrust to rise: the ground (or the clamps) carries the difference while the fuel goes.
            if (vessel.Thrusters.Count > 0) Controller.SetThrusters(vessel, []);
            if (thrusting) Controller.SetMassProperties(vessel, loadout.Mass());
            long held = Controller.Advance(1);
            if (!craft.Settled) Settle(craft, dt);
            Systems(craft, dt, 0); Pump(dt); TickOthers(dt); Mingle(dt);
            return held;
        }
        if (vessel.Mode == VesselMode.Landed)
        {
            bool clamped = craft.Clamped; craft.Clamped = craft.Afloat = false;
            Controller.SwitchToPhysics(vessel);
            Raise(FlightEventKind.Liftoff, craft.VesselName, clamped ? "Clamps released. Liftoff" : "Liftoff", data: vessel.Parent.Name);
        }
        else if (vessel.Mode == VesselMode.Rails) Controller.SwitchToPhysics(vessel);

        LeaveWater(craft); Gather(); Shape(craft, dt);
        double wheelLoad = Steer(craft, dt);
        long step = Controller.Advance(1);
        Systems(craft, dt, wheelLoad);
        if (vessel.Mode == VesselMode.Physics) Endure(craft, dt);
        if (_crafts.Contains(craft)) Controller.SetMassProperties(vessel, craft.Loadout.Mass());
        Pump(dt); TickOthers(dt); Mingle(dt);
        return step;
    }

    /// <summary>Everything that keeps happening while nothing needs close attention.</summary>
    private void Coast(long ticks)
    {
        double dt = ticks * Clock.FixedDeltaTime;
        Systems(Active, dt, 0); Pump(dt); Cool(Active, dt); TickOthers(dt); Gather(); Mingle(dt);
    }

    private bool TryReturnToRails()
    {
        if (PressureAtm(Vessel) > 0) return false;
        try { Controller.SetAttitude(Vessel, Vessel.Orientation, Vec3d.Zero); Vessel.ControlTorque = Vec3d.Zero; Controller.SwitchToRails(Vessel); return true; }
        catch (InvalidOperationException) { return false; }
    }

    private void Milestones()
    {
        var craft = Active; if (craft.Condition == HullCondition.Destroyed) return;
        bool inAir = Telemetry.AirDensity > 0;
        if (inAir != craft.WasInAir && Vessel.Parent.Atmosphere is not null)
            Raise(inAir ? FlightEventKind.EnteredAtmosphere : FlightEventKind.LeftAtmosphere, craft.VesselName,
                inAir ? $"Entering {Vessel.Parent.Name}'s atmosphere" : $"Above {Vessel.Parent.Name}'s atmosphere", Telemetry.SurfaceSpeed, Vessel.Parent.Name);
        craft.WasInAir = inAir;
        if (craft.ReachedOrbit || Telemetry.Situation != FlightSituation.Orbiting) return;
        craft.ReachedOrbit = true;
        Raise(FlightEventKind.OrbitReached, craft.VesselName, $"In orbit around {Vessel.Parent.Name}", Telemetry.Orbit!.PeriapsisAltitude, Vessel.Parent.Name);
    }

    /// <summary>Steps the requested warp up or down through <see cref="WarpSteps"/>.</summary>
    public void ChangeWarp(int direction)
    {
        // A warp on its way somewhere is over with this, also when it has only begun and still stands at 1x.
        if (WarpTarget is { } to) { _computer?.StopWarp(to, byPilot: true); WarpTarget = null; }
        RequestedWarp = direction > 0 ? WarpSteps.FirstOrDefault(w => w > RequestedWarp, WarpSteps[^1]) : WarpSteps.LastOrDefault(w => w < RequestedWarp, 1);
        Raise(FlightEventKind.WarpChanged, Active.VesselName, $"Warp {RequestedWarp:N0}x", RequestedWarp);
    }
}
