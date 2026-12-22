using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Game.Core.Content;

namespace Game.Client;

/// <summary>Auto follows what the renderer suggests for the GPU it finds.</summary>
internal enum GraphicsQuality { Auto, Low, Medium, High }

/// <summary>Player preferences. New fields need only a default value.</summary>
internal sealed class GameSettings
{
    public float MasterVolume { get; set; } = .8f;
    public float MusicVolume { get; set; } = .5f;
    public float EffectsVolume { get; set; } = .9f;
    public float VoiceVolume { get; set; } = .8f;
    public float UiVolume { get; set; } = .7f;
    public float UiScale { get; set; } = 1;
    public float CameraSensitivity { get; set; } = 1;
    public bool InvertCameraY { get; set; }
    /// <summary>How much blasts shake the picture; 0 for none.</summary>
    public float CameraShake { get; set; } = 1;
    public GraphicsQuality Graphics { get; set; }
    /// <summary>False leaves the choice of GPU to the desktop. See <see cref="GpuSelection"/>.</summary>
    public bool PreferFastGpu { get; set; } = true;
    public bool Fullscreen { get; set; }
    public bool VSync { get; set; } = true;
    /// <summary>First-flight coaching, and the lessons already learned.</summary>
    public bool ShowHints { get; set; } = true;
    public List<string> LearnedHints { get; set; } = [];
    /// <summary>Key bindings that differ from the defaults: action name to key name. See <see cref="KeyMap"/>.</summary>
    public Dictionary<string, string> Bindings { get; set; } = [];

    internal static GameSettings Load()
    {
        try { if (File.Exists(UserPaths.Settings)) return JsonSerializer.Deserialize<GameSettings>(File.ReadAllText(UserPaths.Settings), GameJson.Options) ?? new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Settings ignored: {ex.Message}"); }
        return new();
    }
    internal void Save() => UserPaths.WriteAtomically(UserPaths.Settings, JsonSerializer.Serialize(this, GameJson.Indented));
}
