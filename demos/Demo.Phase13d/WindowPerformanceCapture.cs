using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Engine.Platform;
using Silk.NET.Input;
using Silk.NET.OpenGL;

namespace Demo.Phase13d;

internal sealed class WindowPerformanceCapture(WindowLoop loop, double seconds, bool preparePersistence = true) : IEngineApp
{
    private readonly ScenarioApp _app = new(loop, preparePersistence: preparePersistence);
    private readonly Samples _frames = new(), _simulation = new(), _render = new(), _gpu = new();
    private readonly Samples _reloadTimes = new();
    private readonly uint[] _queries = new uint[8];
    private readonly bool[] _pending = new bool[8];
    private readonly List<object> _hitches = [];
    private GL _gl = null!;
    private long _start, _lastFrame, _bytes, _end, _endBytes, _totalTicks;
    private TimeSpan _gcStart, _gcEnd;
    private int _warmFrames = 60, _frame, _repeats, _reloads, _missed;
    private bool _reloaded;
    private string? _renderer, _driver;
    private double _setupMs;
    private double _lastRenderMs, _lastRenderCallbackMs, _simulationSinceFrameMs, _frameUpdateSinceFrameMs, _reloadSinceFrameMs;
    private double? _firstReloadMs;
    private TimeSpan _lastFrameGcPause;
    private long _lastFrameAllocatedBytes;
    private readonly int[] _lastFrameGcCounts = new int[3];
    private long _lastRenderTick, _hitchCount;
    private int _outputWidth, _outputHeight;
    private readonly int[] _gcCounts = new int[3];
    private int[] _collections = [];
    private long _minApplied = long.MaxValue, _maxApplied;
    internal static void Run(string[] args)
    {
        if (args.Length != 4) throw new ArgumentException("--benchmark-window seconds runs output.json");
        double duration = double.Parse(args[1], CultureInfo.InvariantCulture);
        int runs = int.Parse(args[2], CultureInfo.InvariantCulture);
        if (!double.IsFinite(duration) || duration <= 0 || duration > 3600 || runs < 1 || runs > 100)
            throw new ArgumentOutOfRangeException(nameof(args));
        var results = new List<object>();
        for (int i = 0; i < runs; i++)
        {
            var loop = new WindowLoop(new("Phase13d performance capture", 1920, 1080, false));
            var capture = new WindowPerformanceCapture(loop, duration, args[0] != "--benchmark-window-cold");
            loop.Run(capture);
            results.Add(capture.Result());
        }
        File.WriteAllText(args[3], JsonSerializer.Serialize(new {
            capturedAtUtc = DateTimeOffset.UtcNow, scenario = "Repeated authored encounters, mid-window reload and aftermath",
            seconds = duration, runs, requestedWarp = 100, resolution = "1920x1080", sceneResolution = "1280x720", samples = 1,
            os = RuntimeInformation.OSDescription, runtime = RuntimeInformation.FrameworkDescription,
            processors = Environment.ProcessorCount, seed = "0x13D", warmupRenderFrames = 60,
            persistencePreparedAtStartup = args[0] != "--benchmark-window-cold",
            note = "No encounter advanced during startup. Persistence preparation, when enabled, is included in initializationMs and reported separately. Reset after 600 simulation seconds, reload once per encounter. No physics settings depend on timings.", results
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        Console.WriteLine($"Authored window capture written: {args[3]}");
    }
    public double FixedDeltaTime => .02;
    public void Initialize(IPlatformContext context)
    {
        long start = Stopwatch.GetTimestamp();
        var window = context.Window!;
        var physical = window.FramebufferSize; var logical = window.Size;
        window.Size = new((int)Math.Round(logical.X * 1920.0 / physical.X), (int)Math.Round(logical.Y * 1080.0 / physical.Y));
        window.FramebufferResize += size => { _outputWidth = size.X; _outputHeight = size.Y; };
        _app.UseScriptedInput();
        _app.Initialize(context);
        _outputWidth = window.FramebufferSize.X; _outputHeight = window.FramebufferSize.Y;
        _app.EnqueueCommand(Key.Period); _app.EnqueueCommand(Key.Period);
        _gl = context.Gl!;
        _renderer = _gl.GetStringS(StringName.Renderer); _driver = _gl.GetStringS(StringName.Version);
        for (int i = 0; i < _queries.Length; i++) _queries[i] = _gl.GenQuery();
        _setupMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
    public void FixedTick()
    {
        if (_warmFrames > 0) return;
        long start = Stopwatch.GetTimestamp();
        if (_app.World.Clock.CurrentSeconds >= 600)
        {
            _app.EnqueueCommand(Key.R); _app.EnqueueCommand(Key.Period); _app.EnqueueCommand(Key.Period);
            _reloaded = false; _repeats++;
        }
        else if (!_reloaded && _app.World.Clock.CurrentSeconds >= 70)
        {
            long reloadStart = Stopwatch.GetTimestamp();
            _app.ReloadSavedWorld();
            double reloadMs = Stopwatch.GetElapsedTime(reloadStart).TotalMilliseconds;
            _reloadTimes.Add(reloadMs); _firstReloadMs ??= reloadMs;
            _reloadSinceFrameMs += reloadMs;
            _reloaded = true; _reloads++;
        }
        long before = _app.World.Clock.TickCount;
        _app.FixedTick();
        if (_app.IsPaused || _app.Error is not null) throw new InvalidOperationException(_app.Error ?? "Unexpected pause.");
        long advanced = _app.World.Clock.TickCount - before;
        // R resets the clock before the update; count that update's new ticks.
        if (advanced < 0) advanced = _app.World.Clock.TickCount;
        _totalTicks += advanced; _minApplied = Math.Min(_minApplied, advanced); _maxApplied = Math.Max(_maxApplied, advanced);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _simulation.Add(ms); _simulationSinceFrameMs += ms;
    }
    public void FrameUpdate(double delta)
    {
        long start = Stopwatch.GetTimestamp();
        _app.FrameUpdate(delta);
        if (_warmFrames == 0) _frameUpdateSinceFrameMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (_warmFrames == 0 && Stopwatch.GetElapsedTime(_start).TotalSeconds >= seconds) loop.RequestExit();
    }
    public void Render(double alpha)
    {
        if (_warmFrames > 0)
        {
            _app.Render(alpha);
            if (--_warmFrames == 0)
            {
                _start = _lastFrame = Stopwatch.GetTimestamp(); _bytes = GC.GetTotalAllocatedBytes(true); _gcStart = GC.GetTotalPauseDuration();
                _lastFrameAllocatedBytes = GC.GetTotalAllocatedBytes(false); _lastFrameGcPause = _gcStart;
                for (int i = 0; i < 3; i++) _lastFrameGcCounts[i] = _gcCounts[i] = GC.CollectionCount(i);
            }
            return;
        }
        long now = Stopwatch.GetTimestamp();
        double frameMs = Stopwatch.GetElapsedTime(_lastFrame, now).TotalMilliseconds;
        _frames.Add(frameMs); _lastFrame = now;
        TimeSpan gcPause = GC.GetTotalPauseDuration();
        long allocatedBytes = GC.GetTotalAllocatedBytes(false);
        if (frameMs > 50)
        {
            _hitchCount++;
            if (_hitches.Count < 128) _hitches.Add(new { frame = _frame, frameMs,
                precedingRenderCpuMs = _lastRenderMs, simulationCallsSinceLastRenderMs = _simulationSinceFrameMs,
                precedingRenderCallbackMs = _lastRenderCallbackMs, frameUpdateCpuMs = _frameUpdateSinceFrameMs,
                // Reload is INCLUDED in simulation-call time; GC pauses can
                // overlap any callback. Neither is an extra additive bucket.
                reloadMs = _reloadSinceFrameMs, gcPauseMs = (gcPause - _lastFrameGcPause).TotalMilliseconds,
                gcCollections = Enumerable.Range(0, 3).Select(i => GC.CollectionCount(i) - _lastFrameGcCounts[i]).ToArray(),
                approximateAllocatedBytes = allocatedBytes - _lastFrameAllocatedBytes,
                unattributedFrameMs = Math.Max(0, frameMs - _lastRenderCallbackMs - _simulationSinceFrameMs - _frameUpdateSinceFrameMs),
                previousTick = _lastRenderTick, currentTick = _app.World.Clock.TickCount, repeatedWorlds = _repeats, midWindowReloads = _reloads });
        }
        _lastFrameGcPause = gcPause; _lastFrameAllocatedBytes = allocatedBytes;
        for (int i = 0; i < 3; i++) _lastFrameGcCounts[i] = GC.CollectionCount(i);
        _simulationSinceFrameMs = _frameUpdateSinceFrameMs = _reloadSinceFrameMs = 0;
        _lastRenderTick = _app.World.Clock.TickCount;
        int slot = _frame++ % 8;
        if (_pending[slot])
        {
            _gl.GetQueryObject(_queries[slot], QueryObjectParameterName.ResultAvailable, out int ready);
            if (ready != 0) { _gl.GetQueryObject(_queries[slot], QueryObjectParameterName.Result, out ulong ns); _gpu.Add(ns / 1e6); _pending[slot] = false; }
        }
        bool measure = !_pending[slot];
        if (measure) _gl.BeginQuery(QueryTarget.TimeElapsed, _queries[slot]); else _missed++;
        long start = Stopwatch.GetTimestamp(); _app.Render(alpha);
        _lastRenderMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds; _render.Add(_lastRenderMs);
        if (measure) { _gl.EndQuery(QueryTarget.TimeElapsed); _pending[slot] = true; }
        if (_frame % 120 == 1 && _gl.GetError() is var error && error != GLEnum.NoError) throw new InvalidOperationException($"GL {error}");
        _lastRenderCallbackMs = Stopwatch.GetElapsedTime(now).TotalMilliseconds;
    }
    public void Shutdown()
    {
        _end = Stopwatch.GetTimestamp(); _endBytes = GC.GetTotalAllocatedBytes(true); _gcEnd = GC.GetTotalPauseDuration();
        _collections = Enumerable.Range(0, 3).Select(i => GC.CollectionCount(i) - _gcCounts[i]).ToArray();
        foreach (uint query in _queries) if (query != 0) _gl.DeleteQuery(query);
        _app.Shutdown();
    }
    private object Result() => new {
        renderer = _renderer, driver = _driver, initializationMs = _setupMs, elapsedSeconds = Stopwatch.GetElapsedTime(_start, _end).TotalSeconds,
        persistencePreparationMs = _app.PersistencePreparationMs, firstReloadMs = _firstReloadMs, reloadMs = _reloadTimes.Report(),
        framebufferWidth = _outputWidth, framebufferHeight = _outputHeight,
        sceneWidth = (int)(_outputWidth * (2.0 / 3)), sceneHeight = (int)(_outputHeight * (2.0 / 3)),
        frameMs = _frames.Report(), simulationCallMs = _simulation.Report(), renderCpuMs = _render.Report(), gpuMs = _gpu.Report(),
        allocatedBytes = _endBytes - _bytes, gcPauseMs = (_gcEnd - _gcStart).TotalMilliseconds, gcCollections = _collections,
        bytesPerSecond = (_endBytes - _bytes) / Stopwatch.GetElapsedTime(_start, _end).TotalSeconds,
        hitches = _hitches, omittedHitchDetails = _hitchCount - _hitches.Count,
        repeatedWorlds = _repeats, midWindowReloads = _reloads, effectiveWarpMin = _minApplied, effectiveWarpMax = _maxApplied,
        simSecondsPerWallSecond = _totalTicks * .02 / Stopwatch.GetElapsedTime(_start, _end).TotalSeconds, unavailableGpuSamples = _missed
    };
    private sealed class Samples
    {
        private readonly long[] _bins = new long[1536];
        private long _count, _over50;
        private double _max;
        internal void Add(double ms)
        {
            int bin = ms <= 1e-6 ? 0 : (int)Math.Ceiling(Math.Log(ms / 1e-6) / Math.Log(1.02));
            _bins[Math.Clamp(bin, 0, _bins.Length - 1)]++; _count++; if (ms > 50) _over50++; _max = Math.Max(_max, ms);
        }
        private double Percentile(double p)
        {
            long total = 0;
            for (int i = 0; i < _bins.Length; i++) { total += _bins[i]; if (total >= Math.Ceiling(_count * p)) return Math.Min(_max, 1e-6 * Math.Pow(1.02, i)); }
            return _max;
        }
        internal object Report() => new { count = _count, p50 = Percentile(.5), p95 = Percentile(.95), p99 = Percentile(.99), max = _max, over50Ms = _over50, percentileRelativeBinWidth = .02 };
    }
}
