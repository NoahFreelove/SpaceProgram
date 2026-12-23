using System;
using System.Collections.Generic;
using System.Linq;
using Game.Craft;

namespace Game.Core.Vehicles;

/// <summary>One kind of thing a press of the stage key does.</summary>
public enum StageAct { Separate, ReleaseSide, Ignite, JettisonFairing, OpenParachute }

/// <param name="Parts">Every part it happens to; never empty.</param>
public sealed record StageStep(StageAct Act, IReadOnlyList<InstalledPart> Parts);

/// <summary>The one word that sums up a press: what the pilot would call it.</summary>
public enum StageCommand { None, Ignition, Separate, Release, Jettison, DeployParachutes }

/// <summary>What the craft can do between two presses of the stage key. Index counts down to 0, the last one.</summary>
/// <param name="Steps">What the press that starts it does; empty for the stage flying now.</param>
/// <param name="Engines">Engines burning during it.</param>
/// <param name="Parts">Hardware the next press leaves behind, or everything that is left.</param>
public sealed record StageReadout(int Index, IReadOnlyList<StageStep> Steps, IReadOnlyList<InstalledPart> Engines, IReadOnlyList<InstalledPart> Parts,
    double StartMassKg, double EndMassKg, double FuelKg, double FuelCapacityKg, double ThrustNewtons, double DeltaV, double BurnSeconds)
{
    /// <summary>Effective value over the whole burn, m/s.</summary>
    public double ExhaustVelocity => DeltaV > 0 && EndMassKg < StartMassKg ? DeltaV / Math.Log(StartMassKg / EndMassKg) : 0;
    public double FlowKgPerSecond => BurnSeconds > 0 ? (StartMassKg - EndMassKg) / BurnSeconds : 0;
    public StageCommand Command => StageAnalysis.CommandOf(Steps);
}

/// <summary>Turns the numbers of <see cref="StagePlanner"/> into something a pilot can read.</summary>
public static class StageAnalysis
{
    /// <summary>The stage flying now, then one entry per press still to come. The ambient pressure (atm) applies to the first
    /// alone; later ones are rated in vacuum, like <see cref="Flight.FlightTelemetry.TotalDeltaV"/>.</summary>
    public static IReadOnlyList<StageReadout> Stages(CraftLoadout loadout, double pressureAtm = 0) =>
        Describe(loadout, pressureAtm, loadout.PlanStages(pressureAtm));

    internal static IReadOnlyList<StageReadout> Describe(CraftLoadout loadout, double pressure, IReadOnlyList<StageStats> plan)
    {
        var craft = loadout.Assembly; var stages = craft.Blueprint.Stages; int next = loadout.State.NextStage;
        var gone = new bool[loadout.Parts.Count]; var lit = loadout.State.Engines.Select(e => e.Armed).ToArray(); var found = new List<StageReadout>();
        // Presses that would do nothing any more, like a parachute already opened by hand, are not worth a row.
        var presses = Enumerable.Range(next, stages.Count - next).Select(s => (Index: s, Steps: StepsOf(loadout, stages[s])))
            .Where(p => p.Steps.Count > 0).ToArray();
        for (int k = -1; k < presses.Length; k++)
        {
            bool now = k < 0; int s = now ? next - 1 : presses[k].Index;
            if (!now)
            {
                foreach (int i in StagePlanner.Dropped(craft, stages[s], gone)) gone[i] = true;
                for (int g = 0; g < lit.Length; g++) lit[g] |= stages[s].ArmEngineGroupIds.Contains(craft.Blueprint.EngineGroups[g].Id);
            }
            var left = loadout.Parts.Where(p => !gone[p.Index]);
            if (k + 1 < presses.Length)
            {
                var dropped = StagePlanner.Dropped(craft, stages[presses[k + 1].Index], gone); left = left.Where(p => dropped.Contains(p.Index));
            }
            found.Add(Combine(loadout, presses.Length - 1 - k, now ? [] : presses[k].Steps, left.ToArray(), plan.FirstOrDefault(p => p.Index == s),
                now && pressure > 0, now, lit, gone));
        }
        return found;
    }

