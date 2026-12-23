using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Game.Client.Flight;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>One world that was in a collision: how it was, and how it lies now against how it lay then.</summary>
/// <param name="Name">Of the world.</param>
/// <param name="Before">As the system describes it; null if it had already been remade by then, or was never in the description.</param>
/// <param name="Turn">From the axes of the old ground to those of the new.</param>
/// <param name="Melts">Whether it has new ground.</param>
/// <param name="Look">Before the collision.</param>
/// <param name="Looks">From then on, one after the other: the air grows thick with dust, and slowly clears.</param>
internal sealed record MetWorld(string Name, CelestialBody? Before, QuatD Turn, Vec3d Site, double Radius, bool Melts, bool Gone, PlanetAppearance Look, PlanetAppearance[] Looks)
{
    /// <summary>Its old ground, and the new, once they have been asked for.</summary>
    internal BodyGround? Old, New;
    internal readonly Steps Steps = new();
    private (double Middle, double Relief)? _slumps;
    /// <summary>The height on which the new ground lies, and the most by which the old one stands above or below it, m. What melts sinks from the one towards the other.</summary>
    internal (double Middle, double Relief) Slumps(CelestialBody now)
    {
        if (_slumps is { } known) return known; const int points = 160; double middle = 0, most = 0; Span<double> old = stackalloc double[points];
        for (int i = 0; i < points; i++)
        {
            double y = 1 - (2 * i + 1.0) / points, r = Math.Sqrt(1 - y * y), a = i * 2.399963; Vec3d d = new(Math.Cos(a) * r, y, Math.Sin(a) * r);
            middle += (now.SurfaceRadiusAt(d) - now.Radius) / points; old[i] = (Before?.SurfaceRadiusAt(d) ?? 0) - (Before?.Radius ?? 0);
        }
        foreach (double h in old) most = Math.Max(most, Math.Abs(h - middle)); return (_slumps = (middle, most * 1.5)).Value;
    }
}

/// <summary>Goes through a row of things that take a while to make, one at a time, and never waits for one but the first.</summary>
internal sealed class Steps
{
    private int _shown = -1, _next = -1;
    /// <param name="wanted">The one that belongs here now.</param>
    /// <param name="ready">Whether one is made; asking begins it.</param>
    /// <returns>That one, or the last that was ready.</returns>
    internal int At(int wanted, int last, Func<int, bool> ready)
    {
        if (_shown < 0) _shown = wanted; if (_next >= 0 && !ready(_next)) return _shown;
        if (_next == wanted) _shown = wanted; else if (wanted != _shown && ready(wanted)) _shown = wanted;
        _next = wanted == _shown ? Math.Min(last, wanted + 1) : wanted; ready(_next); return _shown;
    }
}

/// <summary>Two worlds that have met, with all it takes to show them as they were and as they are.</summary>
internal sealed class Meeting
{
    internal required WorldCollision Collision; internal required MeetingFilm Film;
    /// <summary>When they touched, in seconds on the clock of the simulation.</summary>
    internal required double Contact;
    internal required MetWorld Larger, Smaller;
    /// <summary>From where the larger world was when they touched to where the simulation put it a moment later: into the middle between the two.</summary>
    internal required Vec3d Displaced;
    /// <summary>The part of the mass of both that the smaller one had.</summary>
    internal required double Share;
    /// <summary>If neither is left: the world that the pieces go round, and their ways.</summary>
    internal (CelestialBody Round, WorldEventVisuals.Track[] Ways)? Wreck;

