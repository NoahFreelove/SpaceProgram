using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Generic;
using Engine.Sim;

namespace Demo.Phase13d;

internal static class ScenarioCapture
{
    internal static void Run(string[] args)
    {
        var world = new ScenarioWorld(AppContext.BaseDirectory);
        var coldTicks = new List<double>();
        while (world.Clock.CurrentSeconds < 70)
        {
            long start = Stopwatch.GetTimestamp();
            world.Advance(1);
            coldTicks.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        double separation = (world.System["Intruder"].AbsolutePosition(70) - world.System["Terra"].AbsolutePosition(70)).Length;
        if (separation > 6e6) throw new InvalidOperationException("Authored intruder missed the intended encounter.");
        string saved = world.Save(); var restored = ScenarioWorld.Load(saved);
        if (saved != restored.Save()) throw new InvalidOperationException("Mid-window round trip differs.");
        long before = GC.GetAllocatedBytesForCurrentThread(); var times = new double[512];
        for (int i = 0; i < times.Length; i++)
        { long start = Stopwatch.GetTimestamp(); world.Advance(1); times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds; restored.Advance(1); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        if (world.Save() != restored.Save()) throw new InvalidOperationException("Event continuation differs after reload.");
        while (world.Clock.TickCount < 19000) world.Advance(Math.Min(100, 19000 - world.Clock.TickCount));
        if (world.Events.States.Any(s => s.Phase != ScenarioEventPhase.Resolved)) throw new InvalidOperationException(string.Join("\n", world.Events.States));
        string after = world.Save(); if (ScenarioWorld.Load(after).Save() != after) throw new InvalidOperationException("Aftermath round trip differs.");
        var warpChecks = new List<object>();
        foreach (long requested in new long[] { 1, 100, 1000000 })
        {
            var repeat = new ScenarioWorld(AppContext.BaseDirectory);
            while (repeat.Clock.TickCount < 19000) repeat.Advance(Math.Min(requested, 19000 - repeat.Clock.TickCount));
            if (repeat.Save() != after) throw new InvalidOperationException($"Requested warp {requested} changed the outcome.");
            warpChecks.Add(new { requestedWarp = requested, finalTick = repeat.Clock.TickCount, saveSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(repeat.Save()))) });
        }
        var intercepted = new ScenarioWorld(AppContext.BaseDirectory);
        while (intercepted.Clock.TickCount < 600) intercepted.Advance(1);
        if (!intercepted.Intercept()) throw new InvalidOperationException("Demo interception setup failed.");
        double closest = double.MaxValue;
        for (int tick = 0; tick < 300; tick++)
        {
            intercepted.Advance(1);
            closest = Math.Min(closest, (intercepted.Ranger.AbsolutePosition(intercepted.Clock.CurrentSeconds) - intercepted.Vessels.Vessels.First(v => v.Name == "Bolide").AbsolutePosition(intercepted.Clock.CurrentSeconds)).Length);
        }
        if (closest > 100) throw new InvalidOperationException($"Interception missed: {closest} m.");
        Array.Sort(times);
        var report = new
        {
            scenario = "Phase13d authored asteroid and intruder",
            runtime = Environment.Version.ToString(),
            saveVersion = 10,
            world.Clock.TickCount,
            events = world.Events.States,
            p95TickMs = times[486],
            maximumTickMs = times[^1],
            allocatedBytesBothContinuations = bytes,
            finalBodies = world.System.Bodies.Select(b => b.Name).ToArray(),
            craters = world.System["Terra"].Craters.Count,
            roundTripAndContinuationExact = true,
            warpChecks,
            closestInterceptionMeters = closest,
            intruderSeparationAt70Seconds = separation,
            coldMaximumTickMs = coldTicks.Max(),
            coldTicksOver50Ms = coldTicks.Count(t => t > 50),
            note = "512 warm single ticks during the intruder window; allocations include two worlds. Not graphical frame timings."
        };
        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        if (args.Length > 1) File.WriteAllText(args[1], json + "\n"); Console.WriteLine(json);
    }
}
