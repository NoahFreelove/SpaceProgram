using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

/// <summary>One docking port looking at another: everything a pilot needs for the last hundred metres.</summary>
/// <param name="PortId">The port of the craft being flown.</param>
/// <param name="OtherPortId">The port it is meant for.</param>
/// <param name="Ahead">Metres from face to face along the way the own port looks; negative when it has been passed.</param>
/// <param name="Right">Offset of the other face as seen looking out of the own port, metres.</param>
/// <param name="Up">The same, upwards.</param>
/// <param name="TiltRight">How far the other port looks past the own one instead of straight at it, radians to the right.</param>
/// <param name="TiltUp">The same, upwards.</param>
/// <param name="Roll">Turn to the nearest square fit, radians in (-π/4, π/4]; any roll holds, a square one looks better.</param>
/// <param name="Closing">Speed along the port's axis, m/s; positive while getting nearer.</param>
/// <param name="DriftRight">Own sideways speed relative to the other port, m/s.</param>
/// <param name="Reach">Distance at which the ports catch each other, metres.</param>
/// <param name="CaptureSpeed">Fastest closing speed at which they do, m/s.</param>
/// <param name="Held">They have caught each other and are pulling in.</param>
public sealed record DockingReadout(string PortId, string Craft, string OtherPortId, double Ahead, double Right, double Up, double TiltRight, double TiltUp,
    double Roll,
    double Closing, double DriftRight, double DriftUp, double Reach, double CaptureSpeed, bool Held)
{
    public double Offset => Math.Sqrt(Right * Right + Up * Up);
    public double Tilt => Math.Sqrt(TiltRight * TiltRight + TiltUp * TiltUp);
    public double Drift => Math.Sqrt(DriftRight * DriftRight + DriftUp * DriftUp);
    public bool OnLine => Offset <= Reach;
    public bool Square => Tilt <= FlightSession.CaptureAngle;
    public bool Slow => Math.Sqrt(Closing * Closing + Drift * Drift) <= CaptureSpeed;
}

/// <summary>What can be pumped from one docked craft to another.</summary>
public enum StoreKind { Propellant, Monopropellant }

/// <summary>A pump at work between two sections of a docked craft.</summary>
/// <param name="From">Index into <see cref="CraftAssembly.Sections"/>.</param>
/// <param name="MovedKg">So far.</param>
public sealed record StoreTransfer(StoreKind Kind, int From, int To, double MovedKg = 0);

// Docking: ports that come close, slow and square enough catch each other, pull themselves together and lock. From then on
// the two are one craft with one mass and one name, that of the craft that was being flown, until somebody lets go.
public sealed partial class FlightSession
{
    /// <summary>Ports further out of line than this do not catch, radians.</summary>
    public const double CaptureAngle = 10 * Math.PI / 180;
    /// <summary>Stiffness of the magnets as the rate at which they would swing, rad/s; damped so that nothing does.</summary>
    private const double Magnet = 2.5;
    /// <summary>Caught ports lock within this gap, tilt and speed.</summary>
    private const double LockGap = .01, LockTilt = .009, LockSpeed = .04;
    /// <summary>Speed at which released ports push each other away, m/s.</summary>
    private const double Farewell = .25;
    /// <summary>Pumping rates, kg/s.</summary>
    public const double PropellantRate = 25, MonopropellantRate = 2.5;

    private string? _port, _targetPort;

    // ---- choosing ports ------------------------------------------------

    /// <summary>Free, working docking ports of a craft.</summary>
    public static IReadOnlyList<InstalledPart> FreePorts(FlightCraft craft) =>
        craft.Loadout.Parts.Where(p => p.Definition.Docking is not null && !craft.Loadout.Status[p.Index].Broken
            && craft.Loadout.Assembly.JointAt(p.Id) is null && craft.Loadout.Assembly.FaceOf(p.Index) is not null).ToArray();

    /// <summary>The craft that is targeted, or null when the target is a world or nothing.</summary>
    public FlightCraft? TargetCraft => Target is null ? null : _crafts.FirstOrDefault(c => c != Active && c.VesselName == Target);

