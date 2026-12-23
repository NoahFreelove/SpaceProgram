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
    /// <summary>Asked for on the command line for one run, so it is never written down. Choosing a size in the settings ends it.</summary>
    internal float? UiScaleForNow { get; set; }
    public float CameraSensitivity { get; set; } = 1;
    public bool InvertCameraY { get; set; }
    /// <summary>How much blasts shake the picture; 0 for none.</summary>
    public float CameraShake { get; set; } = 1;
    /// <summary>How much of the light of an explosion reaches the picture.</summary>
    public float BrightFlashes { get; set; } = 1;
    public GraphicsQuality Graphics { get; set; }
    /// <summary>False leaves the choice of GPU to the desktop. See <see cref="GpuSelection"/>.</summary>
    public bool PreferFastGpu { get; set; } = true;
    public bool Fullscreen { get; set; }
    public bool VSync { get; set; } = true;
    /// <summary>First-flight coaching, and the lessons already learned.</summary>
    public bool ShowHints { get; set; } = true;
    public List<string> LearnedHints { get; set; } = [];
    /// <summary>Marks on the ball and the throttle that show the way to a first orbit and down to a surface.</summary>
    public bool GuideMarks { get; set; } = true;
    /// <summary>How much of the cockpit shows by itself, and the instruments that are to stay open whatever happens.</summary>
    public Flight.HowMuch Instruments { get; set; } = Flight.HowMuch.Calm;
    public List<string> PinnedInstruments { get; set; } = [];
    /// <summary>Key bindings that differ from the defaults: action name to key name. See <see cref="KeyMap"/>.</summary>
    public Dictionary<string, string> Bindings { get; set; } = [];
    /// <summary>The same for a pad: action name to button, with "Left+" or "Right+" in front for a shoulder. See <see cref="Pads.PadMap"/>.</summary>
    public Dictionary<string, string> PadBindings { get; set; } = [];
    /// <summary>How fast the right stick turns the view.</summary>
    public float PadCameraSpeed { get; set; } = 1;
    public bool PadInvertCamera { get; set; }
    /// <summary>Pulling the stick back puts the nose down.</summary>
    public bool PadInvertPitch { get; set; }
    public bool PadSwapSticks { get; set; }
    /// <summary>The stick rolls from side to side, as in an aeroplane, and turns with a shoulder held.</summary>
    public bool PadRollFirst { get; set; }
    /// <summary>How much of the middle of a stick does nothing.</summary>
    public float PadDeadZone { get; set; } = .14f;
    /// <summary>1 is even; more makes small movements of a stick finer.</summary>
    public float PadCurve { get; set; } = 1.6f;

    /// <summary>Ids of mods that an earlier version was told not to use. Only read once, by <see cref="ModCare"/>, which has the say now.</summary>
    public List<string> DisabledMods { get; set; } = [];

    /// <summary>World and way of the last flight of the sandbox; null before the first.</summary>
    public Game.Core.Flight.FlightStart? LastStart { get; set; }

    /// <param name="path">Where the settings are kept; the player's own file when left out.</param>
    internal static GameSettings Load(string? path = null)
    {
        path ??= UserPaths.Settings;
        try
        {
            if (!File.Exists(path)) return new(); string text = File.ReadAllText(path);
            // A newer version may know settings that this one does not; the others are still the player's.
            try { return Read(text); }
            catch (JsonException)
            {
                var rest = Read(WithoutWhatIsWrong(text)); if (SafeFile.SetAside(path, "unreadable") is not null) rest.Save(path); return rest;
            }
        }
        catch (JsonException ex) { Console.Error.WriteLine($"Settings ignored: {ex.Message}"); SafeFile.SetAside(path, "unreadable"); }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"Settings ignored: {ex.Message}"); }
        return new();
    }
    private static GameSettings Read(string text)
    {
        var read = JsonSerializer.Deserialize<GameSettings>(text, Lenient) ?? new(); read.LearnedHints ??= []; read.Bindings ??= []; read.PadBindings ??= []; read.DisabledMods ??= []; read.PinnedInstruments ??= []; return read;
    }
    /// <summary>The same text without the settings that mean nothing to this version.</summary>
    private static string WithoutWhatIsWrong(string text)
    {
        using var all = JsonDocument.Parse(text); if (all.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("Not a list of settings."); var good = new List<string>();
        foreach (var one in all.RootElement.EnumerateObject())
        {
            string line = $"{JsonSerializer.Serialize(one.Name)}:{one.Value.GetRawText()}";
            try { Read($"{{{line}}}"); good.Add(line); } catch (JsonException ex) { Console.Error.WriteLine($"Setting ignored: {ex.Message}"); }
        }
        return $"{{{string.Join(',', good)}}}";
    }
    internal static readonly JsonSerializerOptions Lenient = new(GameJson.Options) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip };

    /// <summary>Settings that cannot be kept still hold until the game ends.</summary>
    internal void Save(string? path = null)
    {
        try { UserPaths.WriteAtomically(path ?? UserPaths.Settings, JsonSerializer.Serialize(this, GameJson.Indented)); }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"Settings not kept, because {SafeFile.Say(ex)}: {ex.Message}"); }
    }
}
