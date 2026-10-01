using System;
using System.IO;
using System.Text.Json;

namespace Demo.Phase13c;

// Presentation-only configuration; deliberately outside engine saves.
internal sealed class VisualSettings
{
    public bool Effects = true;
    public bool Dust = true;
    public bool Embers = true;
    public bool Streaks = true;
    public bool SurfaceRing = true;
    public bool ImpactFlash = true;
    public bool ImpactGlare = true;
    public float ImpactGlareBrightness = 2;
    public bool SunGlare = true;
    public bool LensFlare = false;
    public bool OrbitLines = true;
    public int ParticlePercent = 100;
    public float Brightness = 2;
    public float GlareBrightness = 1.5f;
    public float FlareBrightness = 1.5f;
    public float RenderScale = 2f / 3;
    public bool Antialiasing;
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };

    internal void Normalize()
    {
        ParticlePercent = Math.Clamp(ParticlePercent, 0, 100);
        ImpactGlareBrightness = float.IsFinite(ImpactGlareBrightness) ? Math.Clamp(ImpactGlareBrightness, 0, 6) : 2;
        Brightness = float.IsFinite(Brightness) ? Math.Clamp(Brightness, 0, 6) : 2;
        GlareBrightness = float.IsFinite(GlareBrightness) ? Math.Clamp(GlareBrightness, 0, 6) : 1.5f;
        FlareBrightness = float.IsFinite(FlareBrightness) ? Math.Clamp(FlareBrightness, 0, 6) : 1.5f;
        RenderScale = float.IsFinite(RenderScale) ? Math.Clamp(RenderScale, .5f, 1) : 2f / 3;
        if (Antialiasing) RenderScale = 1;
    }

    internal static VisualSettings Preset(int quality) => quality switch
    {
        0 => new() { ParticlePercent = 25, Brightness = .7f, Streaks = false, RenderScale = .5f },
        2 => new() { LensFlare = true, RenderScale = 1, Antialiasing = true },
        _ => new() { ParticlePercent = 50 }
    };

    internal static VisualSettings Load(string path)
    {
        var settings = JsonSerializer.Deserialize<VisualSettings>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("Visual settings must be a JSON object.");
        settings.Normalize();
        return settings;
    }

    internal void Save(string path)
    {
        Normalize();
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, path, overwrite: true);
    }
}
