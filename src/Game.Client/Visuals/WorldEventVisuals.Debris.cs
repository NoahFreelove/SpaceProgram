using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Visuals;

// Moons that crack, come apart and end as a ring.
internal sealed partial class WorldEventVisuals
{
    /// <summary>An orbit reduced to what a nine-hundred-piece cloud needs every frame.</summary>
    internal readonly struct Track
    {
        private readonly Vec3d _p, _q; private readonly double _e, _root, _a, _anomaly, _motion, _epoch;
        internal double Motion => _motion; internal double Radius => _a;
        internal Track(in OrbitalElements o)
        {
            // Its axes are read off the state at periapsis, so the conventions stay the simulation's own.
            var low = OrbitalMechanics.ToStateVectors(o with { MeanAnomalyAtEpoch = 0 }, o.EpochSeconds); _p = low.Position.Normalized();
            _q = low.Velocity.Normalized();
            _e = o.Eccentricity; _root = Math.Sqrt(1 - _e * _e); _a = o.SemiMajorAxis; _anomaly = o.MeanAnomalyAtEpoch; _motion = o.MeanMotion;
            _epoch = o.EpochSeconds;
        }
        internal Vec3d At(double time)
        {
            double m = (_anomaly + _motion * (time - _epoch)) % (2 * Math.PI), x = m + _e * Math.Sin(m) * (1 + _e * Math.Cos(m));
            for (int i = 0; i < 3; i++) x -= (x - _e * Math.Sin(x) - m) / (1 - _e * Math.Cos(x));
            return _p * (_a * (Math.Cos(x) - _e)) + _q * (_a * _root * Math.Sin(x));
        }
    }

    private sealed class Cloud
    {
        internal required DebrisField Field; internal required Track[] Tracks; internal required double[] Lead; internal required Vec3d[] Offset;
        internal required RubbleCloud[] Clouds; internal int Count;
        internal double Birth, MoonRadius, MoonAngle, MoonDistance, Inner, Outer, Thickness, Spread; internal Vec3d Normal, Reference, Side;
        /// <summary>Seconds over which it leaves the place where it was made, and the collision that made it.</summary>
        internal double Stream = StreamSeconds; internal Meeting? From; internal bool Thrown;
    }

    private const double StreamSeconds = 9000, DustSeconds = 32000, GrindSeconds = 70000;
    private readonly List<Cloud> _clouds = [];
    private long _cloudGeneration = -1; private int _cloudFields;

    /// <summary>Damage 0..1 a tide has done. It rises on the way in, and what has cracked goes on failing after closest approach.</summary>
    /// <param name="closest">Closest distance reached or about to be reached.</param>
    /// <param name="sinceClosest">Seconds since then; negative on the way in.</param>
    internal static double TidalDamage(double distance, double closest, double roche, double sinceClosest)
    {
        double now = Smooth((1.9 * roche - Math.Max(distance, closest)) / (1.5 * roche)); if (sinceClosest <= 0) return now * .75;
        double worst = Smooth((1.9 * roche - closest) / (1.5 * roche)); return worst * (.75 + .25 * Smooth(sinceClosest / 4000));
    }

    private void DrawTides(FlightSession session, double now)
    {
        var renderer = services.Renderer;
        foreach (var hole in _chronicle.Bodies)
        {
            if (!IsDark(hole)) continue; var dark = hole.AbsoluteState(now);
            foreach (var body in _chronicle.Bodies)
            {
                if (IsDark(body) || body.IsCentre) continue;
                double roche = EventPhysics.RocheDistance(body.Radius, body.GravitationalParameter, hole.GravitationalParameter);
                Vec3d to = dark.Position - body.AbsolutePosition(now); double distance = to.Length; if (distance > 1.5e8) continue;
                // Straight-line estimate of the pass; at these speeds the path hardly bends.
                var own = body.AbsoluteState(now); Vec3d drift = dark.Velocity - own.Velocity;
                double since = Vec3d.Dot(to, drift) / Math.Max(1, drift.LengthSquared); Vec3d nearest = to - drift * since;
                if (since < 0 && distance > 4 * roche || nearest.Length > 1.9 * roche) continue;
                double damage = TidalDamage(distance, nearest.Length, roche, since),
                    pull = Math.Min(.20, .055 * Math.Pow(roche / Math.Max(distance, nearest.Length), 3));
                if (since > 0) pull = Math.Max(pull, .07 * damage);
                Stress(body, since > 0 ? nearest.Normalized() : to / distance, damage, pull, now);
            }
        }
        foreach (var b in _chronicle.Breakups)
        {
            // A moon that sinks towards its planet gives warning too.
            if (double.IsFinite(b.Due) && double.IsPositiveInfinity(b.Broken) && b.Due - now < 14000 && now < b.Due && _chronicle.Find(b.Moon) is {
                Parent: { } parent } moon) { double damage = Smooth(1 - (b.Due - now) / 14000);
                Stress(moon, (parent.AbsolutePosition(now) - moon.AbsolutePosition(now)).Normalized(), damage, .10 * damage, now); }
            double age = now - b.Broken; if (age is < 0 or > 400000) continue;
            foreach (string name in b.Fragments) if (_chronicle.Find(name) is {
                } left) renderer.DrawTidalStress(new(name, Vec3d.UnitX, (float)(.95 - .35 * Smooth(age / 300000)), 0,
                (float)EventPhysics.CoolingMelt(age, 1900, 26000)));
        }
    }

