using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace Game.Core.Content;

/// <summary>A pack that is still in the .zip it came in. Nothing is ever unpacked to the disk: each file is read into memory when it is wanted.</summary>
/// <remarks>
/// Whoever made the archive may have meant harm, so nothing it says of itself is believed. Its list of files is looked over before the library gets
/// to see it, names that lead elsewhere or are there twice end it at once, and a file is read up to the size it claims and must then be at its end.
/// An archive inside the archive is just a file nobody opens.
/// </remarks>
internal sealed class ArchiveFiles : PackFiles
{
    private const string Damaged = "This is not a whole .zip file. It may not have been fetched to the end; try fetching it again.";
    private readonly string _path; private readonly Dictionary<string, string> _entries = new(StringComparer.Ordinal); private readonly Lock _busy = new();
    private ZipArchive? _open; private (long Length, DateTime Written)? _was;

    internal ArchiveFiles(string path, Action<string, string> problem) : base(problem)
    {
        _path = path;
        try { lock (_busy) List(); }
        // Whatever it holds, it is one archive that is no good, and the next one is another matter.
        catch (Exception ex) when (ex is not (InvalidDataException or OutOfMemoryException) && !IsFileError(ex)) { Rest(); throw new InvalidDataException(Damaged, ex); }
        catch { Rest(); throw; }
    }

    // ---- listing --------------------------------------------------------