    /// <summary>Port of the active craft to dock with. Chosen for the pilot until set; null when none fits.</summary>
    public string? DockingPort { get => PortPair()?.Mine.Id; set { _port = value; } }
    /// <summary>Port of the targeted craft to dock to.</summary>
    public string? TargetPort { get => PortPair()?.Theirs.Id; set { _targetPort = value; } }

    /// <summary>Selects a craft and, if given, one of its ports.</summary>
    public void SelectTarget(string? name, string? port = null) { Target = name; _targetPort = port; }

    /// <summary>Moves on to the next port of the target that something aboard fits. False when there is only one, or none.</summary>
    public bool NextTargetPort()
    {
        if (TargetCraft is not { } other || PortPair() is not { } now) return false;
        var sizes = FreePorts(Active).Select(p => p.Definition.Top).ToHashSet();
        var all = FreePorts(other).Where(p => sizes.Contains(p.Definition.Top)).ToArray(); if (all.Length < 2) return false;
        var next = all[(Array.FindIndex(all, p => p.Id == now.Theirs.Id) + 1) % all.Length]; _targetPort = next.Id;
        if (next.Definition.Top != now.Mine.Definition.Top) _port = null;
        return true;
    }

    /// <summary>The two ports in question: what the pilot chose where it still makes sense, otherwise the pair that already looks at each other best.</summary>
    private (InstalledPart Mine, InstalledPart Theirs)? PortPair()
    {
        if (TargetCraft is not { } other || other.Vessel.Parent != Vessel.Parent) return null;
        var mine = FreePorts(Active); var theirs = mine.Count == 0 ? [] : FreePorts(other); if (theirs.Count == 0) return null;
        if (mine.Any(p => p.Id == _port)) mine = mine.Where(p => p.Id == _port).ToArray(); else _port = null;
        if (theirs.Any(p => p.Id == _targetPort)) theirs = theirs.Where(p => p.Id == _targetPort).ToArray(); else _targetPort = null;
        (InstalledPart, InstalledPart)? best = null; double least = double.PositiveInfinity;
        foreach (var m in mine) foreach (var t in theirs)
        {
            if (m.Definition.Top != t.Definition.Top) continue;
            var (a, b) = Faces(Active, m.Index, other, t.Index); Vec3d gap = b.Position - a.Position; double far = gap.Length;
            Vec3d way = far > 1e-6 ? gap / far : a.Axis;
            // A port in the nose is flown by the nose; any other one has to be a good deal handier.
            double cost = far * (3 + Vec3d.Dot(b.Axis, way)) + (Active.Loadout.Assembly.FaceOf(m.Index)!.Value.Axis.Y > .9 ? 0 : 5 + far);
            if (cost < least) { least = cost; best = (m, t); }
        }
        // The choice sticks: a port that changed under way would send the pilot after another one.
        if (best is { } made) { _port = made.Item1.Id; _targetPort = made.Item2.Id; }
        return best;
    }

    /// <summary>Two faces around the first craft's centre of mass, inertial axes.</summary>
    private (DockFace Mine, DockFace Theirs) Faces(FlightCraft a, int port, FlightCraft b, int other)
    {
        double time = Clock.CurrentSeconds; Vec3d gap = b.Vessel.ParentRelativeState(time).Position - a.Vessel.ParentRelativeState(time).Position;
        return (World(a, port, Vec3d.Zero), World(b, other, gap));
        DockFace World(FlightCraft c, int part, in Vec3d center)
        {
            var face = c.Loadout.Assembly.FaceOf(part)!.Value; QuatD turn = c.Vessel.ParentRelativeAttitude(time).Orientation;
            return new(center + turn.Rotate(face.Position - c.Vessel.CenterOfMass), turn.Rotate(face.Axis), turn.Rotate(face.Up));
        }
    }

    /// <summary>Up as seen looking out of a port, craft axes: the belly of a craft docking nose first, its nose for a port on its side.</summary>
    private static Vec3d PortUp(in Vec3d axis) => Math.Abs(axis.Y) > .7 ? (Vec3d.UnitZ - axis * axis.Z).Normalized()
        : (Vec3d.UnitY - axis * axis.Y).Normalized();

