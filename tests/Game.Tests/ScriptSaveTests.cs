using System;
using System.Collections.Generic;
using System.Text;
using Game.Scripting;
using Xunit;

namespace Game.Tests;

/// <summary>That saving and loading in the middle of anything changes nothing, and that a made-up save can do no harm.</summary>
public class ScriptSaveTests
{
    /// <summary>Runs a program in short pieces, each time in a new machine made from a save of the last. The pieces have different lengths, so over
    /// the programs in Scripts every kind of instruction and every part of the library is interrupted.</summary>
    [Theory, MemberData(nameof(ScriptLanguageTests.Files), MemberType = typeof(ScriptLanguageTests))]
    public void AProgramThatIsSavedAndLoadedAllTheTimeDoesTheSame(string name)
    {
        string text = ScriptBench.File(name + ".lua"); var output = new StringBuilder(); var plain = new ScriptBench(); var whole = plain.Machine.NewTask("main"); whole.Start(plain.Machine.Load("main.lua", text)); whole.Run(10_000_000); Assert.Null(whole.Problem);
        var machine = new ScriptMachine(seed: 1) { Printed = line => output.Append(line).Append('\n') }; var task = machine.NewTask("main"); task.Start(machine.Load("main.lua", text));
        long used = 0; int saves = 0; byte[] last = [];
        // The longer programs have loops that do the same thing thousands of times; their pieces grow.
        for (int piece = 1; task.Run(piece, true) == ScriptStatus.Ready; piece = saves < 6000 ? saves % 7 + 1 : saves % 997)
        {
            used += task.Used; last = machine.Save(); saves++; var loaded = ScriptMachine.Restore(last, n => n == "main.lua" ? text : null); Assert.True(loaded.IsExact, loaded.Reason);
            machine = loaded.Machine; machine.Printed = line => output.Append(line).Append('\n'); task = Assert.Single(machine.Tasks); Assert.Equal(last, machine.Save());
        }
        used += task.Used; Assert.Null(task.Problem); Assert.Equal(plain.Printed.ToString(), output.ToString());
        Assert.Equal(whole.Used, used); Assert.Equal(plain.Machine.MemoryCounted, machine.MemoryCounted); Assert.Equal(plain.Machine.Save(), machine.Save());
    }
}
