using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Content;
using Game.Core.Scripts;

namespace Game.Client;

/// <summary>Programs that the player has written: .lua files in a folder of their own, changed with any editor. They are read when they are started, and never before.</summary>
/// <param name="known">Where the fingerprints of those that have run are kept.</param>
internal sealed class OwnPrograms(string folder, string known)
{
    private const int Most = 200;
    /// <summary>The player's own folder; pictures get one that is thrown away.</summary>
    internal static OwnPrograms For(GameServices services) => services.IsCapture && Path.Combine(Path.GetTempPath(), $"space-program-capture-{Environment.ProcessId}") is var scratch
        ? new(Path.Combine(scratch, "programs"), Path.Combine(scratch, "known-programs")) : new(UserPaths.Programs, UserPaths.KnownPrograms);

    internal string Folder => folder;
    /// <summary>What has run here before. Without the list, only what lies in the folder is known; nothing is lost with it but a question.</summary>
    internal KnownPrograms Known()
    {
        void Try(Action what) { try { what(); } catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"Known programs: {ex.Message}"); } }
        string[] marks = []; if (File.Exists(known)) Try(() => marks = File.ReadAllLines(known)); return new(marks, now => Try(() => SafeFile.Write(known, string.Join('\n', now) + '\n')), Read);
    }

    /// <summary>What lies there now. The folder is made if there is none, so that somebody who has read its name can find it.</summary>
    internal IReadOnlyList<ScriptProgram> Look()
    {
        try
        {
            return Directory.CreateDirectory(folder).EnumerateFiles("*" + ScriptLibrary.Extension).Where(f => f.Name[0] != '.' && f.LinkTarget is null)
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Name, StringComparer.Ordinal).Take(Most).Select(f => ScriptProgram.Own(f.Name, Read)).ToArray();
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"Programs: {ex.Message}"); return []; }
    }

    /// <summary>A file in the folder, or in a folder inside it. Nothing else can be reached from here, whatever a program asks for.</summary>
    /// <exception cref="InvalidDataException">It is there and cannot be used.</exception>
    private string? Read(string name)
    {
        string[] steps = name.Split('/'); if (steps.Any(s => s.Length == 0 || s[0] == '.' || s.Any(c => char.IsControl(c) || c is '\\' or ':'))) return null; string at = folder;
        try
        {
            for (int i = 0; i < steps.Length; i++) { at = Path.Combine(at, steps[i]); FileSystemInfo here = i < steps.Length - 1 ? new DirectoryInfo(at) : new FileInfo(at); if (!here.Exists || here.LinkTarget is not null) return null; }
            // Pipes and devices say that they are empty as well, and reading from one can take for ever.
            if (new FileInfo(at).Length == 0) return ""; using var stream = File.OpenRead(at); var bytes = new byte[ModLimits.ScriptFileBytes + 1]; int size = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (size == bytes.Length) throw new InvalidDataException($"this file is too large. {ModLimits.ScriptFileBytes >> 10} KB is the most.");
            using var text = new StreamReader(new MemoryStream(bytes, 0, size)); return text.ReadToEnd();
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { throw new InvalidDataException(SafeFile.Say(ex)); }
    }

    /// <summary>Puts a copy of a program there, to be changed. Never writes over anything.</summary>
    /// <returns>What it is called there.</returns>
    /// <exception cref="InvalidDataException">There is no program, or no room for it.</exception>
    internal string Take(ScriptProgram program)
    {
        string text = program.Read(program.File) ?? throw new InvalidDataException("there is no such file any more"), name = Path.GetFileNameWithoutExtension(program.File), file = name + ScriptLibrary.Extension;
        for (int i = 2; new FileInfo(Path.Combine(folder, file)) is { Exists: true } or { LinkTarget: not null } || Directory.Exists(Path.Combine(folder, file)); i++) file = $"{name}-{i}{ScriptLibrary.Extension}";
        try { Directory.CreateDirectory(folder); SafeFile.Write(Path.Combine(folder, file), text); return file; } catch (Exception ex) when (SafeFile.IsFileError(ex)) { throw new InvalidDataException(SafeFile.Say(ex)); }
    }
}
