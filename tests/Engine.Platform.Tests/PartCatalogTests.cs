using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Demo.Sandbox;
using Xunit;

namespace Engine.Platform.Tests;

public class PartCatalogTests
{
    [Fact]
    public void StandardSetHasEveryFamilyAtEverySizeAndDistinctEngineRoles()
    {
        var catalog = SandboxSession.LoadCatalog();
        Assert.Equal(44, catalog.Parts.Count);
        foreach (var size in Enum.GetValues<PartSize>())
        {
            foreach (var kind in new[] { PartKind.Command, PartKind.Tank, PartKind.Decoupler, PartKind.LandingGear })
                Assert.Single(catalog.Parts, p => p.Kind == kind && p.Top == size);
            var starter = catalog.Starter(size);
            var vacuum = catalog.Starter(size, EngineRole.Vacuum);
            var heavy = catalog.Starter(size, EngineRole.HeavyLift);
            Assert.True(vacuum.Engine.ExhaustVelocity > starter.Engine.ExhaustVelocity);
            Assert.True(vacuum.Engine.ThrustNewtons < starter.Engine.ThrustNewtons);
            Assert.True(heavy.Engine.ThrustNewtons > starter.Engine.ThrustNewtons);
            Assert.True(heavy.Engine.ExhaustVelocity < starter.Engine.ExhaustVelocity);
        }
    }

    [Theory]
    [InlineData(0, 1)] [InlineData(1, 2)] [InlineData(2, 3)] [InlineData(3, 1)] [InlineData(4, 3)]
    public void CatalogCraftUsesOneVesselAndPreservesSpecsOnReload(int size, int role)
    {
        var session = new SandboxSession(FlightStart.Surface, (PartSize)size, (EngineRole)role) { Throttle = 1 };
        Assert.Single(session.Controller.Vessels);
        Assert.Equal(session.Craft.DryMassKg + session.Craft.FuelKg, session.Ship.MassKg);
        Assert.Equal(session.Craft.Engine.ExhaustVelocity, session.Ship.ExhaustVelocity);
        for (int i = 0; i < 20; i++) session.Tick();
        var resumed = SandboxSession.Load(session.Save());
        Assert.Equal(session.Save(), resumed.Save());
        Assert.Equal(session.Craft.Parts, resumed.Craft.Parts);
        session.Tick(); resumed.Tick();
        Assert.Equal(session.Save(), resumed.Save());
    }

    [Fact]
    public void MismatchedStackRequiresAdapterAndUnsupportedModulesAreRejected()
    {
        var c = SandboxSession.LoadCatalog();
        Assert.Throws<InvalidDataException>(() => new CraftLoadout([c["command-S"], c["tank-M"], c["starter-M"]]));
        var valid = new CraftLoadout([c["command-S"], c["adapter-S-M"], c["tank-M"], c["starter-M"]]);
        Assert.Equal(450 + 120 + 1600 + 600, valid.DryMassKg);
        Assert.Throws<InvalidDataException>(() => new CraftLoadout([c["command-S"], c["tank-S"], c["decoupler-S"], c["starter-S"]]));
    }

    [Fact]
    public void CatalogRejectsDuplicateIdsUnknownFieldsAndInvalidCapabilities()
    {
        var part = SandboxSession.LoadCatalog()["starter-S"];
        string Json(params PartDefinition[] parts) => JsonSerializer.Serialize(new { Version = 1, Parts = parts },
            new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(Json(part, part)));
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(Json(part with { ExhaustVelocity = 0 })));
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(Json(part with { FuelKg = 10 })));
        Assert.Throws<JsonException>(() => PartCatalog.Load(Json(part).Replace("DryMassKg", "DryMassKgg")));
    }

    [Fact]
    public void InconsistentCraftSnapshotCannotReplaceLiveSession()
    {
        var session = new SandboxSession();
        var root = JsonNode.Parse(session.Save())!;
        root["Blueprint"]!["Definitions"]![0]!["DryMassKg"] = 1000000;
        Assert.Throws<InvalidDataException>(() => SandboxSession.Load(root.ToJsonString()));
        root = JsonNode.Parse(session.Save())!;
        root["Blueprint"] = null;
        Assert.Throws<InvalidDataException>(() => SandboxSession.Load(root.ToJsonString()));
    }
}
