using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;

namespace Game.Core.Flight;

/// <summary>Everything the pilot needs to fly the next planned burn.</summary>
/// <param name="Remaining">Undelivered velocity change, inertial axes, m/s.</param>
/// <param name="BurnSeconds">Full-throttle time for what remains, staging included and engines that are shut down started again; infinite without enough propellant.</param>
/// <param name="TimeToNode">Negative once the node has passed.</param>
/// <param name="TimeToIgnition">Counts to the moment that centres the burn on the node.</param>
public sealed record ManeuverReadout(PlannedManeuver Node, Vec3d Remaining, double TotalDeltaV, double BurnSeconds, double TimeToNode, double TimeToIgnition)
{
    public double RemainingDeltaV => Remaining.Length;
    public bool Started => (Node.Burn?.Remaining - Node.Burn?.Initial)?.Length > .5;
}

public sealed partial class FlightSession
{
    private IReadOnlyList<StageReadout>? _stages, _restarted;
    private long _autoWarp;

    /// <summary>Remaining stages, the active one first; the same plan and refresh rate as <see cref="FlightTelemetry.Stages"/>.</summary>
    public IReadOnlyList<StageReadout> Stages
    {
        get { if (_planTick == Stale) Replan(Telemetry.PressureAtm); return _stages ??= Active.Loadout.Describe(Telemetry.PressureAtm, _stagePlan); }
    }

    /// <summary>Whether the pilot has shut down every engine of this stage while there is still propellant for it.</summary>
    public bool EnginesOff => Stages is [{ Engines: { Count: > 0 } engines, FuelKg: > 1e-3 }, ..] && engines.All(e => Active.Loadout.Status[e.Index].Cutback >= 1);

    /// <summary>The stages as a burn still to come finds them. Whoever has shut the engines down starts them again for it;
    /// to go by the next stage instead would mean leaving full tanks behind.</summary>
    public IReadOnlyList<StageReadout> StagesForBurn => !EnginesOff ? Stages : _restarted ??= Active.Loadout.Describe(Telemetry.PressureAtm,
        Active.Loadout.PlanStages(Telemetry.PressureAtm, StandardGravity, restarted: true));
    /// <summary>What all of <see cref="StagesForBurn"/> have together, m/s.</summary>
    public double DeltaVForBurn => EnginesOff ? StagesForBurn.Sum(s => s.DeltaV) : Telemetry.TotalDeltaV;

    /// <summary>Whether the engines the next press would replace have burned out, so that pressing it costs nothing.</summary>
    public bool StageSpent => !EnginesOff && Stages.Count > 1 && Stages[0] is { DeltaV: <= 0, Engines.Count: > 0 }
        && (Stages.Skip(1).Any(s => s.DeltaV > 0) || Stages[1].Command == StageCommand.Release);

    /// <summary>Nothing is lit that could push, and something further up the stack could.</summary>
    public bool EnginesCold => Telemetry.MaxThrustNewtons <= 0 && Stages is [{ Engines.Count: 0 }, ..] && Stages.Skip(1).Any(s => s.DeltaV > 0);

    /// <summary>Guidance for the next node, or null without one.</summary>
    public ManeuverReadout? Maneuver
    {
        get
        {
            if (Plan.Next is not { } node) return null;
            Vec3d? remaining = node.Burn?.Remaining; if (remaining is null && Telemetry.Orbit is { } orbit) try { remaining = Plan.NextBurnVector(orbit.Elements, Clock); } catch (ArgumentException) { }
            if (remaining is not { } left) return null;
            double burn = StageAnalysis.BurnSeconds(StagesForBurn, left.Length), until = Clock.ToSeconds(new(node.Tick)) - Clock.CurrentSeconds, half = StageAnalysis.BurnSeconds(StagesForBurn, left.Length / 2);
            return new(node, left, node.DeltaVPnr.Length, burn, until, until - (double.IsFinite(half) ? half : 0));
        }
    }

