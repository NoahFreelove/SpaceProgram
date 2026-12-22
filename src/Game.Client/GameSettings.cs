using System;
using System.IO;
using System.Text.Json;
using Game.Core.Content;

namespace Game.Client;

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

    internal static GameSettings Load()
    {
        try { if (File.Exists(UserPaths.Settings)) return JsonSerializer.Deserialize<GameSettings>(File.ReadAllText(UserPaths.Settings), GameJson.Options) ?? new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Settings ignored: {ex.Message}"); }
        return new();
    }
    internal void Save() => UserPaths.WriteAtomically(UserPaths.Settings, JsonSerializer.Serialize(this, GameJson.Indented));
}
