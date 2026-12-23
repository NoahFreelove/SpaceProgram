using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Engine.Sim.Tests;
using Game.Core.Flight;
using Game.Core.World;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The systems beyond our own run on rails like it, and rails would carry a world along any path at all. So every one of them has to hold
/// together by itself as well, with nothing but the pull of all bodies at each other.</summary>
public sealed class FarSystemsTests(ITestOutputHelper output)
{
    public static TheoryData<string> Systems { get { var all = new TheoryData<string>(); foreach (var s in TestWorld.Content.All<WorldDefinition>("systems")) if (s.Id != "sol") all.Add(s.Id); return all; } }
    private static StarSystem Build(string id) => TestWorld.Content.Get<WorldDefinition>("systems", id).Build();

    /// <summary>Twenty turns of the outermost world, which is a few hundred years further in and some thousand turns of the moons.</summary>
    [Theory, MemberData(nameof(Systems))]
    public void NothingIsThrownOut(string id)
    {
        var system = Build(id); var free = Newton.Of(system, 0, out string[] names); int Index(CelestialBody b) => Array.IndexOf(names, b.Name);
        var worlds = system.Bodies.Where(b => b.Parent is not null && !b.IsCentre).ToArray(); double quickest = system.Bodies.Where(b => b.Orbit is not null).Min(b => b.Orbit!.Value.Period), longest = worlds.Max(b => b.Orbit!.Value.Period);
        Vec3d Middle(CelestialBody b) { if (!b.IsBarycentre) return free[Index(b)]; var two = b.Children.Take(2).ToArray(); return (Middle(two[0]) * two[0].GravitationalParameter + Middle(two[1]) * two[1].GravitationalParameter) / (two[0].GravitationalParameter + two[1].GravitationalParameter); }
        var near = worlds.ToDictionary(b => b, _ => double.PositiveInfinity); var far = worlds.ToDictionary(b => b, _ => 0.0);
        const int samples = 3000; double span = 20 * longest, step = Math.Min(quickest / 36, span / samples);
        for (int i = 0; i < samples; i++)
        {
            free.Run(span / samples, (long)Math.Ceiling(span / samples / step));
            foreach (var b in worlds) { double r = (free[Index(b)] - Middle(b.Parent!)).Length / b.Orbit!.Value.SemiMajorAxis; near[b] = Math.Min(near[b], r); far[b] = Math.Max(far[b], r); }
        }
        foreach (var b in worlds) output.WriteLine($"{b.Name}: {near[b]:0.000} to {far[b]:0.000} of its distance, e {b.Orbit!.Value.Eccentricity}, {span / b.Orbit.Value.Period:0} turns");
        foreach (var b in worlds) { double e = b.Orbit!.Value.Eccentricity; Assert.True(near[b] > 1 - e - .08 && far[b] < 1 + e + .08, b.Name); }
    }

    /// <summary>Moons keep well inside what their planet can hold on to against the pull of its suns, and worlds inside what their own sun can against the other.</summary>
    /// <remarks>Between two suns: Holman and Wiegert 1999, equation 1, the widest orbit round one of them that lasts.</remarks>
    [Theory, MemberData(nameof(Systems))]
    public void EveryMoonIsHeldFast(string id)
    {
        foreach (var body in Build(id).Bodies) if (body.Orbit is { } own && body.Parent is { Parent: { } around, Orbit: { } home } holder && !body.IsCentre)
        {
            double reach = .4 * home.PeriapsisRadius * Math.Cbrt(holder.GravitationalParameter / (3 * around.GravitationalParameter));
            if (holder.IsCentre && around.IsBarycentre && around.Children.Take(2).Contains(holder))
            { double m = 1 - holder.GravitationalParameter / around.GravitationalParameter, e = home.Eccentricity, apart = home.SemiMajorAxis / m; reach = apart * (.464 - .38 * m - .631 * e + .586 * m * e + .15 * e * e - .198 * m * e * e); }
            output.WriteLine($"{body.Name}: {own.ApoapsisRadius / reach:0.00} of what lasts round {holder.Name}"); Assert.True(own.ApoapsisRadius < reach, body.Name); Assert.True(own.ApoapsisRadius + body.SoiRadius < holder.SoiRadius, body.Name);
        }
    }

    /// <summary>What the texts call the day side of a locked world has the sun over it for good.</summary>
    [Fact]
    public void TeatimeAlwaysTurnsTheSameFaceToItsSun()
    {
        var system = Build("kitchen"); var world = system["Teatime"]; Vec3d noon = Assert.NotNull(BodyInfo.Noon(world)); Assert.Null(BodyInfo.Noon(system["Elevenses"]));
        foreach (double time in new[] { 0, 1e5, 3.3e6, 7.7e8, 3e9 }) Assert.InRange(StartPlan.SunHeight(world, noon, time), 89.9, 90);
    }

    /// <summary>Every shipped world of a far system has a page, and its texts are about worlds that exist.</summary>
    [Theory, MemberData(nameof(Systems))]
    public void EveryWorldHasSomethingToSayForItself(string id)
    {
        foreach (var body in Build(id).Bodies.Where(b => !b.IsBarycentre))
        {
            var info = BodyInfo.For(TestWorld.Content, body); Assert.True(info is { Description.Length: > 60, Remark.Length: > 10 }, body.Name); Assert.Equal(body.Name, info!.Name);
            if (body.Terrain is not null) { Assert.NotEmpty(Place.On(TestWorld.Content, body)); Assert.NotEmpty(Biomes.On(TestWorld.Content, body)); }
        }
    }
}
