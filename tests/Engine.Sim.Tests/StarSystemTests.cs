using System;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public class StarSystemTests
{
    private const string MiniSystemJson = """
        {
          "name": "Helios", "mu": 1.32712440018e20, "radius": 6.96e8,
          "children": [
            {
              "name": "Terra", "mu": 3.986004418e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0,
                         "raan": 0.0, "argPe": 1.79, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
              "children": [
                {
                  "name": "Luna", "mu": 4.9048695e12, "radius": 1.7374e6,
                  "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0898,
                             "raan": 2.18, "argPe": 5.55, "meanAnomalyAtEpoch": 2.36, "epoch": 0.0 }
                }
              ]
            }
          ]
        }
        """;

    [Fact]
    public void Load_WiresHierarchyAndParentMu()
    {
        StarSystem system = StarSystem.LoadFromJson(MiniSystemJson);

        Assert.Equal("Helios", system.Root.Name);
        Assert.Null(system.Root.Parent);
        Assert.Null(system.Root.Orbit);
        Assert.Equal(3, system.Bodies.Count);

        CelestialBody terra = system["Terra"];
        CelestialBody luna = system["Luna"];
        Assert.Same(system.Root, terra.Parent);
        Assert.Same(terra, luna.Parent);
        Assert.Same(luna, terra.Children.Single());

        // Orbit μ comes from the parent — single source of truth.
        Assert.Equal(system.Root.GravitationalParameter, terra.Orbit!.Value.GravitationalParameter);
        Assert.Equal(terra.GravitationalParameter, luna.Orbit!.Value.GravitationalParameter);
    }

    [Fact]
    public void AbsolutePosition_ComposesUpTheChain_OnDemand()
    {
        StarSystem system = StarSystem.LoadFromJson(MiniSystemJson);
        CelestialBody terra = system["Terra"];
        CelestialBody luna = system["Luna"];

        const double t = 86_400.0 * 100.0;
        Assert.Equal(Vec3d.Zero, system.Root.AbsolutePosition(t));

        // Invariant 3: the absolute position IS the composition, computed fresh.
        Vec3d expected = terra.AbsolutePosition(t) + luna.ParentRelativeState(t).Position;
        Assert.Equal(expected, luna.AbsolutePosition(t));

        // Moon stays within its orbit's bounds of the planet at all times.
        double distance = (luna.AbsolutePosition(t) - terra.AbsolutePosition(t)).Length;
        Assert.InRange(distance, 3.844e8 * (1 - 0.0549) * 0.999, 3.844e8 * (1 + 0.0549) * 1.001);
    }

    [Fact]
    public void AbsoluteState_SumsVelocities()
    {
        StarSystem system = StarSystem.LoadFromJson(MiniSystemJson);
        CelestialBody luna = system["Luna"];

        const double t = 1_000_000.0;
        OrbitalState absolute = luna.AbsoluteState(t);
        OrbitalState parent = luna.Parent!.AbsoluteState(t);
        OrbitalState local = luna.ParentRelativeState(t);
        Assert.Equal(parent.Velocity + local.Velocity, absolute.Velocity);
        Assert.Equal(parent.Position + local.Position, absolute.Position);
    }

    [Fact]
    public void Load_IgnoresUnknownProperties_DemoSideVisualFields()
    {
        // Phase 6 round 5 acceptance (e): system.json may carry
        // renderer/demo-side fields (per-body "texture" paths) that the
        // HEADLESS sim loader must ignore — Engine.Sim stays free of
        // rendering concerns, and the schema needs no version bump.
        const string withVisuals = """
            { "name": "X", "mu": 1e20, "radius": 1e8,
              "texture": "sun.png",
              "children": [
                { "name": "Y", "mu": 1e14, "radius": 1e6,
                  "texture": "planets/y.png", "tint": [1.0, 0.5, 0.5],
                  "orbit": { "a": 1e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """;
        StarSystem system = StarSystem.LoadFromJson(withVisuals);
        Assert.Equal(2, system.Bodies.Count);
    }

    [Fact]
    public void Load_RejectsRootWithOrbit()
    {
        const string bad = """
            { "name": "X", "mu": 1e20, "radius": 1e8,
              "orbit": { "a": 1e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
            """;
        Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(bad));
    }

    [Fact]
    public void Load_RejectsChildWithoutOrbit()
    {
        const string bad = """
            { "name": "X", "mu": 1e20, "radius": 1e8,
              "children": [ { "name": "Y", "mu": 1e14, "radius": 1e6 } ] }
            """;
        Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(bad));
    }

    [Fact]
    public void Load_RejectsDuplicateNames()
    {
        const string bad = """
            { "name": "X", "mu": 1e20, "radius": 1e8,
              "children": [
                { "name": "X", "mu": 1e14, "radius": 1e6,
                  "orbit": { "a": 1e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """;
        Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(bad));
    }

    [Fact]
    public void Indexer_UnknownName_Throws()
    {
        StarSystem system = StarSystem.LoadFromJson(MiniSystemJson);
        Assert.Throws<System.Collections.Generic.KeyNotFoundException>(() => system["Pluto"]);
    }

    [Fact]
    public void Vessel_RejectsMuMismatch_AndComposesAbsolutePosition()
    {
        StarSystem system = StarSystem.LoadFromJson(MiniSystemJson);
        CelestialBody terra = system["Terra"];

        var goodOrbit = new OrbitalElements(
            6.771e6, 0.001, 0.9, 0.3, 0.7, 0.0, 0.0, terra.GravitationalParameter);
        var vessel = new Vessel("Pioneer", terra, goodOrbit);
        const double t = 5000.0;
        Assert.Equal(
            terra.AbsolutePosition(t) + vessel.ParentRelativeState(t).Position,
            vessel.AbsolutePosition(t));

        var wrongMu = goodOrbit with { GravitationalParameter = 1.0 };
        Assert.Throws<ArgumentException>(() => new Vessel("Bad", terra, wrongMu));
    }

    [Fact]
    public void Load_RejectsNonFiniteMuAndRadius()
    {
        // 1e400 deserializes to +Infinity without throwing (review finding,
        // wf_b247eb41-ec7); the loader must reject it loudly. Phase 11,
        // ratified decision 1: the validator's mu-invalid/radius-invalid
        // rules catch this before the constructor ever runs, so this is now
        // always InvalidDataException (was the constructor's
        // ArgumentOutOfRangeException) with the aggregated message format.
        const string infiniteMu = """
            { "name": "X", "mu": 1e400, "radius": 1e8 }
            """;
        var muEx = Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(infiniteMu));
        Assert.Contains("mu-invalid", muEx.Message);

        const string infiniteRadius = """
            { "name": "X", "mu": 1e20, "radius": 1e400 }
            """;
        var radiusEx = Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(infiniteRadius));
        Assert.Contains("radius-invalid", radiusEx.Message);
    }

    [Fact]
    public void TimeWarp_LadderClampsAtBothEnds()
    {
        var warp = new TimeWarp();
        Assert.Equal(1L, warp.Factor);
        warp.Decrease();
        Assert.Equal(1L, warp.Factor);
        for (int i = 0; i < 10; i++)
            warp.Increase();
        Assert.Equal(1_000_000L, warp.Factor);
        warp.Reset();
        Assert.Equal(1L, warp.Factor);
    }
}
