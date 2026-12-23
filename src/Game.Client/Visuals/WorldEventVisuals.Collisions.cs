using System;
using Engine.Core;
using Engine.Sim;
using Game.Client.Audio;
using Game.Core.Flight;
using Game.Core.World;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>
/// A world that another one has come down on, as it is drawn. The simulation gives it its new ground at once, without a sea; for the eye the old one is
/// there until the fire comes by. Whatever is drawn on it, and the camera over it, has to go by this and not by the body.
/// </summary>
/// <param name="Body">With the ground and the sea that are drawn.</param>
/// <param name="Centre">Its middle as it is drawn, world axes.</param>
/// <param name="Axes">Its axes in those of the world.</param>
/// <param name="Turn">From its axes to those of the body in the simulation.</param>
/// <param name="Lift">Metres by which it is drawn higher for somebody who stands on it.</param>
/// <param name="Fire">How far the melt has come; null when it has set.</param>
/// <param name="Old">Whether this is the ground there was.</param>
internal readonly record struct StruckWorld(CelestialBody Body, PlanetAppearance Look, BodyGround? Ground, Vec3d Centre, QuatD Axes, QuatD Turn, double Lift, MoltenWorld? Fire, bool Old)
{
    /// <summary>In the axes of the ground that is drawn.</summary>
    /// <param name="direction">Unit, fixed to the body in the simulation.</param>
    internal Vec3d Here(in Vec3d direction) => Turn.Conjugate().Rotate(direction);
    /// <summary>Whether there is still water at a place, and no fire yet.</summary>
    internal bool HasWater(in Vec3d here) => Body.SeaLevelAltitude is { } sea && Body.SurfaceRadiusAt(here) <= Body.Radius + sea + .01 && !(Fire is { } f && f.Angle(here) < Math.Min(f.Front, f.Edge));
    /// <summary>From the middle of the body in the simulation to its ground or its calm sea as it is drawn, for an eye near by.</summary>
    internal double SurfaceAt(in Vec3d here) { double height = Body.SurfaceRadiusAt(here) - Body.Radius; return Body.Radius + height + Lift + (Fire is { } f ? f.Lifted(here) + f.Sunk(f.Angle(here), height) : 0); }
}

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
        var world = m.Of(body.Name)!; return world.Looks.Length > 0 ? m.LookOf(world, session.Clock.CurrentSeconds - m.Contact, look => services.Renderer.Prepare(look, body.Radius)) : null;
    }

    /// <summary>How far the eye opens. New ground is as black as soot, and has to look it: seen from above it, the eye stays with the light of day, or black rock would come out grey.</summary>
    internal float Adapted(FlightSession session, in Vec3d eye, double time)
    {
        const float usual = 12; if (session.Bodies.Collisions.Count == 0) return usual; double open = usual;
        foreach (var m in Meetings.Of(session)) foreach (var world in (ReadOnlySpan<MetWorld>)[m.Larger, m.Smaller])
        {
            if (world.Gone || !world.Melts || _chronicle.Find(world.Name) is not { } body || !body.Remade) continue; double age = time - m.Contact; Vec3d local = eye - body.AbsolutePosition(time); double high = local.Length / body.Radius - 1;
            double near = Smooth((high - .05) / .3) * (1 - Smooth((high - 25) / 40)) * Smooth(age / m.Film.Renewed); open = Math.Min(open, usual * Math.Pow(Sooted / usual, near));
            // On the ground by day it is darker than the sky, and stays so. By night the eye may open as far as it likes.
            double standing = (1 - Smooth((high - .05) / .3)) * Smooth(age / m.Film.Renewed); if (standing > 0) open = Math.Min(open, usual * Math.Pow(Standing / usual, standing * EffectLight.Daylight(session, body, local, time)));
        }
        return (float)open;
    }
    private const double Sooted = 1.15, Standing = .9;

    /// <summary>Draws a world while what the simulation has already done to it is still going on for the eye.</summary>
    /// <returns>False if it is to be drawn like any other.</returns>
    internal bool DrawMet(FlightSession session, CelestialBody body, in Vec3d eye, double time)
    {
        if (session.Bodies.Collisions.Count == 0 || Meetings.LastOf(session, body.Name) is not { } m) return false;
        var world = m.Of(body.Name)!; bool larger = ReferenceEquals(world, m.Larger); var film = m.Film; double age = Math.Max(0, time - m.Contact); bool basin = larger && film.Basin && m.Collision.CraterRadius > 0;
        if (basin) DrawBlanket(m, body, body.AbsolutePosition(time), body.Rotation?.OrientationAt(time) ?? QuatD.Identity, age);
        if (StruckNow(session, m, body, eye, time) is not { } shown) return false; var renderer = services.Renderer;
        renderer.DrawPlanet(new(body.Name, shown.Centre, shown.Axes, shown.Body.Radius, shown.Look) { Ground = shown.Ground, Gravity = SeaRide.GravityOf(shown.Body) }); if (shown.Fire is { } fire) renderer.DrawMolten(fire); if (!shown.Old) return true;
        if (world.Melts) { var next = StruckNow(session, m, body, eye, m.Contact + film.Renewed)!.Value; renderer.Await(new(body.Name, body.AbsolutePosition(time), body.Rotation?.OrientationAt(time) ?? QuatD.Identity, body.Radius, next.Look) { Ground = next.Ground }); }
        if (larger && film.Sinks && age < film.Sinking) DrawLesser(session, m, shown.Centre, age); return true;
    }
    /// <summary>A world that has been struck, as it is drawn just now. Null if it is to be drawn like any other.</summary>
    internal StruckWorld? StruckNow(FlightSession session, CelestialBody body, in Vec3d eye, double time) => session.Bodies.Collisions.Count > 0 && Meetings.LastOf(session, body.Name) is { } m ? StruckNow(session, m, body, eye, time) : null;
    private StruckWorld? StruckNow(FlightSession session, Meeting m, CelestialBody body, in Vec3d eye, double time)
    {
        var world = m.Of(body.Name)!; bool larger = ReferenceEquals(world, m.Larger); var film = m.Film; double age = Math.Max(0, time - m.Contact); bool basin = larger && film.Basin && m.Collision.CraterRadius > 0;
        if (!world.Melts && !basin || MoltenGround.Temperature(age) < Set && age > film.Renewed) return null;
        Vec3d at = body.AbsolutePosition(time); QuatD now = body.Rotation?.OrientationAt(time) ?? QuatD.Identity;
        Vec3d local = eye - at, under = now.Conjugate().Rotate(local.Normalized()); double near = 1 - Smooth((local.Length - body.Radius - 4000) / 60000), away = Math.Acos(Math.Clamp(Vec3d.Dot(under, world.Site), -1, 1));
        if (age >= film.Renewed || world.Before is not { } was)
        {
            // The new heights rise out of a smooth sea, just as the old ones went down into it.
            var look = m.LookOf(world, age, l => services.Renderer.Prepare(l, body.Radius)); world.New = BodyGround.Of(body, look, body.Remade ? null : session.World, world.New);
            return new(body, look, world.New, at, now, QuatD.Identity, 0, world.Melts || age < film.Healed ? Held(Slumped(Melt(QuatD.Identity, 0), 1 - Smooth((age - film.Renewed) / 900)), away, near > 0 ? body.SurfaceRadiusAt(under) - body.Radius : 0) : null, false);
        }

        // The old ground, until the fire has gone all the way round. It is drawn where it was, and eased over to where it is. For somebody who stands
        // on it, whom the simulation has already set down on the new ground, it lies under their feet. Nor do they feel it swell: it is the horizon that moves.
        var melt = Slumped(Melt(world.Turn, (body.Radius - was.Radius) * (1 - near) * Smooth(age / film.Renewed)), Smooth(age / film.Renewed));
        // What stands there is gone when the fire comes by; from then on only the eye itself is left.
        Vec3d below = Footing(session, body, now, world.Turn, local, time); double off = Math.Acos(Math.Clamp(Vec3d.Dot(below, world.Site), -1, 1)); if (world.Melts && off < melt.Front) (below, off) = (under, away);
        double old = near > 0 ? was.SurfaceRadiusAt(world.Turn.Conjugate().Rotate(below)) : 0, lift = near > 0 && !basin ? body.SurfaceRadiusAt(below) - old : 0; melt = Held(melt, off, old - was.Radius);
        world.Old ??= BodyGround.Before(was, world.Look, session.World, basin ? body.Craters : null);
        return new(was, world.Look, world.Old, at + now.Rotate(below) * (lift * near) - (larger ? m.Behind(age) * (1 - near) : Vec3d.Zero), now * world.Turn, world.Turn, lift * near, melt, true);

        MoltenWorld Melt(in QuatD turn, double swell)
        {
            var melt = (film.Sinks ? film.Larger(age, turn) : film.Grazed(age, larger, Other(), turn)) with { Swell = swell }; if (!basin || age >= film.Renewed || body.Craters.Count == 0) return melt;
            var hole = body.Craters[^1]; return melt with { Dent = hole.DepthMeters * Smooth(age / film.Renewed * 1.1), DentAngle = hole.RadiusMeters / body.Radius * .6 };   // the hole opens before it is there
        }
        MoltenWorld Slumped(in MoltenWorld melt, double share) { if (!world.Melts || share <= 0) return melt; var (middle, relief) = world.Slumps(body); return melt with { Slump = share, Middle = middle, Relief = relief }; }
        MoltenWorld Held(in MoltenWorld melt, double angle, double height) => near > 0 ? melt with { Level = near * (melt.Raised(angle) + melt.Sunk(angle, height)) } : melt;
        Vec3d Other() { foreach (var b in _chronicle.Bodies) if (b.Name == (larger ? m.Smaller : m.Larger).Name) return b.AbsolutePosition(time) - at; return Vec3d.Zero; }
    }

    /// <summary>The place on which the eye relies: under a craft that stands close by, at a launch site, or else straight below. Fixed to the ground there is now.</summary>
    private static Vec3d Footing(FlightSession session, CelestialBody body, in QuatD now, in QuatD turn, in Vec3d here, double time)
    {
        const double close = 30_000; var craft = session.Vessel; if (ReferenceEquals(craft.Parent, body) && craft.Mode == VesselMode.Landed && craft.ParentRelativeState(time).Position is var there && (there - here).Length < close) return now.Conjugate().Rotate(there.Normalized());
        foreach (var site in session.World.LaunchSites.Each()) { Vec3d up = turn.Rotate(site.BodyFixedDirection); if (site.Body == body.Name && (now.Rotate(up) * body.Radius - here).Length < close) return up; } return now.Conjugate().Rotate(here.Normalized());
    }

    /// <summary>What came down again round a basin: a dark blanket, and rays from it half round the world.</summary>
    private void DrawBlanket(Meeting m, CelestialBody body, in Vec3d at, in QuatD now, double age)
    {
        double rim = m.Collision.CraterRadius, pull = body.GravitationalParameter / (body.Radius * body.Radius), hot = 1 - Smooth((1350 - MoltenGround.Temperature(age)) / 500); Vec3d up = now.Rotate(m.Larger.Site).Normalized(), along = m.Film.Onward - up * Vec3d.Dot(m.Film.Onward, up);
        services.Renderer.DrawScar(new(at + up * body.Radius, up, along.LengthSquared < 1e-6 ? Vec3d.Cross(up, Math.Abs(up.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized() : along.Normalized(), rim, 0, (float)Smooth((age - .5 * m.Film.Renewed) / m.Film.Renewed), (float)Math.Min(12, 1 + .27 * pull * age * age / rim), (float)(.35 + .65 * Math.Exp(-age / 4e6)), m.Film.Seed, (float)(.84 * hot)));
    }

    /// <summary>The smaller world on its way under. The simulation has already done with it.</summary>
    private void DrawLesser(FlightSession session, Meeting m, in Vec3d centre, double age)
    {
        if (m.Smaller.Before is not { } was) return; var (middle, squash) = m.Film.Smaller(age); m.Smaller.Old ??= BodyGround.Before(was, m.Smaller.Look, session.World, null);
        services.Renderer.DrawPlanet(new(was.Name, centre + middle, was.Rotation?.OrientationAt(m.Contact) ?? QuatD.Identity, was.Radius, m.Smaller.Look) { Ground = m.Smaller.Old });
        services.Renderer.DrawMolten(m.Film.Lesser(age, m.Smaller.Site)); var (damage, pull) = Torn(was.Radius, was.GravitationalParameter, m.Larger.Before?.GravitationalParameter ?? 0, m.Film.Radius + m.Film.FarRadius); double fades = 1 - Smooth(age / Math.Min(.8 * m.Film.Sinking, Math.PI * was.Radius / MoltenGround.Front) * 1.6 - .6);   // until the melt has run round it
        Stress(was.Name, centre + middle, was.Radius, m.Film.Over(age), damage * fades, pull * fades - squash, m.Contact + age);
    }

    /// <summary>How far the pull of the larger world has torn the smaller one open, and by how much it has drawn it out. It could not hold itself together so close for long; it does not have long.</summary>
    private static (double Damage, double Pull) Torn(double radius, double mu, double larger, double distance)
    {
        double roche = EventPhysics.RocheDistance(radius, mu, larger); return distance > 1.9 * roche ? (0, 0) : (TidalDamage(distance, distance, roche, -1), Math.Min(.03, .02 * Math.Pow(roche / distance, 3)));
    }
    private void DrawTorn(in ComingCollision next, double now)
    {
        Vec3d to = next.Larger.AbsolutePosition(now) - next.Smaller.AbsolutePosition(now); var (damage, pull) = Torn(next.Smaller.Radius, next.Smaller.GravitationalParameter, next.Larger.GravitationalParameter, to.Length); if (damage > 0) Stress(next.Smaller, to.Normalized(), damage, pull, now);
    }

    /// <summary>What flies up from between them, and the flash before anything flies.</summary>
    private void DrawMeetings(FlightSession session, double now, bool map)
    {
        if (session.ComingCollision is { } next && next.TimeSeconds - now is > 0 and var left) { DrawTorn(next, now); if (left < 60) DrawSqueezed(next, now); }
        foreach (var m in Meetings.Of(session))
        {
            double age = now - m.Contact; if (age >= 0 && m.Collision.LargerIsGone && !map) DrawShattered(session, m, now, age); if (age >= 0 && !map) Ember(m, age, now); if (age < 0 || age > m.Film.Settled || _chronicle.Find(m.Larger.Name) is not { } larger) continue; Vec3d centre = larger.AbsolutePosition(now) - m.Behind(age);
            if (m.Film.Sinks) services.Renderer.DrawCurtain(m.Film.Curtain(age, m.Larger.Look), m.Film.Sheets); double size = Math.Min(m.Film.FarRadius, m.Film.Radius) * (m.Film.Basin ? .55 : 1);
            if (!map) Engulf(m, centre, age);
            // It comes on in half a second and is gone in a minute; by then the ground itself shines.
            double strength = Smooth((age + .15) / .6) * (.7 * Math.Exp(-age / (m.Film.Sinking * .06)) + .3 * Math.Exp(-age / (m.Film.Sinking * .22)));
            Line(centre, m.Film.Over(age), m.Film.Radius, m.Film.Rim(age), size * (.13 + .27 * Smooth(age / (.3 * m.Film.Sinking))), strength);
            double grand = Math.Min(1, 12 * m.Film.FarRadius / m.Film.Radius); if (m.Film.Sinks) Dawn(centre, m.Film.Over(age), m.Film.Radius, grand * Smooth((age + .15) / .6) * Math.Exp(-age / (.05 * m.Film.Sinking)), grand * Smooth(age / 4) * (1 - Smooth((age - .5 * m.Film.Renewed) / (.5 * m.Film.Renewed))));
        }
    }

    /// <summary>Air that is caught between two worlds has nowhere to go. It is as hot as in front of a falling rock, a few seconds before they touch.</summary>
    private void DrawSqueezed(in ComingCollision next, double now)
    {
        if (next.Larger.Atmosphere is not { } air) return; Vec3d one = next.Larger.AbsolutePosition(now), to = next.Smaller.AbsolutePosition(now) - one; double distance = to.Length, gap = distance - next.Larger.Radius - next.Smaller.Radius; if (gap > air.TopAltitude * .5) return;
        double strength = Math.Pow(1 - Math.Max(0, gap) / (air.TopAltitude * .5), 5); Flash(one + to * ((next.Larger.Radius + gap / 2) / distance), next.Smaller.Radius * .10, strength * .35 * Smooth(next.Speed / 1500));
    }

    private Vec3d _ahead;
    /// <summary>For an eye that stays where the other world comes down there is nothing but light, until there is ground again.</summary>
    private void Engulf(Meeting m, in Vec3d centre, double age)
    {
        if (!m.Film.Sinks || age > m.Film.Renewed + 8) return; Vec3d eye = _eye - centre; double wide = Math.Max(m.Film.Rim(age), .5 * m.Film.FarRadius / m.Film.Radius) * 1.1, angle = Math.Acos(Math.Clamp(Vec3d.Dot(eye.Normalized(), m.Film.Over(age)), -1, 1));
        double all = Smooth((wide - angle) / (.12 * wide)) * (1 - Smooth((eye.Length - m.Film.Radius * 1.04) / (.03 * m.Film.Radius))) * Smooth(age / .4) * (1 - Smooth((age - m.Film.Renewed) / 8)); if (all < .004) return;
        for (int i = 0; i < 3; i++) services.Renderer.DrawSprite(new(_eye + _ahead * (1.5 + .1 * i), 9, new System.Numerics.Vector4(1, .93f, .80f, 1) * (float)(12 * all)), SpriteBlend.Additive);
    }

    /// <summary>Light along the line on which two worlds touch, or as much of it as faces the eye.</summary>
    private void Line(in Vec3d centre, in Vec3d over, double radius, double rim, double size, double strength)
    {
        if (strength < .002) return; Vec3d to = (_eye - centre).Normalized(), here = to - over * Vec3d.Dot(to, over); here = here.LengthSquared < 1e-6 ? Vec3d.Cross(over, Vec3d.UnitY).Normalized() : here.Normalized(); Vec3d side = Vec3d.Cross(over, here);
        const int points = 9; double wide = Math.Min(1, rim * radius / Math.Max(1, size)); Flash(centre + (over * Math.Cos(rim) + here * Math.Sin(rim)) * (radius * 1.004), size, strength, true);
        for (int i = 0; i < points; i++)
        {
            double a = (i - (points - 1) / 2) * (Math.PI / points); if (a == 0) continue; Vec3d out_ = here * Math.Cos(a) + side * Math.Sin(a);
            Flash(centre + (over * Math.Cos(rim) + out_ * Math.Sin(rim)) * (radius * 1.004), size * (.7 + .3 * Math.Cos(a)), strength * wide * .5 * Math.Cos(a), false);
        }
    }

    /// <summary>For somebody on the ground of the larger world: a glow over the horizon, there where it happens.</summary>
    private void Dawn(in Vec3d centre, in Vec3d over, double radius, double flash, double fire)
    {
        Vec3d eye = _eye - centre; double high = eye.Length - radius, low = 1 - Smooth((high - 20000) / 120000); if (low * (flash + fire) < .002) return;
        // The first point above it that can be seen past the curve of the ground.
        double angle = Math.Acos(Math.Clamp(Vec3d.Dot(eye.Normalized(), over), -1, 1)), hidden = Math.Max(0, angle - Math.Acos(Math.Min(1, radius / eye.Length))), up = hidden < 1.45 ? radius / Math.Cos(hidden) : 1e12; double seen = Math.Exp(-(up / radius - 1) / .5) * low * Smooth(hidden / .08); if (seen * (flash + fire) < .002) return; var tint = System.Numerics.Vector3.Lerp(new(1, .55f, .26f), new(1, .93f, .82f), (float)(flash / (flash + fire))); double power = seen * (4 * flash + fire);
        Vec3d at = centre + over * (up + radius * .02), front = _eye + (at - _eye) * .5; double far = (at - _eye).Length, size = far * .5; var renderer = services.Renderer;
        Halo(.45, 4.5); Halo(1.2, 1.5); Halo(2.8, .40);
        renderer.DrawFlash(at, tint * (float)(power * 2.5 * Math.Pow(far / 1000, 2)), radius * .05); renderer.DrawGlare(at, tint * (float)(4 * power), (float)(far * 2.4));
        void Halo(double wide, double bright) => renderer.DrawSprite(new(front, (float)(size * wide), new System.Numerics.Vector4(tint, 1) * (float)(bright * power)), SpriteBlend.Additive);
    }

    private const double Far = 1e8;
    private void Flash(in Vec3d at, double size, double strength, bool first = true)
    {
        if (strength < .002) return; var renderer = services.Renderer; Vec3d toEye = _eye - at; double away = toEye.Length, pixels = 30 - 14 * Smooth(Math.Log10(Math.Max(1, away / Far)) / 2); Vec3d front = at + toEye * Math.Min(.5, size * 1.6 / Math.Max(1, away));
        // From another world it is a star that flares up. Drawn that far out it would be lost, so it is drawn closer and smaller.
        if (away > Far) { double less = Far / away; front = _eye + (front - _eye) * less; size *= less; }
        // Bright in the middle and wide at the edge, like any light that is too strong for the eye.
        Halo(1, 16, new(1, .96f, .88f)); Halo(2.6, 3.2, new(1, .86f, .64f)); Halo(7, .55, new(1, .70f, .40f)); if (!first) return;
        renderer.DrawSprite(new(front, (float)Math.Max(size * 14, (front - _eye).Length * 5e-4), new System.Numerics.Vector4(1, .86f, .66f, 1) * (float)(2.2 * strength), (float)(pixels * Math.Sqrt(strength)), 0, SpriteShape.Flare), SpriteBlend.Additive);
        renderer.DrawGlare(front, new System.Numerics.Vector3(1, .88f, .72f) * (float)(14 * strength), (float)(size * 22)); renderer.DrawFlash(front, new System.Numerics.Vector3(1, .93f, .82f) * (float)(strength * 40 * Math.Pow(size / 1000, 2)), size * .5);
        void Halo(double wide, double bright, System.Numerics.Vector3 tint) => renderer.DrawSprite(new(front, (float)(size * wide), new System.Numerics.Vector4(tint, 1) * (float)(bright * strength)), SpriteBlend.Additive);
    }

    /// <summary>A molten world gives thousands of times the light that clouds and seas throw back. From another one it stays the brightest star of the evening for days, and turns from white to amber.</summary>
    private void Ember(Meeting m, double age, double now)
    {
        double kelvin = MoltenGround.Temperature(age); if (kelvin < 700) return;
        foreach (var world in (ReadOnlySpan<MetWorld>)[m.Larger, m.Smaller])
        {
            if (!world.Melts || _chronicle.Find(world.Name) is not { } body) continue; Vec3d at = body.AbsolutePosition(now), to = _eye - at; double away = to.Length, far = Smooth((away / body.Radius - 400) / 1600); if (far <= 0) continue;
            float hot = (float)Smooth((kelvin - 700) / 1600), strength = (float)(far * Smooth(age / m.Film.Renewed) * (.10 + .50 * hot)), pixels = (float)(17 - 5 * Smooth(Math.Log10(away / Far) / 2)); Vec3d front = _eye - to * Math.Min(1, Far / away);
            var tint = System.Numerics.Vector3.Lerp(new(1, .46f, .18f), new(1, .74f, .46f), hot); services.Renderer.DrawSprite(new(front, (float)((front - _eye).Length * 4e-4), new System.Numerics.Vector4(tint, 1) * (3 * strength), pixels * MathF.Sqrt(strength + .1f), 0, SpriteShape.Flare), SpriteBlend.Additive);
        }
    }

    // ---- what is felt and heard ---------------------------------------------

    /// <summary>Speed of a tremor through rock, m/s. It is ahead of the fire.</summary>
    private const double Tremor = 8000;

    /// <summary>When the ground begins to shake at a place on a struck world, when it is worst, and how bad it gets; nothing off it.</summary>
    private static (double Begins, double Worst, double Force)? Quake(Meeting m, CelestialBody body, in Vec3d place, double now)
    {
        if (body.Name != m.Larger.Name && (m.Film.Sinks || body.Name != m.Smaller.Name)) return null; bool larger = body.Name == m.Larger.Name; Vec3d local = place - body.AbsolutePosition(now); if (local.Length > body.Radius * 1.05) return null;
        double angle = Math.Acos(Math.Clamp(Vec3d.Dot(body.Rotation?.ToBodyFixed(local, now).Normalized() ?? local.Normalized(), larger ? m.Larger.Site : m.Smaller.Site), -1, 1)), way = angle * body.Radius;
        bool melts = larger ? m.Larger.Melts : m.Smaller.Melts; return (way / Tremor, melts ? way / MoltenGround.Front : way / Tremor + 6, melts ? 1 : Math.Clamp(4 * m.Collision.CraterRadius / Math.Max(1, way), .06, 1));
    }

    private double Quaking(FlightSession session, in Vec3d eye, double now)
    {
        double most = 0; if (session.Bodies.Collisions.Count == 0) return 0;
        foreach (var m in Meetings.Of(session)) foreach (var body in _chronicle.Bodies)
        {
            if (now - m.Contact is < 0 or > 1200 || m.Of(body.Name) is null || Quake(m, body, eye, now) is not { } q) continue; double age = now - m.Contact; if (age < q.Begins) continue;
            Vec3d local = eye - body.AbsolutePosition(now); double above = local.Length - body.SurfaceRadiusAt((body.Rotation?.ToBodyFixed(local, now) ?? local).Normalized()), firm = above < 400 ? 1 : age > q.Worst && body.Atmosphere is not null ? .4 : 0;
            most = Math.Max(most, firm * q.Force * (age < q.Worst ? .12 + .88 * Math.Pow((age - q.Begins) / Math.Max(1, q.Worst - q.Begins), 2) : Math.Exp(-(age - q.Worst) / 45)));
        }
        return most;
    }

    /// <summary>On the ground one hears it come. In space there is nothing to hear; what the cabin does is the business of the soundscape.</summary>
    private void ListenToWorlds(FlightSession session, double before, double now)
    {
        if (session.Bodies.Collisions.Count == 0) return; var world = session.Vessel.Parent; Vec3d ear = session.Vessel.AbsolutePosition(now);
        foreach (var m in Meetings.Of(session))
        {
            // The sound takes twenty seconds to grow to its height.
            if (now - m.Contact is < 0 or > 1200 || m.Of(world.Name) is null || Quake(m, world, ear, now) is not { } q) continue; double begins = m.Contact + Math.Max(q.Begins, q.Worst - 20), worst = m.Contact + q.Worst;
            if (before < begins && now >= begins) services.Audio.Play("event.quake", .25 + .75 * q.Force, 1, Bus.Flight); if (before < worst && now >= worst && world.Atmosphere is not null) services.Audio.Play("event.blast", .3 + .7 * q.Force, .8, Bus.Flight);
        }
    }

    /// <summary>A moon that goes round in the ring it made sweeps its own way through it clean: how far out, and how wide.</summary>
    private (double Radius, double Width) Lane(Cloud c, double now)
    {
        if (_chronicle.Find(c.From!.Larger.Name) is not { Parent: { } around } moon || !ReferenceEquals(around, c.Field.Parent)) return (0, 1); double radius = moon.ParentRelativeState(now).Position.Length;
        return (radius, radius * Math.Cbrt(moon.GravitationalParameter / (3 * around.GravitationalParameter)));
    }
}
