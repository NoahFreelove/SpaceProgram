using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.World;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>A place to be heavy on.</summary>
/// <param name="Pressure">Air at the datum, atm; 0 where there is none.</param>
/// <param name="Air">The same air, for flying through it; Terra's when not given.</param>
internal sealed record Ground(string Name, double Gravity, double Pressure, AscentAir? Air = null)
{
    internal bool HasAir => Pressure > 0;

    /// <param name="home">The world the craft is launched from, which comes first.</param>
    internal static IReadOnlyList<Ground> Of(StarSystem system, string home) => system.Bodies.Where(b => b.Parent is not null)
        .OrderByDescending(b => b.Name == home)
        .Select(b => new Ground(b.Name, b.GravitationalParameter / (b.Radius * b.Radius), BodyInfo.SurfacePressureAtm(b), b.Atmosphere is { } air ? new(air.SeaLevelDensity, air.ScaleHeight, air.TopAltitude) : null)).ToArray();
}

/// <summary>One stage of the list, by its place in the design rather than in the blueprint, which leaves empty ones out.</summary>
internal sealed record StageFigures(int Index, double DeltaV, double Twr, double BurnSeconds);

/// <summary>The craft's numbers for one place and one kind of air.</summary>
/// <param name="Manner">How it keeps its nose forward on the way up; null where there is no air, or for a craft that stays on the ground.</param>
internal sealed record CraftFigures(double DeltaV, double LaunchTwr, IReadOnlyList<StageFigures> Stages, AscentManner? Manner)
{
    internal static CraftFigures Of(CraftAssembly craft, Ground ground, bool vacuum)
    {
        // Without air there is no sea level to speak of.
        bool thin = vacuum || !ground.HasAir; var plan = StagePlanner.Plan(craft, ground.Gravity, ground.Pressure);
        var stages = plan.Select(s => new StageFigures(DesignIndex(craft, s.Index), thin ? s.DeltaVVacuum : s.DeltaVSeaLevel, ground.HasAir && !vacuum
            ? s.TwrSeaLevel : s.TwrVacuum, s.BurnSeconds)).ToArray();
        var first = plan.FirstOrDefault(s => s.ThrustVacuum > 0);
        double launch = first is null ? 0 : ground.HasAir ? first.TwrSeaLevel : first.TwrVacuum;
        // The first engines to burn do so on the ground, whatever air the rest is reckoned for.
        if (first is not null) stages = stages.Select(s => s.Index == DesignIndex(craft, first.Index) ? s with { Twr = launch } : s).ToArray();
        return new(stages.Sum(s => s.DeltaV), launch, stages, ground.HasAir ? AscentStability.Of(craft, ground.Gravity, ground.Air)?.Manner : null);
    }
    private static int DesignIndex(CraftAssembly craft, int stage) =>
        stage < 0 ? -1 : int.TryParse(craft.Blueprint.Stages[stage].Id.AsSpan(craft.Blueprint.Stages[stage].Id.LastIndexOf('-') + 1),
            CultureInfo.InvariantCulture, out int n) ? n - 1 : stage;

    /// <summary>Line of thrust of the engines that lift the craft off the pad: where it acts and which way it pushes, craft metres.</summary>
    internal static (Vec3d At, Vec3d Push)? LiftOff(CompiledDesign compiled)
    {
        if (compiled.Assembly is not { } craft) return null;
        var definitions = craft.Blueprint.Definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        // An engine in no stage burns from the start, along with those of the first.
        var later = craft.Blueprint.Stages.SkipWhile(s => s.ArmEngineGroupIds.Count == 0).Skip(1).SelectMany(s => s.ArmEngineGroupIds)
            .Except(craft.Blueprint.Stages.FirstOrDefault(s => s.ArmEngineGroupIds.Count > 0)?.ArmEngineGroupIds ?? []).ToHashSet(StringComparer.Ordinal);
        double total = 0; Vec3d at = Vec3d.Zero, push = Vec3d.Zero;
        for (int i = 0; i < craft.Blueprint.Parts.Count; i++)
        {
            var part = definitions[craft.Blueprint.Parts[i].DefinitionId];
            if (!part.HasEngine || later.Contains(craft.Blueprint.Parts[i].Id)) continue;
            total += part.ThrustNewtons; at += craft.Poses[i].Position * part.ThrustNewtons;
            push += craft.Poses[i].Orientation.Rotate(Vec3d.UnitY) * part.ThrustNewtons;
        }
        return total <= 0 ? null : (at / total, push.Normalized());
    }

    /// <summary>In words, whether it will fly pointy end first.</summary>
    internal static string Words(AscentManner manner) => manner switch
    { AscentManner.Steady => "Steady", AscentManner.Steered => "Needs steering", _ => "Unstable" };
}
