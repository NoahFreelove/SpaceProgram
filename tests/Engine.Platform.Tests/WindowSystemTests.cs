using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Engine.Platform.Tests;

public sealed class WindowSystemTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("window-system-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData(1920, 1053, false)]
    [InlineData(1366, 741, true)]    // a small laptop with a panel of 27 points
    [InlineData(3840, 2160, false)]
    [InlineData(1600, 900, true)]    // exactly the picture, but no room for the title
    public void TheWindowFitsOnTheScreen(int width, int height, bool smaller)
    {
        var place = WindowSystem.Place(1600, 900, (10, 27, width, height)); Assert.Equal(smaller, place.Smaller);
        Assert.True(place.X >= 10 && place.X + place.Width <= 10 + width); Assert.True(place.Y >= 27 && place.Y + place.Height <= 27 + height);
        if (!smaller) Assert.Equal((1600, 900), (place.Width, place.Height));
    }

    [Fact]
    public void LibrariesThatCameAlongAreFoundUnderEveryNameTheSystemWouldUse()
    {
        string glfw = Path.Combine(_folder, "libglfw.so.3"), sound = Path.Combine(_folder, "libopenal.so"); File.WriteAllText(glfw, "");
        File.WriteAllText(sound, "");
        Assert.Equal([glfw], WindowSystem.Shipped("libglfw.so.3", _folder)); Assert.Equal([glfw], WindowSystem.Shipped("libglfw.so.3.3", _folder));
        Assert.Equal([sound], WindowSystem.Shipped("libopenal.so.1", _folder)); Assert.Empty(WindowSystem.Shipped("libGL.so.1", _folder));
        Assert.Empty(WindowSystem.Shipped("libglfw", _folder).Concat(WindowSystem.Shipped("", _folder)));
    }
}
