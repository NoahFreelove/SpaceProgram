using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Invariant 1, the standing contract's own words: "<c>Engine.Sim</c> must
/// not contain the token <c>float</c> at all." A source-scan guard test
/// (13b hygiene, addendum B6) rather than a build-time grep someone has to
/// remember to run — the 13a rewording made the token genuinely absent, and
/// this pins THAT fact so a future edit that reintroduces it fails the
/// suite instead of waiting to be noticed. Must PASS today.
/// </summary>
public class InvariantGuardTests
{
    private static readonly Regex FloatToken = new(@"\bfloat\b", RegexOptions.Compiled);

    [Fact]
    public void EngineSim_SourceNeverContainsTheTokenFloat()
    {
        string engineSimDirectory = ResolveEngineSimSourceDirectory();
        var offenders = new List<string>();

        foreach (string file in Directory.EnumerateFiles(
            engineSimDirectory, "*.cs", SearchOption.AllDirectories))
        {
            // bin/ and obj/ hold build output, not authored source: copied
            // XML doc comments from OTHER projects' references (e.g.
            // Engine.Core's own float-boundary documentation — Invariant 2
            // — legitimately says "float"), and generated files
            // (AssemblyInfo, AssemblyAttributes) this invariant was never
            // about. Restricting to *.cs already excludes the *.xml those
            // doc comments live in; this excludes generated *.cs too.
            if (IsBuildOutputPath(file))
                continue;

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
                if (FloatToken.IsMatch(lines[i]))
                    offenders.Add($"{file}:{i + 1}: {lines[i].Trim()}");
        }

        Assert.True(offenders.Count == 0,
            "Invariant 1 (\"Engine.Sim must not contain the token float at all\") " +
            $"violated by {offenders.Count} line(s):\n" + string.Join('\n', offenders));
    }

    private static bool IsBuildOutputPath(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}");

    /// <summary>
    /// Walks up from the test binary's output directory looking for
    /// <c>src/Engine.Sim</c> — the same <c>ResolvePath</c> pattern
    /// <c>demos/Demo.Phase13a/Phase13aApp.cs:212-229</c> uses to find a
    /// specific SOURCE file from a build output, generalized here to find
    /// the repo root's <c>src/Engine.Sim</c> directory instead of one named
    /// file. A repo run finds it a few levels above
    /// <see cref="AppContext.BaseDirectory"/>; a published/relocated test
    /// binary finds nothing, and this throws rather than silently reporting
    /// zero offenders over zero files.
    /// </summary>
    private static string ResolveEngineSimSourceDirectory()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "src", "Engine.Sim");
            if (Directory.Exists(candidate))
                return Path.GetFullPath(candidate);
        }
        throw new DirectoryNotFoundException(
            "Could not find src/Engine.Sim by walking up from " + AppContext.BaseDirectory);
    }
}
