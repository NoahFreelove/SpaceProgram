using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Game.Scripting;
using Xunit;

namespace Game.Tests;

/// <summary>What the tests of the script engine share: a machine that remembers what was printed.</summary>
internal sealed class ScriptBench
{
    internal readonly ScriptMachine Machine; internal readonly StringBuilder Printed = new();

    internal ScriptBench(ScriptHost? host = null, ScriptLimits? limits = null, long seed = 1, Func<string, string?>? modules = null) : this(new(host, limits, seed, modules)) { }
    internal ScriptBench(ScriptMachine machine) { Machine = machine; Machine.Printed = line => Printed.Append(line).Append('\n'); }

    /// <summary>Runs a text as the file <c>test.lua</c>, until it is finished or has failed.</summary>
    internal ScriptTask Run(string text, long budget = 50_000_000) { var task = Machine.NewTask("test"); task.Start(Machine.Load("test.lua", text)); task.Run(budget); return task; }

    /// <summary>What a text returns, as it would be printed. A test that expects no mistakes gets to see the one there was.</summary>
    internal static string Result(string text, ScriptHost? host = null, ScriptLimits? limits = null)
    {
        var bench = new ScriptBench(host, limits); var task = bench.Run(text); Assert.True(task.Status == ScriptStatus.Finished, $"{text}\n{task.Status} {task.Problem}");
        var parts = new List<string>(); foreach (var value in task.Results) parts.Add(value.AsText ?? value.ToString()); return string.Join(" ", parts);
    }

    internal static ScriptProblem Problem(string text, ScriptLimits? limits = null, long budget = 50_000_000)
    {
        var task = new ScriptBench(limits: limits).Run(text, budget); Assert.Equal(ScriptStatus.Failed, task.Status); return task.Problem!;
    }

    internal static string File(string name) => System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scripts", name));
}
