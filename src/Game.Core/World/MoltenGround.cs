using System;
using Engine.Sim;

namespace Game.Core.World;

/// <summary>How a world that has melted all over cools down again. The rules and what is seen of it share these, so that ground that looks hot is hot.</summary>
/// <remarks>It starts at the 2300 K at which vapour of rock shines (Lock and others, "The origin of the Moon within a terrestrial synestia", Journal of
/// Geophysical Research: Planets 123 (2018) 910, section 2.3), and loses by radiation what a crust of <see cref="Crust"/> metres holds. See PRECISION §91.</remarks>
public static class MoltenGround
{
    public const double Fresh = 2300, Cold = 290, Radiation = 5.670374e-8;
    /// <summary>Depth of rock that cools as one, m. What lies below stays hot for ages, but under a lid.</summary>
    public const double Crust = 20;
    /// <summary>Seconds in which its temperature falls by a fifth, for rock of 3000 kg/m³ and 1200 J/kg/K.</summary>
    public const double Pace = 3000 * 1200 * Crust / (3 * Radiation * Fresh * Fresh * Fresh);
    /// <summary>Speed at which the front runs round the globe, m/s.</summary>
    public const double Front = BlastPhysics.GroundWaveSpeed;

    /// <summary>Temperature of the ground so long after it melted, K. Dull red at 800; it stops shining at all below 700.</summary>
    public static double Temperature(double seconds) => seconds < 0 ? Cold : Math.Max(Cold, Fresh * Math.Pow(1 + seconds / Pace, -1.0 / 3));
    /// <summary>When it has cooled down to a temperature, s.</summary>
    public static double Until(double temperature) => Pace * (Math.Pow(Fresh / temperature, 3) - 1);

    /// <summary>Angle from where it was struck to which the fire has come, rad. It runs over the old ground: the new world is a little larger.</summary>
    public static double Reach(WorldCollision c, string world, double seconds) { ArgumentNullException.ThrowIfNull(c); return Front * seconds / (world == c.Larger ? c.OldRadius : c.OldFarRadius); }

    /// <summary>The collision that melted a world last, or null if the ground is what it always was.</summary>
    public static WorldCollision? Of(BodyStateController bodies, CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(bodies); ArgumentNullException.ThrowIfNull(body); if (!body.Remade) return null;
        for (int i = bodies.Collisions.Count - 1; i >= 0; i--) if (bodies.Collisions[i] is var c && (c.NewGround && c.Larger == body.Name || c.FarNewGround && c.Smaller == body.Name)) return c;
        return null;
    }
}
