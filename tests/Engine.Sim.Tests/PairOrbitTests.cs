using System;
using System.Globalization;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Two suns that go round each other, and what goes round both (PRECISION.md §86).</summary>
public sealed class PairOrbitTests
{
    private const double Heavy = 1.3e18, Light = .7e18;
    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    private static string Orbit(double a, double e = 0, double i = 0, double raan = 0, double argPe = 0, double m = 0) =>
        $$"""{ "a": {{N(a)}}, "e": {{N(e)}}, "i": {{N(i)}}, "raan": {{N(raan)}}, "argPe": {{N(argPe)}}, "meanAnomalyAtEpoch": {{N(m)}}, "epoch": 0 }""";
    private static string Pair(string orbit, string extra = "", double first = Heavy, double second = Light, string more = "") => $$"""
        { "name": "Both", "barycentre": {{orbit}}{{more}}, "children": [
            { "name": "One", "mu": {{N(first)}}, "radius": 2.5e8, "luminosity": 1.4 },
            { "name": "Other", "mu": {{N(second)}}, "radius": 1.9e8, "luminosity": 0.2 }{{extra}} ] }
        """;
    /// <summary>The close pair with one world round both, and a small red sun far out that has a world of its own.</summary>
    private static string Far => $$"""
        { "name": "All", "barycentre": {{Orbit(1.2e12, .1, .2, 1, 2, 3)}}, "children": [
            {{Pair(Orbit(3e9, .1), $$""", { "name": "World", "mu": 3e12, "radius": 6e5, "orbit": {{Orbit(1.6e10, .02, .01)}} }""")}},
            { "name": "Red", "mu": 1.5e17, "radius": 6e7, "luminosity": 0.01, "children": [ { "name": "Near", "mu": 2e12, "radius": 5e5, "orbit": {{Orbit(1.2e9)}} } ] } ] }
        """;

    [Theory]
    [InlineData(Heavy, Light, .15, .3)]
    [InlineData(Light, Heavy, .15, .3)]     // the heavier one may be named second
    [InlineData(1e18, 1e18, 0, 0)]
    [InlineData(1e18, 5e16, .6, 2.1)]
    public void APairOnRails_IsWhereTwoFreeMassesWouldBe(double first, double second, double e, double i)
    {
        var system = StarSystem.LoadFromJson(Pair(Orbit(4e9, e, i, .7, 1.9, 2.4), first: first, second: second)); var one = system["One"]; var other = system["Other"];
        double turn = 2 * Math.PI * Math.Sqrt(4e9 * 4e9 / (first + second) * 4e9);
        Assert.Equal(turn, one.Orbit!.Value.Period, turn * 1e-14); Assert.Equal(turn, other.Orbit!.Value.Period, turn * 1e-14);
        var free = Newton.Of(system, 0, out var names); int a = Array.IndexOf(names, "One"), b = Array.IndexOf(names, "Other");
        for (int part = 1; part <= 12; part++)
        {
            free.Run(turn * .77, 6000); double t = part * turn * .77;
            Assert.True((free[a] - one.AbsolutePosition(t)).Length < 40, $"after {part}: {(free[a] - one.AbsolutePosition(t)).Length} m");
            Assert.True((free[b] - other.AbsolutePosition(t)).Length < 40, $"after {part}: {(free[b] - other.AbsolutePosition(t)).Length} m");
            // Nothing pushes the pair as a whole.
            Assert.True((one.AbsolutePosition(t) * first + other.AbsolutePosition(t) * second).Length / (first + second) < 1e-5);
        }
    }

    [Fact]
    public void AWorldRoundBoth_FollowsItsRails_AsFarAsAnEmptyPointCanStandForTwoSuns()
    {
        // Two suns are not one: what is left over is of the order of (separation / distance)², and must not grow into anything else.
        var system = StarSystem.LoadFromJson(Pair(Orbit(3e9), $$""", { "name": "World", "mu": 3e12, "radius": 6e5, "orbit": {{Orbit(1.8e10, .02)}} }"""));
        var world = system["World"]; var free = Newton.Of(system, 0, out var names); int at = Array.IndexOf(names, "World"); double turn = world.Orbit!.Value.Period, least = 1e30, most = 0;
        for (int i = 0; i < 400; i++) { free.Run(turn / 8, 400); double r = free[at].Length; least = Math.Min(least, r); most = Math.Max(most, r); }
        Assert.InRange(least, 1.8e10 * .93, 1.8e10); Assert.InRange(most, 1.8e10, 1.8e10 * 1.07);
    }