    private void Stress(CelestialBody body, in Vec3d axis, double damage, double pull, double now) => Stress(body.Name, body.AbsolutePosition(now), body.Radius, axis, damage, pull, now);
    private void Stress(string name, in Vec3d at, double radius, in Vec3d axis, double damage, double pull, double now)
    {
        services.Renderer.DrawTidalStress(new(name, axis, (float)damage, (float)pull, (float)(1500 + 420 * damage))); if (damage < .35) return;
        // Pieces of crust lift off along the line of the tide and hang there.
        Vec3d side = Vec3d.Cross(axis, Vec3d.UnitY).Normalized(), other = Vec3d.Cross(axis, side);
        int pieces = (int)(420 * Smooth((damage - .35) / .65));
        for (int i = 0; i < pieces; i++)
        {
            double a = Hash(i * 5 + 1) * 2 * Math.PI, c = 1 - 1.1 * Math.Pow(Hash(i * 5 + 2), 1.4), s = Math.Sqrt(Math.Max(0, 1 - c * c)),
                end = Hash(i * 5 + 3) < .5 ? -1 : 1, high = 1.0 + (.02 + .60 * Math.Pow(Hash(i * 5 + 4), 2.2)) * Smooth((damage - .35) / .65);
            Vec3d d = axis * (c * end) + (side * Math.Cos(a) + other * Math.Sin(a)) * s; double size = radius * (.004 + .035 * Math.Pow(Hash(i * 5), 5));
            services.Renderer.DrawRock(new(at + d * (radius * high * (1 + pull * c * c)), QuatD.FromAxisAngle(d, i + now * .0006 * (1 + Hash(i))),
                size, (float)Hash(i * 3), (float)(700 + 1100 * Hash(i * 11) * damage)));
        }
    }

    // ---- the ring ----------------------------------------------------------

    private void DrawDebris(FlightSession session, double now, bool map)
    {
        var fields = session.Bodies.DebrisFields;
        if (_cloudGeneration != session.Bodies.Generation || _cloudFields != fields.Count) {
            _clouds.Clear(); foreach (var field in fields) if (field.Particles.Count > 0) _clouds.Add(Gather(session, field));
            _cloudGeneration = session.Bodies.Generation; _cloudFields = fields.Count; }
        foreach (var cloud in _clouds) DrawCloud(cloud, now, map);
    }

