using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;

namespace Game.Core.Flight;

// Coming to rest on something that is not the ground: a spent stage, a wreck, another craft. It counts as a landing.
public sealed partial class FlightSession
{
    /// <summary>Slow, m/s and rad/s. Where things fall slowly a craft that tips over is slow as well, so to lie still it may only be as fast as
    /// the pull of the ground makes it in these many seconds (radians for each m/s² in the second).</summary>
    private const double SlowSpeed = .05, SlowSpin = .02, StillFall = .1, StillTurn = .04;
    /// <summary>Ticks of lying still that make it rest, and that many when its weight seems to hang over an edge.</summary>
    private const int StillTicks = 100, HangingTicks = 500;
    /// <summary>Ticks without a touch after which the next one is a new landing, and the gap that still counts as touching, metres.</summary>
    private const int TouchMemory = 250; private const double TouchGap = .02;

    /// <summary>A craft in free flight touched one that stands on the ground.</summary>
    /// <param name="speed">m/s.</param>
    private void Knock(FlightCraft craft, double speed)
    {
        long now = Clock.TickCount;
        craft.Touch = craft.Touch is { } t && now - t.Last <= TouchMemory ? (now - t.Last > 5 ? new(now, now, now, 0) : t with { Last = now }) with { Speed = Math.Max(t.Speed, speed) } : new(now, now, now, speed);
    }

    /// <summary>Whether a craft in free flight, its engines off, leans on one that stands on the ground.</summary>
    private bool LiesOnSomething(FlightCraft craft) => craft.Touch is { } touch && Clock.TickCount - touch.Last <= 5 && craft.Vessel.Thrusters.Count == 0;

    /// <summary>Lets craft that have come to rest on others count as landed.</summary>
    private void ComeToRest()
    {
        long now = Clock.TickCount;
        for (int n = _crafts.Count - 1; n >= 0; n--)
        {
            var craft = _crafts[n]; var vessel = craft.Vessel; if (craft.Touch is not { } touch) continue;
            if (vessel.Mode != VesselMode.Physics || now - touch.Last > TouchMemory) { craft.Touch = null; continue; }
            if (touch.Last < now) continue;
            var at = vessel.ParentRelativeState(Clock.CurrentSeconds); Vec3d turning = vessel.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero;
            double pull = vessel.Parent.GravitationalParameter / at.Position.LengthSquared;
            double speed = (at.Velocity - Vec3d.Cross(turning, at.Position)).Length, spin = (vessel.Orientation.Rotate(vessel.AngularVelocityBody) - turning).Length;
            if (speed > SlowSpeed || spin > SlowSpin) craft.Touch = touch = touch with { Slow = now, Still = now };
            else if (speed > StillFall * pull || spin > StillTurn * pull) craft.Touch = touch = touch with { Still = now };
            // One that creeps along for a minute is declared at rest, as it is on the ground.
            bool enough = now - touch.Slow >= SettleLimit; if (!enough && now - touch.Still < StillTicks || vessel.Thrusters.Count > 0 && CanLiftOff(craft)) continue;
            var below = Below(craft, at.Position.Normalized(), out bool hangs);
            if (below.Count == 0 || below.Any(b => !b.Settled) || hangs && !enough && now - touch.Still < HangingTicks) continue;
            Controller.SettleOn(vessel, [.. below.Select(b => b.Vessel)], touch.Speed);
            if (craft == Active) { Controls.Throttle = 0; RequestedWarp = 1; }
            Quiet(craft); Furl(craft); craft.Touch = null; craft.Topple = Vec3d.Zero; craft.Clamped = false; craft.Settled = true; craft.SettleTicks = 0; craft.Afloat = below.Any(b => b.Afloat);
            Raise(craft.Afloat ? FlightEventKind.Splashdown : FlightEventKind.Touchdown, craft.VesselName, $"At rest on {below[0].VesselName}", touch.Speed, vessel.Parent.Name);
        }
    }

    /// <summary>The craft standing on the ground that this one touches.</summary>
    /// <param name="hangs">Its centre of mass is beside everything that carries it.</param>
    private List<FlightCraft> Below(FlightCraft craft, in Vec3d up, out bool hangs)
    {
        var below = new List<FlightCraft>(); var offsets = new List<Vec3d>(); double time = Clock.CurrentSeconds; Vec3d here = craft.Vessel.ParentRelativeState(time).Position;
        foreach (var other in _crafts)
        {
            if (other == craft || other.Vessel.Mode != VesselMode.Landed || other.Vessel.Parent != craft.Vessel.Parent) continue;
            Vec3d there = other.Vessel.ParentRelativeState(time).Position; if ((there - here).Length > ReachOf(craft) + ReachOf(other) + TouchGap) continue;
            var (one, two) = Place(craft, other, Vec3d.Zero); _contacts.Clear(); HullShape.Meet(one, two, TouchGap, _contacts); if (_contacts.Count == 0) continue;
            below.Add(other); foreach (var c in _contacts) if (Vec3d.Dot(c.Normal, up) > .1) offsets.Add(c.Point + there - here);
        }
        hangs = offsets.Count == 0 || Overhang([.. offsets], [.. Enumerable.Range(0, offsets.Count)], up) is not null; return below;
    }

    /// <summary>The hull of a craft changed. What lies on it falls, and so does the craft if it lay on something: both find their place again.</summary>
    private void Stir(FlightCraft craft)
    {
        foreach (var other in _crafts)
            if (other.Vessel.Mode == VesselMode.Landed && (other.Vessel.RestsOn.Contains(craft.Vessel) || other == craft && craft.Vessel.RestsOn.Count > 0)) Controller.SwitchToPhysics(other.Vessel);
    }

    /// <summary>Whether a craft somebody may still want lies on this one.</summary>
    private bool Carries(FlightCraft craft)
    {
        foreach (var other in _crafts) if (other.Vessel.RestsOn.Contains(craft.Vessel) && (!other.IsDebris || Carries(other))) return true;
        return false;
    }

    /// <summary>Canopies are of no more use once a craft is down.</summary>
    private static void Furl(FlightCraft craft)
    {
        foreach (int i in craft.Loadout.ChuteParts)
            if (craft.Loadout.Status[i].Phase is PartPhase.Armed or PartPhase.Reefed or PartPhase.Deployed) { craft.Loadout.Status[i].Phase = PartPhase.Spent; craft.Loadout.Status[i].Opening = 0; }
    }
}
