using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

// Staging, coming apart, switching between craft and tidying up what is left behind.
public sealed partial class FlightSession
{
    public const int MaxDebris = 24;
    private const double LitterDistance = 5000, FallingDistance = 40000;

    // ---- staging -------------------------------------------------------

    /// <summary>On the pad, or standing where a flight of the sandbox was put down and has not left yet.</summary>
    public bool HasNotLeft => Telemetry.Situation == FlightSituation.Prelaunch || Start?.Way == StartWay.Ground && Telemetry.Situation == FlightSituation.Landed && Climb < Active.Loadout.HeightMeters + 5;
    /// <summary>Before liftoff with an engine lit and the throttle shut. Another press of the stage key would drop or open what is needed later, because the first one seemed to do nothing.</summary>
    public bool AwaitsThrottle => HasNotLeft && Controls.Throttle <= 0 && Telemetry is { MaxThrustNewtons: > 0, ThrustNewtons: <= 0 };

    /// <summary>Fires the next stage: opens and drops what it lists, then arms its engines.</summary>
    public bool Stage()
    {
        var craft = Active; var loadout = craft.Loadout; bool left = StageAnalysis.NextSteps(loadout).Count > 0;
        string? why = craft.Condition == HullCondition.Destroyed ? "There is nothing left to stage" : !craft.HasControl ? "The craft does not answer: no power"
            : !left ? "No stages left" : AwaitsThrottle ? "Open the throttle first: the engine is ready and waiting for it" : Bodies.NBodyWindows.Count != 0 ? "Cannot separate this close to a colliding world" : null;
        if (why is not null) { Refuse(why); return false; }
        while (StageAnalysis.NextIsEmpty(loadout)) loadout.AdvanceStage(loadout.RemainingStages[0]);
        var stage = loadout.RemainingStages[0];
        foreach (string id in stage.DeployInstanceIds ?? []) Deploy(craft, loadout[id].Index);
        if (stage.SeparatorInstanceIds.Count > 0)
        {
            var plan = loadout.Assembly.PlanSeparation(loadout.State); double dropped = plan.Components.Skip(1).Sum(c => c.Properties.MassKg);
            craft.Clamped = false; Split(craft, plan, null);
            Raise(FlightEventKind.StageSeparated, craft.VesselName, "Stage separated", dropped);
        }
        else loadout.AdvanceStage(stage);
        PlanChanged();
        Raise(FlightEventKind.StageActivated, craft.VesselName, stage.ArmEngineGroupIds.Count > 0 ? "Engines armed" : "Stage activated", stage.ArmEngineGroupIds.Count, stage.Id);
        UpdateTelemetry(true); return true;
    }

    /// <summary>Opens one device outside the staging order, e.g. from a part's own menu.</summary>
    public bool Deploy(string partId)
    {
        if (!Active.Loadout.Has(partId) || !Operable) { Refuse("The craft does not answer"); return false; }
        return Deploy(Active, Active.Loadout[partId].Index);
    }

    private bool Deploy(FlightCraft craft, int index)
    {
        var part = craft.Loadout.Parts[index]; ref var s = ref craft.Loadout.Status[index];
        if (s.Broken || s.Phase != PartPhase.Stowed) return false;
        if (part.Definition.Parachute is not null) { s.Phase = PartPhase.Armed; PlanChanged(); return true; }
        if (part.Definition.Fairing is null) return false;
        s.Phase = PartPhase.Deployed; craft.Loadout.LayoutChanged(); PlanChanged();
        Controller.SetMassProperties(craft.Vessel, craft.Loadout.Mass());
        Raise(FlightEventKind.FairingJettisoned, craft.VesselName, "Fairing away", part.Definition.Fairing.ShellMassKg, part.Id);
        return true;
    }

    // ---- coming apart --------------------------------------------------

