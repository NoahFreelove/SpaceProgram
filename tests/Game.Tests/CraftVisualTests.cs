using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Engine.Core;
using Game.Client.Visuals;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Models have to agree with the envelope the flight model weighs, stacks and lands on.</summary>
public class PartModelTests
{
    private static readonly IReadOnlyList<PartDefinition> Parts = new PartCatalog(TestWorld.Content).Parts;
    private static readonly double[] Openings = [0, .35, 1];

    private static (Vector3 Min, Vector3 Max, double Radius) Bounds(PartModel model)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue); double radius = 0;
        foreach (var p in model.Sections.SelectMany(s => s.Mesh.Positions)) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); radius = Math.Max(radius, Math.Sqrt(p.X * p.X + p.Z * p.Z)); }
        return (min, max, radius);
    }
    private static void None(IEnumerable<string> faults) { var list = faults.ToList(); Assert.True(list.Count == 0, string.Join("\n", list)); }

    private static IEnumerable<string> MeshFaults(string name, PartModel model)
    {
        if (model.Sections.Count == 0) yield return $"{name}: empty";
        foreach (var section in model.Sections)
        {
            section.Mesh.Validate();
            if (!section.Mesh.Positions.All(p => float.IsFinite(p.LengthSquared()))) yield return $"{name}: non-finite position";
            if (!section.Mesh.Uvs.All(uv => float.IsFinite(uv.LengthSquared()))) yield return $"{name}: non-finite uv";
            int bad = section.Mesh.Normals.Count(n => !(MathF.Abs(n.Length() - 1) < .01f)); if (bad > 0) yield return $"{name}: {bad} normals are not unit length";
        }
    }

    [Fact]
    public void Every_catalogue_part_has_a_valid_model_at_any_opening() =>
        None(Parts.SelectMany(p => { var model = PartModels.Create(p); return Openings.SelectMany(o => MeshFaults($"{p.Id}@{o}", model.Flatten(o))); }));

    [Fact]
    public void Every_archetype_builds_in_every_size() =>
        None(PartModels.Archetypes.Append("KindFromAMod").SelectMany(a => Enum.GetValues<PartSize>().SelectMany(size =>
        {
            double d = PartRules.Diameter(size); return MeshFaults($"{a}-{size}", PartModels.Create(new PartShape(a, d, d, d, size, EngineRole.HeavyLift)).Flatten(1));
        })));

    [Fact]
    public void Stack_parts_fill_the_height_between_their_ports()
    {
        IEnumerable<string> Check(PartDefinition p)
        {
            var (min, max, radius) = Bounds(PartModels.Create(p).Flatten(0)); double h = PartDimensions.Height(p), r = PartDimensions.Radius(p), slack = .02 + .015 * r;
            bool collar = p.Kind == PartKind.Parachute; // packs down to the narrow top of the capsule beneath it
            if (Math.Abs(min.Y) > slack) yield return $"{p.Id}: starts at {min.Y:F3}";
            if (p.Kind != PartKind.Fairing && Math.Abs(max.Y - h) > slack) yield return $"{p.Id}: ends at {max.Y:F3}, height {h:F3}";
            if (p.Kind != PartKind.Fairing && (radius > r * 1.12 + .02 || (!collar && radius < r * .8))) yield return $"{p.Id}: radius {radius:F3}, envelope {r:F3}";
        }
        None(Parts.Where(p => !PartDimensions.IsSurfacePart(p) && p.Kind != PartKind.RadialDecoupler).SelectMany(Check));
    }

    [Fact]
    public void Side_parts_stay_within_their_folded_and_open_depth()
    {
        IEnumerable<string> Check(PartDefinition p)
        {
            var model = PartModels.Create(p); double slack = .06 + .05 * PartDimensions.Depth(p);
            double folded = Bounds(model.Flatten(0)).Max.X, open = Bounds(model.Flatten(1)).Max.X;
            if (folded > PartDimensions.FoldedDepth(p) + slack) yield return $"{p.Id}: folded reaches {folded:F3}, allowed {PartDimensions.FoldedDepth(p):F3}";
            if (p.Kind is not (PartKind.Parachute or PartKind.LandingLeg) && open > PartDimensions.Depth(p) + slack) yield return $"{p.Id}: open reaches {open:F3}, allowed {PartDimensions.Depth(p):F3}";
        }
        None(Parts.Where(PartDimensions.IsSurfacePart).SelectMany(Check));
    }

    [Fact]
    public void Landing_feet_reach_the_ground_the_simulation_stands_on()
    {
        IEnumerable<string> Check(PartDefinition p)
        {
            var (min, max, radius) = Bounds(PartModels.Create(p).Flatten(1)); double d = 2 * PartDimensions.Radius(p);
            if (p.Leg is { } leg) { if (Math.Abs(min.Y + leg.DropMeters) > .05 * d + .03) yield return $"{p.Id}: foot at {min.Y:F3}, contact at {-leg.DropMeters:F3}"; }
            else { if (Math.Abs(min.Y + 1.4 * d) > .05 * d) yield return $"{p.Id}: feet at {min.Y:F3}, contact at {-1.4 * d:F3}"; if (Math.Abs(radius - .82 * d) > .15 * d) yield return $"{p.Id}: stance {radius:F3}, contact {.82 * d:F3}"; }
        }
        None(Parts.Where(p => p.Kind is PartKind.LandingGear or PartKind.LandingLeg).SelectMany(Check));
    }

    [Fact]
    public void Nozzles_fit_under_the_stage_above_without_touching_each_other()
    {
        IEnumerable<string> Check(PartDefinition p)
        {
            var bells = EngineLayout.Of(p); double r = PartRules.Diameter(p.Bottom) / 2;
            foreach (var b in bells) if (Math.Sqrt(b.X * b.X + b.Z * b.Z) + b.ExitRadius > r * 1.02) yield return $"{p.Id}: bell reaches past the hull";
            for (int i = 0; i < bells.Count; i++) for (int j = 0; j < i; j++)
                if (Math.Sqrt(Math.Pow(bells[i].X - bells[j].X, 2) + Math.Pow(bells[i].Z - bells[j].Z, 2)) < bells[i].ExitRadius + bells[j].ExitRadius) yield return $"{p.Id}: bells {j} and {i} overlap";
        }
        None(Parts.Where(p => p.Kind == PartKind.Engine).SelectMany(Check));
    }
}

