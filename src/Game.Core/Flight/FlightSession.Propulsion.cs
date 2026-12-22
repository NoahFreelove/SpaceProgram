using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;

namespace Game.Core.Flight;

// Main engines: arming comes from staging, thrust and fuel from the loadout.
public sealed partial class FlightSession
{
    private readonly List<Thruster> _thrusters = [];

    private double PressureAtm(Vessel vessel) => vessel.Parent.Atmosphere is { } a
        ? Math.Max(0, a.DensityAt(vessel.ParentRelativeState(Clock.CurrentSeconds).Position.Length - vessel.Parent.Radius) / 1.225) : 0;

    private void SetIgnited(bool burning)
    {
        var craft = Active; if (burning == craft.Ignited) return;
        craft.Ignited = burning;
        if (burning) { Raise(FlightEventKind.Ignition, craft.VesselName, "Ignition"); return; }
        if (Controls.Throttle > 0 && craft.Loadout.ActiveFuelKg <= 1e-9 && craft.Loadout.ActiveFuelCapacityKg > 0)
            Raise(FlightEventKind.Flameout, craft.VesselName, craft.Loadout.HasNextStage ? "Stage empty" : "Out of fuel");
        Raise(FlightEventKind.Shutdown, craft.VesselName, "Engine cutoff");
    }

    /// <summary>Debits one tick of fuel and publishes what each engine is doing.</summary>
    private void Ignite(FlightCraft craft, double throttle, double dt, double pressure)
    {
        var loadout = craft.Loadout; loadout.Burn(throttle, dt, pressure);
        int lit = 0; foreach (ref readonly var o in loadout.Outputs.AsSpan()) if (o.Throttle > 0) lit++;
        var readouts = new EngineReadout[lit]; lit = 0;
        for (int e = 0; e < loadout.Outputs.Length; e++)
        {
            ref readonly var o = ref loadout.Outputs[e];
            if (o.Throttle > 0) readouts[lit++] = new(loadout.Parts[loadout.Assembly.EngineSlots[e].Part], o.Position, o.Direction, o.Throttle, o.Throttle * o.MaxThrustNewtons);
        }
        craft.Engines = readouts;
    }

    /// <summary>Hands this tick's engine and thruster forces to the integrator.</summary>
    private void Mount(FlightCraft craft, in Vec3d translation, double translationVelocity)
    {
        var vessel = craft.Vessel; _thrusters.Clear();
        if (craft.Engines.Count > 0) foreach (ref readonly var o in craft.Loadout.Outputs.AsSpan()) if (o.Throttle > 0) _thrusters.Add(new(o.Position, o.Direction, o.MaxThrustNewtons, o.ExhaustVelocity, o.Throttle));
        double push = translation.Length;
        if (push > 0) _thrusters.Add(new(vessel.CenterOfMass, translation / push, push, translationVelocity, 1));
        if (_thrusters.Count > 0 || vessel.Thrusters.Count > 0) Controller.SetThrusters(vessel, _thrusters);
    }

    private static void Quiet(FlightCraft craft)
    {
        var vessel = craft.Vessel; vessel.ControlTorque = Vec3d.Zero;
        for (int i = 0; i < vessel.Thrusters.Count; i++) vessel.SetThrottle(i, 0);
        if (craft.Engines.Count > 0) craft.Engines = [];
        if (craft.Jets.Count > 0) craft.Jets = [];
        craft.Loadout.SetThrottle(0);
    }

    /// <summary>Whether the engines, as they are pointing, beat the craft's weight.</summary>
    private bool CanLiftOff() => CanLiftOff(Active);
    private bool CanLiftOff(FlightCraft craft)
    {
        var vessel = craft.Vessel; double time = Clock.CurrentSeconds; var position = vessel.ParentRelativeState(time).Position;
        Vec3d thrust = Vec3d.Zero; foreach (var e in craft.Engines) thrust += e.Direction * e.ThrustNewtons;
        double lift = Vec3d.Dot(vessel.ParentRelativeAttitude(time).Orientation.Rotate(thrust), position.Normalized());
        return lift > craft.Loadout.MassKg * vessel.Parent.GravitationalParameter / position.LengthSquared;
    }
}