    /// <summary>Carries out a planned split. Every piece keeps its place, attitude and motion, plus a small push from
    /// the joint. The piece rooted at <paramref name="vanish"/>, if any, is lost altogether.</summary>
    /// <param name="gently">Without the push, and ready to touch again soon: ports letting go.</param>
    private void Split(FlightCraft craft, SeparationPlan plan, string? vanish, bool gently = false)
    {
        StopTransfer(); bool wet = craft.Afloat;
        var ship = craft.Vessel; var old = craft.Loadout; double time = Clock.CurrentSeconds;
        if (ship.Mode != VesselMode.Physics) Controller.SwitchToPhysics(ship);
        Quiet(craft); if (ship.Thrusters.Count > 0) Controller.SetThrusters(ship, []);
        Vec3d center = ship.CenterOfMass, spin = ship.AngularVelocityBody; QuatD orientation = ship.Orientation; double total = ship.MassKg;
        PartStatus[] StatusOf(SeparatedComponent c) => c.Blueprint.Parts.Select(p => old.Status[old[p.Id].Index]).ToArray();
        var pieces = plan.Components.Skip(1).Where(c => c.Blueprint.Parts[0].Id != vanish).ToArray(); var lost = plan.Components.Skip(1).Where(c => c.Blueprint.Parts[0].Id == vanish).ToArray();
        foreach (var gone in lost)
        {
            double mass = new CraftLoadout(gone.Blueprint, gone.State, StatusOf(gone)).MassKg; total -= mass;
            Controller.SetMassProperties(ship, total);
        }
        var parted = new List<FlightCraft> { craft };
        foreach (var piece in pieces)
        {
            var section = new CraftLoadout(piece.Blueprint, piece.State, StatusOf(piece)); var mass = section.Mass();
            if (mass.MassKg >= ship.MassKg) continue;
            double kick = gently ? 0 : piece.OutwardDirection.Y < -.5 || piece.OutwardDirection.Y > .5 ? 1.5 : 2.5;
            // A craft that was docked takes its own name along.
            bool flies = section.CommandParts.Any(i => !section.Status[i].Broken), wreck = !flies && old.Assembly.Sections.Any(s => s.Name == piece.Name && s.Parts.Any(i => old.Parts[i].Definition.IsCommand));
            string? own = !wreck && piece.Name is { } known && Controller.Vessels.All(v => v.Name != known) && plan.Components[0].Name != known ? known : null;
            string name = own ?? Enumerable.Range(1, 100000).Select(n => $"{craft.VesselName} {(flies ? "probe" : "debris")} {n}").First(n => Controller.Vessels.All(v => v.Name != n));
            // The push is shared: heavy pieces hardly notice it.
            Vec3d push = orientation.Rotate(piece.OutwardDirection) * (kick * Math.Min(1, 2 * (1 - mass.MassKg / total)));
            var vessel = Controller.Separate(ship, name, mass.MassKg, push, section.DragArea, section.NominalExhaustVelocity, mass);
            Controller.ShiftTrackedPoint(vessel, piece.ToSource(mass.CenterOfMass) - center);
            Controller.SetAttitude(vessel, (orientation * piece.FrameOrientation).Normalized(), piece.FrameOrientation.Conjugate().Rotate(spin));
            var part = new FlightCraft(name, section, !flies) { Vessel = vessel, GearDeployed = section.HasLandingGear && craft.GearDeployed, WasInAir = craft.WasInAir, ReachedOrbit = craft.ReachedOrbit, SunDirection = craft.SunDirection, Sunlight = craft.Sunlight, MoreSuns = craft.MoreSuns };
            Part(part);
            part.HasControl = Controllable(section); foreach (var other in parted) Untangle(other, part, StagingClearance); parted.Add(part); _crafts.Add(part); Shape(part, 0);
        }
        var kept = plan.Components[0]; craft.Loadout = new(kept.Blueprint, kept.State, StatusOf(kept));
        var properties = craft.Loadout.Mass();
        Controller.ShiftTrackedPoint(ship, kept.ToSource(properties.CenterOfMass) - center);
        Controller.SetMassProperties(ship, properties, craft.Loadout.NominalExhaustVelocity);
        Controller.SetAttitude(ship, (orientation * kept.FrameOrientation).Normalized(), kept.FrameOrientation.Conjugate().Rotate(spin));
        ship.DragArea = craft.Loadout.DragArea; craft.HasControl = Controllable(craft.Loadout); _hold = null; PlanChanged();
        Part(craft); Shape(craft, 0);
        // Whatever was under water a moment ago still is.
        void Part(FlightCraft piece) => Controller.SetGroundContactPoints(piece.Vessel, wet && Clearance(piece) < 0 ? [Waterline(piece.Vessel)] : piece.Loadout.ContactPoints(piece.GearDeployed));
    }

