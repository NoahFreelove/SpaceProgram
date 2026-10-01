using System;
using System.Numerics;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Platform;
using Engine.Sim;
using ImGuiNET;
using Silk.NET.Input;

namespace Demo.Phase13b;

public sealed partial class Phase13bApp
{
    private SimEventHandle? _disruptionCountdown;
    private bool _burnCommand;
    private bool _retrogradeCommand;
    private IPlatformContext? _inputContext;
    private int _visualQuality = 1;
    private readonly Vec3d[] _streakScratch = new Vec3d[2];
    private readonly Vector3[] _flashScratch = new Vector3[1];
    private readonly Vector3[] _dustScratch = new Vector3[2048];
    private readonly Vec3d[] _dustVelocity = MakeDustVelocity();
    private Vec3d _burstOrigin;
    private double _burstEpoch = double.NegativeInfinity;

    private static Vec3d[] MakeDustVelocity()
    {
        var seed = new SplitMix64(0xC05E71CUL);
        var result = new Vec3d[2048];
        for (int i = 0; i < result.Length; i++)
        {
            double z = 2 * seed.NextUnitDouble() - 1;
            double angle = 2 * Math.PI * seed.NextUnitDouble();
            double radius = Math.Sqrt(Math.Max(0, 1 - z * z));
            result[i] = new Vec3d(radius * Math.Cos(angle), radius * Math.Sin(angle), z)
                * (5000 + 45000 * seed.NextUnitDouble());
        }
        return result;
    }

    private void ArmDisruption(long? restoreTick = null)
    {
        if (!LunaExists() || _disruptionCountdown is { Fired: false, Cancelled: false }) return;
        long tick = restoreTick ?? checked(_clock.TickCount + 1500);
        if (tick < _clock.TickCount) throw new InvalidOperationException("Saved countdown is in the past.");
        _disruptionCountdown = _controller.Scheduler.Schedule(new SimTime(tick), "Luna disruption", ShatterLuna);
        _warp.Reset();
        _status = "Luna will disrupt in 30 simulated seconds. Hold F to burn prograde; release to coast.";
    }

    private void UpdateBurn()
    {
        _player.ThrustNewtons = 0;
        if (!_burnCommand || _player.MassKg <= 1000 || _player.Mode == VesselMode.Landed) return;
        _player.ThrustDirection = _player.ParentRelativeState(_clock.CurrentSeconds).Velocity.Normalized() * (_retrogradeCommand ? -1 : 1);
        _player.ThrustNewtons = 50000;
        if (_player.Mode == VesselMode.Rails && !_controller.AutoModeSwitching) _controller.SwitchToPhysics(_player);
    }

    private void DrawSpectacle(double t)
    {
        if (_visualQuality == 0) return;
        int trails = 0;
        foreach (var field in _bodies.DebrisFields)
        {
            Vec3d parent = field.Parent.AbsolutePosition(t);
            foreach (var particle in field.Particles)
            {
                if (trails >= (_visualQuality == 2 ? 32 : 8)) break;
                if (particle.Mode != DebrisMode.Physics) continue;
                _streakScratch[1] = parent + particle.PhysicsPosition;
                _streakScratch[0] = _streakScratch[1] - particle.PhysicsVelocity * .08;
                _renderer!.DrawPolyline(_streakScratch, new Vector4(1, .45f, .15f, .5f));
                trails++;
            }
        }
        double age = t - _burstEpoch;
        if (age < 0 || age > 120) return;
        int count = _visualQuality == 1 ? 512 : _dustScratch.Length;
        Vec3d origin = _terra.AbsolutePosition(t) + _burstOrigin;
        if (age < .8)
        {
            _flashScratch[0] = CameraRelative.ToRenderPosition(origin, _camera.Position);
            _renderer!.DrawParticles(_flashScratch, (float)(80 * (1 - age / .8)),
                new Vector4(1, .85f, .55f, .6f));
        }
        for (int i = 0; i < count; i++)
            _dustScratch[i] = CameraRelative.ToRenderPosition(origin + _dustVelocity[i] * age, _camera.Position);
        float fade = (float)Math.Max(0, 1 - age / 120);
        _renderer!.DrawParticles(_dustScratch.AsSpan(0, count), 2f,
            new Vector4(1f, .7f, .3f, .35f * fade));
    }

    private void DrawScenarioPanel()
    {
        ImGui.SeparatorText("Scenario");
        if (_disruptionCountdown is { Fired: false, Cancelled: false } pending)
            ImGui.TextColored(new Vector4(1, .65f, .2f, 1),
                $"LUNA DISRUPTION IN {(_clock.ToSeconds(pending.Time) - _clock.CurrentSeconds):0.0} s");
        else if (LunaExists())
            ImGui.TextWrapped("X: start the disruption countdown. Hold F: prograde burn; G: retrograde. Release: coast.");
        else
            ImGui.TextWrapped("Luna's ring persists. Survey its aftermath, choose a safe crossing, and return to Terra. B launches an impactor and meteor shower.");
        ImGui.TextWrapped("K: rebuild settled debris bounds to recover safe warp. Q: visual quality (off / low / high).");
        ImGui.TextWrapped("Low/off: 2/3 scene resolution, single-sample. High: native resolution, 4x MSAA. UI stays native.");
        ImGui.Text($"Visual quality: {_visualQuality} | Burn: {(_burnCommand ? "commanded" : "off")}");
    }

    internal void SetVisualQuality(int quality)
    {
        if (quality < 0 || quality > 2) throw new ArgumentOutOfRangeException(nameof(quality));
        _visualQuality = quality;
        _renderer?.SetQuality(_visualQuality == 2 ? 4 : 1, _visualQuality == 2 ? 1 : 2.0 / 3);
        RebuildLodSphere();
    }

    private string SaveDemoWorld()
    {
        JsonObject root = JsonNode.Parse(SaveGame.Save(_system, _clock, _controller, _bodies))!.AsObject();
        long? tick = _disruptionCountdown is { Fired: false, Cancelled: false } pending ? pending.Time.Ticks : null;
        root["demo13b"] = new JsonObject { ["disruptionTick"] = tick, ["visualQuality"] = _visualQuality };
        return root.ToJsonString();
    }

    private static void ValidateDemoState(string json, long tick)
    {
        if (JsonNode.Parse(json)?["demo13b"] is not { } node) return;
        if (node is not JsonObject state) throw new InvalidOperationException("Invalid demo metadata.");
        int quality = state["visualQuality"]?.GetValue<int>() ?? 1;
        if (quality < 0 || quality > 2) throw new InvalidOperationException("Invalid saved visual quality.");
        if (state["disruptionTick"]?.GetValue<long>() is { } scheduled && scheduled < tick)
            throw new InvalidOperationException("Saved disruption countdown is in the past.");
    }

    private void RestoreDemoState(string json)
    {
        _disruptionCountdown = null;
        _burnCommand = false;
        _retrogradeCommand = false;
        _burstEpoch = double.NegativeInfinity;
        if (JsonNode.Parse(json)?["demo13b"] is not JsonObject state) return;
        SetVisualQuality(state["visualQuality"]?.GetValue<int>() ?? 1);
        if (state["disruptionTick"]?.GetValue<long>() is { } tick) ArmDisruption(tick);
    }
}
