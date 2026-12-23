using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;

namespace Game.Core.Flight;

// Pointing the craft: what the pilot or stability system asks for, and which hardware provides it.
public sealed partial class FlightSession
{
    /// <summary>Largest gimbal deflection of a main engine, radians.</summary>
    private const double Gimbal = .06;

    private bool Translating => Controls.Rcs && Controls.Translate.LengthSquared > 1e-6 && Active.Loadout.RcsParts.Length > 0 && Active.Loadout.MonopropellantKg > 0;

    /// <summary>Inertial direction the current SAS mode wants the nose to face, or null for hold/off.</summary>
    private Vec3d? SasDirection()
    {
        if (Controls.Sas is SasMode.Off or SasMode.Hold) return null;
        var state = Vessel.ParentRelativeState(Clock.CurrentSeconds);
        Vec3d velocity = Controls.Frame switch
        {
            SpeedFrame.Surface => state.Velocity - Vec3d.Cross(Vessel.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero, state.Position),
            SpeedFrame.Target when TargetState() is { } t => state.Velocity - t.Velocity,
            _ => state.Velocity,
        };
        Vec3d normal = Vec3d.Cross(state.Position, state.Velocity), radial = state.Position.Normalized();
        // Below a crawl the direction of travel is noise; hold instead of chasing it.
        Vec3d? Unit(Vec3d v, double least = 1e-6) => v.LengthSquared > least ? v.Normalized() : null;
        return Controls.Sas switch
        {
            SasMode.Prograde => Unit(velocity, .01), SasMode.Retrograde => Unit(-velocity, .01),
            SasMode.Normal => Unit(normal), SasMode.AntiNormal => Unit(-normal),
            SasMode.RadialOut => radial, SasMode.RadialIn => -radial, SasMode.Course => Course(radial),
            SasMode.Maneuver => Telemetry.Orbit is { } o && Plan.NextBurnVector(o.Elements, Clock) is { } burn ? Unit(burn) : null,
            SasMode.Target => TargetState() is { } a ? Unit(a.Position - state.Position) : null,
            SasMode.AntiTarget => TargetState() is { } b ? Unit(state.Position - b.Position) : null,
            _ => null,
        };
    }

    /// <summary>Where the ordered course lies as seen from here.</summary>
    private Vec3d Course(in Vec3d up)
    {
        Vec3d east = Vec3d.Cross(Vessel.Parent.Rotation?.SpinAxis ?? Vec3d.UnitY, up); east = east.LengthSquared > 1e-12 ? east.Normalized() : Vec3d.UnitX;
        double pitch = Controls.CoursePitch * Math.PI / 180, heading = Controls.CourseHeading * Math.PI / 180;
        return (up * Math.Sin(pitch) + (Vec3d.Cross(up, east) * Math.Cos(heading) + east * Math.Sin(heading)) * Math.Cos(pitch)).Normalized();
    }

    /// <summary>The target's position and velocity relative to the craft's parent body, or null without a valid target.</summary>
    private OrbitalState? TargetState()
    {
        if (Target is null || Target == Active.VesselName) return null;
        double time = Clock.CurrentSeconds; OrbitalState? target = null;
        foreach (var c in _crafts) if (c.VesselName == Target)
            {
                var own = c.Vessel.ParentRelativeState(time); if (c.Vessel.Parent == Vessel.Parent) return own;
                var parent = c.Vessel.Parent.AbsoluteState(time); target = new(parent.Position + own.Position, parent.Velocity + own.Velocity);
            }
        if (target is null) foreach (var b in System.Bodies) if (b.Name == Target) { target = b.AbsoluteState(time); break; }
        if (target is not { } t) return null;
        var home = Vessel.Parent.AbsoluteState(time);
        return new(t.Position - home.Position, t.Velocity - home.Velocity);
    }

    private bool NeedsPointing()
    {
        if (Vessel.Inertia is null || Controls.Sas == SasMode.Off) return false;
        var attitude = Vessel.ParentRelativeAttitude(Clock.CurrentSeconds);
        if (attitude.AngularVelocityBody.Length > 1e-5) return true;
        if (Controls.Sas == SasMode.Dock && DockingAttitude() is { } square) return AttitudeControl.AttitudeError(attitude.Orientation, square).Length > .004;
        return SasDirection() is { } d && AttitudeControl.NoseError(attitude.Orientation, d).Length > .004;
    }

