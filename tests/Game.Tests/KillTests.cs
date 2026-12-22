using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Game.Client;
using Game.Core.Content;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Kills a program that saves without pause, at random moments, and looks at what it leaves behind. Set SPACE_PROGRAM_KILLS for more of them.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class KillTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("spaceprogram-kills-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void KillingTheGameAtAnyMomentLeavesACareerThatLoads()
    {
        int kills = int.TryParse(Environment.GetEnvironmentVariable("SPACE_PROGRAM_KILLS"), out int asked) ? asked : 6; var random = new Random(20261222);
        var content = PlayableContent.Load([], GameRules.Create()); long acknowledged = 0, saves = 0; int unfinished = 0, ahead = 0, files = 0;
        for (int i = 0; i < kills; i++)
        {
            var said = KillOne(random.NextDouble() * 700); acknowledged = said[^1].Count; saves += said.Count(s => s.Saved);
            var left = Directory.EnumerateFiles(_folder, "*.tmp", SearchOption.AllDirectories).ToArray(); unfinished += left.Length;
            foreach (string file in left) File.Delete(file);
            var (count, read) = Saver.Check(content, _folder); files += read;
            Assert.True(count >= acknowledged, $"{acknowledged} were saved, but only {count} are there."); if (count > acknowledged) ahead++; acknowledged = count;
        }
        output.WriteLine($"{kills} kills in {saves} acknowledged saves. {unfinished} times a file was left half written, {ahead} times the last save was there although it had not been acknowledged yet, {files} files read.");
        Assert.True(saves > kills);
    }

    /// <returns>What the saver said about the disk, in order.</returns>
    private (bool Saved, long Count)[] KillOne(double milliseconds)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            [typeof(KillTests).Assembly.Location, "save", _folder]) { RedirectStandardOutput = true, RedirectStandardError = true };
        // This process collects with many threads; one that lives for a second should not.
        start.Environment["DOTNET_gcServer"] = "0";
        using var saver = Process.Start(start)!; var lines = new List<string>(); using var ready = new System.Threading.ManualResetEventSlim();
        saver.OutputDataReceived += (_, e) => { if (e.Data is null) return; lock (lines) lines.Add(e.Data); if (e.Data.StartsWith("saved")) ready.Set(); };
        saver.BeginOutputReadLine();
        var errors = saver.StandardError.ReadToEndAsync(); Assert.True(ready.Wait(60_000), $"The saver never saved. {string.Join('\n', lines)}");
        var clock = Stopwatch.StartNew(); while (clock.Elapsed.TotalMilliseconds < milliseconds) { }
        saver.Kill(); saver.WaitForExit(); Assert.Equal(137, saver.ExitCode); Assert.Equal("", errors.Result);
        lock (lines) return lines.Where(l => !l.StartsWith("ready")).Select(l => (l.StartsWith("saved"), long.Parse(l.Split(' ')[1]))).ToArray();
    }
}
