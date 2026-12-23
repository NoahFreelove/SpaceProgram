using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

// Electricity. Probe cores, wheels, lights and one antenna draw it; panels and generators make it.
public sealed partial class FlightSession
{
    /// <summary>Above this warp the craft is assumed to orbit through day and night: panels earn their average.</summary>
    private const double AverageLight = .6;
    private double _watts; private bool _connected;

    private double _homeDistance;
    /// <summary>Distance from the star at which panels make their rated power: the home world's.</summary>
    private double HomeDistance
    {
        get
        {
            if (_homeDistance > 0) return _homeDistance;
            // As the system was written down: an event may move the world itself, and that does not make its panels any better.
            var body = World.Build()[World.LaunchSites[0].Body]; while (body.Parent is { } p && p.Parent is not null) body = p;
            return _homeDistance = body.Orbit?.SemiMajorAxis ?? 1.496e11;
        }
    }
    /// <summary>Metres from a star like the Sun at which a panel makes its rated power, wherever a system says how bright its stars are: Terra's distance.</summary>
    public const double RatedDistance = 1.36e10;
    /// <summary>One sun, and nothing said about how bright it is.</summary>
    private bool PlainSun => System.Suns is [{ Luminosity: 1 } only] && only == System.Root;
    /// <summary>Light a sun would give at one metre, in units of what a panel is rated for.</summary>
    private double Strength(CelestialBody sun) => PlainSun ? HomeDistance * HomeDistance : RatedDistance * RatedDistance * sun.Luminosity;

    /// <summary>Finds the suns and whether anything stands in front of them.</summary>
    private void Look(FlightCraft craft)
    {
        double time = Clock.CurrentSeconds; var parent = craft.Vessel.Parent; craft.MoreSuns = [];
        if (PlainSun && parent == System.Root) { var p = craft.Vessel.ParentRelativeState(time).Position; craft.SunDirection = -p.Normalized(); craft.Sunlight = HomeDistance * HomeDistance / p.LengthSquared; return; }
        Vec3d local = craft.Vessel.ParentRelativeState(time).Position, center = parent.AbsolutePosition(time); craft.Sunlight = 0; double greatest = -1; List<SunSeen>? more = null;
        foreach (var sun in System.Suns)
        {
            Vec3d star = sun.AbsolutePosition(time) - center - local; double distance = star.Length; Vec3d direction = star / distance;
            bool Hides(in Vec3d body, double radius) { double along = Vec3d.Dot(body, direction); return along > 0 && along < distance && (body - direction * along).LengthSquared < radius * radius; }
            // The world we stand on hides the star only once it is properly below the horizon.
            bool dark = parent != sun && Hides(-local, parent.Radius * .9999);
            foreach (var moon in parent.Children) { if (dark) break; dark = moon != sun && Hides(moon.AbsolutePosition(time) - center - local, moon.Radius); }
            for (var planet = parent.Parent; !dark && planet is not null; planet = planet.Parent) dark = planet.Luminosity == 0 && !planet.IsBarycentre && Hides(planet.AbsolutePosition(time) - center - local, planet.Radius);
            foreach (var other in System.Suns) { if (dark) break; dark = other != sun && other != parent && Hides(other.AbsolutePosition(time) - center - local, other.Radius); }
            double bright = Strength(sun) / (distance * distance), light = dark ? 0 : bright;
            if (greatest < 0) { greatest = bright; craft.SunDirection = direction; craft.Sunlight = light; continue; }
            // The brightest that can be seen comes first: panels that turn follow that one.
            if (light > craft.Sunlight) { if (craft.Sunlight > 0) (more ??= []).Add(new(craft.SunDirection, craft.Sunlight)); craft.SunDirection = direction; craft.Sunlight = light; }
            else if (light > 0) (more ??= []).Add(new(direction, light));
        }
        if (more is not null) craft.MoreSuns = [.. more];
    }
    /// <summary>Light of all suns together, were nothing in the way.</summary>
    private double OpenLight(FlightCraft craft)
    {
        Vec3d here = craft.Vessel.AbsolutePosition(Clock.CurrentSeconds); double sum = 0;
        foreach (var sun in System.Suns) { var star = sun.AbsolutePosition(Clock.CurrentSeconds) - here; sum += Strength(sun) / star.LengthSquared; }
        return sum;
    }

