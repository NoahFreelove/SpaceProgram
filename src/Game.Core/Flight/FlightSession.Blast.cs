using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;

namespace Game.Core.Flight;

// What an impact does to craft on and above the same world: heat at once, then the ground wave, the front of the blast when it gets there, and rock last.
public sealed partial class FlightSession
{
    [Flags] private enum Hit { None = 0, Place = 1, Light = 2, Tremor = 4, Front = 8, Rock = 16 }

    /// <summary>An impact whose effects are still on their way.</summary>
    /// <param name="Site">Where it was, unit vector fixed to the ground.</param>
    /// <param name="Tick">When it was.</param>
    /// <param name="Until">After this tick there is nothing left to come.</param>
    /// <param name="Felt">By craft: what has already reached it.</param>
    /// <param name="Fallen">Radius of the world that came down, m, where it was one and the ground has melted; null for a crater.</param>
    private sealed record Blast(string Body, Vec3d Site, double Energy, double CraterRadius, long Tick, long Until, Dictionary<string, Hit> Felt,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Fallen = null);
    private readonly List<Blast> _blasts = [];

    /// <summary>Pressure that breaks what a knock of 1 m/s breaks, Pa: a tank is stove in by five pounds to the square inch, or 35 kPa.</summary>
    internal const double PressurePerSpeed = 7000;
    /// <summary>Below this a front is a loud bang and nothing more, Pa.</summary>
    internal const double Loud = 500;
    /// <summary>Side force on a hull in the wind behind the front, as a multiple of its shadow.</summary>
    private const double SideDrag = 1.2;
    private const int MostBlasts = 16;

    private void OnCrater(CraterFormedEventArgs e)
    {
        double gravity = e.Body.GravitationalParameter / (e.Body.Radius * e.Body.Radius), energy = BlastPhysics.ImpactEnergy(e.Crater.RadiusMeters, gravity);
        // Rock no deeper than a hair is dust, and a front no louder than a door is nothing.
        double around = Math.PI * e.Body.Radius, thrown = Math.Min(BlastPhysics.EjectaReach(e.Crater.RadiusMeters, energy, (e.Body.Atmosphere?.SeaLevelDensity ?? 0) / SeaLevelDensity), Math.Cbrt(Math.Pow(2 * e.Crater.RadiusMeters, 4) / (112 * 1e-4)));
        double last = Math.Max(BlastPhysics.EjectaSeconds(gravity, Math.Min(around, thrown)), e.Body.Atmosphere is { } air ? BlastPhysics.ShockArrival(energy, air.SeaLevelDensity, Math.Min(around, BlastPhysics.ReachOf(energy, Loud))) : 0);
        _blasts.Add(new(e.Body.Name, e.Crater.BodyFixedDirection, energy, e.Crater.RadiusMeters, e.Tick.Ticks, e.Tick.Ticks + (long)((last + 30) / TickSeconds), []));
        if (_blasts.Count > MostBlasts) _blasts.RemoveAt(0);
    }

    /// <summary>Deals out what has reached each craft since the last tick.</summary>
    private void Shelter()
    {
        if (_blasts.Count == 0) return;
        foreach (var blast in _blasts.ToArray())
            foreach (var craft in _crafts.ToArray())
            {
                if (craft.IsDebris || craft.Condition == HullCondition.Destroyed || craft.Vessel.Parent.Name != blast.Body || !_crafts.Contains(craft)) continue;
                var felt = blast.Felt.GetValueOrDefault(craft.VesselName); var before = _crafts.ToArray(); var now = Suffer(craft, blast, felt); if (now == felt) continue;
                // What breaks off is as far away as what it broke off from.
                foreach (var c in _crafts) if (c == craft || !before.Contains(c)) blast.Felt[c.VesselName] = now;
            }
        _blasts.RemoveAll(b => Clock.TickCount > b.Until || System.Bodies.All(x => x.Name != b.Body));
    }

