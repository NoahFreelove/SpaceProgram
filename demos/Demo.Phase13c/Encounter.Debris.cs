using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Demo.Phase13c;

internal sealed partial class Encounter
{
    internal const int HazardCount = 64;
    // Exactly representable subtraction at the demo's planetary mu scale.
    internal const double HazardMu = 2;
    internal int HazardHits { get; private set; }
    internal double LastHazardSpeed { get; private set; }
    internal int LiveHazards => Bodies.DebrisFields.Sum(f => f.Particles.Count);

    private DisruptionPlan PlanImpactDebris(CelestialBody parent, Vec3d normal, double mu)
    {
        const ulong seed = 0x13CE1EC7;
        var rng = new SplitMix64(seed);
        var orbits = new OrbitalElements[HazardCount];
        var masses = new double[HazardCount];
        double mass = HazardMu / DisruptionPlanner.GravitationalConstant;
        double radius = Math.Cbrt(3 * mass / HazardCount / (4 * Math.PI * 3000));
        Vec3d tangent = Vec3d.Cross(normal, Math.Abs(normal.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized();
        Vec3d bitangent = Vec3d.Cross(normal, tangent);
        double minPeriapsis = double.PositiveInfinity, maxApoapsis = 0, maxInclination = 0;
        Vec3d momentum = Vec3d.Zero;
        for (int i = 0; i < HazardCount; i++)
        {
            double angle = rng.NextInRange(0, Math.Tau);
            Vec3d side = tangent * Math.Cos(angle) + bitangent * Math.Sin(angle);
            Vec3d direction = (normal + side * rng.NextInRange(.02, .10)).Normalized();
            Vec3d position = direction * (parent.Radius + 2500);
            Vec3d velocity = direction * rng.NextInRange(35000, 41500) + side * rng.NextInRange(3000, 6500);
            orbits[i] = OrbitalMechanics.FromStateVectors(position, velocity, mu, Clock.CurrentSeconds);
            masses[i] = mass / HazardCount;
            momentum += Vec3d.Cross(position, velocity) * masses[i];
            minPeriapsis = Math.Min(minPeriapsis, orbits[i].PeriapsisRadius);
            maxApoapsis = Math.Max(maxApoapsis, orbits[i].ApoapsisRadius);
            maxInclination = Math.Max(maxInclination, orbits[i].Inclination);
        }
        // Reuse the existing explicit-orbit spawn payload; unlike PlanRing,
        // this authored population starts locally at the impact site.
        var spec = new DebrisFieldSpec(parent, seed, HazardCount, mass, minPeriapsis,
            maxApoapsis, maxInclination, radius, Math.PI * radius * radius);
        return new DisruptionPlan(spec, masses, orbits, mass, momentum);
    }

    internal static OrbitalState HazardState(DebrisParticle particle, double time) =>
        particle.Mode == DebrisMode.Physics ? new(particle.PhysicsPosition, particle.PhysicsVelocity)
            : OrbitalMechanics.ToStateVectors(particle.Orbit, time);

    private void OnDebrisImpact(DebrisImpactEventArgs hit)
    {
        HazardHits++;
        LastHazardSpeed = hit.ImpactSpeed;
    }

    // Explicit demo action: reposition Ranger on a collision course to exercise
    // the existing bubble promotion, swept test and impulse/event pipeline.
    internal bool InterceptHazard()
    {
        if (!Resolved) return false;
        var particle = Bodies.DebrisFields.SelectMany(f => f.Particles)
            .FirstOrDefault(p => ReferenceEquals(p.Parent, Ship.Parent));
        if (particle is null) return false;
        var state = HazardState(particle, Clock.CurrentSeconds);
        Vec3d along = state.Velocity.Normalized();
        if (Ship.Mode == VesselMode.Physics) Vessels.SwitchToRails(Ship);
        Vessels.SetRailsOrbit(Ship, OrbitalMechanics.FromStateVectors(state.Position + along * 500,
            state.Velocity - along * 2000, Ship.Parent.GravitationalParameter, Clock.CurrentSeconds));
        Vessels.SwitchToPhysics(Ship);
        return true;
    }
}
