using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Game.Client;

/// <summary>Keeps what the game says in the terminal, in a file and for crash reports: whoever starts the game from a menu has no terminal.</summary>
internal sealed class GameLog : TextWriter
{
    private const int Kept = 200; private const long MostInFile = 4_000_000;
    private readonly TextWriter _terminal; private readonly StreamWriter? _file; private readonly StringBuilder _line = new();
    private static readonly Queue<string> Tail = new();
    private long _written;

    internal GameLog(TextWriter terminal, string? path)
    {
        _terminal = terminal; if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string before = Path.Combine(Path.GetDirectoryName(path)!, "log-before.txt"); if (File.Exists(path)) File.Move(path, before, true);
            _file = new(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { }
    }

    /// <summary>Everything written to standard error from now on is kept as well.</summary>
    internal static void Start(string? path) => Console.SetError(new GameLog(Console.Error, path));
    internal static string[] Last(int lines) { lock (Tail) { var all = Tail.ToArray(); return all[Math.Max(0, all.Length - lines)..]; } }

    public override Encoding Encoding => Encoding.UTF8;
    public override void Write(char value)
    {
        lock (Tail)
        {
            try { _terminal.Write(value); } catch (IOException) { }   // a terminal that was closed is no reason to stop
            if (value == '\r') return; if (value != '\n') { _line.Append(value); return; }
            string line = _line.ToString(); _line.Clear(); Tail.Enqueue(line); if (Tail.Count > Kept) Tail.Dequeue();
            if (_file is null || (_written += line.Length + 1) > MostInFile) return;
            try { _file.WriteLine($"{DateTime.Now:HH:mm:ss} {line}"); } catch (Exception ex) when (SafeFile.IsFileError(ex)) { }
        }
    }
    public override void Write(string? value) { if (value is null) return; lock (Tail) foreach (char c in value) Write(c); }
    public override void WriteLine(string? value) { lock (Tail) { Write(value); Write('\n'); } }
}
