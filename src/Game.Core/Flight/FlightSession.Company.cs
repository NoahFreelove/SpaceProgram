using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

// Other craft close by: both are simulated tick by tick while they could touch, and when they do, they push and break
// each other by the rules of the ground.
public sealed partial class FlightSession
{
    /// <summary>What two craft have to do with each other for the moment. Saved, so that a reload changes nothing.</summary>
    /// <param name="Clearance">They came apart from one another and pass through each other until this far apart, metres. Zero otherwise.</param>
    /// <param name="PortA">Ports that have caught each other but are not locked yet.</param>
    /// <param name="TouchedAt">Tick at which they last knocked against each other.</param>
    private sealed record Company(string A, string B, double Clearance = 0, string? PortA = null, string? PortB = null, long TouchedAt = long.MinValue / 2)
    { internal bool Between(string a, string b) => (A == a && B == b) || (A == b && B == a); }
    private readonly List<Company> _company = [];

    /// <summary>Craft further apart than this are left to their orbits, metres.</summary>
    private const double Vicinity = 10000;
    /// <summary>Two craft that could touch within this many seconds are both simulated; past the second number they coast again.</summary>
    private const double Notice = 5, Relief = 20;
    /// <summary>Separated stages get this far out of each other's way before they can collide.</summary>
    private const double StagingClearance = 20, UndockingClearance = .6;
    /// <summary>Share of the approach speed given back by a hard bump, and grip between two hulls.</summary>
    private const double Bounce = .15, Grip = .3;
    private string _beside = "";

    private Company? CompanyOf(FlightCraft a, FlightCraft b) { foreach (var c in _company) if (c.Between(a.VesselName, b.VesselName)) return c; return null; }
    private void Note(Company c) { _company.RemoveAll(x => x.Between(c.A, c.B)); _company.Add(c); }
    private void Untangle(FlightCraft a, FlightCraft b, double clearance) => Note(new(a.VesselName, b.VesselName, clearance));

    // ---- how close, how soon -------------------------------------------

    /// <summary>Ticks that can safely go by before another craft could touch the active one.</summary>
    private long Room(long wanted)
    {
        if (_crafts.Count < 2 || Bodies.NBodyWindows.Count > 0) return long.MaxValue;
        double soonest = double.PositiveInfinity;
        foreach (var other in _crafts)
        {
            if (other == Active || (other.IsDebris && wanted > PhysicsWarpLimit)) continue;
            double seconds = wanted > FollowedWarp && _ahead.TryGetValue(other.VesselName, out double at)
                ? Math.Max(0, at - Clock.CurrentSeconds) / 2 : TimeApart(Active, other, wanted * TickSeconds);
            if (seconds < soonest) { soonest = seconds; _beside = other.VesselName; }
        }
        return soonest * 50 < long.MaxValue / 2 ? (long)(soonest * 50) : long.MaxValue;
    }

    /// <summary>Up to this warp a tick is short enough to see another craft coming by looking; above it their orbits have to tell.</summary>
    private const long FollowedWarp = 100;
    /// <summary>The clock stops this many seconds before another craft crosses the path at more than the speed after it, m/s.</summary>
    private const double Warning = 60, Hurry = 30;
    /// <summary>When the others next come within reach, clock seconds; infinite if not soon. Only for those whose way is known.</summary>
    private readonly Dictionary<string, double> _ahead = [];
    private (string Craft, double At) _told = ("", double.NaN);

