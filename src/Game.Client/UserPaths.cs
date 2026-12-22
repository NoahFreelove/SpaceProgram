using System;
using System.IO;

namespace Game.Client;

/// <summary>Per-user locations following the XDG base directories on Linux and the
/// equivalent special folders elsewhere.</summary>
internal static class UserPaths
{
    private const string Folder = "SpaceProgram";
    private static string Base(string variable, Environment.SpecialFolder fallback) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value && Path.IsPathRooted(value) ? value : Environment.GetFolderPath(fallback, Environment.SpecialFolderOption.DoNotVerify);
    internal static string Data => Path.Combine(Base("XDG_DATA_HOME", Environment.SpecialFolder.LocalApplicationData), Folder);
    internal static string Config => Path.Combine(Base("XDG_CONFIG_HOME", Environment.SpecialFolder.ApplicationData), Folder);
    internal static string Mods => Path.Combine(Data, "mods");
    internal static string Saves => Path.Combine(Data, "saves");
    internal static string Careers => Path.Combine(Data, "careers");
    internal static string Crafts => Path.Combine(Data, "crafts");
    /// <summary>See <see cref="StartGuard"/>.</summary>
    internal static string StartMarker => Path.Combine(Data, "start-with-mods");
    internal static string Settings => Path.Combine(Config, "settings.json");

    /// <summary>Writes through a temporary file so a crash cannot leave half a save.</summary>
    internal static void WriteAtomically(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp"; File.WriteAllText(temporary, text); File.Move(temporary, path, true);
    }
}