    /// <param name="average">What panels earn over many turns, day and night, rather than as they stand now. Generators do not care.</param>
    private double Generated(FlightCraft craft, bool average)
    {
        var loadout = craft.Loadout; double watts = 0; var toBody = average || craft.MoreSuns.Length == 0 ? QuatD.Identity : craft.Vessel.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation.Conjugate(); Vec3d sun = average ? Vec3d.Zero : craft.Vessel.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation.Conjugate().Rotate(craft.SunDirection);
        foreach (int i in loadout.PowerParts)
        {
            var part = loadout.Parts[i]; ref readonly var s = ref loadout.Status[i]; if (s.Broken || s.Phase == PartPhase.Lost) continue;
            watts += part.Definition.GeneratorWatts;
            if (part.Definition.Solar is not { } panel || (panel.Deployable && s.Phase != PartPhase.Deployed)) continue;
            if (average) { watts += AverageLight * panel.Watts * craft.Sunlight * (panel.Tracking ? 1 : .4); foreach (var more in craft.MoreSuns) watts += AverageLight * panel.Watts * more.Light * .4; continue; }
            watts += panel.Watts * craft.Sunlight * (panel.Tracking ? 1 : Math.Max(0, Vec3d.Dot(part.Pose.Orientation.Rotate(Vec3d.UnitX), sun)));
            foreach (var more in craft.MoreSuns) watts += panel.Watts * more.Light * Math.Max(0, panel.Tracking ? Vec3d.Dot(more.Direction, craft.SunDirection) : Vec3d.Dot(part.Pose.Orientation.Rotate(Vec3d.UnitX), toBody.Rotate(more.Direction)));
        }
        return watts;
    }

    /// <summary>One step of the electrical budget, then whether the craft still obeys.</summary>
    private void Systems(FlightCraft craft, double dt, double wheelWatts)
    {
        var loadout = craft.Loadout; long ticks = (long)Math.Round(dt / TickSeconds);
        // Twice a second, whatever number of ticks the steps are taken in.
        bool longCoast = dt > 100 * TickSeconds, look = longCoast || Clock.TickCount / 25 != (Clock.TickCount - ticks) / 25;
        if (look) { Look(craft); _connected = Reaches(craft, out _antennaWatts); }
        double made = Generated(craft, longCoast);
        // Without an orbit to average over, a sunlit surface has day and night in the same proportion.
        if (longCoast && craft.Sunlight == 0) { craft.Sunlight = OpenLight(craft); made = Generated(craft, true); craft.Sunlight = 0; }
        double charge = loadout.ChargeJoules, used = loadout.IdleWatts + wheelWatts + (Controls.Lights ? loadout.LightWatts : 0) + (_connected ? _antennaWatts : 0);
        _watts = made - (charge > 0 || made > 0 ? used : 0);
        if (_watts != 0 && loadout.ChargeCapacityJoules > 0) loadout.SetCharge(Math.Clamp(charge + _watts * dt, 0, loadout.ChargeCapacityJoules));
        bool had = craft.HasControl; craft.HasControl = Controllable(loadout);
        if (had == craft.HasControl || craft.Condition == HullCondition.Destroyed) return;
        if (had) { Controls.Throttle = 0; _hold = null; Raise(FlightEventKind.PowerLost, craft.VesselName, "Batteries flat. The craft no longer answers", data: "charge"); }
        else Raise(FlightEventKind.PowerRestored, craft.VesselName, "Power restored", data: "charge");
    }