    /// <summary>Commands every actuator for one tick; returns the watts the wheels are drawing.</summary>
    private double Steer(FlightCraft craft, double dt)
    {
        var vessel = craft.Vessel; var loadout = craft.Loadout; craft.Jets = [];
        if (vessel.Inertia is not { } inertia || !Operable) { vessel.ControlTorque = Vec3d.Zero; Mount(craft, Vec3d.Zero, 1); return 0; }
        var attitude = vessel.ParentRelativeAttitude(Clock.CurrentSeconds); Vec3d com = vessel.CenterOfMass;

        double wheel = 0, wheelWatts = 0;
        if (loadout.ChargeJoules > 0) foreach (int i in loadout.WheelParts) if (!loadout.Status[i].Broken) { var w = loadout.Parts[i].Definition.Wheel!; wheel += w.TorqueNewtonMeters; wheelWatts += w.Watts; }
        double gimbal = 0; Vec3d offAxis = Vec3d.Zero;
        foreach (var e in craft.Engines)
        {
            if (!e.Part.Definition.IsSolid) gimbal += e.ThrustNewtons * Math.Abs(com.Y - e.Position.Y) * Gimbal;
            offAxis += Vec3d.Cross(e.Position - com, e.Direction * e.ThrustNewtons);
        }
        var aero = loadout.Aero; double fins = _dynamicPressure * aero.ControlArea * Math.Abs(aero.ControlHeight - com.Y), finsRoll = _dynamicPressure * aero.ControlRollMoment;
        Vec3d free = new(wheel + gimbal + fins, wheel + gimbal * .1 + finsRoll, wheel + gimbal + fins), jets = Vec3d.Zero; double nozzle = 0, exhaust = 0;
        double monopropellant = loadout.MonopropellantKg;
        if (Controls.Rcs && monopropellant > 0)
            foreach (int i in loadout.RcsParts)
            {
                if (loadout.Status[i].Broken) continue;
                var r = loadout.Parts[i].Definition.Rcs!; Vec3d p = loadout.Parts[i].Pose.Position - com; double f = r.ThrustNewtons; nozzle += f; exhaust += f / r.ExhaustVelocity;
                jets += new Vec3d(Math.Sqrt(p.Y * p.Y + p.Z * p.Z), Math.Sqrt(p.X * p.X + p.Z * p.Z), Math.Sqrt(p.X * p.X + p.Y * p.Y)) * f;
            }
        Vec3d authority = free + jets, torque = Command(craft, attitude, inertia, authority, offAxis + _airTorque, dt);
        vessel.ControlTorque = torque;

        // Wheels, gimbal and fins work first; the jets make up what is missing.
        double Share(double wanted, double without, double with) => with <= 0 ? 0 : Math.Clamp((Math.Abs(wanted) - without) / with, 0, 1);
        var spin = new Vec3d(Share(torque.X, free.X, jets.X), Share(torque.Y, free.Y, jets.Y), Share(torque.Z, free.Z, jets.Z));
        Vec3d push = Vec3d.Zero;
        if (Translating && nozzle > 0) { var t = Controls.Translate; push = new Vec3d(Math.Clamp(t.X, -1, 1), Math.Clamp(t.Y, -1, 1), Math.Clamp(t.Z, -1, 1)) * nozzle; }
        double effort = spin.X + spin.Y + spin.Z, velocity = exhaust > 0 ? nozzle / exhaust : 1;
        if (effort > 0 || push.LengthSquared > 0)
        {
            double needed = (effort * nozzle + push.Length) / velocity * dt, scale = needed > monopropellant ? monopropellant / needed : 1;
            loadout.DrainMonopropellant(needed * scale); push *= scale; if (scale < 1) vessel.ControlTorque = Vec3d.Zero;
            ShowJets(craft, com, push / nozzle, new(Math.Sign(torque.X) * spin.X, Math.Sign(torque.Y) * spin.Y, Math.Sign(torque.Z) * spin.Z));
            if (loadout.MonopropellantKg <= 0) Raise(FlightEventKind.PropellantLow, craft.VesselName, "Out of monopropellant", data: "monopropellant");
        }
        Mount(craft, push, velocity);
        double load = wheel <= 0 ? 0 : Math.Min(1, (Math.Abs(torque.X) + Math.Abs(torque.Y) + Math.Abs(torque.Z)) / Math.Max(1, free.X + free.Y + free.Z) * 3);
        return wheelWatts * load;
    }