    /// <summary>Turns a thruster command given looking out of the chosen docking port (right, forward, up) into craft axes.
    /// For a port in the nose, or without one, nothing changes.</summary>
    public Vec3d FromPort(in Vec3d command)
    {
        if (Telemetry.Docking is not { } d || !Active.Loadout.Has(d.PortId)
            || Active.Loadout.Assembly.FaceOf(Active.Loadout[d.PortId].Index) is not { } face) return command;
        Vec3d up = PortUp(face.Axis); return Vec3d.Cross(face.Axis, up) * command.X + face.Axis * command.Y + up * command.Z;
    }

    private DockingReadout? Dockings()
    {
        if (PortPair() is not { } pair || TargetCraft is not { } other) return null;
        var (mine, theirs) = Faces(Active, pair.Mine.Index, other, pair.Theirs.Index); Vec3d gap = theirs.Position - mine.Position;
        if (gap.LengthSquared > Vicinity * Vicinity) return null;
        double time = Clock.CurrentSeconds; QuatD turn = Vessel.ParentRelativeAttitude(time).Orientation;
        Vec3d up = turn.Rotate(PortUp(Active.Loadout.Assembly.FaceOf(pair.Mine.Index)!.Value.Axis)), right = Vec3d.Cross(mine.Axis, up);
        Vec3d drift = Vessel.ParentRelativeState(time).Velocity
            + Spin(Vessel, mine.Position) - other.Vessel.ParentRelativeState(time).Velocity - Spin(other.Vessel,
            theirs.Position - (other.Vessel.ParentRelativeState(time).Position - Vessel.ParentRelativeState(time).Position));
        Vec3d look = -theirs.Axis;
        double off = Math.Acos(Math.Clamp(Vec3d.Dot(look, mine.Axis), -1, 1)), x = Vec3d.Dot(look, right), y = Vec3d.Dot(look, up),
            flat = Math.Sqrt(x * x + y * y);
        double roll = CraftAssembly.RollBetween(mine, theirs, QuatD.Identity); roll -= Math.Round(roll / (Math.PI / 2)) * (Math.PI / 2);
        return new(pair.Mine.Id, other.VesselName, pair.Theirs.Id, Vec3d.Dot(gap, mine.Axis), Vec3d.Dot(gap, right), Vec3d.Dot(gap, up), flat > 1e-9
            ? off * x / flat : off, flat > 1e-9 ? off * y / flat : 0, roll,
            Vec3d.Dot(drift, mine.Axis), Vec3d.Dot(drift, right), Vec3d.Dot(drift, up),
                Math.Min(pair.Mine.Definition.Docking!.ReachMeters, pair.Theirs.Definition.Docking!.ReachMeters),
            Math.Min(pair.Mine.Definition.Docking!.CaptureSpeed, pair.Theirs.Definition.Docking!.CaptureSpeed), CompanyOf(Active, other) is
            { PortA: not null });
    }

    /// <summary>Attitude that puts the chosen port face to face with the other one, turned to the nearest square fit.</summary>
    private QuatD? DockingAttitude()
    {
        if (PortPair() is not { } pair || TargetCraft is not { } other) return null;
        var (mine, theirs) = Faces(Active, pair.Mine.Index, other, pair.Theirs.Index);
        QuatD now = Vessel.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation;
        QuatD facing = QuatD.FromToRotation(mine.Axis, -theirs.Axis); var turned = new DockFace(mine.Position, -theirs.Axis, facing.Rotate(mine.Up));
        double roll = CraftAssembly.RollBetween(turned, theirs, QuatD.Identity); roll -= Math.Round(roll / (Math.PI / 2)) * (Math.PI / 2);
        return (QuatD.FromAxisAngle(turned.Axis, roll) * facing * now).Normalized();
    }

    // ---- catching and locking ------------------------------------------