public class FlightEffectTests
{
    private static Particle Puff(float life = 1) => new() { Position = new(7e5, 0, 0), Life = life };

    [Fact]
    public void Particle_pool_never_grows_and_refuses_broken_particles()
    {
        var pool = new ParticlePool(64);
        pool.Add(Puff() with { Position = new(double.NaN, 0, 0) }); pool.Add(Puff() with { Velocity = new(double.PositiveInfinity, 0, 0) }); pool.Add(Puff(0)); pool.Add(Puff(float.NaN));
        Assert.Equal(0, pool.Count);
        for (int i = 0; i < 500; i++) pool.Add(Puff());
        Assert.Equal(64, pool.Count); Assert.Equal(64, pool.Capacity);
        pool.Step(2, 0); Assert.Equal(0, pool.Count);
    }

    [Fact]
    public void Smoke_does_not_sink_through_the_ground()
    {
        var pool = new ParticlePool(1); pool.Add(Puff(60) with { Velocity = new(-50, 3, 0), Floor = 7e5 });
        for (int i = 0; i < 200; i++) { pool.Step(.02, 3.5e12); Assert.True(pool.Items[0].Position.Length >= 7e5 - 1e-6); }
    }

    private static void Tick(FlightVisuals visuals, FlightSession session, int count, Action<int>? each = null)
    { for (int i = 0; i < count; i++) { session.Tick(); visuals.Update(session); each?.Invoke(i); } }