    /// <summary>A part fails in flight: it is gone, and whatever hung from it is on its own.</summary>
    private void Lose(FlightCraft craft, int index, string how)
    {
        var part = craft.Loadout.Parts[index]; Raise(FlightEventKind.PartFailed, craft.VesselName, $"{part.Definition.Name} {how}", data: part.Id);
        if (craft.Loadout.Assembly.Sections.Count > 1)
        {
            craft.Loadout.Break(index); if (craft.Loadout.Assembly.Sections.Any(craft.Loadout.Works)) FallApart(craft, part.Id); else Destroy(craft, $"{craft.VesselName} was lost");
            return;
        }
        var others = craft.Loadout.CommandParts.Where(i => i != index);
        // Once parted, a lander hangs from its port, but it is flown from its cabin.
        if (index == 0 && !part.Definition.IsCommand && others.Any(i => !craft.Loadout.Status[i].Broken)) { craft.Loadout.Break(index); FallApart(craft, part.Id); return; }
        if (index == 0 || !others.Append(-1).Any() || (craft.Loadout.Parts[index].Definition.IsCommand && !others.Any())) { craft.Loadout.Break(index); Destroy(craft, $"{craft.VesselName} was lost"); return; }
        var a = craft.Loadout.Assembly; var cuts = new List<string> { part.Id };
        for (int i = 1; i < craft.Loadout.Parts.Count; i++) if (a.ParentOf(i) == index) cuts.Add(craft.Loadout.Parts[i].Id);
        Split(craft, a.PlanBreak(craft.Loadout.State, cuts), part.Id);
        if (craft.Condition == HullCondition.Intact) { craft.Condition = HullCondition.Damaged; Raise(FlightEventKind.Damaged, craft.VesselName, $"Lost {part.Definition.Name}"); }
    }

    private readonly List<(FlightCraft Craft, double Speed)> _wrecked = [];
    /// <summary>Lets go of docked craft whose command parts were crushed. Blows fall in the middle of a step, so this waits until it is over.</summary>
    private void LetGoOfWrecks()
    {
        if (_wrecked.Count == 0) return; var all = _wrecked.ToArray(); _wrecked.Clear();
        foreach (var (craft, speed) in all) if (_crafts.Contains(craft) && craft.Condition != HullCondition.Destroyed && Wrecks(craft.Loadout).Any()) FallApart(craft, null, speed);
    }
    private static IEnumerable<CraftSection> Wrecks(CraftLoadout loadout) =>
        loadout.Assembly.Sections.Where(s => !loadout.Works(s) && s.Parts.Any(i => loadout.Parts[i].Definition.IsCommand));

