using System.Collections.Generic;
using Engine.Sim;

namespace Demo.Common;

/// <summary>Which orbits a flight scene shows: the local-context rule
/// (Phase 11, design record §6, ratified decision 2) — the vessel's
/// current SOI parent when it has an orbit, then that parent's children,
/// document order. The vessel's own conic stays with the caller, which
/// already derives it. Re-call whenever vessel.Parent changes.</summary>
internal static class FlightOrbitContext
{
    public static IReadOnlyList<CelestialBody> BodiesInContext(CelestialBody parent)
    {
        var bodies = new List<CelestialBody>(1 + parent.Children.Count);
        if (parent.Orbit is not null) bodies.Add(parent);
        bodies.AddRange(parent.Children);
        return bodies;
    }
}
