using System;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.World;
using Game.Rendering;

namespace Game.Client.Visuals;

// Two worlds that run into each other, and the one that is left.
internal sealed partial class WorldEventVisuals
{
    private FlightSession? _met;

    /// <summary>Colder than this, new ground is ground like any other, K. It takes six weeks.</summary>
    private const double Set = 480;

    /// <summary>How a world looks that is no longer as the system describes it, or null.</summary>
    internal PlanetAppearance? LookOf(CelestialBody body)
    {
        if (_met is not { } session || session.Bodies.Collisions.Count == 0) return null; if (Meetings.LastOf(session, body.Name) is not { } m) return null;
        var world = m.Of(body.Name)!; return world.Looks.Length > 0 ? m.LookOf(world, session.Clock.CurrentSeconds - m.Contact) : body.Remade ? Meetings.Remade(session.Content, world.Look, body.Name) : null;
    }

    /// <summary>Draws a world while what the simulation has already done to it is still going on for the eye.</summary>
    /// <returns>False if it is to be drawn like any other.</returns>
    internal bool DrawMet(FlightSession session, CelestialBody body, in Vec3d eye, double time)
    {
        if (session.Bodies.Collisions.Count == 0 || Meetings.LastOf(session, body.Name) is not { } m) return false;
        var world = m.Of(body.Name)!; bool larger = ReferenceEquals(world, m.Larger); var film = m.Film; double age = Math.Max(0, time - m.Contact), kelvin = MoltenGround.Temperature(age); bool basin = larger && film.Basin && m.Collision.CraterRadius > 0;
        if (!world.Melts && !basin || kelvin < Set && age > film.Renewed) return false;
        var renderer = services.Renderer; Vec3d at = body.AbsolutePosition(time); QuatD now = body.Rotation?.OrientationAt(time) ?? QuatD.Identity; var look = m.LookOf(world, age);
        world.New = BodyGround.Of(body, look, body.Remade ? null : session.World, world.New); var fresh = new PlanetInstance(body.Name, at, now, body.Radius, look) { Ground = world.New };
        if (age >= film.Renewed || world.Before is not { } was) { renderer.DrawPlanet(fresh); if (world.Melts || age < film.Healed) renderer.DrawMolten(Melt(QuatD.Identity, 0)); return true; }

        // The old ground, until the fire has gone all the way round. It is drawn where it was, and eased over to where it is. For somebody who stands
        // on it, whom the simulation has already set down on the new ground, it lies under their feet.
        Vec3d local = eye - at, up = local.Normalized(), below = now.Conjugate().Rotate(up); double near = 1 - Smooth((local.Length - body.Radius - 4000) / 60000), grown = body.Radius - was.Radius;
        double lift = near > 0 ? body.SurfaceRadiusAt(below) - was.SurfaceRadiusAt(world.Turn.Conjugate().Rotate(below)) : 0; if (basin) lift = 0;
        Vec3d centre = at + up * (lift * near) - (larger ? m.Behind(age) * (1 - near) : Vec3d.Zero);
        world.Old ??= BodyGround.Before(was, world.Look, session.World, basin ? body.Craters : null);
        renderer.DrawPlanet(new(body.Name, centre, now * world.Turn, was.Radius, world.Look) { Ground = world.Old }); renderer.DrawMolten(Melt(world.Turn, grown * (1 - near) * Smooth(age / film.Renewed)));
        if (world.Melts) renderer.Await(fresh); if (larger && film.Sinks && age < film.Sinking) DrawLesser(session, m, centre, age); return true;

        MoltenWorld Melt(in QuatD turn, double swell)
        {
            var melt = (film.Sinks ? film.Larger(age, turn) : film.Grazed(age, larger, Other(), turn)) with { Swell = swell }; if (!basin || age >= film.Renewed || body.Craters.Count == 0) return melt;
            var hole = body.Craters[^1]; return melt with { Dent = hole.DepthMeters * Smooth(age / film.Renewed * 1.1), DentAngle = hole.RadiusMeters / body.Radius * .6 };   // the hole opens before it is there
        }
        Vec3d Other() { foreach (var b in _chronicle.Bodies) if (b.Name == (larger ? m.Smaller : m.Larger).Name) return b.AbsolutePosition(time) - at; return Vec3d.Zero; }
    }

    /// <summary>The smaller world on its way under. The simulation has already done with it.</summary>
    private void DrawLesser(FlightSession session, Meeting m, in Vec3d centre, double age)
    {
        if (m.Smaller.Before is not { } was) return; var (middle, squash) = m.Film.Smaller(age); m.Smaller.Old ??= BodyGround.Before(was, m.Smaller.Look, session.World, null);
        services.Renderer.DrawPlanet(new(was.Name, centre + middle, was.Rotation?.OrientationAt(m.Contact) ?? QuatD.Identity, was.Radius, m.Smaller.Look) { Ground = m.Smaller.Old });
        services.Renderer.DrawMolten(m.Film.Lesser(age, m.Smaller.Site)); services.Renderer.DrawTidalStress(new(was.Name, m.Film.Over(age), 0, (float)-squash));
    }

    /// <summary>What flies up from between them.</summary>
    private void DrawMeetings(FlightSession session, double now)
    {
        foreach (var m in Meetings.Of(session))
        {
            double age = now - m.Contact; if (age < 0 || age > m.Film.Settled || !m.Film.Sinks || _chronicle.Find(m.Larger.Name) is null) continue;
            services.Renderer.DrawCurtain(m.Film.Curtain(age), m.Film.Sheets);
        }
    }
}
