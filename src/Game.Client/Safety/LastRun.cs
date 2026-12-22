using System;
using System.IO;

namespace Game.Client;

/// <summary>Notices at the start that the game before this one never got to say goodbye: killed, out of power, or taken down by the graphics driver.</summary>
/// <remarks>A file exists for as long as the game runs, and is locked by it, so that a second copy does not take the first for a crash.</remarks>
internal sealed class LastRun : IDisposable
{
    private readonly string _path; private FileStream? _marker;
    /// <summary>What the last run left behind, or null when it ended well: empty when it had no chance to say anything, else what it wanted said.</summary>
    internal string? Left { get; private set; }

    internal LastRun(string path)
    {
        _path = path;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); bool found = File.Exists(path);
            _marker = new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (found) { using var reader = new StreamReader(_marker, leaveOpen: true); Left = reader.ReadToEnd().Trim(); }
            _marker.SetLength(0); _marker.Flush(true);
        }
        // Another copy holds it, or nothing can be written here: then there is nothing to go by.
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { _marker?.Dispose(); _marker = null; }
    }

    /// <summary>Leaves a message for the next start, because this one is about to end where the player cannot be told.</summary>
    internal void Tell(string message)
    {
        if (_marker is null) return;
        try { _marker.SetLength(0); _marker.Write(System.Text.Encoding.UTF8.GetBytes(message)); _marker.Flush(true); _marker.Dispose(); _marker = null; }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { }
    }

    /// <summary>The game ended the way it should.</summary>
    public void Dispose()
    {
        if (_marker is null) return;
        try { _marker.Dispose(); File.Delete(_path); } catch (Exception ex) when (SafeFile.IsFileError(ex)) { }
        _marker = null;
    }
}
