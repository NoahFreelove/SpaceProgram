using System;
using System.IO;
using Demo.Phase13c;
using Xunit;

namespace Engine.Platform.Tests;

public class VisualSettingsTests
{
    [Fact]
    public void SettingsRoundTripAndClampUntrustedValues()
    {
        string path = Path.Combine(Path.GetTempPath(), $"space-visuals-{Guid.NewGuid()}.json");
        try
        {
            var settings = VisualSettings.Preset(2);
            settings.ImpactGlareBrightness = 5; settings.ImpactGlare = false;
            settings.GlareBrightness = 3; settings.FlareBrightness = 4;
            settings.Dust = false; settings.ParticlePercent = 37;
            settings.Save(path);
            var loaded = VisualSettings.Load(path);
            Assert.Equal(5, loaded.ImpactGlareBrightness);
            Assert.False(loaded.ImpactGlare);
            Assert.Equal(3, loaded.GlareBrightness);
            Assert.Equal(4, loaded.FlareBrightness);
            Assert.False(loaded.Dust);
            Assert.True(loaded.LensFlare);
            Assert.Equal(37, loaded.ParticlePercent);
            Assert.Equal(1, loaded.RenderScale);
            File.WriteAllText(path, "{\"ParticlePercent\":999999,\"RenderScale\":-50,\"Brightness\":1000}");
            loaded = VisualSettings.Load(path);
            Assert.Equal(100, loaded.ParticlePercent);
            Assert.Equal(.5f, loaded.RenderScale);
            Assert.Equal(6, loaded.Brightness);
            Assert.Equal(2, loaded.ImpactGlareBrightness);
            Assert.True(loaded.ImpactGlare);
            Assert.Equal(1.5f, loaded.GlareBrightness);
            Assert.Equal(1.5f, loaded.FlareBrightness);
            loaded.Antialiasing = true;
            loaded.Save(path);
            Assert.Equal(1, VisualSettings.Load(path).RenderScale);
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }
}