    private Hit Suffer(FlightCraft craft, Blast blast, Hit felt)
    {
        const Hit all = Hit.Place | Hit.Light | Hit.Tremor | Hit.Front | Hit.Rock; if (felt == all) return felt;
        double time = Clock.CurrentSeconds, age = (Clock.TickCount - blast.Tick) * TickSeconds; var vessel = craft.Vessel; var body = vessel.Parent; if (blast.Fallen is not null) return Engulf(craft, blast, felt, age);
        Vec3d site = blast.Site * body.SurfaceRadiusAt(blast.Site); site = body.Rotation?.ToParentRelative(site, time) ?? site;
        Vec3d away = vessel.ParentRelativeState(time).Position - site; double distance = Math.Max(1, away.Length), gravity = body.GravitationalParameter / (body.Radius * body.Radius);
        bool grounded = vessel.Mode == VesselMode.Landed; away /= distance;
        if ((felt & Hit.Place) == 0)
        {
            felt |= Hit.Place;
            if (distance < 1.2 * blast.CraterRadius) { End(craft, $"A rock from the sky came down on top of {craft.VesselName}", 1000); return all; }
        }
        if ((felt & Hit.Light) == 0 && age >= BlastPhysics.BrightestAt(blast.Energy))
        { felt |= Hit.Light; Scorch(craft, blast, site, -away, distance); }
        if (craft.Condition != HullCondition.Destroyed && (felt & Hit.Tremor) == 0 && age >= distance / BlastPhysics.GroundWaveSpeed)
        { felt |= Hit.Tremor; if (grounded && Push(craft, away, BlastPhysics.GroundSpeed(blast.Energy, distance))) Tell(craft, $"The ground is shaking us over, {Far(distance)} from the impact", 1); }
        if (craft.Condition != HullCondition.Destroyed && (felt & Hit.Front) == 0 && body.Atmosphere is { } air && age >= BlastPhysics.ShockArrival(blast.Energy, air.SeaLevelDensity, distance))
        { felt |= Hit.Front; Blow(craft, blast, away, distance); }
        if (craft.Condition != HullCondition.Destroyed && (felt & Hit.Rock) == 0 && age >= BlastPhysics.EjectaSeconds(gravity, distance))
        { felt |= Hit.Rock; Pelt(craft, blast, away, distance, gravity); }
        return craft.Condition == HullCondition.Destroyed ? all : felt;
    }

    private static string Far(double metres) => metres < 10000 ? $"{metres / 1000:0.0} km" : $"{metres / 1000:N0} km";
    private void Tell(FlightCraft craft, string what, int broken) => Raise(FlightEventKind.Blast, craft.VesselName, what, broken);

    /// <summary>The flash. Only what it can see is burnt: a hill or the curve of the world is shelter enough.</summary>
    private void Scorch(FlightCraft craft, Blast blast, in Vec3d site, in Vec3d toward, double distance)
    {
        double heat = BlastPhysics.Heat(blast.Energy, distance), seconds = BlastPhysics.HeatSeconds(blast.Energy); var loadout = craft.Loadout;
        if (heat < SkinHeat || !Sees(craft.Vessel, site, BlastPhysics.FireballRadius(blast.Energy))) return;
        Vec3d direction = craft.Vessel.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation.Conjugate().Rotate(toward); var gone = new List<InstalledPart>(); const int steps = 50;
        for (int i = 0; i < loadout.Status.Length; i++)
        {
            ref var s = ref loadout.Status[i]; if (s.Broken || s.AblatorKg > 0) continue;
            double load = heat / seconds * loadout.Aero.Exposure(i, direction), t = s.TemperatureK, even = Math.Pow(load / Radiated, .25);
            for (int n = 0; n < steps; n++) t = Math.Min(t + Math.Max(0, Warming(t, load)) * seconds / steps, Math.Max(t, even));
            s.TemperatureK = t; if (t > loadout.HeatLimit(i)) gone.Add(loadout.Parts[i]);
        }
        loadout.Warm = true; if (gone.Count == 0) return;
        foreach (var part in gone) { loadout.Break(part.Index); loadout.Status[part.Index].TemperatureK = loadout.HeatLimit(part.Index); }
        Broken(craft, gone, 0, "burned in the flash");
        Tell(craft, craft.Condition == HullCondition.Destroyed ? $"Burned up in the flash, {Far(distance)} from the impact" : $"The flash burned {Counted(gone.Count)}, {Far(distance)} from the impact", gone.Count);
    }
    private void End(FlightCraft craft, string what, double speed) { Destroy(craft, "Craft destroyed", speed); Tell(craft, what, 1); }
    private static string Counted(int parts) => parts == 1 ? "a part" : $"{parts} parts";

    /// <summary>Whether anything of the fireball stands above the ground between it and a craft.</summary>
    private bool Sees(Vessel vessel, in Vec3d site, double fireball)
    {
        double time = Clock.CurrentSeconds; var body = vessel.Parent; Vec3d top = site + site.Normalized() * (1.5 * fireball), eye = vessel.ParentRelativeState(time).Position; const int steps = 64;
        eye += eye.Normalized() * 5;
        for (int i = 1; i < steps; i++)
        {
            Vec3d at = eye + (top - eye) * (i / (double)steps); double height = at.Length; if (height > body.Radius + (body.Terrain?.AmplitudeMeters ?? 0) + 12000) continue;
            if (height < body.SurfaceRadiusAt(body.Rotation?.ToBodyFixed(at, time) ?? at)) return false;
        }
        return true;
    }

