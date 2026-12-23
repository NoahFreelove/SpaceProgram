using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Game.Core.Scripts;

namespace Game.Core.Content;

/// <summary>What is in a pack, whether it lies in a folder or is still in the archive it came in: found once, and before any of it is read.</summary>
internal abstract class PackFiles
{
    internal const string Manifest = "pack.json", Assets = "assets", Archive = ".zip";
    private readonly SortedDictionary<string, string> _places = new(StringComparer.Ordinal);
    private readonly Action<string, string> _problem; private readonly Lazy<string> _fingerprint; private long _json, _assets; private int _count;

    /// <param name="problem">Told the path and what is wrong with it; the rest of the pack is still listed.</param>
    protected PackFiles(Action<string, string> problem) { _problem = problem; _fingerprint = new(Digest); }

    /// <summary>Paths inside the pack with <c>/</c> between folders, in an order that does not depend on the file system.</summary>
    internal IReadOnlyCollection<string> Names => _places.Keys;
    /// <summary>Where a file is, for people to read. In an archive no such path exists on the disk.</summary>
    internal string? Find(string name) => _places.GetValueOrDefault(name);

    /// <summary>Names of the folders with something in them, which say what kinds of thing the pack brings: "parts", "missions", "sounds".</summary>
    internal IReadOnlyList<string> Kinds => _kinds ??= Names.Select(n => n.Split('/')).Where(at => at.Length > 1)
        .Select(at => at[0] != Assets ? at[0] : at.Length > 2 ? at[1] : at[0]).Distinct().ToArray();
    private string[]? _kinds;
    /// <inheritdoc cref="LoadedPack.Scripts"/>
    internal ModScripts? Scripts => (_scripts ??= new(() => ModScripts.In(this))).Value;
    private Lazy<ModScripts?>? _scripts;

    /// <exception cref="InvalidDataException">There is more in the pack than <see cref="ModLimits"/> allows, or it is an archive that cannot be trusted.</exception>
    internal static PackFiles Open(string path, Action<string, string> problem) =>
        IsArchive(path) && !System.IO.Directory.Exists(path) ? new ArchiveFiles(path, problem) : new FolderFiles(path, problem);
    internal static bool IsArchive(string path) => path.EndsWith(Archive, StringComparison.OrdinalIgnoreCase);

    // ---- listing --------------------------------------------------------

    protected void Problem(string place, string message) => _problem(place, message);
    /// <summary>Counts everything that is there, whether the game has a use for it or not.</summary>
    protected void Count()
    {
        if (++_count > ModLimits.Files) throw new InvalidDataException($"There are more than {ModLimits.Files:N0} files and folders in this mod.");
    }
    /// <summary>Whether a file means anything to the game. Anything else may lie there and is never opened.</summary>
    protected static bool Matters(string name) => name == Manifest || IsAsset(name) || name.Contains('/') && name.EndsWith(".json", StringComparison.Ordinal) || IsScript(name);
    /// <summary>A program lies among the entries that speak of it. Anywhere else it is only a file.</summary>
    internal static bool IsScript(string name) => name.StartsWith(ScriptLibrary.Folder + "/", StringComparison.Ordinal) && name.EndsWith(ScriptLibrary.Extension, StringComparison.Ordinal);
    private static bool IsAsset(string name) => name.StartsWith(Assets + "/", StringComparison.Ordinal);
    private static int Most(string name) => IsAsset(name) ? ModLimits.AssetFileBytes : IsScript(name) ? ModLimits.ScriptFileBytes : ModLimits.JsonFileBytes;

    /// <summary>Takes a file into the list, unless there is something about its size.</summary>
    protected void Add(string name, string place, long size)
    {
        if (size <= 0) { Problem(place, "This file is empty, or is not an ordinary file."); return; }
        if (size > Most(name)) { Problem(place, TooLarge(size, Most(name))); return; }
        bool asset = IsAsset(name);
        if (asset ? (_assets += size) > ModLimits.AssetBytes : (_json += size) > ModLimits.JsonBytes)
            throw new InvalidDataException($"The {(asset ? "assets" : "JSON files and scripts")} in this mod add up to more than "
                + $"{(asset ? ModLimits.AssetBytes : ModLimits.JsonBytes) >> 20} MB.");
        _places.Add(name, place);
    }

