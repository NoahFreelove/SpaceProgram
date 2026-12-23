using System;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>The parts of a flight, as somebody at the controls would name them. What the instruments show goes by this.</summary>
public enum FlightPhase { Pad, Ascent, Coast, Orbit, Burn, Descent, Landing, Docking, Landed }

/// <summary>Follows a flight from one part to the next. A new part has to hold for a moment before it counts, so that nothing flickers while an
/// engine is cut, a stage drops or a craft skims the top of the air.</summary>
public sealed class FlightPhases
{
    /// <summary>Seconds of real time a change has to last. An engine that stops may only be changing stages.</summary>
    private const double Settle = .7, AfterBurn = 2.5;
    /// <summary>Close to a port, m. The docking instrument takes over there.</summary>
    public const double DockingRange = 300;
    private FlightPhase? _current; private FlightPhase _next; private double _held;

    public FlightPhase Current => _current ?? FlightPhase.Pad;
    public void Reset() => _current = null;

    public void Update(FlightSession flight, double seconds)
    {
        if (_current is not { } now) { _current = _next = At(flight); return; } if (flight.Telemetry.Condition == HullCondition.Destroyed) return;
        var found = At(flight); if (found != _next) { _next = found; _held = 0; } if (found == now) return;
        // Leaving the pad cannot be mistaken for anything else.
        _held += seconds; if (_held >= (now == FlightPhase.Pad ? 0 : now == FlightPhase.Burn ? AfterBurn : Settle)) _current = found;
    }

    /// <summary>The part of the flight that this instant belongs to, taken by itself.</summary>
    public static FlightPhase At(FlightSession flight)
    {
        var t = flight.Telemetry; if (t.Mode == VesselMode.Landed) return t.Situation == FlightSituation.Prelaunch ? FlightPhase.Pad : FlightPhase.Landed;
        if (t.Docking is { } port && Math.Abs(port.Ahead) < DockingRange && port.Offset < DockingRange) return FlightPhase.Docking;
        if (flight.TargetInfo is { Vessel: not null, Distance: < DockingRange } && flight.TargetCraft is { IsDebris: false }) return FlightPhase.Docking;
        var body = flight.Vessel.Parent; double air = body.AtmosphereTopRadius - body.Radius; bool inside = body.Atmosphere is not null && t.AltitudeDatum < air, bound = t.Situation is FlightSituation.Orbiting or FlightSituation.Escaping, pushing = t.ThrustNewtons > 0;
        // The last minutes over ground without air, and the last kilometres of a fall through it.
        if (flight.Landing is { SecondsToGround: < 120 } && t.VerticalSpeed < -2 && (!inside || t.AltitudeTerrain < 4000)) return FlightPhase.Landing;
        if (inside) return t.VerticalSpeed < -15 ? FlightPhase.Descent : FlightPhase.Ascent;
        if (bound) return pushing ? FlightPhase.Burn : FlightPhase.Orbit;
        // Up from a world without air it is still a climb until there is some height under it.
        if (body.Atmosphere is null && pushing && t.VerticalSpeed > 0 && t.AltitudeTerrain < body.Radius * .02) return FlightPhase.Ascent;
        if (pushing) return FlightPhase.Burn; return body.Atmosphere is not null && t.VerticalSpeed < 0 && t.AltitudeDatum < air * 1.3 ? FlightPhase.Descent : FlightPhase.Coast;
    }
}
