using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Game.Client;

/// <summary>Replaces files so that a crash, a kill, a power cut or a full disk leaves the old one or the new one, never half of one.</summary>
/// <remarks>The new text is written beside the old and flushed to the disk before it takes the old one's name, and then the folder is
/// flushed too, or a power cut could still bring back a name without its contents.</remarks>
internal static partial class SafeFile
{
    private const string Unfinished = ".tmp"; private static int _count;
    /// <summary>Tests open something here that fails the way a disk does.</summary>
    internal static AsyncLocal<Func<string, FileStream>?> Opening { get; } = new();

    /// <param name="ready">Called when the new text is safe on the disk and the old file is still in its place: the moment to keep that one.</param>
    internal static void Write(string path, string text, Action? ready = null)
    {
        path = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); string temporary = Beside(path);
        try
        {
            using (var file = Opening.Value?.Invoke(temporary) ?? new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(Encoding.UTF8.GetBytes(text)); file.Flush(true);
            }
            ready?.Invoke(); File.Move(temporary, path, true);
        }
        catch { Discard(temporary); throw; }
        FlushFolder(Path.GetDirectoryName(path)!);
    }

    /// <summary>Gives a file that will be replaced, never changed, a second name. That takes no space, so it works on a full disk as well.</summary>
    internal static void Keep(string path, string name)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(name)!); string temporary = Beside(name);
        try
        {
            if (OperatingSystem.IsWindows() || Link(path, temporary) != 0)
            {
                File.Copy(path, temporary, true); using var copy = new FileStream(temporary, FileMode.Open, FileAccess.ReadWrite); copy.Flush(true);
            }
            File.Move(temporary, name, true);
        }
        // Renaming one of two names of the same file to the other succeeds and does nothing.
        finally { Discard(temporary); }
    }

    /// <summary>Moves a file nobody can read out of the way, so that it is not written over: somebody else may still be able to.</summary>
    /// <returns>Where it is now, or null when it could not be moved.</returns>
    internal static string? SetAside(string path, string why)
    {
        string stem = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}-{why}"), end = Path.GetExtension(path), to = stem + end;
        try
        {
            for (int i = 2; File.Exists(to); i++) to = $"{stem}-{i.ToString(CultureInfo.InvariantCulture)}{end}";
            File.Move(path, to); Console.Error.WriteLine($"{path} is {why}. It was kept as {Path.GetFileName(to)}."); return to;
        }
        catch (Exception ex) when (IsFileError(ex)) { return null; }
    }

    /// <summary>Clears away what writes that never finished have left in a folder.</summary>
    /// <param name="age">How old it must be, in case another copy of the game is writing there right now.</param>
    internal static void Sweep(string folder, TimeSpan age)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*" + Unfinished))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) >= age) Discard(file);
        }
        catch (Exception ex) when (IsFileError(ex)) { }
    }

    internal static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException;

    /// <summary>What went wrong with a file, for somebody who only wants to play.</summary>
    internal static string Say(Exception ex) => ex switch
    {
        IOException { HResult: 28 or unchecked((int)0x80070070) or unchecked((int)0x80070027) } => "the disk is full",
        IOException { HResult: 122 } => "there is no room left in your disk quota", IOException { HResult: 27 } => "the file would be larger than is allowed here",
        IOException { HResult: 30 } => "the disk can only be read, not written", IOException { HResult: 5 } => "the disk reports an error",
        UnauthorizedAccessException => "the game is not allowed to write in that folder",
        IOException => ex.Message.TrimEnd('.'), _ => $"of a mistake in the game ({ex.GetType().Name})",
    };

    private static string Beside(string path) => $"{path}.{Environment.ProcessId}-{Interlocked.Increment(ref _count)}{Unfinished}";
    private static void Discard(string file) { try { File.Delete(file); } catch (Exception ex) when (IsFileError(ex)) { } }

    private static void FlushFolder(string folder)
    {
        if (OperatingSystem.IsWindows()) return;
        int handle = OpenFolder(folder, 0); if (handle < 0) return; _ = Flush(handle); _ = Close(handle);
    }
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8)] private static partial int OpenFolder(string path, int flags);
    [LibraryImport("libc", EntryPoint = "fsync")] private static partial int Flush(int handle);
    [LibraryImport("libc", EntryPoint = "close")] private static partial int Close(int handle);
    [LibraryImport("libc", EntryPoint = "link", StringMarshalling = StringMarshalling.Utf8)] private static partial int Link(string from, string to);
}
