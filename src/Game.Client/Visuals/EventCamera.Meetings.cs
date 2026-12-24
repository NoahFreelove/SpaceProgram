using System;
using Engine.Core;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.World;

namespace Game.Client.Visuals;

// Seats for two worlds that run into each other.
internal sealed partial class EventCamera
{
    private const int Behind = 80, Aside = 81, Standing = 82;
    /// <summary>So long before they touch the camera leaves the smaller world and stands off to the side, s.</summary>
    private const double Near = 1500;
    /// <summary>Somebody on the ground looks up from there so long before, s.</summary>
    private const double LookUp = 900;

    /// <summary>The two worlds that are about to touch, or that have, framed; null if there is nothing of that kind to see.</summary>
    private static EventShot? Meet(FlightSession session, double now, in Vec3d craft)
    {
        if (session.ComingCollision is { } next && next.TimeSeconds - now is > 0 and var until)
        {
            var one = next.Larger; var two = next.Smaller; Vec3d a = one.AbsolutePosition(now), b = two.AbsolutePosition(now), to = (b - a).Normalized(), moves = two.AbsoluteState(now).Velocity - one.AbsoluteState(now).Velocity;
            if (until < LookUp && (Shoulder(session, craft, now, one, two.Name, b, two.Radius) ?? Shoulder(session, craft, now, two, one.Name, a, one.Radius)) is { } low) return Named(low, one.Name, two.Name);
            if (until > Near)
            {
                // From behind the one that falls, with the other one waiting beyond it, and the sunlit side of both in view.
                Vec3d sun = Light(session, b, now), side = sun - to * Vec3d.Dot(sun, to); side = side.LengthSquared < .01 ? Vec3d.Cross(to, Vec3d.UnitY).Normalized() : side.Normalized();
                return new(EventView.Meeting, Behind, one.Name, b, b - to * (two.Radius * .8), (to * .74 + side * .62 + Vec3d.UnitY * .26).Normalized(), two.Radius * 5.4, Vec3d.UnitY, true, true) { Other = two.Name };
            }
            return Side(session, EventView.Meeting, now, a, to, moves, one.Radius, two.Radius, (b - a).Length, one.Name, two.Name, true);
        }
        var all = Meetings.Of(session); if (all.Count == 0) return null; var m = all[^1]; var film = m.Film; double age = now - m.Contact; CelestialBody? larger = null; foreach (var body in session.System.Bodies) if (body.Name == m.Larger.Name) larger = body;
        if (m.Collision.LargerIsGone)
        {
            // Nothing is left to look at but the place, and what flies away from it.
            if (age is < 0 or > 3600 || m.Middle(now) is not { } middle) return null; double calm = Smooth(age / film.Through), later = Math.Max(0, age - film.Through); Vec3d was = middle - film.Normal * (m.Share * (film.Radius + film.FarRadius));
            var shot = Side(session, EventView.Met, now, was, film.Normal, film.Onward, film.Radius, film.FarRadius, film.Radius + film.FarRadius, m.Larger.Name, m.Smaller.Name, age < 1800);
            return shot with { Kind = m.Collision.Kind, Focus = shot.Focus + (middle - shot.Focus) * calm, Distance = shot.Distance + 3 * film.Radius * calm + .3 * film.Fling * later };
        }
        if (larger is null || age < 0 || age > MoltenGround.Until(520)) return null; Vec3d centre = larger.AbsolutePosition(now), over = film.Over(age);
        if (ReferenceEquals(session.Vessel.Parent, larger) && age < film.Renewed)
        {
            // Until the fire is there one can stay and see it come.
            Vec3d up = (craft - centre).Normalized(); double round = Math.Acos(Math.Clamp(Vec3d.Dot(up, over), -1, 1)); bool here = film.Basin ? round > 3 * film.Rim(age) : round * larger.Radius > MoltenGround.Front * age * 1.02;
            if (here && round is > .12 and < 1.2 && Shoulder(session, craft, now, larger, m.Smaller.Name, centre + over * (film.Radius * 1.02), film.FarRadius) is { } low) return Named(low, m.Larger.Name, m.Smaller.Name) with { View = EventView.Met, Kind = m.Collision.Kind };
        }
        return Side(session, EventView.Met, now, centre - m.Behind(age), film.Normal, film.Onward, film.Radius, film.FarRadius, film.Radius + film.FarRadius, m.Larger.Name, m.Smaller.Name, age < 7200, age, film, film.Basin ? larger.Rotation?.ToParentRelative(m.Larger.Site, now) : null) with { Kind = m.Collision.Kind };
    }
    private static EventShot Named(in EventShot shot, string larger, string smaller) => shot with { Subject = larger, Other = smaller };
    private static Vec3d Light(FlightSession session, in Vec3d at, double now) => (session.System.SunOver(at, now).AbsolutePosition(now) - at).Normalized();