    private Cloud Gather(FlightSession session, DebrisField field)
    {
        var pieces = field.Particles; int count = pieces.Count; double birth = double.PositiveInfinity; var normal = Vec3d.Zero; var tracks = new Track[count];
        for (int i = 0; i < count; i++) { var orbit = pieces[i].Orbit; tracks[i] = new(orbit); birth = Math.Min(birth, orbit.EpochSeconds);
            var state = OrbitalMechanics.ToStateVectors(orbit, orbit.EpochSeconds); normal += Vec3d.Cross(state.Position, state.Velocity).Normalized(); }
        normal = normal.Normalized();
        Vec3d reference = Vec3d.Cross(normal, Math.Abs(normal.X) < .9 ? Vec3d.UnitX : Vec3d.UnitZ).Normalized(), side = Vec3d.Cross(normal, reference);
        double tall = 0, inner = double.MaxValue, outer = 0, mean = 0;
        // The moon itself is gone from the simulation; its largest piece still flies where it was.
        CelestialBody? heir = null; double broken = birth;
        foreach (var b in _chronicle.Breakups) if (double.IsFinite(b.Broken)) foreach (string name in b.Fragments) if (_chronicle.Find(name) is {
            } f && ReferenceEquals(f.Parent, field.Parent) && (heir is null || f.Radius > heir.Radius)) { heir = f; broken = b.Broken; }
        double angle = 0, distance = 0, size = 0;
        if (heir is not null) { Vec3d p = heir.ParentRelativeState(broken).Position; angle = Math.Atan2(Vec3d.Dot(p, side), Vec3d.Dot(p, reference));
            distance = p.Length; }
        // Two worlds that ran into each other: it all comes out of the place where they touched.
        Meeting? from = null; foreach (var m in Meetings.Of(session)) if (Math.Abs(m.Contact - birth) < 1 && (m.Larger.Name == field.Parent.Name || m.Collision.Around == field.Parent.Name)) from = m;
        bool ring = from is not null && from.Larger.Name == field.Parent.Name, streams = heir is not null && from is null || ring;
        if (ring) { Vec3d p = from!.Film.Normal * from.Film.Radius; angle = Math.Atan2(Vec3d.Dot(p, side), Vec3d.Dot(p, reference)); distance = p.Length * .97; }
        for (int i = 0; i < count; i++) { var o = pieces[i].Orbit; Vec3d p = tracks[i].At(birth); double z = Vec3d.Dot(p, normal); tall += z * z;
            inner = Math.Min(inner, o.PeriapsisRadius); outer = Math.Max(outer, o.ApoapsisRadius); mean += o.SemiMajorAxis;
            size += Math.Pow(pieces[i].RadiusMeters, 3); }
        mean /= count; if (!streams) distance = mean; double moon = ring ? .45 * from!.Film.FarRadius : Math.Min(Math.Cbrt(size) * .52, distance * .04); var lead = new double[count];
        var offset = new Vec3d[count];
        for (int i = 0; i < count; i++)
        {
            Vec3d p = tracks[i].At(birth);
            lead[i] = !streams ? 0 : EventPhysics.Lead(Math.Atan2(Vec3d.Dot(p, side), Vec3d.Dot(p, reference)), angle, tracks[i].Radius < distance);
            double u = 2 * Hash(i * 7 + 1) - 1, a = Hash(i * 7 + 2) * 2 * Math.PI, r = Math.Cbrt(Hash(i * 7 + 3));
            offset[i] = new Vec3d(Math.Sqrt(1 - u * u) * Math.Cos(a), u, Math.Sqrt(1 - u * u) * Math.Sin(a)) * (moon * r);
        }
        double margin = .06 * (outer - inner); return new()
        {
            Field = field, Tracks = tracks, Lead = lead, Offset = offset, Clouds = new RubbleCloud[count], Birth = birth, MoonRadius = moon,
                MoonAngle = angle, MoonDistance = distance, Normal = normal, Reference = reference, Side = side, Thickness = Math.Sqrt(tall / count),
            Inner = Math.Max(field.Parent.Radius * 1.02, inner - margin), Outer = Math.Max(outer, !streams ? 0 : distance + 2 * moon) + margin,
            Stream = ring ? Math.Clamp(from!.Film.Pace * 5, 600, StreamSeconds) : StreamSeconds, From = from, Thrown = from is not null && !ring,
        };
    }

