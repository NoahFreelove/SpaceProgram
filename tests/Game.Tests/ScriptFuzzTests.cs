using System;
using System.Linq;
using System.Text;
using Game.Scripting;
using Xunit;

namespace Game.Tests;

/// <summary>Thousands of programs that nobody wrote, and thousands of damaged ones. The seeds are fixed, so what is found is found again.
/// <c>SCRIPT_FUZZ=50 dotnet test ...</c> does fifty times as much, with other seeds.</summary>
public class ScriptFuzzTests
{
    private static readonly int Rounds = int.TryParse(Environment.GetEnvironmentVariable("SCRIPT_FUZZ"), out int rounds) ? rounds : 1;
    private static readonly ScriptLimits Limits = new() { Memory = 1 << 20 };
    private static string[] Texts => [.. ScriptLanguageTests.Names.Select(n => ScriptBench.File(n + ".lua")), .. ScriptTricks.Programs.Select(p => p.Text), ScriptPrograms.Make(1), ScriptPrograms.Make(2), ScriptPrograms.Make(3)];

    /// <summary>Runs for a while. Whatever happens has to be one of the ways a script may end.</summary>
    /// <param name="mayBeInternal">For machines that were damaged on purpose: finding out counts as an ending.</param>
    private static void Use(ScriptMachine machine, ScriptTask task, bool mayBeInternal = false, int budget = 20_000)
    {
        long before = GC.GetAllocatedBytesForCurrentThread(); task.Run(budget); Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40_000_000);
        if (!mayBeInternal) Assert.NotEqual(ScriptErrorKind.Internal, task.Problem?.Kind); Assert.InRange(task.Used, 0, 2_000_000); Assert.InRange(machine.MemoryCounted, 0, 3 * Limits.Memory);
    }

    /// <summary>The same generator was used once to compare 6,000 programs with Lua 5.4.8 itself, line by line. They agreed, except where Lua's own limits on calls
    /// inside each other are lower, and in what is described in docs/SCRIPTING.md.</summary>
    [Fact]
    public void RandomProgramsRunAndEnd()
    {
        int failed = 0; long lines = 0;
        for (int seed = 0; seed < 1000 * Rounds; seed++)
        {
            var bench = new ScriptBench(); var task = bench.Run(ScriptPrograms.Make(seed)); Assert.True(task.Status == ScriptStatus.Finished || task.Problem!.Kind == ScriptErrorKind.Memory, $"seed {seed}: {task.Problem}");
            if (task.Status == ScriptStatus.Failed) failed++; lines += bench.Printed.ToString().Count(c => c == '\n');
        }
        Assert.InRange(failed, 0, 20 * Rounds); Assert.InRange(lines, 8_000 * Rounds, 100_000 * Rounds); // that the programs do something
    }

    [Fact]
    public void RandomProgramsDoTheSameWhenTheyAreSavedAndLoaded()
    {
        for (int seed = 0; seed < 150 * Rounds; seed++)
        {
            string text = ScriptPrograms.Make(seed); var whole = new ScriptBench(); whole.Run(text); var printed = new StringBuilder(); var pieces = new ScriptMachine(seed: 1) { Printed = l => printed.Append(l).Append('\n') }; var task = pieces.NewTask("test"); task.Start(pieces.Load("test.lua", text));
            var random = new Random(seed); while (task.Run(random.Next(1, 3000), true) == ScriptStatus.Ready)
            {
                pieces = ScriptMachine.Restore(pieces.Save(), _ => text).Machine; pieces.Printed = l => printed.Append(l).Append('\n'); task = pieces.Tasks[0];
            }
            Assert.Equal(whole.Printed.ToString(), printed.ToString()); Assert.Equal(whole.Machine.Save(), pieces.Save());
        }
    }

    /// <summary>The machine has a short way for what is done most. It has to come to exactly what the general way comes to, down to the count.</summary>
    [Fact]
    public void TheShortWayChangesNothing()
    {
        foreach (string text in Texts.Concat(Enumerable.Range(0, 150 * Rounds).Select(i => ScriptPrograms.Make(5000 + i))))
        {
            var quick = new ScriptBench(limits: Limits); var slow = new ScriptBench(limits: Limits); slow.Machine.NoShortWays = true; var one = quick.Run(text, 300_000); var other = slow.Run(text, 300_000);
            Assert.Equal(other.Status, one.Status); Assert.Equal(other.Problem?.ToString(), one.Problem?.ToString()); Assert.Equal(other.Used, one.Used); Assert.Equal(slow.Printed.ToString(), quick.Printed.ToString());
            Assert.Equal(slow.Machine.MemoryCounted, quick.Machine.MemoryCounted); Assert.Equal(slow.Machine.Save(), quick.Machine.Save());
        }
    }

    [Fact]
    public void DamagedSourceTextsEndInAMessageOrRun()
    {
        var random = new Random(11 + Rounds); var texts = Texts; int ran = 0; string[] words = [.. texts.SelectMany(t => t.Split(' ', '\n')).Distinct()];
        for (int i = 0; i < 5000 * Rounds; i++)
        {
            var text = new StringBuilder(texts[random.Next(texts.Length)]); if (text.Length > 6000) { int from = random.Next(text.Length - 6000); text = new(text.ToString(from, 6000)); }
            for (int n = random.Next(1, 4); n > 0 && text.Length > 20; n--)
            {
                int at = random.Next(text.Length - 12), length = random.Next(1, 12);
                switch (random.Next(6))
                {
                    case 0: text.Remove(at, length); break;
                    case 1: text.Insert(at, " " + words[random.Next(words.Length)] + " "); break;
                    case 2: text[at] = (char)random.Next(1, 128); break;
                    case 3: text[at] = (char)random.Next(0x10000); break;
                    case 4: text.Insert(at, text.ToString(random.Next(text.Length - length), length)); break;
                    default: text.Length = at + 1; break;
                }
            }
            var machine = new ScriptMachine(limits: Limits); ScriptValue main;
            try { main = machine.Load("damaged.lua", text.ToString()); }
            catch (ScriptException e) { Assert.Equal(ScriptErrorKind.Syntax, e.Problem.Kind); Assert.InRange(e.Problem.Line, 1, 10_000); Assert.InRange(e.Problem.Message.Length, 5, 400); continue; }
            ran++; var task = machine.NewTask("t"); task.Start(main); Use(machine, task);
        }
        Assert.InRange(ran, 300 * Rounds, 4500 * Rounds);
    }

    /// <summary>Compiled programs are never read from anywhere, so nobody can hand us a damaged one. This stands in for a mistake in the compiler, or a
    /// fault in memory: instructions that make no sense must not do more than stop the script.</summary>
    [Fact]
    public void DamagedInstructionsStopTheScriptAndNothingElse()
    {
        var random = new Random(12 + Rounds); var texts = Texts; int damaged = 0, most = Enum.GetValues<Op>().Length;
        for (int i = 0; i < 3000 * Rounds; i++)
        {
            var machine = new ScriptMachine(limits: Limits); var main = machine.Load("damaged.lua", texts[random.Next(texts.Length)]); var all = ((Closure)main.Tag!).Code.Chunk.All;
            for (int n = random.Next(1, 5); n > 0; n--)
            {
                var code = all[random.Next(all.Count)].Code; int at = random.Next(code.Length); var old = code[at];
                code[at] = random.Next(6) switch
                {
                    0 => new((Op)random.Next(most), old.A, old.B, old.C), 1 => new(old.Op, random.Next(256), old.B, old.C), 2 => new(old.Op, old.A, random.Next(random.Next(2) == 0 ? 65536 : 20), old.C),
                    3 => new(old.Op, old.A, old.B, random.Next(random.Next(2) == 0 ? int.MaxValue : 50) - 2), 4 => code[random.Next(code.Length)], _ => new((Op)random.Next(most), random.Next(20), random.Next(20), random.Next(20))
                };
            }
            var task = machine.NewTask("t"); task.Start(main); Use(machine, task, true); if (task.Problem?.Kind == ScriptErrorKind.Internal) damaged++;
            // Even such a machine can be saved, and the save is good or is refused.
            try { ScriptMachine.Restore(machine.Save(), _ => null, limits: Limits); } catch (ScriptSaveException) { }
        }
        Assert.InRange(damaged, 100 * Rounds, 2900 * Rounds);
    }

    [Fact]
    public void DamagedSavesAreRefusedOrRun()
    {
        var random = new Random(13 + Rounds); var texts = Texts; int refused = 0, exact = 0, partly = 0;
        for (int i = 0; i < 200 * Rounds; i++)
        {
            string text = texts[random.Next(texts.Length)]; var good = new ScriptMachine(limits: Limits, seed: 1); var task = good.NewTask("t"); task.Start(good.Load("save.lua", text)); task.Run(random.Next(1, 6000), true); byte[] save = good.Save(); if (save.Length > 60_000) continue;
            for (int k = 0; k < 40; k++)
            {
                byte[] bytes = [.. save];
                for (int n = random.Next(1, 4); n > 0; n--)
                {
                    int at = 12 + (int)((bytes.Length - 13) * (random.Next(2) == 0 ? random.NextDouble() : random.NextDouble() * random.NextDouble() * 0.2));
                    switch (random.Next(5))
                    {
                        case 0: bytes[at] = (byte)random.Next(256); break;
                        case 1: bytes[at] ^= (byte)(1 << random.Next(8)); break;
                        case 2: bytes[at] = (byte)(bytes[at] + random.Next(-2, 3)); break;
                        case 3: { int length = Math.Min(random.Next(1, 9), bytes.Length - at); bytes = [.. bytes.AsSpan(0, at), .. bytes.AsSpan(at + length)]; if (bytes.Length < 20) bytes = [.. save]; break; }
                        default: { int from = random.Next(12, bytes.Length - 8); bytes = [.. bytes.AsSpan(0, at), .. bytes.AsSpan(from, random.Next(1, 8)), .. bytes.AsSpan(at)]; break; }
                    }
                }
                BitConverter.TryWriteBytes(bytes.AsSpan(4), ScriptMachine.Checksum(bytes.AsSpan(12)));
                long before = GC.GetAllocatedBytesForCurrentThread();
                try
                {
                    var loaded = ScriptMachine.Restore(bytes, _ => text, limits: Limits); if (loaded.IsExact) exact++; else partly++;
                    foreach (var t in loaded.Machine.Tasks.ToArray()) { Use(loaded.Machine, t, true, 3000); if (t.Status == ScriptStatus.Waiting) t.Answer(1); }
                    loaded.Machine.Save(); var after = loaded.Machine.NewTask("after"); after.Start(loaded.Machine.Load("after.lua", "local n = 0 for k, v in pairs(storage or {}) do n = n + 1 end return n")); Use(loaded.Machine, after, true);
                }
                catch (ScriptSaveException) { refused++; }
                Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 60_000_000);
            }
        }
        Assert.InRange(refused, 1000 * Rounds, 7900 * Rounds); Assert.InRange(exact, 100 * Rounds, 7000 * Rounds); Assert.InRange(partly, 20 * Rounds, 4000 * Rounds);
    }
}