    internal static bool IsLink(FileSystemInfo item) => item.LinkTarget is not null || (item.Attributes & FileAttributes.ReparsePoint) != 0;
    internal static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException;
    protected const string LinkInside = "This is a link, and links are not followed. Put the file itself here.";
    protected static readonly string TooDeep = $"Folders go no deeper than {ModLimits.FolderDepth} levels.";
    protected static string TooLarge(long size, long most) => most < 1 << 20 ? $"This file is too large: {size / 1024.0:N0} KB, and {most >> 10} KB is the most." : $"This file is too large: {size / 1048576.0:N1} MB, and {most >> 20} MB is the most.";

    // ---- reading --------------------------------------------------------

    /// <summary>Reads one of <see cref="Names"/>, but never more of it than such a file may have, whatever size it claims to have. Safe on any thread.</summary>
    internal byte[] Read(string name) => Read(name, Find(name) ?? throw new FileNotFoundException($"There is no {name}."), Most(name));
    protected abstract byte[] Read(string name, string place, int most);
    internal string ReadText(string name) { using var reader = new StreamReader(new MemoryStream(Read(name)), Encoding.UTF8); return reader.ReadToEnd(); }
    /// <summary>Lets go of the file on the disk. The next read takes hold of it again.</summary>
    internal virtual void Rest() { }

    // ---- telling one from another ---------------------------------------

    /// <summary>The same for the same files, however they are packed and whatever the folder is called; different as soon as one byte or one name
    /// is. Worked out from the files as they are when somebody first asks.</summary>
    /// <remarks>SHA-256 over every file the game would read, in the order of <see cref="Names"/>. Lengths go in as well, so that nothing can move
    /// from the end of one file to the start of the next unnoticed. One that cannot be read counts as just that.</remarks>
    internal string Fingerprint => _fingerprint.Value;
    private string Digest()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); Span<byte> length = stackalloc byte[8]; hash.AppendData("Space Program mod, 1"u8);
        foreach (string name in Names)
        {
            byte[] called = Encoding.UTF8.GetBytes(name), bytes = []; long size;
            try { bytes = Read(name); size = bytes.Length; } catch (Exception ex) when (IsFileError(ex) || ex is InvalidDataException) { size = -1; }
            BinaryPrimitives.WriteInt64LittleEndian(length, called.Length); hash.AppendData(length); hash.AppendData(called);
            BinaryPrimitives.WriteInt64LittleEndian(length, size); hash.AppendData(length); hash.AppendData(bytes);
        }
        Rest(); return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

/// <summary>A pack in a folder of its own: ordinary files only.</summary>
/// <remarks>Links are not followed, so a pack cannot reach outside its own folder or lead the search in circles.
/// Pipes, sockets and devices report a size of zero, and an empty file is of no use either.</remarks>
internal sealed class FolderFiles : PackFiles
{
    internal FolderFiles(string root, Action<string, string> problem) : base(problem) => Walk(new(root), "", 0);

    private void Walk(DirectoryInfo folder, string prefix, int depth)
    {
        FileSystemInfo[] items;
        // Names with a leading dot belong to tools such as git.
        try
        {
            items = folder.EnumerateFileSystemInfos().Where(i => i.Name[0] != '.').Take(ModLimits.Files + 1).OrderBy(i => i.Name, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception ex) when (IsFileError(ex)) { Problem(folder.FullName, "This folder cannot be read."); return; }
        foreach (var item in items)
        {
            Count(); string name = prefix + item.Name;
            if (IsLink(item)) { Problem(item.FullName, LinkInside); continue; }
            if (item is DirectoryInfo inner)
            {
                if (depth + 1 > ModLimits.FolderDepth) Problem(item.FullName, TooDeep); else Walk(inner, name + "/", depth + 1);
                continue;
            }
            if (!Matters(name)) continue;
            try { Add(name, item.FullName, ((FileInfo)item).Length); }
            catch (Exception ex) when (IsFileError(ex)) { Problem(item.FullName, "This file cannot be read."); }
        }
    }

    protected override byte[] Read(string name, string place, int most)
    {
        using var stream = new FileStream(place, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        var buffer = new byte[(int)Math.Clamp(stream.Length, 0, most) + 1]; int filled = 0;
        while (stream.Read(buffer, filled, buffer.Length - filled) is > 0 and var got)
        {
            filled += got; if (filled > most) throw new InvalidDataException(TooLarge(Math.Max(filled, stream.Length), most));
            if (filled == buffer.Length) Array.Resize(ref buffer, (int)Math.Min(most + 1L, buffer.Length * 2L + 4096));
        }
        return buffer.AsSpan(0, filled).ToArray();
    }
}