    /// <summary>Lets ports that are near, slow and square catch each other, and pulls those that have together. True while they hold.</summary>
    private bool Attract(FlightCraft host, FlightCraft guest, double dt)
    {
        if (host.Condition == HullCondition.Destroyed || guest.Condition == HullCondition.Destroyed || host.Vessel.Mode != VesselMode.Physics
            || guest.Vessel.Mode != VesselMode.Physics) return false;
        if (host.Vessel.Inertia is null || guest.Vessel.Inertia is null) return false;
        var known = CompanyOf(host, guest); bool held = known?.PortA is not null; string? mine = null, theirs = null; DockFace a = default, b = default;
        DockingSpec spec = null!;
        if (held)
        {
            (mine, theirs) = known!.A == host.VesselName ? (known.PortA, known.PortB) : (known.PortB, known.PortA);
            (a, b) = Faces(host, host.Loadout[mine!].Index, guest, guest.Loadout[theirs!].Index); spec = host.Loadout[mine!].Definition.Docking!;
            if ((b.Position - a.Position).Length > 1.7 * spec.ReachMeters || Vec3d.Dot(a.Axis, -b.Axis) < Math.Cos(2.2 * CaptureAngle))
            { _company.Remove(known); Raise(FlightEventKind.Message, host.VesselName, "The ports have let go"); return false; }
        }
        else
        {
            // Ports that were rammed bounce off before they can take hold.
            if (JustBumped(known) || (host.Vessel.PhysicsPosition - guest.Vessel.PhysicsPosition).Length > ReachOf(host) + ReachOf(guest) + 2) return false;
            foreach (var m in FreePorts(host)) foreach (var t in FreePorts(guest))
            {
                if (mine is not null || m.Definition.Top != t.Definition.Top) continue;
                (a, b) = Faces(host, m.Index, guest, t.Index); Vec3d gap = b.Position - a.Position;
                double ahead = Vec3d.Dot(gap, a.Axis), reach = Math.Min(m.Definition.Docking!.ReachMeters, t.Definition.Docking!.ReachMeters);
                if (ahead > reach || ahead < -.1 || (gap - a.Axis * ahead).Length > reach || Vec3d.Dot(a.Axis, -b.Axis) < Math.Cos(CaptureAngle)) continue;
                Vec3d drift = PointSpeed(guest, host, b.Position); Vec3d turning = Whirl(guest.Vessel) - Whirl(host.Vessel);
                if (drift.Length > Math.Min(m.Definition.Docking.CaptureSpeed, t.Definition.Docking.CaptureSpeed) || turning.Length > .2) continue;
                (mine, theirs, spec) = (m.Id, t.Id, m.Definition.Docking);
            }
            if (mine is null) return false;
            Note(new(host.VesselName, guest.VesselName, 0, mine, theirs, Clock.TickCount));
            (a, b) = Faces(host, host.Loadout[mine].Index, guest, guest.Loadout[theirs!].Index);
            if (host == Active) { RequestedWarp = 1; Controls.Throttle = 0; }
            Raise(FlightEventKind.PortsCaught, host.VesselName, $"The ports have caught {guest.VesselName}", PointSpeed(guest, host, b.Position).Length,
                guest.VesselName);
        }

        double roll = CraftAssembly.RollBetween(a, b, QuatD.Identity), square = Math.Round(roll / (Math.PI / 2)) * (Math.PI / 2),
            twist = Math.Abs(roll - square) < Math.PI / 12 ? square - roll : 0;
        Vec3d pull = b.Position - a.Position, slip = PointSpeed(guest, host, (a.Position + b.Position) / 2), spin = Whirl(guest.Vessel) - Whirl(host.Vessel);
        Vec3d axis = Vec3d.Cross(b.Axis, -a.Axis); double sine = axis.Length, tilt = Math.Atan2(sine, Vec3d.Dot(b.Axis, -a.Axis));
        Vec3d bend = (sine > 1e-9 ? axis * (tilt / sine) : Vec3d.Zero) + a.Axis * twist;
        if (pull.Length < LockGap && bend.Length < LockTilt && slip.Length < LockSpeed && spin.Length < LockSpeed)
        { Latch(host, mine!, guest, theirs!, twist == 0 ? roll : square); return true; }

        // Implicit damped springs on the mass and inertia the pair shows in that direction: no swinging at any size.
        double soft = 1 + 2 * Magnet * dt + Magnet * Magnet * dt * dt;
        Vec3d middle = (a.Position + b.Position) / 2, own = host.Vessel.PhysicsPosition, apart = guest.Vessel.PhysicsPosition - own;
        Vec3d want = (slip * (2 * Magnet) + pull * (Magnet * Magnet)) * (-dt / soft), wantTurn = (bend * (Magnet * Magnet) - spin * (2 * Magnet)) * (dt / soft),
            impulse = Vec3d.Zero, twisting = Vec3d.Zero;
        if (want.Length is > 1e-15 and var size) { Vec3d way = want / size; impulse = want / Give(guest.Vessel, host.Vessel, middle - apart, middle, way); }
        if (wantTurn.Length is > 1e-15 and var turn)
        { Vec3d way = wantTurn / turn; twisting = wantTurn / (Vec3d.Dot(way, Turn(guest.Vessel, way)) + Vec3d.Dot(way, Turn(host.Vessel, way))); }
        Controller.Push(guest.Vessel, host.Vessel, impulse, own + middle, twisting);
        return true;
    }