    private void List()
    {
        var archive = Hold(); var files = new List<(string Name, ZipArchiveEntry Entry)>(); long packed = 0;
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase), folders = new(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            Count(); string name = entry.FullName; bool folder = name.EndsWith('/'); if (folder) name = name[..^1];
            if (!IsProper(name)) throw new InvalidDataException($"A file in this archive is called \"{Shown(name)}\", which no file in a mod can be called. Nothing in it was used.");
            for (int at = name.IndexOf('/'); at >= 0; at = name.IndexOf('/', at + 1)) folders.Add(name[..at]);
            if (folder) { folders.Add(name); continue; }
            if (!names.Add(name)) throw Twice(name);
            // Files that share their packed bytes are how a small archive becomes an endless one.
            if (entry.CompressedLength < 0 || entry.CompressedLength > _was!.Value.Length - packed)
                throw new InvalidDataException("The files in this archive claim to take more room than it has. Nothing in it was used.");
            packed += entry.CompressedLength; files.Add((name, entry));
        }
        if (names.FirstOrDefault(folders.Contains) is { } both) throw Twice(both);
        // Names with a leading dot belong to tools such as git; one of them adds a folder of such files to every archive it makes.
        files.RemoveAll(f => f.Name.Split('/').Any(part => part[0] == '.' || part == "__MACOSX"));
        string top = Top(files); files.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        foreach (var (full, entry) in files)
        {
            string name = full[top.Length..], place = Path.Combine([_path, .. name.Split('/')]); if (!Matters(name)) continue;
            // The upper half holds what Unix says about a file; most programs leave it empty.
            if (((entry.ExternalAttributes >> 16) & 0xF000) is not (0 or 0x8000)) { Problem(place, LinkInside); continue; }
            if (name.Count(c => c == '/') > ModLimits.FolderDepth) { Problem(place, TooDeep); continue; }
            if (entry.IsEncrypted) throw new InvalidDataException("This archive is locked with a password, so nothing in it can be read.");
            if (entry.Length > ModLimits.ArchiveLoose && entry.Length / Math.Max(1, entry.CompressedLength) > ModLimits.ArchiveRatio)
            {
                Problem(place, $"This file would become {entry.Length / Math.Max(1, entry.CompressedLength):N0} times larger when unpacked. {ModLimits.ArchiveRatio} times is the most."); continue;
            }
            Add(name, place, entry.Length); if (Find(name) is not null) _entries[name] = entry.FullName;
        }
        InvalidDataException Twice(string name) => new($"There are two files called \"{Shown(name)}\" in this archive. Nothing in it was used.");
    }

    /// <summary>The folder everything is in, which is what most programs make of a folder; or nothing when the mod starts at the top.</summary>
    private static string Top(List<(string Name, ZipArchiveEntry)> files)
    {
        if (files.Any(f => f.Name == Manifest)) return "";
        var mods = files.Where(f => f.Name.EndsWith("/" + Manifest, StringComparison.Ordinal) && f.Name.Count(c => c == '/') == 1).Select(f => f.Name[..^Manifest.Length]).ToArray();
        if (mods.Length > 1) throw new InvalidDataException("There are several mods in this archive. Take them out and put each of them here by itself.");
        if (mods.Length == 1) { string top = mods[0]; files.RemoveAll(f => !f.Name.StartsWith(top, StringComparison.Ordinal)); return top; }
        throw new InvalidDataException(files.Any(f => IsArchive(f.Name)) ? "There is no pack.json in this archive, only another archive. Take that one out and put it here."
            : "There is no pack.json in this archive, so it is not a mod.");
    }

    /// <summary>Whether a path stays where it is put, on any system, and shows what it says.</summary>
    private static bool IsProper(string name)
    {
        if (name.Length is 0 or > ModLimits.PathLength || name.Split('/').Any(part => part.Length == 0 || part.All(c => c is '.' or ' ') || part.Length > ModLimits.PathPartLength)) return false;
        foreach (var letter in name.EnumerateRunes())
            if (letter.Value is '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or 0xFFFD || Rune.GetUnicodeCategory(letter) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
        return true;
    }
    private static string Shown(string name)
    {
        string text = string.Concat(name.Take(60).Select(c => char.IsControl(c) || char.IsSurrogate(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format ? '?' : c));
        return name.Length > 60 ? text + "..." : text;
    }

    // ---- the file on the disk -------------------------------------------

    private ZipArchive Hold()
    {
        if (_open is not null) return _open;
        var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            var now = (stream.Length, File.GetLastWriteTimeUtc(stream.SafeFileHandle)); if (now != (_was ??= now)) throw new IOException("This archive was changed while the game was running.");
            CheckList(stream); return _open = new(stream, ZipArchiveMode.Read);
        }
        catch { stream.Dispose(); throw; }
    }
    internal override void Rest() { lock (_busy) { _open?.Dispose(); _open = null; } }

    /// <summary>Counts what the list at the end of the archive holds. The library makes an object of every line in it, however many there are.</summary>
    private static void CheckList(FileStream stream)
    {
        const int trailer = 22, line = 46, longest = ushort.MaxValue;
        if (stream.Length < trailer) throw new InvalidDataException(Damaged);
        if (stream.Length > ModLimits.ArchiveBytes) throw new InvalidDataException(TooLarge(stream.Length, ModLimits.ArchiveBytes));
        var tail = new byte[(int)Math.Min(stream.Length, trailer + longest)]; stream.Seek(-tail.Length, SeekOrigin.End); stream.ReadExactly(tail);
        int at = tail.AsSpan(0, tail.Length - trailer + 4).LastIndexOf("PK\x05\x06"u8); if (at < 0) throw new InvalidDataException(Damaged);
        var end = tail.AsSpan(at); int count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]), start = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) != 0) throw new InvalidDataException("This is one part of an archive that was cut into several. Get the mod in one piece.");
        if (start == uint.MaxValue || size == uint.MaxValue) throw new InvalidDataException("This is a kind of .zip made for very large files. Pack the mod again as an ordinary one.");
        if (count > ModLimits.Files) throw new InvalidDataException($"There are more than {ModLimits.Files:N0} files and folders in this mod.");
        if (start + (long)size > stream.Length - tail.Length + at || size > ModLimits.ArchiveListBytes) throw new InvalidDataException(Damaged);
        // Four more bytes than the list should have: whatever is read there must not be one more line.
        var list = new byte[size + 4]; stream.Seek(start, SeekOrigin.Begin); int got = stream.ReadAtLeast(list, list.Length, false), found = 0, next = 0;
        while (next + line <= got && list.AsSpan(next).StartsWith("PK\x01\x02"u8))
        {
            var head = list.AsSpan(next); found++;
            next += line + BinaryPrimitives.ReadUInt16LittleEndian(head[28..]) + BinaryPrimitives.ReadUInt16LittleEndian(head[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(head[32..]);
        }
        if (found != count || next > size || list.AsSpan(next).StartsWith("PK\x01\x02"u8)) throw new InvalidDataException(Damaged);
        stream.Seek(0, SeekOrigin.Begin);
    }

    protected override byte[] Read(string name, string place, int most)
    {
        lock (_busy)
        {
            if (Hold().GetEntry(_entries[name]) is not { } entry || entry.Length > most) throw new InvalidDataException(Damaged);
            var bytes = new byte[entry.Length]; bool whole;
            try { using var stream = entry.Open(); whole = stream.ReadAtLeast(bytes, bytes.Length, false) == bytes.Length && stream.ReadByte() < 0; }
            catch (Exception ex) when (!IsFileError(ex) && ex is not OutOfMemoryException) { throw new InvalidDataException("This file cannot be unpacked. Pack the mod again as an ordinary .zip.", ex); }
            if (!whole) throw new InvalidDataException("This file does not have the size the archive says.");
            return Checksum(bytes) == entry.Crc32 ? bytes : throw new InvalidDataException("This file is damaged. Fetch the archive again.");
        }
    }

    private static readonly uint[] Sums = Enumerable.Range(0, 256).Select(i => { uint v = (uint)i; for (int bit = 0; bit < 8; bit++) v = (v & 1) != 0 ? 0xEDB88320 ^ (v >> 1) : v >> 1; return v; }).ToArray();
    /// <summary>The check every .zip carries for each file. It catches accidents, not intentions.</summary>
    private static uint Checksum(byte[] bytes) { uint sum = uint.MaxValue; foreach (byte b in bytes) sum = Sums[(byte)(sum ^ b)] ^ (sum >> 8); return ~sum; }
}
