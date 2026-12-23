using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Craft;

/// <summary>Ideal performance between two presses of the stage key.</summary>
/// <param name="Index">Stage that has just fired; -1 for whatever is already burning.</param>
/// <param name="Cost">Price of the hardware this stage leaves behind when the next one fires.</param>
public sealed record StageStats(int Index, double StartMassKg, double EndMassKg, double FuelKg,
    double ThrustSeaLevel, double ThrustVacuum, double TwrSeaLevel, double TwrVacuum,
    double DeltaVSeaLevel, double DeltaVVacuum, double BurnSeconds, double Cost);

/// <summary>Plays a staging sequence forward on paper. Shared by the hangar, the flight HUD and autopilots.</summary>
public static class StagePlanner
{
    /// <summary>Every stage of a fuelled craft on the pad.</summary>
    /// <param name="seaLevel">Pressure the sea-level figures are for, atm. Other worlds have thinner air.</param>
    public static IReadOnlyList<StageStats> Plan(CraftAssembly craft, double gravity = 9.80665, double seaLevel = 1)
    {
        int n = craft.Blueprint.Parts.Count; var masses = new double[n];
        for (int i = 0; i < n; i++) masses[i] = PartRules.LoadedMass(craft.DefinitionAt(i));
        var state = craft.CreateInitialState();
        return Plan(craft, masses, state.Tanks.Select(t => t.MassKg).ToArray(), state.Engines.Select(e => e.Armed).ToArray(), 0, gravity, seaLevel, seaLevel: seaLevel);
    }

