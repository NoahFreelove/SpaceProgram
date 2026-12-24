using System;
using Engine.Core;
using Engine.Sim;
using Game.Client.Audio;
using Game.Core.Flight;

namespace Game.Client.Visuals;

// What is felt and heard: the ground wave first, the blast long after the flash.
internal sealed partial class WorldEventVisuals
{
    private double _heardUntil = double.NaN; private Strike? _boomOf; private double _boomAt;

    /// <summary>Small turn of the camera in radians (yaw, pitch, roll) for an observer near the ground.</summary>
    internal Vec3d Shake(FlightSession session, in Vec3d eye)
    {
        if (session.Paused || session.AppliedWarp > 4) return Vec3d.Zero; double now = session.Clock.CurrentSeconds, strength = 0;
        foreach (var s in _chronicle.Strikes)
        {
            double age = now - s.Landing; if (age is < 0 or > 2400) continue; double distance = (eye - s.Ground(now)).Length;
            if (distance > 1.5e6) continue; Vec3d local = eye - s.Body.AbsolutePosition(now); double height = local.Length - s.Body.Radius;
            Vec3d fixed_ = s.Body.Rotation?.ToBodyFixed(local, now) ?? local;
            bool grounded = local.Length - s.Body.SurfaceRadiusAt(fixed_.Normalized()) < 400;
            strength += EventPhysics.Tremble(s.Energy, s.Body.Atmosphere?.DensityAt(height) ?? 0, distance, age, grounded);
        }
        strength += Quaking(session, eye, now);
        if (strength < .002) return Vec3d.Zero; double angle = Math.Min(1, strength) * .014;
        return new Vec3d(Math.Sin(now * 41) + .6 * Math.Sin(now * 67 + 1), Math.Sin(now * 47 + 2) + .7 * Math.Sin(now * 73 + 4),
            .6 * Math.Sin(now * 33 + 3)) * (angle * .6);
    }

    /// <summary>Plays what reaches the craft since the last tick. Sound crawls: a flash on the horizon is minutes ahead of its thunder.</summary>
    internal void Listen(FlightSession session)
    {
        double now = session.Clock.CurrentSeconds, before = _heardUntil; _heardUntil = now;
        if (!(now > before) || session.AppliedWarp > 4) return; ListenToWorlds(session, before, now); if (_chronicle.Strikes.Count == 0) return;
        foreach (var s in _chronicle.Strikes)
        {
            if (now < s.Landing || now > s.Landing + 4000 || !ReferenceEquals(session.Vessel.Parent, s.Body) || s.Body.Atmosphere is not { } air) continue;
            Vec3d ear = session.Vessel.AbsolutePosition(now);
            double height = (ear - s.Body.AbsolutePosition(now)).Length - s.Body.Radius,
                thin = Math.Sqrt(Math.Min(1, air.DensityAt(height) / air.SeaLevelDensity)), distance = (ear - s.Ground(now)).Length;
            if (thin < .02) continue;
            if (!ReferenceEquals(_boomOf, s)) { _boomOf = s; _boomAt = BoomArrival(s, session.Vessel); }
            if (before < _boomAt && now >= _boomAt) services.Audio.Play("event.bolide", thin * Math.Clamp(1.1 - distance / 700000, 0, .9), 1, Bus.Flight);
            double blast = s.Landing + EventPhysics.ShockArrival(s.Energy, air.SeaLevelDensity, distance);
            if (before < blast && now >= blast) services.Audio.Play("event.blast",
                thin * Math.Clamp(.35 * Math.Log10(EventPhysics.Overpressure(s.Energy, distance) / 60), 0, 1.1), 1, Bus.Flight);
        }
    }

    /// <summary>When the bow shock of the falling rock first reaches a craft.</summary>
    internal static double BoomArrival(Strike s, Vessel craft)
    {
        if (s.Body.Atmosphere is not { } air) return double.PositiveInfinity; double entry = EntryTime(s, air.TopAltitude), first = double.PositiveInfinity;
        for (int i = 0; i <= 60; i++)
        {
            double t = entry + (s.Landing - entry) * i / 60; Vec3d at = OrbitalMechanics.ToStateVectors(s.Path, t).Position;
            if (Ablation(air.DensityAt(at.Length - s.Body.Radius), s.Speed) < .3) continue;
            first = Math.Min(first, t + (at - craft.ParentRelativeState(t).Position).Length / EventPhysics.SoundSpeed);
        }
        return first;
    }
}
