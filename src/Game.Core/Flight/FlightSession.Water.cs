using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;

namespace Game.Core.Flight;

// Lying in water. The engine knows of a sea only that it holds a craft up at one point of it, so a floating craft has a
// single point to rest on, and that point is on its own waterline.
public sealed partial class FlightSession
{
    private const double WaterDensity = 1025;
    /// <summary>Nobody goes under. Of a craft too heavy to float this share is under water, and the rest looks out.</summary>
    private const double DeepestShare = .8;
    /// <summary>Time in which a craft sinks in to its waterline, and in which the water stills its rolling, seconds.</summary>
    private const double SinkTime = .5, StillTime = 1.8;
    /// <summary>The water that has to swing along with a hull, as a share of the hull's own reluctance to turn.</summary>
    private const double WaterCarried = .6;
    /// <summary>The machinery of a cabin is in its floor: its weight is this much of its height lower than its middle. It keeps capsules upright.</summary>
    private const double Ballast = .31;
    /// <summary>Slower than this it is as good as still, rad/s; and it is given this many ticks to find out which way is down, and no more than that many.</summary>
    private const double Still = .004; private const int FloatAtLeast = 200, FloatAtMost = 2000;
    /// <summary>How fast a hull makes room for another one, m/s.</summary>
    private const double DriftSpeed = 1.5;
    /// <summary>A push that something standing on its head for no reason cannot withstand, rad/s.</summary>
    private const double Nudge = .03;

    /// <summary>A piece of a hull: where it is in the craft's own axes, how much water it keeps out in cubic metres, and how high it is.</summary>
    private readonly record struct Cell(Vec3d At, double Volume, double Size);

    /// <summary>Tanks are closed. Water runs into an engine, through a truss and past a fin. A cabin with people in it is made for this
    /// and has bags of air about its floor, or its windows would be under water.</summary>
    private static double Tightness(PartDefinition part, bool broken) => broken ? .1 : part.Kind switch
    {
        PartKind.Command when part.Command is { Crew: > 0 } => 1.9,
        PartKind.Engine or PartKind.LandingGear or PartKind.Structural => .2, PartKind.Fairing => .4, PartKind.SolidBooster => .85, _ => 1,
    };
    private static List<Cell> Cells(CraftLoadout craft)
    {
        var cells = new List<Cell>();
        foreach (var part in craft.Parts)
        {
            var d = part.Definition; if (PartDimensions.IsSurfacePart(d)) continue;
            double radius = PartDimensions.Radius(d), height = PartDimensions.Height(d), tight = Tightness(d, craft.Status[part.Index].Broken); int slices = Math.Clamp((int)Math.Ceiling(height / (.7 * radius)), 1, 8);
            for (int i = 0; i < slices; i++)
            {
                double y = height * (i + .5) / slices, r = PartDimensions.SkinRadius(d, y), volume = Math.PI * r * r * height / slices * tight / 7;
                void Add(double x, double z) => cells.Add(new(part.Pose.Position + part.Pose.Orientation.Rotate(new(x, y, z)), volume, Math.Max(height / slices, .6 * r)));
                Add(0, 0); for (int k = 0; k < 6; k++) Add(.76 * r * Math.Cos(k * Math.PI / 3), .76 * r * Math.Sin(k * Math.PI / 3));
            }
        }
        return cells;
    }

    /// <summary>Whether a craft at this place lies in water, and not on land or on ice.</summary>
    private bool IsOpenWater(CelestialBody body, in Vec3d bodyFixedDirection) => StartSpots.IsWater(body, bodyFixedDirection) && !Climate.IsFrozen(Content, body, bodyFixedDirection);
    /// <summary>Whether it rests on its waterline, and not on its feet: only a craft in the water has a single point of contact.</summary>
    private static bool IsHeldByWater(Vessel vessel) => vessel.GroundContactPoints.Count == 1;

    /// <summary>Gives a craft the points it touches the ground with. One in the water keeps its waterline and finds a new one.</summary>
    private void Touch(FlightCraft craft)
    {
        if (craft.Afloat && IsHeldByWater(craft.Vessel)) { craft.Settled = false; craft.SettleTicks = 0; return; }
        Controller.SetGroundContactPoints(craft.Vessel, craft.Loadout.ContactPoints(craft.GearDeployed));
    }