    [Fact]
    public void Launch_builds_a_cloud_within_the_particle_budget_that_clears_after_shutdown()
    {
        using var visuals = new FlightVisuals(null!); var session = TestWorld.Flight(); visuals.Update(session);
        session.Controls.Throttle = 1; session.Stage(); int peak = 0;
        Tick(visuals, session, 1000, _ => peak = Math.Max(peak, visuals.ParticleCount));
        Assert.InRange(peak, 300, FlightEffects.MaxParticles);
        session.Controls.Throttle = 0; Tick(visuals, session, 4500);
        Assert.True(visuals.ParticleCount < peak / 4, $"{visuals.ParticleCount} of {peak} particles are still alive 90 s after shutdown");
    }

    /// <summary>The hangar paints parts on several threads. A table filled on demand lost entries there and could throw.</summary>
    [Fact]
    public void Engine_layouts_are_complete_before_anyone_asks()
    {
        var table = typeof(EngineLayout).GetFields(BindingFlags.NonPublic | BindingFlags.Static).Single(f => f.FieldType.Name.Contains("Dictionary"));
        Assert.StartsWith("FrozenDictionary", table.FieldType.Name);
        foreach (var role in Enum.GetValues<EngineRole>()) foreach (var size in Enum.GetValues<PartSize>())
            Assert.Same(EngineLayout.Of(role, size), EngineLayout.Of(role, size));
    }

    [Fact]
    public void Powered_ascent_makes_no_garbage_once_warm()
    {
        using var visuals = new FlightVisuals(null!); var session = TestWorld.Flight(); visuals.Update(session);
        session.Controls.Throttle = 1; session.Stage(); Tick(visuals, session, 600);
        var bytes = new long[300];
        for (int i = 0; i < bytes.Length; i++)
        {
            session.Tick(); long before = GC.GetAllocatedBytesForCurrentThread();
            visuals.Update(session); bytes[i] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        // A collection set off by another test moves this thread's counter by up to 8 KB although nothing was allocated here.
        // That touches single updates; garbage made by the effects would show in all of them.
        Assert.True(bytes.Order().SkipLast(5).Sum() < 300 * 16, "Bytes by update: " + string.Join(", ", bytes.Select((b, i) => (b, i)).Where(x => x.b > 0).Select(x => $"{x.i}: {x.b}")));
    }

    [Fact]
    public void Repeated_explosions_stay_within_both_caps()
    {
        using var visuals = new FlightVisuals(null!); var session = TestWorld.Flight(); visuals.Update(session); Tick(visuals, session, 2);
        for (int i = 0; i < 60; i++) visuals.On(new FlightEvent(FlightEventKind.Destroyed, session.Clock.CurrentSeconds, session.Active.VesselName, "Lost"), session);
        Assert.InRange(visuals.DebrisCount, 1, FlightEffects.MaxDebris); Assert.InRange(visuals.ParticleCount, 1, FlightEffects.MaxParticles);
        Tick(visuals, session, 50); Assert.InRange(visuals.DebrisCount, 0, FlightEffects.MaxDebris);
    }

    [Fact]
    public void Effects_leave_the_simulation_untouched()
    {
        FlightSession plain = TestWorld.Flight(), shown = TestWorld.Flight(); using var visuals = new FlightVisuals(null!); visuals.Update(shown);
        foreach (var s in new[] { plain, shown }) { s.Controls.Throttle = 1; s.Stage(); }
        for (int i = 0; i < 600; i++) plain.Tick();
        Tick(visuals, shown, 600);
        Assert.Equal(plain.Vessel.ParentRelativeState(plain.Clock.CurrentSeconds), shown.Vessel.ParentRelativeState(shown.Clock.CurrentSeconds));
    }

    [Fact]
    public void Shock_glow_belongs_to_entry_not_to_ascent()
    {
        // Peak of a reference launcher's climb, then of a capsule coming back from low orbit.
        Assert.True(EffectLight.HeatLevel(2.15e8, 977) < .01); Assert.True(EffectLight.HeatLevel(1.59e8, 1330) < .02);
        Assert.True(EffectLight.HeatLevel(4.3e8, 2164) > .7); Assert.Equal(0, EffectLight.HeatLevel(0, 2500));
    }
}