    internal Vec3d Around(double now) => Wreck is { } w ? w.Round.AbsolutePosition(now) : Vec3d.Zero;
    /// <summary>The middle of all there was of the two. Every piece has another that went the opposite way, so it is the middle of the pieces.</summary>
    internal Vec3d? Middle(double now)
    {
        if (Wreck is not { Ways.Length: > 0 } w) return null; int many = Math.Min(48, w.Ways.Length); Vec3d sum = Vec3d.Zero; for (int i = 0; i < many; i++) sum += w.Ways[i].At(now); return w.Round.AbsolutePosition(now) + sum / many;
    }
    /// <summary>Where a block is by now that began on one side of the middle: with one of the pieces that went to that side.</summary>
    internal Vec3d Way(int block, in Vec3d side, double now)
    {
        var ways = Wreck!.Value.Ways; if (!_with.TryGetValue(block, out int with))
        {
            Vec3d middle = Middle(Contact)!.Value - Around(Contact); double best = double.NegativeInfinity;
            for (int k = 0; k < 6; k++) { int i = (block * 7 + k * 13) % ways.Length; double fits = Vec3d.Dot((ways[i].At(Contact) - middle).Normalized(), side.Normalized()); if (fits > best) (best, with) = (fits, i); }
            _with[block] = with;
        }
        return ways[with].At(now);
    }
    private readonly Dictionary<int, int> _with = [];

    internal MetWorld? Of(string world) => Larger.Name == world ? Larger : Smaller.Name == world ? Smaller : null;
    /// <summary>What is left of that step so long after. A step cannot be seen, a slow push can.</summary>
    internal Vec3d Behind(double age) => Displaced * (1 - MeetingFilm.Smooth(age / Film.Sinking));

    /// <summary>The look at a moment: thick with dust within half an hour, clear again after some weeks.</summary>
    /// <param name="ready">Whether the light in that air has been worked out; asking begins it. Until then the look before it stays, which is hardly another one.</param>
    internal PlanetAppearance LookOf(MetWorld world, double age, Func<PlanetAppearance, bool> ready)
    {
        if (world.Looks.Length < 2) return world.Looks.Length == 0 ? world.Look : world.Looks[0]; return world.Looks[world.Steps.At(StepOf(age), world.Looks.Length - 1, i => ready(world.Looks[i]))];
    }
    private int StepOf(double age)
    {
        double from = Film.Renewed, thick = MeetingFilm.Smooth((age - from) / Thicken), clear = MeetingFilm.Smooth((age - Clears) / Clearing);
        return clear > 0 ? Meetings.Rise + (int)Math.Round(clear * Meetings.Fall) : (int)Math.Round(thick * Meetings.Rise);
    }
    private const double Thicken = 2400, Clears = 3 * 86400, Clearing = 50 * 86400.0;
}

/// <summary>Every two worlds that have met in a flight. Made from the record of the simulation, so that a loaded flight shows the same.</summary>
internal sealed class Meetings
{
    internal const int Rise = 24, Fall = 16;
    private static readonly ConditionalWeakTable<FlightSession, Meetings> All = [];
    private Meeting[] _met = []; private int _known;

    internal static IReadOnlyList<Meeting> Of(FlightSession session)
    {
        var all = session.Bodies.Collisions; if (all.Count == 0) return [];
        var here = All.GetValue(session, static _ => new()); if (here._known != all.Count || here._met.Length != 0 && !ReferenceEquals(here._met[^1].Collision, all[^1])) here.Gather(session, all); return here._met;
    }
    /// <summary>The last collision a world was in.</summary>
    internal static Meeting? LastOf(FlightSession session, string world)
    {
        if (session.Bodies.Collisions.Count == 0) return null; var all = Of(session); for (int i = all.Count - 1; i >= 0; i--) if (all[i].Of(world) is not null) return all[i]; return null;
    }
    /// <summary>Whether something built on a world is still there. Until the fire comes round, a pad on the far side stands as it did.</summary>
    /// <param name="up">Where, fixed to the ground as the system describes it.</param>
    /// <param name="turn">From those axes to the ones the world has now.</param>
    internal static bool Stands(FlightSession session, CelestialBody body, in Vec3d up, double time, out QuatD turn)
    {
        turn = QuatD.Identity; if (!body.Remade) return true; if (LastOf(session, body.Name) is not { } met || met.Of(body.Name) is not { Melts: true, Before: not null } world) return false;
        turn = world.Turn; Vec3d here = turn.Rotate(up); return Math.Acos(Math.Clamp(Vec3d.Dot(here, world.Site), -1, 1)) * world.Radius > MoltenGround.Front * (time - met.Contact);
    }

