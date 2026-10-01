using System;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using ImGuiNET;

namespace Demo.Phase13c;

internal sealed partial class EncounterApp
{
    private readonly Vector3[] _dust = new Vector3[2048];
    private readonly Vector3[] _embers = new Vector3[256];
    private readonly Vector3[] _flash = new Vector3[1];
    private readonly Vec3d[] _ring = new Vec3d[128];
    private readonly Vec3d[] _streak = new Vec3d[2];
    private readonly Vec3d[] _orbitLine = new Vec3d[192];

    private OrbitalElements? CurrentOrbit(double time)
    {
        if (_world.Ship.Mode == VesselMode.Landed) return null;
        var state = _world.Ship.ParentRelativeState(time);
        try { return OrbitalMechanics.FromStateVectors(state.Position, state.Velocity,
            _world.Ship.Parent.GravitationalParameter, time); }
        catch (InvalidOperationException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private void DrawOrbitComparison(CelestialBody parent, double time)
    {
        Draw(Encounter.RangerInitialOrbit, parent.AbsolutePosition(time), new Vector4(.65f, .68f, .75f, .45f));
        if (CurrentOrbit(time) is { } current)
            Draw(current, _world.Ship.Parent.AbsolutePosition(time), new Vector4(.3f, 1, .7f, .8f));

        void Draw(OrbitalElements orbit, Vec3d origin, Vector4 color)
        {
            double duration = orbit.IsHyperbolic ? 120 : orbit.Period;
            for (int i = 0; i < _orbitLine.Length; i++)
                _orbitLine[i] = origin + OrbitalMechanics.ToStateVectors(orbit,
                    orbit.EpochSeconds + duration * i / _orbitLine.Length).Position;
            _renderer!.DrawPolyline(_orbitLine, color, closeLoop: !orbit.IsHyperbolic);
        }
    }

    private void DrawOrbitReadout(double time)
    {
        var original = OrbitalMechanics.ToStateVectors(Encounter.RangerInitialOrbit, time);
        Vec3d unperturbed = _world.System["A"].AbsolutePosition(time) + original.Position;
        double difference = (_world.Ship.AbsolutePosition(time) - unperturbed).Length;
        ImGui.Text($"Ranger displacement from original orbit: {difference / 1000:N2} km");
        if (CurrentOrbit(time) is { } orbit)
            ImGui.Text($"Current periapsis / apoapsis altitude: {(orbit.PeriapsisRadius - _world.Ship.Parent.Radius) / 1000:N1} / {(orbit.ApoapsisRadius - _world.Ship.Parent.Radius) / 1000:N1} km");
        ImGui.TextWrapped("Orbit lines are instantaneous two-body fits, not encounter predictions. B has one percent of A's mass; Ranger receives gravity, not an invented explosion impulse.");
    }

    private void DrawImpact(CelestialBody parent, double time)
    {
        if (!_visual.Effects || _visual.Brightness <= 0 || _world.ImpactTick is not { } tick) return;
        double age = time - _world.Clock.ToSeconds(new SimTime(tick));
        if (age < 0 || age >= 120) return;
        Vec3d normal = parent.Craters[^1].BodyFixedDirection;
        Vec3d tangent = Vec3d.Cross(normal, Math.Abs(normal.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized();
        Vec3d bitangent = Vec3d.Cross(normal, tangent);
        Vec3d origin = parent.AbsolutePosition(time);
        Vec3d centre = origin + normal * (parent.Radius + 1200);
        double fade = Math.Pow(1 - age / 120, 2) * _visual.Brightness;
        int dustCount = _visual.Dust ? _dust.Length * _visual.ParticlePercent / 100 : 0;
        int emberCount = _visual.Embers ? _embers.Length * _visual.ParticlePercent / 100 : 0;
        int streakCount = _visual.Streaks ? 48 * _visual.ParticlePercent / 100 : 0;

        // Analytic, seeded-looking ejecta: bounded draw buffers, no actors,
        // physics bodies, per-frame allocation, or simulation feedback.
        for (int i = 0; i < dustCount; i++)
            _dust[i] = CameraRelative.ToRenderPosition(PlumePoint(i, age), _camera.Position);
        float size = (float)Math.Clamp(180000 / _camera.Distance, 2, 7);
        _renderer!.DrawParticles(_dust.AsSpan(0, dustCount), size * 4, new Vector4(.55f, .25f, .12f, (float)(.055 * fade)));
        _renderer.DrawParticles(_dust.AsSpan(0, dustCount), size, new Vector4(1, (float)(.3 + .35 * Math.Exp(-age / 15)), .12f, (float)(.65 * fade)));
        for (int i = 0; i < emberCount; i++)
            _embers[i] = CameraRelative.ToRenderPosition(PlumePoint(i * 7, age, 1.6), _camera.Position);
        _renderer.DrawParticles(_embers.AsSpan(0, emberCount), size * 2, new Vector4(1, .8f, .4f, (float)(.8 * fade)));
        for (int i = 0; i < streakCount && age < 45; i++)
        {
            _streak[0] = PlumePoint(i * 37, Math.Max(0, age - .5), 1.6);
            _streak[1] = PlumePoint(i * 37, age, 1.6);
            _renderer.DrawPolyline(_streak, new Vector4(1, .55f, .18f, (float)(.6 * fade)));
        }
        if (_visual.SurfaceRing && age < 25)
        {
            double angle = Math.Min(1.2, .02 + age * .035);
            for (int i = 0; i < _ring.Length; i++)
            {
                double theta = 2 * Math.PI * i / _ring.Length;
                _ring[i] = origin + (normal * Math.Cos(angle) +
                    (tangent * Math.Cos(theta) + bitangent * Math.Sin(theta)) * Math.Sin(angle)) * (parent.Radius + 1800);
            }
            _renderer.DrawPolyline(_ring, new Vector4(1, .65f, .2f, (float)(1 - age / 25) * _visual.Brightness), closeLoop: true);
        }
        if (_visual.ImpactFlash && age < 6)
        {
            _flash[0] = CameraRelative.ToRenderPosition(centre, _camera.Position);
            float intensity = (float)Math.Exp(-age / 1.5) * _visual.Brightness;
            _renderer.DrawParticles(_flash, 160, new Vector4(1, .35f, .1f, intensity * .3f));
            _renderer.DrawParticles(_flash, 65, new Vector4(1, .9f, .65f, intensity));
        }

        static double Hash(int index)
        {
            uint x = unchecked((uint)index + 0x13C12345u);
            x = unchecked((x ^ (x >> 16)) * 0x7feb352du);
            x = unchecked((x ^ (x >> 15)) * 0x846ca68bu);
            return (x ^ (x >> 16)) / 4294967296.0;
        }

        Vec3d PlumePoint(int i, double seconds, double speedScale = 1)
        {
            double u = Hash(i * 3 + 1);
            double v = Hash(i * 3 + 2);
            double theta = 2 * Math.PI * Hash(i * 3 + 3);
            Vec3d lateral = tangent * Math.Cos(theta) + bitangent * Math.Sin(theta);
            double expansion = 2000 + seconds * (1200 + 3000 * u) * speedScale;
            double height = 1500 + seconds * (2500 + 6500 * v) * speedScale;
            return centre + lateral * (expansion * Math.Sqrt(u)) + normal * height;
        }
    }
}
