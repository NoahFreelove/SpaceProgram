using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>What the hangar promises for each stage against the same craft burned tick by tick and taken apart by the flight's own rules.</summary>
public sealed class StagePlanTests(ITestOutputHelper output)
{
    private static readonly PartCatalog Catalog = CraftDesignTests.Catalog;

    private sealed record Flown(double Start, double End, double DeltaV, double Seconds);

    /// <summary>Full throttle, pressing for the next stage once the engines that go next have nothing left, or everything is dry.</summary>
    private static List<Flown> Fly(CraftLoadout craft, double pressure)
    {
        const double dt = .05; var found = new List<Flown>();
        while (true)
        {
            double start = craft.MassKg, deltaV = 0, seconds = 0; var slots = craft.Assembly.EngineSlots; int[] leaving = [];
            for (int k = craft.State.NextStage; k < craft.Assembly.Blueprint.Stages.Count && leaving.Length == 0; k++)
            {
                var kept = craft.Assembly.PlanSeparation(craft.State with { NextStage = k }).Components[0].Blueprint.Parts.Select(p => p.Id).ToHashSet();
                leaving = Enumerable.Range(0, slots.Length).Where(e => craft.Armed[craft.Assembly.EngineSlots[e].Group] && !kept.Contains(craft.Parts[craft.Assembly.EngineSlots[e].Part].Id)).ToArray();
                if (craft.Assembly.Blueprint.Stages[k].ArmEngineGroupIds.Count > 0) break;
            }
            while (true)
            {
                double before = craft.MassKg; craft.Burn(1, dt, pressure); double thrust = craft.Outputs.Sum(o => o.MaxThrustNewtons * o.Throttle), burned = before - craft.MassKg; if (thrust <= 0) break;
                deltaV += thrust * dt / (before - burned / 2); seconds += dt; if (leaving.Length > 0 && leaving.All(e => craft.Outputs[e].Throttle <= 0)) break;
            }
            found.Add(new(start, craft.MassKg, deltaV, seconds)); if (!craft.HasNextStage) return found;
            var stage = craft.RemainingStages[0]; foreach (string id in stage.DeployInstanceIds ?? []) craft.Status[craft[id].Index].Phase = PartPhase.Deployed;
            if (stage.SeparatorInstanceIds.Count == 0) { craft.AdvanceStage(stage); continue; }
            var rest = craft.Assembly.PlanSeparation(craft.State).Components[0]; craft = new(rest.Blueprint, rest.State, rest.Blueprint.Parts.Select(p => craft.Status[craft[p.Id].Index]).ToArray());
        }
    }

    private void Compare(string name, CraftDesign design)
    {
        foreach (double pressure in new[] { 0.0, 1 })
        {
            var plan = Catalog.Build(design).PlanStages(1); var flown = Fly(Catalog.Build(design), pressure); double promised = plan.Sum(s => pressure > 0 ? s.DeltaVSeaLevel : s.DeltaVVacuum), had = flown.Sum(f => f.DeltaV);
            if (Math.Abs(promised - had) > 2 + .004 * had)
            {
                output.WriteLine($"{name} at {pressure}: promised {promised:0}, had {had:0}"); output.WriteLine(System.Text.Json.JsonSerializer.Serialize(design, Game.Core.Content.GameJson.Options));
                foreach (var s in plan) output.WriteLine($"  plan {s.Index}: {s.StartMassKg:0} to {s.EndMassKg:0} kg, {(pressure > 0 ? s.DeltaVSeaLevel : s.DeltaVVacuum):0} m/s, {s.BurnSeconds:0} s"); foreach (var f in flown) output.WriteLine($"  flown: {f.Start:0} to {f.End:0} kg, {f.DeltaV:0} m/s, {f.Seconds:0} s");
                Assert.Fail($"{name} at {pressure} atm: promised {promised:0}, had {had:0}");
            }
        }
    }

    [Fact]
    public void EveryReadyMadeCraftHasTheDeltaVTheHangarPromises() { foreach (var design in PartCatalog.StockCrafts(TestWorld.Content)) Compare(design.Name, design); }

    /// <summary>Shedding the fairing before the boosters go is one more press on the way, not a reason to carry empty boosters until the core is dry.</summary>
    [Fact]
    public void AFairingBetweenTwoStagesCostsNothing()
    {
        CraftDesign Craft(params string[][] stages) => new("mast", "Mast", [new("probe", "probe-S"), new("release", "decoupler-S", "probe"), new("shroud", "fairing-S", "release"), new("tank", "tank-S-long", "shroud"), new("engine", "starter-S", "tank"),
            new("hold", "radial-S", "tank", DesignSocket.Side, 0, 1, 2), new("booster", "solid-S", "hold", DesignSocket.Side)], stages);
        CraftLoadout late = Catalog.Build(Craft(["engine", "booster"], ["hold"], ["shroud"], ["release"])), early = Catalog.Build(Craft(["engine", "booster"], ["shroud"], ["hold"], ["release"]));
        double usual = late.PlanStages().Sum(s => s.DeltaVVacuum), other = early.PlanStages().Sum(s => s.DeltaVVacuum); output.WriteLine($"boosters first {usual:0} m/s, fairing first {other:0}");
        Assert.InRange(other, usual - 1, usual + 400);
        // In flight the lamp for the next stage has to light when the boosters are dry, whatever the next press does.
        early.AdvanceStage(early.RemainingStages[0]); for (int i = 0; i < 100000 && early.Throttles.Where((_, e) => early.Assembly.DefinitionAt(early.Assembly.EngineSlots[e].Part).IsSolid).Any(t => t > 0) | i == 0; i++) early.Burn(1, .02, 0);
        Assert.True(early.ThrustAt(1, 0) > 0); Assert.InRange(StageAnalysis.Stages(early)[0].DeltaV, 0, 1);
    }

    [Fact]
    public void AnyCraftHasTheDeltaVTheHangarPromises()
    {
        string[] shelf = Catalog.Parts.Where(p => p.HasEngine || p.IsSeparator || p.Kind == PartKind.Tank || p.Fairing is not null || p.IsCommand).Select(p => p.Id).ToArray(); int flew = 0;
        for (int run = 0; run < 30; run++)
        {
            var random = new Random(run); var editor = new CraftEditor(Catalog); editor.Add(random.Next(2) == 0 ? "command-S" : "probe-S");
            for (int i = 0; i < 60; i++)
            {
                var ports = editor.OpenPorts(); string part = shelf[random.Next(shelf.Length)];
                if (random.Next(3) > 0 && ports.Count > 0) { var port = ports[random.Next(ports.Count)]; editor.Add(part, new(port.PartId, port.Socket)); }
                else { var onto = editor.Design.Parts[random.Next(editor.Design.Parts.Count)]; editor.Add(part, new(onto.Id, DesignSocket.Side, random.Next(360), random.NextDouble() * PartDimensions.Height(Catalog[onto.Part]), random.Next(1, 5))); }
                if (editor.Stats?.PartCount > 60) editor.Undo();
            }
            Assert.DoesNotContain(editor.Issues, i => i.Code is "not-staged" or "stage-order" or "stage-duplicate");
            if (random.Next(3) == 0) for (int i = 0; i < 6; i++) editor.MoveStage(random.Next(6), random.Next(6));
            if (!editor.Compiled.CanFly) continue; Compare($"run {run}", editor.Design); flew++;
        }
        output.WriteLine($"{flew} flew"); Assert.True(flew > 20);
    }
}
