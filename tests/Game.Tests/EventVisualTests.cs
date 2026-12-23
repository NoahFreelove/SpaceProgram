using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Core;
using Engine.Sim;
using Game.Client.Visuals;
using Game.Core.Flight;
using Game.Rendering;
using Xunit;

namespace Game.Tests;

/// <summary>The rules behind what universe events look like, and that the pictures agree with the simulation.</summary>
public class EventVisualTests
{
    /// <summary>Deflection for a horizon of 1. Reference values computed offline with a stdlib Python script: the Schwarzschild orbit integral
    /// 2 ∫ du / sqrt(1/b² - u² + u³) - π from 0 to its root u1, with u = u1 - t² to remove the end singularity, midpoint rule, 20000 steps.</summary>
    [Theory]
    [InlineData(.025, .0195226)]
    [InlineData(.175, .1499629)]
    [InlineData(.325, .3102630)]
    [InlineData(.475, .5162719)]
    [InlineData(.625, .8005232)]
    [InlineData(.775, 1.2482990)]
    [InlineData(.925, 2.2619906)]
    public void Light_bends_as_general_relativity_says(double criticalOverImpact, double expected) =>
        Assert.InRange(Lensing.Deflection(Lensing.CriticalImpact / criticalOverImpact), expected - 1e-3, expected + 1e-3);

    // ---- limits: the desktop is drawn by the same GPU -----------------------

    private static readonly string[] EventShaders = ["lens.frag", "lenssky.frag", "lensstar.vert", "rubble.frag", "rubblemap.vert", "rubblemap.frag", "rock.vert",
        "rock.frag", "burst.frag", "upsample.frag", "scar.frag", "fracture.frag", "ejecta.vert", "ejecta.frag", "trail.vert", "trail.frag", "events.glsl",
        "highsun.glsl", "flash.frag"];

    public static TheoryData<string> EventShaderNames() => [.. EventShaders];

    /// <summary>A loop that runs as often as a uniform says can hold the GPU, and with it the whole desktop, for as long as a wrong number tells it to.</summary>
    [Theory]
    [MemberData(nameof(EventShaderNames))]
    public void Every_loop_of_an_event_shader_ends_at_a_number_fixed_when_it_is_compiled(string file)
    {
        using var reader = new StreamReader(typeof(SceneRenderer).Assembly.GetManifestResourceStream(file)!); string text = reader.ReadToEnd();
        text = Regex.Replace(text, "//.*", ""); Assert.DoesNotMatch(@"\bwhile\b|\bdo\b", text);
        foreach (var quality in Enum.GetValues<RenderQuality>())
        {
            var fixed_ = EventBudget.For(quality).Defines.Select(d => d.Split(' ', 2)).ToDictionary(d => d[0], d => d[1]);
            int Limit(string word) => int.Parse(fixed_.GetValueOrDefault(word, word));   // throws for anything but a number or one of the limits
            foreach (Match loop in Regex.Matches(text, @"\bfor\s*\(([^;]*);([^;]*);"))
            {
                var counter = Regex.Match(loop.Groups[1].Value, @"^int (\w+) = 0$"); Assert.True(counter.Success, loop.Value);
                var end = Regex.Match(loop.Groups[2].Value.Trim(), $@"^{counter.Groups[1].Value} < (\w+)( && [^|]*)?$"); Assert.True(end.Success, loop.Value);
                Assert.InRange(Limit(end.Groups[1].Value), 1, 64);
            }
            // The two functions they share that take their number of steps from the caller.
            foreach (Match call in Regex.Matches(text, @"\b(?:airTo|integrateAir)\((?:[^()]|\([^()]*\))*\)"))
            {
                var words = call.Value[(call.Value.IndexOf('(') + 1)..^1].Split(','); string steps = words[call.Value.StartsWith("airTo") ? ^2 : ^3].Trim();
                Assert.InRange(Limit(steps.Split(' ')[0]), 1, 8);
            }
        }
    }

