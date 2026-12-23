using System;
using System.Linq;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Rendering;

namespace Game.Client.Flight;

/// <summary>The suns of a system, as the renderer wants to have them.</summary>
internal static class SceneSuns
{
    /// <summary>What a camera in a system sees by.</summary>
    /// <param name="ceiling">How far exposure may open in the dark.</param>
    internal static SceneView View(in CameraState camera, StarSystem system, double time, Func<CelestialBody, PlanetAppearance> look, float ceiling = 12)
    {
        var sun = system.SunOver(camera.WorldPosition, time); var view = new SceneView(camera, sun.AbsolutePosition(time), sun.Radius, time, ExposureCeiling: ceiling);
        // One sun of which nothing in particular is said is what the renderer takes for granted.
        return system.Suns.Count < 2 && sun.Luminosity == 1 && look(sun).Star is null ? view
            : view with { Suns = [.. system.Suns.Select(s => new SunView(s.AbsolutePosition(time), s.Radius, s.Luminosity, look(s).Star?.Light ?? System.Numerics.Vector3.One))] };
    }
}