    private static Vec3d Whirl(Vessel v) => v.Orientation.Rotate(v.AngularVelocityBody);
    /// <summary>Velocity of one craft against another at a point given from the second one's centre of mass.</summary>
    private static Vec3d PointSpeed(FlightCraft craft, FlightCraft from, in Vec3d point) =>
        craft.Vessel.PhysicsVelocity + Spin(craft.Vessel,
            point - (craft.Vessel.PhysicsPosition - from.Vessel.PhysicsPosition)) - from.Vessel.PhysicsVelocity - Spin(from.Vessel, point);

    /// <summary>Makes one craft of two. Momentum and angular momentum of the pair go into it unchanged.</summary>
    private void Latch(FlightCraft host, string port, FlightCraft guest, string guestPort, double roll)
    {
        DockedCraft made; Quiet(host); Quiet(guest); StopTransfer();
        try { made = CraftAssembly.Dock(host.Loadout.Assembly, host.Loadout.State, port, host.VesselName, guest.Loadout.Assembly, guest.Loadout.State, guestPort,
            guest.VesselName, roll); }
        catch (InvalidDataException ex) { Untangle(host, guest, UndockingClearance); Refuse(ex.Message); return; }
        var status = new Dictionary<string, PartStatus>(StringComparer.Ordinal);
        foreach (var p in host.Loadout.Parts) status[p.Id] = host.Loadout.Status[p.Index];
        foreach (var p in guest.Loadout.Parts) status[made.Renamed[p.Id]] = guest.Loadout.Status[p.Index];
        var pair = new CraftLoadout(made.Assembly.Blueprint, made.State, made.Assembly.Blueprint.Parts.Select(p => status[p.Id]).ToArray());
        foreach (var v in new[] { host.Vessel, guest.Vessel }) if (v.Thrusters.Count > 0) Controller.SetThrusters(v, []);
        Controller.SetMassProperties(host.Vessel, host.Loadout.Mass()); Controller.SetMassProperties(guest.Vessel, guest.Loadout.Mass());
        Controller.Join(host.Vessel, guest.Vessel, pair.Mass()); string name = guest.VesselName; bool targeted = Target == name;
        _company.RemoveAll(c => c.A == name || c.B == name); _crafts.Remove(guest); if (targeted) SelectTarget(null);
        if (!host.Loadout.HasLandingGear) host.GearDeployed = guest.GearDeployed; if (host == Active) Controls.Gear = host.GearDeployed;
        host.Loadout = pair; Refit(host);
        if (guest.Condition == HullCondition.Damaged && host.Condition == HullCondition.Intact) host.Condition = HullCondition.Damaged;
        if (host == Active)
        {
            _hold = null; Controls.Translate = Vec3d.Zero; if (Controls.Sas != SasMode.Off) Controls.Sas = SasMode.Hold;
            if (Controls.Frame == SpeedFrame.Target) Controls.Frame = SpeedFrame.Orbit;
        }
        Raise(FlightEventKind.Docked, host.VesselName, $"Docked with {name}", pair.MassKg, name);
        UpdateTelemetry(true);
    }