    /// <param name="dryMasses">Everything but main propellant, per part.</param>
    /// <param name="fuel">Per tank, in the assembly's tank order.</param>
    /// <param name="armed">Per engine group.</param>
    /// <param name="nextStage">First stage not fired yet.</param>
    /// <param name="ambientPressure">When given, the first entry's sea-level figures use this pressure instead of the usual one.</param>
    /// <param name="shares">Per engine slot, the share of full thrust it may give; empty means all of it.</param>
    internal static IReadOnlyList<StageStats> Plan(CraftAssembly craft, ReadOnlySpan<double> dryMasses, ReadOnlySpan<double> fuel, ReadOnlySpan<bool> armed,
        int nextStage, double gravity, double ambientPressure = 1, ReadOnlySpan<double> shares = default, double seaLevel = 1)
    {
        var dry = dryMasses.ToArray(); var seaFuel = fuel.ToArray(); var vacuumFuel = fuel.ToArray(); var lit = armed.ToArray(); var limits = shares.ToArray();
        int parts = dry.Length; var gone = new bool[parts]; var result = new List<StageStats>(); var stages = craft.Blueprint.Stages;
        double cost = 0;
        for (int s = nextStage - 1; s < stages.Count; s++)
        {
            if (s >= nextStage)
            {
                foreach (int i in Dropped(craft, stages[s], gone)) gone[i] = true;
                foreach (string id in stages[s].DeployInstanceIds ?? []) { int i = craft.IndexOf(id); if (craft.DefinitionAt(i).Fairing is { } f) dry[i] = Math.Max(0, dry[i] - f.ShellMassKg); }
                for (int g = 0; g < lit.Length; g++) lit[g] |= stages[s].ArmEngineGroupIds.Contains(craft.Blueprint.EngineGroups[g].Id);
            }
            var next = s + 1 < stages.Count ? Dropped(craft, stages[s + 1], gone) : [];
            double shed = 0; foreach (int i in next) shed += craft.DefinitionAt(i).Cost;
            if (s + 1 >= stages.Count) for (int i = 0; i < parts; i++) if (!gone[i]) shed += craft.DefinitionAt(i).Cost;
            double pressure = Math.Min(1, s < nextStage ? ambientPressure : seaLevel), fuelBefore = Remaining(vacuumFuel);
            double start = Mass(vacuumFuel), seaStart = Mass(seaFuel);
            var spent = Awaited(craft, s + 1, lit, gone); var sea = Burn(seaFuel, pressure, spent); var vacuum = Burn(vacuumFuel, 0, spent);
            cost = shed; double burned = fuelBefore - Remaining(vacuumFuel);
            if (s < nextStage && burned <= 0) continue;
            result.Add(new(s, start, Mass(vacuumFuel), burned, sea.Thrust, vacuum.Thrust, sea.Thrust / (seaStart * gravity), vacuum.Thrust / (start * gravity), sea.DeltaV, vacuum.DeltaV, vacuum.Seconds, cost));
        }
        return result;

        double Mass(double[] tanks) { double m = 0; for (int i = 0; i < parts; i++) if (!gone[i]) m += dry[i]; return m + Remaining(tanks); }
        double Remaining(double[] tanks) { double m = 0; for (int t = 0; t < tanks.Length; t++) if (!gone[craft.TankParts[t]]) m += tanks[t]; return m; }

        // Runs until the engines about to be dropped are dry, or everything is when none are.
        (double DeltaV, double Thrust, double Seconds) Burn(double[] tanks, double pressure, HashSet<int> dropping)
        {
            double mass = Mass(tanks), deltaV = 0, seconds = 0, initial = -1; var engines = craft.EngineSlots;
            var flows = new double[tanks.Length];
            for (int guard = 0; guard < 256; guard++)
            {
                double thrust = 0, flow = 0, step = double.PositiveInfinity; bool waiting = false; Array.Clear(flows);
                for (int slot = 0; slot < engines.Length; slot++)
                {
                    var e = engines[slot]; double share = limits.Length == 0 ? 1 : limits[slot]; if (!lit[e.Group] || gone[e.Part] || share <= 0) continue;
                    double available = 0; foreach (int t in craft.Pool(e.Pool)) if (!gone[craft.TankParts[t]]) available += tanks[t];
                    if (available <= 1e-9) continue;
                    var (f, v) = CraftAssembly.Performance(craft.DefinitionAt(e.Part), pressure); f *= share; thrust += f; flow += f / v; waiting |= dropping.Contains(e.Part);
                    foreach (int t in craft.Pool(e.Pool)) if (!gone[craft.TankParts[t]]) flows[t] += f / v * tanks[t] / available;
                }
                if (initial < 0) initial = thrust;
                if (flow <= 0 || (dropping.Count > 0 && !waiting)) break;
                for (int t = 0; t < tanks.Length; t++) if (flows[t] > 0) step = Math.Min(step, tanks[t] / flows[t]);
                double after = mass - flow * step; if (after <= 0) break;
                deltaV += thrust / flow * Math.Log(mass / after); mass = after; seconds += step;
                for (int t = 0; t < tanks.Length; t++) if (flows[t] > 0) { tanks[t] -= flows[t] * step; if (tanks[t] < 1e-9) tanks[t] = 0; }
            }
            return (deltaV, Math.Max(0, initial), seconds);
        }
    }

    /// <summary>What leaves with the next burning engines to go; a stage lasts until those are dry, or until everything is when there are none.
    /// A press on the way there that only opens something, a fairing say, is not worth waiting for.</summary>
    /// <param name="stage">First stage not fired yet.</param>
    internal static HashSet<int> Awaited(CraftAssembly craft, int stage, bool[] lit, bool[] gone)
    {
        for (var stages = craft.Blueprint.Stages; stage < stages.Count; stage++)
        {
            var leaving = Dropped(craft, stages[stage], gone);
            foreach (var e in craft.EngineSlots) if (lit[e.Group] && !gone[e.Part] && leaving.Contains(e.Part)) return leaving;
            if (stages[stage].ArmEngineGroupIds.Count > 0) break;
        }
        return [];
    }

    internal static HashSet<int> Dropped(CraftAssembly craft, StageDefinition stage, bool[] gone)
    {
        return craft.Severed(stage.SeparatorInstanceIds.Select(craft.IndexOf).ToHashSet(), gone);
    }
}