    /// <summary>A docked group in which something is gone or dead, but not everything: what is whole flies on, from another seat if need be.</summary>
    /// <param name="lost">The part that is no more, already broken; null when the wreck is still there.</param>
    /// <param name="blow">See <see cref="Destroy"/>.</param>
    private void FallApart(FlightCraft craft, string? lost, double? blow = null)
    {
        var loadout = craft.Loadout; var a = loadout.Assembly; string was = craft.VesselName; bool landed = craft.Vessel.Mode == VesselMode.Landed;
        foreach (var wreck in Wrecks(loadout)) { string name = wreck.Name ?? was; Raise(FlightEventKind.Destroyed, name, $"{name} was lost", blow ?? FlowPast(craft.Vessel).Speed); }
        var plan = a.PlanLoss(loadout.State, lost, loadout.Parts.Where(p => loadout.Status[p.Index].Broken).Select(p => p.Index).ToHashSet());
        if (craft == Active) { SetIgnited(false); Controls.Throttle = 0; RequestedWarp = 1; }
        Split(craft, plan, lost, landed);
        string now = plan.Components[0].Name ?? was;
        if (now != was && _crafts.All(c => c.VesselName != now))
        {
            Rename(craft, now); craft.IsDebris = false; if (Target == now) SelectTarget(null);
            if (craft == Active) { _port = null; if (Controls.Sas != SasMode.Off) Controls.Sas = SasMode.Hold; Plan.Set([]); Raise(FlightEventKind.CraftSwitched, now, $"Flying {now}", data: was); }
        }
        if (craft.Condition != HullCondition.Intact || !craft.Loadout.Status.Any(s => s.Broken) && (lost is null || a.Sections[a.SectionAt(loadout[lost].Index)] is var from && from.Name != now)) return;
        craft.Condition = HullCondition.Damaged; Raise(FlightEventKind.Damaged, craft.VesselName, lost is null ? "The hull is damaged" : $"Lost {loadout[lost].Definition.Name}");
    }

    /// <summary>Breaks the stack at the joint nearest its middle. A craft with no joints left to give comes apart entirely.</summary>
    internal bool Snap(FlightCraft craft, string how, double load)
    {
        var a = craft.Loadout.Assembly; int joint = -1; double nearest = double.PositiveInfinity, middle = craft.Vessel.CenterOfMass.Y; DockJoint? ports = null;
        for (int i = 1; i < craft.Loadout.Parts.Count; i++)
        {
            if (a.Blueprint.Parts[i].Attachment!.ParentSocket is AttachmentSocket.Surface or AttachmentSocket.Docked) continue;
            var pose = craft.Loadout.Parts[i].Pose.Position; if (pose.X * pose.X + pose.Z * pose.Z > .01) continue;
            double end = a.Blueprint.Parts[i].Attachment!.ParentSocket == AttachmentSocket.Top ? 0 : PartDimensions.Height(craft.Loadout.Parts[i].Definition);
            double y = pose.Y + craft.Loadout.Parts[i].Pose.Orientation.Rotate(Vec3d.UnitY).Y * end;
            if (Math.Abs(y - middle) < nearest) { nearest = Math.Abs(y - middle); joint = i; }
        }
        // Ports hold no better than any other joint, and where there is no other they are what gives.
        foreach (var j in a.Blueprint.Docks ?? [])
        {
            if (a.FaceOf(craft.Loadout[j.HostPortId].Index) is not { } face) continue; bool inLine = face.Position.X * face.Position.X + face.Position.Z * face.Position.Z <= .01;
            double off = Math.Abs(face.Position.Y - middle); if (inLine ? off >= nearest : joint >= 0 || ports is not null) continue;
            ports = j; joint = -1; if (inLine) nearest = off;
        }
        if (ports is not null)
        {
            Raise(FlightEventKind.StructuralFailure, craft.VesselName, how, load, craft.Loadout.Has(ports.HostPortId) ? ports.HostPortId : ports.GuestPortId);
            Split(craft, a.PlanUndock(craft.Loadout.State, ports.HostPortId), null); return true;
        }
        if (joint < 0) { if (load < 2) return false; Destroy(craft, how); return true; }
        Raise(FlightEventKind.StructuralFailure, craft.VesselName, how, load, craft.Loadout.Parts[joint].Id);
        Split(craft, a.PlanBreak(craft.Loadout.State, [craft.Loadout.Parts[joint].Id]), null);
        if (craft.Condition == HullCondition.Intact) { craft.Condition = HullCondition.Damaged; Raise(FlightEventKind.Damaged, craft.VesselName, how); }
        return true;
    }

