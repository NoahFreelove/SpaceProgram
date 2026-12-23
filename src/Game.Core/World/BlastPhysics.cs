using System;

namespace Game.Core.World;

/// <summary>What an impact does to its surroundings, by its energy and by distance. SI units throughout. Both the rules and
/// what is seen and heard use these, so that the thunder and the blow arrive together.</summary>
/// <remarks>Pressure, heat, shaking and thrown rock follow Collins, Melosh and Marcus, "Earth Impact Effects Program",
/// Meteoritics and Planetary Science 40 (2005) 817; the numbers in brackets are their equations. See PRECISION §90.</remarks>
public static class BlastPhysics
{
    public const double KilotonJoules = 4.184e12, SoundSpeed = 340, GroundWaveSpeed = 5500, SeaLevelPressure = 101325, SeaLevelDensity = 1.225;
    /// <summary>Part of the energy that leaves as light, for an impact (their η).</summary>
    public const double LuminousPart = 3e-3;

    /// <summary>Energy behind a crater, from the same quarter-power law that dug it.</summary>
    public static double ImpactEnergy(double craterRadius, double gravity) => Math.Pow(craterRadius / .1, 4) * gravity;

    /// <summary>Largest radius of the fireball: Glasstone's scaling, stretched for ground bursts far beyond bomb size.</summary>
    public static double FireballRadius(double energy) => Math.Min(14000, 55 * Math.Pow(energy / KilotonJoules, .4));
    /// <summary>Seconds until a fireball is at its brightest.</summary>
    public static double BrightestAt(double energy) => Math.Clamp(.0417 * Math.Pow(energy / KilotonJoules, .44), .2, 6);

    /// <summary>Seconds until the blast front has come a distance: Sedov's strong shock until it has slowed to sound, then sound.</summary>
    public static double ShockArrival(double energy, double airDensity, double distance)
    {
        double strength = Math.Pow(energy / airDensity, .2), turn = Math.Pow(.4 * strength / SoundSpeed, 1 / .6), reach = strength * Math.Pow(turn, .4);
        return distance < reach ? Math.Pow(distance / strength, 2.5) : turn + (distance - reach) / SoundSpeed;
    }

    /// <summary>Pressure of the front above that of the air it runs through, Pa (54, 57). In thinner air it is weaker, and carries further
    /// for its strength: Sachs's scaling.</summary>
    /// <param name="air">Pressure of the air there, atmospheres.</param>
    public static double Overpressure(double energy, double distance, double air = 1)
    {
        if (air <= 0) return 0; double scaled = Math.Max(1, distance) * Math.Cbrt(air / (energy / KilotonJoules));
        return air * 75000 * 290 / (4 * scaled) * (1 + 3 * Math.Pow(290 / scaled, 1.3));
    }
    /// <summary>Distance inside which the front is at least this strong. The front always weakens with distance.</summary>
    public static double ReachOf(double energy, double pressure)
    {
        double near = 1, far = 1e9; if (Overpressure(energy, near) <= pressure) return 0;
        for (int i = 0; i < 100; i++) { double middle = Math.Sqrt(near * far); if (Overpressure(energy, middle) > pressure) near = middle; else far = middle; }
        return near;
    }
    /// <summary>Dynamic pressure of the wind behind a front, Pa: the shock relations of a gas like air.</summary>
    /// <param name="ambient">Pressure of the air before it came, Pa.</param>
    public static double Wind(double overpressure, double ambient) => ambient <= 0 ? 0 : 2.5 * overpressure * overpressure / (7 * ambient + overpressure);
    /// <summary>Speed of that wind, m/s (59).</summary>
    public static double WindSpeed(double overpressure, double ambient) => ambient <= 0 ? 0 : 5 * overpressure / (7 * ambient) * SoundSpeed / Math.Sqrt(1 + 6 * overpressure / (7 * ambient));
    /// <summary>Seconds the push lasts. Bigger blasts push longer in the same measure as they reach further.</summary>
    public static double PushSeconds(double energy) => .35 * Math.Cbrt(energy / KilotonJoules);

    /// <summary>Heat that falls on a square metre facing the fireball, J/m² (34).</summary>
    public static double Heat(double energy, double distance) => LuminousPart * energy / (2 * Math.PI * distance * distance);
    /// <summary>Seconds the heat takes to arrive, from the time the fireball needs to shine away what it has at 3000 K (35).</summary>
    public static double HeatSeconds(double energy)
    { double radius = .002 * Math.Cbrt(energy); return Math.Max(.05, LuminousPart * energy / (2 * Math.PI * radius * radius * 5.670374e-8 * 8.1e13)); }

    /// <summary>Magnitude of the tremor (40).</summary>
    public static double Magnitude(double energy) => .67 * Math.Log10(Math.Max(1, energy)) - 5.87;
    /// <summary>Speed at which the ground moves to and fro, m/s: the magnitude as felt at a distance (41), and what an intensity means in
    /// speed after Wald and others (1999).</summary>
    public static double GroundSpeed(double energy, double distance)
    {
        double km = distance / 1000, felt = Magnitude(energy) - (km < 60 ? .0238 * km : .0048 * km + 1.1644), intensity = 1.33 * felt - .6;
        return Math.Pow(10, (intensity - 2.35) / 3.47) / 100;
    }

    /// <summary>Depth of the thrown rock that comes down at a distance from the middle of a crater, metres (47).</summary>
    public static double EjectaDepth(double craterRadius, double distance)
    { double across = 2 * craterRadius; return across * across * across * across / (112 * distance * distance * distance); }
    /// <summary>How far it flies. Air like that at sea level stops it at the edge of the fireball, which clears the way that far; thin air
    /// further out in proportion, and none at all never.</summary>
    /// <param name="air">Pressure of the air on the ground, atmospheres.</param>
    public static double EjectaReach(double craterRadius, double energy, double air) => air <= 0 ? double.PositiveInfinity : Math.Max(2.5 * craterRadius, .002 * Math.Cbrt(energy)) / Math.Min(1, air);
    /// <summary>Speed at which rock thrown out at 45 degrees leaves, and comes down again, a distance away. Flat ground; good to a quarter of the way round.</summary>
    public static double EjectaSpeed(double gravity, double distance) => Math.Sqrt(gravity * distance);
    /// <summary>Seconds such a throw takes.</summary>
    public static double EjectaSeconds(double gravity, double distance) => Math.Sqrt(2 * distance / gravity);
}
