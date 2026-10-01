using Demo.Phase13c;
using Engine.Core;
using Xunit;

namespace Engine.Platform.Tests;

public class LensOpticsTests
{
    [Fact]
    public void AnnularEclipseKeepsVisibleOuterSun()
    {
        double visible = LensOptics.VisibleDiskFraction(new(0, 0, -100), 10, new(0, 0, -50), 4.5);
        Assert.InRange(visible, .18, .20);
    }

    [Fact]
    public void PartialEclipseRetainsLightAndTotalEclipseRemovesIt()
    {
        var sun = new Vec3d(0, 0, -100);
        Assert.InRange(LensOptics.VisibleDiskFraction(sun, 10, new(5, 0, -50), 5), .5, .8);
        Assert.Equal(0, LensOptics.VisibleDiskFraction(sun, 10, new(0, 0, -50), 6));
        Assert.Equal(1, LensOptics.VisibleDiskFraction(sun, 10, new(0, 0, -200), 20));
    }
    [Fact]
    public void ImpactSourceIsHiddenByForegroundButNotBackgroundBodies()
    {
        var source = new Vec3d(0, 0, -10);
        Assert.Equal(0, LensOptics.VisibleDiskFraction(source, .1, new(0, 0, -5), 2));
        Assert.Equal(1, LensOptics.VisibleDiskFraction(source, .1, new(0, 0, -15), 2));
        Assert.Equal(1, LensOptics.VisibleDiskFraction(source, .1, new(4, 0, -5), 2));
        Assert.Equal(0, LensOptics.ImpactEnvelope(-1));
        Assert.True(LensOptics.ImpactEnvelope(0) > LensOptics.ImpactEnvelope(2));
        Assert.Equal(0, LensOptics.ImpactEnvelope(12));
    }

    [Fact]
    public void EclipseBrightnessChangesContinuouslyAtContact()
    {
        var sun = new Vec3d(0, 0, -100);
        double last = 0;
        for (int i = 0; i <= 200; i++)
        {
            double visibility = LensOptics.VisibleDiskFraction(sun, 10, new(i * .1, 0, -50), 6);
            Assert.InRange(visibility - last, -1e-12, .025);
            last = visibility;
        }
        Assert.Equal(1, last);
    }
    [Fact]
    public void GlareFadesAcrossViewAndPastScreenEdge()
    {
        Assert.Equal(1, LensOptics.ViewFalloff(0, 0));
        Assert.InRange(LensOptics.ViewFalloff(.6, 0), .2, .85);
        Assert.InRange(LensOptics.ViewFalloff(1, 0), .001, .15);
        Assert.Equal(0, LensOptics.ViewFalloff(1.2, 0));
        double last = 1;
        for (int i = 0; i <= 120; i++)
        {
            double next = LensOptics.ViewFalloff(i / 100.0, 0);
            Assert.InRange(last - next, 0, .025);
            last = next;
        }
    }

    [Fact]
    public void ImpactFadesBeforeCrossingSurfaceHorizon()
    {
        Assert.Equal(1, LensOptics.SurfaceFalloff(1));
        Assert.InRange(LensOptics.SurfaceFalloff(.2), .2, .8);
        Assert.InRange(LensOptics.SurfaceFalloff(.001), 0, .001);
        Assert.Equal(0, LensOptics.SurfaceFalloff(0));
        Assert.Equal(0, LensOptics.SurfaceFalloff(-.2));
    }
}