    /// <summary>People can always fly; a core needs electricity.</summary>
    private static bool Controllable(CraftLoadout loadout)
    {
        bool powered = loadout.ChargeJoules > 0;
        foreach (int i in loadout.CommandParts) if (!loadout.Status[i].Broken && (powered || loadout.Parts[i].Definition.Command is not { Crew: 0, IdleWatts: > 0 })) return true;
        return false;
    }

    private double _antennaWatts;
    /// <summary>The smallest working antenna that reaches home carries the link and draws its power. One that falls short will do
    /// when another craft of ours is within its range and can itself be heard at home.</summary>
    private bool Reaches(FlightCraft craft, out double watts)
    {
        double time = Clock.CurrentSeconds; Vec3d here = craft.Vessel.AbsolutePosition(time), home = System[World.LaunchSites[0].Body].AbsolutePosition(time);
        if (Start is not null && Origin.AbsolutePosition(time) is var origin && (origin - here).LengthSquared < (home - here).LengthSquared) home = origin;   // whoever listens is nearer
        if (Hears(craft, (here - home).Length, out watts)) return true;
        if (craft.Loadout.AntennaParts.Length == 0 || craft.Loadout.ChargeJoules <= 0) return false;
        foreach (var other in _crafts)
        {
            if (other == craft || other.IsDebris || other.Condition == HullCondition.Destroyed || other.Loadout.AntennaParts.Length == 0) continue;
            Vec3d there = other.Vessel.AbsolutePosition(time);
            if (Hears(craft, (there - here).Length, out watts) && Hears(other, (there - home).Length, out _)) return true;
        }
        watts = 0; return false;
    }
    private static bool Hears(FlightCraft craft, double distance, out double watts)
    {
        watts = 0; var loadout = craft.Loadout; double best = double.PositiveInfinity;
        foreach (int i in loadout.AntennaParts)
        { var a = loadout.Parts[i].Definition.Antenna!; if (!loadout.Status[i].Broken && a.RangeMeters >= distance && a.RangeMeters < best) { best = a.RangeMeters; watts = a.Watts; } }
        return best < double.PositiveInfinity && loadout.ChargeJoules > 0;
    }

    // ---- folding panels -------------------------------------------------

    /// <summary>Opens the folding solar panels, or folds them if any are open.</summary>
    public bool ToggleSolarPanels()
    {
        var loadout = Active.Loadout; var folding = loadout.PowerParts.Where(i => loadout.Parts[i].Definition.Solar is { Deployable: true } && !loadout.Status[i].Broken && loadout.Status[i].Phase != PartPhase.Lost).ToArray();
        if (!Operable || folding.Length == 0) { Refuse(folding.Length == 0 ? "No folding solar panels aboard" : "The craft does not answer"); return false; }
        bool open = folding.All(i => loadout.Status[i].Phase == PartPhase.Stowed);
        foreach (int i in folding) loadout.Status[i].Phase = open ? PartPhase.Deployed : PartPhase.Stowed;
        loadout.LayoutChanged();
        Raise(open ? FlightEventKind.PanelsDeployed : FlightEventKind.PanelsRetracted, Active.VesselName, open ? "Solar panels open" : "Solar panels folded");
        return true;
    }

    private void Panels(FlightCraft craft, double dynamicPressure)
    {
        var loadout = craft.Loadout;
        foreach (int i in loadout.PowerParts)
        {
            if (loadout.Parts[i].Definition.Solar is not { Deployable: true } panel || loadout.Status[i].Phase != PartPhase.Deployed || dynamicPressure <= panel.MaxDynamicPressure) continue;
            loadout.Status[i].Phase = PartPhase.Lost; loadout.LayoutChanged();
            Raise(FlightEventKind.PartFailed, craft.VesselName, $"{loadout.Parts[i].Definition.Name} was torn off by the wind", dynamicPressure, loadout.Parts[i].Id);
        }
    }
}
