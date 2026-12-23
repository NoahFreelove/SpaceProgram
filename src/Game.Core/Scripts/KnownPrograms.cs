using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Game.Core.Scripts;

/// <summary>Programs that the player has started on this computer, by the fingerprints of their texts.</summary>
/// <remarks>A save brings the text of its programs along, and one from somebody else can bring any. What is not known here waits until the player starts it.
/// The save itself has nothing in it to go by: a sign that it was made here would say something about its player, and could be put into another one.</remarks>
/// <param name="marks">Fingerprints from earlier, the oldest first.</param>
/// <param name="keep">Writes them down, whenever there is a new one.</param>
/// <param name="read">Gives the text of a file in the player's own folder, or null.</param>
public sealed class KnownPrograms(IEnumerable<string>? marks = null, Action<IReadOnlyList<string>>? keep = null, Func<string, string?>? read = null)
{
    public const int Most = 2000;
    private readonly List<string> _marks = [.. (marks ?? []).Where(m => m.Length == 2 * SHA256.HashSizeInBytes && m.All(char.IsAsciiHexDigitUpper)).TakeLast(Most)];

    /// <summary>Whether this very text has run here before, or lies in the folder under this name.</summary>
    public bool Knows(string file, string text)
    {
        lock (_marks) if (_marks.Contains(MarkOf(text))) return true; try { return read?.Invoke(file) == text; } catch (InvalidDataException) { return false; }
    }
    /// <summary>The player has started a program that consists of these.</summary>
    public void Remember(IEnumerable<string> texts)
    {
        lock (_marks)
        {
            bool isNew = false; foreach (string mark in texts.Select(MarkOf)) { isNew |= !_marks.Remove(mark); _marks.Add(mark); }
            if (!isNew) return; if (_marks.Count > Most) _marks.RemoveRange(0, _marks.Count - Most); keep?.Invoke(_marks);
        }
    }
    private static string MarkOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