    private static StageReadout Combine(CraftLoadout loadout, int index, IReadOnlyList<StageStep> steps, InstalledPart[] left, StageStats? stats,
        bool inAir, bool now,
        bool[] lit, bool[] gone)
    {
        var craft = loadout.Assembly; var engines = new List<InstalledPart>(); var tanks = new HashSet<int>();
        foreach (var slot in craft.EngineSlots)
        {
            if (!lit[slot.Group] || gone[slot.Part] || loadout.Status[slot.Part].Broken) continue;
            engines.Add(loadout.Parts[slot.Part]); foreach (int t in craft.Pool(slot.Pool)) if (!gone[craft.TankParts[t]]) tanks.Add(craft.TankParts[t]);
        }
        double capacity = tanks.Sum(i => loadout.Parts[i].Definition.FuelKg);
        if (stats is not { FuelKg: > 0 })
        {
            double mass = now ? loadout.MassKg : stats?.StartMassKg ?? 0;
            return new(index, steps, now ? engines : [], left, mass, mass, now ? loadout.ActiveFuelKg : 0, now ? capacity : 0, 0, 0, 0);
        }
        return new(index, steps, engines, left, stats.StartMassKg, stats.EndMassKg, now ? loadout.ActiveFuelKg : stats.FuelKg, capacity,
            inAir ? stats.ThrustSeaLevel : stats.ThrustVacuum, inAir ? stats.DeltaVSeaLevel : stats.DeltaVVacuum, stats.BurnSeconds);
    }

    /// <summary>What a stage would do right now. Parachutes and fairings already used by hand no longer count.</summary>
    private static List<StageStep> StepsOf(CraftLoadout loadout, StageDefinition stage)
    {
        var steps = new List<StageStep>();
        void Add(StageAct act, IEnumerable<InstalledPart> parts) { var list = parts.ToArray(); if (list.Length > 0) steps.Add(new(act, list)); }
        var cuts = stage.SeparatorInstanceIds.Where(loadout.Has).Select(id => loadout[id]).ToArray();
        Add(StageAct.Separate, cuts.Where(p => p.Definition.Kind != PartKind.RadialDecoupler));
        Add(StageAct.ReleaseSide, cuts.Where(p => p.Definition.Kind == PartKind.RadialDecoupler));
        var groups = loadout.Assembly.Blueprint.EngineGroups.Where(g => stage.ArmEngineGroupIds.Contains(g.Id));
        Add(StageAct.Ignite, groups.SelectMany(g => g.Feeds).Select(f => f.EngineInstanceId).Where(loadout.Has).Select(id => loadout[id]));
        var devices = (stage.DeployInstanceIds ?? []).Where(loadout.Has).Select(id => loadout[id])
            .Where(p => loadout.Status[p.Index] is { Broken: false, Phase: PartPhase.Stowed }).ToArray();
        Add(StageAct.JettisonFairing, devices.Where(p => p.Definition.Fairing is not null));
        Add(StageAct.OpenParachute, devices.Where(p => p.Definition.Parachute is not null));
        return steps;
    }

    /// <summary>The steps of the next press that does anything; empty when there is none.</summary>
    public static IReadOnlyList<StageStep> NextSteps(CraftLoadout loadout) =>
        loadout.RemainingStages.Select(s => StepsOf(loadout, s)).FirstOrDefault(s => s.Count > 0) ?? [];

    /// <summary>Whether pressing for the next stage would change nothing.</summary>
    internal static bool NextIsEmpty(CraftLoadout loadout) => loadout.HasNextStage && StepsOf(loadout, loadout.RemainingStages[0]).Count == 0;

    public static StageCommand CommandOf(IReadOnlyList<StageStep> steps)
    {
        bool Does(StageAct act) => steps.Any(s => s.Act == act);
        return Does(StageAct.Separate) ? StageCommand.Separate : Does(StageAct.ReleaseSide) ? StageCommand.Release : Does(StageAct.Ignite)
            ? StageCommand.Ignition
            : Does(StageAct.JettisonFairing) ? StageCommand.Jettison : Does(StageAct.OpenParachute) ? StageCommand.DeployParachutes : StageCommand.None;
    }

    /// <summary>Full-throttle seconds to deliver a velocity change, staging on the way; infinite when the craft cannot.</summary>
    public static double BurnSeconds(IReadOnlyList<StageReadout> stages, double deltaV)
    {
        double seconds = 0;
        foreach (var stage in stages)
        {
            if (stage.DeltaV > 0 && stage.DeltaV >= deltaV - 1e-9)
                return seconds + stage.StartMassKg / stage.FlowKgPerSecond * (1 - Math.Exp(-deltaV / stage.ExhaustVelocity));
            seconds += stage.BurnSeconds; deltaV -= stage.DeltaV;
        }
        return deltaV <= 1e-9 ? seconds : double.PositiveInfinity;
    }
}