    /// <summary>Brings everything that follows from a craft's parts up to date after they have changed.</summary>
    private void Refit(FlightCraft craft)
    {
        var loadout = craft.Loadout; Controller.SetMassProperties(craft.Vessel, loadout.Mass(), loadout.NominalExhaustVelocity);
        craft.Vessel.DragArea = loadout.DragArea;
        Controller.SetGroundContactPoints(craft.Vessel, loadout.ContactPoints(craft.GearDeployed));
        craft.HasControl = Controllable(loadout); craft.Vessel.Aerodynamics = null; if (craft.Vessel.Mode == VesselMode.Physics) Shape(craft, 0); PlanChanged();
    }

    // ---- letting go ----------------------------------------------------

    /// <summary>Opens a port that holds another craft. Both fly on as they were before they met, gently pushed apart.</summary>
    public bool Undock(string portId)
    {
        var craft = Active; var a = craft.Loadout.Assembly;
        if (!Operable || !craft.Loadout.Has(portId) || a.HeldAt(portId) is not { } joint)
        { Refuse(Operable ? "Nothing is docked there" : "The craft does not answer"); return false; }
        if (Bodies.NBodyWindows.Count != 0) { Refuse("Cannot undock this close to a colliding world"); return false; }
        if (craft.Vessel.Mode == VesselMode.Landed) { Refuse("Take off first. The ground is in the way"); return false; }
        SetIgnited(false); Controls.Throttle = 0; int before = _crafts.Count;
        Split(craft, a.PlanUndock(craft.Loadout.State, portId), null, true); RequestedWarp = 1;
        if (_crafts.Count == before) return false;
        var other = _crafts[^1]; var ship = craft.Vessel;
        if (joint.GuestName.Length == 0 && !other.IsDebris) Rename(other, Enumerable.Range('B', 25).Select(n => $"{craft.VesselName} {(char)n}").FirstOrDefault(n => Controller.Vessels.All(v => v.Name != n), other.VesselName));
        // Pushing where the ports meet turns lopsided craft a little, as it would.
        var (mine, _) = Seam(craft, joint, other); Vec3d arm = mine.Position, away = mine.Axis, apart = other.Vessel.PhysicsPosition - ship.PhysicsPosition;
        Controller.Push(other.Vessel, ship, away * (Farewell / Give(other.Vessel, ship, arm - apart, arm, away)), ship.PhysicsPosition + arm);
        Untangle(craft, other, UndockingClearance + craft.Loadout[OwnPort(craft, joint)].Definition.Docking!.ReachMeters); SelectTarget(other.VesselName);
        if (Controls.Sas != SasMode.Off) Controls.Sas = SasMode.Hold;
        Raise(FlightEventKind.Undocked, craft.VesselName, $"Undocked from {other.VesselName}", other.Vessel.MassKg, other.VesselName);
        UpdateTelemetry(true); return true;
    }
    private static string OwnPort(FlightCraft craft, DockJoint joint) => craft.Loadout.Has(joint.HostPortId) ? joint.HostPortId : joint.GuestPortId;
    private (DockFace Mine, DockFace Theirs) Seam(FlightCraft craft, DockJoint joint, FlightCraft other)
    {
        string own = OwnPort(craft, joint), far = own == joint.HostPortId ? joint.GuestPortId : joint.HostPortId;
        return Faces(craft, craft.Loadout[own].Index, other, other.Loadout[far].Index);
    }

    // ---- several craft in one ------------------------------------------

    /// <summary>Names of the craft docked to the one being flown, itself excluded.</summary>
    public IReadOnlyList<string> DockedHere => Active.Loadout.Assembly.Sections.Skip(1).Select(s => s.Name!).ToArray();