    /// <summary>What there is for one burn of the plan once those before it are done, and how long it takes then.</summary>
    public (double AvailableDeltaV, double Seconds) PlannedBurn(int index)
    {
        double before = Plan.Nodes.Take(index).Sum(n => n.Burn?.Remaining.Length ?? n.DeltaVPnr.Length), until = StageAnalysis.BurnSeconds(StagesForBurn, before + Plan.Nodes[index].DeltaVPnr.Length);
        return (Math.Max(0, DeltaVForBurn - before), double.IsFinite(until) ? until - StageAnalysis.BurnSeconds(StagesForBurn, before) : until);
    }

    // ---- burn accounting ------------------------------------------------

    private readonly record struct Motion(string Body, OrbitalState State, double Time);
    private Motion? BeforeManeuverTick() => Plan.Next is null || Vessel.Mode == VesselMode.Landed ? null
        : new(Vessel.Parent.Name, Vessel.ParentRelativeState(Clock.CurrentSeconds), Clock.CurrentSeconds);

    /// <summary>Works like an accelerometer: whatever velocity gravity does not explain was delivered,
    /// whether by engines, thrusters or drag, and comes off the planned burn.</summary>
    private void AfterManeuverTick(Motion? before)
    {
        if (WarpTarget <= Clock.TickCount) EndWarp();
        if (Plan.Next is null || Vessel.Mode == VesselMode.Landed) return;
        // A tick that ends on rails was a coast from its first moment, and may have been hours long.
        if (before is { } b && b.Body == Vessel.Parent.Name && Vessel.Mode != VesselMode.Rails && Clock.CurrentSeconds > b.Time)
        {
            var now = Vessel.ParentRelativeState(Clock.CurrentSeconds); double mu = Vessel.Parent.GravitationalParameter, dt = Clock.CurrentSeconds - b.Time;
            Vec3d Gravity(Vec3d r) { double d = r.Length; return r * (-mu / (d * d * d)); }
            Vec3d gained = now.Velocity - b.State.Velocity - (Gravity(b.State.Position) + Gravity(now.Position)) * (dt / 2);
            if (gained.Length < 50 * Math.Max(1, dt) && Plan.Deliver(gained, Telemetry.ThrustNewtons > 0 || Vessel.CommandedThrustNewtons > 0))
            {
                // Maneuver hold flies the whole burn, including its end.
                if (Controls.Sas == SasMode.Maneuver) { Controls.Throttle = 0; Controls.Sas = SasMode.Hold; }
                Raise(FlightEventKind.ManeuverComplete, Active.VesselName, "Burn complete");
            }
        }
        if (Plan.Next is { Burn: null } && Telemetry.Orbit is not null)
            try
            {
                var state = Vessel.ParentRelativeState(Clock.CurrentSeconds);
                Plan.Fix(Vessel.Parent, Vessel.Mode == VesselMode.Rails ? Vessel.Orbit : OrbitalMechanics.FromStateVectors(state.Position, state.Velocity, Vessel.Parent.GravitationalParameter, Clock.CurrentSeconds), Clock);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { } // retried next tick
    }

    // ---- warp -----------------------------------------------------------

    /// <summary>Tick that automatic warp is heading for, or null.</summary>
    public long? WarpTarget { get; private set; }

    /// <summary>Seconds left when <see cref="WarpToBurn"/> stops: a heavy craft takes most of them to turn round.</summary>
    public const double BeforeBurn = 45;
    /// <summary>Whether the next burn is far enough off to be worth hurrying towards.</summary>
    public bool CanWarpToBurn => Maneuver is { } m && m.TimeToIgnition > BeforeBurn + 5;
    /// <summary>Points the craft along the next burn and warps to shortly before its engine has to light.</summary>
    public bool WarpToBurn()
    {
        if (!CanWarpToBurn || !WarpTo(Clock.CurrentSeconds + Maneuver!.TimeToIgnition - BeforeBurn)) return false;
        Controls.Sas = SasMode.Maneuver; return true;
    }

    /// <summary>Warps to a moment and stops there. Any warp command from the pilot cancels it.</summary>
    public bool WarpTo(double timeSeconds)
    {
        long tick = TickOf(timeSeconds);
        if (tick <= Clock.TickCount) return false;
        if (Controls.Throttle > 0 && Active.Engines.Count > 0) { Refuse("Cut the engines before warping"); return false; }
        WarpTarget = tick; RequestedWarp = _autoWarp = 1; Paused = false; return true;
    }
    /// <summary>The first tick that is not before a moment of the clock.</summary>
    internal long TickOf(double timeSeconds) => (long)Math.Ceiling((timeSeconds - Clock.EpochSeconds) / Clock.FixedDeltaTime - 1e-6);
    /// <summary>The player wants no more of it. A script that wanted it has to live with that.</summary>
    public void CancelWarp() => EndWarp(byPilot: true);
    private void EndWarp(bool byPilot = false) { if (WarpTarget is { } to && to > Clock.TickCount) _computer?.StopWarp(to, byPilot); WarpTarget = null; RequestedWarp = 1; }

    /// <summary>A moment nobody should warp past without having been asked, clock seconds. Warp eases down on the way there, stops, and the
    /// appointment has been kept: warping on from there is up to the pilot. Not saved; whoever makes it makes it again.</summary>
    public double? Appointment { get; set; }
    /// <summary>Ticks that may go by before an appointment. Keeps it when it is due.</summary>
    private long Before(double? appointment)
    {
        if (appointment is not { } at) return long.MaxValue; double left = (at - Clock.CurrentSeconds) / TickSeconds;
        if (left >= 1) return left < long.MaxValue / 2 ? (long)left : long.MaxValue;
        Appointment = null; EndWarp(); return long.MaxValue;
    }

    private void SteerWarp()
    {
        if (WarpTarget is not { } target) return;
        if (RequestedWarp != _autoWarp) { WarpTarget = null; return; }
        long left = target - Clock.TickCount;
        // Ease out: a twentieth of the remaining time per tick reaches any target in seconds without overshooting.
        RequestedWarp = _autoWarp = Math.Min(Math.Max(1, left), WarpSteps.Last(w => w <= Math.Max(1, left / 20)));
    }

    /// <summary>Highest warp the current situation allows and, when that is below maximum, why.</summary>
    public (long Limit, string? Reason) WarpLimit
    {
        get
        {
            if (Bodies.NBodyWindows.Count > 0) return (CoastLimit(Active.Engines.Count > 0), "worlds are pulling each other about");
            if (Vessel.Mode == VesselMode.Landed) return Controls.Throttle > 0 && CanLiftOff() ? (PhysicsWarpLimit, "engines running") : (WarpSteps[^1], null);
            if (Active.Engines.Count > 0) return (PhysicsWarpLimit, "engines running");
            double radius = Vessel.ParentRelativeState(Clock.CurrentSeconds).Position.Length;
            if (radius < Vessel.Parent.AtmosphereTopRadius) return (PhysicsWarpLimit, "inside the atmosphere");
            if (radius < Vessel.Parent.PhysicsEntryRadius && !Controller.CoastsClear(Vessel)) return (PhysicsWarpLimit, "too close to the surface");
            if (HandsOn) return (PhysicsWarpLimit, "turning");
            if (Controller.Vessels.Any(v => v != Vessel && v.Mode == VesselMode.Physics)) return (SimulationModeController.MaxPhysicsWarpFactor, "debris in the air");
            return Controller.ClampWarp(WarpSteps[^1]) <= SimulationModeController.MaxDebrisWarpFactor ? (SimulationModeController.MaxDebrisWarpFactor, "crossing a ring of debris") : (WarpSteps[^1], null);
        }
    }
}