    [Theory]
    [InlineData(1, 1, 0)] [InlineData(1, 1, .2)] [InlineData(1, .5, .35)] [InlineData(1, .07, .6)] [InlineData(.2, 1, .1)]
    public void TheEmptyPoint_IsAlwaysInsideTheHeavierSphere_AndNoSphereHoldsTheOtherSun(double first, double second, double e)
    {
        Assert.True(e <= PairOrbit.GreatestEccentricity(first, second) + 1e-12); var system = StarSystem.LoadFromJson(Pair(Orbit(6e9, e), first: first * 1e18, second: second * 1e18));
        var one = system["One"]; var other = system["Other"]; var heavy = first >= second ? one : other; double turn = one.Orbit!.Value.Period;
        for (int i = 0; i < 360; i++)
        {
            double t = turn * i / 360; Vec3d a = one.AbsolutePosition(t), b = other.AbsolutePosition(t);
            Assert.True(heavy.AbsolutePosition(t).Length < heavy.SoiRadius - .099 * 6e9);
            Assert.True((a - b).Length > one.SoiRadius + other.Radius && (a - b).Length > other.SoiRadius + one.Radius);
        }
    }

    [Fact]
    public void ACraft_FliesFromOneSunToTheOther_AtTheHighestWarp()
    {
        var system = StarSystem.LoadFromJson(Far); var clock = new SimClock(.02); var controller = new SimulationModeController(clock); var red = system["Red"]; var both = system["Both"];
        // Leaves the pair at 9 km/s, aimed at where the red sun will be, a little to one side.
        Vec3d start = new(0, 0, 2e10); double speed = 21000, when = 0; Vec3d aim = Vec3d.Zero;
        for (int i = 0; i < 60; i++)
        {
            aim = (red.AbsolutePosition(when) - both.AbsolutePosition(0) + new Vec3d(0, 6e9, 0) - start).Normalized();
            var leg = TrajectoryPredictor.Predict(both, OrbitalMechanics.FromStateVectors(start, aim * speed, both.GravitationalParameter, 0), clock, new SimTime(0), maxLegs: 4); if (leg.FirstOrDefault(l => l.Body == red) is { } there) { when = clock.ToSeconds(there.StartTick); break; }
            when += 4e6;
        }
        var craft = new Vessel("Courier", both, OrbitalMechanics.FromStateVectors(start, aim * speed, both.GravitationalParameter, 0), 5000, 3000); controller.Register(craft);
        Vec3d before = craft.AbsolutePosition(0); bool arrived = false; double presses = 0;
        while (clock.CurrentSeconds < 6e8 && !arrived)
        {
            double now = clock.CurrentSeconds; var was = new OrbitalState(craft.AbsolutePosition(now), craft.Parent.AbsoluteState(now).Velocity + craft.ParentRelativeState(now).Velocity); double t0 = clock.CurrentSeconds; var parent = craft.Parent; controller.Advance(1_000_000); presses += .02; arrived = craft.Parent == red;
            if (craft.Parent != parent) Assert.True((craft.AbsolutePosition(clock.CurrentSeconds) - was.Position - was.Velocity * (clock.CurrentSeconds - t0)).Length < 1e9);
        }
        Assert.True(arrived); Assert.InRange(presses, 30, 600);   // seconds the player waits
    }