    [Fact]
    public void A_lower_quality_never_asks_for_more()
    {
        // Samples for each pixel of the screen, and pieces for each frame, in the order of what they cost.
        static double[] Work(EventBudget b) =>
        [
            b.Detail, (b.LensSteps + b.LensedBodies) / Math.Pow(b.LensScale, 2), b.LensSky, b.RingSteps / Math.Pow(b.RingScale, 2), b.MapAngles * b.MapRadii,
            b.MapClouds / (double)b.MapFrames, b.BurstSteps * (1 + b.BurstShade) / Math.Pow(b.BurstScale, 2), b.RockCuts, b.Rocks, 1 / b.RockPixels,
            b.FineRocks * Math.Pow(4, b.FineSplits), b.Ejecta, b.Portrait, b.LensReads / Math.Pow(b.LensScale, 2), b.RingReads / Math.Pow(b.RingScale, 2),
            b.BurstReads / Math.Pow(b.BurstScale, 2), b.ScarReads, b.FractureReads,
        ];
        var low = Work(EventBudget.For(RenderQuality.Low)); var medium = Work(EventBudget.For(RenderQuality.Medium)); var high = Work(EventBudget.For(RenderQuality.High));
        for (int i = 0; i < low.Length; i++) { Assert.True(low[i] <= medium[i], $"{i}: {low[i]} > {medium[i]}"); Assert.True(medium[i] <= high[i], $"{i}: {medium[i]} > {high[i]}"); }
        // What an integrated GPU gets by default has to be much cheaper, not a little.
        foreach (int i in new[] { 1, 3, 5, 6, 10 }) Assert.True(low[i] * 4 < high[i], $"{i}: {low[i]} against {high[i]}");
    }

    /// <summary>Loading another flight kept the map of the old ring for a few frames, or for ten minutes when both were at the same time of the clock.</summary>
    [Fact]
    public void The_map_of_a_ring_follows_its_pieces_and_never_outlives_its_flight()
    {
        object flight = new(), other = new(); var pace = new MapPace(); Assert.True(pace.Due(flight, 7, 3)); for (int i = 0; i < 9; i++) Assert.False(pace.Due(flight, 7, 3));
        Assert.True(pace.Due(flight, 8, 3)); Assert.Equal([false, false, true, false], Enumerable.Range(9, 4).Select(stamp => pace.Due(flight, stamp, 3)));
        Assert.True(pace.Due(other, 12, 3)); Assert.False(pace.Due(other, 12, 3)); Assert.True(pace.Due(flight, 12, 3));
    }

    [Fact]
    public void What_an_event_may_draw_on_never_leaves_its_target()
    {
        Assert.Equal((0, 0, 1600, 900), SceneRenderer.Within(null, 1600, 900));
        Assert.Equal((10, 20, 30, 40), SceneRenderer.Within((10, 20, 30, 40), 1600, 900));
        Assert.Equal((790, 440, 10, 10), SceneRenderer.Within((790, 440, 11, 11), 800, 450));
        Assert.Equal((0, 0, 5, 7), SceneRenderer.Within((-5, -3, 10, 10), 800, 450));
        Assert.Equal(0, SceneRenderer.Within((900, 20, 10, 10), 800, 450).Width);
    }

    /// <summary>Two kinds of texture on one unit make a draw invalid, and which driver minds is a matter of luck.</summary>
    [Fact]
    public void No_program_reads_two_kinds_of_texture_from_one_unit()
    {
        var shaders = typeof(SceneRenderer).Assembly.GetManifestResourceNames().Where(n => Regex.IsMatch(n, @"\.(vert|frag|comp)$")).ToList(); Assert.True(shaders.Count > 40);
        foreach (string shader in shaders.Where(n => !n.EndsWith(".vert")))
        {
            string partner = shader == "giant.frag" ? "planet.vert" : Path.ChangeExtension(shader, ".vert"), text = ShaderProgram.Load(shader);
            if (shader.EndsWith(".frag") && shaders.Contains(partner)) text += ShaderProgram.Load(partner);
            foreach (var unit in Regex.Matches(text, @"binding = (\d+)\) uniform (\w*sampler\w+)").GroupBy(m => m.Groups[1].Value))
                Assert.True(unit.Select(m => m.Groups[2].Value).Distinct().Count() == 1, $"{shader}: unit {unit.Key}");
        }
    }

    [Fact]
    public void A_portrait_is_no_larger_than_the_world_deserves()
    {
        Assert.Equal(64, SceneRenderer.PortraitSize(6, 384)); Assert.Equal(320, SceneRenderer.PortraitSize(43, 384));
        Assert.Equal(384, SceneRenderer.PortraitSize(500, 384)); Assert.Equal(128, SceneRenderer.PortraitSize(43, 128));
    }

    [Fact]
    public void A_portrait_is_painted_looking_straight_at_its_sitter()
    {
        var camera = QuatD.FromAxisAngle(new Vec3d(.3, -.8, .5).Normalized(), 2.1);
        foreach (var direction in new Vec3d[] { new(1, 0, 0), new(.2, -.9, .4), camera.Rotate(-Vec3d.UnitZ), camera.Rotate(Vec3d.UnitZ) })
        {
            var turned = SceneRenderer.Turned(camera, direction.Normalized()); Assert.True((turned.Rotate(-Vec3d.UnitZ) - direction.Normalized()).Length < 1e-9);
        }
    }