    /// <param name="blow">Speed in m/s of what it hit. A craft that burns or breaks up hits nothing, and goes on as fast as it was: that is what its crew has to live through.</param>
    private void Destroy(FlightCraft craft, string message, double? blow = null)
    {
        if (craft.Condition == HullCondition.Destroyed) return;
        craft.Condition = HullCondition.Destroyed; craft.HasControl = false; Quiet(craft);
        if (craft == Active) { Controls.Throttle = 0; RequestedWarp = 1; craft.Ignited = false; }
        Raise(FlightEventKind.Destroyed, craft.VesselName, message, blow ?? FlowPast(craft.Vessel).Speed);
    }

    // ---- other craft ---------------------------------------------------

    /// <summary>Air, canopies and heat for everything that is not being flown.</summary>
    private void TickOthers(double dt)
    {
        for (int n = _crafts.Count - 1; n >= 0; n--)
        {
            var craft = _crafts[n]; if (craft == Active) continue;
            if (craft.Vessel.Mode == VesselMode.Landed) { if (!craft.Settled && dt < 1) Settle(craft, dt); continue; }
            if (craft.Vessel.Mode != VesselMode.Physics) { Cool(craft, dt); continue; }
            LeaveWater(craft); KeepStill(craft, dt);
            Shape(craft, dt); var flow = FlowPast(craft.Vessel); Canopies(craft, flow, dt);
            if (Heat(craft.Loadout, flow, Math.Min(dt, 1)) < 0) continue;
            if (craft.IsDebris) { Forget(craft, $"{craft.VesselName} burned up"); continue; }
            Destroy(craft, $"{craft.VesselName} burned up"); craft.IsDebris = true;
        }
    }

    /// <summary>Debris must not hold time warp back, so what is still falling is written off when the player speeds up.</summary>
    private long ClearTheWay(long warp)
    {
        if (warp <= 100) return warp;
        for (int n = _crafts.Count - 1; n >= 0; n--)
        {
            var craft = _crafts[n]; if (craft == Active || craft.Vessel.Mode != VesselMode.Physics) continue;
            if (craft.IsDebris || craft.Condition == HullCondition.Destroyed) Forget(craft, $"{craft.VesselName} left to fall");
            else { RequestedWarp = 100; Raise(FlightEventKind.WarpLimited, Active.VesselName, $"Time warp is held at 100x while {craft.VesselName} is flying low", 100); return 100; }
        }
        return warp;
    }

    private void CleanUp(long ticks)
    {
        if (_crafts.Count < 2 || Clock.TickCount / 50 == (Clock.TickCount - ticks) / 50) return;
        double time = Clock.CurrentSeconds; Vec3d here = Vessel.AbsolutePosition(time);
        for (int n = _crafts.Count - 1; n >= 0; n--)
        {
            var craft = _crafts[n]; if (craft == Active || !craft.IsDebris) continue;
            double away = (craft.Vessel.AbsolutePosition(time) - here).Length;
            if ((craft.Vessel.Mode == VesselMode.Landed && away > LitterDistance && !Carries(craft)) || (craft.Vessel.Mode == VesselMode.Physics && away > FallingDistance)) Forget(craft, $"{craft.VesselName} is no longer tracked");
        }
        while (_crafts.Count(c => c.IsDebris && c != Active) > MaxDebris && _crafts.FirstOrDefault(c => c.IsDebris && c != Active && !Carries(c)) is { } oldest) Forget(oldest, "Oldest debris dropped from tracking");
    }

    private void Forget(FlightCraft craft, string message)
    {
        Raise(FlightEventKind.DebrisRemoved, craft.VesselName, message, craft.Vessel.MassKg);
        Drop(craft);
    }
    private void Drop(FlightCraft craft) { if (Target == craft.VesselName) SelectTarget(null); _company.RemoveAll(c => c.A == craft.VesselName || c.B == craft.VesselName); Controller.Remove(craft.Vessel); _crafts.Remove(craft); }

