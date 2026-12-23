using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;

namespace Game.Core.Flight;

// Two worlds run into each other: the warning beforehand, what is said when it happens, and what becomes of craft on them and near them.
public sealed partial class FlightSession
{
    private readonly Queue<WorldsCollidedEventArgs> _met = new();
    /// <summary>The clock comes back to normal this long before two worlds touch, s.</summary>
    internal const double Alarm = 90;
    private long _alarmed = long.MinValue;

    /// <summary>Two worlds that are on their way into each other, as soon as that is known.</summary>
    public ComingCollision? ComingCollision { get; private set; }

    /// <summary>Ticks that may go by before the alarm. Gives it when it is due.</summary>
    private long BeforeContact()
    {
        ComingCollision = Bodies.NextCollision(); if (ComingCollision is not { } next) return long.MaxValue;
        long due = (long)Math.Round((next.TimeSeconds - Clock.EpochSeconds) / TickSeconds); double left = due - Clock.TickCount - Alarm / TickSeconds; if (left >= 1) return (long)left;
        if (_alarmed == due || Clock.TickCount >= due) return long.MaxValue;
        _alarmed = due; CancelWarp(); double seconds = (due - Clock.TickCount) * TickSeconds;
        Raise(FlightEventKind.WorldsClosing, next.Larger.Name, $"{next.Smaller.Name} meets {next.Larger.Name} in {(seconds > 85 ? "a minute and a half" : $"{seconds:0} seconds")}", seconds, next.Smaller.Name);
        return 1;
    }