    [Fact]
    public void A_meteor_fades_along_its_train()
    {
        Assert.Equal(1, WorldEventVisuals.MeteorTrain(0)); Assert.Equal(0, WorldEventVisuals.MeteorTrain(1));
        for (double x = .1; x <= 1; x += .1) Assert.True(WorldEventVisuals.MeteorTrain(x) < WorldEventVisuals.MeteorTrain(x - .1));
    }

    [Fact]
    public void The_visitor_reads_from_terra_long_before_it_is_resolved()
    {
        double horizon = Lensing.HorizonRadius(2e12), distance = 1.2e7; Assert.InRange(horizon, 79e3, 81e3);
        Assert.InRange(Lensing.EinsteinAngle(horizon, distance) / Lensing.ShadowAngle(horizon, distance), 5, 9);
        Assert.True(Lensing.EinsteinAngle(horizon, 1e9) > 4 * Math.PI / 3 / 900);   // wider than four pixels from 80 lunar distances
    }

    [Fact]
    public void Blast_front_is_continuous_and_arrival_is_its_inverse()
    {
        const double energy = 4e16, density = 1.225; double before = 0;
        for (double t = .01; t < 400; t *= 1.13)
        {
            double r = EventPhysics.ShockRadius(energy, density, t); Assert.True(r > before); before = r;
            Assert.InRange(EventPhysics.ShockArrival(energy, density, r) / t, .999, 1.001);
        }
        Assert.InRange(EventPhysics.ShockArrival(energy, density, 56000), 120, 165);   // the Cape hears first light minutes after it sees it
    }

    [Fact]
    public void Ground_wave_shakes_first_and_only_those_on_the_ground()
    {
        const double energy = 4e16, far = 56000; double arrival = far / EventPhysics.GroundWaveSpeed, blast = EventPhysics.ShockArrival(energy, 1.225, far);
        Assert.Equal(0, EventPhysics.Tremble(energy, 1.225, far, arrival - .1, true)); Assert.True(EventPhysics.Tremble(energy, 1.225, far, arrival + 1, true) > .1);
        Assert.Equal(0, EventPhysics.Tremble(energy, 1.225, far, arrival + 1, false)); Assert.True(EventPhysics.Tremble(energy, 1.225, far, blast + .1, false) > .5);
        Assert.True(EventPhysics.Tremble(energy, 0, far, blast + .1, true) < .01);
    }

    [Fact]
    public void Melt_cools_by_the_fourth_power_law()
    {
        Assert.Equal(1900, EventPhysics.CoolingMelt(0), 6); double Rate(double t) => (EventPhysics.CoolingMelt(t) - EventPhysics.CoolingMelt(t + .01)) / .01;
        Assert.Equal(Math.Pow(EventPhysics.CoolingMelt(50) / EventPhysics.CoolingMelt(500), 4), Rate(50) / Rate(500), 2);
    }

    [Fact]
    public void Ejecta_follow_the_parabola_to_their_range()
    {
        const double range = 9000, g = .981; double flight = 2 * Math.Sqrt(range * g) * Math.Sqrt(.5) / g;
        Assert.Equal(range / 4, EventPhysics.EjectaHeight(range, g, flight / 2), 6); Assert.InRange(EventPhysics.EjectaHeight(range, g, flight), 0, 1e-6);
    }

    [Fact]
    public void Fragments_stream_from_the_moon_onto_their_true_orbits()
    {
        double lead = EventPhysics.Lead(2, 5.5, inside: true); Assert.InRange(lead, 0, 2 * Math.PI);
        Assert.InRange(EventPhysics.Lead(2, 5.5, inside: false), -2 * Math.PI, 0);
        var (angle, radius) = EventPhysics.Stream(2, lead, 6e6, 1.2e7, 0, 9000); Assert.Equal(5.5, (angle + 2 * Math.PI) % (2 * Math.PI), 9);
        Assert.Equal(1.2e7, radius);
        (angle, radius) = EventPhysics.Stream(2, lead, 6e6, 1.2e7, 40 * 9000, 9000); Assert.InRange(angle - 2, -1e-4, 1e-4); Assert.InRange(radius, 6e6, 6e6 + 10);
        // No step anywhere on the way: from one second to the next nothing moves further than orbital speed allows.
        for (double t = 0; t < 90000; t += 500) Assert.InRange(Math.Abs(EventPhysics.Stream(2, lead, 6e6, 1.2e7, t + 1,
            9000).Radius - EventPhysics.Stream(2, lead, 6e6, 1.2e7, t, 9000).Radius), 0, 1100);
    }