    /// <summary>Looks along the orbits for craft about to cross the path of the active one. Returns the ticks that may go by before a warning is due,
    /// and gives the warning when it is: once for each crossing, with time left to get out of the way.</summary>
    private long LookAhead(long wanted)
    {
        _ahead.Clear(); double now = Clock.CurrentSeconds, soonest = double.PositiveInfinity, until = now + wanted * TickSeconds + Warning + 2 * Notice;
        if (_crafts.Count < 2 || Bodies.NBodyWindows.Count > 0 || wanted == 1 && Clock.TickCount % 50 != 0) return long.MaxValue;
        if (Crossing.Of(Vessel, now) is not { } own) return long.MaxValue;
        foreach (var other in _crafts)
        {
            if (other == Active || other.Vessel.Parent != Vessel.Parent || other.IsDebris && wanted > PhysicsWarpLimit) continue;
            if (CompanyOf(Active, other) is { } c && (c.PortA is not null || !Apart(Active, other, c.Clearance))) continue;
            if (other.Vessel.Mode == VesselMode.Landed && Vessel.Mode == VesselMode.Landed || Crossing.Of(other.Vessel, now) is not { } its) continue;
            var next = Crossing.Next(own, its, Vessel.Parent.GravitationalParameter, RoomBetween(Active, other) + 1, now, until);
            string name = other.VesselName; _ahead[name] = next?.At ?? double.PositiveInfinity;
            if (next is not { } meeting || meeting.Speed < Hurry || _told.Craft == name && Math.Abs(meeting.At - _told.At) < 1) continue;
            double left = meeting.At - now; if (left > Warning + Notice) { soonest = Math.Min(soonest, left - Warning); continue; }
            _told = (name, meeting.At); RequestedWarp = 1;
            Raise(FlightEventKind.Message, Active.VesselName,
                $"{name} crosses your path in {left:0} s at {meeting.Speed:N0} m/s. Speed up or slow down a little and it will miss", left, name);
            return 1;
        }
        return soonest * 50 < long.MaxValue / 2 ? (long)(soonest * 50) : long.MaxValue;
    }

    /// <summary>Seconds in which two craft cannot get more than half way to each other, whatever their orbits do; infinite for those that will miss.</summary>
    private double TimeApart(FlightCraft a, FlightCraft b, double window)
    {
        Vessel one = a.Vessel, two = b.Vessel; const double never = double.PositiveInfinity;
        if (one.Parent != two.Parent || (one.Mode == VesselMode.Landed && two.Mode == VesselMode.Landed) || CompanyOf(a, b) is { Clearance: > 0 }) return never;
        double time = Clock.CurrentSeconds; var p = one.ParentRelativeState(time); var q = two.ParentRelativeState(time);
        Vec3d gap = q.Position - p.Position, drift = q.Velocity - p.Velocity; double distance = gap.Length, speed = drift.Length;
        window = Math.Min(window, 100); if (distance > Vicinity + speed * window) return never;
        double hulls = ReachOf(a) + ReachOf(b), free = distance - hulls; if (free <= 0) return 0;
        // Gravity bends the two paths apart from each other a little; the ground does so by all of its pull.
        double r = p.Position.Length, pull = one.Parent.GravitationalParameter / (r * r);
        if (one.Mode != VesselMode.Landed && two.Mode != VesselMode.Landed) pull *= 3 * distance / r;
        if (speed < 20) return pull > 0 ? (Math.Sqrt(speed * speed + pull * free) - speed) / pull : speed > 0 ? free / 2 / speed : never;
        double meet = Math.Max(0, -Vec3d.Dot(gap, drift) / (speed * speed)); if (meet > 1.5 * window + Relief) return never;
        return (gap + drift * meet).Length > hulls + 20 + .5 * pull * meet * meet ? never : Math.Max(0, meet - hulls / speed) / 2;
    }
    /// <summary>Distance between two craft at which their hulls could touch, whichever way they are turned.</summary>
    internal double RoomBetween(FlightCraft a, FlightCraft b) => ReachOf(a) + ReachOf(b);
    private static double ReachOf(FlightCraft craft)
    { var hull = craft.Loadout.Hull(craft.GearDeployed); return hull.Radius + (hull.Middle - craft.Vessel.CenterOfMass).Length; }

    /// <summary>Takes whatever could touch the active craft off its rails, and lets go of what no longer can.</summary>
    private void Gather()
    {
        if (_crafts.Count < 2 || Bodies.NBodyWindows.Count > 0) return;
        foreach (var other in _crafts)
        {
            if (other == Active || other.Vessel.Mode == VesselMode.Landed) continue; bool free = other.Vessel.Mode == VesselMode.Rails;
            if (free && TimeApart(Active, other, Notice) < Notice) Controller.SwitchToPhysics(other.Vessel);
            else if (!free && Clock.TickCount % 50 == 0 && PressureAtm(other.Vessel) <= 0 && TimeApart(Active, other, Relief) > Relief
                && CompanyOf(Active, other) is null) LetCoast(other);
        }
    }
    private void LetCoast(FlightCraft craft)
    {
        try { Quiet(craft); Controller.SwitchToRails(craft.Vessel); } catch (InvalidOperationException) { }   // falling, or too low: it stays where it is
    }