    [Fact]
    public void Saves_KeepPairs_AndSayNothingNewAboutOneSun()
    {
        var system = StarSystem.LoadFromJson(Far); var clock = new SimClock(.02); var controller = new SimulationModeController(clock); var bodies = new BodyStateController(system, clock, controller, 1);
        controller.Register(new("Courier", system["Near"], new(6e5, .01, 0, 0, 0, 0, 0, system["Near"].GravitationalParameter), 5000, 3000)); controller.Advance(5_000_000);
        string first = SaveGame.Save(system, clock, controller, bodies); var loaded = SaveGame.Load(first); Assert.Equal(first, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
        foreach (var body in system.Bodies)
        {
            var same = loaded.System[body.Name]; Assert.Equal(body.Orbit, same.Orbit); Assert.Equal(body.SoiRadius, same.SoiRadius); Assert.Equal(body.Luminosity, same.Luminosity); Assert.Equal(body.Pair, same.Pair);
            Assert.Equal(body.AbsolutePosition(1e8), system.Copy()[body.Name].AbsolutePosition(1e8));
        }
        var plain = StarSystem.LoadFromJson("""{ "name": "Sun", "mu": 1e18, "radius": 2e8 }"""); Assert.Equal(1, plain.Root.Luminosity); Assert.Equal([plain.Root], plain.Suns);
        var time = new SimClock(.02); var modes = new SimulationModeController(time); string text = SaveGame.Save(plain, time, modes, new(plain, time, modes, 1));
        Assert.DoesNotContain("uminosity", text); Assert.DoesNotContain("arycentre", text);
    }

    [Fact]
    public void Suns_AreListedFromTheRootDown() => Assert.Equal(["One", "Other", "Red"], StarSystem.LoadFromJson(Far).Suns.Select(s => s.Name));

    [Fact]
    public void MassesStayAsTheyAre_WhereBodiesGoRoundEachOther()
    {
        var system = StarSystem.LoadFromJson(Far); var clock = new SimClock(.02); var bodies = new BodyStateController(system, clock, new(clock), 1);
        Assert.Contains("pair-in-system", Assert.Throws<InvalidOperationException>(() => bodies.SetMass(system["World"], 1e12)).Message);
        Assert.Throws<InvalidOperationException>(() => bodies.PromoteToNBody([system["World"]], new()));
    }

    [Fact]
    public void WhatCannotGoRoundEachOther_IsRefusedInWords()
    {
        void Refused(string json, string rule, string word) { var report = StarSystem.Validate(json); Assert.Contains(report.Issues, i => i.Rule == rule && i.Message.Contains(word)); }
        Assert.Empty(StarSystem.Validate(Far).Issues);
        Refused(Pair(Orbit(4e9, .6)), "pair-invalid", "eccentricity"); Refused(Pair(Orbit(7e8)), "pair-invalid", "too close"); Refused(Pair(Orbit(4e9), more: ", \"mu\": 5"), "pair-invalid", "leave out mu"); Refused(Pair(Orbit(4e9), more: ", \"luminosity\": 5"), "pair-invalid", "empty point");
        Refused("""{ "name": "Both", "barycentre": { "a": 1e9 }, "children": [ { "name": "One", "mu": 1e18, "radius": 1e8 } ] }""", "pair-invalid", "two bodies");
        Refused(Pair(Orbit(4e9)).Replace("\"radius\": 1.9e8", "\"radius\": 1.9e8, \"orbit\": " + Orbit(1e9)), "pair-invalid", "one of their own");
        string World(double a) => $$""", { "name": "World", "mu": 3e12, "radius": 6e5, "orbit": {{Orbit(a)}} }"""; Refused(Pair(Orbit(4e9), World(4.5e9)), "pair-overlap", "comes within"); Refused(Pair(Orbit(4e9), World(9.2e9)), "pair-unstable", "thrown out");
        Assert.Throws<System.IO.InvalidDataException>(() => StarSystem.LoadFromJson(Pair(Orbit(4e9, .6))));
    }

    /// <summary>The test Phase 1 began with, at the farthest sun one can fly to: a cube and a camera five metres from it, both composed from the root.</summary>
    [Fact]
    public void ACubeFiveMetresAwayStandsStillAtTheFarthestSun()
    {
        var system = StarSystem.LoadFromJson(Far); var near = system["Near"]; Assert.True(near.AbsolutePosition(0).Length > 1e12); double worst = 0;
        for (int i = 0; i < 20000; i++)
        {
            double t = i * .02, turn = i * 6e-4; Vec3d craft = near.AbsolutePosition(t) + new Vec3d(5.4e5 * Math.Cos(turn), 1e4, 5.4e5 * Math.Sin(turn)), eye = new(5 * Math.Sin(i * .003), 1.2, 5 * Math.Cos(i * .003));
            Vec3d camera = craft + eye; var seen = CameraRelative.ToRenderPosition(craft + new Vec3d(.5, -.5, .5), camera); var truth = new Vec3d(.5, -.5, .5) - eye;
            worst = Math.Max(worst, (new Vec3d(seen.X, seen.Y, seen.Z) - truth).Length);
        }
        double pixel = 5 * 2 * Math.Tan(Math.PI / 6) / 1080; Assert.True(worst < pixel * .05, $"off by {worst * 1000} mm, a pixel is {pixel * 1000} mm");
    }
}
