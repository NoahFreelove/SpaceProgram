using System;
using System.Collections.Generic;
using Engine.Core;
using Engine.Platform;
using Engine.Sim;
using Xunit;

namespace Engine.Platform.Tests;

/// <summary>Phase 8 acceptance (b): a scripted lifecycle run — launch,
/// Separate, SetMassProperties, Remove at fixed ticks — is bit-identical
/// across two <see cref="HeadlessLoop"/> executions (Invariant 6).</summary>
public class Phase8DeterminismTests
{
    private const string SystemJson = """
    {
      "name": "Star", "mu": 1.32712440018e20, "radius": 6.96e8,
      "children": [
        {
          "name": "Homeworld", "mu": 3.986004418e14, "radius": 6.371e6,
          "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0, "raan": 0.0,
                     "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
          "rotation": { "period": 86164.0905, "epochAngle": 0.0, "epoch": 0.0 },
          "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                          "topAltitude": 1.4e5, "composition": "N2/O2" }
        }
      ]
    }
    """;

    /// <summary>One tick's full observable state of one vessel — every
    /// double compared bitwise via record equality.</summary>
    private readonly record struct Snapshot(
        string Name, VesselMode Mode, double MassKg, double ExhaustVelocity,
        Vec3d Position, Vec3d Velocity, OrbitalElements Orbit,
        double PeakQ, double PeakHeat);

    /// <summary>The scripted mission: all commands keyed to the tick index,
    /// reading only sim state (IEngineApp determinism boundary).</summary>
    private sealed class ScriptedApp : IEngineApp
    {
        private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
        private SimulationModeController _controller = null!;
        private Vessel _source = null!;
        private Vessel? _debris;
        private long _tick;

        public List<Snapshot> Trace { get; } = [];

        public double FixedDeltaTime => _clock.FixedDeltaTime;

        public void Initialize(IPlatformContext context)
        {
            StarSystem system = StarSystem.LoadFromJson(SystemJson);
            _controller = new SimulationModeController(_clock);
            CelestialBody home = system["Homeworld"];
            var orbit = new OrbitalElements(
                home.Radius + 3.0e5, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
                home.GravitationalParameter);
            _source = new Vessel("Ship", home, orbit, massKg: 2000.0);
            _controller.Register(_source);
        }

        public void FixedTick()
        {
            switch (_tick)
            {
                case 0:
                    _controller.SwitchToPhysics(_source);
                    _source.ThrustNewtons = 5_000.0;
                    break;
                case 100:
                    _debris = _controller.Separate(
                        _source, "Stage", 400.0, new Vec3d(0.0, 1.0, 5.0),
                        debrisDragArea: 2.0);
                    break;
                case 200:
                    _controller.SetMassProperties(
                        _source, _source.MassKg - 50.0, exhaustVelocity: 4_500.0);
                    break;
                case 300:
                    _controller.Remove(_debris!);
                    break;
            }
            if (_source.Mode == VesselMode.Physics && _source.ThrustNewtons > 0.0)
                _source.ThrustDirection = _source.PhysicsVelocity.Normalized();
            _controller.Advance(1);
            _tick++;

            Trace.Add(Take(_source));
            if (_debris is { } debris)
                Trace.Add(Take(debris));
        }

        private static Snapshot Take(Vessel v) => new(
            v.Name, v.Mode, v.MassKg, v.ExhaustVelocity,
            v.PhysicsPosition, v.PhysicsVelocity, v.Orbit,
            v.PeakDynamicPressure, v.PeakHeatFluxProxy);

        public void FrameUpdate(double frameDeltaSeconds) =>
            throw new InvalidOperationException("Headless runs never frame-update.");

        public void Render(double alpha) =>
            throw new InvalidOperationException("Headless runs never render.");

        public void Shutdown() { }
    }

    [Fact]
    public void Acceptance_B_ScriptedLifecycleRun_IsBitIdenticalAcrossExecutions()
    {
        var first = new ScriptedApp();
        using (var loop = new HeadlessLoop(first))
            loop.RunTicks(500);

        var second = new ScriptedApp();
        using (var loop = new HeadlessLoop(second))
            loop.RunTicks(500);

        // The removed debris still snapshots via the app's own reference —
        // its post-removal state must be frozen and identical too.
        Assert.Equal(first.Trace.Count, second.Trace.Count);
        for (int i = 0; i < first.Trace.Count; i++)
            Assert.Equal(first.Trace[i], second.Trace[i]);
    }
}