    private void DrawCloud(Cloud c, double now, bool map)
    {
        var renderer = services.Renderer; double age = Math.Max(0, now - c.Birth); Vec3d centre = c.Field.Parent.AbsolutePosition(now);
        double away = (_eye - centre).Length; if (away > c.Outer * 900) return;
        var pieces = c.Field.Particles; int n = Math.Min(pieces.Count, c.Tracks.Length), count = 0;
        double widest = 0, grown = Math.Exp(-age / GrindSeconds), scatter = (1 + age / 700) * Math.Exp(-age / c.Stream * .8),
            glow = EventPhysics.CoolingMelt(age, 1750, 1500);
        bool close = away < c.Outer * 60; int piles = 0; var (lane, width) = c.Thrown ? Lane(c, now) : (0, 1);
        for (int i = 0; i < n; i++)
        {
            var piece = pieces[i]; if (piece.Consumed) continue; Vec3d at; double angle, radius;
            if (piece.Mode == DebrisMode.Physics) { at = piece.PhysicsPosition + piece.PhysicsVelocity * _lead; angle = Math.Atan2(Vec3d.Dot(at, c.Side), Vec3d.Dot(at, c.Reference));
                radius = at.Length; }
            else
            {
                at = c.Tracks[i].At(now); double z = Vec3d.Dot(at, c.Normal), x = Vec3d.Dot(at, c.Reference), y = Vec3d.Dot(at, c.Side);
                angle = Math.Atan2(y, x); radius = Math.Sqrt(x * x + y * y);
                if (c.Lead[i] != 0 && age < c.Stream * 40)
                {
                    (angle, radius) = EventPhysics.Stream(angle, c.Lead[i], radius, c.MoonDistance, age, c.Stream);
                    at = c.Reference * (Math.Cos(angle) * radius) + c.Side * (Math.Sin(angle) * radius)
                        + c.Normal * (z * EventPhysics.Dispersal(age, c.Stream * .8)) + c.Offset[i] * scatter;
                }
                else if (c.Thrown) at = Leaving(c, at, centre, now, age, i);
            }
            double spread = EventPhysics.ShearedSpread(.010, .015, c.Tracks[i].Motion, age); widest = Math.Max(widest, spread);
            c.Clouds[count++] = new((float)(angle % (2 * Math.PI)), (float)radius, (float)spread,
                (float)(c.MoonRadius * .25 + (c.Outer - c.Inner) * .011), (.35f + 1.3f * (float)Hash(i)) * (float)Smooth(Math.Abs(radius - lane) / width - .6));
            if (!close || map && away > c.Outer * 8) continue;
            double shown = piece.RadiusMeters * (.075 + .40 * grown), near = (centre + at - _eye).Length;
            float hot = glow > 700 ? (float)(glow * (.72 + .28 * Hash(i * 3 + 9))) : 0;
            var turn = QuatD.FromAxisAngle(new Vec3d(Hash(i) - .5, 1, Hash(i + 77) - .5).Normalized(), i + now * (.00004 + .0003 * Hash(i * 13)));
            renderer.DrawRock(new(centre + at, turn, shown * (.55 + .9 * Hash(i * 5)), (float)Hash(i * 17), hot, 1 + .35f * (float)Hash(i * 23)));
            if (near < piece.RadiusMeters * 16) Nearest(_piles, new(near, centre + at, turn, piece.RadiusMeters, i, hot), ref piles);
        }
        for (int k = 0; k < piles; k++) DrawPile(_piles[k]);
        c.Spread = widest; if (count == 0 || c.Field.Parent.IsCentre) return;   // round a sun it is a few stones on a very long way
        double settled = EventPhysics.Settled(widest), dust = 1 - Math.Exp(-age / DustSeconds), fresh = (.0012 + .9988 * dust) * (c.Thrown ? Math.Pow(Math.Min(1, widest / 1.5), 2) * .6 : 1);
        var colour = Vector3.Lerp(new(.17f, .155f, .14f), new(.21f, .195f, .18f), (float)settled);
        // While the pieces still run separately the map moves with them; an even ring looks the same however it turns.
        renderer.DrawRubble(new(c.Field.Id + 1, c.Field.Parent.Name, c.Normal, c.Reference, c.Inner, c.Outer, c.Thickness * (.5 + .5 * dust),
            (float)(RingOpacity * fresh), (float)settled, colour), c.Clouds.AsSpan(0, count), c.Field, (long)Math.Floor(now / (settled > .98 ? 600 : 24)));
        DrawGrains(c, now, centre, fresh * RingOpacity);
    }

    /// <summary>What got away for good: out of the wound at first, soon on the way the simulation has it on.</summary>
    private Vec3d Leaving(Cloud c, in Vec3d at, in Vec3d centre, double now, double age, int i)
    {
        var film = c.From!.Film; if (c.From.Collision.LargerIsGone) return c.From.Middle(now) is { } from ? from - centre + (at - from + centre) * (1 - Math.Exp(-Math.Max(0, age - film.Through) / (film.Through * (.9 + 2.2 * Hash(i * 19 + 4))))) : at;
        double slow = film.Pace * (.35 + .5 * Hash(i * 19 + 4)); if (age > slow * 14 || _chronicle.Find(c.From.Larger.Name) is not { } world) return at;
        Vec3d middle = world.AbsolutePosition(now) - c.From.Behind(age) - centre; double way = 1 - Math.Exp(-age / slow); return middle + film.Over(age) * (film.Radius * .9 * (1 - way)) + (at - middle) * way;
    }

    internal readonly record struct Pile(double Distance, Vec3d Position, QuatD Turn, double Radius, int Seed, float Kelvin);
    private readonly Pile[] _piles = new Pile[24];

    /// <summary>Keeps the closest few, so that a moon that has just burst does not ask for a pile at every one of its pieces.</summary>
    internal static void Nearest(Span<Pile> piles, in Pile pile, ref int count)
    {
        if (count < piles.Length) { piles[count++] = pile; return; }
        int farthest = 0; for (int k = 1; k < count; k++) if (piles[k].Distance > piles[farthest].Distance) farthest = k;
        if (pile.Distance < piles[farthest].Distance) piles[farthest] = pile;
    }

