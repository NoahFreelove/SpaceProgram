using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Engine.Core;
using Engine.Sim;
using Engine.Platform;
using Silk.NET.Input;

namespace Demo.Phase13d;

// Opt-in diagnostics live outside Engine.Sim; timings never select physics work.
internal static class EventPerformanceCapture
{
    internal static void Reload(string output, bool prepare)
    {
        var runs = new List<object>();
        for (int run = 0; run < 3; run++)
        {
            var app = new ScenarioApp(new WindowLoop(new WindowLoopOptions()));
            var world = app.World;
            object? startupPersistence = prepare ? Measure(app.PreparePersistence) : null;
            while (world.Clock.TickCount < 3500) world.Advance(1);
            string saved = "", rewritten = "";
            ScenarioWorld? restored = null;
            var save = Measure(() => saved = world.Save());
            var load = Measure(() => restored = ScenarioWorld.Load(saved));
            var verify = Measure(() => rewritten = restored!.Save());
            if (saved != rewritten) throw new InvalidOperationException("Reload changed saved state.");
            while (world.Clock.TickCount < 19000) { world.Advance(1); restored!.Advance(1); }
            if (world.Save() != restored!.Save()) throw new InvalidOperationException("Reload changed continuation.");
            runs.Add(new { run, startupPersistence, save, load, verify,
                saveSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(saved))),
                finalSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(world.Save()))) });
        }
        File.WriteAllText(output, JsonSerializer.Serialize(new {
            capturedAtUtc = DateTimeOffset.UtcNow, runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription, processors = Environment.ProcessorCount,
            seed = "0x13D", reloadTick = 3500, finalTick = 19000, prepare, runs,
            note = "Three sequential worlds, reload at tick 3500 with active window. Preparation uses only the initial world; its cost is reported separately and excludes world construction. Save/load/verification are timed separately; no disk or rendering work measured." },
            new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    internal static void Validation(string output)
    {
        var results = new List<object>();
        for (int run = 0; run < 3; run++)
        {
            var app = new ScenarioApp(new WindowLoop(new WindowLoopOptions()));
            app.EnqueueCommand(Key.Space); app.FixedTick();
            var original = app.World;
            string saved = original.Save();
            object measured = Measure(() => { app.EnqueueCommand(Key.B); app.FixedTick(); });
            if (app.Error is null || !ReferenceEquals(original, app.World) || saved != app.World.Save())
                throw new InvalidOperationException("Invalid authoring file changed the live world or was accepted.");
            results.Add(new { run, measured, worldPreserved = true, diagnostic = app.Error });
        }
        File.WriteAllText(output, JsonSerializer.Serialize(new { scenario = "Rejected authoring reload with live world preserved", results }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }
    internal static void Transactions(string output)
    {
        var results = new List<object>();
        for (int run = 0; run < 3; run++)
        {
            var world = new ScenarioWorld(AppContext.BaseDirectory);
            for (int i = 0; i < 15; i++)
                world.Vessels.Register(new Vessel($"Probe-{i}", world.System.Root,
                    new(7e9, .6, .1, 0, 0, .3 + i * .2, 0, 1e20), 1000, 3000));
            var transaction = world.Bodies.BeginTransaction();
            for (int i = 0; i < 32; i++)
            {
                double radius = 2e9 + i * 3e8;
                // Wide SOIs keep this a bounded re-prediction benchmark;
                // tiny SOIs force the predictor's one-second scan floor.
                transaction.AddBody(new BodySpec($"Rock-{i}", world.System.Root, 1e16, 1e6,
                    new(new Vec3d(radius, 0, 0), new Vec3d(0, 0, -Math.Sqrt(1e20 / radius)))));
            }
            object measured = Measure(() => world.Bodies.Commit(transaction));
            string save = world.Save();
            results.Add(new { run, measured, bodies = world.System.Bodies.Count, vessels = world.Vessels.Vessels.Count,
                pendingEvents = world.Vessels.Scheduler.PendingCount, saveSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(save))) });
        }
        File.WriteAllText(output, JsonSerializer.Serialize(new { scenario = "Atomic addition of 32 bodies with 16 vessels", results }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }
    internal static void Run(string output, bool components)
    {
        var runs = new List<object>();
        for (int run = 0; run < 3; run++)
        {
            var world = new ScenarioWorld(AppContext.BaseDirectory);
            if (components)
            {
                while (world.Clock.TickCount < 2999) world.Advance(1);
                string saved = "";
                ScenarioWorld? copy = null;
                var save = Measure(() => saved = world.Save());
                var load = Measure(() => copy = ScenarioWorld.Load(saved));
                var start = Measure(() => world.Advance(1));
                if (saved != copy!.Save()) throw new InvalidOperationException("Preflight snapshot differs.");
                runs.Add(new { run, save, load, startAfterWarmingSaveLoad = start });
                continue;
            }
            var ticks = new List<double>(19000);
            var boundaries = new List<object>();
            var slowTicks = new List<object>();
            long slowestTick = 0; double maximum = 0;
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            var pause = GC.GetTotalPauseDuration();
            var previous = world.Events.States.ToArray();
            while (world.Clock.TickCount < 19000)
            {
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long begin = Stopwatch.GetTimestamp();
                world.Advance(1);
                double ms = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                long used = GC.GetAllocatedBytesForCurrentThread() - bytes;
                ticks.Add(ms);
                if (ms > maximum) { maximum = ms; slowestTick = world.Clock.TickCount; }
                if (ms > 1 && slowTicks.Count < 128) slowTicks.Add(new { tick = world.Clock.TickCount, ms, allocatedBytes = used });
                for (int i = 0; i < previous.Length; i++)
                    if (previous[i] != world.Events.States[i])
                    {
                        boundaries.Add(new { tick = world.Clock.TickCount, state = world.Events.States[i], ms, allocatedBytes = used });
                        previous[i] = world.Events.States[i];
                    }
            }
            long totalBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            double pauseMs = (GC.GetTotalPauseDuration() - pause).TotalMilliseconds;
            string final = world.Save();
            string sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(final)));
            ticks.Sort();
            runs.Add(new { run, boundaries, slowTicks, slowestTick, p50Ms = ticks[ticks.Count / 2], p95Ms = ticks[(int)(ticks.Count * .95)],
                p99Ms = ticks[(int)(ticks.Count * .99)], maximumMs = ticks[^1], ticksOver50Ms = ticks.Count(t => t > 50),
                allocatedBytes = totalBytes, gcPauseMs = pauseMs, finalTick = world.Clock.TickCount, saveSha256 = sha });
        }
        File.WriteAllText(output, JsonSerializer.Serialize(new {
            capturedAtUtc = DateTimeOffset.UtcNow, scenario = "Phase13d authored encounters", mode = components ? "preflight-components" : "event-boundaries",
            runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
            processors = Environment.ProcessorCount, fixedDt = .02, requestedWarp = 1, seed = "0x13D",
            note = "Three sequential worlds in one process; first run includes cold JIT. Components mode intentionally warms save/load before the event; compare separate fresh processes. No render timing.", runs
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        Console.WriteLine($"Event profile written: {output}");
    }
    private static object Measure(Action action)
    {
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        action();
        return new { ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds, allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - bytes };
    }
}
