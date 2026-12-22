using System;
using System.IO;

namespace Game.Client;

/// <summary>What a start does with mods: use them, find them for the Mods screen but use none, or not even look.</summary>
internal enum ModUse { All, Listed, None }

/// <summary>Remembers in a file that a start with mods has not reached the menu yet. A start that finds the file knows
/// that the one before it never got there, and goes without mods.</summary>
/// <remarks>The file stays locked for as long as that start is under way, so that a second copy of the game started
/// meanwhile is not mistaken for a crash.</remarks>
internal sealed class StartGuard(string path) : IDisposable
{
    private const string Listing = "listing"; private FileStream? _marker;
    /// <summary>True when mods are left out because of what happened last time.</summary>
    internal bool LeftOut { get; private set; }

    internal ModUse Begin()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); bool found = File.Exists(path);
            _marker = new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); var start = new byte[16];
            bool listing = System.Text.Encoding.ASCII.GetString(start, 0, _marker.ReadAtLeast(start, start.Length, false)) == Listing;
            _marker.SetLength(0); _marker.Write(System.Text.Encoding.ASCII.GetBytes(found ? Listing : "mods")); _marker.Flush(true);
            LeftOut = found; return !found ? ModUse.All : listing ? ModUse.None : ModUse.Listed;
        }
        // Another copy holds it, or nothing can be written here: then there is nothing to go by.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Dispose(); return ModUse.All; }
    }

    /// <summary>The game is up: whatever goes wrong from here on, a player can switch mods off by hand.</summary>
    internal void Reached()
    {
        if (_marker is null) return;
        Dispose(); try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    public void Dispose() { _marker?.Dispose(); _marker = null; }
}