    /// <summary>What the simulation treats as one large piece is a drifting pile up close, as wide as the piece it collides as.</summary>
    private void DrawPile(in Pile pile)
    {
        for (int k = 0, many = services.Renderer.Quality switch { RenderQuality.Low => 10, RenderQuality.Medium => 24, _ => 40 }; k < many; k++)
        {
            int n = pile.Seed * 97 + k * 3; double u = 2 * Hash(n) - 1, a = Hash(n + 1) * 2 * Math.PI, flat = Math.Sqrt(1 - u * u);
            Vec3d d = new(flat * Math.Cos(a), u, flat * Math.Sin(a));
            services.Renderer.DrawRock(new(pile.Position + pile.Turn.Rotate(d) * (pile.Radius * (.25 + .75 * Hash(n + 2))),
                QuatD.FromAxisAngle(d, k + _last * .0004), pile.Radius * (.012 + .10 * Math.Pow(Hash(pile.Seed * 31 + k), 4)),
                (float)Hash(k * 17 + pile.Seed), pile.Kelvin));
        }
    }

    private const double RingOpacity = .11;

    // ---- inside the ring ---------------------------------------------------

    private const int GrainCells = 9; private Vec3d _grainDrift, _grainEye; private double _grainTime = double.NaN; private int _grainField = -1;

    /// <summary>Boulders and glinting grains drifting past a camera inside the ring. They fill a box that wraps around it.</summary>
    private void DrawGrains(Cloud c, double now, in Vec3d centre, double opacity)
    {
        Vec3d local = _eye - centre; double z = Vec3d.Dot(local, c.Normal), radius = Math.Sqrt(Math.Max(0, local.LengthSquared - z * z));
        if (radius < c.Inner || radius > c.Outer || Math.Abs(z) > c.Thickness * 3) { if (_grainField == c.Field.Id) _grainField = -1; return; }
        const double box = 5200; double thick = Math.Exp(-.5 * z * z / (c.Thickness * c.Thickness)) * Math.Min(1, opacity * 12);
        Vec3d flow = Vec3d.Cross(c.Normal, local).Normalized() * Math.Sqrt(c.Field.Parent.GravitationalParameter / Math.Max(1, radius));
        if (_grainField != c.Field.Id || double.IsNaN(_grainTime)) { _grainField = c.Field.Id; _grainDrift = Vec3d.Zero; }
        else { Vec3d moved = local - _grainEye - flow * (now - _grainTime);
            _grainDrift = new(Math.IEEERemainder(_grainDrift.X - moved.X, box), Math.IEEERemainder(_grainDrift.Y - moved.Y, box),
            Math.IEEERemainder(_grainDrift.Z - moved.Z, box)); }
        _grainEye = local; _grainTime = now; Vec3d toSun = (_sun - _eye).Normalized();
        for (int i = 0; i < GrainCells * GrainCells * GrainCells; i++)
        {
            if (Hash(i * 3 + 2) > thick) continue;
            Vec3d at = new(Math.IEEERemainder((Hash(i * 3) - .5) * box + _grainDrift.X, box),
                Math.IEEERemainder((Hash(i * 3 + 1) - .5) * box + _grainDrift.Y, box), Math.IEEERemainder((Hash(i * 3 + 7) - .5) * box + _grainDrift.Z, box));
            double far = at.Length; if (far > box * .5 || far < 12) continue;
            double size = .5 + 26 * Math.Pow(Hash(i * 5 + 3), 9), edge = Smooth((box * .5 - far) / 600); if (edge < .02) continue;
            // A turning facet flashes when it throws the sun at the camera.
            double phase = Hash(i * 9) * 2 * Math.PI + now * (.15 + .7 * Hash(i * 9 + 1)),
                glint = Math.Pow(Math.Max(0, Math.Sin(phase)), 60) * (.4 + .6 * Math.Max(0, Vec3d.Dot(at / far, toSun) + .4));
            services.Renderer.DrawRock(new(_eye + at, QuatD.FromAxisAngle(new Vec3d(Hash(i) - .5, .8, Hash(i + 9) - .5).Normalized(), phase), size,
                (float)Hash(i * 7), 0, (float)edge));
            if (glint > .05) services.Renderer.DrawSprite(new(_eye + at, (float)(size * .5), new Vector4(1, .98f, .94f, 1) * (float)(glint * edge * 5),
                1.4f, 0, SpriteShape.Soft), SpriteBlend.Additive);
        }
    }
}
