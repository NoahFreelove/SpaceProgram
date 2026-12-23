using System;
using Game.Rendering;
using Xunit;

namespace Game.Tests;

/// <summary>A sun changes from a point to a glow to a place without anybody seeing where.</summary>
public sealed class StarLooksTests
{
    private const double Field = 50 * Math.PI / 180;

    [Theory]
    [InlineData(2600)] [InlineData(3100)] [InlineData(4500)] [InlineData(5800)] [InlineData(6400)] [InlineData(20000)] [InlineData(600000)]
    public void NothingJumpsOnTheWayThere(double kelvin)
    {
        foreach (int height in new[] { 540, 1080, 2160 })
        {
            double pixel = Field / height; (double Angle, double Disc, double Close)? last = null;
            for (double distance = 1.02; distance < 1e6; distance = 1 + (distance - 1) * 1.01)
            {
                var now = SceneRenderer.StarAt(Math.Asin(1 / distance), pixel, Field, kelvin);
                if (last is { } before)
                {
                    Assert.InRange(now.Disc / before.Disc, .96, 1.04); Assert.InRange(now.Angle / before.Angle, .85, 1.0000001); Assert.InRange(now.Close, before.Close - .04, before.Close + 1e-9);
                    // Light that reaches the eye, for as long as the whole of it is in the picture. Going away never makes a point of light brighter.
                    if (Math.Asin(1 / distance) < 4 * pixel) Assert.True(now.Disc * now.Angle * now.Angle <= before.Disc * before.Angle * before.Angle * 1.0001, $"{distance}");
                }
                last = now;
            }
        }
    }

    /// <summary>From the worlds of our own Sun nothing about its light has changed.</summary>
    [Fact]
    public void OurSunIsAsBrightFromTerraAsItAlwaysWas()
    {
        var (angle, disc, close) = SceneRenderer.StarAt(.0173, Field / 1080, Field, 5800);
        Assert.Equal(.0173, angle, 12); Assert.Equal(150, disc, 9); Assert.Equal(0, close, 12);
    }

    [Fact]
    public void AStarHasTheColourOfItsHeat()
    {
        float Blueness(float kelvin) { var c = SceneRenderer.SurfaceOf(kelvin); return c.Z / c.X; }
        for (float k = 2000; k < 40000; k += 50) Assert.True(Blueness(k + 50) >= Blueness(k), $"{k} K");
        Assert.True(Blueness(3100) < .05f); Assert.InRange(Blueness(6400), .9f, 1.3f); Assert.True(Blueness(20000) > 2);
    }
}