    /// <summary>Across the line between them, a little to the sunny side and a little over the way the smaller one goes. Nothing jumps when they touch.</summary>
    private static EventShot Side(FlightSession session, EventView view, double now, in Vec3d centre, in Vec3d to, in Vec3d moves, double radius, double small, double apart, string larger, string smaller, bool live, double age = 0, MeetingFilm? film = null, Vec3d? hole = null)
    {
        Vec3d onward = moves - to * Vec3d.Dot(moves, to); onward = onward.LengthSquared < 1 && view == EventView.Meeting || onward.LengthSquared < 1e-9 ? Vec3d.Cross(to, Vec3d.UnitY).Normalized() : onward.Normalized();
        Vec3d side = Vec3d.Cross(to, onward).Normalized(); if (Vec3d.Dot(side, Light(session, centre, now)) < 0) side = -side; double tiny = 1 - Math.Min(1, small / radius / .3), look = (15 + 27 * tiny) * Math.PI / 180; const double high = 25 * Math.PI / 180;
        bool basin = film is { Basin: true }; // Of a world that is struck by something small only the near side is needed in the picture.
        double depth = radius * (.35 + 1.65 * (1 - tiny)), half = (apart + small - radius + depth) / 2, middle = radius - depth + half, far = Math.Max(1.15 * depth, 1.85 * half); Vec3d at = centre + to * middle, from = side * (Math.Cos(look) * Math.Cos(high)) + to * (Math.Sin(look) * Math.Cos(high)) + onward * Math.Sin(high);
        if (film is not null)
        {
            // Then the eye goes to the middle of what is left, and back far enough for the ring. A basin is looked at from above it.
            double calm = Smooth(age / (3 * film.Sinking)); Vec3d place = hole ?? film.Over(age); at = centre + (basin ? to * middle * (1 - calm) + place * (.92 * radius * calm) : to * middle * (1 - calm)); far += ((basin ? 1.25 : 3.1) * radius - far) * Smooth(age / (basin ? 6 * film.Sinking : 2400));
            if (basin) from += place * (1.7 * calm);
        }
        return new(view, Aside, larger, centre + to * radius, at, from.Normalized(), far, onward, live, true) { Other = smaller };
    }

    /// <summary>From a craft that is on or just above one world, with the other one, or the glow of it, over its shoulder; null if it is somewhere else or cannot see it.</summary>
    private static EventShot? Shoulder(FlightSession session, in Vec3d craft, double now, CelestialBody on, string other, in Vec3d at, double radius)
    {
        if (!ReferenceEquals(session.Vessel.Parent, on)) return null; Vec3d local = craft - on.AbsolutePosition(now); if (local.Length > on.Radius * 1.12) return null;
        Vec3d up = local.Normalized(), to = at - craft; double rises = Math.Asin(Math.Clamp(Vec3d.Dot(to.Normalized(), up), -1, 1)), wide = Math.Asin(Math.Min(1, radius / to.Length)); if (rises + wide < -.45) return null;
        // What has gone below the horizon is looked for just above it.
        Vec3d flat = (to - up * Vec3d.Dot(to, up)).Normalized(); double raised = Math.Max(rises, .10); Vec3d place = craft + (flat * Math.Cos(raised) + up * Math.Sin(raised)) * to.Length;
        return FromCraft(session, new(EventView.Meeting, Standing, other, place, default, default, 0, default, true, true), craft, now);
    }
    private static double Smooth(double x) => MeetingFilm.Smooth(x);

    private static (WorldDefinition? World, Calendar Calendar) _dates;
    private static Calendar DatesOf(FlightSession session) { if (!ReferenceEquals(_dates.World, session.World)) _dates = (session.World, Calendar.For(session.System, session.World)); return _dates.Calendar; }
    /// <summary>How long it takes until they touch, or how long ago that was.</summary>
    private static string WhenTheyMeet(FlightSession session)
    {
        double now = session.Clock.CurrentSeconds; if (session.ComingCollision is { } next) return $"Contact in {DatesOf(session).Duration(Math.Max(0, next.TimeSeconds - now))}";
        return Meetings.Of(session) is [.., var m] ? $"{DatesOf(session).Duration(now - m.Contact)} after contact" : "";
    }
}
