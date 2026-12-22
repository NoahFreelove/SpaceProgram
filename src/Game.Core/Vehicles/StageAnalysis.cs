using System;
using System.Collections.Generic;
using System.Linq;
using Game.Craft;

namespace Game.Core.Vehicles;

/// <summary>What one remaining stage can do. Index counts down to 0, the last stage to burn.</summary>
/// <param name="ExhaustVelocity">Effective value over all engines burning together, m/s.</param>
public sealed record StageReadout(int Index, IReadOnlyList<InstalledPart> Engines, IReadOnlyList<InstalledPart> Parts, double StartMassKg, double FuelKg, double FuelCapacityKg,
    double ThrustNewtons, double ExhaustVelocity)
{
    public double DeltaV => ExhaustVelocity > 0 && FuelKg > 0 ? ExhaustVelocity * Math.Log(StartMassKg / (StartMassKg - FuelKg)) : 0;
    public double FlowKgPerSecond => ExhaustVelocity > 0 ? ThrustNewtons / ExhaustVelocity : 0;
    public double BurnSeconds => FlowKgPerSecond > 0 ? FuelKg / FlowKgPerSecond : 0;
}

/// <summary>Walks a craft's staging sequence without changing it.</summary>
public static class StageAnalysis
{
    /// <summary>Remaining stages, the one burning now first. Ambient pressure (atm) applies to it alone; later ones are rated in vacuum.</summary>
    public static IReadOnlyList<StageReadout> Stages(CraftLoadout loadout, double pressureAtm = 0)
    {
        var found = new List<StageReadout>(); var assembly = loadout.Assembly; var state = loadout.State; int count = assembly.Blueprint.Stages.Count - state.NextStage;
        for (int i = 0; i <= count; i++)
        {
            var current = i == 0 ? loadout : new CraftLoadout(assembly.Blueprint, state); double p = i == 0 ? Math.Clamp(pressureAtm, 0, 1) : 0, thrust = 0, flow = 0;
            foreach (var d in current.ActiveEngines.Select(e => e.Definition))
            {
                double t = d.ThrustNewtons * (1 + p * (d.SeaLevelThrustFactor - 1));
                thrust += t; flow += t / (d.ExhaustVelocity * (1 + p * (d.SeaLevelExhaustFactor - 1)));
            }
            SeparatedComponent? next = null; IReadOnlyList<InstalledPart> own = current.Parts;
            if (current.HasNextStage)
            {
                var burning = current.ActiveTankIds;
                state = state with { Tanks = state.Tanks.Select(t => burning.Contains(t.InstanceId) ? t with { MassKg = 0 } : t).ToArray() };
                next = assembly.PlanSeparation(state).Components[0]; var kept = next.Blueprint.Parts.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
                own = current.Parts.Where(x => !kept.Contains(x.Id)).ToArray();
            }
            found.Add(new(count - i, current.ActiveEngines.ToArray(), own, assembly.ComputeMass(current.State).MassKg, current.ActiveFuelKg, current.ActiveFuelCapacityKg, thrust, flow > 0 ? thrust / flow : 0));
            if (next is null) break;
            assembly = CraftAssembly.Compile(next.Blueprint); state = next.State;
        }
        return found;
    }

    /// <summary>Full-throttle seconds to deliver a velocity change, staging on the way; infinite when the craft cannot.</summary>
    public static double BurnSeconds(IReadOnlyList<StageReadout> stages, double deltaV)
    {
        double seconds = 0;
        foreach (var stage in stages)
        {
            if (stage.DeltaV >= deltaV - 1e-9) return stage.FlowKgPerSecond > 0 ? seconds + stage.StartMassKg / stage.FlowKgPerSecond * (1 - Math.Exp(-deltaV / stage.ExhaustVelocity)) : deltaV <= 1e-9 ? seconds : double.PositiveInfinity;
            seconds += stage.BurnSeconds; deltaV -= stage.DeltaV;
        }
        return deltaV <= 1e-9 ? seconds : double.PositiveInfinity;
    }
}