    /// <summary>The front: a blow on the side it comes from, and then a wind that bends, tears cloth and knocks over.</summary>
    private void Blow(FlightCraft craft, Blast blast, in Vec3d away, double distance)
    {
        var vessel = craft.Vessel; double air = PressureAtm(vessel), pressure = BlastPhysics.Overpressure(blast.Energy, distance, air); if (pressure < Loud) return;
        double time = Clock.CurrentSeconds, wind = BlastPhysics.Wind(pressure, air * BlastPhysics.SeaLevelPressure), speed = pressure / PressurePerSpeed; string where = $"{Far(distance)} from the impact";
        Vec3d along = vessel.ParentRelativeAttitude(time).Orientation.Conjugate().Rotate(away); var parts = craft.Loadout.Parts;
        int broken = Crush(craft, speed, parts.Select(p => Vec3d.Dot(p.Pose.Position, along)).ToArray(), 1, "was crushed by the blast"); if (craft.Condition == HullCondition.Destroyed) { Tell(craft, $"Destroyed by the blast, {where}", broken); return; }
        foreach (int i in craft.Loadout.ChuteParts)
        {
            ref var s = ref craft.Loadout.Status[i]; var part = craft.Loadout.Parts[i]; var c = part.Definition.Parachute!;
            if (s.Phase is not (PartPhase.Reefed or PartPhase.Deployed) || wind * Math.Max(.25, s.Opening) <= (s.Phase == PartPhase.Reefed ? c.MaxReefedPressure : c.MaxFullPressure)) continue;
            s.Phase = PartPhase.Lost; s.Opening = 0; broken++; Raise(FlightEventKind.ChuteTorn, craft.VesselName, $"{part.Definition.Name} was torn off by the blast", BlastPhysics.WindSpeed(pressure, air * BlastPhysics.SeaLevelPressure), part.Id);
        }
        Panels(craft, wind);
        double sideways = Math.Sqrt(Math.Max(0, 1 - along.Y * along.Y)), slender = craft.Loadout.Slenderness, bend = wind * sideways * slender * slender / BendingLimit;
        if (bend > 1 && Bodies.NBodyWindows.Count == 0 && Snap(craft, "Snapped by the blast", bend)) { Tell(craft, $"The blast broke us in two, {where}", 1); return; }
        double side = 2 * craft.Loadout.RadiusMeters * craft.Loadout.HeightMeters * SideDrag * sideways, seconds = BlastPhysics.PushSeconds(blast.Energy);
        bool falling = false; if (vessel.Mode == VesselMode.Landed) falling = Push(craft, away, wind * side / vessel.MassKg * Math.Min(3, seconds), wind * side);
        else if (vessel.Mode == VesselMode.Physics && vessel.Inertia is { } inertia)
        {
            // In the air there is nothing to lean on: the wind turns the craft about its middle for as long as it takes to be carried along.
            Vec3d turn = Vec3d.Cross(Vec3d.UnitY, along); double arm = .15 * craft.Loadout.HeightMeters, swing = Math.Min(1.5, wind * side * arm / Math.Min(inertia.Ixx, inertia.Izz) * Math.Min(.5, seconds));
            if (turn.LengthSquared > 1e-6) Controller.SetAttitude(vessel, vessel.Orientation, vessel.AngularVelocityBody + turn.Normalized() * swing);
        }
        Tell(craft, broken > 0 ? $"The blast broke {Counted(broken)}, {where}" : falling ? $"The blast is pushing us over, {where}" : $"The blast went over us, {where}. Nothing broke", broken + (falling ? 1 : 0));
    }