    private static void ShowJets(FlightCraft craft, in Vec3d com, in Vec3d push, in Vec3d spin)
    {
        var parts = craft.Loadout.RcsParts; var list = new List<RcsReadout>(parts.Length);
        foreach (int i in parts)
        {
            var part = craft.Loadout.Parts[i]; if (craft.Loadout.Status[i].Broken) continue;
            Vec3d arm = part.Pose.Position - com, along = push + Vec3d.Cross(spin, arm.LengthSquared > 1e-9 ? arm.Normalized() : Vec3d.Zero);
            double strength = along.Length; if (strength > .02) list.Add(new(part, part.Pose.Position, along / strength, Math.Min(1, strength)));
        }
        craft.Jets = list;
    }

    private Vec3d Command(FlightCraft craft, in AttitudeState attitude, in InertiaTensor inertia, in Vec3d authority, in Vec3d disturbance, double dt)
    {
        var held = Hands; var stick = new Vec3d(Math.Clamp(held.X, -1, 1), Math.Clamp(held.Y, -1, 1), Math.Clamp(held.Z, -1, 1));
        bool hands = held != Vec3d.Zero && double.IsFinite(stick.X + stick.Y + stick.Z);
        // Caught ports square the craft up by themselves; wheels that held on to the old attitude would only fight them.
        // And one that has come down on another craft lies as its weight wants it, or it would balance on an edge for ever.
        if (!hands && (IsHeld(craft) || LiesOnSomething(craft))) { _hold = null; return Vec3d.Zero; }
        if (Controls.Sas == SasMode.Off)
        {
            _hold = null; if (!hands) return Vec3d.Zero;
            var spin = attitude.AngularVelocityBody;
            double Grip(double s, double rate) => s * Math.Clamp(1 - rate * Math.Sign(s) / SaturationRate, 0, 1);
            return Scale(new(Grip(stick.X, spin.X), Grip(stick.Y, spin.Y), Grip(stick.Z, spin.Z)), authority);
        }
        Vec3d error;
        if (hands)
        {
            _hold = null; Vec3d wanted = Scale(stick, authority);
            // The stick drives its own axes; SAS keeps the other ones still and stops a light craft from spinning up without limit.
            Vec3d damped = AttitudeControl.Torque(Vec3d.Zero, attitude.AngularVelocityBody, inertia, authority, dt);
            double Pick(double s, double manual, double rest, double rate) => s == 0 ? rest : rate * s > MaxStickRate * Math.Abs(s) ? 0 : manual;
            var w = attitude.AngularVelocityBody;
            return new(Pick(stick.X, wanted.X, damped.X, w.X), Pick(stick.Y, wanted.Y, damped.Y, w.Y), Pick(stick.Z, wanted.Z, damped.Z, w.Z));
        }
        if (Controls.Sas == SasMode.Dock && DockingAttitude() is { } square) { _hold = null; error = AttitudeControl.AttitudeError(attitude.Orientation, square); }
        else if (SasDirection() is { } direction) { _hold = null; error = AttitudeControl.NoseError(attitude.Orientation, direction); }
        else
        {
            // Brake first, then latch: holding the attitude at key release would swing back.
            if (_hold is null && attitude.AngularVelocityBody.Length < .01) _hold = attitude.Orientation;
            error = _hold is { } hold ? AttitudeControl.AttitudeError(attitude.Orientation, hold) : Vec3d.Zero;
        }
        Vec3d t = AttitudeControl.Torque(error, attitude.AngularVelocityBody, inertia, authority, dt) - disturbance;
        return new(Math.Clamp(t.X, -authority.X, authority.X), Math.Clamp(t.Y, -authority.Y, authority.Y), Math.Clamp(t.Z, -authority.Z, authority.Z));
    }
    /// <summary>Fastest turn the stick alone will build up with SAS on, rad/s.</summary>
    private const double MaxStickRate = 1.2;
    /// <summary>Spin at which wheels are saturated and nozzles can no longer follow, rad/s: about one turn a second.
    /// Without it a held key feeds in energy for ever, and past 2.2 radians a tick the integrator blows up.</summary>
    private const double SaturationRate = 6;
    private static Vec3d Scale(in Vec3d a, in Vec3d b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);
}
