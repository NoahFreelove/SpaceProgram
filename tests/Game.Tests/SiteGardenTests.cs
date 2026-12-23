using System;
using System.Linq;
using Engine.Core;
using Game.Client.Visuals;
using Game.Core.Flight;
using Game.Core.World;
using Game.Rendering;
using Xunit;

namespace Game.Tests;

/// <summary>A launch complex is built the same everywhere, but what is planted about it is what grows on that world.</summary>
public sealed class SiteGardenTests
{
    private static SiteGarden At(string system, string site)
    {
        var world = TestWorld.Content.Get<WorldDefinition>("systems", system); var place = world.LaunchSites.Single(s => s.Id == site); var body = world.Build()[place.Body];
        var look = TestWorld.Content.Get<PlanetAppearance>("planets", BodyInfo.IdOf(body.Name)); var land = BodyGround.Of(body, look, null, null)!; Vec3d up = place.BodyFixedDirection; var (east, south) = LaunchComplexVisuals.Horizon(up);
        return SiteGarden.Of(look.Climate, (x, z) => land.Sample((up * body.Radius + east * x + south * z).Normalized(), 10));
    }
    private static double Share(SiteGarden garden, Func<(double Woods, double Scrub), double> of) => Enumerable.Range(0, 400).Average(i => { double a = i * 2.4, r = 5.0 * i; return of(garden.At(r * Math.Cos(a), r * Math.Sin(a) - 420)); });

    [Fact]
    public void AtHomeEverythingIsAsItAlwaysWas()
    {
        var cape = At("sol", "cape"); Assert.Equal(SiteFinishes.Leaf, cape.Leaf); Assert.Equal(SiteFinishes.LeafDry, cape.Dry); Assert.Equal(1, Share(cape, s => s.Woods)); Assert.Equal(1, Share(cape, s => s.Scrub));
    }

    [Fact]
    public void NothingIsPlantedInTheSalt() { var kerb = At("piccadilly", "haymarket"); Assert.Equal(0, Share(kerb, s => s.Woods)); Assert.Equal(0, Share(kerb, s => s.Scrub)); }

    [Fact]
    public void TreesHaveTheColourOfTheWoodsAroundThem()
    {
        var plum = At("kitchen", "elevenses"); Assert.True(Share(plum, s => s.Woods) > .9); Assert.True(plum.Leaf.BaseColor.X > plum.Leaf.BaseColor.Y, "the woods of Elevenses are not green");
        Assert.InRange(Share(At("kitchen", "teatime"), s => s.Woods), .3, 1); Assert.True(Share(At("lands-end", "longships"), s => s.Woods) > .9);
    }
}
