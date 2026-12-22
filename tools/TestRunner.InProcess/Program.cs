using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit.Abstractions;
using Xunit.Sdk;

// Uses xUnit's own discovery/execution, including theories, fixtures, async
// tests and skips. Only VSTest's out-of-process transport is omitted.
internal static class Program
{
    private static async Task<int> Main()
    {
        int total = 0, failed = 0, skipped = 0, errors = 0;
        foreach (string name in new[] { "Engine.Core.Tests", "Engine.Rendering.Tests", "Engine.Sim.Tests", "Engine.Platform.Tests" })
        {
            var sink = new Results();
            using var framework = new XunitTestFramework(sink);
            using var executor = framework.GetExecutor(Assembly.Load(name).GetName());
            var options = new Options();
            executor.RunAll(sink, options, options);
            var result = await sink.Completion.Task.WaitAsync(TimeSpan.FromMinutes(5));
            if (result.TestsRun == 0) throw new InvalidOperationException($"No tests executed in {name}.");
            Console.WriteLine($"{name}: {result.TestsRun - result.TestsFailed - result.TestsSkipped} passed, {result.TestsFailed} failed, {result.TestsSkipped} skipped; {sink.Errors} infrastructure errors");
            total += result.TestsRun; failed += result.TestsFailed; skipped += result.TestsSkipped; errors += sink.Errors;
        }
        Console.WriteLine($"TOTAL: {total - failed - skipped} passed, {failed} failed, {skipped} skipped; {errors} infrastructure errors");
        return total > 0 && failed == 0 && errors == 0 ? 0 : 1;
    }

    private sealed class Options : ITestFrameworkDiscoveryOptions, ITestFrameworkExecutionOptions
    {
        private readonly Dictionary<string, object?> _values = [];
        public T GetValue<T>(string name) => _values.TryGetValue(name, out object? value) ? (T)value! : default!;
        public void SetValue<T>(string name, T value) => _values[name] = value;
    }

    private sealed class Results : Xunit.LongLivedMarshalByRefObject, IMessageSink
    {
        internal readonly TaskCompletionSource<ITestAssemblyFinished> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Errors;
        public bool OnMessage(IMessageSinkMessage message)
        {
            if (message is ITestFailed failure)
                Console.Error.WriteLine($"FAIL {failure.Test.DisplayName}\n{string.Join('\n', failure.Messages)}\n{string.Join('\n', failure.StackTraces)}");
            if (message is IErrorMessage error)
            {
                Interlocked.Increment(ref Errors);
                Console.Error.WriteLine($"ERROR {string.Join('\n', error.Messages)}\n{string.Join('\n', error.StackTraces)}");
            }
            if (message is ITestAssemblyFinished finished) Completion.TrySetResult(finished);
            return true;
        }
    }
}
