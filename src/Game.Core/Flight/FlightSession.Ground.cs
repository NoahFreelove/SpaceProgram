using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

// Meeting the ground: impact damage, toppling, water and landing gear.
public sealed partial class FlightSession
{
    /// <summary>Ticks after which a craft that will not lie still (a pebble on a cliff) is declared at rest.</summary>
    private const int SettleLimit = 3000;
    /// <summary>Water is kinder than rock.</summary>
    private const double WaterCushion = 1.5;

    private void OnTouchdown(TouchdownEventArgs e)
    {
        var craft = _crafts.FirstOrDefault(c => c.Vessel == e.Vessel); if (craft is null) return;
        if (craft == Active) { Controls.Throttle = 0; RequestedWarp = 1; }
        Quiet(craft);
        var vessel = craft.Vessel; double time = Clock.CurrentSeconds; Vec3d up = vessel.ParentRelativeState(time).Position.Normalized();
        craft.Afloat = vessel.Parent.SeaLevelAltitude is { } sea && vessel.Parent.SurfaceRadiusAt(e.BodyFixedDirection) <= vessel.Parent.Radius + sea;
        craft.Clamped = false; craft.Settled = craft.Afloat; craft.SettleTicks = 0;
        foreach (int i in craft.Loadout.ChuteParts) if (craft.Loadout.Status[i].Phase is PartPhase.Armed or PartPhase.Reefed or PartPhase.Deployed) { craft.Loadout.Status[i].Phase = PartPhase.Spent; craft.Loadout.Status[i].Opening = 0; }

        // The feet stop dead; whatever was moving above them carries on.
        Vec3d drift = vessel.PhysicsVelocity - Vec3d.Cross(vessel.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero, vessel.PhysicsPosition); drift -= up * Vec3d.Dot(drift, up);
        double height = LowestPoint(vessel, up), gyration = Gyration(vessel);
        Vec3d spin = vessel.Orientation.Rotate(vessel.AngularVelocityBody); spin -= up * Vec3d.Dot(spin, up);
        Vec3d topple = (spin * gyration + Vec3d.Cross(up, drift) * height) / (gyration + height * height);
        craft.Topple = craft.Afloat ? Vec3d.Zero : vessel.Parent.Rotation?.ToBodyFixed(topple, time) ?? topple;

        string where = e.TouchdownSpeed > HardLanding ? craft.Afloat ? "Hit the water" : "Hit the ground" : craft.Afloat ? "Splashdown" : "Touchdown";
        Raise(craft.Afloat ? FlightEventKind.Splashdown : FlightEventKind.Touchdown, craft.VesselName, $"{where} at {e.TouchdownSpeed:N1} m/s", e.TouchdownSpeed, vessel.Parent.Name);
        Crumple(craft, e.TouchdownSpeed);
    }

    /// <summary>Faster than this and nobody would call it a landing, m/s.</summary>
    internal const double HardLanding = 20;
    private static double Gyration(Vessel vessel) => vessel.Inertia is { } i ? (i.Ixx + i.Izz) / 2 / vessel.MassKg : 1;
    private double LowestPoint(Vessel vessel, in Vec3d up)
    {
        Vec3d local = vessel.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation.Conjugate().Rotate(up); double center = Vec3d.Dot(vessel.CenterOfMass, local), lowest = 0;
        var points = vessel.GroundContactPoints; for (int i = 0; i < points.Count; i++) lowest = Math.Max(lowest, center - Vec3d.Dot(points[i], local));
        return lowest;
    }

    /// <summary>Parts give way from the ground up.</summary>
    private void Crumple(FlightCraft craft, double speed)
    {
        var vessel = craft.Vessel; var loadout = craft.Loadout; double time = Clock.CurrentSeconds;
        QuatD r = vessel.ParentRelativeAttitude(time).Orientation; Vec3d up = r.Conjugate().Rotate(vessel.ParentRelativeState(time).Position.Normalized());
        loadout.ContactPoints(craft.GearDeployed, out int[] owners); var points = vessel.GroundContactPoints;
        // Parts buried in the stack have no contact points of their own, so start from their ends.
        var heights = new double[loadout.Parts.Count];
        foreach (var p in loadout.Parts) heights[p.Index] = Math.Min(Vec3d.Dot(p.Pose.Position, up), Vec3d.Dot(p.Pose.Position + p.Pose.Orientation.Rotate(Vec3d.UnitY) * PartDimensions.Height(p.Definition), up));
        for (int i = 0; i < owners.Length && i < points.Count; i++) heights[owners[i]] = Math.Min(heights[owners[i]], Vec3d.Dot(points[i], up));
        Crush(craft, speed, heights, craft.Afloat ? WaterCushion : 1);
    }

