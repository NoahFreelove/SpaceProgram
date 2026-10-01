using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Engine.Core;
using Engine.Sim;

namespace Demo.Phase13c;

internal static class EncounterCapture
{
    internal static void Run(string[] args)
    {
        if (args[0] != "--verify") throw new ArgumentException("Use --verify [output.json], or no arguments for the window.");
        var whole = new Encounter();
        whole.Advance(17);
        string saved = whole.Save();
        var restored = Encounter.Load(saved);
        if (saved != restored.Save()) throw new InvalidOperationException("Save round trip differs.");
        var watch = Stopwatch.StartNew();
        var timings = new System.Collections.Generic.List<double>();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        while (!whole.Resolved && whole.Clock.TickCount < 200000)
        {
            long start = Stopwatch.GetTimestamp(); whole.Advance(100);
            timings.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        watch.Stop(); allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        while (restored.Clock.TickCount < whole.Clock.TickCount)
            restored.Advance(Math.Min(100, whole.Clock.TickCount - restored.Clock.TickCount));
        if (!whole.Resolved || whole.ImpactTick != restored.ImpactTick || whole.Save() != restored.Save())
            throw new InvalidOperationException("Collision continuation differs after reload.");
        if (whole.MaximumEnergyDrift >= 1e-8) throw new InvalidOperationException("Energy gate failed.");
        var hazardRun = Encounter.Load(whole.Save());
        for (int i = 0; i < 32; i++) hazardRun.Advance(1);
        var hazardTimes = new double[128];
        long hazardBytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < hazardTimes.Length; i++)
        {
            long start = Stopwatch.GetTimestamp(); hazardRun.Advance(1);
            hazardTimes[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        hazardBytes = GC.GetAllocatedBytesForCurrentThread() - hazardBytes;
        Array.Sort(hazardTimes);
        var debris = new Encounter(2048, ship: false);
        long debrisStart = Stopwatch.GetTimestamp(); debris.Advance(1);
        double debrisMilliseconds = Stopwatch.GetElapsedTime(debrisStart).TotalMilliseconds;
        string debrisSave = debris.Save();
        var debrisReload = Encounter.Load(debrisSave);
        if (debrisReload.Save() != debrisSave) throw new InvalidOperationException("2048-particle round trip differs.");
        debris.Advance(1); debrisReload.Advance(1);
        if (debris.Save() != debrisReload.Save()) throw new InvalidOperationException("2048-particle continuation differs.");
        long debrisBytes = GC.GetAllocatedBytesForCurrentThread();
        var debrisTimes = new double[64];
        for (int i = 0; i < debrisTimes.Length; i++)
        {
            long start = Stopwatch.GetTimestamp(); debris.Advance(1);
            debrisTimes[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        debrisBytes = GC.GetAllocatedBytesForCurrentThread() - debrisBytes;
        Array.Sort(debrisTimes);
        var massiveBodyRuns = new[] { 1L, 100L, 1000000L }.Select(CaptureMassiveBodies).ToArray();
        timings.Sort();
        var report = new { scenario = "Phase13c integrated collision", runtime = Environment.Version.ToString(),
            saveVersion = 10, whole.ImpactTick, whole.MaximumEnergyDrift, energyLimit = 1e-8,
            wallSeconds = watch.Elapsed.TotalSeconds, allocatedBytes = allocated,
            callP50Ms = timings[timings.Count / 2], callP95Ms = timings[(int)(timings.Count * .95)],
            callP99Ms = timings[(int)(timings.Count * .99)], callMaxMs = timings[^1],
            impactHazards = whole.LiveHazards, impactHazardWarmP95TickMs = hazardTimes[121],
            impactHazardAllocatedBytesPerTick = hazardBytes / 128,
            debris2048FirstTickMs = debrisMilliseconds, debris2048WarmP95TickMs = debrisTimes[60],
            debris2048WarmAllocatedBytesPerTick = debrisBytes / 64, massiveBodyRuns,
            roundTripAndContinuationExact = true,
            note = "Headless CPU measurements; encounter calls request 100 ticks, controller clamps. Impact-hazard sample: 128 single ticks after 32 warmup ticks, primarily distant rails debris, not a ship-collision stress test. First 2048-debris tick is cold. Not frame timings." };
        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        if (args.Length > 1) File.WriteAllText(args[1], json + "\n");
        Console.WriteLine(json);
    }

    private static object CaptureMassiveBodies(long requestedWarp)
    {
        var children = Enumerable.Range(0, 32).Select(i => new {
            name = $"Body{i}", mu = 1e8, radius = 100,
            orbit = new { a = 1e9 + i * 1e8, e = .01, i = .01 * (i % 3), raan = 0,
                argPe = 0, meanAnomalyAtEpoch = i * .2, epoch = 0 } }).ToArray();
        var system = StarSystem.LoadFromJson(JsonSerializer.Serialize(new { name = "Sun", mu = 1e20, radius = 1e7, children }));
        var clock = new SimClock(.02); var vessels = new SimulationModeController(clock);
        var bodies = new BodyStateController(system, clock, vessels, 0x13C);
        bodies.PromoteToNBody(system.Bodies.Where(b => b.Parent is not null).ToArray(), new());
        var times = new double[64]; long allocated = GC.GetAllocatedBytesForCurrentThread();
        long begin = Stopwatch.GetTimestamp();
        for (int i = 0; i < times.Length; i++)
        {
            long start = Stopwatch.GetTimestamp(); vessels.Advance(requestedWarp);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        double seconds = Stopwatch.GetElapsedTime(begin).TotalSeconds;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Array.Sort(times);
        return new { population = 32, requestedWarp, simulatedSeconds = clock.CurrentSeconds,
            wallSeconds = seconds, simSecondsPerWallSecond = clock.CurrentSeconds / seconds,
            p95CallMs = times[60], maximumCallMs = times[^1], allocatedBytes = allocated };
    }
}