    /// <summary>A craft nobody is flying stops turning if it has the wheels for it: a visitor needs a door that holds still.</summary>
    private void KeepStill(FlightCraft craft, double dt)
    {
        var vessel = craft.Vessel; var loadout = craft.Loadout; double wheel = 0;
        if (vessel.Inertia is not { } inertia || !craft.HasControl || craft.Condition == HullCondition.Destroyed || IsHeld(craft) || PressureAtm(vessel) > 0)
        { vessel.ControlTorque = Vec3d.Zero; return; }
        if (loadout.ChargeJoules > 0) foreach (int i in loadout.WheelParts) if (!loadout.Status[i].Broken) wheel += loadout.Parts[i].Definition.Wheel!.TorqueNewtonMeters;
        vessel.ControlTorque = AttitudeControl.Torque(Vec3d.Zero, vessel.AngularVelocityBody, inertia, new(wheel, wheel, wheel), dt);
    }
    private bool IsHeld(FlightCraft craft) { foreach (var c in _company) if (c.PortA is not null
        && (c.A == craft.VesselName || c.B == craft.VesselName)) return true; return false; }

    // ---- touching ------------------------------------------------------

    private readonly List<HullContact> _contacts = [], _near = [];
    /// <summary>A gap this small may close within a step, metres.</summary>
    private const double NearlyTouching = .01;

    /// <summary>After a step: ports pull, hulls push.</summary>
    private void Mingle(double dt)
    {
        if (_company.Count > 0) _company.RemoveAll(c => _crafts.All(x => x.VesselName != c.A) || _crafts.All(x => x.VesselName != c.B)
            || (c.Clearance <= 0 && c.PortA is null && Clock.TickCount - c.TouchedAt > 250));
        if (_crafts.Count < 2 || Bodies.NBodyWindows.Count > 0) return;
        for (int i = 0; i < _crafts.Count; i++)
            for (int j = i + 1; j < _crafts.Count; j++)
            {
                FlightCraft a = _crafts[i], b = _crafts[j]; if (b == Active) (a, b) = (b, a);
                if ((a.IsDebris && b.IsDebris) || a.Vessel.Parent != b.Vessel.Parent) continue;
                if (CompanyOf(a, b) is { Clearance: > 0 } parting) { if (!Apart(a, b, parting.Clearance)) continue; _company.Remove(parting); }
                if (a.Vessel.Mode == VesselMode.Rails || b.Vessel.Mode == VesselMode.Rails
                    || (a.Vessel.Mode == VesselMode.Landed && b.Vessel.Mode == VesselMode.Landed)) continue;
                if (a == Active && Attract(a, b, dt)) { if (!_crafts.Contains(b)) return; continue; }
                if (a.Vessel.Mode == VesselMode.Landed) (a, b) = (b, a);
                Bump(a, b, dt);
            }
        ComeToRest();
    }

    /// <summary>Both hulls around the second one's centre of mass, the first moved by a vector.</summary>
    private (HullShape.Placed A, HullShape.Placed B) Place(FlightCraft a, FlightCraft b, in Vec3d moved)
    {
        double time = Clock.CurrentSeconds; Vessel one = a.Vessel, two = b.Vessel;
        QuatD turnA = one.ParentRelativeAttitude(time).Orientation, turnB = two.ParentRelativeAttitude(time).Orientation;
        Vec3d gap = one.ParentRelativeState(time).Position - two.ParentRelativeState(time).Position;
        return (new(a.Loadout.Hull(a.GearDeployed), gap + moved - turnA.Rotate(one.CenterOfMass), turnA),
            new(b.Loadout.Hull(b.GearDeployed), -turnB.Rotate(two.CenterOfMass), turnB));
    }