    /// <summary>
    /// Each part that is hit harder than it can take breaks and absorbs the energy it was rated for, so what is hit
    /// first protects what is behind it.
    /// </summary>
    /// <param name="order">By part: the lowest number is hit first.</param>
    /// <param name="how">What happened to each part.</param>
    /// <returns>How many parts broke.</returns>
    internal int Crush(FlightCraft craft, double speed, double[] order, double cushion, string how = "was crushed")
    {
        var loadout = craft.Loadout; double energy = speed * speed; var broken = new List<InstalledPart>();
        foreach (int i in Enumerable.Range(0, order.Length).OrderBy(i => order[i]).ThenBy(i => i))
        {
            double rating = PartRules.ImpactSpeed(loadout.Parts[i].Definition) * cushion;
            if (energy <= rating * rating) break;
            energy -= rating * rating;
            if (!loadout.Status[i].Broken) { loadout.Break(i); broken.Add(loadout.Parts[i]); }
        }
        Broken(craft, broken, speed, how); return broken.Count;
    }

    /// <summary>What follows when parts have just broken where they are.</summary>
    private void Broken(FlightCraft craft, List<InstalledPart> broken, double speed, string how)
    {
        if (broken.Count == 0) return; var vessel = craft.Vessel; var loadout = craft.Loadout;
        Controller.SetMassProperties(vessel, loadout.Mass()); Controller.SetGroundContactPoints(vessel, loadout.ContactPoints(craft.GearDeployed));
        foreach (var part in broken.Take(4)) Raise(FlightEventKind.PartFailed, craft.VesselName, $"{part.Definition.Name} {how}", speed, part.Id);
        if (loadout.CommandParts.Length > 0 && loadout.CommandParts.All(i => loadout.Status[i].Broken)) Destroy(craft, "Craft destroyed", speed);
        else if (craft.Condition == HullCondition.Intact) { craft.Condition = HullCondition.Damaged; Raise(FlightEventKind.Damaged, craft.VesselName, broken.Count == 1 ? $"{broken[0].Definition.Name} broken" : $"{broken.Count} parts broken", speed); }
        if (craft.Condition != HullCondition.Destroyed && loadout.Assembly.Sections.Count > 1 && Wrecks(loadout).Any()) _wrecked.Add((craft, speed));
    }

    /// <summary>
    /// Lets a landed craft rock, fall over or come to rest. The engine keeps it frozen on the ground; this turns it
    /// about whichever contact it is leaning on until its centre of mass is over its feet.
    /// </summary>
    private void Settle(FlightCraft craft, double dt)
    {
        var vessel = craft.Vessel; var points = vessel.GroundContactPoints;
        if (craft.Clamped || craft.Afloat || points.Count == 0 || vessel.Inertia is null || ++craft.SettleTicks > SettleLimit) { craft.Settled = true; craft.Topple = Vec3d.Zero; return; }
        double time = Clock.CurrentSeconds; var body = vessel.Parent; Vec3d position = vessel.ParentRelativeState(time).Position, up = position.Normalized();
        QuatD orientation = vessel.ParentRelativeAttitude(time).Orientation; double tolerance = .02 + .001 * craft.Loadout.HeightMeters;
        var (offsets, supports) = Contacts(vessel, position, orientation, time, tolerance);

        Vec3d topple = body.Rotation?.ToParentRelative(craft.Topple, time) ?? craft.Topple; topple -= up * Vec3d.Dot(topple, up);
        double rate = topple.Length; Vec3d toward;
        if (rate > 1e-6) toward = Vec3d.Cross(topple / rate, up);
        else if (Overhang(offsets, supports, up) is { } fall) { toward = fall; rate = 0; }
        else { craft.Settled = true; craft.Topple = Vec3d.Zero; return; }

        int pivot = supports.MaxBy(i => Vec3d.Dot(offsets[i], toward)); double edge = Vec3d.Dot(offsets[pivot], toward), height = -Vec3d.Dot(offsets[pivot], up);
        double gravity = body.GravitationalParameter / position.LengthSquared;
        rate += gravity * -edge / (Gyration(vessel) + edge * edge + height * height) * dt;
        if (rate <= 0) { craft.Topple = Vec3d.Zero; return; }
        Vec3d axis = Vec3d.Cross(up, toward); double leaning = Vec3d.Dot(orientation.Rotate(Vec3d.UnitY), up);
        orientation = (QuatD.FromAxisAngle(axis, rate * dt) * orientation).Normalized();
        Controller.SetAttitude(vessel, orientation, Vec3d.Zero);
        if (leaning > .5 && craft.Condition != HullCondition.Destroyed && Vec3d.Dot(orientation.Rotate(Vec3d.UnitY), up) <= .5) Raise(FlightEventKind.TippedOver, craft.VesselName, "Tipped over", rate);

        (offsets, supports) = Contacts(vessel, vessel.ParentRelativeState(time).Position, orientation, time, tolerance);
        double ahead = supports.Max(i => Vec3d.Dot(offsets[i], toward));
        if (ahead > 0 && ahead > edge + 5 * tolerance)
        {
            craft.Topple = Vec3d.Zero; double speed = rate * (ahead - edge);
            if (speed > 1) Crumple(craft, speed);
        }
        else craft.Topple = body.Rotation?.ToBodyFixed(axis * rate, time) ?? axis * rate;
    }