    /// <summary>Moves the controls to another craft in the docked group: its engines, its stages, its nose, and its name for all of them.</summary>
    public bool FlyFrom(int section)
    {
        var craft = Active; var a = craft.Loadout.Assembly; if (section <= 0 || section >= a.Sections.Count) return false;
        var chosen = a.Sections[section]; string name = chosen.Name!, left = craft.VesselName;
        if (!Operable || !chosen.Parts.Any(i => craft.Loadout.Parts[i].Definition.IsCommand && !craft.Loadout.Status[i].Broken))
        { Refuse($"{name} cannot be flown"); return false; }
        if (_crafts.Any(c => c != craft && c.VesselName == name)) { Refuse($"There is another {name}"); return false; }
        SetIgnited(false); Quiet(craft); StopTransfer(); var old = craft.Loadout; var vessel = craft.Vessel; double time = Clock.CurrentSeconds;
        var pose = vessel.ParentRelativeAttitude(time);
        var seen = a.PlanFlyFrom(old.State, section);
        craft.Loadout = new(seen.Blueprint, seen.State, seen.Blueprint.Parts.Select(p => old.Status[old[p.Id].Index]).ToArray());
        if (vessel.Thrusters.Count > 0) Controller.SetThrusters(vessel, []);
        Controller.SetMassProperties(vessel, craft.Loadout.Mass(), craft.Loadout.NominalExhaustVelocity);
        Controller.SetAttitude(vessel, (pose.Orientation * seen.FrameOrientation).Normalized(), vessel.Mode == VesselMode.Physics
            ? seen.FrameOrientation.Conjugate().Rotate(pose.AngularVelocityBody) : Vec3d.Zero);
        Rename(craft, name);
        Refit(craft); _hold = null; _port = null; Controls.Throttle = 0; Controls.Sas = SasMode.Hold; Plan.Set([]);
        Raise(FlightEventKind.CraftSwitched, name, $"Flying from {name}", data: left);
        UpdateTelemetry(true); return true;
    }

    private void Rename(FlightCraft craft, string name)
    {
        string old = craft.VesselName; Controller.Rename(craft.Vessel, name); craft.VesselName = name; _computer?.Rename(old, name);
        for (int i = 0; i < _company.Count; i++) { var c = _company[i]; _company[i] = c with { A = c.A == old ? name : c.A, B = c.B == old ? name : c.B }; }
    }

    // ---- pumps ---------------------------------------------------------

    /// <summary>The pump at work, or null.</summary>
    public StoreTransfer? Transfer { get; private set; }

    /// <summary>Why nothing can be pumped that way, or null.</summary>
    public string? TransferProblem(StoreKind kind, int from, int to)
    {
        var loadout = Active.Loadout; int n = loadout.Assembly.Sections.Count;
        if (from == to || from < 0 || to < 0 || from >= n || to >= n) return "There is no such craft here";
        if (!Operable) return "The craft does not answer";
        SectionStores source = loadout.StoresOf(from), sink = loadout.StoresOf(to);
        string what = kind == StoreKind.Propellant ? "propellant" : "monopropellant";
        return source.Of(kind).Now <= 1e-6 ? $"{source.Name} has no {what} left" : sink.Of(kind).Capacity <= 0 ? $"{sink.Name} has no tank for {what}"
            : sink.Of(kind).Room <= 1e-6 ? $"{sink.Name} is full" : null;
    }

    /// <summary>Starts pumping between two docked craft. It runs until one is full, the other empty, or it is told to stop.</summary>
    public bool StartTransfer(StoreKind kind, int from, int to)
    {
        if (TransferProblem(kind, from, to) is { } why) { Refuse(why); return false; }
        StopTransfer(); Transfer = new(kind, from, to); return true;
    }
    public void StopTransfer()
    {
        if (Transfer is not { } t) return; Transfer = null;
        if (t.MovedKg >= .05 && t.To < Active.Loadout.Assembly.Sections.Count)
            Raise(FlightEventKind.StoresMoved, Active.VesselName,
                $"{t.MovedKg:N0} kg of {(t.Kind == StoreKind.Propellant ? "propellant" : "monopropellant")} pumped into {Active.Loadout.Assembly.Sections[t.To].Name}", t.MovedKg, t.Kind == StoreKind.Propellant ? "propellant" : "monopropellant");
    }
    private void Pump(double dt)
    {
        if (Transfer is not { } t) return; if (!Operable) { StopTransfer(); return; }
        double wanted = (t.Kind == StoreKind.Propellant ? PropellantRate : MonopropellantRate) * dt, moved = Active.Loadout.Move(t.Kind, t.From, t.To, wanted);
        Transfer = t with { MovedKg = t.MovedKg + moved }; Controller.SetMassProperties(Vessel, Active.Loadout.Mass());
        if (moved < wanted * .999) { StopTransfer(); PlanChanged(); }
    }
}