    /// <summary>Removes a craft that is not being flown: recovered, handed over or simply no longer wanted.</summary>
    public bool RemoveCraft(string vesselName)
    {
        if (_crafts.FirstOrDefault(c => c.VesselName == vesselName) is not { } craft || craft == Active) return false;
        Raise(FlightEventKind.CraftRemoved, vesselName, $"{vesselName} removed"); Drop(craft); return true;
    }

    /// <summary>Takes the controls of another craft. The one being left keeps its plan and carries on as it was.</summary>
    public bool SwitchTo(string vesselName)
    {
        int docked = Active.Loadout.Assembly.Sections.FirstOrDefault(s => s.Name == vesselName)?.Index ?? 0; if (docked > 0 && !_crafts.Any(c => c != Active && c.VesselName == vesselName)) return FlyFrom(docked);
        if (_crafts.FirstOrDefault(c => c.VesselName == vesselName) is not { } next || next == Active) return false;
        if (next.IsDebris || next.Condition == HullCondition.Destroyed) { Refuse($"{vesselName} cannot be flown"); return false; }
        if (Vessel.Mode == VesselMode.Physics && PressureAtm(Vessel) > 0 && Active.Condition != HullCondition.Destroyed) { Refuse("Finish flying through the atmosphere first"); return false; }
        SetIgnited(false); Quiet(Active); Active.StoredPlan = Plan.Nodes.ToArray();
        StopTransfer(); _port = _targetPort = null; string left = Active.VesselName; Active = next; _hold = null; _stress = _spinLoad = 0; PlanChanged(); RequestedWarp = 1;
        Controls.Throttle = Controls.Pitch = Controls.Yaw = Controls.Roll = 0; Controls.Translate = Vec3d.Zero; Controls.Sas = SasMode.Hold; Controls.Gear = next.GearDeployed;
        Plan.Set(next.StoredPlan); if (Target == vesselName) Target = left;
        Look(next); _connected = Reaches(next, out _antennaWatts); UpdateTelemetry(true);
        Raise(FlightEventKind.CraftSwitched, vesselName, $"Flying {vesselName}", data: left);
        return true;
    }

    // ---- science -------------------------------------------------------

    /// <summary>Runs one instrument. The reading itself is the campaign's business: this reports which experiment
    /// was run, and <see cref="FlightTelemetry"/> says where.</summary>
    public bool CollectScience(string partId)
    {
        var loadout = Active.Loadout;
        if (!Operable || !loadout.Has(partId) || loadout[partId].Definition.Science is not { } science) { Refuse(Operable ? "That is not an instrument" : "The craft does not answer"); return false; }
        var part = loadout[partId]; ref var s = ref loadout.Status[part.Index];
        if (s.Broken || s.Phase == PartPhase.Spent) { Refuse(s.Broken ? $"{part.Definition.Name} is broken" : $"{part.Definition.Name} has already been used"); return false; }
        if (science.Watts > 0 && loadout.ChargeJoules <= 0) { Refuse($"{part.Definition.Name} needs power"); return false; }
        if (science.SingleUse) s.Phase = PartPhase.Spent;
        Raise(FlightEventKind.ScienceCollected, Active.VesselName, $"{part.Definition.Name}: reading taken", data: science.Experiment);
        return true;
    }

    /// <summary>What the pilot should be told about an event. Null for litter: a spent booster hitting the sea is not news.</summary>
    public string? Announcement(FlightEvent e)
    {
        if (e.Message.Length == 0) return null;
        var about = _crafts.Find(c => c.VesselName == e.Subject); if (about is null || about == Active) return e.Message;
        return about.IsDebris ? null : $"{e.Subject}: {e.Message}";
    }
}