    /// <summary>Contact points relative to the centre of mass, and the indices of those bearing on the ground.</summary>
    private static (Vec3d[] Offsets, List<int> Supports) Contacts(Vessel vessel, in Vec3d position, in QuatD orientation, double time, double tolerance)
    {
        var points = vessel.GroundContactPoints; var offsets = new Vec3d[points.Count]; var clearance = new double[points.Count]; double lowest = double.PositiveInfinity;
        for (int i = 0; i < offsets.Length; i++)
        {
            offsets[i] = orientation.Rotate(points[i] - vessel.CenterOfMass); Vec3d at = position + offsets[i];
            clearance[i] = at.Length - vessel.Parent.SurfaceRadiusAt(vessel.Parent.Rotation?.ToBodyFixed(at, time) ?? at); lowest = Math.Min(lowest, clearance[i]);
        }
        var supports = new List<int>(); for (int i = 0; i < clearance.Length; i++) if (clearance[i] - lowest <= tolerance) supports.Add(i);
        return (offsets, supports);
    }

    /// <summary>Horizontal direction in which the centre of mass hangs outside its supports; null when it does not.</summary>
    private static Vec3d? Overhang(Vec3d[] offsets, List<int> supports, in Vec3d up)
    {
        Vec3d x = Vec3d.Cross(up, Math.Abs(up.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized(), y = Vec3d.Cross(up, x);
        var feet = new (double X, double Y)[supports.Count]; for (int i = 0; i < feet.Length; i++) feet[i] = (Vec3d.Dot(offsets[supports[i]], x), Vec3d.Dot(offsets[supports[i]], y));
        // The centre of mass is the origin: it is supported unless every foot lies within some half plane beside it.
        var angles = feet.Where(f => f.X * f.X + f.Y * f.Y > 1e-8).Select(f => Math.Atan2(f.Y, f.X)).Order().ToArray();
        if (angles.Length < feet.Length) return null;
        double widest = 0, middle = 0;
        for (int i = 0; i < angles.Length; i++)
        {
            double next = i + 1 < angles.Length ? angles[i + 1] : angles[0] + 2 * Math.PI, gap = next - angles[i];
            if (gap > widest) { widest = gap; middle = angles[i] + gap / 2; }
        }
        // A craft lying on two points across its own axis balances; anything more open than that falls into the gap.
        if (widest <= Math.PI + 1e-3) return null;
        // Fall straight away from the nearest part of the footprint rather than from its corners.
        double bx = 0, by = 0, best = double.PositiveInfinity;
        for (int i = 0; i < feet.Length; i++) for (int j = i; j < feet.Length; j++)
        {
            double ex = feet[j].X - feet[i].X, ey = feet[j].Y - feet[i].Y, l = ex * ex + ey * ey, t = l > 0 ? Math.Clamp(-(feet[i].X * ex + feet[i].Y * ey) / l, 0, 1) : 0;
            double px = feet[i].X + ex * t, py = feet[i].Y + ey * t, d = px * px + py * py; if (d < best) { best = d; bx = px; by = py; }
        }
        double length = Math.Sqrt(best);
        return length > 1e-6 ? -(x * (bx / length) + y * (by / length)) : x * Math.Cos(middle) + y * Math.Sin(middle);
    }

    public void ToggleGear()
    {
        var craft = Active;
        if (!craft.Loadout.HasLandingGear || !Operable) { Refuse(Operable ? "No landing gear aboard" : "The craft does not answer"); return; }
        craft.GearDeployed = Controls.Gear = !craft.GearDeployed;
        craft.Settled = craft.Clamped || craft.Afloat; craft.SettleTicks = 0;
        Controller.SetGroundContactPoints(craft.Vessel, craft.Loadout.ContactPoints(craft.GearDeployed));
        Raise(craft.GearDeployed ? FlightEventKind.GearDeployed : FlightEventKind.GearRetracted, craft.VesselName, craft.GearDeployed ? "Gear down" : "Gear up");
    }
}