    /// <summary>The point of a craft that is at the surface right now, below or above its centre of mass.</summary>
    private Vec3d Waterline(Vessel vessel)
    {
        double time = Clock.CurrentSeconds; Vec3d at = vessel.ParentRelativeState(time).Position; double height = at.Length - vessel.Parent.SurfaceRadiusAt(vessel.Parent.Rotation?.ToBodyFixed(at, time) ?? at);
        return vessel.CenterOfMass - vessel.ParentRelativeAttitude(time).Orientation.Conjugate().Rotate(at.Normalized()) * height;
    }
    /// <summary>How far the lowest point of a craft is above the surface, metres. Negative under water.</summary>
    private double Clearance(FlightCraft craft)
    {
        var v = craft.Vessel; double time = Clock.CurrentSeconds; Vec3d at = v.ParentRelativeState(time).Position, up = at.Normalized(), local = v.ParentRelativeAttitude(time).Orientation.Conjugate().Rotate(up);
        double lowest = craft.Loadout.ContactPoints(craft.GearDeployed).Min(p => Vec3d.Dot(p - v.CenterOfMass, local));
        return at.Length + lowest - v.Parent.SurfaceRadiusAt(v.Parent.Rotation?.ToBodyFixed(at, time) ?? at);
    }
    /// <summary>A craft that has risen out of the water has feet again.</summary>
    private void LeaveWater(FlightCraft craft)
    {
        if (craft.Vessel.Mode == VesselMode.Physics && IsHeldByWater(craft.Vessel) && Clearance(craft) > .02) Controller.SetGroundContactPoints(craft.Vessel, craft.Loadout.ContactPoints(craft.GearDeployed));
    }

