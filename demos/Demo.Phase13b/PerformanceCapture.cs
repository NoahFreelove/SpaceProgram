using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Demo.Common;
using Engine.Rendering;
using Engine.Platform;
using Silk.NET.OpenGL;

namespace Demo.Phase13b;

/// <summary>Opt-in measurement wrapper; wall time never enters simulation.</summary>
internal sealed class PerformanceCapture : IEngineApp
{
    private readonly Phase13bApp _app;
    private readonly WindowLoop _loop;
    private readonly string _scene;
    private readonly string? _snapshot;
    private int _outputWidth;
    private int _outputHeight;
    private readonly long _warp;
    private readonly double _seconds;
    private readonly TimingHistogram _cpu = new();
    private readonly TimingHistogram _selection = new();
    private readonly TimingHistogram _builds = new();
    private int _maxBuiltPatches;
    private int _maxSelectedPatches;
    private readonly TimingHistogram _renderCpu = new();
    private readonly TimingHistogram _gpu = new();
    private readonly TimingHistogram _frames = new();
    private GL? _gl;
    private readonly uint[] _queries = new uint[8];
    private readonly bool[] _pending = new bool[8];
    private int _querySlot;
    private int _frame;
    private long _start;
    private long _lastFrame;
    private long _allocated;
    private long _end;
    private long _allocatedEnd;
    private TimeSpan _gcPauseEnd;
    private readonly int[] _gcEnd = new int[3];
    private long _startTick;
    private TimeSpan _gcPause;
    private readonly int[] _gc = new int[3];
    private long _minWarp = long.MaxValue;
    private long _maxWarp;
    private int _maxParticles;
    private int _maxPhysics;
    private int _maxEvents;
    private long _chunks;
    private long _candidates;
    private long _particleSubsteps;
    private int _missedGpuSamples;
    private double _setupMs;
    private double _initializationMs;
    private string? _renderer;
    private string? _version;
    private readonly List<object> _hitches = [];
    private long _hitchCount, _lastRenderTick, _lastFrameAllocated;
    private long _lastFrameChunks, _lastFrameCandidates, _lastFrameSubsteps;
    private TimeSpan _lastFramePause;
    private readonly int[] _lastFrameCollections = new int[3];
    private double _lastRenderMs, _lastRenderCallbackMs, _simulationSinceFrameMs, _updateSinceFrameMs;
    private int _simulationCallsSinceFrame;

    private PerformanceCapture(string scene, long warp, double seconds, WindowLoop loop, string? snapshot)
    {
        _scene = scene; _warp = warp; _seconds = seconds; _loop = loop; _snapshot = snapshot;
        _app = new Phase13bApp(loop);
        _app.UseScriptedInput();
    }