    private void Gather(FlightSession session, IReadOnlyList<WorldCollision> all)
    {
        _known = all.Count; _met = new Meeting[all.Count]; StarSystem before = session.World.Build(); var remade = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i]; double contact = session.Clock.EpochSeconds + c.Tick * session.Clock.FixedDeltaTime; CelestialBody? Was(string name) { if (remade.Contains(name)) return null; foreach (var b in before.Bodies) if (b.Name == name) return b; return null; }
            CelestialBody? Now(string name) { foreach (var b in session.System.Bodies) if (b.Name == name) return b; return null; }
            CelestialBody? one = Was(c.Larger), two = Was(c.Smaller); double mu1 = (one ?? Now(c.Larger))?.GravitationalParameter ?? 1, mu2 = (two ?? Now(c.Smaller))?.GravitationalParameter ?? 0; var film = new MeetingFilm(c, mu1);
            _met[i] = new()
            {
                Collision = c, Film = film, Contact = contact, Displaced = c.SmallerIsGone ? film.Normal * ((c.OldRadius + c.OldFarRadius) * mu2 / (mu1 + mu2)) : Vec3d.Zero, Share = mu2 / (mu1 + mu2), Wreck = c.LargerIsGone ? Left(c, contact) : null,
                Larger = World(c.Larger, one, Now(c.Larger), c.Site, c.OldRadius, c.NewGround, c.LargerIsGone), Smaller = World(c.Smaller, two, Now(c.Smaller), c.FarSite, c.OldFarRadius, c.FarNewGround, c.SmallerIsGone),
            };
            (CelestialBody, WorldEventVisuals.Track[])? Left(WorldCollision c, double contact)
            {
                foreach (var field in session.Bodies.DebrisFields) if (field.Parent.Name == c.Around)
                { var ways = new List<WorldEventVisuals.Track>(); foreach (var piece in field.Particles) if (Math.Abs(piece.Orbit.EpochSeconds - contact) < 1) ways.Add(new(piece.Orbit)); if (ways.Count > 1) return (field.Parent, ways.ToArray()); }
                return null;
            }
            if (c.NewGround) remade.Add(c.Larger); if (c.FarNewGround || c.SmallerIsGone) remade.Add(c.Smaller);