    private bool Apart(FlightCraft a, FlightCraft b, double clearance)
    {
        var (one, two) = Place(a, b, Vec3d.Zero); if ((one.Middle - two.Middle).Length > one.Hull.Radius + two.Hull.Radius + clearance) return true;
        if (clearance > 2) return false;
        _contacts.Clear(); HullShape.Meet(one, two, clearance, _contacts); return _contacts.Count == 0;
    }

    /// <summary>Craft that are already inside each other when they first meet (two launches from one pad) are left to sort themselves out.
    /// Only a launch asks for this: a save that was written in flight has everything in it that there was to note.</summary>
    internal void NoteOverlaps()
    {
        for (int i = 0; i < _crafts.Count; i++)
            for (int j = i + 1; j < _crafts.Count; j++)
                if (!(_crafts[i].IsDebris && _crafts[j].IsDebris) && _crafts[i].Vessel.Parent == _crafts[j].Vessel.Parent && CompanyOf(_crafts[i], _crafts[j]) is null
                    && !Apart(_crafts[i], _crafts[j], 0) && _contacts.Any(c => c.Depth > .05)) Untangle(_crafts[i], _crafts[j], UndockingClearance);
    }

    /// <param name="a">In free flight; <paramref name="b"/> may stand on the ground.</param>
    private void Bump(FlightCraft a, FlightCraft b, double dt)
    {
        double time = Clock.CurrentSeconds; Vessel one = a.Vessel, two = b.Vessel; var p = one.ParentRelativeState(time); var q = two.ParentRelativeState(time);
        Vec3d drift = p.Velocity - q.Velocity; double travel = drift.Length * dt;
        if ((p.Position - q.Position).Length > ReachOf(a) + ReachOf(b) + travel) return;
        // Look along the way they came as well as where they are now, or a fast one would be through before anybody looked.
        int steps = Math.Clamp((int)Math.Ceiling(travel / .05), 1, 128); double back = 0; _contacts.Clear();
        for (int k = 1; k <= steps && _contacts.Count == 0; k++)
        { back = dt * (1 - (double)k / steps); var (hullA, hullB) = Place(a, b, drift * -back); HullShape.Meet(hullA, hullB, 0, _contacts); }
        if (_contacts.Count == 0) return;
        Vessel? free = two.Mode == VesselMode.Physics ? two : null; if (back > 0) Controller.MoveApart(one, free, drift * -back);
        // What is about to touch counts too, or a craft would rock from one edge of a flat bottom to the other for ever.
        var (nearA, nearB) = Place(a, b, Vec3d.Zero); _near.Clear(); HullShape.Meet(nearA, nearB, NearlyTouching, _near); if (_near.Count == 0) _near.AddRange(_contacts);
        Vec3d here = two.ParentRelativeState(time).Position, arm = one.ParentRelativeState(time).Position - here; double hardest = 0;
        HullContact worst = _contacts[0], deepest = _contacts[0];
        Vec3d Slip(in HullContact c) => one.PhysicsVelocity + Spin(one, c.Point - arm) - (free?.PhysicsVelocity ?? q.Velocity) - (free is null ? Vec3d.Zero
            : Spin(free, c.Point));
        foreach (var c in _contacts)
        {
            Vec3d slip = Slip(c); double speed = Vec3d.Dot(slip, c.Normal); if (c.Depth > deepest.Depth) deepest = c;
            if (speed < 0) { double hit = -speed + Grip * (slip - c.Normal * speed).Length; if (hit > hardest) { hardest = hit; worst = c; } }
        }
        // Every round corrects what the others did, back as well as forth, so that together they neither pull nor add speed.
        var wanted = new double[_near.Count]; var pushed = new double[wanted.Length]; var held = new Vec3d[wanted.Length];
        for (int i = 0; i < wanted.Length; i++)
        { var c = _near[i]; double speed = Vec3d.Dot(Slip(c), c.Normal); wanted[i] = c.Depth < 0 ? c.Depth / dt : speed < -.5 ? -Bounce * speed : 0; }
        for (int round = 0; round < 12; round++)
            for (int i = 0; i < wanted.Length; i++)
            {
                var c = _near[i]; Vec3d slip = Slip(c); double push = Math.Max(0, pushed[i] + (wanted[i] - Vec3d.Dot(slip, c.Normal)) / Give(one, free, c.Point - arm, c.Point, c.Normal)), change = push - pushed[i];
                pushed[i] = push; if (change != 0) Controller.Push(one, free, c.Normal * change, here + c.Point);
                slip = Slip(c); Vec3d along = slip - c.Normal * Vec3d.Dot(slip, c.Normal); if (push <= 0 && held[i] == Vec3d.Zero || along.Length < 1e-9) continue;
                Vec3d way = along.Normalized(), hold = held[i] - way * (along.Length / Give(one, free, c.Point - arm, c.Point, way)); if (hold.Length > Grip * push) hold *= Grip * push / hold.Length;
                Controller.Push(one, free, hold - held[i], here + c.Point); held[i] = hold;
            }
        if (deepest.Depth > .002) Controller.MoveApart(one, free, deepest.Normal * (deepest.Depth - .002));

        // Lying against each other is not a collision, nor is the weight of one that lies on the ground; only the first knock is.
        double weight = free is null ? 1.5 * dt * one.Parent.GravitationalParameter / p.Position.LengthSquared : 0; if (free is null) Knock(a, hardest);
        if (hardest > .1 + weight && !JustBumped(CompanyOf(a, b)))
        {
            Note(new(a.VesselName, b.VesselName, TouchedAt: Clock.TickCount));
            var (subject, other) = b == Active ? (b, a) : (a, b);
            Raise(FlightEventKind.Collision, subject.VesselName, hardest > 3 ? $"Hit {other.VesselName} at {hardest:N1} m/s"
                : $"Bumped into {other.VesselName} at {hardest:N1} m/s", hardest, other.VesselName);
        }
        // Each takes it as if it had run into a wall at its own speed, seen from the middle of the two.
        double all = one.MassKg + two.MassKg; double mine = hardest * two.MassKg / all, theirs = hardest * one.MassKg / all;
        CrushAt(a, worst.Part, worst.Point - arm, free is null ? hardest : mine); CrushAt(b, worst.Other, worst.Point, theirs);
    }