    /// <summary>
    /// Lets a craft sink in until it has pushed its own weight of water aside, and turns it until its weight is right above
    /// or below the water it has pushed: a capsule rides upright, a spent rocket lies down.
    /// </summary>
    private void Float(FlightCraft craft, double dt)
    {
        bool clear = GiveWay(craft);
        var vessel = craft.Vessel; var body = vessel.Parent; double time = Clock.CurrentSeconds; Vec3d position = vessel.ParentRelativeState(time).Position, up = position.Normalized();
        QuatD orientation = vessel.ParentRelativeAttitude(time).Orientation; Vec3d local = orientation.Conjugate().Rotate(up), center = vessel.CenterOfMass; var cells = Cells(craft.Loadout);
        // Heights are counted from the centre of mass. A craft that has only just touched rests on its lowest point.
        double feet = craft.Loadout.ContactPoints(craft.GearDeployed).Min(p => Vec3d.Dot(p - center, local)), level = IsHeldByWater(vessel) ? Vec3d.Dot(vessel.GroundContactPoints[0] - center, local) : feet;
        double room = cells.Sum(c => c.Volume), density = Math.Max(WaterDensity, vessel.MassKg / (DeepestShare * room)), low = feet - 1, high = cells.Max(c => Vec3d.Dot(c.At - center, local) + c.Size);
        double Under(in Cell c, double water) => c.Volume * Math.Clamp(.5 + (water - Vec3d.Dot(c.At - center, local)) / c.Size, 0, 1);
        for (int i = 0; i < 40; i++) { double middle = (low + high) / 2, held = 0; foreach (var c in cells) held += Under(c, middle); if (held * density < vessel.MassKg) low = middle; else high = middle; }
        Vec3d direction = body.Rotation?.ToBodyFixed(up, time) ?? up; double wanted = Math.Max(feet, Math.Min(high, feet + Depth(body, direction)));

        Vec3d lift = Vec3d.Zero; double pushed = 0; foreach (var c in cells) { double w = Under(c, wanted); lift += (c.At - center) * w; pushed += w; }
        Vec3d topple = body.Rotation?.ToParentRelative(craft.Topple, time) ?? craft.Topple, turning = Vec3d.Zero, ballast = Vec3d.Zero;
        foreach (int i in craft.Loadout.CommandParts) { var part = craft.Loadout.Parts[i]; ballast += part.Pose.Orientation.Rotate(Vec3d.UnitY) * (Ballast * PartDimensions.Height(part.Definition) * part.Definition.DryMassKg / vessel.MassKg); }
        if (pushed > 0) turning = Vec3d.Cross(orientation.Rotate(lift / pushed + ballast), up) * (body.GravitationalParameter / position.LengthSquared / (Gyration(vessel) * (1 + WaterCarried)));
        if (craft.SettleTicks == 1 && topple.Length < Nudge) topple += Vec3d.Cross(up, Math.Abs(up.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized() * Nudge;
        topple = (topple + turning * dt) * Math.Exp(-dt / StillTime); topple -= up * Vec3d.Dot(topple, up); double rate = topple.Length, sunk = level + (wanted - level) * (1 - Math.Exp(-dt / SinkTime));

        if (rate < Still && turning.Length < Still && Math.Abs(wanted - level) < .01 && clear && craft.SettleTicks > FloatAtLeast || craft.SettleTicks > FloatAtMost) { craft.Settled = true; craft.Topple = Vec3d.Zero; rate = 0; sunk = wanted; }
        if (rate > 0) { orientation = (QuatD.FromAxisAngle(topple / rate, rate * dt) * orientation).Normalized(); Controller.SetAttitude(vessel, orientation, Vec3d.Zero); }
        Controller.SetGroundContactPoints(vessel, [center + orientation.Conjugate().Rotate(up) * sunk]);
        if (!craft.Settled) craft.Topple = body.Rotation?.ToBodyFixed(topple, time) ?? topple;
    }

    /// <summary>Two hulls that lie in the water do not reach into each other: the one that still moves makes room.</summary>
    /// <returns>Whether nothing is in its way.</returns>
    private bool GiveWay(FlightCraft craft)
    {
        var vessel = craft.Vessel; double time = Clock.CurrentSeconds, deepest = 0; Vec3d here = vessel.ParentRelativeState(time).Position, up = here.Normalized(), way = Vec3d.Zero; bool first = true;
        Vec3d any = Vec3d.Cross(up, Math.Abs(up.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized();
        foreach (var other in _crafts)
        {
            if (other == craft) { first = false; continue; }
            if (other.Vessel.Mode != VesselMode.Landed || other.Vessel.Parent != vessel.Parent || (here - other.Vessel.ParentRelativeState(time).Position).Length > ReachOf(craft) + ReachOf(other)) continue;
            var (one, two) = Place(craft, other, Vec3d.Zero); _contacts.Clear(); HullShape.Meet(one, two, 0, _contacts); if (_contacts.Count == 0) continue;
            // They part where their long axes come closest. Exactly above each other one goes this way and one that.
            Vec3d gap = Between(Keel(craft, one, up), Keel(other, two, up)); if (gap.Length < .01) gap = any * (first ? -1 : 1);
            double depth = _contacts.Max(c => c.Depth); way += gap.Normalized() * depth; deepest = Math.Max(deepest, depth);
        }
        if (deepest < .005) return true; if (way.Length < 1e-9) way = any;
        Vec3d step = way.Normalized() * Math.Min(deepest, DriftSpeed * TickSeconds), to = here + step;
        if (IsOpenWater(vessel.Parent, (vessel.Parent.Rotation?.ToBodyFixed(to, time) ?? to).Normalized())) Controller.Drift(vessel, step);
        return false;
    }
    /// <summary>The axis of a hull seen from above: its middle, and from there to its end.</summary>
    private static (Vec3d Middle, Vec3d Half) Keel(FlightCraft craft, in HullShape.Placed hull, Vec3d up)
    {
        Vec3d Flat(in Vec3d v) => v - up * Vec3d.Dot(v, up); return (Flat(hull.Middle), Flat(hull.Turn.Rotate(Vec3d.UnitY)) * (craft.Loadout.HeightMeters / 2));
    }
    /// <summary>From the second line to the first, where they are closest.</summary>
    private static Vec3d Between((Vec3d Middle, Vec3d Half) a, (Vec3d Middle, Vec3d Half) b)
    {
        static double Nearest(in Vec3d point, (Vec3d Middle, Vec3d Half) line) => line.Half.LengthSquared < 1e-9 ? 0 : Math.Clamp(Vec3d.Dot(point - line.Middle, line.Half) / line.Half.LengthSquared, -1, 1);
        Vec3d p = a.Middle, q = b.Middle; for (int i = 0; i < 12; i++) { q = b.Middle + b.Half * Nearest(p, b); p = a.Middle + a.Half * Nearest(q, a); } return p - q;
    }

    /// <summary>From the surface to the bottom, metres.</summary>
    private static double Depth(CelestialBody body, Vec3d direction) => (body.SeaLevelAltitude ?? 0) - (body.Terrain?.HeightAt(direction) ?? 0) - body.Craters.Sum(c => CraterProfile.Evaluate(c, direction, body.Radius));
}
