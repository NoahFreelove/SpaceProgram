using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

public sealed partial class SimulationModeController
{
    private Func<NBodyWindow?>? _nBodySource;
    internal void AttachNBodySource(Func<NBodyWindow?> source)
    {
        if (_nBodySource is not null) throw new InvalidOperationException("An n-body source is already attached.");
        _nBodySource = source;
    }

    internal sealed record WindowHandoff(Vessel Vessel, CelestialBody Parent,
        OrbitalState Relative, OrbitalElements? Rails);

    internal sealed record WindowDebrisEntry(DebrisField Field, DebrisParticle Particle,
        OrbitalState Relative, OrbitalState Root);

    internal List<WindowDebrisEntry> PlanWindowDebris(NBodyWindow window)
    {
        var result = new List<WindowDebrisEntry>();
        if (_debrisSource?.Invoke() is not { } fields) return result;
        foreach (DebrisField field in fields)
        {
            bool affected = false;
            for (CelestialBody? body = field.Parent; body is not null; body = body.Parent)
                if (window.Contains(body)) { affected = true; break; }
            OrbitalState parent = field.Parent.AbsoluteState(_clock.CurrentSeconds);
            foreach (DebrisParticle particle in field.Particles)
            {
                if (particle.WindowRootStateInternal is not null || (particle.Mode == DebrisMode.Rails && !affected)) continue;
                OrbitalState relative = particle.Mode == DebrisMode.Physics
                    ? new OrbitalState(particle.PhysicsPosition, particle.PhysicsVelocity)
                    : OrbitalMechanics.ToStateVectors(particle.Orbit, _clock.CurrentSeconds);
                var root = new OrbitalState(parent.Position + relative.Position, parent.Velocity + relative.Velocity);
                if (!double.IsFinite(root.Position.LengthSquared) || !double.IsFinite(root.Velocity.LengthSquared))
                    throw new InvalidOperationException("nbody-invalid-debris: root-frame conversion overflowed.");
                result.Add(new WindowDebrisEntry(field, particle,
                    new OrbitalState(root.Position - parent.Position, root.Velocity - parent.Velocity), root));
            }
        }
        return result;
    }

    internal void ApplyWindowDebris(IEnumerable<WindowDebrisEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.Particle.Mode == DebrisMode.Rails)
                entry.Field.PromoteParticleInternal(entry.Particle, entry.Relative);
            else entry.Particle.StepPhysicsInternal(entry.Relative.Position, entry.Relative.Velocity, entry.Relative.Position);
            entry.Particle.SetWindowRootStateInternal(entry.Root);
            CancelDebrisEntryInternal(entry.Particle);
        }
    }

    internal void LeaveWindowDebris()
    {
        if (_debrisSource?.Invoke() is not { } fields) return;
        foreach (DebrisField field in fields)
        {
            OrbitalState parent = field.Parent.AbsoluteState(_clock.CurrentSeconds);
            foreach (DebrisParticle particle in field.Particles)
                if (particle.WindowRootStateInternal is { } root)
                {
                    Vec3d position = root.Position - parent.Position;
                    particle.StepPhysicsInternal(position, root.Velocity - parent.Velocity, position);
                }
        }
    }

    private void EnsureWindowPhysics()
    {
        if (_nBodySource?.Invoke() is not { } window) return;
        foreach (Vessel vessel in _vessels)
            if (vessel.Mode == VesselMode.Rails) SwitchToPhysics(vessel, engineManaged: true);
        ApplyWindowDebris(PlanWindowDebris(window));
    }

    internal WindowHandoff PlanWindowHandoff(Vessel vessel, CelestialBody parent, OrbitalState parentRoot,
        double? gravitationalParameter = null, Vec3d boost = default)
    {
        RequireRegistered(vessel);
        if (vessel.Mode == VesselMode.Landed)
            throw new InvalidOperationException("Landed vessels remain attached; destroyed parents use orphaning.");
        OrbitalState root = AbsoluteState(vessel, _clock.CurrentSeconds);
        var relative = new OrbitalState(root.Position - parentRoot.Position, root.Velocity + boost - parentRoot.Velocity);
        if (!double.IsFinite(relative.Position.LengthSquared) || relative.Position.LengthSquared == 0 ||
            !double.IsFinite(relative.Velocity.LengthSquared))
            throw new InvalidOperationException("nbody-invalid-vessel-handoff: no finite relative state.");
        OrbitalElements? rails = null;
        if (vessel.Mode == VesselMode.Rails)
        {
            try { rails = OrbitalMechanics.FromStateVectors(relative.Position, relative.Velocity,
                gravitationalParameter ?? parent.GravitationalParameter, _clock.CurrentSeconds); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { /* A radial conic cannot be represented on rails; retain the state in physics. */ }
        }
        return new WindowHandoff(vessel, parent, relative, rails);
    }

    internal void ApplyWindowHandoff(WindowHandoff handoff)
    {
        Vessel vessel = handoff.Vessel;
        if (handoff.Rails is { } orbit) vessel.ReparentRails(handoff.Parent, orbit);
        else
        {
            if (vessel.Mode != VesselMode.Physics)
            {
                vessel.EnterPhysics(vessel.ParentRelativeState(_clock.CurrentSeconds));
                vessel.SetModeAuthority(true);
            }
            vessel.ReparentPhysics(handoff.Parent, handoff.Relative.Position, handoff.Relative.Velocity);
        }
        RescheduleTransition(vessel);
    }
}
