using System;
using System.Diagnostics;
using Engine.Core;
using Engine.Sim;

namespace Demo.Phase13b;

public sealed partial class Phase13bApp
{
    private bool _scriptedInput;
    internal void UseScriptedInput() => _scriptedInput = true;
    internal string CaptureSave() => SaveGame.Save(_system, _clock, _controller, _bodies);
    internal (int Selected, int Built, double SelectionMs, double BuildMs) CaptureTerrainWork => _lodSphere?.LastFrameWork ?? default;
    internal (long Chunks, long DebrisCandidates, long ParticleSubsteps) CaptureWork => _controller.LastAdvanceWork;
    internal long CaptureTick => _clock.TickCount;
    internal int CaptureParticles => TotalParticles();
    internal int CapturePendingEvents => _controller.Scheduler.PendingCount;
    internal int CapturePhysicsParticles
    {
        get
        {
            int count = 0;
            foreach (var field in _bodies.DebrisFields)
                foreach (var particle in field.Particles)
                    if (particle.Mode == DebrisMode.Physics) count++;
            return count;
        }
    }

    // Drives precisely the same controller and callbacks as interactive play,
    // but propagates errors so a failed scenario cannot become a green report.
    internal long CaptureAdvance(long warp)
    {
        _hitsThisTick = 0;
        int before = TotalParticles();
        _appliedWarp = _controller.Advance(warp);
        AccountForRemovedParticles(before);
        return _appliedWarp;
    }

    internal void CapturePrepare(string scene)
    {
        if (scene == "orbit" || scene == "disruption") return;
        ShatterLuna();
        if (_ringFieldId < 0) throw new InvalidOperationException(_lastRefusal ?? _status);
        if (scene is "ring" or "reload")
        {
            var transaction = _bodies.BeginTransaction();
            transaction.SpawnDebris(new DebrisFieldSpec(_terra, 7, 848, 84800,
                2e8, 5e8, 0.3, 1, 1));
            _bodies.Commit(transaction);
            InterceptDebris();
        }
        if (scene is "meteor" or "aftermath" or "terrain")
        {
            LaunchImpactor();
            for (int i = 0; !_impactRecorded && i < 10000; i++) CaptureAdvance(100);
            if (!_impactRecorded) throw new InvalidOperationException("Impactor did not reach the surface.");
        }
        if (scene == "aftermath")
            for (int i = 0; i < 1000; i++) CaptureAdvance(100);
        if (scene == "reload") CaptureReload();
        if (scene == "terrain")
        {
            _focus = FocusTarget.Terra;
            _camera.Distance = _terra.Radius + 15000;
        }
    }

    internal void CaptureBurst()
    {
        ShatterLuna();
        if (_ringFieldId < 0) throw new InvalidOperationException(_lastRefusal ?? _status);
    }

    internal void CaptureCamera(int frame)
    {
        _camera.YawRadians = frame * 0.001;
    }

    internal void CaptureReload()
    {
        string demoSaved = SaveDemoWorld();
        string saved = SaveGame.Save(_system, _clock, _controller, _bodies);
        var loaded = SaveGame.Load(saved);
        if (saved != SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController))
            throw new InvalidOperationException("Capture save round-trip differs.");
        _system = loaded.System;
        _clock = loaded.Clock;
        _controller = loaded.Controller;
        _bodies = loaded.BodyController;
        _terra = _system["Terra"];
        _player = FindVessel("Ranger")!;
        _impactor = FindVessel("Bolide");
        AttachWorld();
        RestoreDemoState(demoSaved);
    }

    internal object CaptureAmplitudeAudit()
    {
        var transaction = _bodies.BeginTransaction();
        for (int i = 0; i < 24; i++) transaction.AddCrater(_terra, new Crater(Vec3d.UnitX, 1000, 100, 20));
        _bodies.Commit(transaction);
        var grid = new CraterAmplitudeGrid(4);
        grid.RefreshIfStale(_terra, 0);
        double before = grid.Amplitude(new Engine.Rendering.LodPatchId(0, 5, 0, 0));
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int generation = 1; generation <= 1000; generation++) grid.RefreshIfStale(_terra, generation);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return new { scenario = "Unchanged surface, 1000 global generation changes", craters = _terra.Craters.Count,
            cells = 1536, rebuilds = grid.RebuildCount, ms, allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated,
            sameAmplitude = before == grid.Amplitude(new Engine.Rendering.LodPatchId(0, 5, 0, 0)) };
    }
}
