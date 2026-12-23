using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Vehicles;

namespace Game.Core.Flight;

// Flights of the sandbox, which may begin on any world.
public sealed partial class FlightSession
{
    /// <summary>What a start with this craft came to: the flight, where it stands and anything the player ought to hear about it.</summary>
    /// <param name="Spot">Null in orbit.</param>
    /// <param name="Held">The craft cannot stand on its own feet there, so it is held up until its engines take the weight.</param>
    public sealed record Begun(FlightSession Session, StartSpot? Spot, bool Held);

    /// <summary>Starts a flight anywhere. Nothing is drawn by lot: the same choice gives the same flight.</summary>
    /// <param name="events">Ids of the event sets that shall happen, their dates counted from the start.</param>
    public static Begun Begin(ContentDatabase content, WorldDefinition world, CraftLoadout design, FlightStart start, string craftName = "Pathfinder", IEnumerable<string>? events = null)
    {
        ArgumentNullException.ThrowIfNull(content); ArgumentNullException.ThrowIfNull(world); ArgumentNullException.ThrowIfNull(design); ArgumentNullException.ThrowIfNull(start);
        var (settled, spot) = StartPlan.Settle(content, world, world.Build(), start with { System = world.Id }); string[] sets = events?.ToArray() ?? [];
        var session = new FlightSession(content, world, design, craftName, settled, held: settled.Way == StartWay.Pad); bool falls = settled.Way == StartWay.Ground && !session.Stands;
        if (falls) session = new(content, world, design, craftName, settled, held: true);
        foreach (string set in sets) session.AddEvents(set);
        return new(session, spot, falls);
    }

    private static WorldDefinition WithPad(WorldDefinition world, FlightStart? start) => start?.FieldPad is { } pad ? world with { LaunchSites = [.. world.LaunchSites, pad] } : world;

    /// <summary>Highest the flight has been, in metres. From where it stood if the ground it began on is on another world, where a plain may lie kilometres up.</summary>
    public double Climb => Start is { OnTheGround: true, HasSpot: true } start ? History.Stats.MaxAltitude - Origin.SurfaceRadiusAt(Geography.Direction(start.Latitude!.Value, start.Longitude!.Value)) + Origin.Radius : History.Stats.MaxAltitude;
    /// <summary>Whether its heights and speeds may be compared with other flights: only if it began on the launch pad at home, with all of the work still to do.</summary>
    public bool CountsForRecords => Start is null or { Way: StartWay.Pad, FieldPad: null } && Origin == Home;

    /// <summary>Upright, whole and still.</summary>
    private bool Stands => Active is { Settled: true, Condition: HullCondition.Intact } && Telemetry.PitchDegrees > 78;

    private FlightSession(ContentDatabase content, WorldDefinition world, CraftLoadout design, string craftName, FlightStart start, bool held)
    {
        Content = content; World = WithPad(world, start); Start = start;
        System = StartPlan.Level(world, world.Build(), start).Build(); Clock = new(TickSeconds); Controller = new(Clock);
        Bodies = new(System, Clock, Controller, 0x14) { GivesUpHopelessWindows = true };
        var loadout = new CraftLoadout(design.Assembly.Blueprint); var body = System[start.Body]; Vec3d spot = start.HasSpot ? Geography.Direction(start.Latitude!.Value, start.Longitude!.Value) : default;
        if (start.Way != StartWay.Orbit || start.Hour != StartHour.Daylight) { long wait = (long)Math.Round(StartPlan.TimeFor(body, start.HasSpot ? spot : Vec3d.UnitX, start.Hour) / TickSeconds); if (wait > 0) Clock.Advance(wait); }
        double time = Clock.CurrentSeconds; var mass = loadout.Mass(); Vec3d axis = body.Rotation?.SpinAxis ?? Vec3d.UnitY; Vec3d[] feet = loadout.ContactPoints(true); OrbitalElements orbit; QuatD attitude;
        if (start.Way == StartWay.Orbit) { orbit = StartPlan.Orbit(body, start, time); attitude = UprightAttitude(OrbitalMechanics.ToStateVectors(orbit, time).Position, axis); }
        else
        {
            OrbitalState state; Vec3d up = body.Rotation?.ToParentRelative(spot, time) ?? spot; attitude = UprightAttitude(up, axis);
            if (start.Way == StartWay.Descent)
            {
                state = StartPlan.Descent(body, start, loadout, time); attitude = UprightAttitude(state.Position, axis); up = state.Position.Normalized();
                Vec3d wind = state.Velocity - (body.Rotation?.SurfaceVelocityAt(state.Position) ?? Vec3d.Zero); attitude = (QuatD.FromToRotation(up, -wind.Normalized()) * attitude).Normalized();
            }
            else
            {
                // Set down from a hand's breadth, slowly enough that nothing notices.
                double legs = mass.CenterOfMass.Y - feet.Min(p => p.Y); Vec3d at = up * (body.SurfaceRadiusAt(spot) + legs + .1); state = new(at, (body.Rotation?.SurfaceVelocityAt(at) ?? Vec3d.Zero) - up * .3);
            }
            orbit = OrbitalMechanics.FromStateVectors(state.Position, state.Velocity, body.GravitationalParameter, time);
        }
        bool standing = start.OnTheGround;
        Active = new(craftName, loadout, false)
        {
            Vessel = new(craftName, body, orbit, mass.MassKg, loadout.NominalExhaustVelocity) { DragArea = loadout.DragArea },
            Clamped = standing && held, Settled = standing && held, ReachedOrbit = start.Way == StartWay.Orbit, WasInAir = start.Way != StartWay.Orbit && body.Atmosphere is not null,
        };
        _crafts.Add(Active); Controller.Register(Vessel); Controller.SetMassProperties(Vessel, mass); Shape(Active, 0);
        Controller.SetAttitude(Vessel, attitude, Vec3d.Zero); Controller.SetGroundContactPoints(Vessel, feet);
        if (standing)
        {
            for (int i = 0; i < 2000 && Vessel.Mode != VesselMode.Landed; i++) Controller.Advance(1);
            if (Vessel.Mode != VesselMode.Landed) throw new InvalidOperationException("The craft failed to settle on the ground.");
            while (!Active.Settled) { Settle(Active, TickSeconds); Controller.Advance(1); }
        }
        if (start.Way == StartWay.Orbit) Controls.Frame = SpeedFrame.Orbit; else if (start.Way == StartWay.Descent) Controls.Sas = SasMode.Retrograde;
        StartTick = Clock.TickCount; Look(Active); ListenForWorldEvents(); Controller.Touchdown += OnTouchdown; UpdateTelemetry(true);
    }
}
