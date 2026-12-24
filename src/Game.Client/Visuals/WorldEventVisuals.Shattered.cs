using System;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Visuals;

// Two worlds that meet so fast that neither is left. The simulation has their pieces on their way at once; the eye has to see the worlds
// go into each other, break up, and become those pieces.
internal sealed partial class WorldEventVisuals
{
    /// <summary>Blocks of rock that a broken world is seen to consist of.</summary>
    private const int Blocks = 460;

    /// <summary>Rock that nobody has seen before: dark, as from below.</summary>
    private static readonly System.Numerics.Vector3 Rubble = new(.075f, .064f, .057f);

    private void DrawShattered(FlightSession session, Meeting m, double now, double age)
    {
        var film = m.Film; if (age > 6 * 3600 || m.Middle(now) is not { } middle) return; double u = age / film.Through, light = film.Radius * 1.2;
        Vec3d apart = film.Passing(age), one = middle - apart * m.Share, two = middle + apart * (1 - m.Share), touch = one + film.Normal * film.Radius;
        double first = Smooth((age + .15) / .5) * Math.Exp(-age / (.35 * film.Through)), burst = Smooth((u - .55) / .4) * Math.Exp(-Math.Max(0, u - 1.02) / .22);
        Flash(touch, film.FarRadius * (.35 + .5 * Smooth(u)), first); Flash(middle, light * (.45 + .5 * Math.Min(2, Math.Max(0, u - .6))), .9 * burst);
        if (u < 1) { Breaking(session, m, m.Larger, one, apart, film.Radius, u, age, true); Breaking(session, m, m.Smaller, two, apart * -1, film.FarRadius, u, age, false); return; }
        Pieces(m, one, middle, film.Radius, now, age, 0); Pieces(m, two, middle, film.FarRadius, now, age, Blocks);
        // Vapour, thin as it is, goes on glowing for a minute or two.
        double t = age - film.Through, wide = film.Radius * 2 + film.Fling * .5 * t, warm = Math.Exp(-t / (9 * film.Through)) * Math.Pow(Math.Min(1, 3 * film.Radius / wide), .6); if (warm < .004) return;
        var tint = System.Numerics.Vector3.Lerp(new(1, .30f, .10f), new(1, .72f, .42f), (float)warm); for (int i = 0; i < 3; i++) services.Renderer.DrawSprite(new(middle, (float)(wide * (1 + .8 * i)), new System.Numerics.Vector4(tint, 1) * (float)(.13 * warm / (1 + i))), SpriteBlend.Additive);
    }

    /// <summary>One of the two while it is still a world: melt runs round it from where they touch, and it cracks open all over.</summary>
    private void Breaking(FlightSession session, Meeting m, MetWorld world, in Vec3d at, in Vec3d other, double radius, double u, double age, bool larger)
    {
        if (world.Before is not { } was) return; world.Old ??= BodyGround.Before(was, world.Look, session.World, null);
        services.Renderer.DrawPlanet(new(was.Name, at, was.Rotation?.OrientationAt(m.Contact) ?? QuatD.Identity, was.Radius, world.Look) { Ground = world.Old });
        services.Renderer.DrawMolten(m.Film.Grazed(age, larger, other, QuatD.Identity) with { Front = Math.PI * 1.1 * u + 1e-3 }); var (torn, pull) = larger ? (0, 0) : Torn(was.Radius, was.GravitationalParameter, m.Larger.Before?.GravitationalParameter ?? 0, m.Film.Radius + m.Film.FarRadius);
        Stress(was.Name, at, radius, other.Normalized(), torn + (1 - torn) * Smooth(1.3 * u), pull, m.Contact + age);
    }

    /// <summary>And after that: blocks that still lie as they lay in the world, then take the ways the simulation has laid for its pieces.</summary>
    private void Pieces(Meeting m, in Vec3d at, in Vec3d middle, double radius, double now, double age, int from)
    {
        var film = m.Film; double t = age - film.Through; Vec3d centre = m.Around(now);
        for (int i = from; i < from + Blocks; i++)
        {
            double c = 2 * Hash(i * 11 + 1) - 1, a = Hash(i * 11 + 2) * 2 * Math.PI, s = Math.Sqrt(1 - c * c), size = radius * (.06 + .15 * Math.Pow(Hash(i * 11 + 4), 5)); Vec3d d = new(s * Math.Cos(a), c, s * Math.Sin(a));
            Vec3d begins = at + d * ((radius - .7 * size) * Math.Cbrt(Hash(i * 11 + 3))), ends = centre + m.Way(i, begins - middle, now) + d * (radius * (.4 + t / film.Through * .05)); double way = 1 - Math.Exp(-t / (film.Through * (.9 + 2.2 * Hash(i * 11 + 5))));
            // Small ones are cold first. What lay deep inside is hotter than what was the surface.
            double kelvin = EventPhysics.CoolingMelt(t, 2250 - 500 * Hash(i * 11 + 6), 240 + 9000 * size / radius), ground = size * (.35 + .65 * Math.Exp(-t / 1500));
            services.Renderer.DrawRock(new(begins + (ends - begins) * way, QuatD.FromAxisAngle(d, i + age * (.02 + .10 * Hash(i * 11 + 7)) / (1 + size / radius * 8)), ground, (float)Hash(i * 11 + 8), kelvin > 700 ? (float)kelvin : 0, 1, 1, Rubble));
        }
    }
}