    /// <summary>Sets a standing craft rocking. The engine holds it to the ground; <see cref="Settle"/> decides whether it falls.</summary>
    /// <param name="speed">How fast its middle is shoved, m/s.</param>
    /// <param name="force">What shoves it, N: less than its own weight can hold leaves it standing. Null for the ground itself moving.</param>
    /// <returns>Whether it will go over.</returns>
    private bool Push(FlightCraft craft, in Vec3d away, double speed, double? force = null)
    {
        var vessel = craft.Vessel; if (craft.Clamped || craft.Afloat || vessel.Mode != VesselMode.Landed || vessel.GroundContactPoints.Count == 0 || vessel.Inertia is null) return false;
        double time = Clock.CurrentSeconds; var body = vessel.Parent; Vec3d position = vessel.ParentRelativeState(time).Position, up = position.Normalized(), drift = away - up * Vec3d.Dot(away, up); if (drift.LengthSquared < 1e-9) return false;
        double height = Math.Max(.1, LowestPoint(vessel, up)), gravity = body.GravitationalParameter / position.LengthSquared; QuatD orientation = vessel.ParentRelativeAttitude(time).Orientation;
        double foot = vessel.GroundContactPoints.Max(p => { Vec3d arm = orientation.Rotate(p - vessel.CenterOfMass); return (arm - up * Vec3d.Dot(arm, up)).Length; });
        if (force is { } f) speed *= Math.Max(0, 1 - vessel.MassKg * gravity * foot / (f * height + 1e-9));
        // A nudge that cannot lift the craft over its own feet would only make it twitch.
        double gyration = Gyration(vessel); if (speed * speed * height * height / (gyration + height * height) < 2 * gravity * (Math.Sqrt(foot * foot + height * height) - height)) return false;
        Vec3d topple = Vec3d.Cross(up, drift.Normalized()) * (speed * height / (gyration + height * height));
        // One that lies on another craft has no feet of its own to rock on: it slides.
        if (vessel.RestsOn.Count > 0) { Controller.SwitchToPhysics(vessel); Controller.Push(vessel, null, drift.Normalized() * (speed * vessel.MassKg), position); return true; }
        craft.Topple += body.Rotation?.ToBodyFixed(topple, time) ?? topple; craft.Settled = false; craft.SettleTicks = 0; return true;
    }

    /// <summary>Rock thrown out of the crater. Near it lies metres deep; further out it is stones, and it takes luck to be under one.</summary>
    private void Pelt(FlightCraft craft, Blast blast, in Vec3d away, double distance, double gravity)
    {
        var vessel = craft.Vessel; var body = vessel.Parent; if (distance > BlastPhysics.EjectaReach(blast.CraterRadius, blast.Energy, (body.Atmosphere?.SeaLevelDensity ?? 0) / SeaLevelDensity)) return;
        // Above the top of the arc there is nothing to meet.
        if (vessel.Mode != VesselMode.Landed && HeightAboveGround(vessel) > distance / 4) return;
        double depth = BlastPhysics.EjectaDepth(blast.CraterRadius, distance), speed = BlastPhysics.EjectaSpeed(gravity, distance), side = 2 * craft.Loadout.RadiusMeters * craft.Loadout.HeightMeters;
        if (depth > .1) { End(craft, $"Buried by rock thrown out of the crater, {Far(distance)} away", speed); return; }
        ulong seed = Bodies.MasterSeed ^ (ulong)blast.Tick * 0x9E3779B97F4A7C15UL; foreach (char c in craft.VesselName) seed = unchecked((seed ^ c) * 1099511628211UL);
        double Draw() { seed = unchecked(seed + 0x9E3779B97F4A7C15UL); ulong z = seed; z = unchecked((z ^ z >> 30) * 0xBF58476D1CE4E5B9UL); z = unchecked((z ^ z >> 27) * 0x94D049BB133111EBUL); return ((z ^ z >> 31) >> 11) * (1.0 / (1UL << 53)); }
        double expected = StonesPerCubicMetre * depth * side; if (depth < 1e-4) return; int hits = (int)Math.Min(6, Math.Floor(expected) + (Draw() < expected - Math.Floor(expected) ? 1 : 0)); if (hits == 0) return;
        var broken = new List<InstalledPart>(); var loadout = craft.Loadout;
        for (int n = 0; n < hits; n++)
        {
            var left = loadout.Parts.Where(p => !loadout.Status[p.Index].Broken && loadout.Aero.Exposure(p.Index, Vec3d.UnitX) > 0).ToArray(); if (left.Length == 0) break;
            var part = left[(int)(Draw() * left.Length)]; if (speed * .1 < PartRules.ImpactSpeed(part.Definition)) continue;
            loadout.Break(part.Index); broken.Add(part);
        }
        Broken(craft, broken, speed, "was hit by flying rock");
        if (broken.Count > 0) Tell(craft, craft.Condition == HullCondition.Destroyed ? $"Destroyed by flying rock, {Far(distance)} from the crater" : $"Flying rock broke {Counted(broken.Count)}, {Far(distance)} from the crater", broken.Count);
    }
    /// <summary>Stones big enough to go through a tank in a cubic metre of what comes down.</summary>
    private const double StonesPerCubicMetre = 5;
}