            MetWorld World(string name, CelestialBody? was, CelestialBody? now, double[] site, double radius, bool melts, bool gone)
            {
                // One that has new ground already looks as that ended up, and goes on from there.
                PlanetAppearance? left = null; for (int j = i - 1; j >= 0 && left is null && was is null; j--) if (_met[j].Of(name) is { Looks: { Length: > 0 } had }) left = had[^1];
                var look = left ?? LookOf(session.Content, was, name); QuatD turn = melts && !gone && was?.Rotation is { } then && now?.Rotation is { } since ? since.OrientationAt(contact).Conjugate() * then.OrientationAt(contact) : QuatD.Identity;
                PlanetAppearance[] looks = gone ? [] : melts ? Remade(session.Content, look, name, (now?.Radius ?? radius) - radius) : name == c.Larger && c.CraterRadius > 0 ? Dusty(look) : [];
                return new(name, was, turn, MeetingFilm.Vector(site).Normalized(), radius, melts, gone, look, looks.Length == 0 && was is null ? [look] : looks);
            }
        }
    }
    private static PlanetAppearance LookOf(ContentDatabase content, CelestialBody? body, string name) => body is null ? Ground(content, name) : FlightView.AppearanceOf(content, body);

    // ---- new ground ---------------------------------------------------------

    /// <summary>How the ground of a world looks that has melted and set again: its own <c>planets/name-remade</c> if somebody has written one, or else <c>planets/new-ground</c>.</summary>
    private static PlanetAppearance Ground(ContentDatabase content, string name)
    {
        string own = BodyInfo.IdOf(name) + "-remade"; return content.Find("planets", own) is not null ? content.Get<PlanetAppearance>("planets", own) : content.Find("planets", "new-ground") is not null ? content.Get<PlanetAppearance>("planets", "new-ground")
            : new() { LowColor = [.03f, .028f, .027f], MidColor = [.055f, .049f, .045f], HighColor = [.09f, .08f, .073f], CliffColor = [.04f, .036f, .034f] };
    }

    private static PlanetAppearance[] Remade(ContentDatabase content, PlanetAppearance old, string name, double grown)
    {
        var ground = Ground(content, name) with { Id = old.Id, Rings = old.Rings }; if ((ground.Atmosphere ?? old.Atmosphere) is not { } air) return [ground with { Atmosphere = null }];
        // At first exactly the air there was, as it lies over ground that stands a little higher now: nobody sees the one take the place of the other.
        double thinner = Math.Exp(-grown / air.ScaleHeightMeters); var first = air with { Rayleigh = Times(air.Rayleigh, thinner), Mie = (float)(air.Mie * Math.Exp(-grown / air.MieScaleHeightMeters)), HeightMeters = (float)Math.Max(1000, air.HeightMeters - grown) };
        if (old.Atmosphere is { } was && !ReferenceEquals(was, air)) first = was;
        var thick = air with { Rayleigh = Times(air.Rayleigh, .22), Mie = Math.Max(air.Mie * 4, 2.2e-5f), MieColor = [.52f, .27f, .15f], MieScaleHeightMeters = air.ScaleHeightMeters * .62f, MieAnisotropy = .68f, Evenness = .3f, GroundHaze = .35f, Absorption = [0, 0, 0], SunsetDepth = 1 };
        var clear = air with { Rayleigh = Times(air.Rayleigh, .30), Mie = Math.Max(air.Mie * 1.8f, 8e-6f), MieColor = [.86f, .58f, .38f], MieScaleHeightMeters = air.ScaleHeightMeters * .45f, GroundHaze = .35f, Absorption = [0, 0, 0] };
        return Chain(ground, first, thick, clear);
    }
    /// <summary>The hole is where it is, and its dust everywhere, for a while.</summary>
    private static PlanetAppearance[] Dusty(PlanetAppearance old)
    {
        // A sky with clouds would have them made anew at every step.
        if (old.Atmosphere is not { } air || old.Clouds is not null) return []; var chain = Chain(old, air, air with { Mie = air.Mie * 2.6f, MieScaleHeightMeters = air.MieScaleHeightMeters * 1.5f, GroundHaze = Math.Min(1, air.GroundHaze * 2.5f) }, air); chain[0] = chain[^1] = old; return chain;
    }
    private static PlanetAppearance[] Chain(PlanetAppearance ground, AtmosphereAppearance first, AtmosphereAppearance thick, AtmosphereAppearance last)
    {
        var all = new PlanetAppearance[Rise + Fall + 1]; for (int i = 0; i < all.Length; i++) all[i] = ground with { Atmosphere = i <= Rise ? Mix(first, thick, (float)i / Rise) : Mix(thick, last, (float)(i - Rise) / Fall) }; return all;
    }
    private static AtmosphereAppearance Mix(AtmosphereAppearance a, AtmosphereAppearance b, float t)
    {
        float M(float x, float y) => x + (y - x) * t; float Even(float x, float y) => x > 0 && y > 0 ? x * MathF.Pow(y / x, t) : M(x, y); float[] V(float[] x, float[] y) => [M(x[0], y[0]), M(x[1], y[1]), M(x[2], y[2])];
        return new(V(a.Rayleigh, b.Rayleigh), Even(a.Mie, b.Mie), M(a.HeightMeters, b.HeightMeters), M(a.ScaleHeightMeters, b.ScaleHeightMeters), M(a.MieScaleHeightMeters, b.MieScaleHeightMeters), M(a.MieAnisotropy, b.MieAnisotropy))
        { MieColor = V(a.MieColor, b.MieColor), Absorption = V(a.Absorption, b.Absorption), GroundHaze = M(a.GroundHaze, b.GroundHaze), SunsetDepth = M(a.SunsetDepth, b.SunsetDepth), Aureole = M(a.Aureole, b.Aureole), Evenness = M(a.Evenness, b.Evenness) };
    }
    private static float[] Times(float[] v, double by) => [(float)(v[0] * by), (float)(v[1] * by), (float)(v[2] * by)];
}
