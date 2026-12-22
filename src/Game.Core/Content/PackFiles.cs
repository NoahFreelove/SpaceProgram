using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;

namespace Game.Core.Content;

/// <summary>What is in a pack's folder: ordinary files only, found once and before any is opened.</summary>
/// <remarks>Links are not followed, so a pack cannot reach outside its own folder or lead the search in circles.
/// Pipes, sockets and devices report a size of zero, and an empty file is of no use either.</remarks>
internal sealed class PackFiles
{
    internal const string Manifest = "pack.json", Assets = "assets";
    private readonly SortedDictionary<string, string> _paths = new(StringComparer.Ordinal);

    /// <summary>Paths inside the pack with <c>/</c> between folders, in an order that does not depend on the file system.</summary>
    internal IReadOnlyCollection<string> Names => _paths.Keys;
    internal string? Find(string name) => _paths.GetValueOrDefault(name);

    /// <param name="problem">Told the path and what is wrong with it; the rest of the pack is still listed.</param>
    /// <exception cref="InvalidDataException">There is more in the pack than <see cref="ModLimits"/> allows.</exception>
    internal static PackFiles List(string root, Action<string, string> problem)
    {
        var result = new PackFiles(); int count = 0; long json = 0, assets = 0;
        Walk(new(root), "", 0); return result;

        void Walk(DirectoryInfo folder, string prefix, int depth)
        {
            FileSystemInfo[] items;
            // Names with a leading dot belong to tools such as git.
            try
            {
                items = folder.EnumerateFileSystemInfos().Where(i => i.Name[0] != '.').Take(ModLimits.Files + 1).OrderBy(i => i.Name, StringComparer.Ordinal)
                    .ToArray();
            }
            catch (Exception ex) when (IsFileError(ex)) { problem(folder.FullName, "This folder cannot be read."); return; }
            foreach (var item in items)
            {
                if (++count > ModLimits.Files) throw new InvalidDataException($"There are more than {ModLimits.Files:N0} files and folders in this mod.");
                string name = prefix + item.Name;
                if (IsLink(item)) { problem(item.FullName, "This is a link, and links are not followed. Put the file itself here."); continue; }
                if (item is DirectoryInfo inner)
                {
                    if (depth + 1 > ModLimits.FolderDepth) problem(item.FullName, $"Folders go no deeper than {ModLimits.FolderDepth} levels.");
                    else Walk(inner, name + "/", depth + 1);
                    continue;
                }
                bool asset = name.StartsWith(Assets + "/", StringComparison.Ordinal);
                if (!asset && name != Manifest && !(depth > 0 && name.EndsWith(".json", StringComparison.Ordinal))) continue;
                long size;
                try { size = ((FileInfo)item).Length; } catch (Exception ex) when (IsFileError(ex))
                {
                    problem(item.FullName, "This file cannot be read."); continue;
                }
                if (size == 0) { problem(item.FullName, "This file is empty, or is not an ordinary file."); continue; }
                int most = asset ? ModLimits.AssetFileBytes : ModLimits.JsonFileBytes;
                if (size > most) { problem(item.FullName, TooLarge(size, most)); continue; }
                if (asset ? (assets += size) > ModLimits.AssetBytes : (json += size) > ModLimits.JsonBytes)
                    throw new InvalidDataException($"The {(asset ? "assets" : "JSON files")} in this mod add up to more than "
                        + $"{(asset ? ModLimits.AssetBytes : ModLimits.JsonBytes) >> 20} MB.");
                result._paths.Add(name, item.FullName);
            }
        }
    }

    internal static bool IsLink(FileSystemInfo item) => item.LinkTarget is not null || (item.Attributes & FileAttributes.ReparsePoint) != 0;
    internal static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException;
    private static string TooLarge(long size, long most) => $"This file is too large: {size / 1048576.0:N1} MB, and {most >> 20} MB is the most.";

    /// <summary>Reads a file, but never more than <paramref name="most"/> bytes of it, whatever size it claims to have.</summary>
    internal static byte[] Read(string path, int most)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        var buffer = new byte[(int)Math.Clamp(stream.Length, 0, most) + 1]; int filled = 0;
        while (stream.Read(buffer, filled, buffer.Length - filled) is > 0 and var got)
        {
            filled += got; if (filled > most) throw new InvalidDataException(TooLarge(Math.Max(filled, stream.Length), most));
            if (filled == buffer.Length) Array.Resize(ref buffer, (int)Math.Min(most + 1L, buffer.Length * 2L + 4096));
        }
        return buffer.AsSpan(0, filled).ToArray();
    }
    internal static string ReadText(string path, int most)
    {
        using var reader = new StreamReader(new MemoryStream(Read(path, most)), Encoding.UTF8); return reader.ReadToEnd();
    }
}
