using Game.Client.Visuals;
using Xunit;

namespace Game.Tests;

public sealed class DockingLightTests
{
    /// <summary>Lamps that jumped on at a distance would be seen to.</summary>
    [Fact]
    public void PortsLightUpGraduallyAsAnotherCraftComesNear()
    {
        Assert.Equal(1, DockingLights.Fade(0)); Assert.Equal(1, DockingLights.Fade(100)); Assert.Equal(0, DockingLights.Fade(DockingLights.Reach));
        Assert.Equal(0, DockingLights.Fade(double.MaxValue));
        for (double d = 1; d < 200; d++) Assert.InRange(DockingLights.Fade(d - 1) - DockingLights.Fade(d), 0, .03);
    }
}