    /// <summary>What a collision has done, in a sentence or two.</summary>
    public static string Tidings(WorldCollision c)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.LargerIsGone) return $"{c.Smaller} and {c.Larger} have broken each other to pieces";
        if (!c.SmallerIsGone) return $"{c.Smaller} and {c.Larger} have grazed each other. Both go on, each on another way";
        string rubble = c.RingKg > 0 ? ". What flew up will be a ring" : c.Kind == CollisionKind.Erosion && c.LostKg > 0 ? $", and the pieces go round {c.Around}" : "";
        return c.NewGround ? $"{c.Smaller} has come down on {c.Larger}. {c.Larger} melts from end to end{rubble}" : $"{c.Smaller} has come down on {c.Larger} and leaves a basin {2 * c.CraterRadius / 1000:N0} km across{rubble}";
    }

    /// <summary>Says what happened, and settles what it means for whoever stood there. Called after the step, when the world may be changed.</summary>
    private void Aftermath()
    {
        while (_met.TryDequeue(out var met))
        {
            var c = met.Collision; CancelWarp(); ComingCollision = null;
            Vec3d? where = null; if (System.Bodies.FirstOrDefault(b => b.Name == c.Larger) is { } struck)
            {
                double time = Clock.CurrentSeconds; Vec3d site = new Vec3d(c.Site[0], c.Site[1], c.Site[2]) * struck.Radius;
                where = struck.AbsolutePosition(time) + (struck.Rotation?.ToParentRelative(site, time) ?? site) - Vessel.Parent.AbsolutePosition(time);
            }
            Raise(FlightEventKind.WorldsCollided, c.Larger, Tidings(c), c.Energy, c.Smaller, where);
            foreach (var (vessel, world) in met.OnTheGround)
                if (_crafts.FirstOrDefault(x => x.Vessel == vessel) is { Condition: not HullCondition.Destroyed } craft && (world == c.Larger ? c.LargerIsGone : c.SmallerIsGone)) End(craft, $"{world} broke up under {craft.VesselName}", c.Energy > 0 ? 1000 : 0);
            // The ground is new at once, but the word of it travels: whoever stands on the far side has minutes.
            if (c is { NewGround: true, LargerIsGone: false }) Melt(c.Larger, c.Site, c.OldRadius, c.OldFarRadius);
            if (c is { FarNewGround: true, SmallerIsGone: false }) Melt(c.Smaller, c.FarSite, c.OldFarRadius, c.OldRadius);
            void Melt(string world, double[] site, double radius, double fallen)
            {
                _blasts.RemoveAll(b => b.Body == world);
                _blasts.Add(new(world, new(site[0], site[1], site[2]), c.Heat, 0, c.Tick, c.Tick + (long)((Math.PI * radius / MoltenGround.Front + 30) / TickSeconds), [], fallen)); if (_blasts.Count > MostBlasts) _blasts.RemoveAt(0);
            }
        }
    }

    /// <summary>What reaches somebody on the ground of a world that has melted, or low over it: the flash if there is nothing in between, or else the front, when it has come round.</summary>
    private Hit Engulf(FlightCraft craft, Blast blast, Hit felt, double age)
    {
        const Hit all = Hit.Place | Hit.Light | Hit.Tremor | Hit.Front | Hit.Rock; var vessel = craft.Vessel; var body = vessel.Parent; double time = Clock.CurrentSeconds, fallen = blast.Fallen!.Value;
        Vec3d position = vessel.ParentRelativeState(time).Position, up = position.Normalized(), here = body.Rotation?.ToBodyFixed(up, time) ?? up; if (vessel.Mode != VesselMode.Landed && HeightAboveGround(vessel) > 3000) return felt;
        double arc = Math.Atan2(Vec3d.Cross(here, blast.Site).Length, Vec3d.Dot(here, blast.Site)), distance = arc * body.Radius;
        if ((felt & Hit.Light) == 0)
        {
            felt |= Hit.Light; double horizon = Math.Acos(body.Radius / (body.Radius + 2 * fallen));
            if (arc < horizon) { End(craft, distance < 1.2 * fallen ? $"It came down on top of {craft.VesselName}" : $"Burned up in the flash, {Far(distance)} from where it came down", 1000); return all; }
        }
        if (MoltenGround.Of(Bodies, body) is { } c ? MoltenGround.Reach(c, body.Name, age) < arc : age < distance / MoltenGround.Front) return felt;
        End(craft, $"The ground melted under {craft.VesselName}, {Far(distance)} from where it came down", 1000); return all;
    }

    /// <summary>Heat from the ground of a molten world, for everything that flies near one. The cooling is done elsewhere, for all craft alike.</summary>
    private void Swelter(long ticks)
    {
        if (ticks <= 0) return; bool any = false; foreach (var body in System.Bodies) any |= body.Remade; if (!any) return;
        double time = Clock.CurrentSeconds, dt = ticks * TickSeconds;
        foreach (var craft in _crafts.ToArray())
        {
            if (craft.IsDebris || craft.Condition == HullCondition.Destroyed) continue; Vec3d at = craft.Vessel.AbsolutePosition(time);
            foreach (var body in System.Bodies)
            {
                if (!body.Remade || MoltenGround.Of(Bodies, body) is not { } c) continue; Vec3d down = body.AbsolutePosition(time) - at; double distance = Math.Max(body.Radius, down.Length); if (distance > 60 * body.Radius) continue;
                double age = (Clock.TickCount - c.Tick) * TickSeconds, ground = MoltenGround.Temperature(age), load = MoltenGround.Radiation * ground * ground * ground * ground * Math.Pow(body.Radius / distance, 2); if (load < 2000) continue;
                // As much of it glows as the front has reached of what can be seen from up here.
                double front = MoltenGround.Reach(c, body.Name, age);
                if (front < Math.PI)
                {
                    Vec3d up = body.Rotation?.ToBodyFixed(-down / distance, time) ?? -down / distance, site = body.Name == c.Larger ? new(c.Site[0], c.Site[1], c.Site[2]) : new(c.FarSite[0], c.FarSite[1], c.FarSite[2]);
                    double arc = Math.Atan2(Vec3d.Cross(up, site).Length, Vec3d.Dot(up, site)), sees = Math.Max(.05, Math.Acos(Math.Min(1, body.Radius / distance))); load *= Math.Clamp((front - arc + sees) / (2 * sees), 0, 1); if (load < 2000) continue;
                }
                Roast(craft, load, down / distance, dt, body); if (craft.Condition == HullCondition.Destroyed) break;
            }
        }
    }
    private void Roast(FlightCraft craft, double load, in Vec3d toward, double dt, CelestialBody body)
    {
        var loadout = craft.Loadout; Vec3d direction = craft.Vessel.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation.Conjugate().Rotate(toward); var gone = new List<InstalledPart>();
        for (int i = 0; i < loadout.Status.Length; i++)
        {
            ref var s = ref loadout.Status[i]; if (s.Broken) continue; double heat = load * loadout.Aero.Exposure(i, direction), even = Math.Pow(heat / Radiated + Math.Pow(AmbientTemperature, 4), .25);
            if (s.TemperatureK < even) s.TemperatureK = Math.Min(even, s.TemperatureK + heat * dt / SkinHeat); if (s.TemperatureK > loadout.HeatLimit(i)) gone.Add(loadout.Parts[i]);
        }
        loadout.Warm = true; if (gone.Count == 0) return; foreach (var part in gone) loadout.Break(part.Index);
        string where = $"{Far(HeightAboveGround(craft.Vessel))} over {body.Name}"; Broken(craft, gone, 0, "burned in the glow"); if (craft.Vessel.Parent != body) where = $"too near to {body.Name}";
        Tell(craft, craft.Condition == HullCondition.Destroyed ? $"Burned up in the glow of the molten ground, {where}" : $"The glow of the molten ground burned {Counted(gone.Count)}, {where}", gone.Count);
    }
}
