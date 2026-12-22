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
    /// <summary>Content objects in one mod, and how many of those may be edits of the same one.</summary>
    public const int Entries = 10_000, EditsOfOneEntry = 16;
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