    private bool JustBumped(Company? c) => c is not null && Clock.TickCount - c.TouchedAt <= 50;

    /// <summary>Velocity that a craft's rotation gives a point at some distance from its centre of mass.</summary>
    private static Vec3d Spin(Vessel v, in Vec3d arm) => Vec3d.Cross(v.Orientation.Rotate(v.AngularVelocityBody), arm);
    private static Vec3d Turn(Vessel v, in Vec3d twist) => v.Inertia is { } i ? v.Orientation.Rotate(i.Solve(v.Orientation.Conjugate().Rotate(twist)))
        : Vec3d.Zero;

    /// <summary>Speed that an impulse of one newton second at a point makes between two craft, in its own direction.</summary>
    private static double Give(Vessel a, Vessel? b, in Vec3d armA, in Vec3d armB, in Vec3d way)
    {
        double give = 1 / a.MassKg + Vec3d.Dot(way, Vec3d.Cross(Turn(a, Vec3d.Cross(armA, way)), armA));
        return b is null ? give : give + 1 / b.MassKg + Vec3d.Dot(way, Vec3d.Cross(Turn(b, Vec3d.Cross(armB, way)), armB));
    }

    /// <summary>Breaks what was hit and, if that was not enough, what is behind it.</summary>
    private void CrushAt(FlightCraft craft, int part, in Vec3d arm, double speed)
    {
        if (speed < 1) return;
        var vessel = craft.Vessel; var loadout = craft.Loadout;
        Vec3d at = vessel.CenterOfMass + vessel.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation.Conjugate().Rotate(arm);
        var order = new double[loadout.Parts.Count];
        foreach (var p in loadout.Parts)
        {
            double h = PartDimensions.Height(p.Definition); Vec3d axis = p.Pose.Orientation.Rotate(Vec3d.UnitY), gap = at - p.Pose.Position;
            order[p.Index] = p.Index == part ? -1 : (gap - axis * Math.Clamp(Vec3d.Dot(gap, axis), 0, h)).Length;
        }
        Crush(craft, speed, order, 1);
    }
}