    internal static void Run(string[] args)
    {
        if (args.Length == 2 && args[0] == "--profile-caches")
        {
            var app = new Phase13bApp(new WindowLoop(new WindowLoopOptions()));
            app.UseScriptedInput();
            using var headless = new HeadlessLoop(app);
            File.WriteAllText(args[1], JsonSerializer.Serialize(app.CaptureAmplitudeAudit(), new JsonSerializerOptions { WriteIndented = true }) + "\n");
            return;
        }
        string? snapshot = null;
        if (args[0] == "--snapshot")
        {
            if (args.Length != 3) throw new ArgumentException("--snapshot scene output.png");
            snapshot = Path.GetFullPath(args[2]);
            args = ["--benchmark-window", args[1], "3", "1", "1", Path.ChangeExtension(snapshot, ".json")];
        }
        if (args[0] == "--replay")
        {
            if (args.Length != 5) throw new ArgumentException("--replay scene calls warp output.json");
            var replayLoop = new WindowLoop(new WindowLoopOptions());
            var replay = new Phase13bApp(replayLoop);
            using var headless = new HeadlessLoop(replay);
            replay.CapturePrepare(args[1]);
            int calls = int.Parse(args[2], CultureInfo.InvariantCulture);
            long requested = long.Parse(args[3], CultureInfo.InvariantCulture);
            if (calls < 0 || requested < 1 || requested > 1000000) throw new ArgumentOutOfRangeException(nameof(args));
            if (args[1] == "disruption") replay.CaptureBurst();
            for (int i = 0; i < calls; i++) replay.CaptureAdvance(requested);
            File.WriteAllText(args[4], replay.CaptureSave());
            return;
        }
        if (args[0] is not ("--benchmark" or "--benchmark-window"))
            throw new ArgumentException("Use --benchmark or --benchmark-window [scene] [seconds] [runs] [warp] [output.json].");
        bool window = args[0] == "--benchmark-window";
        string scene = args.Length > 1 ? args[1] : "ring";
        if (!new[] { "orbit", "ring", "disruption", "meteor", "terrain", "aftermath", "reload" }.Contains(scene))
            throw new ArgumentException("Unknown capture scene.");
        double seconds = args.Length > 2 ? double.Parse(args[2], CultureInfo.InvariantCulture) : 60;
        int runs = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 3;
        long warp = args.Length > 4 ? long.Parse(args[4], CultureInfo.InvariantCulture) : 100;
        string output = args.Length > 5 ? args[5] : $"capture-{scene}.json";
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds > 3600 || runs < 1 || runs > 100 || warp < 1 || warp > 1000000)
            throw new ArgumentOutOfRangeException(nameof(args));
        var results = new List<object>();
        for (int run = 0; run < runs; run++)
        {
            var loop = new WindowLoop(new WindowLoopOptions("Phase 13b performance capture", 1920, 1080, false));
            var capture = new PerformanceCapture(scene, warp, seconds, loop, snapshot);
            if (window) loop.Run(capture);
            else
            {
                using var headless = new HeadlessLoop(capture);
                do { headless.RunTicks(1); } while (Stopwatch.GetElapsedTime(capture._start).TotalSeconds < seconds);
            }
            results.Add(capture.Result());
        }
        File.WriteAllText(output, JsonSerializer.Serialize(new
        {
            capturedAtUtc = DateTimeOffset.UtcNow, scriptedInput = true,
            scene, mode = window ? "window" : "headless", requestedWarp = warp, seconds, runs,
            os = RuntimeInformation.OSDescription, runtime = RuntimeInformation.FrameworkDescription,
            processor = ProcessorName(), availableMemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            processors = Environment.ProcessorCount, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            systemDefinition = "demos/Demo.Phase11/system.json", seed = "0x13B0000", resolution = window ? "1920x1080" : null, sceneResolution = window ? "1280x720" : null, samples = window ? 1 : 0,
            note = "Development machine; no minimum-spec claim. Headless samples measure Advance calls, not frame rate. Setup reported separately. Fixed seeded inputs; duration controls only capture termination.",
            results
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Capture written: {Path.GetFullPath(output)}");
    }

    private static string ProcessorName()
    {
        if (File.Exists("/proc/cpuinfo"))
            foreach (string line in File.ReadLines("/proc/cpuinfo"))
                if (line.StartsWith("model name", StringComparison.Ordinal)) return line[(line.IndexOf(':') + 1)..].Trim();
        return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unreported";
    }

    public double FixedDeltaTime => _app.FixedDeltaTime;
    public void Initialize(IPlatformContext context)
    {
        long initializeStart = Stopwatch.GetTimestamp();
        if (context.Window is { } window)
        {
            var physical = window.FramebufferSize;
            var logical = window.Size;
            window.Size = new Silk.NET.Maths.Vector2D<int>(
                Math.Max(1, (int)Math.Round(logical.X * 1920.0 / physical.X)),
                Math.Max(1, (int)Math.Round(logical.Y * 1080.0 / physical.Y)));
            window.FramebufferResize += size => { _outputWidth = size.X; _outputHeight = size.Y; };
        }
        _app.Initialize(context);
        _gl = context.Gl;
        if (_gl is { } gl)
        {
            _outputWidth = context.Window!.FramebufferSize.X;
            _outputHeight = context.Window.FramebufferSize.Y;
            _renderer = gl.GetStringS(StringName.Renderer);
            _version = gl.GetStringS(StringName.Version);
            for (int i = 0; i < _queries.Length; i++) _queries[i] = gl.GenQuery();
        }
        long setup = Stopwatch.GetTimestamp();
        // JIT warmup on the untouched rails world; scenario population and
        // collision setup are left intact for the measured interval.
        for (int i = 0; i < 100; i++) _app.CaptureAdvance(1);
        _app.CapturePrepare(_scene);
        _setupMs = Stopwatch.GetElapsedTime(setup).TotalMilliseconds;

        _maxParticles = _app.CaptureParticles;
        _maxPhysics = _app.CapturePhysicsParticles;
        _startTick = _app.CaptureTick;
        _allocated = GC.GetTotalAllocatedBytes(true);
        _gcPause = GC.GetTotalPauseDuration();
        for (int i = 0; i < 3; i++) _gc[i] = GC.CollectionCount(i);
        _initializationMs = Stopwatch.GetElapsedTime(initializeStart).TotalMilliseconds;
        _start = _lastFrame = Stopwatch.GetTimestamp();
        _lastRenderTick = _app.CaptureTick;
        _lastFramePause = _gcPause;
        _lastFrameAllocated = GC.GetTotalAllocatedBytes(false);
        for (int i = 0; i < 3; i++) _lastFrameCollections[i] = _gc[i];
    }

    public void FixedTick()
    {
        long before = Stopwatch.GetTimestamp();
        if (_scene == "disruption" && _cpu.Count == 0) _app.CaptureBurst();
        long applied = _app.CaptureAdvance(_warp);
        double elapsed = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
        _cpu.Add(elapsed);
        var work = _app.CaptureWork;
        _chunks += work.Chunks; _candidates += work.DebrisCandidates; _particleSubsteps += work.ParticleSubsteps;
        _minWarp = Math.Min(_minWarp, applied); _maxWarp = Math.Max(_maxWarp, applied);
        // Diagnostics outside the timed simulation interval.
        _maxParticles = Math.Max(_maxParticles, _app.CaptureParticles);
        _maxPhysics = Math.Max(_maxPhysics, _app.CapturePhysicsParticles);
        _maxEvents = Math.Max(_maxEvents, _app.CapturePendingEvents);
        if (_gl is not null)
        {
            _simulationSinceFrameMs += Stopwatch.GetElapsedTime(before).TotalMilliseconds;
            _simulationCallsSinceFrame++;
        }
    }

    public void FrameUpdate(double frameDeltaSeconds)
    {
        long start = _gl is null ? 0 : Stopwatch.GetTimestamp();
        _app.FrameUpdate(frameDeltaSeconds);
        if (_scene == "terrain") _app.CaptureCamera(_frame);
        if (Stopwatch.GetElapsedTime(_start).TotalSeconds >= _seconds) _loop.RequestExit();
        if (_gl is not null) _updateSinceFrameMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    public void Render(double alpha)
    {
        long now = Stopwatch.GetTimestamp();
        double frameMs = (now - _lastFrame) * 1000.0 / Stopwatch.Frequency;
        bool hasPrevious = _frame++ > 0;
        if (hasPrevious) _frames.Add(frameMs);
        TimeSpan pause = GC.GetTotalPauseDuration();
        long allocated = GC.GetTotalAllocatedBytes(false);
        if (hasPrevious && frameMs > 50)
        {
            _hitchCount++;
            if (_hitches.Count < 128) _hitches.Add(new { frame = _frame, frameMs,
                previousTick = _lastRenderTick, currentTick = _app.CaptureTick,
                precedingRenderCpuMs = _lastRenderMs, precedingRenderCallbackMs = _lastRenderCallbackMs,
                simulationCalls = _simulationCallsSinceFrame, simulationCallsSinceLastRenderMs = _simulationSinceFrameMs,
                frameUpdateCpuMs = _updateSinceFrameMs,
                // GC pauses can overlap callbacks; never add them again.
                gcPauseMs = (pause - _lastFramePause).TotalMilliseconds,
                gcCollections = Enumerable.Range(0, 3).Select(i => GC.CollectionCount(i) - _lastFrameCollections[i]).ToArray(),
                approximateAllocatedBytes = allocated - _lastFrameAllocated,
                chunks = _chunks - _lastFrameChunks, debrisCandidates = _candidates - _lastFrameCandidates,
                particleSubsteps = _particleSubsteps - _lastFrameSubsteps,
                unattributedFrameMs = Math.Max(0, frameMs - _lastRenderCallbackMs - _simulationSinceFrameMs - _updateSinceFrameMs) });
        }
        _lastFramePause = pause; _lastFrameAllocated = allocated; _lastRenderTick = _app.CaptureTick;
        _lastFrameChunks = _chunks; _lastFrameCandidates = _candidates; _lastFrameSubsteps = _particleSubsteps;
        for (int i = 0; i < 3; i++) _lastFrameCollections[i] = GC.CollectionCount(i);
        _simulationSinceFrameMs = _updateSinceFrameMs = 0; _simulationCallsSinceFrame = 0;
        _lastFrame = now;
        // Snapshot mode is a visual regression exercise, not a benchmark:
        // switch all quality modes before saving the final low-mode image.
        if (_snapshot is not null && _frame is 10 or 20 or 25)
            _app.SetVisualQuality(_frame == 10 ? 2 : _frame == 20 ? 0 : 1);
        GL gl = _gl!;
        int slot = _querySlot++ % _queries.Length;
        bool use = !_pending[slot];
        if (!use)
        {
            gl.GetQueryObject(_queries[slot], QueryObjectParameterName.ResultAvailable, out int ready);
            if (ready != 0)
            {
                gl.GetQueryObject(_queries[slot], QueryObjectParameterName.Result, out ulong nanos);
                _gpu.Add(nanos / 1000000.0);
                use = true;
            }
        }
        if (use) gl.BeginQuery(QueryTarget.TimeElapsed, _queries[slot]);
        else _missedGpuSamples++;
        long renderStart = Stopwatch.GetTimestamp();
        _app.Render(alpha);
        if ((_snapshot is not null || _frame % 120 == 1) && (uint)gl.GetError() is var error && error != 0)
            throw new InvalidOperationException($"OpenGL error during capture: {error:X}");
        _lastRenderMs = Stopwatch.GetElapsedTime(renderStart).TotalMilliseconds;
        _renderCpu.Add(_lastRenderMs);
        var terrain = _app.CaptureTerrainWork;
        _selection.Add(terrain.SelectionMs); _builds.Add(terrain.BuildMs);
        _maxBuiltPatches = Math.Max(_maxBuiltPatches, terrain.Built);
        _maxSelectedPatches = Math.Max(_maxSelectedPatches, terrain.Selected);
        if (use) { gl.EndQuery(QueryTarget.TimeElapsed); _pending[slot] = true; }
        if (_snapshot is not null && _frame == 30)
        {
            byte[] pixels = new byte[_outputWidth * _outputHeight * 4];
            gl.ReadBuffer(ReadBufferMode.Back);
            gl.ReadPixels<byte>(0, 0, (uint)_outputWidth, (uint)_outputHeight, PixelFormat.Rgba, PixelType.UnsignedByte, pixels.AsSpan());
            byte[] topDown = new byte[pixels.Length];
            int stride = _outputWidth * 4;
            for (int row = 0; row < _outputHeight; row++)
                Array.Copy(pixels, row * stride, topDown, (_outputHeight - row - 1) * stride, stride);
            File.WriteAllBytes(_snapshot, PngWriter.Encode(new TextureData(_outputWidth, _outputHeight, topDown)));
        }
        _lastRenderCallbackMs = Stopwatch.GetElapsedTime(now).TotalMilliseconds;
    }

    public void Shutdown()
    {
        _end = Stopwatch.GetTimestamp();
        _allocatedEnd = GC.GetTotalAllocatedBytes(true);
        _gcPauseEnd = GC.GetTotalPauseDuration();
        for (int i = 0; i < 3; i++) _gcEnd[i] = GC.CollectionCount(i);
        if (_gl is { } gl) foreach (uint query in _queries) if (query != 0) gl.DeleteQuery(query);
        _app.Shutdown();
    }

    private object Result()
    {
        double wall = (_end - _start) / (double)Stopwatch.Frequency;
        long bytes = _allocatedEnd - _allocated;
        return new
        {
            renderer = _renderer, driver = _version, scenarioSetupMs = _setupMs, initializationMs = _initializationMs,
            framebufferWidth = _outputWidth, framebufferHeight = _outputHeight,
            sceneWidth = (int)(_outputWidth * (2.0 / 3)), sceneHeight = (int)(_outputHeight * (2.0 / 3)), snapshot = _snapshot,
            terrainSelectionMs = _selection.Summary(), terrainBuildMs = _builds.Summary(),
            maxBuiltPatches = _maxBuiltPatches, maxSelectedPatches = _maxSelectedPatches,
            simulationCallMs = _cpu.Summary(), renderCpuMs = _renderCpu.Summary(), frameMs = _frames.Summary(), gpuMs = _gpu.Summary(),
            simulationCallsOver50Ms = _cpu.Over50,
            elapsedSeconds = wall, allocatedBytes = bytes, bytesPerSecond = bytes / wall,
            gcPauseMs = (_gcPauseEnd - _gcPause).TotalMilliseconds,
            gcCollections = Enumerable.Range(0, 3).Select(i => _gcEnd[i] - _gc[i]).ToArray(),
            effectiveWarpMin = _minWarp, effectiveWarpMax = _maxWarp,
            simSecondsPerWallSecond = (_app.CaptureTick - _startTick) * FixedDeltaTime / wall,
            maxParticles = _maxParticles, maxPhysicsParticles = _maxPhysics, maxPendingEvents = _maxEvents,
            chunks = _chunks, debrisCandidates = _candidates, particleSubsteps = _particleSubsteps,
            unavailableGpuSamples = _missedGpuSamples, framesOver50Ms = _frames.Over50,
            hitches = _hitches, omittedHitchDetails = _hitchCount - _hitches.Count
        };
    }

    // Bounded storage: 2% logarithmic bins, percentiles reported as upper
    // bounds. This avoids the profiler allocating millions of samples in a
    // cheap headless rails run. Max and sample counts are exact.
    private sealed class TimingHistogram
    {
        private readonly long[] _bins = new long[1536];
        internal long Count { get; private set; }
        internal long Over50 { get; private set; }
        private double _max;
        internal void Add(double ms)
        {
            int bin = ms <= .000001 ? 0 : (int)Math.Ceiling(Math.Log(ms / .000001) / Math.Log(1.02));
            _bins[Math.Clamp(bin, 0, _bins.Length - 1)]++;
            Count++;
            if (ms > 50) Over50++;
            _max = Math.Max(_max, ms);
        }
        private double Percentile(double p)
        {
            long target = (long)Math.Ceiling(Count * p), cumulative = 0;
            for (int i = 0; i < _bins.Length; i++)
            {
                cumulative += _bins[i];
                if (cumulative >= target) return Math.Min(_max, .000001 * Math.Pow(1.02, i));
            }
            return _max;
        }
        internal object? Summary() => Count == 0 ? null : new
        {
            count = Count, p50 = Percentile(.5), p95 = Percentile(.95), p99 = Percentile(.99),
            max = _max, percentileRelativeBinWidth = .02
        };
    }
}
