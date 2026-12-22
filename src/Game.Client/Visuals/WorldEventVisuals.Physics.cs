using System;

namespace Game.Client.Visuals;

/// <summary>How big, how hot and how far: the rules of thumb behind what universe events look like. SI units throughout.</summary>
internal static class EventPhysics
{
    internal const double KilotonJoules = 4.184e12, SoundSpeed = 340, GroundWaveSpeed = 5500;

    /// <summary>Spread along the orbit of dust shed by one fragment.
    /// Inner grains overtake outer ones, so every cloud is drawn out into an arc and at last a full circle.</summary>
    internal static double ShearedSpread(double initial, double relativeRadialSpread, double meanMotion, double age) => initial
        + 1.5 * meanMotion * relativeRadialSpread * Math.Max(0, age);

    /// <summary>0 for fresh rubble to 1 for a ring whose clouds have long since overlapped.</summary>
    internal static double Settled(double angleSpread) { double x = Math.Clamp((angleSpread - .25) / 2.6, 0, 1); return x * x * (3 - 2 * x); }

    /// <summary>Way gone, 0..1, of something that settles over about <paramref name="seconds"/>.</summary>
    internal static double Dispersal(double age, double seconds) => age <= 0 ? 0 : 1 - Math.Exp(-age / seconds);

    /// <summary>
    /// Where a fragment is shown while it streams away from the moon that broke up. The simulation puts fragments on their
    /// final orbits at once; the eye needs to see them leave. Each is held back by the lead it had at birth and falls to its
    /// own orbit, those with the longest way to go first, which draws the cloud out into a spiral arm that closes into the ring.
    /// </summary>
    /// <param name="angle">Its true angle now.</param>
    /// <param name="lead">Its true angle at birth less the moon's, whole turns included: positive inside the moon's orbit, negative outside.</param>
    /// <returns>Shown angle and radius; both converge on the truth.</returns>
    internal static (double Angle, double Radius) Stream(double angle, double lead, double radius, double moonRadius, double age, double seconds)
    {
        if (age <= 0) return (angle - lead, moonRadius); double x = age / seconds, eager = .35 + 1.3 * Math.Abs(lead) / (2 * Math.PI);
        return (angle - lead * Math.Exp(-x * .30), radius + (moonRadius - radius) * Math.Exp(-x * eager));
    }

    /// <summary>The lead for <see cref="Stream"/>: inner orbits run ahead, outer ones fall behind.</summary>
    internal static double Lead(double angle, double moonAngle, bool inside)
    { double d = (angle - moonAngle) % (2 * Math.PI); if (d < 0) d += 2 * Math.PI; return inside ? d : d - 2 * Math.PI; }

    /// <summary>Energy behind a crater, from the same quarter-power law that dug it.</summary>
    internal static double ImpactEnergy(double craterRadius, double gravity) => Math.Pow(craterRadius / .1, 4) * gravity;

    /// <summary>Largest radius of the fireball: Glasstone's scaling, stretched for ground bursts far beyond bomb size.</summary>
    internal static double FireballRadius(double energy) => Math.Min(14000, 55 * Math.Pow(energy / KilotonJoules, .4));

    /// <summary>Light given off by an explosion in air, 1 at the height of its second, long pulse. The first, a tenth of a second long, is choked by the
    /// shock front it drives; as the front thins the heat behind it shows, swelling for seconds. Glasstone's scaling for both.</summary>
    internal static double ThermalPulse(double energy, double seconds)
    {
        if (seconds < 0) return 0; double peak = BrightestAt(energy), x = seconds / peak; return 3 * Math.Exp(-x / .05) + 2 * x * x / (1 + x * x * x * x);
    }
    internal static double BrightestAt(double energy) => Math.Clamp(.0417 * Math.Pow(energy / KilotonJoules, .44), .2, 6);

    /// <summary>Height at which the cloud stops rising. The thin upper air limits even the largest.</summary>
    internal static double CloudTop(double energy) => Math.Min(45000, 1900 * Math.Pow(energy / KilotonJoules, .25));

    /// <summary>Radius of the blast front: Sedov's strong shock until it has slowed to sound, then sound.</summary>
    internal static double ShockRadius(double energy, double airDensity, double seconds)
    {
        if (seconds <= 0 || airDensity <= 0) return 0; double strength = Math.Pow(energy / airDensity, .2), turn = Math.Pow(.4 * strength / SoundSpeed, 1 / .6);
        return seconds < turn ? strength * Math.Pow(seconds, .4) : strength * Math.Pow(turn, .4) + SoundSpeed * (seconds - turn);
    }

    /// <summary>Seconds until the blast front has come <paramref name="distance"/> metres.</summary>
    internal static double ShockArrival(double energy, double airDensity, double distance)
    {
        double strength = Math.Pow(energy / airDensity, .2), turn = Math.Pow(.4 * strength / SoundSpeed, 1 / .6), reach = strength * Math.Pow(turn, .4);
        return distance < reach ? Math.Pow(distance / strength, 2.5) : turn + (distance - reach) / SoundSpeed;
    }

    /// <summary>Overpressure of the front in pascals, near enough for deciding how hard a camera shakes.</summary>
    internal static double Overpressure(double energy, double distance)
    {
        double z = Math.Max(1, distance) / Math.Cbrt(energy / KilotonJoules); return 6.9e4 * Math.Pow(z / 700, -1.35);
    }

    /// <summary>How hard the ground and air shake an observer, 0..1 or a little more:
    /// the ground wave arrives first and rolls, the blast comes late and kicks.</summary>
    internal static double Tremble(double energy, double airDensity, double distance, double age, bool grounded)
    {
        double shake = 0, wave = age - distance / GroundWaveSpeed;
        if (grounded && wave > 0) shake += .38 * Math.Min(2, Math.Pow(Math.Cbrt(energy / 4e16) * 56000 / Math.Max(3000, distance), .8)) * Math.Min(1,
            wave / .5) * Math.Exp(-wave / 3.2);
        if (airDensity < 1e-4) return shake; double blow = age - ShockArrival(energy, 1.225, distance);
        if (blow > 0) shake += Math.Min(1.4, Math.Sqrt(Overpressure(energy, distance) * airDensity / 1.225 / 11000)) * Math.Min(1,
            blow / .04) * Math.Exp(-blow / 1.1);
        return shake;
    }

    /// <summary>Temperature in kelvin of melt open to the sky: the T⁴ law once the first skin has formed.</summary>
    internal static double CoolingMelt(double seconds, double start = 1900, double skin = 60) => start / Math.Cbrt(1 + Math.Max(0, seconds) / skin);

    /// <summary>Height above the ground of something thrown out at 45 degrees that lands <paramref name="range"/> metres away.</summary>
    internal static double EjectaHeight(double range, double gravity, double seconds)
    {
        double speed = Math.Sqrt(range * gravity) * Math.Sqrt(.5); return Math.Max(0, speed * seconds - .5 * gravity * seconds * seconds);
    }

    /// <summary>Closest a self-gravitating body can come to a heavier one before tides take it apart.</summary>
    internal static double RocheDistance(double radius, double ownMu, double otherMu) => 2.44 * radius * Math.Cbrt(otherMu / ownMu);
}
