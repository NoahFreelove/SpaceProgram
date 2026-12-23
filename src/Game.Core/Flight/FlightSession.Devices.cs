using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

// Working single devices by hand, outside the staging order.
public sealed partial class FlightSession
{
    /// <summary>The world the launch sites are on, where craft can be recovered.</summary>
    public CelestialBody Home => System[World.LaunchSites[0].Body];
    /// <summary>The world this flight began on. Outside a career it has people of its own: they listen for its craft and can fetch them.</summary>
    public CelestialBody Origin => Start is { } start && System.Bodies.FirstOrDefault(b => b.Name == start.Body) is { } body ? body : Home;

    /// <summary>Finds a part the pilot may operate now, or says why not.</summary>
    private InstalledPart? Reach(string partId)
    {
        if (!Operable || !Active.Loadout.Has(partId)) { Refuse("The craft does not answer"); return null; }
        var part = Active.Loadout[partId]; if (!Active.Loadout.Status[part.Index].Broken) return part;
        Refuse($"{part.Definition.Name} is broken"); return null;
    }

    /// <summary>Releases every packed parachute at once. Returns how many there were.</summary>
    public int DeployParachutes()
    {
        var packed = Active.Loadout.ChuteParts.Where(i => Active.Loadout.Status[i] is { Broken: false, Phase: PartPhase.Stowed }).ToArray();
        if (!Operable || packed.Length == 0) { Refuse(Operable ? "No packed parachute aboard" : "The craft does not answer"); return 0; }
        foreach (int i in packed) Deploy(Active, i);
        return packed.Length;
    }

    /// <summary>Lets go of an open or armed canopy.</summary>
    public bool CutParachute(string partId)
    {
        if (Reach(partId) is not { Definition.Parachute: not null } part) return false;
        ref var s = ref Active.Loadout.Status[part.Index]; if (s.Phase is not (PartPhase.Armed or PartPhase.Reefed or PartPhase.Deployed)) return false;
        // Before it has opened it can simply be packed away again.
        bool packed = s.Phase == PartPhase.Armed; s.Phase = packed ? PartPhase.Stowed : PartPhase.Spent; s.Opening = 0; PlanChanged();
        Raise(FlightEventKind.Message, Active.VesselName, packed ? $"{part.Definition.Name} disarmed" : $"{part.Definition.Name} cut loose",
            data: part.Id);
        return true;
    }

    /// <summary>Opens or folds one solar panel.</summary>
    public bool TogglePanel(string partId)
    {
        if (Reach(partId) is not { Definition.Solar.Deployable: true } part) return false;
        ref var s = ref Active.Loadout.Status[part.Index]; if (s.Phase is not (PartPhase.Stowed or PartPhase.Deployed)) return false;
        bool open = s.Phase == PartPhase.Stowed; s.Phase = open ? PartPhase.Deployed : PartPhase.Stowed; Active.Loadout.LayoutChanged();
        Raise(open ? FlightEventKind.PanelsDeployed : FlightEventKind.PanelsRetracted, Active.VesselName,
            $"{part.Definition.Name} {(open ? "open" : "folded")}", data: part.Id);
        return true;
    }

    /// <summary>Caps one liquid engine at a share of its full thrust; 0 shuts it down. Solid motors burn as they please.</summary>
    public bool SetThrustLimit(string partId, double share)
    {
        if (!double.IsFinite(share) || Reach(partId) is not { } part || part.Definition.Kind != PartKind.Engine) return false;
        Active.Loadout.Status[part.Index].Cutback = 1 - Math.Clamp(share, 0, 1); PlanChanged(); return true;
    }

    public void ToggleLights()
    {
        if (!Active.Loadout.HasLights) { Refuse("No lights aboard"); return; }
        Controls.Lights = !Controls.Lights;
    }
    public void ToggleThrusters()
    {
        if (!Active.Loadout.HasThrusters) { Controls.Rcs = false; Refuse("No thrusters aboard"); return; }
        Controls.Rcs = !Controls.Rcs;
    }

    // ---- other craft -----------------------------------------------------

    /// <summary>Everything that can be flown, the active craft included.</summary>
    public IReadOnlyList<FlightCraft> Flyable => _crafts.Where(c => !c.IsDebris && c.Condition != HullCondition.Destroyed).ToArray();

    /// <summary>Takes the controls of the next (+1) or previous (-1) craft.</summary>
    public bool SwitchCraft(int direction)
    {
        var others = _crafts.Where(c => c == Active || (!c.IsDebris && c.Condition != HullCondition.Destroyed)).ToList();
        if (others.Count < 2) { Refuse("There is no other craft to fly"); return false; }
        return SwitchTo(others[(others.IndexOf(Active) + Math.Sign(direction) + others.Count) % others.Count].VesselName);
    }

    /// <summary>Why a craft cannot be recovered now, or null when a truck can drive out to it.</summary>
    public string? RecoveryProblem(FlightCraft craft)
    {
        if (craft.Condition == HullCondition.Destroyed) return "There is nothing left to recover";
        if (craft.Vessel.Parent != Home && craft.Vessel.Parent != Origin) return $"Only craft on {(Origin == Home ? Home.Name : $"{Home.Name} or {Origin.Name}")} can be recovered";
        if (craft.Vessel.Mode != VesselMode.Landed) return "It has to be on the ground first";
        return craft.Settled ? null : "It has not stopped moving";
    }
}
