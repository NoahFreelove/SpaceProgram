namespace Game.Core.Content;

/// <summary>What one mod may ask of the machine. Everything here is far beyond what the base game uses, so an
/// ambitious mod has room and only a mistake or a trick runs into it. Stated in docs/MODDING.md.</summary>
public static class ModLimits
{
    /// <summary>Mods in one folder, and folders inside folders in one mod.</summary>
    public const int Mods = 1000, FolderDepth = 8;
    /// <summary>Files and folders of a mod, whatever they are for.</summary>
    public const int Files = 5000;
    public const int JsonFileBytes = 1 << 20, JsonBytes = 16 << 20, AssetFileBytes = 32 << 20, AssetBytes = 256 << 20;
    /// <summary>One file of a program. What a script may use while it runs is in <see cref="Scripts.FlightComputer"/>.</summary>
    public const int ScriptFileBytes = 128 << 10;
    /// <summary>An archive, and the list of files in it. The rest of what is in one has the limits of a folder.</summary>
    public const int ArchiveBytes = JsonBytes + AssetBytes + (16 << 20), ArchiveListBytes = 8 << 20, PathLength = 1000, PathPartLength = 255;
    /// <summary>How many times smaller a file may be packed, once it is larger than <see cref="ArchiveLoose"/>. Text comes to 20, a drawing to 50.</summary>
    public const int ArchiveRatio = 200, ArchiveLoose = 1 << 20;
    /// <summary>Content objects in one mod, and how many of those may be edits of the same one.</summary>
    public const int Entries = 4_000, EditsOfOneEntry = 16;
    /// <summary>Values in one content object, items in one list, and characters in one text.</summary>
    public const int Values = 50_000, ListItems = 10_000, TextLength = 20_000;
    /// <summary>Items one list edit may name.</summary>
    public const int ListEdits = 1000;
    public const int IdLength = 100;
    /// <summary>Largest number that means anything in metres, seconds or kilograms.</summary>
    public const double Number = 1e30;
    /// <summary>Problems kept for one mod; the rest would only bury the first.</summary>
    public const int Problems = 200, ProblemLength = 600;
}
