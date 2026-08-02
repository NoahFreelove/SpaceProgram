using Demo.Common;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public sealed class FlightOrbitContextTests
{
    private static readonly StarSystem Sys = StarSystem.LoadFromJson("""
        { "name": "Star", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "Planet", "mu": 1.0e12, "radius": 1.0e6,
            "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                       "meanAnomalyAtEpoch": 0, "epoch": 0 },
            "children": [
              { "name": "MoonA", "mu": 1.0e6, "radius": 1.0e3,
                "orbit": { "a": 3.0e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } },
              { "name": "MoonB", "mu": 1.0e6, "radius": 1.0e3,
                "orbit": { "a": 5.0e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] } ] }
        """);

    [Fact]
    public void InMoonSoi_ContextIsMoonItself()   // a leaf moon: its own orbit, no children
        => Assert.Equal([Sys["MoonA"]], FlightOrbitContext.BodiesInContext(Sys["MoonA"]));

    [Fact]
    public void InPlanetSoi_ContextIsPlanetPlusItsMoons_DocumentOrder()
        => Assert.Equal([Sys["Planet"], Sys["MoonA"], Sys["MoonB"]],
               FlightOrbitContext.BodiesInContext(Sys["Planet"]));

    [Fact]
    public void AtRoot_ContextIsChildrenOnly_RootHasNoOrbit()
        => Assert.Equal([Sys["Planet"]], FlightOrbitContext.BodiesInContext(Sys["Star"]));
}