    [Fact]
    public void Dust_shears_into_a_ring()
    {
        double early = EventPhysics.ShearedSpread(.01, .015, 1e-4, 0), late = EventPhysics.ShearedSpread(.01, .015, 1e-4, 3e6);
        Assert.Equal(0, EventPhysics.Settled(early)); Assert.Equal(1, EventPhysics.Settled(late));
    }

    [Fact]
    public void Quick_orbits_match_the_simulation()
    {
        foreach (var (e, i, m) in new[] { (.001, .002, .3), (.19, .099, 4.0), (.12, .05, 2.9) })
        {
            var orbit = new OrbitalElements(7.1e6, e, i, 1.1, 2.2, m, 5000, 3.5316e12); var track = new WorldEventVisuals.Track(orbit);
            for (double t = 5000; t < 4e6; t += 123456) Assert.InRange((track.At(t) - OrbitalMechanics.ToStateVectors(orbit, t).Position).Length, 0, 50);
        }
    }

    [Fact]
    public void Tides_do_their_damage_on_the_way_in_and_it_stays()
    {
        const double roche = 1.6e6; double before = 0;
        for (double d = 4e6; d >= 1e6; d -= 1e5) { double now = WorldEventVisuals.TidalDamage(d, 1e6, roche, -1); Assert.True(now >= before); before = now; }
        Assert.Equal(0, WorldEventVisuals.TidalDamage(4e6, 1e6, roche, -100)); Assert.Equal(before, WorldEventVisuals.TidalDamage(1e6, 1e6, roche, 0), 9);
        Assert.True(WorldEventVisuals.TidalDamage(5e6, 1e6, roche, 4000) > before);
    }

    /// <summary>A moon that has just burst has every piece close by; only the nearest few may ask for close-up detail.</summary>
    [Fact]
    public void Only_the_nearest_pieces_are_drawn_in_detail()
    {
        Span<WorldEventVisuals.Pile> kept = new WorldEventVisuals.Pile[24]; int count = 0;
        for (int i = 0; i < 900; i++) WorldEventVisuals.Nearest(kept, new((i * 389 + 17) % 900, default, QuatD.Identity, 1, i, 0), ref count);
        Assert.Equal(24, count); var distances = new List<double>(); foreach (var pile in kept) distances.Add(pile.Distance);
        distances.Sort(); Assert.Equal(Enumerable.Range(0, 24).Select(i => (double)i), distances);
    }

    [Theory]
    [InlineData(0, "north")]
    [InlineData(90, "east")]
    [InlineData(-100, "west")]
    [InlineData(-137, "south-west")]
    [InlineData(359, "north")]
    public void Compass_names_eight_points(double degrees, string expected) => Assert.Equal(expected, EventCamera.Compass(degrees * Math.PI / 180));

    [Fact]
    public void The_chronicle_foretells_what_the_simulation_then_does()
    {
        var flight = TestWorld.Flight(); flight.AddEvents("first-light"); var chronicle = EventChronicle.Of(flight); chronicle.Update(flight);
        var strike = Assert.Single(chronicle.Strikes); Assert.False(strike.Landed); double due = strike.Landing; Vec3d site = strike.Site;
        Assert.InRange(due - strike.Spawned, 60, 200000);
        Assert.Equal(EventView.Approach, EventCamera.Suggest(flight)?.View);
        var kinds = new List<FlightEvent>(); flight.EventRaised += kinds.Add;
        for (int i = 0; i < 4000000 && flight.System["Terra"].Craters.Count == 0; i++) {
            flight.RequestedWarp = flight.Controller.Vessels.Count > 1 ? 10 : 100000; flight.Tick(); }
        chronicle.Update(flight); strike = Assert.Single(chronicle.Strikes); Assert.True(strike.Landed); Assert.InRange(strike.Landing - due, -3, 3);
        Assert.True(Vec3d.Dot(site, strike.Site) > Math.Cos(3000 / 6e5));
        Assert.Equal(EventView.Impact, EventCamera.Suggest(flight)?.View);
        // The news of it says where, so that it is heard from the right distance.
        flight.Tick(); var heard = Assert.Single(kinds, e => e.Kind == FlightEventKind.BodyImpact); double now = flight.Clock.CurrentSeconds;
        Assert.InRange((heard.Position!.Value - flight.Vessel.ParentRelativeState(now).Position).Length, 45000, 70000);
        Assert.True(WorldEventVisuals.BoomArrival(strike, flight.Vessel) > strike.Landing);
    }

    [Fact]
    public void Suggesting_a_view_costs_no_memory()
    {
        var flight = TestWorld.Flight(); flight.AddEvents("first-light"); for (int i = 0; i < 50; i++) EventCamera.Suggest(flight);
        long before = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 200; i++) EventCamera.Suggest(flight);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 200 * 64);
    }
}
